using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.DataStructures;
using Terraria.Enums;
using Terraria.GameContent;
using Terraria.ID;

namespace Terrarium3D;

// Deerclops runs vanilla's own AI, swung into a plane through it (Enemy3D.Ranged.cs): the
// plane follows the player only when vanilla turns it, so an attack keeps the line it began
// on. What vanilla reads from the 2D map (footing, the ground its spikes and rubble come out
// of) is read from the voxels, and its shadow hands close in on the player from any side.
public static partial class Enemy3D
{
    // State 0 chases, 6 goes home, and 3, 5 and 7 turn to the player once.
    private static bool Turns(NPC npc)
        => npc.ai[0] == 0f || (npc.ai[0] is 3f or 5f && npc.ai[1] == 29f) || (npc.ai[0] == 7f && npc.ai[1] == 39f);

    // Vanilla keeps the tile it came from in ai[2], ai[3]; TeleportZ is its depth.
    private static Vector3 HomeOf(in MobState s, NPC npc) => new(npc.ai[2], -npc.ai[3], s.TeleportZ);

    private static void OnDeerclopsAI(On_NPC.orig_VanillaAI orig, NPC npc)
    {
        if (npc.type != NPCID.Deerclops || _frame != null || Main.gameMenu || Main.netMode != NetmodeID.SinglePlayer)
        {
            orig(npc);
            return;
        }
        if (TerrariumSystem.Active3D)
        {
            if (RunsVanillaAI(npc))
                SwingDeerclops(orig, npc);
            else
                orig(npc);
            return;
        }
        ref MobState s = ref States[npc.whoAmI];
        if (s.Active && s.HeadingZ != 0f) // back in 2D: it may have been facing along depth
            npc.direction = npc.spriteDirection = Main.player[Main.myPlayer].Center.X < npc.Center.X ? -1 : 1;
        orig(npc);
        if (s.Active) // and 3D goes on from the line it has here
        {
            (s.HeadingX, s.HeadingZ) = (1f, 0f);
            s.Yaw = YawFromVector(npc.direction, 0f);
        }
    }

    private static void SwingDeerclops(On_NPC.orig_VanillaAI orig, NPC npc)
    {
        ref MobState s = ref States[npc.whoAmI];
        Player body = Main.player[Main.myPlayer];
        if (s.TeleportZ == 0f)
            s.TeleportZ = s.Pos.Z;
        bool settled = npc.homeTileX != -1 || npc.homeTileY != -1; // vanilla picks its home on the first tick
        float homeX = _homeX = settled ? npc.ai[2] : (int)(npc.Center.X / 16f);
        Vector3 to = TerrariumSystem.Player.Position - s.Pos;
        Vector3 toHome = settled ? HomeOf(s, npc) - s.Pos : Vector3.Zero;
        Vector3 goal = npc.ai[0] == 6f ? toHome : to;
        // Around its home it strolls straight on, as in 2D.
        bool turns = npc.ai[0] == 6f ? toHome.Length() > 15f : Turns(npc);
        if ((turns || (s.HeadingX == 0f && s.HeadingZ == 0f)) && Flat(goal) > 0.05f)
        {
            // +X stays on the side it was, so passing the player turns it around.
            float side = goal.X * s.HeadingX + goal.Z * s.HeadingZ < 0f ? -1f : 1f;
            (s.HeadingX, s.HeadingZ) = (side * goal.X / Flat(goal), side * goal.Z / Flat(goal));
        }
        else if (s.HeadingX == 0f && s.HeadingZ == 0f)
            s.HeadingX = 1f;

        _spawns = _shots = 0;
        (_hx, _hz) = (s.HeadingX, s.HeadingZ);
        _cx = npc.Center.X;
        _at = s.Pos;
        Vector2 real = body.position, stood = npc.position;
        body.position.X = _cx + InPlane(to) * 16f - body.width / 2f;
        if (settled)
            npc.ai[2] = MathF.Round(_cx / 16f + InPlane(toHome));
        npc.velocity = Swung(s.Vel);
        npc.direction = npc.spriteDirection = -MathF.Sin(s.Yaw) * _hx - MathF.Cos(s.Yaw) * _hz < 0f ? -1 : 1;
        _frame = npc;
        try { orig(npc); }
        finally
        {
            LeavePlane(real);
            if (settled)
            {
                npc.ai[2] = homeX;
                npc.homeTileX = (int)homeX;
            }
        }
        if (Vector2.DistanceSquared(npc.position, stood) > 1f) // state 7 took it home
        {
            s.Pos = HomeOf(s, npc);
            npc.Bottom = new Vector2(s.Pos.X, -s.Pos.Y) * 16f;
        }

        // Speed across the plane is not vanilla's to see: it dies out as fast as vanilla turns.
        float along = s.Vel.X * _hx + s.Vel.Z * _hz, keep = npc.velocity.X == 0f ? 0f : 0.75f;
        s.Vel = SwungBack(npc.velocity) + new Vector3(s.Vel.X - along * _hx, 0f, s.Vel.Z - along * _hz) * keep;
        if (npc.direction != 0)
            s.Yaw = YawFromVector(_hx * npc.direction, _hz * npc.direction);
    }

