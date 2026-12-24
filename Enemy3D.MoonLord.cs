using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;

namespace Terrarium3D;

// The Moon Lord: vanilla's AI, swung (Enemy3D.Swung.cs). In 2D the player fights in front of a body
// painted on the sky behind them. Here it stands off from them in depth, facing them, where its arms
// have all the length of the world to spread in. Head and hands keep to the plane across its chest,
// and what they shoot is aimed from there. The eyes that come loose hunt in the plane to the player.
public static partial class Enemy3D
{
    private const float HeadUp = 400f; // px from the core to the eye in its head
    private const float MouthDown = 216f; // and from there to its mouth
    private const float ArmBone = 340f;

    internal static bool IsMoonPart(NPC npc) => npc.type is NPCID.MoonLordCore or NPCID.MoonLordHead or NPCID.MoonLordHand
        or NPCID.MoonLordFreeEye or NPCID.MoonLordLeechBlob;

    private static NPC CoreOf(NPC part)
        => part.ai[3] >= 0f && part.ai[3] < Main.maxNPCs && Main.npc[(int)part.ai[3]] is { active: true, type: NPCID.MoonLordCore } core
            && States[core.whoAmI].Active ? core : null;

    private static void SwingMoonLord(On_NPC.orig_VanillaAI orig, NPC npc)
    {
        Player body = Main.LocalPlayer;
        Vector2 speed = body.velocity;
        try
        {
            if (npc.type == NPCID.MoonLordCore)
                SwingCore(orig, npc);
            else if (npc.type == NPCID.MoonLordLeechBlob)
                SwingBlob(orig, npc);
            else if (npc.type == NPCID.MoonLordFreeEye)
                SwingFreeEye(orig, npc);
            else if (CoreOf(npc) is not { } core)
                orig(npc); // it goes with the body
            else if (npc.type == NPCID.MoonLordHead)
                SwingMoonHead(orig, npc, core);
            else
                SwingMoonHand(orig, npc, core);
        }
        finally { body.velocity = speed; }
    }

    // ---- the body ----

    // Where it wants its core, tiles: off to the side of the player with more room, until that runs out.
    private static Vector3 StandOff(ref MobState s)
    {
        float far = Math.Min(20f, World3D.Depth * 0.21f), rim = World3D.Depth / 6f;
        Vector3 goal = TerrariumSystem.Player.Position + Vector3.Up * (Player.defaultHeight / 32f);
        float z = goal.Z + s.BossPhase * far;
        if (s.BossPhase == 0 || z < rim || z > World3D.Depth - rim)
            s.BossPhase = goal.Z < World3D.Depth / 2f ? 1 : -1;
        goal.Z += s.BossPhase * far;
        return goal;
    }

    // Vanilla holds the core below the player, whom it leaves room behind the ground. Here that would
    // bury it: how far up to look for them instead, px.
    private static float AboveGround(Vector3 goal)
    {
        const float below = 130f / 16f, clear = 6f;
        int x = (int)MathF.Floor(goal.X), z = (int)MathF.Floor(goal.Z), y = (int)MathF.Floor(-goal.Y), top = y;
        if (World3D.IsSolid(x, y, z))
            while (top > y - 24 && World3D.IsSolid(x, top - 1, z))
                top--;
        else
            while (top < y + 16 && !World3D.IsSolid(x, top, z))
                top++;
        return MathF.Max(0f, -goal.Y + below - (top - clear)) * 16f;
    }

