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

    private const int FleshDot = 7; // px: 14 by 20 to the picture
    internal const float FleshAcross = 98f / 16f, FleshDown = 140f / 16f; // tiles

    // Vanilla's strip of flesh: lumps, higher where it is lighter, that meet the strip above and below.
    internal static readonly Func<Dots, Part[]> Flesh = Shape(d =>
    {
        Cell[] tones = d.Tones(0);
        float usual = Math.Max(1, Dots.Light(d[tones[tones.Length / 2].X, tones[tones.Length / 2].Y]));
        var b = new Blocks(d.Width, d.Height, 6); // the half behind the middle is empty
        for (int y = 0; y < d.Height; y++)
            for (int x = 0; x < d.Width; x++)
            {
                int shown = x; // the strip has gaps: more of the same row there
                for (int i = 0; i < d.Width && !d.Full(shown, y); i++)
                    shown = (shown + 5) % d.Width;
                float lump = 0.6f * MathF.Sin(y * MathHelper.TwoPi / 10f + x * 0.7f) + Math.Clamp(Dots.Light(d[shown, y]) / usual - 1f, -0.8f, 0.8f);
                int high = (int)Math.Clamp(MathF.Round(1f + lump), 0f, 2f);
                for (int z = 0; z <= high; z++)
                    b[x, y, b.Depth / 2 + z] = (d.Full(shown, y) ? Dots.At(shown, y) : tones[tones.Length / 3]).Dim(0.7f + 0.15f * high);
            }
        return b;
    });

    // Which strips cover the depth of hell from `topY` to `bottomY`, in tiles down.
    internal static (int I0, int I1, int J0, int J1) FleshSpan(float topY, float bottomY)
        => ((int)MathF.Floor((World3D.HellZMin - 2f) / FleshAcross), (int)MathF.Ceiling((World3D.HellZMax + 3f) / FleshAcross),
            (int)MathF.Floor(topY / FleshDown), (int)MathF.Ceiling(bottomY / FleshDown));

    // One strip, from dots to the world, on the face at `x` that bulges toward `way`. Every other one
    // is mirrored, so that their edges meet, and each breathes for itself.
    internal static Matrix FleshPlace(int i, int j, float x, float way)
    {
        const float dot = FleshDot / 16f;
        bool mirrored = (i & 1) != 0;
        float breath = 1f + 0.12f * MathF.Sin(Main.GameUpdateCount * 0.05f + Grain(i, j, 0) * MathF.PI);
        return new Matrix(0f, 0f, mirrored ? -dot : dot, 0f, 0f, dot, 0f, 0f, way * dot * 0.8f * breath, 0f, 0f, 0f,
            x, -j * FleshDown, (mirrored ? i + 1 : i) * FleshAcross, 1f);
    }

    private static void DrawFlesh(GraphicsDevice gd, AlphaTestEffect effect, NPC wall, Color shade)
    {
        if (TextureAssets.Wof is not { IsLoaded: true } sheet)
            return;
        int third = sheet.Value.Height / 3;
        var frame = new Rectangle(6, (int)(Main.GameUpdateCount / 6 % 3) * third, 98, Math.Min(140, third));
        if (ModelOf(gd, sheet.Value, frame, Flesh, FleshDot) is not { Length: > 0 } model)
            return;
        // Over what vanilla covers, a screen: the rock hides the rest.
        float middle = -TerrariumSystem.Player.Position.Y;
        (int i0, int i1, int j0, int j1) = FleshSpan(MathF.Max(Main.wofDrawAreaTop / 16f - 14f, middle - 50f), MathF.Min(Main.wofDrawAreaBottom / 16f + 14f, middle + 50f));
        Vector3 eye = Matrix.Invert(effect.View).Translation;
        var seen = new BoundingFrustum(effect.View * effect.Projection);
        Span<Matrix> at = stackalloc Matrix[1];
        for (int side = 0; side < 2; side++)
        {
            float way = side == 0 ? wall.direction : -wall.direction;
            // In front it is where vanilla's touch begins.
            float x = wall.Center.X / 16f + (side == 0 ? 0f : way * 5f);
            if ((eye.X - x) * way < 0f)
                continue; // seen from behind
            Color tint = side == 0 ? shade : Color.Lerp(shade, Color.Black, 0.35f);
            for (int i = i0; i < i1; i++)
                for (int j = j0; j < j1; j++)
                {
                    var room = new BoundingBox(new Vector3(x - 1.4f, -(j + 1) * FleshDown, i * FleshAcross), new Vector3(x + 1.4f, -j * FleshDown, (i + 1) * FleshAcross));
                    if (!seen.Intersects(room))
                        continue;
                    at[0] = FleshPlace(i, j, x, way);
                    DrawModel(gd, effect, sheet.Value, model, at, 100f, tint);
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
            DrawWorm(gd, effect, npc, tex, frame, shade);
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
        DrawSolid(gd, effect, tex, 6, EyeLeft);
    }
}