    private static float _homeX; // the real one: its tile is swung while its AI runs

    // The true horizontal distance, on the side of the plane it is.
    private static float InPlane(Vector3 to) => to.X * _hx + to.Z * _hz < 0f ? -Flat(to) : Flat(to);

    private static bool Swinging(NPC npc) => _frame == npc && npc.type == NPCID.Deerclops;

    // Its home and the player are not in one plane with it: measure between them in 3D.
    private static bool DeerclopsLeaves(On_NPC.orig_ShouldRunAway orig, NPC npc, ref NPCAimedTarget target, bool chasing)
    {
        if (!Swinging(npc) || target.Type != NPCTargetType.Player)
            return orig(npc, ref target, chasing);
        Player body = Main.player[npc.target];
        ref MobState s = ref States[npc.whoAmI];
        Vector3 player = PlayerPx(TerrariumSystem.Player);
        Vector3 home = new(_homeX * 16f, npc.homeTileY * 16f, s.TeleportZ * 16f);
        return body.dead || (!chasing && !body.ZoneSnow && Vector3.Distance(player, home) > 480f)
            || Vector3.Distance(CenterPx(s, npc), player) >= 2400f;
    }

    // Vanilla's footing boxes, as wide in depth as in X.
    private static bool Footing(Vector2 position, int width, int height, bool tops)
    {
        Vector3 at = Unswung(position.X + width / 2f, 0f);
        float half = width / 32f;
        int x1 = (int)MathF.Ceiling(at.X + half) - 1, z1 = (int)MathF.Ceiling(at.Z + half) - 1;
        int y1 = (int)MathF.Ceiling((position.Y + height) / 16f) - 1;
        for (int y = (int)MathF.Floor(position.Y / 16f); y <= y1; y++)
            for (int x = (int)MathF.Floor(at.X - half); x <= x1; x++)
                for (int z = (int)MathF.Floor(at.Z - half); z <= z1; z++)
                    if (World3D.IsSolid(x, y, z) || (tops && World3D.IsPlatform(x, y, z)))
                        return true;
        return false;
    }

    // ---- ice spikes and rubble ----

    // How far along the plane a column is, in tiles. `from` counts from its own column.
    private static float Column(NPC npc, Point from, int offset) => from.X - (int)(npc.Center.X / 16f) + offset;

    private static bool Walkable(int x, int y, int z) => World3D.IsSolid(x, y, z) || World3D.IsPlatform(x, y, z);