    private static void SwingCore(On_NPC.orig_VanillaAI orig, NPC npc)
    {
        ref MobState s = ref States[npc.whoAmI];
        Vector3 goal = StandOff(ref s), to = goal - s.Pos;
        float flat = Flat(to);
        bool drifts = npc.ai[0] is -1f or 2f or 3f;
        if (drifts) // to one side as it dies or leaves; or it is about to grow its hands, on either side
        {
            Vector3 side = Side(s.Yaw);
            (s.HeadingX, s.HeadingZ) = (side.X, side.Z);
        }
        else if (flat > 0.1f || s.HeadingX == 0f && s.HeadingZ == 0f)
            (s.HeadingX, s.HeadingZ) = flat > 0.1f ? (to.X / flat, to.Z / flat) : (1f, 0f);
        Vector2 real = HoldPlane(npc, s.Pos, npc.Center.X, s.HeadingX, s.HeadingZ);
        Player body = Main.LocalPlayer;
        body.position = new Vector2(npc.Center.X + (drifts ? 0f : flat * 16f) - body.width / 2f, real.Y - AboveGround(goal));
        Vector2 stood = npc.position;
        RunSwung(orig, npc, real);
        if (Vector2.DistanceSquared(npc.position, stood) > 48f * 48f) // left behind, it comes to them, with all its parts
        {
            Vector3 at = Unswung(npc.Center.X, npc.Bottom.Y), step = at - s.Pos;
            s.Pos = at;
            for (int i = 0; i < Main.maxNPCs; i++)
                if (Main.npc[i] is { active: true, type: NPCID.MoonLordHand or NPCID.MoonLordHead or NPCID.MoonLordFreeEye } part
                    && part.ai[3] == npc.whoAmI && States[i].Active)
                {
                    States[i].Pos += step;
                    SyncBack(part, States[i]);
                }
        }
        KeepAcross(ref s, npc.velocity, 0.9f);

        // It never turns so far that a hand would reach out of the world.
        Vector3 me = TerrariumSystem.Player.Position - s.Pos;
        float ahead = s.BossPhase > 0 ? 0f : MathF.PI;
        float turn = MathHelper.WrapAngle(YawFromVector(me.X, me.Z) - ahead);
        TurnToward(ref s.Yaw, ahead + Math.Clamp(turn, -0.5f, 0.5f), 1f, Tick);
    }

    // The eye in its head stays right above the core, and a sphere that is still growing with what
    // grows it, whichever of them moved first.
    private static void SeatMoonLord()
    {
        int i = NPC.FindFirstNPC(NPCID.MoonLordCore);
        if (i < 0)
            return;
        for (int k = 0; k < Main.maxNPCs; k++)
            if (Main.npc[k] is { active: true, type: NPCID.MoonLordHead } head && States[k].Active && CoreOf(head) is { } core)
            {
                SeatHead(ref States[k], head, core);
                SyncBack(head, States[k]);
            }
        for (int k = 0; k < Main.maxProjectiles; k++)
            if (Main.projectile[k] is { active: true, type: ProjectileID.PhantasmalSphere } p && p.ai[0] is >= 0f and < 30f)
                Projectile3D.Hang(p, GetZ(Main.npc[(int)p.ai[1]]) - Projectile3D.GetVz(p) / 16f, Vector3.Zero);
    }

    private static void SeatHead(ref MobState s, NPC head, NPC core)
    {
        ref MobState c = ref States[core.whoAmI];
        s.Pos = c.Pos + Vector3.Up * (core.height / 32f + HeadUp / 16f - head.height / 32f);
        s.Vel = Vector3.Zero;
        s.Yaw = c.Yaw;
    }

    // Runs the AI of a part with the core where it is as this plane shows it.
    private static void RunBeside(On_NPC.orig_VanillaAI orig, NPC npc, NPC core, Vector2 real)
    {
        ref MobState c = ref States[core.whoAmI];
        Vector2 at = core.position;
        core.position.X = SwungX(c.Pos.X, c.Pos.Z) - core.width / 2f;
        SeePlayerSpeed();
        try { RunSwung(orig, npc, real); }
        finally { core.position = at; }
    }

    // As fast as the player moves in the plane that was entered.
    private static void SeePlayerSpeed()
    {
        Vector3 v = PlayerSpeed;
        Main.LocalPlayer.velocity = new Vector2(v.X * _hx + v.Z * _hz, v.Y);
    }

    private static void SwingMoonHead(On_NPC.orig_VanillaAI orig, NPC npc, NPC core)
    {
        ref MobState s = ref States[npc.whoAmI];
        SeatHead(ref s, npc, core);
        Vector3 to = TerrariumSystem.Player.Position - s.Pos, side = Side(s.Yaw);
        float flat = MathF.Max(Flat(to), 0.01f);
        Vector3 plane = npc.ai[0] == 1f ? to / flat : side; // its ray sweeps through the player
        Vector2 real = HoldPlane(npc, s.Pos, npc.Center.X, plane.X, plane.Z);
        RunBeside(orig, npc, core, real);
        TurnFigure(npc, ref s, ProjectileID.PhantasmalDeathray, to / flat, 0.008f);
    }

