using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;

namespace Terrarium3D;

// The Lunatic Cultist, his likenesses and what he calls: vanilla's AI, swung (Enemy3D.Swung.cs).
// It is his that moves and shoots for all of them. Where they gather is chosen here: vanilla fans
// them out over the player's head along X; that fan lies across the line to the player instead, and
// leans toward him, so that they are in front of the player, as far away as in vanilla. Their ring
// stands across that line too.
public static partial class Enemy3D
{
    internal static bool IsDragon(NPC npc) => npc.type is >= NPCID.CultistDragonHead and <= NPCID.CultistDragonTail;

    private static bool IsCultist(NPC npc) => npc.type is NPCID.CultistBoss or NPCID.CultistBossClone;

    internal static bool IsCultistPart(NPC npc)
        => IsCultist(npc) || IsDragon(npc) || npc.type is NPCID.AncientCultistSquidhead or NPCID.AncientLight or NPCID.AncientDoom;

    private const float FanLean = 0.785f, FanWide = 300f / 16f, FanHigh = 200f / 16f;
    private const float RitualRise = 200f / 16f; // of the ring's middle over the player: the lowest of them stands clear of the ground

    private static readonly int[] Doubles = new int[16];
    private static readonly Vector2[] DoubleAt = new Vector2[16];
    private static int _doubles;

    private static void SwingCultist(On_NPC.orig_VanillaAI orig, NPC npc)
    {
        ref MobState s = ref States[npc.whoAmI];
        bool real = npc.type == NPCID.CultistBoss;
        NPC boss = real || npc.ai[3] < 0f ? npc : Main.npc[(int)npc.ai[3]];
        bool ritual = boss.ai[0] == 5f && boss.ai[1] >= 30f, calls = ritual && real && npc.ai[1] == 30f;
        bool idle = boss.ai[0] == 0f, flies = boss.ai[0] == 1f;
        bool rests = flies && (int)boss.ai[1] % 2 != 0 && boss.ai[1] != 1f; // vanilla moves them every other tick
        Vector3 goal = TerrariumSystem.Player.Position;
        if (calls)
        {
            float x = goal.X - s.Pos.X, z = goal.Z - s.Pos.Z, flat = MathF.Sqrt(x * x + z * z);
            (s.HeadingX, s.HeadingZ) = flat > 0.1f ? (-z / flat, x / flat) : (1f, 0f);
            float rise = MathF.Max(0f, goal.Y + Player3D.Height / 2f + RitualRise - GetWorldCenter(npc).Y); // nobody sees him now
            s.Pos.Y += rise;
            npc.position.Y -= rise * 16f;
        }
        else if (ritual)
            (s.HeadingX, s.HeadingZ) = (States[boss.whoAmI].HeadingX, States[boss.whoAmI].HeadingZ);
        Vector2 at = ritual ? HoldPlane(npc, s.Pos, npc.Center.X, s.HeadingX, s.HeadingZ)
            : EnterPlane(npc, s.Pos, npc.Center.X, ref s.HeadingX, ref s.HeadingZ);

        // They look at the circle, and vanilla measures to it and to his likenesses.
        Projectile circle = ritual && !calls ? Main.projectile[(int)boss.ai[2]] : null;
        Vector2 circleAt = circle?.position ?? default, stood = npc.position;
        if (circle != null)
            circle.position.X = SwungX(circle.Center.X / 16f, Projectile3D.GetZ(circle)) - circle.width / 2f;
        SwingDoubles(npc, calls);
        try { RunSwung(orig, npc, at); }
        finally
        {
            if (circle != null)
                circle.position = circleAt;
            for (int i = 0; i < _doubles; i++)
            {
                NPC other = Main.npc[Doubles[i]];
                if (calls && other.position != DoubleAt[i])
                {
                    ref MobState o = ref States[other.whoAmI];
                    o.Pos = Unswung(other.Center.X, other.Bottom.Y);
                    o.Vel = Vector3.Zero;
                }
                else
                    other.position = DoubleAt[i];
            }
        }
        if (Vector2.DistanceSquared(npc.position, stood) > 48f * 48f)
            s.Pos = Unswung(npc.Center.X, npc.Bottom.Y);
        for (int i = 0; i < _spawns; i++)
        {
            NPC called = Main.npc[Spawns[i]];
            if (called.type == NPCID.AncientDoom)
                PlaceDoom(called);
            else if (called.type == NPCID.AncientLight)
                FanLight(called);
        }

        if (rests)
            s.Pos -= s.Vel / 60f;
        if (real && idle && npc.ai[0] == 1f)
            Gather(npc);
        else if (!flies)
            s.Vel = SwungBack(npc.velocity);
        else if (npc.ai[1] <= 0f) // there
            s.Vel = Vector3.Zero;
        Vector3 to = goal - s.Pos;
        s.Yaw = YawFromVector(to.X, to.Z);
        if (!ritual)
            npc.direction = npc.spriteDirection = to.X * s.HeadingX + to.Z * s.HeadingZ < 0f ? -1 : 1;
    }

