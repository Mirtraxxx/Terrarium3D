using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;

namespace Terrarium3D;

// Golem: vanilla's AI, swung (Enemy3D.Swung.cs). The body and the head fight in the plane to the
// player. The fists hang at the body's sides, whichever way it faces: they return in the plane to
// their shoulder, and fly in the one they were thrown in.
public static partial class Enemy3D
{
    internal static bool IsGolemPart(NPC npc)
        => npc.type is NPCID.Golem or NPCID.GolemHead or NPCID.GolemHeadFree || IsGolemFist(npc);

    internal static bool IsGolemFist(NPC npc) => npc.type is NPCID.GolemFistLeft or NPCID.GolemFistRight;

    private static NPC Colossus
        => NPC.golemBoss >= 0 && Main.npc[NPC.golemBoss] is { active: true, type: NPCID.Golem } golem && States[golem.whoAmI].Active ? golem : null;

    // Where a part sits on the body, px from its middle: to its left as one faces it, and down.
    private static Vector2 Seat(NPC part) => part.type switch
    {
        NPCID.GolemFistLeft => new Vector2(-84f, -9f) * part.scale,
        NPCID.GolemFistRight => new Vector2(78f, -9f) * part.scale,
        _ => new Vector2(-3f, -57f) * part.scale,
    };

    private static Vector3 SeatPx(NPC part, NPC body)
    {
        ref MobState b = ref States[body.whoAmI];
        Vector2 seat = Seat(part);
        return CenterPx(b, body) + Side(b.Yaw) * seat.X + Vector3.UnitY * seat.Y;
    }

    private static bool Sits(NPC part, NPC body)
        => part.type == NPCID.GolemHead || IsGolemFist(part) && part.ai[0] is 0f or 1f
            && Vector3.DistanceSquared(CenterPx(States[part.whoAmI], part), SeatPx(part, body)) < 26f * 26f;