    private static void SwingMoonHand(On_NPC.orig_VanillaAI orig, NPC npc, NPC core)
    {
        ref MobState s = ref States[npc.whoAmI];
        ref MobState c = ref States[core.whoAmI];
        Vector3 side = Side(c.Yaw);
        (s.HeadingX, s.HeadingZ) = (side.X, side.Z);
        Vector2 real = HoldPlane(npc, s.Pos, npc.Center.X, side.X, side.Z), stood = npc.position;
        RunBeside(orig, npc, core, real);
        if (npc.position != stood) // kept from its own chest
            s.Pos = Unswung(npc.Center.X, npc.Bottom.Y);
        if (npc.ai[0] == 2f)
            ThrowSpheres(npc, CenterPx(s, npc) - Vector3.UnitY * 350f);
        s.Yaw = c.Yaw;
        ComeBeside(ref s, c, npc.velocity);
    }

    // Vanilla lets go of a hand's spheres all at once, at the player as seen from above it.
    private static void ThrowSpheres(NPC npc, Vector3? from)
    {
        for (int i = 0; i < Main.maxProjectiles; i++)
        {
            Projectile p = Main.projectile[i];
            if (!p.active || p.type != ProjectileID.PhantasmalSphere || p.ai[1] != npc.whoAmI || p.ai[0] != -1f || p.extraUpdates != 0)
                continue; // it hurries from its next tick on
            Vector3 way = new(p.velocity.X * _hx, p.velocity.Y, p.velocity.X * _hz);
            if (from is { } above)
            {
                way = PlayerPx(TerrariumSystem.Player) - above;
                way *= p.velocity.Length() / MathF.Max(way.Length(), 0.01f);
            }
            Projectile3D.Throw(p, way);
        }
    }

    // ---- the loose eyes ----

    // How long it has been at what it does now.
    private static float Since(NPC eye)
    {
        float t = eye.ai[1];
        for (int i = 0; i < 10 && t >= NPC.MoonLordAttacksArray2[1, i]; i++)
            t -= NPC.MoonLordAttacksArray2[1, i];
        return t;
    }

    private static void SwingFreeEye(On_NPC.orig_VanillaAI orig, NPC npc)
    {
        ref MobState s = ref States[npc.whoAmI];
        Vector3 v = PlayerSpeed, to = TerrariumSystem.Player.Position - s.Pos;
        float flat = MathF.Max(Flat(to), 0.01f), sign = to.X * s.HeadingX + to.Z * s.HeadingZ < 0f ? -1f : 1f;
        Main.LocalPlayer.velocity = new Vector2((v.X * to.X + v.Z * to.Z) * sign / flat, v.Y);
        SwingBoss(orig, npc);
        ThrowSpheres(npc, null);
        TurnFigure(npc, ref s, ProjectileID.PhantasmalDeathray, new Vector3(s.HeadingX, 0f, s.HeadingZ), 0.008f);
    }

    // ---- what they shoot ----

    private static bool PlacePhantasm(NPC npc, Projectile p, out float z, out float vz)
    {
        z = vz = 0f;
        if (!IsMoonPart(npc))
            return false;
        ref MobState s = ref States[npc.whoAmI];
        if (p.type == ProjectileID.PhantasmalDeathray)
        {
            PlaceInPlane(p, out z, out vz);
            s.DashDir = new Vector3(_hx, 0f, _hz);
            return true;
        }
        if (p.type != ProjectileID.PhantasmalBolt)
            return false;
        // Out of the pupil, at where the player will be.
        Vector3 from = CenterPx(s, npc), way = PlayerPx(TerrariumSystem.Player) + PlayerSpeed * 20f - from;
        Vector2 off = p.Center - npc.Center;
        from += new Vector3(off.X * _hx, off.Y, off.X * _hz);
        way *= p.velocity.Length() / MathF.Max(way.Length(), 0.01f);
        p.Center = new Vector2(from.X, from.Y);
        p.velocity = new Vector2(way.X, way.Y);
        z = Math.Clamp(from.Z / 16f, 0f, World3D.Depth - 0.01f);
        vz = way.Z;
        return true;
    }

    // Vanilla puts a ray at the pupil it comes out of, in its picture: this is where that is.
    internal static void SeatRay(Projectile p, Vector3 heading, out float z)
    {
        NPC npc = Main.npc[(int)p.ai[1]];
        float off = p.Center.X - npc.Center.X;
        p.position.X += off * (heading.X - 1f);
        z = GetZ(npc) + off * heading.Z / 16f;
    }