    private static void MakeSpike(On_NPC.orig_AI_123_Deerclops_TryMakingSpike orig, NPC npc, ref Point from, int dir,
        int howMany, int which, int offset)
    {
        if (!Swinging(npc))
        {
            orig(npc, ref from, dir, howMany, which, offset);
            return;
        }
        float px = _cx + Column(npc, from, offset * dir) * 16f;
        Vector3 at = Unswung(px, 0f);
        int x = (int)MathF.Floor(at.X), z = (int)MathF.Floor(at.Z), y = SpikeRow(at, x, from.Y, z);
        if (!Walkable(x, y, z))
            return;
        Vector2 way = new Vector2(0f, -1f).RotatedBy(which * dir * 0.7f * (MathF.PI / 4f / howMany));
        Projectile.NewProjectile(new EntitySource_Parent(npc), new Vector2(px, y * 16 - 8), way,
            ProjectileID.DeerclopsIceSpike, 13, 0f, Main.myPlayer, 0f,
            0.1f + Main.rand.NextFloat() * 0.1f + offset * 1.1f / howMany);
    }

    // Vanilla's choice of ground for a spike, on the column's own layer: the nearest to the
    // player's feet between its own row and 15 past theirs, then out to the open.
    private static int SpikeRow(Vector3 at, int x, int row, int z)
    {
        Player body = Main.player[Main.myPlayer];
        float feet = body.position.Y + body.height;
        Vector3 player = TerrariumSystem.Player.Position;
        float flat = new Vector2(at.X - player.X, at.Z - player.Z).Length() * 16f;
        int playerRow = (int)(feet / 16f), step = Math.Sign(playerRow - row), best = row;
        float nearest = float.PositiveInfinity;
        for (int i = row; i != playerRow + step * 15; i += step)
        {
            float distance = new Vector2(flat, i * 16 + 8 - feet).Length();
            if (distance < nearest && Walkable(x, i, z))
                (best, nearest) = (i, distance);
        }
        for (int i = 0; i < 20 && best >= 10 && World3D.IsSolid(x, best, z); i++)
            best--;
        for (int i = 0; i < 20 && best <= Main.maxTilesY - 10 && !Walkable(x, best, z); i++)
            best++;
        return best;
    }

    private static void ThrowRubble(On_NPC.orig_AI_123_Deerclops_ShootRubbleUp orig, NPC npc, ref NPCAimedTarget target,
        ref Point from, int howMany, int apart, float upBias, int which)
    {
        if (!Swinging(npc))
        {
            orig(npc, ref target, ref from, howMany, apart, upBias, which);
            return;
        }
        float px = _cx + Column(npc, from, which * apart * npc.direction) * 16f;
        Vector3 at = Unswung(px, 0f);
        int x = (int)MathF.Floor(at.X), z = (int)MathF.Floor(at.Z);
        for (int y = from.Y; y < from.Y + 35; y++)
        {
            if (!World3D.IsSolid(x, y, z))
                continue;
            Vector2 way = new Vector2(0f, -1f).RotatedBy(which * npc.direction * 0.7f * (MathF.PI / 4f / howMany));
            Projectile.NewProjectile(new EntitySource_Parent(npc), new Vector2(px, y * 16 - 8),
                way * (8f + Main.rand.NextFloat() * 8f), ProjectileID.DeerclopsRangedProjectile, 18, 0f, Main.myPlayer,
                0f, 6 + Main.rand.Next(6));
            return;
        }
    }

    // A spike hurts along its whole length, leaning in depth too: vanilla's 200 x 22 px line
    // against the player's box.
    internal static bool SpikeTouches(Projectile p)
    {
        Player body = Main.player[Main.myPlayer];
        Vector3 from = new(p.Center, Projectile3D.GetZ(p) * 16f);
        Vector3 way = ShotWay(p) * (200f * p.scale);
        Vector3 center = PlayerPx(TerrariumSystem.Player);
        Vector3 half = new Vector3(body.width / 2f, body.height / 2f, Player3D.HalfWidth * 16f) + new Vector3(11f * p.scale);
        float enter = 0f, leave = 1f;
        return Slab(from.X - center.X, way.X, half.X, ref enter, ref leave)
            && Slab(from.Y - center.Y, way.Y, half.Y, ref enter, ref leave)
            && Slab(from.Z - center.Z, way.Z, half.Z, ref enter, ref leave);
    }

