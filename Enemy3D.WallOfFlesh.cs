using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameContent;
using Terraria.ID;

namespace Terrarium3D;

// The Wall of Flesh fills hell from one end of its depth to the other, so vanilla's own X/Y
// is right for it: only depth is added. Its face slides along the wall toward the player. The
// eyes aim, and the Hungry reach out, in the plane through them and the player
// (Enemy3D.Ranged.cs). What vanilla decides by X alone, its touch and its tongue, holds at any depth.
public static partial class Enemy3D
{
    private const float SlideSpeed = 0.09f; // tiles per tick, slower than anyone walks

    private static bool IsLeech(NPC npc) => npc.type is NPCID.LeechHead or NPCID.LeechBody or NPCID.LeechTail;

    internal static bool IsWallPart(NPC npc)
        => npc.type is NPCID.WallofFlesh or NPCID.WallofFleshEye or NPCID.TheHungry || IsLeech(npc);

    private static NPC Wall
        => Main.wofNPCIndex >= 0 && Main.npc[Main.wofNPCIndex] is { active: true, type: NPCID.WallofFlesh } wall ? wall : null;

    private static float SlideTo(float z, float goal, float speed)
        => Math.Clamp(z + Math.Clamp(goal - z, -speed, speed), World3D.HellZMin + 4f, World3D.HellZMax - 3f);

    // The Hungry hang all over the face, not in one line down it. ai[0] is how far down: 11 places.
    private static float HungrySide(NPC npc)
        => ((int)MathF.Round((npc.ai[0] + 0.05f) * 10f) * 7 % 11 - 5) * 2.2f;

    private static void OnWallAI(On_NPC.orig_VanillaAI orig, NPC npc)
    {
        NPC wall = Wall;
        if (_frame != null || wall == null || npc.type is not (NPCID.WallofFleshEye or NPCID.TheHungry)
            || !TerrariumSystem.Active3D || Main.gameMenu || !States[npc.whoAmI].Active || !States[wall.whoAmI].Active)
        {
            orig(npc);
            return;
        }
        ref MobState s = ref States[npc.whoAmI];
        // Unlike a flying mob's, its +X is the world's: vanilla asks which side of the wall they are on.
        s.HeadingX = s.HeadingZ = 0f;
        float centerX = wall.Center.X, stood = npc.position.X;
        bool eye = npc.type == NPCID.WallofFleshEye;
        Vector3 at = new(centerX / 16f, s.Pos.Y, States[wall.whoAmI].Pos.Z + (eye ? 0f : HungrySide(npc)));
        Vector2 real = EnterPlane(npc, at, centerX, ref s.HeadingX, ref s.HeadingZ);
        Vector3 off = s.Pos - at;
        float along = eye ? 0f : off.X * _hx + off.Z * _hz;
        npc.position.X = centerX + along * 16f - npc.width / 2f;
        if (!eye)
            npc.velocity = Swung(s.Vel);
        try { orig(npc); }
        finally { LeavePlane(real); }
        if (eye)
            return;
        npc.position.X = stood;
        s.Vel = SwungBack(npc.velocity) + new Vector3(off.X - along * _hx, 0f, off.Z - along * _hz) * -2f; // back into its plane
    }

    private static void InitWallPart(ref MobState s, NPC npc, Player3D player)
    {
        NPC wall = Wall;
        float z = wall != null && wall != npc && States[wall.whoAmI].Active ? States[wall.whoAmI].Pos.Z : player.Position.Z;
        if (npc.type == NPCID.TheHungry)
            z += HungrySide(npc);
        s.Pos.Z = SlideTo(z, z, 0f);
    }

    private static void UpdateWallPart(ref MobState s, NPC npc, Player3D player, float dt)
    {
        s.OnGround = false;
        if (npc.type == NPCID.TheHungry)
        {
            s.Pos += s.Vel * dt;
            return;
        }
        // Vanilla has moved it.
        s.Pos.X = npc.Center.X / 16f;
        s.Pos.Y = -npc.Bottom.Y / 16f;
        s.Vel = new Vector3(npc.velocity.X, -npc.velocity.Y, 0f) * PxTick;
        s.Yaw = YawFromVector(npc.direction, 0f);
        float before = s.Pos.Z;
        if (npc.type == NPCID.WallofFlesh)
            s.Pos.Z = SlideTo(before, player.Position.Z, SlideSpeed);
        else if (npc.type == NPCID.WallofFleshEye)
            s.Pos.Z = Wall is { } wall && States[wall.whoAmI].Active ? States[wall.whoAmI].Pos.Z : before;
        else if (npc.type == NPCID.LeechHead)
        {
            s.Pos.Z = SlideTo(before, player.Position.Z, npc.velocity.Length() / 16f * 0.7f);
            s.DashDir = new Vector3(npc.velocity.X / 16f, -npc.velocity.Y / 16f, s.Pos.Z - before);
        }
        else if (Main.npc[(int)npc.ai[1]] is { active: true } ahead && States[ahead.whoAmI].Active)
        {
            s.Pos.Z = MathHelper.Lerp(before, GetZ(ahead), 0.25f);
            s.DashDir = GetWorldCenter(ahead) - GetWorldCenter(npc);
        }
        if (s.DashDir.LengthSquared() > 1e-6f)
            s.DashDir.Normalize();
    }