    // The tongue reaches for the player, then goes back to the mouth: a straight line, either way.
    internal static void ReachOut(On_Projectile.orig_VanillaAI orig, Projectile p, ref float z, ref float vz)
    {
        NPC head = Main.npc[(int)MathF.Abs(p.ai[0]) - 1];
        if (!head.active || !States[head.whoAmI].Active)
        {
            orig(p);
            return;
        }
        Vector3 mouth = CenterPx(States[head.whoAmI], head) + Vector3.UnitY * MouthDown;
        Vector3 to = (p.ai[0] > 0f ? PlayerPx(TerrariumSystem.Player) : mouth) - new Vector3(p.Center.X, p.Center.Y, z * 16f);
        float flat = Flat(to), hx = flat > 0.01f ? to.X / flat : 1f, hz = flat > 0.01f ? to.Z / flat : 0f;
        Vector2 at = head.position, real = HoldPlane(p, new Vector3(p.Center.X / 16f, -p.Bottom.Y / 16f, z), p.Center.X, hx, hz);
        head.position.X = SwungX(mouth.X / 16f, mouth.Z / 16f) - head.width / 2f;
        try { orig(p); }
        finally
        {
            LeavePlane(real);
            head.position = at;
        }
        vz = p.velocity.X * hz;
        p.velocity.X *= hx;
    }

    // What it drinks, on its way up the tongue.
    private static void SwingBlob(On_NPC.orig_VanillaAI orig, NPC npc)
    {
        orig(npc);
        if (!npc.active)
            return;
        ref MobState s = ref States[npc.whoAmI];
        s.Pos = new Vector3(npc.Center.X / 16f, -npc.Bottom.Y / 16f, MathHelper.Lerp(Projectile3D.GetZ(Main.projectile[(int)npc.ai[1]]),
            GetZ(Main.npc[(int)MathF.Abs(npc.ai[0]) - 1]), npc.ai[2] / 90f));
        s.Vel = Vector3.Zero;
    }

    // ---- drawing: vanilla's layers (Main.DrawNPCDirect_Inner), one behind the other ----

    private static Texture2D _chest, _face, _mask; // the two halves of its chest; its face, now and with all shut
    private static int _shown; // which eyelid and mouth are on the face

    internal static void DisposeMoonLord()
    {
        _chest?.Dispose();
        _face?.Dispose();
        _mask?.Dispose();
        _chest = _face = _mask = null;
    }

    private static Color[] Read(Texture2D tex, Rectangle part)
    {
        var pixels = new Color[part.Width * part.Height];
        tex.GetData(0, part, pixels, 0, pixels.Length);
        return pixels;
    }

    // Vanilla draws one half and its mirror image. As two bodies they would be thin where they meet.
    private static Texture2D ChestOf(GraphicsDevice gd)
    {
        if (_chest is { IsDisposed: false })
            return _chest;
        if (Layer(ExtrasID.MoonLordRibs) is not { } half)
            return null;
        Color[] from = Read(half, half.Bounds), all = new Color[from.Length * 2];
        for (int y = 0; y < half.Height; y++)
            for (int x = 0; x < half.Width; x++)
                all[(y * 2 + 1) * half.Width + x] = all[(y * 2 + 1) * half.Width - 1 - x] = from[(y + 1) * half.Width - 1 - x];
        _chest = new Texture2D(gd, half.Width * 2, half.Height);
        _chest.SetData(all);
        return _chest;
    }

    // Its eyelids and its mouth are pictures laid over its head: painted onto it here, so that they
    // follow its shape. The head itself has a hole where the eye shows.
    private static Texture2D FaceOf(GraphicsDevice gd, Texture2D head, int lid, int mouth)
    {
        if (Layer(ExtrasID.MoonLordEyeMouth) is not { } lids || Layer(ExtrasID.MoonLordMouth) is not { } mouths)
            return null;
        void Paint(Texture2D on, Texture2D sheet, int rows, int row, int down)
        {
            Rectangle part = Strip(sheet, rows, Math.Clamp(row, 0, rows - 1));
            var at = new Rectangle((int)FaceOrigin.X - part.Width / 2, (int)FaceOrigin.Y + down - part.Height / 2, part.Width, part.Height);
            if (!on.Bounds.Contains(at))
                return;
            Color[] over = Read(sheet, part), under = Read(head, at);
            for (int i = 0; i < over.Length; i++)
                under[i] = over[i].A > 0 ? over[i] : under[i];
            on.SetData(0, at, under, 0, under.Length);
        }
        if (_face is not { IsDisposed: false })
        {
            Color[] plain = Read(head, head.Bounds);
            _mask = new Texture2D(gd, head.Width, head.Height);
            _mask.SetData(plain);
            Paint(_mask, lids, 4, 3, 4);
            Paint(_mask, mouths, 3, 0, 214);
            _face = new Texture2D(gd, head.Width, head.Height);
            _face.SetData(plain);
            _shown = -1;
        }
        if (_shown != lid * 4 + mouth)
        {
            Paint(_face, lids, 4, lid, 4);
            Paint(_face, mouths, 3, mouth, 214);
            _shown = lid * 4 + mouth;
        }
        return _face;
    }