    private static bool Slab(float at, float way, float half, ref float enter, ref float leave)
    {
        if (MathF.Abs(way) < 0.001f)
            return MathF.Abs(at) <= half;
        float a = (-half - at) / way, b = (half - at) / way;
        enter = MathF.Max(enter, MathF.Min(a, b));
        leave = MathF.Min(leave, MathF.Max(a, b));
        return enter <= leave;
    }

    // Where it is headed, px with Y down.
    private static Vector3 ShotWay(Projectile p)
    {
        var v = new Vector3(p.velocity, Projectile3D.GetVz(p));
        return v.LengthSquared() > 1e-6f ? Vector3.Normalize(v) : -Vector3.UnitY;
    }

    // ---- shadow hands ----

    // The upright plane each hand moves in, by slot; none for any other shot.
    private static readonly (float X, float Z)[] HandPlanes = new (float, float)[Main.maxProjectiles];
    private static float _handX, _handZ, _handFrom;
    private static Vector3 _handLead;

    internal static bool IsPlacedHand(Projectile p)
        => p.type == ProjectileID.InsanityShadowHostile && HandPlanes[p.whoAmI] != default;

    internal static void ForgetHand(int slot) => HandPlanes[slot] = default;

    // Vanilla starts a hand around the player, to one side in X. Here the plane it does that in
    // is turned any way about them, as far as the world's depth has room for its longest path.
    private static void RandomizeHand(On_Projectile.orig_RandomizeInsanityShadowFor orig, Entity target, bool hostile,
        out Vector2 position, out Vector2 velocity, out float ai0, out float ai1)
    {
        if (_frame is not NPC { type: NPCID.Deerclops } || target is not Player body)
        {
            orig(target, hostile, out position, out velocity, out ai0, out ai1);
            return;
        }
        Vector3 at = TerrariumSystem.Player.Position, moving = TerrariumSystem.Player.Velocity / PxTick;
        float room = MathF.Max(0f, MathF.Min(at.Z, World3D.Depth - at.Z)) / 32f;
        (float sin, float cos) = MathF.SinCos(Main.rand.NextFloat() * MathHelper.TwoPi);
        _handZ = Math.Clamp(sin, -room, room);
        _handX = MathF.Sqrt(1f - _handZ * _handZ) * (cos < 0f ? -1f : 1f);
        float along = moving.X * _handX + moving.Z * _handZ;
        Vector2 kept = body.velocity;
        body.velocity = new Vector2(along, -moving.Y); // 3D keeps it at zero
        _handFrom = body.Center.X;
        orig(target, hostile, out position, out velocity, out ai0, out ai1);
        body.velocity = kept;
        // Vanilla leads by 30 ticks when it comes straight and 60 when it curves.
        float lead = ai0 == 0f ? 30f : ai0 == 390f ? 60f : 0f;
        _handLead = new Vector3(moving.X - along * _handX, 0f, moving.Z - along * _handZ) * (lead / 16f);
    }

    private static void PlaceHand(Projectile p, out float z, out float vz)
    {
        Vector3 at = TerrariumSystem.Player.Position + _handLead
            + new Vector3(_handX, 0f, _handZ) * ((p.Center.X - _handFrom) / 16f);
        z = Math.Clamp(at.Z, 0f, World3D.Depth - 0.01f);
        p.position.X = at.X * 16f - p.width / 2f;
        vz = p.velocity.X * _handZ;
        p.velocity.X *= _handX;
        HandPlanes[p.whoAmI] = (_handX, _handZ);
    }

    // Vanilla turns the hand's velocity and swings it about a pivot: all of it in its plane.
    internal static void HandAI(On_Projectile.orig_VanillaAI orig, Projectile p)
    {
        if (!IsPlacedHand(p) || !Projectile3D.Moving(p))
        {
            orig(p);
            return;
        }
        (float hx, float hz) = HandPlanes[p.whoAmI];
        float x = p.position.X;
        p.velocity.X = p.velocity.X * hx + Projectile3D.MovingVz * hz;
        orig(p);
        float along = p.velocity.X, moved = p.position.X - x;
        p.velocity.X = along * hx;
        Projectile3D.MovingVz = along * hz;
        p.position.X = x + moved * hx;
        Projectile3D.MovingZ = Math.Clamp(Projectile3D.MovingZ + moved * hz / 16f, 0f, World3D.Depth - 0.01f);
    }