    // What the Destroyer or the wall lets go of, a probe, a leech or a Hungry torn loose, starts
    // at the depth of where it came out, and so do the sharks of a tornado and what the Cultist's circle calls.
    private static void PlaceChild(IEntitySource source, int i)
    {
        if (!TerrariumSystem.Active3D || source is not EntitySource_Parent { Entity: { } parent })
            return;
        float z;
        if (parent is NPC npc && Main.npc[npc.whoAmI] == npc && States[npc.whoAmI].Active && (IsDestroyer(npc) || IsWallPart(npc) || IsGolemPart(npc) || IsMoonPart(npc)))
            z = States[npc.whoAmI].Pos.Z;
        else if (parent is Projectile { hostile: true } shot)
            z = Projectile3D.GetZ(shot);
        else
            return;
        Initialize(ref States[i], Main.npc[i], i);
        States[i].Pos.Z = Math.Clamp(z, MinZ, World3D.Depth - MinZ);
    }

    // The tongue pulls whoever got behind the wall through anything, back to its front
    // (Player.Update while tongued). px per tick.
    internal static bool Tongue(Player body, ref Vector3 at, out Vector3 velocity)
    {
        velocity = Vector3.Zero;
        if (body is not { tongued: true } || Wall is not { } wall || !States[wall.whoAmI].Active)
            return false;
        Vector3 to = new(wall.Center.X + wall.direction * 200f - at.X * 16f,
            -(wall.Center.Y + Player.defaultHeight / 2f) - at.Y * 16f, (States[wall.whoAmI].Pos.Z - at.Z) * 16f);
        float speed = Main.expertMode ? MathHelper.Lerp(11f, 22f, Math.Min(1f, wall.velocity.Length() / 5f)) : 11f;
        velocity = to * Math.Min(1f, speed / MathF.Max(to.Length(), 0.01f));
        at += velocity / 16f;
        velocity *= PxTick;
        return true;
    }

    // ---- drawing ----

    private const int FleshCells = 48; // each way
    private const float FleshAcross = 98f / 3f / 16f, FleshDown = 35f / 16f; // tiles: a third and a quarter of the picture
    private static readonly VertexPositionColorTexture[] Flesh = new VertexPositionColorTexture[FleshCells * FleshCells * 6];

    // Where the flesh is at a knot of its net: it bulges, and breathes.
    private static float Bulge(int i, int j)
    {
        float seed = Hash01((i * 73 + j * 179) & 0xffff, 97);
        return seed * 0.9f + 0.2f * MathF.Sin(Main.GameUpdateCount * 0.05f + seed * 40f);
    }

    // One face of the wall, `x` in tiles, bulging toward `way`: vanilla's strip of flesh, side by side.
    internal static int FleshQuads(float x, float way, float topY, float bottomY, int width, int height, Color shade, VertexPositionColorTexture[] into)
    {
        int i0 = (int)MathF.Floor((World3D.HellZMin - 2f) / FleshAcross), i1 = (int)MathF.Ceiling((World3D.HellZMax + 3f) / FleshAcross);
        int j0 = (int)MathF.Floor(topY / FleshDown), j1 = (int)MathF.Ceiling(bottomY / FleshDown);
        i1 = Math.Min(i1, i0 + FleshCells);
        j1 = Math.Min(j1, j0 + FleshCells);
        int strip = (int)(Main.GameUpdateCount / 6 % 3) * (height / 3), count = 0;
        VertexPositionColorTexture At(int i, int j, float u, float v)
        {
            float bulge = Bulge(i, j);
            var normal = Vector3.Normalize(new Vector3(1.6f, Bulge(i, j - 1) - Bulge(i, j + 1), Bulge(i + 1, j) - Bulge(i - 1, j)));
            float light = Math.Clamp(0.62f + 0.3f * bulge - 0.35f * normal.Y, 0.45f, 1f);
            return new(new Vector3(x + way * bulge, -j * FleshDown, i * FleshAcross),
                new Color((int)(shade.R * light), (int)(shade.G * light), (int)(shade.B * light), shade.A), new Vector2(u / width, (strip + v) / height));
        }
        for (int i = i0; i < i1; i++)
            for (int j = j0; j < j1; j++)
            {
                // Every other strip mirrored, so their edges meet.
                int k = i % 6, row = j % 4;
                float u0 = 6f + 98f / 3f * (k < 3 ? k : 6 - k), u1 = 6f + 98f / 3f * (k < 3 ? k + 1 : 5 - k);
                float v0 = row * 35f + 0.5f, v1 = v0 + 34f;
                into[count++] = At(i, j, u0, v0);
                into[count++] = At(i + 1, j, u1, v0);
                into[count++] = At(i + 1, j + 1, u1, v1);
                into[count++] = into[count - 4];
                into[count++] = into[count - 3];
                into[count++] = At(i, j + 1, u0, v1);
            }
        return count;
    }

