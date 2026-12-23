using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.Audio;
using Terraria.ModLoader;

namespace Terrarium3D;

// Full 3D mob physics & steering AI, active whenever TerrariumSystem.Active3D.
// When a mob is controlled, Enemy3DGlobalNPC.PreAI returns false so vanilla 2D
// AI stops driving X/Y on a straight rail; instead this file integrates a true
// 3D velocity (tiles/sec, +Y up) against World3D voxels, steers a real Yaw
// heading through X and Z, and syncs npc.Bottom / npc.velocity back so
// Terraria's FindFrame animation (slime squish, zombie walk, eye rotation,
// bird flap) stays alive. Allocation-free per tick: one struct array.
public static class Enemy3D
{
    private const float Gravity = 28f;
    // Same float32 ULP issue as Player3D: ULP at X in [8192, 16384) is
    // 0.000977f, so Eps/Skin must exceed it or the push-out still overlaps.
    private const float Eps = 0.002f;
    private const float Skin = 0.003f;
    private const float MinZ = 0.7f;
    private const float ControlRange = 110f;
    private const float TownSightRange = 60f; // vanilla moves town NPCs home only out of sight

    private struct MobState
    {
        public bool Active;
        public Vector3 Pos; // feet/bottom, tile coords: X = px/16, Y = -bottom/16, Z in depth
        public Vector3 Vel; // tiles/sec, +Y up
        public float Yaw; // horizontal heading; forward = (-sin(Yaw), 0, -cos(Yaw))
        public float WanderYaw;
        public float TurnSpeed;
        public bool OnGround;
        public float ActionTimer; // hop interval / wander-turn timer / jump cooldown
        public float PauseTimer;
        public float FlankAngle; // deterministic [-0.55, +0.55] so chasers fan out
        public float HomeX; // spawn X for town NPC home-return steering
        public int BossPhase; // boss state machine step / last HP step (King Slime)
        public int BossCounter; // hop count / dash chain count / last HP threshold
        public float BossTimer; // state timer / stuck timer
        public Vector3 DashDir; // locked 3D charge vector (Eye of Cthulhu)
    }

    private static readonly MobState[] States = new MobState[Main.maxNPCs];
    private static float _wanderTime;

    public static void Reset()
    {
        Array.Clear(States, 0, States.Length);
        _wanderTime = 0f;
    }

    public static bool IsBossSupportedIn3D(NPC npc)
        => npc != null && npc.active && npc.type is NPCID.KingSlime or NPCID.EyeofCthulhu;

    // Only single-segment mobs near the player get 3D physics, plus the two
    // 3D-supported bosses. Bosses, worms (realLife >= 0 / aiStyle 6) and
    // distant mobs keep vanilla AI; bosses use a 140-tile range so they stay
    // active across the entire 96-block valley.
    public static bool IsControlling(NPC npc)
    {
        if (!TerrariumSystem.Active3D || npc == null || !npc.active || npc.whoAmI < 0 || npc.whoAmI >= States.Length)
            return false;
        if (!IsBossSupportedIn3D(npc) && npc.boss)
            return false;
        if (npc.realLife >= 0 || npc.aiStyle == NPCAIStyleID.Worm)
            return false;
        // Cursed, or Skeletron is dead: vanilla's AI is what removes him.
        if (npc.type == NPCID.OldMan && (npc.ai[3] == 1f || NPC.downedBoss3))
            return false;
        float range = npc.boss ? 140f : ControlRange;
        float dx = npc.Center.X / 16f - TerrariumSystem.Player.Position.X;
        float dz = GetZ(npc) - TerrariumSystem.Player.Position.Z;
        return dx * dx + dz * dz <= range * range;
    }

    public static float GetZ(NPC npc)
    {
        if (npc != null && npc.active && npc.whoAmI >= 0 && npc.whoAmI < States.Length && States[npc.whoAmI].Active)
            return States[npc.whoAmI].Pos.Z;
        return World3D.HomeZ + 0.5f;
    }

    public static Vector3 GetWorldBottom(NPC npc)
    {
        if (npc != null && npc.whoAmI >= 0 && npc.whoAmI < States.Length && States[npc.whoAmI].Active)
            return States[npc.whoAmI].Pos;
        return new Vector3(npc.Center.X / 16f, -npc.Bottom.Y / 16f, GetZ(npc));
    }

    public static Vector3 GetWorldCenter(NPC npc)
        => GetWorldBottom(npc) + new Vector3(0f, Math.Max(0.5f, npc.height / 32f), 0f);

    // Projects the mob's 3D horizontal facing onto the camera's right vector.
    // Terraria flips the sprite horizontally when npc.spriteDirection == 1.
    public static bool GetSpriteFlip(NPC npc, Vector3 camRight)
    {
        if (npc != null && npc.whoAmI >= 0 && npc.whoAmI < States.Length && States[npc.whoAmI].Active)
        {
            float yaw = States[npc.whoAmI].Yaw;
            float dot = -MathF.Sin(yaw) * camRight.X - MathF.Cos(yaw) * camRight.Z;
            if (dot > 0.08f) return true;
            if (dot < -0.08f) return false;
        }
        return npc != null && npc.spriteDirection == 1;
    }

    public static void ApplyKnockback(NPC npc, Vector3 impulse)
    {
        if (npc == null || npc.whoAmI < 0 || npc.whoAmI >= States.Length || !States[npc.whoAmI].Active)
            return;
        if (npc.boss || npc.knockBackResist <= 0.01f)
            return; // bosses shouldn't get punted into space
        States[npc.whoAmI].Vel += impulse;
        if (impulse.Y > 0.5f)
            States[npc.whoAmI].OnGround = false;
    }