    // X in the plane that was entered, px, of a point beside it.
    private static float SwungX(float x, float z) => _cx + ((x - _at.X) * _hx + (z - _at.Z) * _hz) * 16f;

    // His likenesses shoot when he does, each from its own place and so in its own plane: for that
    // tick each stands as far from the player as it does.
    private static void SwingDoubles(NPC npc, bool calls)
    {
        _doubles = 0;
        if (npc.type != NPCID.CultistBoss)
            return;
        Vector3 goal = TerrariumSystem.Player.Position;
        for (int i = 0; i < Main.maxNPCs && _doubles < Doubles.Length; i++)
        {
            NPC other = Main.npc[i];
            if (!other.active || other.type != NPCID.CultistBossClone || other.ai[3] != npc.whoAmI || !States[i].Active)
                continue;
            DoubleAt[_doubles] = other.position;
            Doubles[_doubles++] = i;
            if (!calls)
                other.position.X = Main.LocalPlayer.Center.X - Flat(goal - States[i].Pos) * 16f - other.width / 2f;
        }
    }

    // A shot of one of his likenesses, out of that one's plane.
    private static bool PlaceDoubleShot(NPC npc, Projectile p, out float z, out float vz)
    {
        z = vz = 0f;
        if (npc.type != NPCID.CultistBoss || p.type != ProjectileID.CultistBossFireBallClone)
            return false;
        Vector2 from = p.Center - new Vector2(npc.direction * 30f, 12f);
        for (int i = 0; i < _doubles; i++)
        {
            NPC other = Main.npc[Doubles[i]];
            if (Vector2.DistanceSquared(other.Center, from) > 4f)
                continue;
            Vector3 stands = States[other.whoAmI].Pos, to = TerrariumSystem.Player.Position - stands;
            float flat = MathF.Max(Flat(to), 0.01f), hx = to.X / flat, hz = to.Z / flat, along = p.velocity.X;
            p.position.X = stands.X * 16f + hx * npc.direction * 30f - p.width / 2f;
            z = Math.Clamp(stands.Z + hz * npc.direction * 30f / 16f, 0f, World3D.Depth - 0.01f);
            p.velocity.X = along * hx;
            vz = along * hz;
            return true;
        }
        return false;
    }

    private static void Gather(NPC npc)
    {
        ref MobState s = ref States[npc.whoAmI];
        Vector3 goal = TerrariumSystem.Player.Position, to = goal - s.Pos;
        float steps = npc.ai[1] / 2f, side = to.X * s.HeadingX + to.Z * s.HeadingZ < 0f ? 1f : -1f;
        Vector3 back = new Vector3(s.HeadingX, 0f, s.HeadingZ) * side, across = new(-back.Z, 0f, back.X);
        int count = _doubles + 1, even = count % 2 == 0 ? 1 : 0;
        for (int i = 0; i < count; i++)
        {
            NPC each = i == 0 ? npc : Main.npc[Doubles[i - 1]];
            float angle = count == 1 ? 0f : (i + even + 1) / 2 * MathHelper.TwoPi * 0.4f / count * (i % 2 == 1 ? -1f : 1f);
            (float sin, float cos) = MathF.SinCos(angle);
            (float lean, float rise) = MathF.SinCos(FanLean);
            Vector3 spot = goal + Vector3.Up * ((Player3D.Height - each.height / 16f) / 2f) + across * (FanWide * sin)
                + (Vector3.Up * rise + back * lean) * (FanHigh * cos);
            spot.Z = Math.Clamp(spot.Z, 2f, World3D.Depth - 2f);
            ref MobState e = ref States[each.whoAmI];
            e.Vel = (spot - e.Pos) * (60f / steps);
            if (npc.whoAmI >= each.whoAmI) // its turn this tick is over
                e.Pos -= e.Vel / 60f;
        }
    }