    // ---- contact ----

    // Vanilla's boxes in 3D: the upper 74 px of its body and, on the frame the claws land,
    // 64 px of reach in front of it.
    private static void DeerclopsHit(On_NPC.orig_GetMeleeCollisionData orig, Rectangle victim, int enemy,
        ref int special, ref float multiplier, ref Rectangle rect)
    {
        orig(victim, enemy, ref special, ref multiplier, ref rect);
        NPC npc = Main.npc[enemy];
        if (npc.type == NPCID.Deerclops && TerrariumSystem.Active3D && States[enemy].Active
            && victim == Main.player[Main.myPlayer].getRect())
            rect = DeerclopsTouches(npc, victim) ? victim : Rectangle.Empty;
    }

    private static bool DeerclopsTouches(NPC npc, Rectangle victim)
    {
        ref MobState s = ref States[npc.whoAmI];
        Vector3 center = CenterPx(s, npc), to = PlayerPx(TerrariumSystem.Player) - center;
        float top = victim.Y - center.Y, bottom = top + victim.Height;
        float deep = npc.width / 2f + Player3D.HalfWidth * 16f, wide = victim.Width / 2f;
        float head = -npc.height / 2f;
        if (MathF.Abs(to.X) < npc.width / 2f + wide && MathF.Abs(to.Z) <= deep && bottom > head && top < head + npc.height - 80f)
            return true;
        if (npc.frame.Y != 15 || npc.ai[0] == 4f)
            return false;
        float ahead = -MathF.Sin(s.Yaw) * to.X - MathF.Cos(s.Yaw) * to.Z;
        float aside = MathF.Cos(s.Yaw) * to.X - MathF.Sin(s.Yaw) * to.Z;
        return ahead > 42f - wide && ahead < 106f + wide && MathF.Abs(aside) <= deep && bottom > -100f && top < 80f;
    }

    private static void InstallDeerclops()
    {
        On_NPC.VanillaAI += OnDeerclopsAI;
        On_NPC.ShouldRunAway += DeerclopsLeaves;
        On_NPC.AI_123_Deerclops_TryMakingSpike += MakeSpike;
        On_NPC.AI_123_Deerclops_ShootRubbleUp += ThrowRubble;
        On_NPC.GetMeleeCollisionData += DeerclopsHit;
        On_Projectile.RandomizeInsanityShadowFor += RandomizeHand;
        On_Projectile.VanillaAI += HandAI;
        On_Collision.SolidCollision_Vector2_int_int_bool += (orig, position, width, height, tops) =>
            _frame is NPC { type: NPCID.Deerclops } ? Footing(position, width, height, tops)
                : orig(position, width, height, tops);
    }

    // ---- drawing: vanilla's sprites (Main.DrawNPCDirect_Deerclops, DrawProj) in 3D ----

    // Vanilla keeps the frame's number, not its place, in frame.Y: five columns of five.
    internal static Rectangle DeerclopsFrame(NPC npc, int width, int height)
        => new(width / 5 * (npc.frame.Y / 5), height / 5 * (npc.frame.Y % 5), width / 5 + 2, height / 5 + 2);

