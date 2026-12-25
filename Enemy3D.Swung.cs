using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameContent;
using Terraria.ID;

namespace Terrarium3D;

// Bosses that run vanilla's own AI swung (Enemy3D.Ranged.cs), and here the Twins and Skeletron
// Prime. A body on its own only ever means "toward the player" by X. Prime's arms mean two
// things by it: they rest, wind up and shoot beside the head, and chase and strike the player.
// So theirs runs in the plane of the head's own side axis, or in the one through the player,
// whichever it is about.
public static partial class Enemy3D
{
    internal static bool IsTwin(NPC npc) => npc.type is NPCID.Retinazer or NPCID.Spazmatism;

    internal static bool IsPrimeArm(NPC npc)
        => npc.type is NPCID.PrimeCannon or NPCID.PrimeSaw or NPCID.PrimeVice or NPCID.PrimeLaser;

    // Mechdusa is one figure built in X/Y: it stays vanilla's.
    internal static bool IsSwungBoss(NPC npc)
        => npc.type is NPCID.EyeofCthulhu or NPCID.DukeFishron or NPCID.QueenSlimeBoss or NPCID.HallowBoss || IsCultistPart(npc) || IsPlanteraPart(npc) || IsGolemPart(npc) || IsMoonPart(npc)
            || (IsTwin(npc) || IsPrimeArm(npc) || npc.type == NPCID.SkeletronPrime) && !NPC.IsMechQueenUp;

    private static bool _aims; // what is shot now flies at the player, not along the plane

    private static void InitSwung(ref MobState s, NPC npc, Player3D player)
    {
        InitQueenBee(ref s, npc, player);
        if (IsPrimeArm(npc) && States[(int)npc.ai[1]].Active)
            s.Pos.Z = States[(int)npc.ai[1]].Pos.Z;
        if (npc.type == NPCID.MoonLordCore)
        {
            s.Pos.Z = StandOff(ref s).Z;
            s.Yaw = s.BossPhase > 0 ? 0f : MathF.PI;
        }
        if (!npc.noTileCollide)
            StandClear(ref s, npc.width / 32f, npc.height / 16f);
    }

    private static void OnSwungAI(On_NPC.orig_VanillaAI orig, NPC npc)
    {
        if (_frame != null || !IsSwungBoss(npc) || Main.gameMenu || Main.netMode != NetmodeID.SinglePlayer)
        {
            orig(npc);
            return;
        }
        if (!TerrariumSystem.Active3D)
            Flatten(npc);
        if (!TerrariumSystem.Active3D || !RunsVanillaAI(npc))
            orig(npc);
        else if (IsPrimeArm(npc) && Main.npc[(int)npc.ai[1]] is { active: true, type: NPCID.SkeletronPrime } head && States[head.whoAmI].Active)
            SwingArm(orig, npc, head);
        else if (npc.type == NPCID.QueenSlimeBoss)
            SwingQueenSlime(orig, npc);
        else if (npc.type == NPCID.HallowBoss)
            SwingEmpress(orig, npc);
        else if (IsCultist(npc))
            SwingCultist(orig, npc);
        else if (IsDragon(npc))
            SwingDragon(orig, npc);
        else if (npc.type == NPCID.Plantera)
            SwingPlantera(orig, npc);
        else if (npc.type == NPCID.PlanterasHook)
            SwingHook(orig, npc);
        else if (npc.type == NPCID.PlanterasTentacle)
            SwingTentacle(orig, npc);
        else if (npc.type == NPCID.GolemHead && Colossus is { } shoulders)
            SwingGolemHead(orig, npc, shoulders);
        else if (IsGolemFist(npc) && Colossus is { } body)
            SwingFist(orig, npc, body);
        else if (IsMoonPart(npc))
            SwingMoonLord(orig, npc);
        else
            SwingBoss(orig, npc);
    }