    public static void Update(float dt, Player3D player)
    {
        if (player == null || !TerrariumSystem.Active3D)
            return;
        dt = Math.Clamp(dt, 0f, 0.05f);
        if (dt <= 0f || Main.npc == null)
            return;
        _wanderTime += dt;

        for (int i = 0; i < States.Length && i < Main.npc.Length; i++)
        {
            NPC npc = Main.npc[i];
            if (!npc.active || !IsControlling(npc))
            {
                States[i].Active = false;
                continue;
            }

            ref MobState s = ref States[i];
            bool justInit = !s.Active;
            float halfW = npc.boss ? Math.Clamp(npc.width / 32f, 0.8f, 3.6f) : Math.Clamp(npc.width / 32f, 0.28f, 1.25f);
            float height = npc.boss ? Math.Clamp(npc.height / 16f, 1.5f, 6.5f) : Math.Clamp(npc.height / 16f, 0.65f, 3.0f);
            if (justInit)
            {
                Initialize(ref s, npc, i);
                if (npc.type == NPCID.KingSlime)
                {
                    s.Pos.Z = Math.Clamp(player.Position.Z + (Main.rand.NextFloat() * 14f - 7f), halfW + 1f, World3D.Depth - halfW - 1f);
                    s.BossPhase = 0; s.BossCounter = 0; s.BossTimer = 0f; s.DashDir = Vector3.Zero;
                    s.ActionTimer = 0.75f + Main.rand.NextFloat() * 0.5f;
                }
                else if (npc.type == NPCID.EyeofCthulhu)
                {
                    s.Pos = player.Position + new Vector3(12f, 10f, 0f);
                    s.Pos.Z = Math.Clamp(s.Pos.Z, halfW + 1f, World3D.Depth - halfW - 1f);
                    s.Pos.X = Math.Clamp(s.Pos.X, 2f, Math.Max(2f, Main.maxTilesX - 2f));
                    s.Vel = Vector3.Zero;
                    s.OnGround = false;
                    s.BossPhase = 0; s.BossCounter = 0; s.BossTimer = 4.2f; s.DashDir = Vector3.Zero;
                    s.ActionTimer = 1.35f;
                }
            }
            if (npc.townNPC)
                KeepAtHome(ref s, npc, player, halfW, height, justInit);
            else if (justInit && IsPassive(npc))
                StandClear(ref s, halfW, height);
            bool wasOnGround = s.OnGround;
            float prevY = s.Pos.Y;

            if (npc.type == NPCID.EyeofCthulhu)
            {
                SteerEyeOfCthulhu(ref s, npc, player, dt);
                s.Pos += s.Vel * dt; // free 3D flight, no solid tile collision (noTileCollide)
                s.OnGround = false;
                s.Pos.Z = Math.Clamp(s.Pos.Z, halfW + 1f, World3D.Depth - halfW - 1f);
            }
            else if (npc.type == NPCID.KingSlime)
            {
                SteerKingSlime(ref s, npc, player, dt, halfW, height);
                s.Vel.Y -= Gravity * dt;
                MoveAxis(ref s, ref s.Vel.X, dt, axis: 0, halfW, height, wasOnGround, allowStep: true);
                MoveAxis(ref s, ref s.Vel.Z, dt, axis: 2, halfW, height, wasOnGround, allowStep: true);
                MoveAxis(ref s, ref s.Vel.Y, dt, axis: 1, halfW, height, wasOnGround, allowStep: false);
                if (s.Vel.Y <= 0f)
                    TryLandOnPlatform(ref s, prevY, halfW);
            }
            else if (IsFlyer(npc))
            {
                SteerFlyer(ref s, npc, player, dt);
                MoveAxis(ref s, ref s.Vel.X, dt, axis: 0, halfW, height, wasOnGround: false, allowStep: false);
                MoveAxis(ref s, ref s.Vel.Z, dt, axis: 2, halfW, height, wasOnGround: false, allowStep: false);
                MoveAxis(ref s, ref s.Vel.Y, dt, axis: 1, halfW, height, wasOnGround: false, allowStep: false);
                s.OnGround = false;
            }
            else
            {
                (float targetYaw, float speed, float turnRate, bool drive) = SteerGround(ref s, npc, player, dt);
                TurnToward(ref s.Yaw, targetYaw, turnRate, dt);
                if (drive && wasOnGround)
                {
                    s.Vel.X = -MathF.Sin(s.Yaw) * speed;
                    s.Vel.Z = -MathF.Cos(s.Yaw) * speed;
                }
                else if (wasOnGround)
                {
                    // Pausing / waiting: strong ground friction.
                    s.Vel.X = 0f;
                    s.Vel.Z = 0f;
                }
                s.Vel.Y -= Gravity * dt;
                MoveAxis(ref s, ref s.Vel.X, dt, axis: 0, halfW, height, wasOnGround, allowStep: true);
                MoveAxis(ref s, ref s.Vel.Z, dt, axis: 2, halfW, height, wasOnGround, allowStep: true);
                MoveAxis(ref s, ref s.Vel.Y, dt, axis: 1, halfW, height, wasOnGround, allowStep: false);
                if (s.Vel.Y <= 0f)
                    TryLandOnPlatform(ref s, prevY, halfW);
            }

            if (Main.maxTilesX > 4)
                s.Pos.X = Math.Clamp(s.Pos.X, 2f, Main.maxTilesX - 2f);
            s.Pos.Z = Math.Clamp(s.Pos.Z, halfW + 0.1f, World3D.Depth - halfW - 0.1f);
            SyncBack(npc, s);
        }
    }

    private static void Initialize(ref MobState s, NPC npc, int i)
    {
        float homeZ = World3D.HomeZ + 0.5f;
        float z = IsPassive(npc)
            ? Math.Clamp(homeZ + (Hash01(i, 7) * 12f - 6f), MinZ, World3D.Depth - MinZ)
            : Math.Clamp(homeZ + (Hash01(i, 9) * 8f - 4f), MinZ, World3D.Depth - MinZ);
        bool isServant = npc.type == NPCID.ServantofCthulhu;
        if (!isServant && !npc.townNPC && !npc.boss && !IsPassive(npc))
        {
            // Hostile mobs spawn around the player's Z band, not HomeZ, so
            // they engage across the 96-block valley instead of sitting
            // stuck in the middle until the player approaches.
            z = TerrariumSystem.Player.Position.Z + (Hash01(i, 17) - 0.5f) * 28f;
        }
        if (isServant && Main.npc != null)
        {
            // Spawn near an active Eye's Z so Servants fly out of it in 3D.
            for (int j = 0; j < Main.npc.Length; j++)
            {
                if (Main.npc[j].active && Main.npc[j].type == NPCID.EyeofCthulhu)
                {
                    z = Math.Clamp(GetZ(Main.npc[j]) + (Hash01(i, 9) * 4f - 2f), MinZ, World3D.Depth - MinZ);
                    break;
                }
            }
        }
        s.Active = true;
        s.Pos = new Vector3(npc.Center.X / 16f, -npc.Bottom.Y / 16f, z);
        if (!isServant && !npc.townNPC && !npc.boss && !IsPassive(npc))
        {
            // Clamp the player's-band Z into the walkable band for this depth.
            if (-s.Pos.Y < Main.worldSurface + 2 && World3D.Depth >= 60)
                s.Pos.Z = Math.Clamp(s.Pos.Z, 12f, World3D.Depth - 12f);
            else if (-s.Pos.Y >= Main.worldSurface + 2 && World3D.Depth > 40)
                s.Pos.Z = Math.Clamp(s.Pos.Z, World3D.UndergroundZMin + 1.5f, World3D.UndergroundZMax - 1.5f);
            else
                s.Pos.Z = Math.Clamp(s.Pos.Z, MinZ + 1f, World3D.Depth - MinZ - 1f);
            // Never embed the mob inside a solid voxel at its feet.
            if (World3D.IsSolid((int)MathF.Floor(s.Pos.X), (int)MathF.Floor(-s.Pos.Y) - 1, (int)MathF.Floor(s.Pos.Z)))
            {
                s.Pos.Z = Math.Clamp(TerrariumSystem.Player.Position.Z, MinZ, World3D.Depth - MinZ);
                if (World3D.IsSolid((int)MathF.Floor(s.Pos.X), (int)MathF.Floor(-s.Pos.Y) - 1, (int)MathF.Floor(s.Pos.Z)))
                    s.Pos.Z = homeZ;
            }
        }
        s.Vel = Vector3.Zero;
        float yaw = (Hash01(i, 360) - 0.5f) * MathHelper.TwoPi;
        s.Yaw = yaw;
        s.WanderYaw = yaw;
        s.TurnSpeed = (Hash01(i, 2) < 0.5f ? -1f : 1f) * (0.25f + Hash01(i, 5) * 0.35f);
        s.OnGround = false;
        s.ActionTimer = Hash01(i, 10);
        s.PauseTimer = 0f;
        s.FlankAngle = (Hash01(i, 11) - 0.5f) * 1.1f;
        s.HomeX = s.Pos.X;
        s.BossPhase = 0; s.BossCounter = 0; s.BossTimer = 0f; s.DashDir = Vector3.Zero;
    }