    private static readonly Vector2 FaceOrigin = new(191f, 130f);

    // A picture as vanilla draws one, `origin` of it at `at` and turned about that, on the plane its chest is in.
    private static void Pose(Vector3 at, Vector3 aside, Texture2D tex, Rectangle part, Vector2 origin, float turn, bool flip, Color shade)
    {
        (float sin, float cos) = MathF.SinCos(turn);
        Vector3 x = aside * cos - Vector3.Up * sin, y = -aside * sin - Vector3.Up * cos;
        Vector3 middle = at + (x * (part.Width / 2f - origin.X) + y * (part.Height / 2f - origin.Y)) / 16f;
        Picture(middle, x * ((flip ? -part.Width : part.Width) / 32f), -y * (part.Height / 32f), part, tex.Width, tex.Height, shade, Quads);
    }

    // A picture with its top along `up`, turned to the eye about that. `origin` px down it is at `at`.
    private static void Stand(Vector3 at, Vector3 up, Vector3 eye, Texture2D tex, Rectangle part, float origin, float scale, Color shade)
    {
        Vector3 across = Vector3.Cross(up, eye - at);
        across = across.LengthSquared() > 1e-4f ? Vector3.Normalize(across) : Vector3.UnitX;
        Picture(at - up * ((part.Height / 2f - origin) * scale / 16f), across * (part.Width * scale / 32f), up * (part.Height * scale / 32f),
            part, tex.Width, tex.Height, shade, Quads);
    }

    private static Vector2 Mirror(Vector2 origin, Texture2D tex, bool flip) => flip ? new Vector2(tex.Width - origin.X, origin.Y) : origin;

    // Both bones of an arm are as long: how a bone at `from` lies, reaching half way to `to`. px, Y down.
    private static float Bend(Vector2 from, Vector2 to, float way)
    {
        Vector2 half = (to - from) / 2f;
        return MathF.Atan2(half.Y, half.X) + MathF.Acos(MathF.Min(1f, half.Length() / ArmBone)) * way - MathHelper.PiOver2;
    }

    public static void DrawMoonLord(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, Texture2D tex, Rectangle frame, Vector3 right, Color light)
    {
        Vector3 eye = Matrix.Invert(effect.View).Translation, center = GetWorldCenter(npc);
        Vector3 faces = Ahead(npc), aside = Side(States[npc.whoAmI].Yaw);
        Color shade = npc.GetAlpha(Color.Lerp(light, Color.White, 0.3f));
        switch (npc.type)
        {
            case NPCID.MoonLordCore:
                DrawChest(gd, effect, npc, tex, frame, center, faces, aside, shade);
                DrawBurst(gd, effect, npc, center + faces * 5f, right, eye);
                break;
            case NPCID.MoonLordHand when CoreOf(npc) is { } core:
                DrawMoonHand(gd, effect, npc, core, tex, frame, center, faces, aside, shade);
                break;
            case NPCID.MoonLordHead:
                DrawMoonHead(gd, effect, npc, tex, center, faces, aside, shade);
                break;
            case NPCID.MoonLordFreeEye:
                DrawFreeEye(gd, effect, npc, tex, frame, center, eye, shade);
                break;
            case NPCID.MoonLordLeechBlob:
                Upright(center, right, eye, frame, tex.Width, tex.Height, npc.scale / 32f, 0f, Color.White, Quads);
                DrawSolid(gd, effect, tex, 6);
                break;
        }
    }

    private const float ChestBack = 4f; // tiles from the core to the middle of its chest
    private static readonly Vector2 Shoulder = new(220f, -60f); // px from the core
    private static readonly Vector2 Wrist = new(0f, 76f); // px from the eye in its hand

