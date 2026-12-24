using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;

namespace Terrarium3D;

// How the drill is seen: the third-person shoulder camera, the machine turning
// see-through, and the outline of what the buttons would break.
public static partial class Mount3D
{
    public const float DrillReach = BlockReach;
    private const float ShoulderBack = 7.5f, ShoulderRise = 1.6f, ShoulderSide = 2.4f;
    private const float GhostAlpha = 0.3f;

    private static float _shoulder;      // 0 chase camera, 1 over the shoulder
    private static float _shoulderBoost; // the drill's eye boost, kept while easing out
    private static float _ghost = 1f;    // opacity of machine and rider
    private static Vector3 _pivot;       // where the shoulder camera hangs from

    private static bool ThirdPerson => TerrariumSystem.CurrentCameraMode == CameraMode.ThirdPersonBehind;

    public static float ShoulderBlend => _shoulder * _shoulder * (3f - 2f * _shoulder);
    public static bool Ghosted => ThirdPerson && IsDrill && _ghost < 0.995f;
    public static float Opacity => _ghost;

    // Camera height over the feet; mounting and leaving the drill ease it.
    public static float ChaseHeight
    {
        get
        {
            float s = ShoulderBlend, drill = 2.1f + _shoulderBoost;
            return IsDrill ? MathHelper.Lerp(2.1f, drill, s) : MathHelper.Lerp(Player3D.EyeHeight, drill, s);
        }
    }

    // Blends the chase camera into one raised and to the right of the machine,
    // looking straight along the aim.
    public static void ShoulderCamera(Player3D player, float blend, ref Vector3 camPos, ref Vector3 camForward)
    {
        float pitch = Math.Clamp(player.Pitch, -1.3f, 1.2f);
        Vector3 look = new(-MathF.Sin(player.Yaw) * MathF.Cos(pitch), MathF.Sin(pitch), -MathF.Cos(player.Yaw) * MathF.Cos(pitch));
        Vector3 right = new(MathF.Cos(player.Yaw), 0f, -MathF.Sin(player.Yaw));
        Vector3 head = player.Position + Vector3.Up * ChaseHeight;
        Vector3 pivot = head + Vector3.Up * ShoulderRise + right * ShoulderSide;
        _pivot = Vector3.Lerp(head, pivot, Clear(head, pivot, right));
        Vector3 back = _pivot - look * ShoulderBack;
        Vector3 shoulder = Vector3.Lerp(_pivot, back, Clear(_pivot, back, right));
        if (blend >= 1f)
        {
            camPos = shoulder;
            camForward = look;
            return;
        }
        Vector3 between = Vector3.Lerp(camPos, shoulder, blend);
        camPos = Vector3.Lerp(head, between, Clear(head, between, right));
        camForward = Vector3.Normalize(Vector3.Lerp(camForward, look, blend));
    }

    // Fraction of the way from a to b that a camera can travel without touching blocks.
    private static float Clear(Vector3 a, Vector3 b, Vector3 right)
    {
        const float step = 0.2f, radius = 0.25f;
        Vector3 way = b - a;
        float length = way.Length();
        if (length < 1e-3f)
            return 1f;
        way /= length;
        Vector3 side = right * radius, up = Vector3.Up * radius;
        for (float d = step; ; d += step)
        {
            float at = MathF.Min(d, length);
            Vector3 p = a + way * at;
            if (Solid(p) || Solid(p + side) || Solid(p - side) || Solid(p + up) || Solid(p - up))
                return MathF.Max(0f, at - step - radius) / length;
            if (at >= length)
                return 1f;
        }
    }

    private static bool Solid(Vector3 p)
        => World3D.IsSolid((int)MathF.Floor(p.X), -(int)MathF.Floor(p.Y) - 1, (int)MathF.Floor(p.Z));

    // The crosshair's ray, picked up level with the machine so that nothing between
    // it and the camera counts.
    public static Vector3 CrosshairStart(Vector3 camPos, Vector3 camForward)
        => camPos + camForward * MathF.Max(0f, Vector3.Dot(_pivot - camPos, camForward));