    // PreAI replaces the vanilla AI, and with it the rule that puts a town NPC back
    // home at night (the Old Man always) while nobody is looking.
    private static void KeepAtHome(ref MobState s, NPC npc, Player3D player, float halfW, float height, bool justInit)
    {
        bool oldMan = npc.type == NPCID.OldMan;
        int homeX = oldMan ? Main.dungeonX : npc.homeTileX;
        int homeY = oldMan ? Main.dungeonY : npc.homeTileY;
        if ((oldMan || !npc.homeless) && WorldGen.InWorld(homeX, homeY, 20))
        {
            s.HomeX = homeX + 0.5f;
            if (oldMan || !Main.dayTime || Main.raining || Main.eclipse || Main.slimeRain)
            {
                while (!WorldGen.SolidOrSlopedTile(homeX, homeY) && homeY < Main.maxTilesY - 20)
                    homeY++;
                bool away = MathF.Abs(s.Pos.X - s.HomeX) > 14f || MathF.Abs(s.Pos.Y + homeY) > 6f;
                bool unseen = MathF.Abs(s.Pos.X - player.Position.X) > TownSightRange
                    && MathF.Abs(s.HomeX - player.Position.X) > TownSightRange;
                // The Old Man may already be lost near the player when 3D takes over.
                if (away && (unseen || (oldMan && justInit)))
                {
                    s.Pos = new Vector3(s.HomeX, -homeY, World3D.HomeZ + 0.5f);
                    s.Vel = Vector3.Zero;
                    justInit = true;
                }
            }
        }
        if (justInit)
            StandClear(ref s, halfW, height);
    }

    // Other layers can be solid where the vanilla slice is open: take the nearest
    // depth with room for the body, preferably with ground under it.
    private static void StandClear(ref MobState s, float halfW, float height)
    {
        float wanted = s.Pos.Z;
        float clear = World3D.HomeZ + 0.5f;
        bool anyClear = false;
        for (int step = 0; step <= 24; step++)
        {
            s.Pos.Z = wanted + (step % 2 == 0 ? step / 2 : -(step + 1) / 2);
            if (s.Pos.Z < halfW + 0.1f || s.Pos.Z > World3D.Depth - halfW - 0.1f
                || AabbHitsSolid(ref s, halfW, height, out _, out _, out _, out _, out _, out _))
                continue;
            float ground = GroundTopBelow(ref s);
            if (ground > float.MinValue && s.Pos.Y - ground <= 3f)
                return;
            if (!anyClear)
            {
                anyClear = true;
                clear = s.Pos.Z;
            }
        }
        s.Pos.Z = clear;
    }

    private static void SyncBack(NPC npc, MobState s)
    {
        npc.Bottom = new Vector2(s.Pos.X * 16f, -s.Pos.Y * 16f);
        npc.velocity = new Vector2(s.Vel.X * (16f / 60f), -s.Vel.Y * (16f / 60f));
        float headingX = -MathF.Sin(s.Yaw);
        if (MathF.Abs(headingX) > 0.1f)
        {
            npc.direction = headingX >= 0f ? 1 : -1;
            npc.spriteDirection = npc.direction;
        }
    }

    private static bool IsFlyer(NPC npc)
        => npc.noGravity || npc.aiStyle == NPCAIStyleID.DemonEye || npc.aiStyle == NPCAIStyleID.Flying
            || npc.aiStyle == NPCAIStyleID.Bat || npc.aiStyle == NPCAIStyleID.FlyingFish;

    // Wild critters have friendly == false (hittable / Bug Net-able) but
    // damage == 0 / catchItem > 0 / CountsAsCritter; friendly alone misses them.
    internal static bool IsPassive(NPC npc)
    {
        if (npc == null)
            return false;
        if (npc.friendly || npc.townNPC || npc.damage <= 0 || npc.catchItem > 0)
            return true;
        if (npc.type >= NPCID.None && npc.type < NPCID.Sets.CountsAsCritter.Length && NPCID.Sets.CountsAsCritter[npc.type])
            return true;
        if (npc.type >= NPCID.None && npc.type < NPCID.Sets.TownCritter.Length && NPCID.Sets.TownCritter[npc.type])
            return true;
        // Owl/Seagull use Bird, Turtle uses Passive in 1.4.4 (no such AI styles).
        return npc.aiStyle is NPCAIStyleID.Passive or NPCAIStyleID.Bird or NPCAIStyleID.Butterfly
            or NPCAIStyleID.Firefly or NPCAIStyleID.Snail or NPCAIStyleID.CritterWorm
            or NPCAIStyleID.Duck or NPCAIStyleID.Ladybug or NPCAIStyleID.Dragonfly
            or NPCAIStyleID.WaterStrider or NPCAIStyleID.Seahorse;
    }

    private static bool IsNoAggro(NPC npc)
    {
        if (IsPassive(npc))
            return true;
        return Main.LocalPlayer != null && npc.type >= NPCID.None
            && npc.type < Main.LocalPlayer.npcTypeNoAggro.Length
            && Main.LocalPlayer.npcTypeNoAggro[npc.type];
    }

    // Vanilla: unhurt daytime surface green/blue/etc. slimes hop peacefully
    // until hurt or night; slime rain makes them aggressive.
    private static bool IsDaytimePassiveSlime(NPC npc)
    {
        return npc.aiStyle == NPCAIStyleID.Slime && Main.dayTime && !Main.slimeRain
            && npc.life >= npc.lifeMax && npc.Center.Y / 16f < Main.worldSurface
            && npc.netID is NPCID.GreenSlime or NPCID.BlueSlime or NPCID.UmbrellaSlime
            or NPCID.Pinky or NPCID.SlimeRibbonWhite or NPCID.SlimeRibbonYellow
            or NPCID.SlimeRibbonGreen or NPCID.SlimeRibbonRed or NPCID.SlimeMasked;
    }