    private static void DrawFlesh(GraphicsDevice gd, AlphaTestEffect effect, NPC wall, Color shade)
    {
        if (TextureAssets.Wof is not { IsLoaded: true } sheet)
            return;
        // Over what vanilla covers, a screen: the rock hides the rest.
        float middle = -TerrariumSystem.Player.Position.Y;
        float top = MathF.Max(Main.wofDrawAreaTop / 16f - 14f, middle - 50f), bottom = MathF.Min(Main.wofDrawAreaBottom / 16f + 14f, middle + 50f);
        effect.Texture = sheet.Value;
        for (int side = 0; side < 2; side++)
        {
            float way = side == 0 ? wall.direction : -wall.direction;
            // In front it is where vanilla's touch begins.
            float x = wall.Center.X / 16f + (side == 0 ? 0f : way * 5f);
            int count = FleshQuads(x, way, top, bottom, sheet.Value.Width, sheet.Value.Height, side == 0 ? shade : Color.Lerp(shade, Color.Black, 0.35f), Flesh);
            if (count == 0)
                return;
            foreach (EffectPass pass in effect.CurrentTechnique.Passes)
            {
                pass.Apply();
                gd.DrawUserPrimitives(PrimitiveType.TriangleList, Flesh, 0, count / 3);
            }
        }
    }

    // Its pictures look to their left. They turn to the player while those are before the wall.
    internal static int FaceQuad(NPC npc, Rectangle frame, float tall, int width, int height, Color shade, VertexPositionColorTexture[] into)
    {
        Vector3 center = GetWorldCenter(npc), look = TerrariumSystem.Player.Position + Vector3.Up * (Player3D.Height / 2f) - center;
        if (npc.type != NPCID.TheHungry && look.X * npc.direction <= 0f)
            look = new Vector3(npc.direction, 0f, 0f);
        look = look.LengthSquared() > 1e-4f ? Vector3.Normalize(look) : Vector3.UnitX;
        Vector3 turned = Vector3.Lerp(Gaze[npc.whoAmI], look, 0.2f);
        look = Gaze[npc.whoAmI] = turned.LengthSquared() > 0.01f ? Vector3.Normalize(turned) : look;
        Vector3 up = Vector3.Up - look * look.Y;
        up = up.LengthSquared() > 1e-4f ? Vector3.Normalize(up) : Vector3.UnitX;
        float scale = npc.scale / 32f;
        center -= look * ((frame.Width - frame.Height) * scale); // the ball, not what trails from it, sits on the hitbox
        if (npc.type != NPCID.TheHungry)
            center.X += npc.direction * 1.4f; // out of the flesh, which would fill the mouth
        Picture(center, -look * (frame.Width * scale), up * (frame.Height * scale * tall), frame, width, height, shade, into);
        return 6;
    }

    public static void DrawWallPart(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, Texture2D tex, Rectangle frame, Vector3 right, Color shade)
    {
        if (IsLeech(npc))
        {
            DrawWorm(gd, effect, npc, tex, OutlineOf(tex, frame, 7 + npc.type - NPCID.LeechHead), frame, right, shade);
            return;
        }
        if (npc.type == NPCID.WallofFlesh)
            DrawFlesh(gd, effect, npc, shade);
        if (TextureAssets.Chain12 is { IsLoaded: true } rope && Wall is { } wall)
        {
            if (npc == wall && Main.LocalPlayer.tongued)
                DrawRope(gd, effect, rope.Value, TerrariumSystem.Player.Position + Vector3.Up * (Player3D.Height / 2f), GetWorldCenter(npc), 1f, shade);
            else if (npc.type == NPCID.TheHungry)
            {
                float y = Main.wofDrawAreaTop + (Main.wofDrawAreaBottom - Main.wofDrawAreaTop) * npc.ai[0];
                DrawRope(gd, effect, rope.Value, BackOf(npc), new Vector3(wall.Center.X / 16f, -y / 16f, GetZ(wall) + HungrySide(npc)), npc.scale, shade);
            }
        }
        // A closed mouth, spun, is a target of rings: it stays open, and chews.
        float shut = npc.type == NPCID.WallofFlesh && frame.Y > 0 ? 0.85f : 1f;
        if (npc.type == NPCID.WallofFlesh)
            frame.Y = 0;
        FaceQuad(npc, frame, shut, tex.Width, tex.Height, shade, Quads);
        DrawSolid(gd, effect, tex, 6, Spin.Left);
    }
}