    // A charge is aimed once. It keeps the plane it was aimed in, so it stays straight past a
    // player who dodged.
    internal static bool Coasts(NPC npc) => npc.type switch
    {
        NPCID.EyeofCthulhu => npc.ai[1] == 2f && npc.ai[0] is 0f or 3f || npc.ai[1] == 4f && npc.ai[0] == 3f,
        NPCID.Retinazer or NPCID.Spazmatism => npc.ai[1] == 2f && npc.ai[0] is 0f or 3f,
        NPCID.PrimeSaw or NPCID.PrimeVice => npc.ai[2] is 2f or 5f,
        NPCID.DukeFishron => npc.ai[0] is 1f or 6f or 7f or 11f, // and its loop, blowing bubbles
        NPCID.HallowBoss => npc.ai[0] is 8f or 9f && npc.ai[1] > 40f,
        NPCID.MoonLordFreeEye => npc.ai[0] == 2f && Since(npc) >= 105f || npc.ai[0] == 3f && Since(npc) >= 45f, // charges, and circles
        NPCID.AncientLight => true, // it only ever curves away from where it was thrown
        _ => false,
    };

    // Expert's chain of rushes comes at 75 tiles/s, which only a view of the whole screen gives time to see.
    private const float EyeRush = 0.65f;

    private static void SwingBoss(On_NPC.orig_VanillaAI orig, NPC npc)
    {
        ref MobState s = ref States[npc.whoAmI];
        bool coasts = Coasts(npc);
        Vector2 real = coasts && (s.HeadingX != 0f || s.HeadingZ != 0f) ? HoldPlane(npc, s.Pos, npc.Center.X, s.HeadingX, s.HeadingZ)
            : EnterPlane(npc, s.Pos, npc.Center.X, ref s.HeadingX, ref s.HeadingZ);
        bool rushes = npc.type == NPCID.EyeofCthulhu && npc.ai[0] == 3f && npc.ai[1] == 3f;
        Vector2 stood = npc.position, before = RunSwung(orig, npc, real);
        if (rushes && npc.ai[1] == 4f)
            npc.velocity *= EyeRush;
        if (Vector2.DistanceSquared(npc.position, stood) > 48f * 48f) // it put itself elsewhere
        {
            s.Pos = Unswung(npc.Center.X, npc.Bottom.Y);
            s.OnGround = false;
        }
        KeepAcross(ref s, npc.velocity, coasts || Vector2.DistanceSquared(before, npc.velocity) > 16f ? 0f : 0.9f);
        TurnAtEdge(ref s, npc, coasts);

        Vector3 to = TerrariumSystem.Player.Position - s.Pos;
        if (npc.type != NPCID.SkeletronPrime)
            s.Yaw = YawFromVector(to.X, to.Z);
        else
        {
            Face(ref s, to * 16f);
            if (npc.ai[1] == 0f) // it leans to the side it flies to, as its picture shows it
                npc.rotation = Vector3.Dot(s.Vel, Side(s.Yaw)) / PxTick / 15f;
        }
    }

    // Vanilla's tick inside the plane that was entered; returns the speed it began with.
    private static Vector2 RunSwung(On_NPC.orig_VanillaAI orig, NPC npc, Vector2 real)
    {
        ref MobState s = ref States[npc.whoAmI];
        npc.velocity = Swung(s.Vel);
        if (s.OnGround)
            npc.velocity.Y = 0f;
        Vector2 before = npc.velocity;
        _spawns = _shots = 0;
        try { orig(npc); }
        finally
        {
            LeavePlane(real);
            _aims = false;
        }
        for (int i = 0; i < _spawns; i++) // thrown after NewNPC returns
            States[Spawns[i]].Vel = SwungBack(Main.npc[Spawns[i]].velocity);
        return before;
    }

    // Vanilla's speed swung back, with this much of the speed across the plane, which it does not see.
    private static void KeepAcross(ref MobState s, Vector2 v, float keep)
    {
        float along = s.Vel.X * _hx + s.Vel.Z * _hz;
        s.Vel = SwungBack(v) + new Vector3(s.Vel.X - along * _hx, 0f, s.Vel.Z - along * _hz) * keep;
    }

    // The world ends in depth. What backs away from the player there goes around them instead.
    private static void TurnAtEdge(ref MobState s, NPC npc, bool coasts)
    {
        float edge = Math.Clamp(npc.width / 32f, 0.8f, 3.6f) + 0.15f;
        float outward = s.Pos.Z <= edge ? -1f : s.Pos.Z >= World3D.Depth - edge ? 1f : 0f;
        if (s.Vel.Z * outward <= 0f)
            return;
        Vector3 to = TerrariumSystem.Player.Position - s.Pos;
        if (!coasts && s.Vel.X * to.X + s.Vel.Z * to.Z < 0f)
            s.Vel.X = Math.Clamp(s.Vel.X + (to.X > 0f ? -1f : 1f) * MathF.Abs(s.Vel.Z), -16f * PxTick, 16f * PxTick);
        s.Vel.Z = 0f;
    }