    // Stands on its feet, which vanilla has 106 px from the sheet's left edge and 4 from its
    // bottom. Seen from above it leans back, but never flat on the ground. `aside` is px on screen.
    internal static int DeerclopsQuad(NPC npc, Vector3 right, Vector3 eye, Rectangle frame, int width, int height,
        Color shade, Vector2 aside, VertexPositionColorTexture[] into)
    {
        ref MobState s = ref States[npc.whoAmI];
        float scale = npc.scale / 16f, across = -MathF.Sin(s.Yaw) * right.X - MathF.Cos(s.Yaw) * right.Z;
        if (MathF.Abs(across) > 0.08f)
            LooksRight[npc.whoAmI] = across > 0f;
        bool looksRight = LooksRight[npc.whoAmI];
        Vector3 feet = GetWorldBottom(npc), up = Vector3.Up;
        Vector3 center = feet + up * (frame.Height * scale / 2f);
        if (eye.Y > center.Y)
        {
            up = Lean(center, right, eye);
            if (up.Y < 0.4f)
            {
                float flat = Flat(up);
                up = flat > 0.001f ? new Vector3(up.X / flat * 0.9165f, 0.4f, up.Z / flat * 0.9165f) : Vector3.Up;
            }
        }
        feet += (right * aside.X - up * aside.Y) / 16f - up * (4f * scale);
        float behind = looksRight ? 106f : frame.Width - 106f;
        Vector3 left = feet - right * (behind * scale), edge = feet + right * ((frame.Width - behind) * scale);
        Vector3 tall = up * (frame.Height * scale);
        float u0 = (frame.X + 0.5f) / width, u1 = (frame.Right - 0.5f) / width;
        float v0 = (frame.Y + 0.5f) / height, v1 = (frame.Bottom - 0.5f) / height;
        if (!looksRight) // the sheet looks right
            (u0, u1) = (u1, u0);
        into[0] = into[3] = new(left, shade, new Vector2(u0, v1));
        into[1] = new(edge, shade, new Vector2(u1, v1));
        into[2] = into[4] = new(edge + tall, shade, new Vector2(u1, v0));
        into[5] = new(left + tall, shade, new Vector2(u0, v0));
        return 6;
    }

    // `light` is before the NPC's own alpha, as vanilla's drawing takes it.
    public static void DrawDeerclops(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, Texture2D tex, Vector3 right, Color light)
    {
        Vector3 eye = Matrix.Invert(effect.View).Translation;
        Rectangle frame = DeerclopsFrame(npc, tex.Width, tex.Height);
        void Copy(Texture2D sheet, Color shade, Vector2 aside)
            => Draw(gd, effect, sheet, DeerclopsQuad(npc, right, eye, frame, tex.Width, tex.Height, shade, aside, Quads));

        float time = Main.GlobalTimeWrappedHourly, far = MathF.Max(0f, npc.localAI[3]) / 36f, gone = 0f;
        bool vanishing = npc.ai[0] is 7f or 8f;
        DepthStencilState depth = gd.DepthStencilState;
        // What is seen through must not hide what is drawn later behind it.
        if (far > 0f || vanishing)
            gd.DepthStencilState = DepthStencilState.DepthRead;
        far *= far;
        Color violet = new(50, 0, 160), own = light;
        if (far > 0f)
        {
            Color dark = new Color(80, 0, 0, 255) * 0.5f * (1f - far * 0.5f);
            for (int i = 0; i < 2; i++)
                Copy(tex, dark, new Vector2(0f, 1f).RotatedBy(i * MathF.PI + time * 10f) * far * 20f);
            own = Color.Lerp(Color.Transparent, light, 1f - far);
        }
        own = npc.GetAlpha(own);
        float red = Utils.Remap(npc.localAI[3], 0f, 20f, 0f, 1f);
        if (far > 0f)
            own = Color.Lerp(own, violet, red);
        if (vanishing)
        {
            gone = Utils.Remap(npc.ai[1], 20f, 60f, 0f, 2f);
            if (gone > 1f)
                gone = 2f - gone;
            own = Color.Lerp(own, violet, gone) * (1f - gone);
            float spread = gone * gone;
            for (int i = 0; i < 5; i++)
                Copy(tex, own * 0.5f, Vector2.UnitX.RotatedBy(i * MathHelper.TwoPi / 5f + time * 6f) * 80f * spread
                    + Vector2.UnitX.RotatedBy(i * MathHelper.TwoPi / 5f + time * 1.5f * i) * (80f + 30f * i) * spread);
        }
        DeerclopsQuad(npc, right, LevelWith(eye, npc), frame, tex.Width, tex.Height, own, Vector2.Zero, Quads);
        TurnQuads(Quads, 6, GetWorldBottom(npc),
            npc.frame.Y / 5 == 4 ? Outward(Quads, eye) : LooksRight[npc.whoAmI] ? right : -right, Ahead(npc)); // the last column is his front
        DrawSolid(gd, effect, tex, 6, Deer);
        if (far > 0f && TextureAssets.Extra[245] is { IsLoaded: true } eyes)
            for (int i = 0; i < 2; i++)
                Copy(eyes.Value, new Color(255, 30, 30, 66) * npc.Opacity * red * 0.25f * (1f - gone),
                    new Vector2(0f, 1f).RotatedBy(i * MathF.PI + time * 10f) * far * 4f);
        gd.DepthStencilState = depth;
    }