    // Ground archetypes return (targetYaw, speed, turnRate, driveHorizontal).
    // driveHorizontal only applies while grounded; hops/jumps set Vel.Y here.
    private static (float, float, float, bool) SteerGround(ref MobState s, NPC npc, Player3D player, float dt)
    {
        float dx = player.Position.X - s.Pos.X;
        float dz = player.Position.Z - s.Pos.Z;
        float distH = MathF.Sqrt(dx * dx + dz * dz);

        if (npc.townNPC)
            return SteerTown(ref s, npc, player, dt, dx, dz, distH);
        if (IsPassive(npc))
            return SteerCritter(ref s, npc, player, dt, dx, dz, distH);
        if (npc.aiStyle == NPCAIStyleID.Slime)
            return SteerSlime(ref s, npc, player, dt, dx, dz, distH);
        return SteerFighter(ref s, npc, player, dt, dx, dz, distH);
    }

    private static (float, float, float, bool) SteerSlime(ref MobState s, NPC npc, Player3D player, float dt, float dx, float dz, float distH)
    {
        if (!s.OnGround)
            return (s.Yaw, 0f, 0f, false); // airborne: keep hop velocity, gravity only

        s.ActionTimer -= dt;
        float desired = s.WanderYaw;
        if (!IsNoAggro(npc) && !IsDaytimePassiveSlime(npc) && distH < 24f && distH > 0.01f)
            desired = YawFromVector(dx, dz) + s.FlankAngle * 0.5f;
        else
        {
            s.WanderYaw += s.TurnSpeed * dt;
            desired = s.WanderYaw;
        }
        TurnToward(ref s.Yaw, desired, 2.5f, dt);
        if (s.ActionTimer > 0f)
            return (s.Yaw, 0f, 0f, false); // waiting, turning gently

        // Hop! Higher if an obstacle is directly ahead.
        bool obstacle = World3D.IsSolid((int)MathF.Floor(s.Pos.X - MathF.Sin(s.Yaw) * 1.2f),
            -(int)MathF.Floor(s.Pos.Y + 0.5f) - 1,
            (int)MathF.Floor(s.Pos.Z - MathF.Cos(s.Yaw) * 1.2f));
        s.Vel.Y = obstacle ? 13.5f : 9.5f + Main.rand.NextFloat() * 4f; // 9.5..13.5
        s.OnGround = false;
        s.ActionTimer = 0.9f + Main.rand.NextFloat() * 1.2f; // 0.9..2.1s wait
        return (s.Yaw, 4.2f + Main.rand.NextFloat() * 2.6f, 0f, true); // 4.2..6.8 tiles/s
    }

    private static (float, float, float, bool) SteerFighter(ref MobState s, NPC npc, Player3D player, float dt, float dx, float dz, float distH)
    {
        if (s.ActionTimer > 0f)
            s.ActionTimer -= dt;

        float engageRange = npc.aiStyle == NPCAIStyleID.Spider ? 34f : 32f;
        if (distH <= engageRange && !IsNoAggro(npc))
        {
            float flank = distH <= 4f ? 0f : s.FlankAngle * Math.Clamp((distH - 4f) / 4f, 0f, 1f);
            float target = YawFromVector(dx, dz) + flank;
            if (s.OnGround && s.ActionTimer <= 0f &&
                (PlayerHigher(player, s) || TallWallAhead(ref s)))
            {
                s.Vel.Y = 10.5f;
                s.OnGround = false;
                s.ActionTimer = 0.7f;
            }
            return (target, 3.2f + Hash01(npc.whoAmI, 7) * 2.3f, 3.5f, true);
        }

        // Wander: curved patrol, occasional pauses, avoid walls and drops.
        if (s.PauseTimer > 0f)
        {
            s.PauseTimer -= dt;
            return (s.Yaw, 0f, 0f, false);
        }
        if (s.ActionTimer <= 0f)
        {
            s.TurnSpeed = (Main.rand.NextBool() ? -1f : 1f) * (0.3f + Main.rand.NextFloat() * 0.4f);
            s.ActionTimer = 4f + Main.rand.NextFloat() * 5f;
            if (Main.rand.NextFloat() < 0.3f)
                s.PauseTimer = 1.0f + Main.rand.NextFloat() * 1.5f;
        }
        else
            s.ActionTimer -= dt;
        s.WanderYaw += s.TurnSpeed * dt;
        if (ProbeBlocked(ref s))
            s.WanderYaw += MathF.Sign(s.TurnSpeed == 0f ? 1f : s.TurnSpeed) * 2.4f * dt;
        return (s.WanderYaw, 1.8f + Hash01(npc.whoAmI, 7) * 0.8f, 2.0f, true);
    }

    private static (float, float, float, bool) SteerTown(ref MobState s, NPC npc, Player3D player, float dt, float dx, float dz, float distH)
    {
        if (Main.LocalPlayer?.talkNPC == npc.whoAmI)
            return (YawFromVector(dx, dz), 0f, 2.5f, false); // listening
        if (s.PauseTimer > 0f)
        {
            s.PauseTimer -= dt;
            if (distH < 6f && distH > 0.01f)
                return (YawFromVector(dx, dz), 0f, 2.5f, false); // face the player while resting
            return (s.Yaw, 0f, 0f, false);
        }
        if (s.ActionTimer <= 0f)
        {
            s.TurnSpeed = (Main.rand.NextBool() ? -1f : 1f) * (0.2f + Main.rand.NextFloat() * 0.3f);
            s.ActionTimer = 5f + Main.rand.NextFloat() * 6f;
            if (Main.rand.NextFloat() < 0.4f)
                s.PauseTimer = 1.5f + Main.rand.NextFloat() * 2.5f; // 1.5..4s stop
        }
        else
            s.ActionTimer -= dt;

        // Turn on the spot at a wall or ledge: walking on while turning went over it.
        if (ProbeBlocked(ref s))
        {
            s.WanderYaw = s.Yaw + (s.TurnSpeed < 0f ? -0.6f : 0.6f);
            return (s.WanderYaw, 0f, 2.4f, false);
        }
        float target = s.WanderYaw;
        if (MathF.Abs(s.Pos.X - s.HomeX) > 12f)
            target = YawFromVector(s.HomeX - s.Pos.X, 0f); // curve gently back home
        else
        {
            s.WanderYaw += s.TurnSpeed * dt;
            target = s.WanderYaw;
        }
        return (target, 1.2f + Hash01(npc.whoAmI, 7) * 0.8f, 2.0f, true);
    }