    private static Vector2 OnChest(Vector3 at, NPC core, Vector3 aside)
    {
        Vector3 off = (at - GetWorldCenter(core)) * 16f;
        return new Vector2(Vector3.Dot(off, aside), -off.Y);
    }

    private static void DrawChest(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, Texture2D tex, Rectangle frame, Vector3 center,
        Vector3 faces, Vector3 aside, Color shade)
    {
        Vector3 back = center - faces * ChestBack;
        if (Layer(ExtrasID.MoonLordBackarm) is { } arm)
            for (int i = 0; i < Main.maxNPCs; i++)
            {
                NPC hand = Main.npc[i];
                if (!hand.active || hand.type != NPCID.MoonLordHand || hand.ai[3] != npc.whoAmI)
                    continue;
                bool other = hand.ai[2] != 0f;
                float way = other ? 1f : -1f;
                Vector2 from = Shoulder * new Vector2(way, 1f), to = OnChest(GetWorldCenter(hand), npc, aside) + Wrist;
                Pose(back + aside * (from.X / 16f) - Vector3.Up * (from.Y / 16f), aside, arm, arm.Bounds,
                    Mirror(new Vector2(76f, 66f), arm, other), Bend(from, to, way), other, shade);
                DrawSolid(gd, effect, arm, 6, depth: 0.6f);
            }
        if (ChestOf(gd) is { } chest)
        {
            Pose(back, aside, chest, chest.Bounds, new Vector2(chest.Width / 2f, 278f), 0f, false, shade);
            DrawSolid(gd, effect, chest, 6, depth: 0.5f);
        }
        if (Layer(ExtrasID.MoonLordCoreMoss) is { } moss)
        {
            Pose(center, aside, moss, moss.Bounds, new Vector2(112f, 101f), 0f, false, shade);
            DrawSolid(gd, effect, moss, 6);
        }
        Pose(center, aside, tex, frame, frame.Size() / 2f, 0f, false, shade);
        DrawSolid(gd, effect, tex, 6);
    }

    // Vanilla whites out the screen as it appears and as it dies, among blasts. Here the light breaks out of it.
    private static void DrawBurst(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, Vector3 center, Vector3 right, Vector3 eye)
    {
        const int rays = 18, blasts = 6;
        bool dies = npc.ai[0] == 2f;
        float t = npc.ai[1], strong = dies ? 0.3f * Rise(0f, 60f, t) + 0.7f * Rise(400f, 600f, t) : npc.ai[0] < 0f ? MathF.Sin(MathF.PI * Rise(0f, 60f, t)) : 0f;
        if (strong <= 0f || Layer(ExtrasID.SharpTears) is not { } beam)
            return;
        CompareFunction test = effect.AlphaFunction;
        DepthStencilState depth = gd.DepthStencilState;
        effect.AlphaFunction = CompareFunction.Always; // light adds up: it has no alpha
        gd.DepthStencilState = DepthStencilState.DepthRead;
        Vector3 up = Vector3.Normalize(Vector3.Cross(right, center - eye));
        void Ray(Vector3 from, float turn, float length, float wide, Color color)
        {
            (float sin, float cos) = MathF.SinCos(turn);
            Vector3 way = right * cos + up * sin, across = up * cos - right * sin;
            Picture(from, across * wide, way * length, beam.Bounds, beam.Width, beam.Height, color, Quads);
            Draw(gd, effect, beam, 6);
        }
        var light = new Color(190, 255, 240, 0);
        for (int i = 0; i < rays; i++)
        {
            float turn = i * MathF.PI / rays + t * 0.004f * (i % 2 == 0 ? 1f : -1f);
            Ray(center, turn, (12f + 50f * strong) * (0.5f + 0.5f * Hash01(i, 3)), 0.6f + 5f * strong * strong, light * MathF.Min(1f, strong * 1.4f));
        }
        for (int i = 0; dies && t > 60f && i < blasts; i++)
        {
            float age = t / 24f + i / (float)blasts, size = age % 1f;
            int seed = (int)age * blasts + i;
            Vector3 at = center + right * ((Hash01(seed, 5) - 0.5f) * 44f) + up * ((Hash01(seed, 9) - 0.4f) * 44f);
            for (int k = 0; k < 4; k++)
                Ray(at, k * MathHelper.PiOver4 + Hash01(seed, 13), (k % 2 == 0 ? 7f : 4f) * MathF.Sqrt(size), 1.2f * (1f - size), light * (1f - size));
        }
        effect.AlphaFunction = test;
        gd.DepthStencilState = depth;
    }