    private static void UpdateView(Player3D body, bool drill, bool drilling, Vector3 target)
    {
        if (drill)
            _shoulderBoost = EyeBoost;
        _shoulder = Math.Clamp(_shoulder + (drill ? 0.05f : -0.05f), 0f, 1f);
        float want = 1f;
        if (drill && ThirdPerson)
        {
            TerrariumSystem.GetChaseCamera(body, out Vector3 camera, out _);
            if (drilling || InTheWay(body, camera, target))
                want = GhostAlpha;
        }
        _ghost += (want - _ghost) * 0.2f;
        if (MathF.Abs(want - _ghost) < 0.01f || !drill)
            _ghost = want;
    }

    // Whether the line from the camera to the target crosses the box around the
    // machine and its rider (ring along the heading, hull across it).
    internal static bool InTheWay(Player3D body, Vector3 camera, Vector3 target)
    {
        float yaw = body.FacingYaw;
        Vector3 ahead = new(-MathF.Sin(yaw), 0f, -MathF.Cos(yaw)), right = new(MathF.Cos(yaw), 0f, -MathF.Sin(yaw));
        Vector3 from = camera - body.Position, way = target - camera;
        float near = 0f, far = 1f;
        return Slab(Vector3.Dot(from, ahead), Vector3.Dot(way, ahead), -2.3f, 2.3f, ref near, ref far)
            && Slab(from.Y, way.Y, -0.3f, 4.2f, ref near, ref far)
            && Slab(Vector3.Dot(from, right), Vector3.Dot(way, right), -1.3f, 1.3f, ref near, ref far);
    }

    private static bool Slab(float start, float along, float min, float max, ref float near, ref float far)
    {
        if (MathF.Abs(along) < 1e-6f)
            return start >= min && start <= max;
        float a = (min - start) / along, b = (max - start) / along;
        near = MathF.Max(near, MathF.Min(a, b));
        far = MathF.Min(far, MathF.Max(a, b));
        return near <= far;
    }

    // ------------------------------------------------------------------
    // Outline
    // ------------------------------------------------------------------

    internal static readonly HashSet<(int X, int Y, int Z)> OutlineBlocks = new();
    internal static readonly HashSet<(int X, int Y)> OutlineWalls = new();
    private static readonly HashSet<(int X, int Y, int Z, int Axis)> Edges = new();
    private static readonly Stack<(int X, int Y)> Frontier = new();
    private static readonly HashSet<(int X, int Y)> Walled = new();
    private static VertexPositionColorTexture[] _lines = new VertexPositionColorTexture[2048];
    private static int _lineCount;
    private static (Vector3, Vector3, Vector3, int, bool) _outlined;
    private static int _outlineAge;

    private static void ClearOutline()
    {
        OutlineBlocks.Clear();
        OutlineWalls.Clear();
        _lineCount = 0;
        _outlined = default;
    }

    // Rebuilt when the machine or the aim moves or the world changes, and a few
    // times a second for changes that are not versioned.
    private static void UpdateOutline(Player local, Vector3 center, Vector3 aim, float length, Vector3 eye, Vector3 dir)
    {
        var key = (Snap(center), Snap(aim), Snap(dir.Z > 0.001f ? eye + dir * ((Renderer3D.WallZ - eye.Z) / dir.Z) : dir * 8f),
            World3D.Version, local.noBuilding);
        if (key == _outlined && ++_outlineAge < 10)
            return;
        ClearOutline();
        _outlined = key;
        _outlineAge = 0;
        if (local.noBuilding)
            return;

        CollectBlocks(center, aim, length);
        foreach (var (_, tx, ty, z) in Candidates)
        {
            Voxel kind = Classify(tx, ty, z, out ushort type);
            if (kind != Voxel.None && !Spared(tx, ty, type, kind))
                OutlineBlocks.Add((tx, ty, z));
        }

        // Walls open from their edges: take the ones that can be hit now, and
        // whatever those uncover.
        CollectWalls(center, eye, dir);
        Walled.Clear();
        foreach (var (_, tx, ty, _) in Candidates)
            if (WorldGen.InWorld(tx, ty) && Main.tile[tx, ty].WallType != 0)
                Walled.Add((tx, ty));
        foreach (var cell in Walled)
            if (Player.CanPlayerSmashWall(cell.X, cell.Y) && OutlineWalls.Add(cell))
                Frontier.Push(cell);
        while (Frontier.TryPop(out var from))
            for (int x = from.X - 1; x <= from.X + 1; x++)
            for (int y = from.Y - 1; y <= from.Y + 1; y++)
                if (Walled.Contains((x, y)) && OutlineWalls.Add((x, y)))
                    Frontier.Push((x, y));

        TraceBlocks();
        TraceWalls();
    }