    private static (float, float, float, bool) SteerCritter(ref MobState s, NPC npc, Player3D player, float dt, float dx, float dz, float distH)
    {
        // Crawlers stroll gently; hoppers (bunnies, frogs, grasshoppers) hop.
        bool crawler = npc.aiStyle is NPCAIStyleID.Snail or NPCAIStyleID.CritterWorm
            or NPCAIStyleID.WaterStrider || npc.netID == NPCID.Turtle;

        // Dart away in a curved arc if a real hostile mob is right next to them.
        // Never dart from other passive critters, and never toward/face the player.
        for (int j = 0; j < Main.npc.Length; j++)
        {
            NPC other = Main.npc[j];
            if (j == npc.whoAmI || !other.active || other.lifeMax <= 5
                || IsPassive(other) || other.damage <= 0)
                continue;
            float ox = other.Center.X / 16f - s.Pos.X;
            float oz = GetZ(other) - s.Pos.Z;
            if (ox * ox + oz * oz < 3.5f * 3.5f && (ox != 0f || oz != 0f))
            {
                float away = YawFromVector(-ox, -oz) + 0.6f;
                if (crawler)
                    return (away, 2.2f, 4f, true); // gentle ground dart, no leap
                if (s.OnGround && s.ActionTimer <= 0f)
                {
                    s.Vel.Y = 6.5f + Main.rand.NextFloat() * 2f;
                    s.OnGround = false;
                    s.ActionTimer = 1.5f + Main.rand.NextFloat() * 2f;
                    return (away, 4.5f, 6f, true);
                }
                return (away, 4.5f, 6f, true);
            }
        }

        if (!s.OnGround)
            return (s.Yaw, 0f, 0f, false);

        if (s.PauseTimer > 0f)
        {
            s.PauseTimer -= dt;
            return (s.Yaw, 0f, 0f, false); // gentle pause, no player-facing
        }

        if (s.ActionTimer <= 0f)
        {
            if (crawler)
            {
                // Gentle stroll: slow turn, occasional pause, no hop/leap.
                s.WanderYaw += (Main.rand.NextBool() ? -1f : 1f) * (0.3f + Main.rand.NextFloat() * 0.4f);
                s.ActionTimer = 3f + Main.rand.NextFloat() * 4f;
                if (Main.rand.NextFloat() < 0.35f)
                    s.PauseTimer = 1f + Main.rand.NextFloat() * 2f;
                return (s.WanderYaw, 1.0f + Main.rand.NextFloat() * 0.7f, 2.5f, true);
            }
            // Playful little hop across X and Z.
            s.Vel.Y = 6.5f + Main.rand.NextFloat() * 2f;
            s.OnGround = false;
            s.ActionTimer = 2f + Main.rand.NextFloat() * 3f;
            s.WanderYaw += (Main.rand.NextBool() ? -1f : 1f) * (0.5f + Main.rand.NextFloat() * 0.5f);
            return (s.WanderYaw, 2.5f + Main.rand.NextFloat() * 1.5f, 4f, true);
        }
        s.ActionTimer -= dt;
        s.WanderYaw += s.TurnSpeed * dt;
        if (ProbeBlocked(ref s))
            s.WanderYaw += MathF.Sign(s.TurnSpeed == 0f ? 1f : s.TurnSpeed) * 2.4f * dt;
        return (s.WanderYaw, 1.8f + Hash01(npc.whoAmI, 7) * 1.2f, 2.5f, true);
    }

    private static void SteerFlyer(ref MobState s, NPC npc, Player3D player, float dt)
    {
        Vector3 center = s.Pos + new Vector3(0f, Math.Max(0.5f, npc.height / 32f), 0f);
        Vector3 eye = player.Position + new Vector3(0f, Player3D.EyeHeight, 0f);
        float phase = _wanderTime * 2.2f + npc.whoAmI * 1.37f;
        Vector3 desiredPoint;
        float speed;

        bool hostile = !IsNoAggro(npc);
        float distSqEye = Vector3.DistanceSquared(center, eye);

        if (hostile && distSqEye <= 28f * 28f)
        {
            // Swooping, banking pursuit: orbit/diving sine offset around the eye.
            Vector3 toPlayer = eye - center;
            float horiz = MathF.Sqrt(toPlayer.X * toPlayer.X + toPlayer.Z * toPlayer.Z);
            Vector3 right = horiz > 0.01f
                ? new Vector3(toPlayer.Z / horiz, 0f, -toPlayer.X / horiz)
                : Vector3.UnitX;
            desiredPoint = eye + right * (MathF.Sin(phase) * 1.5f) + new Vector3(0f, MathF.Sin(phase * 1.3f) * 0.5f, 0f);
            speed = 6.5f;
        }
        else if (!hostile && distSqEye < 9f) // within 3 tiles: flutter gently away, slightly up
        {
            Vector3 away = new Vector3(center.X - player.Position.X, 0f, center.Z - player.Position.Z);
            if (away.LengthSquared() < 0.01f)
                away = new Vector3(-MathF.Sin(s.WanderYaw), 0f, -MathF.Cos(s.WanderYaw));
            else
                away.Normalize();
            desiredPoint = center + away * 6f + new Vector3(0f, 1.5f, 0f);
            speed = 3.5f;
        }
        else
        {
            // Free natural flutter / patrol: curved 3D arcs, gentle bob,
            // never orbiting or swarming the player's head.
            s.WanderYaw += s.TurnSpeed * dt;
            Vector3 forward = new Vector3(-MathF.Sin(s.WanderYaw), 0f, -MathF.Cos(s.WanderYaw));
            float desiredY = center.Y + MathF.Sin(phase) * 1.2f; // zero-mean bob around altitude
            float groundTop = GroundTopBelow(ref s);
            if (groundTop > float.MinValue)
            {
                float above = s.Pos.Y - groundTop; // feet above ground top
                if (above < 2f)
                    desiredY = groundTop + 2.5f; // keep >= ~2 tiles above ground
                else if (above > 10f)
                    desiredY = groundTop + 10f; // gently settle back to <= ~10 tiles
            }
            desiredPoint = center + forward * 6f + new Vector3(0f, desiredY - center.Y, 0f);
            speed = hostile ? 3.5f : 3.0f;
        }

        Vector3 dir = desiredPoint - center;
        if (dir.LengthSquared() > 0.0001f)
        {
            dir.Normalize();
            s.Vel = Vector3.Lerp(s.Vel, dir * speed, Math.Min(1f, 3.5f * dt));
        }

        // Softly steer away from solid tiles unless the mob ignores collision.
        if (!npc.noTileCollide)
        {
            float px = s.Pos.X - MathF.Sin(s.Yaw) * 1.2f;
            float pz = s.Pos.Z - MathF.Cos(s.Yaw) * 1.2f;
            if (World3D.IsSolid((int)MathF.Floor(px), -(int)MathF.Floor(s.Pos.Y) - 1, (int)MathF.Floor(pz)))
            {
                Vector3 side = new Vector3(MathF.Cos(s.Yaw), 0f, -MathF.Sin(s.Yaw));
                s.Vel = Vector3.Lerp(s.Vel, Vector3.Up * 2.5f + side * 3f, Math.Min(1f, 6f * dt));
            }
        }

        if (MathF.Abs(s.Vel.X) > 0.5f || MathF.Abs(s.Vel.Z) > 0.5f)
            TurnToward(ref s.Yaw, YawFromVector(s.Vel.X, s.Vel.Z), 5f, dt);
    }
    // Spawn an NPC at a pixel position and stamp its 3D state so the next
    // Update tick uses the given Z instead of re-running Initialize.
    private static int SpawnStamped(int type, Vector2 pixel, float z)
    {
        try
        {
            int idx = NPC.NewNPC(Terraria.Entity.GetSource_NaturalSpawn(), (int)pixel.X, (int)pixel.Y, type);
            if (idx < 0 || idx >= States.Length || Main.npc == null || !Main.npc[idx].active)
                return -1;
            NPC spawned = Main.npc[idx];
            States[idx].Active = true;
            States[idx].Pos = new Vector3(spawned.Center.X / 16f, -spawned.Bottom.Y / 16f,
                Math.Clamp(z, MinZ, World3D.Depth - MinZ));
            States[idx].Vel = Vector3.Zero;
            float yaw = (Hash01(idx, 360) - 0.5f) * MathHelper.TwoPi;
            States[idx].Yaw = yaw;
            States[idx].WanderYaw = yaw;
            States[idx].TurnSpeed = (Hash01(idx, 2) < 0.5f ? -1f : 1f) * (0.25f + Hash01(idx, 5) * 0.35f);
            States[idx].OnGround = false;
            States[idx].ActionTimer = Hash01(idx, 10);
            States[idx].PauseTimer = 0f;
            States[idx].FlankAngle = (Hash01(idx, 11) - 0.5f) * 1.1f;
            States[idx].HomeX = States[idx].Pos.X;
            States[idx].BossPhase = 0; States[idx].BossCounter = 0;
            States[idx].BossTimer = 0f; States[idx].DashDir = Vector3.Zero;
            return idx;
        }
        catch { return -1; }
    }