    // What sits on the body goes where it went, this very tick, whichever of them moved first.
    private static void SeatGolem()
    {
        if (Colossus is not { } body)
            return;
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC npc = Main.npc[i];
            ref MobState s = ref States[i];
            if (!npc.active || !s.Active || !Sits(npc, body))
                continue;
            Vector3 seat = SeatPx(npc, body) / 16f;
            s.Pos = new Vector3(seat.X, -seat.Y - npc.height / 32f, seat.Z);
            s.Vel = Vector3.Zero;
            s.OnGround = s.CollideX = s.CollideY = false;
            SyncBack(npc, s);
        }
    }

    // Runs vanilla's AI with the body where, from this plane, its seat for this part is.
    private static void RunSeated(On_NPC.orig_VanillaAI orig, NPC npc, NPC body, Vector3 seat, Vector2 real)
    {
        Vector2 at = body.position, speed = body.velocity;
        body.position.X = SwungX(seat.X / 16f, seat.Z / 16f) - Seat(npc).X - body.width / 2f;
        body.velocity = Vector2.Zero;
        try { RunSwung(orig, npc, real); }
        finally { (body.position, body.velocity) = (at, speed); }
    }

    private static void SwingGolemHead(On_NPC.orig_VanillaAI orig, NPC npc, NPC body)
    {
        ref MobState s = ref States[npc.whoAmI];
        Vector2 real = EnterPlane(npc, s.Pos, npc.Center.X, ref s.HeadingX, ref s.HeadingZ);
        RunSeated(orig, npc, body, CenterPx(s, npc), real);
        s.Yaw = States[body.whoAmI].Yaw;
    }

    private static void SwingFist(On_NPC.orig_VanillaAI orig, NPC npc, NPC body)
    {
        ref MobState s = ref States[npc.whoAmI];
        ref MobState b = ref States[body.whoAmI];
        Player player = Main.LocalPlayer;
        bool flies = npc.ai[0] == 2f;
        Vector3 center = CenterPx(s, npc), seat = SeatPx(npc, body);
        if (!flies)
        {
            Vector3 way = seat - center;
            float flat = Flat(way);
            if (flat < 1f)
                (way, flat) = (Side(b.Yaw), 1f);
            (s.HeadingX, s.HeadingZ) = (way.X / flat, way.Z / flat);
        }
        Vector2 real = HoldPlane(npc, s.Pos, npc.Center.X, s.HeadingX, s.HeadingZ);
        if (!flies) // which fist it throws goes by the side of the body the player is on in its plane
        {
            Vector3 to = PlayerPx(TerrariumSystem.Player) - CenterPx(b, body);
            player.position.X = npc.Center.X - Seat(npc).X + to.X * b.HeadingX + to.Z * b.HeadingZ - player.width / 2f;
        }
        npc.collideX = s.CollideX;
        npc.collideY = s.CollideY;
        RunSeated(orig, npc, body, seat, real);
        s.Yaw = b.Yaw;
        if (npc.ai[0] == 2f && !flies)
        {
            Vector3 to = PlayerPx(TerrariumSystem.Player) - center;
            float flat = Flat(to);
            if (flat > 1f)
                (s.HeadingX, s.HeadingZ) = (to.X / flat, to.Z / flat);
            to *= npc.velocity.Length() * PxTick / MathF.Max(to.Length(), 0.01f);
            s.Vel = new Vector3(to.X, -to.Y, to.Z);
            npc.velocity = new Vector2(flat, to.Y); // for the way it turns
        }
        else
            s.Vel = SwungBack(npc.velocity);
    }

    // The two beams come out of its two eyes, side by side as it looks at the player.
    private static bool PlaceGaze(NPC npc, Projectile p, out float z, out float vz)
    {
        z = vz = 0f;
        if (p.type != ProjectileID.EyeBeam || npc.type != NPCID.GolemHeadFree && (npc.type != NPCID.GolemHead || npc.localAI[1] != 0f))
            return false;
        float speed = p.velocity.Length(), aside = p.Center.X - p.velocity.X * 3f - npc.Center.X;
        Vector3 at = CenterPx(States[npc.whoAmI], npc) + new Vector3(-_hz, 0f, _hx) * aside;
        at.Y = p.Center.Y - p.velocity.Y * 3f;
        Vector3 way = PlayerPx(TerrariumSystem.Player) - at;
        way *= speed / MathF.Max(way.Length(), 0.01f);
        at += way * 3f;
        p.Center = new Vector2(at.X, at.Y);
        p.velocity = new Vector2(way.X, way.Y);
        z = Math.Clamp(at.Z / 16f, 0f, World3D.Depth - 0.01f);
        vz = way.Z;
        return true;
    }

    // ---- drawing: vanilla's pictures and lights (Main.DrawNPCDirect_Inner) ----

    private static readonly Texture2D[] HeadLights = new Texture2D[2];

    // Its lights are small pictures of their own. Here they are put on a sheet laid out as the head's is.
    private static Texture2D LightsOf(GraphicsDevice gd, NPC npc, Texture2D sheet)
    {
        bool free = npc.type == NPCID.GolemHeadFree;
        ref Texture2D lights = ref HeadLights[free ? 1 : 0];
        if (lights is { IsDisposed: false } && lights.Width == sheet.Width && lights.Height == sheet.Height)
            return lights;
        if (TextureAssets.Golem[1] is not { IsLoaded: true, Value: var front } || TextureAssets.Golem[2] is not { IsLoaded: true, Value: var side }
            || TextureAssets.Extra[ExtrasID.GolemLights5] is not { IsLoaded: true, Value: var brow })
            return null;
        var all = new Color[sheet.Width * sheet.Height];
        void Put(Texture2D from, int row, int rows, int x, int y)
        {
            var part = new Color[from.Width * (from.Height / rows)];
            from.GetData(0, new Rectangle(0, row * (from.Height / rows), from.Width, from.Height / rows), part, 0, part.Length);
            for (int i = 0; i < part.Length; i++)
            {
                int to = (y + i / from.Width) * sheet.Width + x + i % from.Width;
                if (part[i].A > 0 && x + i % from.Width < sheet.Width && to < all.Length)
                    all[to] = part[i];
            }
        }
        int frames = free ? 2 : 6, tall = sheet.Height / frames;
        for (int i = 0; i < frames; i++)
        {
            if (i < 2)
                Put(brow, free ? i : 0, 2, 0, i * tall);
            if (i < 2)
                Put(front, 0, 2, 36, i * tall + 52);
            else
                Put(side, i < 4 ? 0 : 2, 4, i < 4 ? 82 : 18, i * tall + 51);
        }
        lights?.Dispose();
        lights = new Texture2D(gd, sheet.Width, sheet.Height);
        lights.SetData(all);
        return lights;
    }

    internal static void DisposeHeadLights()
    {
        for (int i = 0; i < HeadLights.Length; i++)
        {
            HeadLights[i]?.Dispose();
            HeadLights[i] = null;
        }
    }

    // The attached head's pictures: the front, from behind too, and its two sides.
    internal static int HeadPose(Vector3 faces, Vector3 toEye, Vector3 right)
    {
        float front = Vector3.Dot(faces, toEye) / MathF.Max(Flat(toEye), 0.01f);
        return MathF.Abs(front) > 0.6f ? 0 : Vector3.Dot(faces, right) > 0f ? 2 : 4;
    }

    public static void DrawGolem(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, Texture2D tex, Rectangle frame, Vector3 right, Color shade)
    {
        Vector3 eye = Matrix.Invert(effect.View).Translation, center = GetWorldCenter(npc);
        if (IsGolemFist(npc))
        {
            DrawFist(gd, effect, npc, tex, eye, shade);
            return;
        }
        int tall = tex.Height / Main.npcFrameCount[npc.type], pose = frame.Y / tall;
        Vector3 faces = Ahead(npc);
        if (npc.type == NPCID.GolemHead)
            pose = pose % 2 + HeadPose(faces, eye - center, right);
        frame = new Rectangle(0, pose * tall, tex.Width, tall);
        float scale = npc.scale / 32f;
        Vector3 middle = GetWorldBottom(npc) + Vector3.Up * (tall * scale - 0.25f);
        Upright(middle, right, eye, frame, tex.Width, tex.Height, scale, 0f, shade, Quads);
        Lift(6);
        if (npc.type != NPCID.GolemHead || pose < 2)
            TurnQuads(Quads, 6, center, Outward(Quads, eye), faces);
        Texture2D lights = Main.getGoodWorld || npc.alpha > 0 ? null
            : npc.type == NPCID.Golem ? TextureAssets.Golem[3] is { IsLoaded: true, Value: var body } ? body : null : LightsOf(gd, npc, tex);
        var shine = new Color(Main.mouseTextColor, Main.mouseTextColor, Main.mouseTextColor);
        DrawSolid(gd, effect, tex, 6, lights: lights, shine: shine);
        if (npc.type != NPCID.GolemHeadFree || Main.getGoodWorld || TextureAssets.Extra[ExtrasID.GolemLights4] is not { IsLoaded: true, Value: var fire })
            return;
        var flame = new Rectangle(0, ((int)npc.frameCounter / 4 * 2 + pose) % 8 * (fire.Height / 8), fire.Width, fire.Height / 8);
        Upright(middle, right, eye, flame, fire.Width, fire.Height, scale, 0f, shine, Quads);
        TurnQuads(Quads, 6, center, Outward(Quads, eye), faces);
        DrawSolid(gd, effect, fire, 6);
    }

    // Its knuckles first: out from the shoulder, at the player before it is thrown, and then the way it flies.
    private static void DrawFist(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, Texture2D tex, Vector3 eye, Color shade)
    {
        Vector3 center = GetWorldCenter(npc), points = Gaze[npc.whoAmI];
        bool left = npc.type == NPCID.GolemFistLeft;
        if (Colossus is { } body)
        {
            Vector3 side = Side(States[body.whoAmI].Yaw), shoulder = GetWorldCenter(body) + side * ((left ? -70f : 66f) * npc.scale / 16f) + Vector3.Up * (7f * npc.scale / 16f);
            if (TextureAssets.Chain21 is { IsLoaded: true } chain && Vector3.DistanceSquared(center, shoulder) > 2f)
                DrawRope(gd, effect, chain.Value, shoulder, center, npc.scale, shade);
            Vector3 way = npc.ai[0] == 2f ? States[npc.whoAmI].Vel
                : npc.ai[0] == 1f ? TerrariumSystem.Player.Position + Vector3.Up * (Player3D.Height / 2f) - center
                : Sits(npc, body) ? side * (left ? -1f : 1f) : center - shoulder;
            if (way.LengthSquared() > 0.01f)
                points = Gaze[npc.whoAmI] = TurnTo(points, Vector3.Normalize(way), Vector3.Up, 0.3f);
        }
        if (points == Vector3.Zero)
            points = Vector3.UnitX;
        Vector3 up = Vector3.Cross(points, eye - center);
        up = up.LengthSquared() > 1e-3f ? Vector3.Normalize(up) : Vector3.Up;
        if (up.Y < 0f)
            up = -up;
        void Put(Vector3 at, float scale, Color color)
            => Picture(at, points * ((left ? -1f : 1f) * tex.Width * scale / 32f), up * (tex.Height * scale / 32f), tex.Bounds, tex.Width, tex.Height, color, Quads);
        Put(center, npc.scale, shade);
        DrawSolid(gd, effect, tex, 6);
        if (npc.ai[0] is not (1f or 2f))
            return;
        CompareFunction test = effect.AlphaFunction;
        DepthStencilState depth = gd.DepthStencilState;
        effect.AlphaFunction = CompareFunction.Always; // light adds up: it has no alpha
        gd.DepthStencilState = DepthStencilState.DepthRead;
        float clear = Clearness(eye, TerrariumSystem.Player.Position, Vector3.Distance(eye, center));
        for (int i = 0; i < 3; i++)
        {
            float near = npc.ai[0] == 1f ? Math.Clamp((npc.ai[1] - i * 5f) / 15f, 0f, 1f) : 1f;
            float strong = (npc.ai[0] == 1f ? near : Math.Clamp(1f - npc.ai[1] / 30f, 0f, 1f)) * clear;
            if (strong <= 0f)
                continue;
            Put(center, npc.scale * MathHelper.Lerp(2f, 1.1f + 0.1f * i, near), new Color(255, 255, 255, 0) * strong);
            Draw(gd, effect, tex, 6);
            if (npc.ai[0] == 1f || i == 0)
                continue;
            Put(center - States[npc.whoAmI].Vel * (i * 2f / 60f), npc.scale, new Color(255, 255, 255, 0) * (strong * (1f - i / 3f)));
            Draw(gd, effect, tex, 6);
        }
        effect.AlphaFunction = test;
        gd.DepthStencilState = depth;
    }
}