    // A sprite lying along `way`, turned to the camera about it. Seen end-on it keeps half its
    // length on screen. `back` and `front` are how far it reaches from `at`, in tiles; `top` is
    // the side the texture's upper edge should be on.
    internal static int LongQuad(Vector3 at, Vector3 way, Vector3 top, Vector3 right, Vector3 eye, float back, float front,
        float wide, Vector4 uv, Color shade, VertexPositionColorTexture[] into)
    {
        Vector3 toEye = Vector3.Normalize(eye - at);
        float toward = Vector3.Dot(way, toEye);
        Vector3 shown = way - toEye * toward;
        if (shown.LengthSquared() < 0.25f)
        {
            shown = shown.LengthSquared() > 1e-4f ? Vector3.Normalize(shown) : Lean(at, right, eye);
            way = shown * 0.5f + toEye * (toward < 0f ? -0.866f : 0.866f);
        }
        Vector3 across = Vector3.Normalize(Vector3.Cross(way, toEye)) * (wide / 2f);
        if (Vector3.Dot(across, top) < 0f)
            across = -across;
        Vector3 root = at - way * back, tip = at + way * front;
        into[0] = into[3] = new(root - across, shade, new Vector2(uv.X, uv.W));
        into[1] = new(tip - across, shade, new Vector2(uv.Z, uv.W));
        into[2] = into[4] = new(tip + across, shade, new Vector2(uv.Z, uv.Y));
        into[5] = new(root + across, shade, new Vector2(uv.X, uv.Y));
        return 6;
    }

    private static Vector4 Uv(Rectangle frame, int width, int height)
        => new((frame.X + 0.5f) / width, (frame.Y + 0.5f) / height, (frame.Right - 0.5f) / width, (frame.Bottom - 0.5f) / height);

    private static Vector3 ShotAt(Projectile p) => new(p.Center.X / 16f, -p.Center.Y / 16f, Projectile3D.GetZ(p));

    // The spike's root is 16 px into the sprite, which is 5 pictures tall.
    internal static int SpikeQuad(Projectile p, Vector3 right, Vector3 eye, int width, int height, Color shade,
        VertexPositionColorTexture[] into)
    {
        var frame = new Rectangle(0, height / 5 * p.frame, width, height / 5);
        Vector3 way = ShotWay(p);
        way.Y = -way.Y;
        float scale = p.scale / 16f;
        return LongQuad(ShotAt(p), way, right, right, eye, 16f * scale, (width - 16f) * scale, frame.Height * scale,
            Uv(frame, width, height), shade, into);
    }

    // Vanilla turns a hand by its rotation within its plane, mirrored when it goes to -X.
    internal static int HandQuad(Projectile p, Vector3 right, Vector3 eye, int width, int height, Color shade, Vector3 aside,
        VertexPositionColorTexture[] into)
    {
        (float hx, float hz) = HandPlanes[p.whoAmI];
        (float sin, float cos) = MathF.SinCos(p.rotation);
        Vector3 way = new Vector3(hx * cos, -sin, hz * cos) * (p.spriteDirection == -1 ? -1f : 1f);
        Vector3 top = new(hx * sin, cos, hz * sin);
        float scale = p.scale / 16f;
        return LongQuad(ShotAt(p) + aside, way, top, right, eye, width * scale / 2f, width * scale / 2f, height * scale,
            Uv(new Rectangle(0, 0, width, height), width, height), shade, into);
    }