    // ---- Prime's arms ----

    private static void SwingArm(On_NPC.orig_VanillaAI orig, NPC npc, NPC head)
    {
        ref MobState s = ref States[npc.whoAmI];
        ref MobState h = ref States[head.whoAmI];
        bool strikes = npc.type is NPCID.PrimeSaw or NPCID.PrimeVice;
        bool coasts = Coasts(npc);
        bool chases = strikes && !coasts && Main.LocalPlayer?.dead != true
            && (npc.ai[2] == 4f && npc.type == NPCID.PrimeSaw || head.ai[1] != 0f && npc.ai[2] is 0f or 3f);
        Vector2 real;
        if (chases)
            real = EnterPlane(npc, s.Pos, npc.Center.X, ref s.HeadingX, ref s.HeadingZ);
        else
        {
            Vector3 side = Side(h.Yaw);
            if (!coasts)
                (s.HeadingX, s.HeadingZ) = (side.X, side.Z);
            real = HoldPlane(npc, s.Pos, npc.Center.X, s.HeadingX, s.HeadingZ);
        }
        Vector2 headAt = head.position, headSpeed = head.velocity;
        head.position.X = _cx + ((h.Pos.X - s.Pos.X) * _hx + (h.Pos.Z - s.Pos.Z) * _hz) * 16f - head.width / 2f;
        head.velocity = Swung(h.Vel);
        // The bombs the cannon lobs from beside the head fly along the plane; everything else is aimed.
        _aims = npc.type == NPCID.PrimeLaser || npc.ai[2] == 1f;
        Vector2 before;
        try { before = RunSwung(orig, npc, real); }
        finally
        {
            head.position = headAt;
            head.velocity = headSpeed;
        }
        s.Yaw = h.Yaw;
        if (coasts || chases)
        {
            KeepAcross(ref s, npc.velocity, coasts || Vector2.DistanceSquared(before, npc.velocity) > 16f ? 0f : 0.9f);
            return;
        }
        if (Coasts(npc)) // vanilla threw it at the player within the plane: at where they are, then
        {
            Vector3 to = PlayerPx(TerrariumSystem.Player) - CenterPx(s, npc);
            float flat = Flat(to), sign = npc.velocity.X < 0f ? -1f : 1f;
            if (flat > 1f)
                (s.HeadingX, s.HeadingZ) = (sign * to.X / flat, sign * to.Z / flat);
            to *= npc.velocity.Length() * PxTick / MathF.Max(to.Length(), 0.01f);
            s.Vel = new Vector3(to.X, -to.Y, to.Z);
            return;
        }
        ComeBeside(ref s, h, npc.velocity);
    }

    // Vanilla's speed swung back, and back into the plane beside the body, which vanilla does within it only.
    private static void ComeBeside(ref MobState s, in MobState body, Vector2 v)
    {
        Vector3 off = s.Pos - body.Pos;
        float ahead = off.Z * _hx - off.X * _hz; // how far it is in front of or behind the plane
        float back = Math.Clamp(ahead * -2f, -8f * PxTick, 8f * PxTick) + body.Vel.Z * _hx - body.Vel.X * _hz;
        float speed = MathHelper.Lerp(s.Vel.Z * _hx - s.Vel.X * _hz, back, 0.2f);
        s.Vel = SwungBack(v) + new Vector3(-_hz * speed, 0f, _hx * speed);
    }

    // The same shot, as far out of the muzzle, from the arm at the player.
    private static void AimShot(NPC npc, Projectile p, out float z, out float vz)
    {
        ref MobState s = ref States[npc.whoAmI];
        Vector3 from = CenterPx(s, npc), way = PlayerPx(TerrariumSystem.Player) - from;
        way /= MathF.Max(way.Length(), 0.01f);
        float speed = p.velocity.Length(), spread = npc.type == NPCID.PrimeLaser ? 0.04f : 0.01f;
        Vector3 v = way * speed + new Vector3(Main.rand.Next(-40, 41), Main.rand.Next(-40, 41), Main.rand.Next(-40, 41)) * spread;
        from += way * Vector2.Distance(p.Center, npc.Center);
        p.Center = new Vector2(from.X, from.Y);
        p.velocity = new Vector2(v.X, v.Y);
        z = Math.Clamp(from.Z / 16f, 0f, World3D.Depth - 0.01f);
        vz = v.Z;
    }