    // The eye in a hand or in its head, or the maw that is left of it.
    private static void DrawSocket(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, Vector3 center, Vector3 faces, Vector3 aside,
        int white, Vector2 origin, Vector2 reach, Vector2 off, bool flip, Color shade)
    {
        if (npc.ai[0] < 0f)
        {
            if (Layer(ExtrasID.MoonLordHandMouth) is { } maw)
            {
                Pose(center, aside, maw, Strip(maw, 4, (int)npc.ai[1] / 8), new Vector2(maw.Width / 2f, maw.Height / 8f), npc.rotation, flip, shade);
                DrawSolid(gd, effect, maw, 6, depth: 0.4f);
            }
            return;
        }
        if (Layer(white) is not { } ball || Layer(ExtrasID.MoonLordEye) is not { } pupil)
            return;
        Pose(center, aside, ball, ball.Bounds, Mirror(origin, ball, flip), npc.rotation, flip, shade);
        DrawSolid(gd, effect, ball, 6, depth: 0.5f);
        (float sin, float cos) = MathF.SinCos(npc.localAI[0]);
        if (npc.type == NPCID.MoonLordHead && npc.ai[0] == 1f) // along its ray, as one sees that from in front
            cos *= Vector3.Dot(States[npc.whoAmI].DashDir, aside);
        off += Utils.Vector2FromElipse(new Vector2(cos, sin), reach * npc.localAI[1]);
        Pose(center + faces * 0.45f + (aside * off.X - Vector3.Up * off.Y) / 16f, aside, pupil, pupil.Bounds, pupil.Size() / 2f, npc.rotation, false, shade);
        DrawSolid(gd, effect, pupil, 6, depth: 0.4f);
    }

    private static void DrawMoonHand(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, NPC core, Texture2D tex, Rectangle frame, Vector3 center,
        Vector3 faces, Vector3 aside, Color shade)
    {
        bool other = npc.ai[2] != 0f;
        float way = other ? 1f : -1f;
        if (Layer(ExtrasID.MoonLordForearm) is { } arm)
        {
            Vector2 from = OnChest(center, core, aside) + Wrist;
            Pose(center - Vector3.Up * (Wrist.Y / 16f) - faces * 1.5f, aside, arm, arm.Bounds, Mirror(new Vector2(60f, 30f), arm, other),
                Bend(from, Shoulder * new Vector2(way, 1f), -way), other, shade);
            DrawSolid(gd, effect, arm, 6, depth: 0.7f);
        }
        DrawSocket(gd, effect, npc, center, faces, aside, ExtrasID.MoonLordEyeWhiteHand, new Vector2(26f, 42f), new Vector2(30f, 66f),
            new Vector2(-way, 3f), other, shade);
        Pose(center, aside, tex, frame, Mirror(new Vector2(120f, 180f), tex, other), 0f, other, shade);
        DrawSolid(gd, effect, tex, 6, depth: 0.6f);
    }

    private static void DrawMoonHead(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, Texture2D tex, Vector3 center, Vector3 faces, Vector3 aside, Color shade)
    {
        DrawSocket(gd, effect, npc, center, faces, aside, ExtrasID.MoonLordEyeWhiteHead, new Vector2(19f, 34f), new Vector2(27f, 59f), Vector2.Zero, false, shade);
        Texture2D face = FaceOf(gd, tex, (int)(npc.localAI[3] / 5f), (int)(npc.localAI[2] / 7f));
        Pose(center - faces * FaceBack, aside, tex, tex.Bounds, FaceOrigin, npc.rotation, false, shade);
        DrawSolid(gd, effect, face == null ? tex : _mask, 6, depth: 0.5f, skin: face);
    }

    private const float FaceBack = 3f;