    // Vanilla fans his lights out within the plane, one over the other as the player sees them. They
    // go out to the sides of the player instead, by as much, and each curves in a plane of its own.
    private static void FanLight(NPC light)
    {
        ref MobState s = ref States[light.whoAmI];
        Vector3 to = PlayerPx(TerrariumSystem.Player) - CenterPx(s, light);
        float along = to.X * s.HeadingX + to.Z * s.HeadingZ, speed = light.velocity.Length();
        (float sin, float cos) = MathF.SinCos(MathF.Atan2(light.velocity.Y, light.velocity.X) - MathF.Atan2(to.Y, along));
        Vector3 way = Vector3.Normalize(to) * cos + new Vector3(-s.HeadingZ, 0f, s.HeadingX) * sin;
        float run = MathF.Max(Flat(way), 0.01f);
        (s.HeadingX, s.HeadingZ) = (way.X / run, way.Z / run);
        (light.ai[2], light.ai[3]) = (run * speed, way.Y * speed); // it starts from these
        s.Vel = new Vector3(way.X, -way.Y, way.Z) * (speed * PxTick);
    }

    // Vanilla looks for room for it on the 2D map.
    private static void PlaceDoom(NPC doom)
    {
        Vector2 tile = default;
        ref MobState s = ref States[doom.whoAmI];
        if (TeleportAround(doom, ref tile, 20, 7, 2, true))
            s.Pos = s.Spot;
    }

    // ---- the Phantasm Dragon: its head swung, its body pulled along behind it as any worm's ----

    private static void SwingDragon(On_NPC.orig_VanillaAI orig, NPC npc)
    {
        ref MobState s = ref States[npc.whoAmI];
        int ahead = (int)npc.ai[1];
        if (npc.type == NPCID.CultistDragonHead || ahead <= 0)
        {
            SwingBoss(orig, npc);
            if (s.Vel.LengthSquared() > 0.01f)
                s.DashDir = Vector3.Normalize(s.Vel);
            return;
        }
        Vector2 stood = npc.position, real = HoldPlane(npc, s.Pos, npc.Center.X, 1f, 0f);
        try { orig(npc); }
        finally { LeavePlane(real); }
        npc.position = stood;
        if (npc.active)
            MoveWorm(ref s, npc, PullSegment(ref s, npc, CenterPx(s, npc), ahead, 36));
    }

    // Only the head flies by its speed; the rest has been pulled along already.
    private static void MoveDragon(ref MobState s, NPC npc, float dt)
    {
        s.Pos += s.Vel * dt;
        s.OnGround = false;
        if (npc.type == NPCID.CultistDragonHead)
            npc.rotation = MathF.Atan2(-s.DashDir.Y, s.DashDir.X) + 1.57f;
    }

    // ---- drawing ----

    // As vanilla has them (Main.DrawNPCDirect_Inner), with what he leaves behind as he moves and as
    // he fades out.
    public static void DrawCultist(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, Texture2D tex, Rectangle frame, Vector3 right, Color light)
    {
        Vector3 eye = Matrix.Invert(effect.View).Translation, center = GetWorldCenter(npc);
        Color shade = npc.GetAlpha(light);
        if (npc.type == NPCID.AncientDoom)
        {
            Upright(center, right, eye, frame, tex.Width, tex.Height, npc.scale / 32f, 0f, shade, Quads);
            DrawSolid(gd, effect, tex, 6);
            return;
        }
        if (npc.type == NPCID.AncientLight)
        {
            DrawLight(gd, effect, npc, tex, right, eye);
            return;
        }
        SideQuad(npc, false, eye, frame, tex.Width, tex.Height, shade, Quads);
        if (!IsCultist(npc))
        {
            DrawSolid(gd, effect, tex, 6);
            return;
        }
        for (int i = 0; i < 6; i++) // his feet, not the middle of his robes, are on the ground
            Quads[i].Position.Y += (frame.Height - npc.height) * npc.scale / 32f;
        ref MobState s = ref States[npc.whoAmI];
        bool fades = npc.ai[0] == 5f && npc.ai[1] < 30f;
        if ((fades || npc.ai[0] == 1f) && TextureAssets.Extra[ExtrasID.CultistBossShadow] is { IsLoaded: true } outline)
        {
            int count = fades ? 4 : 2;
            float gone = fades ? (1f - MathF.Cos(npc.ai[1] / 30f * MathF.PI)) / 2f : 0f;
            Rectangle part = outline.Value.Bounds;
            part.Height /= 2;
            for (int i = 0; i < count; i++)
            {
                (float sin, float cos) = MathF.SinCos(i * MathHelper.TwoPi / count);
                Vector3 off = fades ? (right * cos + Vector3.Up * sin) * (gone * 70f / 16f) : s.Vel * (-(1 + 2 * i) / 60f);
                Color faint = fades ? shade * (1f - gone) : npc.GetAlpha(Color.Lerp(light, Color.White, 0.5f)) * ((3 - 2 * i) / 4f);
                Ghosts[i] = (off, faint);
            }
            for (int i = 0; i < 6; i++)
                Ghost[i] = Quads[i];
            Vector2 size = new(part.Width / (float)outline.Value.Width, part.Height / (float)outline.Value.Height);
            for (int k = 0; k < count; k++)
            {
                for (int i = 0; i < 6; i++)
                    Quads[i] = new(Ghost[i].Position + Ghosts[k].Off, Ghosts[k].Shade, new Vector2(Ghost[i].TextureCoordinate.X > 0.5f ? size.X : 0f,
                        Ghost[i].Position.Y > center.Y ? 0f : size.Y));
                Draw(gd, effect, outline.Value, 6);
            }
            for (int i = 0; i < 6; i++)
                Quads[i] = Ghost[i];
        }
        DrawSolid(gd, effect, tex, 6);
    }