    // ---- drawing ----

    // Which way the lower end of an arm's picture points: a gun at the player, the rest away
    // from where the arm hangs, as vanilla turns them.
    private static Vector3 ArmPoints(NPC npc, Vector3 center)
    {
        NPC head = Main.npc[(int)npc.ai[1]];
        Vector3 way = Gaze[npc.whoAmI];
        if (npc.type == NPCID.PrimeLaser || npc.type == NPCID.PrimeCannon && npc.ai[2] == 1f)
            way = TerrariumSystem.Player.Position + Vector3.Up * (Player3D.Height / 2f) - center;
        else if (!Coasts(npc) || way == Vector3.Zero)
            way = center - (GetWorldBottom(head) + Vector3.Up * ((head.height - 230f) / 16f)
                - Side(States[head.whoAmI].Yaw) * ((npc.type == NPCID.PrimeVice ? 280f : 200f) * npc.ai[0] / 16f));
        way = way.LengthSquared() > 1e-4f ? Vector3.Normalize(way) : Vector3.Down;
        Vector3 turned = Vector3.Lerp(Gaze[npc.whoAmI], way, 0.3f);
        return Gaze[npc.whoAmI] = turned.LengthSquared() > 0.01f ? Vector3.Normalize(turned) : way;
    }

    private static readonly Func<Dots, Part[]> PrimeSkull = d => BuildSkull(d, new SkullFace(21f, 34, 50, true)), PrimeSpikes = BuildSpikes;

    // The spikes of the third picture stand out in front view and once more from its side.
    private static Part[] BuildSpikes(Dots d)
    {
        const float x0 = 35f, y0 = 37f;
        var b = new Blocks(d.Width, d.Height, d.Width);
        Round(b, d, (x, y) => y < 50 && Vector2.Distance(new(x + 0.5f, y + 0.5f), new(x0, y0)) > 21f && (y < 30 || MathF.Abs(x + 0.5f - x0) > 21f), 4f);
        for (int z = 0; z < b.Depth; z++)
            for (int y = 0; y < b.Height; y++)
                for (int x = 0; x < z; x++)
                    if (!b[x, y, z].Full && b[z, y, x].Full)
                        b[x, y, z] = b[z, y, x];
                    else if (!b[z, y, x].Full && b[x, y, z].Full)
                        b[z, y, x] = b[x, y, z];
        return [Build(b, d, new Vector3(x0, y0, x0))];
    }

    public static void DrawPrime(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, Texture2D tex, Rectangle frame, Vector3 right, Color shade)
    {
        Vector3 eye = Matrix.Invert(effect.View).Translation, center = GetWorldCenter(npc);
        if (npc.type == NPCID.SkeletronPrime)
        {
            SpriteQuad(npc, right, eye, frame, tex.Width, tex.Height, shade, Quads);
            center = (Quads[0].Position + Quads[2].Position) / 2f + Vector3.Up * GroundLift(Quads);
            Vector3 to = TerrariumSystem.Player.Position - center;
            to.Y = 0f;
            Vector3 look = Gaze[npc.whoAmI] = to.LengthSquared() > 4f || Gaze[npc.whoAmI] == Vector3.Zero
                ? TurnTo(Gaze[npc.whoAmI], to.LengthSquared() > 0.01f ? Vector3.Normalize(to) : Ahead(npc), Vector3.Up, 0.1f) : Gaze[npc.whoAmI];
            // Its other pictures are this one with the jaw open and with spikes.
            var face = new Rectangle(28, 30, 84, 102);
            int pose = frame.Height > 0 ? frame.Y / frame.Height : 0;
            float distance = Vector3.Distance(eye, center) - 3f;
            if (tex.Width != 140 || ModelOf(gd, tex, face, PrimeSkull) is not { } skull)
            {
                DrawSolid(gd, effect, tex, 6);
                return;
            }
            ref float open = ref States[npc.whoAmI].Limb;
            open += ((pose == 1 ? 0.5f : 0.05f) - open) * 0.15f;
            Matrix stand = HeadStand(npc, center, look);
            PoseHead(skull, Matrix.CreateTranslation(0f, -1.5f, 0f) * stand, open);
            DrawModel(gd, effect, tex, skull, Joints, distance, shade);
            if (pose == 2 && ModelOf(gd, tex, frame, PrimeSpikes) is { } spikes)
            {
                Joints[0] = Matrix.CreateTranslation(0f, 2f, 0f) * stand;
                DrawModel(gd, effect, tex, spikes, Joints, distance, shade);
            }
            return;
        }
        NPC head = Main.npc[(int)npc.ai[1]];
        Vector3 points = ArmPoints(npc, center), ahead = Gaze[head.whoAmI] == Vector3.Zero ? Ahead(head) : Gaze[head.whoAmI];
        DrawArm(gd, effect, npc, head, TextureAssets.BoneArm2, Vector3.Zero, ahead, eye, shade);
        Matrix hold = Stand(-points, ahead);
        float scale = npc.scale / 32f;
        Picture(center, hold.Right * (frame.Width * scale), hold.Up * (frame.Height * scale), frame, tex.Width, tex.Height, shade, Quads);
        DrawSolid(gd, effect, tex, 6, Limb, glow: npc.type == NPCID.PrimeLaser ? TextureAssets.BoneLaser : null);
    }