    // Highest solid/platform top at (x, z) scanning down from searchFromY + 2.
    private static bool FindGroundTop(float x, float z, float searchFromY, out float topY)
    {
        topY = float.MinValue;
        int tx = (int)MathF.Floor(x);
        int tz = (int)MathF.Floor(z);
        int iyTop = (int)MathF.Floor(searchFromY + 2f);
        for (int iy = iyTop; iy > iyTop - 20; iy--)
        {
            if (iy < 0 || -iy - 1 >= Main.maxTilesY)
                continue;
            if (World3D.IsSolid(tx, -iy - 1, tz) || World3D.TryGetPlatformType(tx, -iy - 1, tz, out _))
            {
                topY = iy + 1f;
                return true;
            }
        }
        return false;
    }

    private static void SteerKingSlime(ref MobState s, NPC npc, Player3D player, float dt, float halfW, float height)
    {
        _ = halfW; _ = height; // kept for signature parity; teleport uses [6, Depth-6]
        float hpRatio = (float)npc.life / Math.Max(1, npc.lifeMax);
        npc.scale = 0.65f + 0.65f * hpRatio;

        // Slime minion spawns on 15%-HP steps.
        int step = (int)((1f - hpRatio) * 7f);
        if (step > s.BossPhase)
        {
            s.BossPhase = step;
            try
            {
                int count = Main.rand.Next(1, 3); // 1-2 BlueSlimes
                for (int k = 0; k < count; k++)
                    SpawnStamped(NPCID.BlueSlime, new Vector2(s.Pos.X * 16f, -s.Pos.Y * 16f), s.Pos.Z);
            }
            catch { }
        }

        float dx = player.Position.X - s.Pos.X;
        float dz = player.Position.Z - s.Pos.Z;
        float distH = MathF.Sqrt(dx * dx + dz * dz);

        s.BossTimer += dt; // stuck timer, reset on hop/teleport
        if (s.OnGround && (distH > 36f || s.BossTimer > 5.0f))
        {
            Vector3 fromPlayer = new Vector3(s.Pos.X - player.Position.X, 0f, s.Pos.Z - player.Position.Z);
            Vector3 dir = fromPlayer.LengthSquared() > 0.01f
                ? Vector3.Normalize(fromPlayer)
                : new Vector3(-MathF.Sin(s.Yaw), 0f, -MathF.Cos(s.Yaw));
            float tx = Math.Clamp(player.Position.X + dir.X * 12f, 2f, Math.Max(2f, Main.maxTilesX - 2f));
            float tz = Math.Clamp(player.Position.Z + dir.Z * 12f, 6f, Math.Max(6f, World3D.Depth - 6f));
            if (FindGroundTop(tx, tz, player.Position.Y, out float topY))
            {
                s.Pos.Y = topY;
                s.OnGround = true;
            }
            else
                s.OnGround = false;
            s.Pos.X = tx; s.Pos.Z = tz;
            s.Vel = Vector3.Zero;
            s.BossTimer = 0f;
            s.ActionTimer = 0.75f + Main.rand.NextFloat() * 0.5f;
            if (distH > 0.01f)
                s.Yaw = YawFromVector(player.Position.X - tx, player.Position.Z - tz);
            try { SoundEngine.PlaySound(SoundID.Item8, npc.Center); } catch { }
            return;
        }

        if (!s.OnGround)
            return; // airborne: keep hop velocity, gravity only

        if (distH > 0.01f)
            s.Yaw = YawFromVector(dx, dz); // face player in 3D

        if (s.ActionTimer > 0f)
        {
            s.ActionTimer -= dt;
            s.Vel.X = 0f; s.Vel.Z = 0f; // waiting: ground friction
            return;
        }

        // Leap! Every 4th jump is a Royal Mega-Leap.
        bool mega = s.BossCounter % 4 == 3;
        s.BossCounter++;
        float horizSpeed = mega ? 12.5f : 8.5f + Main.rand.NextFloat() * 2f; // 8.5..10.5
        s.Vel.Y = mega ? 20f : 13.5f;
        if (distH > 0.01f)
        {
            s.Vel.X = dx / distH * horizSpeed;
            s.Vel.Z = dz / distH * horizSpeed;
        }
        else
        {
            s.Vel.X = -MathF.Sin(s.Yaw) * horizSpeed;
            s.Vel.Z = -MathF.Cos(s.Yaw) * horizSpeed;
        }
        s.OnGround = false;
        s.BossTimer = 0f;
        s.ActionTimer = hpRatio < 0.5f ? 0.75f + Main.rand.NextFloat() * 0.25f
            : 0.75f + Main.rand.NextFloat() * 0.5f; // faster below 50% HP
        try { SoundEngine.PlaySound(SoundID.Splash, npc.Center); } catch { }
    }