    // Its feelers trail behind where it goes; the pupil sits on whatever side of the ball the eye looks to.
    private static void DrawFreeEye(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, Texture2D tex, Rectangle frame, Vector3 center, Vector3 eye, Color shade)
    {
        ref MobState s = ref States[npc.whoAmI];
        Vector3 heading = new(s.HeadingX, 0f, s.HeadingZ), toEye = Vector3.Normalize(eye - center);
        (float sin, float cos) = MathF.SinCos(npc.rotation);
        Stand(center, heading * sin + Vector3.Up * cos, eye, tex, frame, 40f, 1f, shade);
        DrawSolid(gd, effect, tex, 6);
        if (Layer(ExtrasID.MoonLordEye) is not { } pupil)
            return;
        (sin, cos) = MathF.SinCos(npc.localAI[0]);
        Vector3 look = (heading * cos - Vector3.Up * sin) * npc.localAI[1];
        look -= toEye * Vector3.Dot(look, toEye);
        const float ball = 30f / 16f;
        Vector3 at = center + (look * 0.5f + toEye * MathF.Sqrt(MathF.Max(0f, 1f - look.LengthSquared() / 4f))) * ball;
        Stand(at, Vector3.Up, eye, pupil, pupil.Bounds, pupil.Height / 2f, npc.localAI[2], shade);
        DrawSolid(gd, effect, pupil, 6, depth: 0.4f);
    }

    private static readonly Color Phantasm = new(230, 230, 230, 0);

    // Its eyes and bolts fly with the top of their picture first. A sphere is one from any side.
    private static void DrawPhantasm(GraphicsDevice gd, AlphaTestEffect effect, Projectile p, Color shade)
    {
        if (PictureOf(p) is not { } tex)
            return;
        Vector3 eye = Matrix.Invert(effect.View).Translation, center = ShotCenter(p), look = Vector3.Normalize(eye - center);
        Vector3 up = p.type == ProjectileID.PhantasmalSphere ? Vector3.Up - look * look.Y : new Vector3(p.velocity.X, -p.velocity.Y, Projectile3D.GetVz(p));
        up = up.LengthSquared() > 1e-4f ? Vector3.Normalize(up) : Vector3.UnitX;
        Rectangle part = Strip(tex, Math.Max(1, Main.projFrames[p.type]), p.frame);
        Stand(center, up, eye, tex, part, part.Height / 2f, p.scale, shade);
        Draw(gd, effect, tex, 6);
    }

    private static void DrawDeathray(GraphicsDevice gd, AlphaTestEffect effect, Projectile p)
    {
        if (PictureOf(p) is not { } root || Layer(ExtrasID.PhantasmalDeathrayBody) is not { } body || Layer(ExtrasID.PhantasmalDeathrayEnd) is not { } end)
            return;
        Vector3 eye = Matrix.Invert(effect.View).Translation, center = ShotCenter(p), way = new(p.velocity.X, -p.velocity.Y, Projectile3D.GetVz(p));
        if (way.LengthSquared() < 1e-4f || p.scale <= 0f)
            return;
        way = Vector3.Normalize(way);
        float from = root.Height * p.scale / 32f, to = p.localAI[1] / 16f - end.Height * p.scale / 16f;
        Stand(center, -way, eye, root, root.Bounds, root.Height / 2f, p.scale, Phantasm);
        Draw(gd, effect, root, 6);
        if (to > from)
            DrawRope(gd, effect, body, center + way * from, center + way * to, p.scale, Phantasm, p.timeLeft / 3 % 6 / 6f);
        Stand(center + way * MathF.Max(from, to), -way, eye, end, end.Bounds, 0f, p.scale, Phantasm);
        Draw(gd, effect, end, 6);
    }

    private static void DrawTongue(GraphicsDevice gd, AlphaTestEffect effect, Projectile p, Color light)
    {
        NPC head = Main.npc[(int)MathF.Abs(p.ai[0]) - 1];
        if (!head.active || PictureOf(p) is not { } tip || Layer(ExtrasID.MoonLeechBody) is not { } body || Layer(ExtrasID.MoonLeechTail) is not { } root)
            return;
        Color shade = p.GetAlpha(Color.Lerp(light, Color.White, 0.3f));
        Vector3 eye = Matrix.Invert(effect.View).Translation, center = ShotCenter(p), mouth = GetWorldCenter(head) - Vector3.Up * (MouthDown / 16f), up = mouth - center;
        float length = up.Length(), first = root.Height * p.scale / 16f;
        if (length < 0.1f)
            return;
        up /= length;
        Rectangle part = Strip(tip, 4, p.frame);
        DrawRope(gd, effect, body, mouth - up * Math.Min(first, length), center, p.scale, shade);
        Stand(mouth, up, eye, root, root.Bounds, 0f, p.scale, shade);
        Draw(gd, effect, root, 6);
        Stand(center, up, eye, tip, part, part.Height / 2f, p.scale, shade);
        Draw(gd, effect, tip, 6);
    }
}