    // Rubble: one of 3 x 4 pictures, facing the eye.
    internal static int RubbleQuad(Projectile p, Vector3 right, Vector3 eye, int width, int height, Color shade,
        VertexPositionColorTexture[] into)
    {
        var frame = new Rectangle(width / 3 * (p.frame % 3), height / 4 * (p.frame / 3), width / 3, height / 4);
        Projectile3D.GetSpritePose(p, right, out float angle, out _);
        Vector3 at = ShotAt(p), lean = Lean(at, right, eye);
        (float sin, float cos) = MathF.SinCos(angle);
        float scale = p.scale / 16f;
        return LongQuad(at, right * cos - lean * sin, right * sin + lean * cos, right, eye, frame.Width * scale / 2f,
            frame.Width * scale / 2f, frame.Height * scale, Uv(frame, width, height), shade, into);
    }

    // False for any other projectile.
    public static bool DrawDeerclopsShot(GraphicsDevice gd, AlphaTestEffect effect, Projectile p, Vector3 right, Color light)
    {
        bool hand = IsPlacedHand(p);
        if (!hand && p.type is not (ProjectileID.DeerclopsIceSpike or ProjectileID.DeerclopsRangedProjectile))
            return false;
        var asset = TextureAssets.Projectile[p.type];
        if (!asset.IsLoaded)
            Main.instance?.LoadProjectile(p.type);
        if (!asset.IsLoaded || asset.Value is not { IsDisposed: false } tex)
            return true;
        Vector3 eye = Matrix.Invert(effect.View).Translation;
        int cutoff = effect.ReferenceAlpha;
        DepthStencilState depth = gd.DepthStencilState;
        effect.ReferenceAlpha = 0; // they fade in and out
        if (p.alpha > 0)
            gd.DepthStencilState = DepthStencilState.DepthRead;
        if (hand)
        {
            Vector3 back = -new Vector3(p.velocity.X, -p.velocity.Y, Projectile3D.GetVz(p)) / 16f;
            for (int i = 4; i > 0; i--) // its trail
                Draw(gd, effect, tex, HandQuad(p, right, eye, tex.Width, tex.Height,
                    Color.Black * p.Opacity * ((5f - i) / 15f), back * i, Quads));
            Color glow = Color.Lerp(Color.Red, Color.White, 0.5f) * 0.5f * p.Opacity;
            for (int i = 0; i < 4; i++)
            {
                (float sin, float cos) = MathF.SinCos(p.rotation + p.ai[0] / 30f * MathHelper.TwoPi + i * MathHelper.PiOver2);
                Draw(gd, effect, tex, HandQuad(p, right, eye, tex.Width, tex.Height, glow,
                    (right * cos - Vector3.Up * sin) * (6f / 16f), Quads));
            }
            Draw(gd, effect, tex, HandQuad(p, right, eye, tex.Width, tex.Height, Color.Black * p.Opacity, Vector3.Zero, Quads));
        }
        else
        {
            // Vanilla's white glow while new is added light, which this pass has no blending for.
            bool spike = p.type == ProjectileID.DeerclopsIceSpike;
            float flash = Utils.Remap(p.ai[0], 0f, spike ? 20f : 30f, 0.5f, 0f);
            Color shade = p.GetAlpha(light);
            shade = Color.Lerp(shade, Color.White * (shade.A / 255f), flash);
            DrawSolid(gd, effect, tex, spike ? SpikeQuad(p, right, eye, tex.Width, tex.Height, shade, Quads)
                : RubbleQuad(p, right, eye, tex.Width, tex.Height, shade, Quads));
        }
        effect.ReferenceAlpha = cutoff;
        gd.DepthStencilState = depth;
        return true;
    }
}