    private static void SteerEyeOfCthulhu(ref MobState s, NPC npc, Player3D player, float dt)
    {
        float hp = (float)npc.life / Math.Max(1, npc.lifeMax);
        npc.rotation = 0f; // keep sprite upright for the 3D billboard
        Vector3 center = s.Pos + new Vector3(0f, Math.Max(0.5f, npc.height / 32f), 0f);

        // Phase 2 transition: activate Terraria's toothed-mouth sprite.
        if (hp <= 0.5f && npc.ai[0] < 3f)
        {
            npc.ai[0] = 3f;
            try { SoundEngine.PlaySound(SoundID.Roar, npc.Center); } catch { }
            s.BossPhase = 0;
            s.BossTimer = 1.8f;
            s.ActionTimer = 1.35f;
        }

        if (s.BossPhase == 0) // State 0: 3D orbit
        {
            s.WanderYaw += (hp <= 0.5f ? 1.9f : 1.2f) * dt; // orbit angle
            Vector3 orbitCenter = player.Position + new Vector3(0f, hp <= 0.5f ? 5.5f : 7.5f, 0f);
            float radius = hp <= 0.5f ? 11.5f : 14f;
            Vector3 desired = orbitCenter + new Vector3(MathF.Cos(s.WanderYaw) * radius, 0f, MathF.Sin(s.WanderYaw) * radius);
            Vector3 dir = desired - center;
            if (dir.LengthSquared() > 0.0001f)
            {
                dir.Normalize();
                s.Vel = Vector3.Lerp(s.Vel, dir * (hp <= 0.5f ? 15f : 12f), Math.Min(1f, 3.5f * dt));
            }
            if (MathF.Abs(s.Vel.X) > 0.5f || MathF.Abs(s.Vel.Z) > 0.5f)
                TurnToward(ref s.Yaw, YawFromVector(s.Vel.X, s.Vel.Z), 5f, dt);

            if (hp > 0.5f) // Phase 1 only: spawn Servants every 1.35s
            {
                if (s.ActionTimer > 0f)
                    s.ActionTimer -= dt;
                else
                {
                    try { SpawnStamped(NPCID.ServantofCthulhu, npc.Center, s.Pos.Z); } catch { }
                    s.ActionTimer = 1.35f;
                }
            }
            s.BossTimer -= dt;
            if (s.BossTimer <= 0f)
            {
                s.BossPhase = 1;
                s.BossCounter = hp <= 0.5f ? (hp <= 0.25f ? 5 : 4) : 3;
                s.BossTimer = 0.45f;
            }
        }
        else if (s.BossPhase == 1) // State 1: telegraph lock-on
        {
            s.Vel = Vector3.Lerp(s.Vel, Vector3.Zero, Math.Min(1f, 6f * dt)); // hover, slow down
            Vector3 toTarget = player.Position + new Vector3(0f, 1.3f, 0f) - center;
            if (toTarget.LengthSquared() > 0.0001f)
            {
                s.DashDir = Vector3.Normalize(toTarget);
                TurnToward(ref s.Yaw, YawFromVector(s.DashDir.X, s.DashDir.Z), 5f, dt);
            }
            s.BossTimer -= dt;
            if (s.BossTimer <= 0f)
            {
                try { SoundEngine.PlaySound(SoundID.Roar, npc.Center); } catch { }
                s.Vel = s.DashDir * (hp <= 0.25f ? 32f : hp <= 0.5f ? 27f : 21f);
                s.BossPhase = 2;
                s.BossTimer = hp <= 0.5f ? 0.65f : 0.90f;
            }
        }
        else if (s.BossPhase == 2) // State 2: 3D charge
        {
            float speed = hp <= 0.25f ? 32f : hp <= 0.5f ? 27f : 21f;
            if (s.BossTimer <= 0.15f)
                speed *= 0.7f; // slight braking at the end
            s.Vel = s.DashDir * speed;
            TurnToward(ref s.Yaw, YawFromVector(s.DashDir.X, s.DashDir.Z), 5f, dt);
            s.BossTimer -= dt;
            if (s.BossTimer <= 0f)
            {
                s.BossCounter--;
                if (s.BossCounter > 0)
                {
                    s.BossPhase = 1;
                    s.BossTimer = hp <= 0.5f ? 0.28f : 0.48f;
                }
                else
                {
                    s.BossPhase = 0;
                    s.BossTimer = hp <= 0.5f ? 2.4f : 4.2f;
                }
            }
        }
    }

    // Top Y (tile coords, +Y up) of the nearest solid voxel <=12 tiles below
    // the feet, or float.MinValue if none. Same -iy-1 row mapping as ProbeBlocked.
    private static float GroundTopBelow(ref MobState s)
    {
        int tx = (int)MathF.Floor(s.Pos.X);
        int tz = (int)MathF.Floor(s.Pos.Z);
        int feet = (int)MathF.Floor(s.Pos.Y);
        for (int d = 1; d <= 12; d++)
        {
            int iy = feet - d;
            if (World3D.IsSolid(tx, -iy - 1, tz))
                return iy + 1f;
        }
        return float.MinValue;
    }


    // Wall taller than 1 block directly ahead (feet+1.5 probe), or player higher up.
    private static bool TallWallAhead(ref MobState s)
    {
        float px = s.Pos.X - MathF.Sin(s.Yaw) * 1.2f;
        float pz = s.Pos.Z - MathF.Cos(s.Yaw) * 1.2f;
        return World3D.IsSolid((int)MathF.Floor(px), -(int)MathF.Floor(s.Pos.Y + 1.5f) - 1, (int)MathF.Floor(pz));
    }

    private static bool PlayerHigher(Player3D player, MobState s) => player.Position.Y - s.Pos.Y > 1.5f;

    // Wall >= 2 high or a drop of >3 tiles directly ahead.
    private static bool ProbeBlocked(ref MobState s)
    {
        float px = s.Pos.X - MathF.Sin(s.Yaw) * 1.2f;
        float pz = s.Pos.Z - MathF.Cos(s.Yaw) * 1.2f;
        int tx = (int)MathF.Floor(px);
        int iz = (int)MathF.Floor(pz);
        if (World3D.IsSolid(tx, -(int)MathF.Floor(s.Pos.Y + 1.5f) - 1, iz))
            return true;
        int feet = (int)MathF.Floor(s.Pos.Y);
        for (int d = 1; d <= 3; d++)
        {
            int iy = feet - d;
            if (World3D.IsSolid(tx, -iy - 1, iz) || World3D.TryGetPlatformType(tx, -iy - 1, iz, out _))
                return false;
        }
        return true;
    }