    private static readonly (Vector3 Off, Color Shade)[] Ghosts = new (Vector3, Color)[4];
    private static readonly VertexPositionColorTexture[] Ghost = new VertexPositionColorTexture[6];

    private static void DrawLight(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, Texture2D tex, Vector3 right, Vector3 eye)
    {
        const int tail = 10;
        CompareFunction test = effect.AlphaFunction;
        DepthStencilState depth = gd.DepthStencilState;
        effect.AlphaFunction = CompareFunction.Always; // light adds up: it has no alpha
        gd.DepthStencilState = DepthStencilState.DepthRead;
        Vector3 center = GetWorldCenter(npc), step = States[npc.whoAmI].Vel / 60f;
        for (int i = tail - 1; i >= 0; i--)
        {
            float old = i / (float)tail;
            Color faint = Color.White * (1f - old);
            faint.A = (byte)(faint.A * old);
            Upright(center - step * i, right, eye, tex.Bounds, tex.Width, tex.Height, npc.scale * MathHelper.Lerp(0.8f, 0.3f, old) / 32f, 0f, faint, Quads);
            Draw(gd, effect, tex, 6);
        }
        if (TextureAssets.Extra[ExtrasID.AncientLight] is { IsLoaded: true } shine)
        {
            Upright(center, right, eye, shine.Value.Bounds, shine.Value.Width, shine.Value.Height, npc.scale / 32f, 0f, new Color(255, 255, 255, 0), Quads);
            Draw(gd, effect, shine.Value, 6);
        }
        effect.AlphaFunction = test;
        gd.DepthStencilState = depth;
    }

    // Its side toward the eye, its legs down. Flying straight at the eye it still shows some of it.
    internal static int DragonQuad(NPC npc, Vector3 right, Vector3 eye, Rectangle frame, int width, int height, Color shade,
        VertexPositionColorTexture[] into)
    {
        const float most = 0.8f; // of its length toward the eye
        Vector3 center = GetWorldCenter(npc), along = States[npc.whoAmI].DashDir, to = Vector3.Normalize(eye - center);
        if (along.LengthSquared() < 0.5f)
            along = Vector3.Up;
        float at = Vector3.Dot(along, to);
        Vector3 aside = along - to * at;
        aside = aside.LengthSquared() > 1e-4f ? Vector3.Normalize(aside) : right;
        if (MathF.Abs(at) > most)
            along = to * (MathF.Sign(at) * most) + aside * MathF.Sqrt(1f - most * most);
        Vector3 down = Vector3.Normalize(Vector3.Cross(along, to));
        float scale = npc.scale / 32f;
        Picture(center, (down.Y > 0f ? -down : down) * (frame.Width * scale), along * (frame.Height * scale), frame, width, height, shade, into);
        return 6;
    }

    public static void DrawDragon(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, Texture2D tex, Rectangle frame, Vector3 right, Color shade)
        => DrawSolid(gd, effect, tex, DragonQuad(npc, right, Matrix.Invert(effect.View).Translation, frame, tex.Width, tex.Height, shade, Quads));
}