    public static void DrawTwin(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, Texture2D tex, Rectangle frame, Vector3 right, Color shade)
    {
        int other = NPC.FindFirstNPC(npc.type == NPCID.Retinazer ? NPCID.Spazmatism : NPCID.Retinazer);
        if (other >= 0 && other < npc.whoAmI && TextureAssets.Chain12 is { IsLoaded: true } rope)
            DrawRope(gd, effect, rope.Value, BackOf(npc), BackOf(Main.npc[other]), npc.scale, shade);
        EyeQuad(npc, right, frame, tex.Width, tex.Height, shade, Quads);
        DrawSolid(gd, effect, tex, 6, Eye, glow: npc.type == NPCID.Retinazer ? TextureAssets.EyeLaser : null);
    }

    // Where the tie comes out of an eye: not through what it looks with.
    private static Vector3 BackOf(NPC npc) => GetWorldCenter(npc) - Gaze[npc.whoAmI] * (npc.width / 36f);

    private const int RopeLinks = 128;
    private static readonly VertexPositionColorTexture[] Rope = new VertexPositionColorTexture[RopeLinks * 6];

    // Vanilla's chain of one picture over and over, turned to the eye about its length. `skip`: how much
    // of the first is left out.
    internal static int RopeQuads(Vector3 from, Vector3 to, Vector3 eye, int width, int height, float scale, Color shade,
        VertexPositionColorTexture[] into, float skip = 0f)
    {
        float length = Vector3.Distance(from, to), link = height * scale / 16f;
        int links = Math.Min((int)(length / link + skip) + 1, RopeLinks);
        if (length < 0.01f)
            return 0;
        Vector3 along = (to - from) / length;
        int count = 0;
        for (int i = 0; i < links; i++)
        {
            float first = (i - skip) * link, start = Math.Max(first, 0f), end = Math.Min(first + link, length);
            Vector3 a = from + along * start, b = from + along * end;
            if (Vector3.DistanceSquared((a + b) / 2f, eye) < 2f) // it would fill the screen
                continue;
            Vector3 across = Vector3.Cross(along, eye - a);
            across = (across.LengthSquared() > 1e-4f ? Vector3.Normalize(across) : Vector3.Up) * (width * scale / 32f);
            float u = (start - first) / link, v = (end - first) / link;
            into[count++] = new(a - across, shade, new Vector2(0f, u));
            into[count++] = new(a + across, shade, new Vector2(1f, u));
            into[count++] = new(b + across, shade, new Vector2(1f, v));
            into[count++] = into[count - 4];
            into[count++] = into[count - 3];
            into[count++] = new(b - across, shade, new Vector2(0f, v));
        }
        return count;
    }

    private static void DrawRope(GraphicsDevice gd, AlphaTestEffect effect, Texture2D tex, Vector3 from, Vector3 to, float scale, Color shade,
        float skip = 0f)
    {
        int count = RopeQuads(from, to, Matrix.Invert(effect.View).Translation, tex.Width, tex.Height, scale, shade, Rope, skip);
        if (count == 0)
            return;
        effect.Texture = tex;
        foreach (EffectPass pass in effect.CurrentTechnique.Passes)
        {
            pass.Apply();
            gd.DrawUserPrimitives(PrimitiveType.TriangleList, Rope, 0, count / 3);
        }
    }
}