    // One-way platform landing: snap feet to the highest platform top crossed
    // while falling, only if already at or above it.
    private static void TryLandOnPlatform(ref MobState s, float prevY, float halfW)
    {
        int x0 = (int)MathF.Floor(s.Pos.X - halfW);
        int x1 = (int)MathF.Floor(s.Pos.X + halfW - Eps);
        int z0 = (int)MathF.Floor(s.Pos.Z - halfW);
        int z1 = (int)MathF.Floor(s.Pos.Z + halfW - Eps);
        int iyTop = (int)MathF.Floor(prevY);
        int iyBot = (int)MathF.Floor(s.Pos.Y);
        float bestTop = float.MinValue;
        for (int ix = x0; ix <= x1; ix++)
        for (int iy = iyBot; iy <= iyTop; iy++)
        for (int iz = z0; iz <= z1; iz++)
        {
            if (!World3D.TryGetPlatformType(ix, -iy - 1, iz, out _))
                continue;
            float top = iy + 1f;
            if (prevY >= top - 0.1f && s.Pos.Y < top && top > bestTop)
                bestTop = top;
        }
        if (bestTop > float.MinValue)
        {
            s.Pos.Y = bestTop;
            s.Vel.Y = 0f;
            s.OnGround = true;
        }
    }

    private static bool AabbHitsSolid(ref MobState s, float halfW, float height,
        out int minIx, out int maxIx, out int minIy, out int maxIy, out int minIz, out int maxIz)
    {
        minIx = int.MaxValue; maxIx = int.MinValue;
        minIy = int.MaxValue; maxIy = int.MinValue;
        minIz = int.MaxValue; maxIz = int.MinValue;
        int x0 = (int)MathF.Floor(s.Pos.X - halfW);
        int x1 = (int)MathF.Floor(s.Pos.X + halfW - Eps);
        int y0 = (int)MathF.Floor(s.Pos.Y);
        int y1 = (int)MathF.Floor(s.Pos.Y + height - Eps);
        int z0 = (int)MathF.Floor(s.Pos.Z - halfW);
        int z1 = (int)MathF.Floor(s.Pos.Z + halfW - Eps);
        bool hit = false;
        for (int ix = x0; ix <= x1; ix++)
        for (int iy = y0; iy <= y1; iy++)
        for (int iz = z0; iz <= z1; iz++)
        {
            if (!World3D.IsSolid(ix, -iy - 1, iz))
                continue;
            hit = true;
            if (ix < minIx) minIx = ix;
            if (ix > maxIx) maxIx = ix;
            if (iy < minIy) minIy = iy;
            if (iy > maxIy) maxIy = iy;
            if (iz < minIz) minIz = iz;
            if (iz > maxIz) maxIz = iz;
        }
        return hit;
    }

    private static void MoveAxis(ref MobState s, ref float velocity, float dt, int axis,
        float halfW, float height, bool wasOnGround, bool allowStep)
    {
        if (velocity == 0f && axis != 1)
            return;
        float prevY = s.Pos.Y;
        switch (axis)
        {
            case 0: s.Pos.X += velocity * dt; break;
            case 2: s.Pos.Z += velocity * dt; break;
            case 1: s.Pos.Y += velocity * dt; break;
        }
        if (!AabbHitsSolid(ref s, halfW, height, out int minIx, out int maxIx, out int minIy, out int maxIy, out int minIz, out int maxIz))
        {
            if (axis == 1)
                s.OnGround = false;
            return;
        }
        // 1-block auto step-up for grounded walkers.
        if ((axis == 0 || axis == 2) && wasOnGround && allowStep)
        {
            float baseY = s.Pos.Y;
            s.Pos.Y = baseY + 1.01f;
            bool clear = !AabbHitsSolid(ref s, halfW, height, out _, out _, out _, out _, out _, out _);
            s.Pos.Y = clear ? MathF.Floor(baseY) + 1f : baseY;
            if (clear)
                return;
        }
        switch (axis)
        {
            case 0:
                if (velocity > 0f) s.Pos.X = minIx - halfW - Skin;
                else if (velocity < 0f) s.Pos.X = maxIx + 1f + halfW + Skin;
                velocity = 0f;
                break;
            case 2:
                if (velocity > 0f) s.Pos.Z = minIz - halfW - Skin;
                else if (velocity < 0f) s.Pos.Z = maxIz + 1f + halfW + Skin;
                velocity = 0f;
                break;
            case 1:
                if (velocity > 0f)
                {
                    s.Pos.Y = minIy - height;
                    s.OnGround = false;
                }
                else if (velocity < 0f)
                {
                    float landingY = maxIy + 1f;
                    if (landingY > prevY + 0.5f)
                    {
                        // Side voxel still overlapping (same wall-climb
                        // teleport as Player3D): reject, do not snap up.
                        s.Pos.Y = prevY;
                        s.OnGround = false;
                    }
                    else
                    {
                        s.Pos.Y = landingY;
                        s.OnGround = true;
                    }
                }
                velocity = 0f;
                break;
        }
    }

    private static float YawFromVector(float dx, float dz) => MathF.Atan2(-dx, -dz);

    private static void TurnToward(ref float yaw, float target, float rate, float dt)
    {
        if (rate <= 0f || dt <= 0f)
            return;
        float delta = target - yaw;
        while (delta > MathF.PI) delta -= MathHelper.TwoPi;
        while (delta < -MathF.PI) delta += MathHelper.TwoPi;
        delta = Math.Clamp(delta, -rate * dt, rate * dt);
        yaw += delta;
        while (yaw > MathF.PI) yaw -= MathHelper.TwoPi;
        while (yaw < -MathF.PI) yaw += MathHelper.TwoPi;
    }

    // Deterministic per-NPC value in [0, 1) with no allocation.
    private static float Hash01(int i, int buckets)
        => ((uint)i * 2654435761u % (uint)buckets) / (float)buckets;
}

public class Enemy3DGlobalNPC : GlobalNPC
{
    public override bool PreAI(NPC npc)
    {
        // Stop vanilla 2D straight-line AI; our 3D physics drives the mob.
        // FindFrame still runs from synced npc.velocity / direction.
        if (TerrariumSystem.Active3D && Enemy3D.IsControlling(npc))
            return false;
        return true;
    }

    public override bool CanHitPlayer(NPC npc, Player target, ref int cooldownSlot)
    {
        if (Enemy3D.IsPassive(npc))
            return false; // critters/town NPCs never damage the player
        if (TerrariumSystem.Active3D && target == Main.LocalPlayer)
        {
            float dz = MathF.Abs(Enemy3D.GetZ(npc) - TerrariumSystem.Player.Position.Z);
            float tolerance = npc.boss ? Math.Clamp(npc.width / 32f, 1.0f, 3.6f) + 0.75f : 1.35f;
            if (dz > tolerance)
                return false; // different Z layer: dodge by sidestepping
        }
        return true;
    }
}