    private static Vector3 Snap(Vector3 v) => new(MathF.Round(v.X * 32f), MathF.Round(v.Y * 32f), MathF.Round(v.Z * 32f));

    // Only the creases of the whole set, and only where one of them can be seen.
    private static void TraceBlocks()
    {
        Edges.Clear();
        Span<int> p = stackalloc int[3], q = stackalloc int[3];
        Span<float> from = stackalloc float[3];
        foreach (var (tx, ty, tz) in OutlineBlocks)
        for (int axis = 0; axis < 3; axis++)
        for (int corner = 0; corner < 4; corner++)
        {
            int u = (axis + 1) % 3, v = (axis + 2) % 3;
            p[0] = tx; p[1] = -ty - 1; p[2] = tz;
            p[u] += corner & 1;
            p[v] += corner >> 1;
            if (!Edges.Add((p[0], p[1], p[2], axis)))
                continue;
            int inside = 0, open = 0, pushU = 0, pushV = 0;
            for (int i = 0; i < 4; i++)
            {
                p.CopyTo(q);
                q[u] -= i & 1;
                q[v] -= i >> 1;
                if (OutlineBlocks.Contains((q[0], -q[1] - 1, q[2])))
                    inside |= 1 << i;
            }
            // One or three of the four, or two across: a flat face has no line.
            // Asked first, since asking the world what is solid costs far more.
            if (inside is 0 or 15 or 3 or 5 or 10 or 12)
                continue;
            for (int i = 0; i < 4; i++)
            {
                p.CopyTo(q);
                q[u] -= i & 1;
                q[v] -= i >> 1;
                if (World3D.IsSolid(q[0], -q[1] - 1, q[2]))
                    continue;
                open++;
                pushU += (i & 1) == 0 ? 1 : -1;
                pushV += i >> 1 == 0 ? 1 : -1;
            }
            if (open == 0)
                continue;
            from[0] = p[0]; from[1] = p[1]; from[2] = p[2];
            from[u] += Math.Sign(pushU) * 0.015f;
            from[v] += Math.Sign(pushV) * 0.015f;
            Vector3 a = new(from[0], from[1], from[2]);
            from[axis] += 1f;
            Line(a, new Vector3(from[0], from[1], from[2]), Color.Yellow * 0.85f);
        }
    }

    private static void TraceWalls()
    {
        float z = Renderer3D.WallZ - 0.03f;
        Color color = Color.DeepSkyBlue * 0.85f;
        foreach (var (x, y) in OutlineWalls)
        {
            if (!OutlineWalls.Contains((x - 1, y)))
                Line(new(x, -y, z), new(x, -y - 1, z), color);
            if (!OutlineWalls.Contains((x + 1, y)))
                Line(new(x + 1, -y, z), new(x + 1, -y - 1, z), color);
            if (!OutlineWalls.Contains((x, y - 1)))
                Line(new(x, -y, z), new(x + 1, -y, z), color);
            if (!OutlineWalls.Contains((x, y + 1)))
                Line(new(x, -y - 1, z), new(x + 1, -y - 1, z), color);
        }
    }

    private static void Line(Vector3 a, Vector3 b, Color color)
    {
        if (_lineCount + 2 > _lines.Length)
            Array.Resize(ref _lines, _lines.Length * 2);
        _lines[_lineCount++] = new(a, color, Vector2.Zero);
        _lines[_lineCount++] = new(b, color, Vector2.Zero);
    }

    // True when the outline replaces the single-block wireframe.
    public static bool DrawOutline(GraphicsDevice gd, BasicEffect effect, Texture2D white)
    {
        if (!IsDrill || _lineCount == 0)
            return false;
        effect.FogEnabled = false;
        effect.Texture = white;
        gd.BlendState = BlendState.AlphaBlend;
        gd.DepthStencilState = DepthStencilState.DepthRead;
        gd.RasterizerState = RasterizerState.CullNone;
        gd.SamplerStates[0] = SamplerState.PointClamp;
        foreach (EffectPass pass in effect.CurrentTechnique.Passes)
        {
            pass.Apply();
            gd.DrawUserPrimitives(PrimitiveType.LineList, _lines, 0, _lineCount / 2);
        }
        return OutlineBlocks.Count > 0;
    }
}
