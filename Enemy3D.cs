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
public static partial class Enemy3D
{
    private const float Gravity = 28f;
    // Same float32 ULP issue as Player3D: ULP at X in [8192, 16384) is
    // 0.000977f, so Eps/Skin must exceed it or the push-out still overlaps.
    private const float Eps = 0.002f;
    private const float Skin = 0.003f;
    private const float MinZ = 0.7f;
    private const float ControlRange = 110f;
    private const float TownSightRange = 60f; // vanilla moves town NPCs home only out of sight
    private const float Tick = 1f / 60f;
    private const float PxTick = 3.75f; // 1 px/tick in tiles/s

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
        public int BossPhase; // boss state machine step (Eye of Cthulhu)
        public int BossCounter; // dash chain count
        public float BossTimer; // state timer
        public Vector3 DashDir; // locked charge vector (Eye) / horizontal heading of the last leap (King Slime)
        public float TeleportZ; // depth of King Slime's teleport; vanilla keeps x and y in localAI
        public bool Summoned; // released by King Slime: fights from the start
        public bool Struck; // the Brain or a Creeper, since its last tick
        // Mobs running vanilla's ranged AI (Enemy3D.Ranged.cs).
        public float HeadingX, HeadingZ; // last way to the player in X/Z
        public bool CollideX, CollideY;
        public Vector3 OldVel; // before the voxels stopped it
        public Vector3 Spot; // where a caster teleports
        public float Limb; // how far a jaw is open or a hand shut
        public float Look; // where a head looks, when its body faces elsewhere
        // Doors (Enemy3D.Doors.cs).
        public int DoorTimer, DoorHits, DoorX, DoorY, DoorZ;
        public bool ShutDoor; // a townsperson opened the one at DoorX, DoorY, DoorZ
    }

    private static readonly MobState[] States = new MobState[Main.maxNPCs];
    private static float _wanderTime;

    public static void Reset()
    {
        Array.Clear(States, 0, States.Length);
        _wanderTime = 0f;
        ResetTown();
    }

    public static bool IsBossSupportedIn3D(NPC npc)
        => npc != null && npc.active && (npc.type is NPCID.KingSlime or NPCID.EyeofCthulhu or NPCID.QueenBee or NPCID.Deerclops
            || IsSkeletron(npc) || IsBrain(npc) || IsBossWorm(npc) || IsSwungBoss(npc) || IsWallPart(npc));

    // Only single-segment mobs near the player get 3D physics, plus the
    // 3D-supported bosses at any distance (their teleport and despawn are here).
    // Other bosses, other worms (realLife >= 0 / aiStyle 6) and distant mobs keep
    // vanilla AI.
    public static bool IsControlling(NPC npc)
    {
        if (!TerrariumSystem.Active3D || npc == null || !npc.active || npc.whoAmI < 0 || npc.whoAmI >= States.Length)
            return false;
        if (!IsBossSupportedIn3D(npc) && npc.boss)
            return false;
        if (npc.realLife >= 0 && !IsBossWorm(npc) && !IsWallPart(npc) && !IsRegularWorm(npc))
            return false;
        if (NPC.IsMechQueenUp && IsPrimeArm(npc))
            return false;
        // Cursed, or Skeletron is dead: vanilla's AI is what removes him.
        if (npc.type == NPCID.OldMan && (npc.ai[3] == 1f || NPC.downedBoss3))
            return false;
        if (IsBossSupportedIn3D(npc))
            return true;
        float range = npc.boss ? 140f : ControlRange;
        float dx = npc.Center.X / 16f - TerrariumSystem.Player.Position.X;
        float dz = GetZ(npc) - TerrariumSystem.Player.Position.Z;
        return dx * dx + dz * dz <= range * range;
    }

    public static float GetZ(NPC npc)
    {
        if (npc != null && npc.active && npc.whoAmI >= 0 && npc.whoAmI < States.Length && States[npc.whoAmI].Active)
            return States[npc.whoAmI].Pos.Z;
        return npc != null ? World3D.HomeZAt(npc.Center) : World3D.HomeZ + 0.5f;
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
        if (IsBrain(npc))
            return; // StrikeBrain has pushed it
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
        bool dead = Main.LocalPlayer?.dead == true;

        for (int i = 0; i < States.Length && i < Main.npc.Length; i++)
        {
            NPC npc = Main.npc[i];
            if (!npc.active || !IsControlling(npc))
            {
                States[i].Active = false;
                continue;
            }

            // While the player is dead only the bosses move: they are leaving.
            if (dead && !IsBossSupportedIn3D(npc))
                continue;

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
                }
                else if (IsSkeletron(npc))
                    InitSkeletron(ref s, npc, player);
                else if (npc.type is NPCID.QueenBee or NPCID.Deerclops)
                    InitQueenBee(ref s, npc, player);
                else if (IsWallPart(npc))
                    InitWallPart(ref s, npc, player);
                else if (IsSwungBoss(npc))
                    InitSwung(ref s, npc, player);
                else if (IsBrain(npc))
                    InitBrain(ref s, npc, player);
                else if (IsBossWorm(npc))
                    InitEater(ref s, npc, player);
                else if (IsRegularWorm(npc))
                    InitRegularWorm(ref s, npc, player);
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
                if (!UpdateKingSlime(ref s, npc, player))
                {
                    s.Active = false;
                    continue;
                }
                halfW = npc.width / 32f;
            }
            else if (IsSkeletron(npc))
            {
                if (!UpdateSkeletron(ref s, npc, player))
                {
                    s.Active = false;
                    continue;
                }
            }
            else if (IsBrain(npc))
            {
                if (!UpdateBrain(ref s, npc, player))
                {
                    s.Active = false;
                    continue;
                }
            }
            else if (IsEaterOfWorlds(npc))
            {
                if (!UpdateEater(ref s, npc, player))
                {
                    s.Active = false;
                    continue;
                }
            }
            else if (IsDestroyer(npc))
            {
                if (!UpdateDestroyer(ref s, npc, player))
                {
                    s.Active = false;
                    continue;
                }
            }
            else if (IsRegularWorm(npc))
            {
                if (!UpdateRegularWorm(ref s, npc, player))
                {
                    s.Active = false;
                    continue;
                }
            }
            else if (IsWallPart(npc))
                UpdateWallPart(ref s, npc, player, dt);
            else if (IsDragon(npc))
                MoveDragon(ref s, npc, dt);
            else if (IsRanged(npc))
            {
                MoveRanged(ref s, npc, dt, halfW, height, wasOnGround);
                UseDoorsOffHome(ref s, npc);
            }
            else if (IsSwimmer(npc))
                UpdateSwimmer(ref s, npc, player, dt, halfW, height, wasOnGround, prevY);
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
                UseDoors(ref s, npc);
            }

            if (Main.maxTilesX > 4)
                s.Pos.X = Math.Clamp(s.Pos.X, 2f, Main.maxTilesX - 2f);
            if (!IsBossWorm(npc) && !IsRegularWorm(npc)) // a worm turns around in the solid past the edge
                s.Pos.Z = Math.Clamp(s.Pos.Z, halfW + 0.1f, World3D.Depth - halfW - 0.1f);
            SyncBack(npc, s);
        }
        SeatGolem();
        SeatMoonLord();
    }

    private static void Initialize(ref MobState s, NPC npc, int i)
    {
        bool rooted = IsAnchored(npc); // to a tile of the 2D map
        bool pinned = rooted || IsWorldLandmark(npc);
        float homeZ = rooted ? World3D.Home((int)npc.ai[0], (int)npc.ai[1]) + 0.5f : World3D.HomeZAt(npc.Center);
        float z = pinned ? homeZ : IsPassive(npc)
            ? Math.Clamp(homeZ + (Hash01(i, 7) * 12f - 6f), MinZ, World3D.Depth - MinZ)
            : Math.Clamp(homeZ + (Hash01(i, 9) * 8f - 4f), MinZ, World3D.Depth - MinZ);
        bool isServant = npc.type == NPCID.ServantofCthulhu;
        if (!pinned && !isServant && !npc.townNPC && !npc.boss && !IsPassive(npc))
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
        if (!pinned && !isServant && !npc.townNPC && !npc.boss && !IsPassive(npc))
        {
            // Clamp the player's-band Z into the walkable band for this depth.
            if (-s.Pos.Y < Main.worldSurface + 2 && World3D.Depth >= 60)
                s.Pos.Z = Math.Clamp(s.Pos.Z, 12f, World3D.Depth - 12f);
            else if (-s.Pos.Y >= Main.worldSurface + 2 && World3D.Depth > 40)
                s.Pos.Z = Math.Clamp(s.Pos.Z, World3D.HomeZ - CaveDepth3D.MobHalfSpan + 1.5f,
                    World3D.HomeZ + CaveDepth3D.MobHalfSpan - 1.5f);
            else
                s.Pos.Z = Math.Clamp(s.Pos.Z, MinZ + 1f, World3D.Depth - MinZ - 1f);
            // Never embed the mob inside a solid voxel at its feet.
            if (World3D.IsSolid((int)MathF.Floor(s.Pos.X), (int)MathF.Floor(-s.Pos.Y) - 1, (int)MathF.Floor(s.Pos.Z)))
            {
                s.Pos.Z = Math.Clamp(TerrariumSystem.Player.Position.Z, MinZ, World3D.Depth - MinZ);
                if (World3D.IsSolid((int)MathF.Floor(s.Pos.X), (int)MathF.Floor(-s.Pos.Y) - 1, (int)MathF.Floor(s.Pos.Z)))
                    s.Pos.Z = homeZ;
            }
            // Keep water mobs in water if the vanilla slice holds their pond and the player's band is dry.
            if (IsSwimmer(npc) && !HasLiquidAt(s.Pos + Vector3.Up * 0.5f)
                && HasLiquidAt(new Vector3(s.Pos.X, s.Pos.Y + 0.5f, homeZ)))
                s.Pos.Z = homeZ;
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
        s.TeleportZ = 0f; s.Summoned = false;
        ClearExtras(ref s);
    }

    private static void ClearExtras(ref MobState s)
    {
        s.HeadingX = s.HeadingZ = 0f;
        s.CollideX = s.CollideY = false;
        s.OldVel = s.Spot = Vector3.Zero;
        s.DoorTimer = s.DoorHits = 0;
        s.ShutDoor = false;
        s.Struck = false;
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
                    s.Pos = new Vector3(s.HomeX, -homeY, World3D.Home(homeX, homeY - 1) + 0.5f);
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
        float clear = World3D.Home((int)MathF.Floor(s.Pos.X), (int)MathF.Floor(-s.Pos.Y) - 1) + 0.5f;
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

    private static bool IsSwimmer(NPC npc)
        => npc.aiStyle is 16 or 18; // Piranha/fish and Jellyfish: noGravity, swim only in water

    private static bool IsFlyer(NPC npc)
        => !IsSwimmer(npc) && (npc.noGravity || npc.aiStyle == NPCAIStyleID.DemonEye || npc.aiStyle == NPCAIStyleID.Flying
            || npc.aiStyle == NPCAIStyleID.Bat || npc.aiStyle == NPCAIStyleID.FlyingFish);

    private static bool HasLiquidAt(Vector3 pos)
    {
        int x = (int)MathF.Floor(pos.X);
        int y = (int)MathF.Floor(-pos.Y);
        int z = (int)MathF.Floor(pos.Z);
        return Liquid3D.TryGetFill(x, y, z, out _, out float fill) && pos.Y <= -y - 1f + fill;
    }

    // Swimming fish (aiStyle 16) and jellyfish (aiStyle 18) swim only where there is liquid
    // on their own depth layer, and fall/flop like vanilla out of water.
    private static void UpdateSwimmer(ref MobState s, NPC npc, Player3D player, float dt,
        float halfW, float height, bool wasOnGround, float prevY)
    {
        Vector3 center = s.Pos + Vector3.Up * (height * 0.5f);
        bool wet = HasLiquidAt(center) || HasLiquidAt(s.Pos + Vector3.Up * (height * 0.25f));
        npc.wet = wet;

        if (!wet)
        {
            if (wasOnGround)
            {
                if (npc.type == NPCID.Shark || npc.aiStyle == 18)
                {
                    s.Vel.X *= 0.94f;
                    s.Vel.Z *= 0.94f;
                    if (MathF.Abs(s.Vel.X) < 0.2f * PxTick) s.Vel.X = 0f;
                    if (MathF.Abs(s.Vel.Z) < 0.2f * PxTick) s.Vel.Z = 0f;
                }
                else
                {
                    // Vanilla out-of-water fish flop.
                    s.Vel.Y = Main.rand.Next(20, 50) * 0.1f * PxTick;
                    s.Vel.X = Main.rand.Next(-20, 20) * 0.1f * PxTick;
                    s.Vel.Z = Main.rand.Next(-20, 20) * 0.1f * PxTick;
                    s.OnGround = false;
                }
            }
            s.Vel.Y = MathF.Max(s.Vel.Y - 0.3f * PxTick, -10f * PxTick);
            MoveAxis(ref s, ref s.Vel.X, dt, axis: 0, halfW, height, wasOnGround, allowStep: false);
            MoveAxis(ref s, ref s.Vel.Z, dt, axis: 2, halfW, height, wasOnGround, allowStep: false);
            MoveAxis(ref s, ref s.Vel.Y, dt, axis: 1, halfW, height, wasOnGround, allowStep: false);
            if (s.Vel.Y <= 0f)
                TryLandOnPlatform(ref s, prevY, halfW);
            return;
        }

        // Swimming in liquid on this depth layer.
        Vector3 playerCenter = player.Position + Vector3.Up * (Player3D.Height * 0.5f);
        bool peaceful = IsNoAggro(npc) || npc.type is NPCID.Goldfish or NPCID.Pupfish or NPCID.Dolphin or NPCID.GoldGoldfish;
        bool playerWet = HasLiquidAt(playerCenter) || HasLiquidAt(player.Position + Vector3.Up * 0.3f);
        bool chase = !peaceful && playerWet && Main.LocalPlayer?.dead != true && InSight(center, playerCenter);

        (float maxH, float maxV, float accel) = npc.type switch
        {
            NPCID.Arapaima => (7f * PxTick, 4f * PxTick, 0.25f * PxTick),
            NPCID.Shark or NPCID.AnglerFish => (5f * PxTick, 3f * PxTick, 0.15f * PxTick),
            _ => (3f * PxTick, 2f * PxTick, 0.1f * PxTick),
        };

        if (chase)
        {
            Vector3 dir = playerCenter - center;
            float dist = dir.Length();
            if (dist > 0.05f)
            {
                dir /= dist;
                s.Vel.X = Math.Clamp(s.Vel.X + dir.X * accel, -maxH, maxH);
                s.Vel.Z = Math.Clamp(s.Vel.Z + dir.Z * accel, -maxH, maxH);
                s.Vel.Y = Math.Clamp(s.Vel.Y + dir.Y * accel, -maxV, maxV);
            }
        }
        else
        {
            s.ActionTimer -= dt;
            if (s.ActionTimer <= 0f)
            {
                s.WanderYaw += (Main.rand.NextBool() ? -1f : 1f) * (0.4f + Main.rand.NextFloat() * 0.6f);
                s.ActionTimer = 2f + Main.rand.NextFloat() * 3f;
            }
            float patrolSpeed = MathF.Min(maxH, (npc.type == NPCID.Dolphin ? 3f : 1f) * PxTick);
            Vector3 forward = new(-MathF.Sin(s.WanderYaw), 0f, -MathF.Cos(s.WanderYaw));
            Vector3 probe = center + forward * (halfW + 0.8f);
            if (!HasLiquidAt(probe) || World3D.IsSolid((int)MathF.Floor(probe.X), -(int)MathF.Floor(probe.Y) - 1, (int)MathF.Floor(probe.Z)))
                s.WanderYaw += MathF.PI * 0.75f;
            forward = new(-MathF.Sin(s.WanderYaw), 0f, -MathF.Cos(s.WanderYaw));
            s.Vel.X = MathHelper.Lerp(s.Vel.X, forward.X * patrolSpeed, MathF.Min(1f, 3f * dt));
            s.Vel.Z = MathHelper.Lerp(s.Vel.Z, forward.Z * patrolSpeed, MathF.Min(1f, 3f * dt));
            float bob = MathF.Sin(_wanderTime * 1.5f + npc.whoAmI * 1.1f) * 0.35f * PxTick;
            s.Vel.Y = MathHelper.Lerp(s.Vel.Y, bob, MathF.Min(1f, 2f * dt));
        }

        // Never swim out through the water surface into dry air.
        if (s.Vel.Y > 0f && !HasLiquidAt(s.Pos + Vector3.Up * (height + 0.25f)))
            s.Vel.Y = MathF.Min(s.Vel.Y, -0.15f * PxTick);

        Vector3 before = s.Vel;
        MoveAxis(ref s, ref s.Vel.X, dt, axis: 0, halfW, height, wasOnGround: false, allowStep: false);
        MoveAxis(ref s, ref s.Vel.Z, dt, axis: 2, halfW, height, wasOnGround: false, allowStep: false);
        MoveAxis(ref s, ref s.Vel.Y, dt, axis: 1, halfW, height, wasOnGround: false, allowStep: false);
        if (s.Vel.X == 0f && MathF.Abs(before.X) > 0.01f) { s.Vel.X = -before.X; s.WanderYaw = MathF.PI - s.WanderYaw; }
        if (s.Vel.Z == 0f && MathF.Abs(before.Z) > 0.01f) { s.Vel.Z = -before.Z; s.WanderYaw = -s.WanderYaw; }
        if (s.Vel.Y == 0f && MathF.Abs(before.Y) > 0.01f) s.Vel.Y = -before.Y;
        s.OnGround = false;

        if (MathF.Abs(s.Vel.X) > 0.2f || MathF.Abs(s.Vel.Z) > 0.2f)
            TurnToward(ref s.Yaw, YawFromVector(s.Vel.X, s.Vel.Z), 6f, dt);
    }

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

        if (npc.isLikeATownNPC)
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
        if (!IsNoAggro(npc) && (s.Summoned || (!IsDaytimePassiveSlime(npc) && distH < 24f)) && distH > 0.01f)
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
                (PlayerHigher(player, s) || (TallWallAhead(ref s) && !DoorAhead(s, npc, DoorProbe, out _, out _))))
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
        if (ProbeBlocked(ref s) && !DoorAhead(s, npc, DoorProbe, out _, out _))
            s.WanderYaw += MathF.Sign(s.TurnSpeed == 0f ? 1f : s.TurnSpeed) * 2.4f * dt;
        return (s.WanderYaw, 1.8f + Hash01(npc.whoAmI, 7) * 0.8f, 2.0f, true);
    }

    private static (float, float, float, bool) SteerTown(ref MobState s, NPC npc, Player3D player, float dt, float dx, float dz, float distH)
    {
        if (Main.LocalPlayer?.talkNPC == npc.whoAmI)
        {
            CancelTownAttack(npc);
            return (YawFromVector(dx, dz), 0f, 2.5f, false); // listening
        }
        if (UpdateTownDefense(ref s, npc))
            return (s.Look, 0f, 8f, false); // defending or healing in 3D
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
        if (ProbeBlocked(ref s) && !DoorAhead(s, npc, DoorProbe, out _, out _))
        {
            if (s.ShutDoor && TrySteerThroughDoor(in s, out float throughYaw))
                return (throughYaw, 1.2f + Hash01(npc.whoAmI, 7) * 0.8f, 3.0f, true);
            s.WanderYaw = s.Yaw + (s.TurnSpeed < 0f ? -0.6f : 0.6f);
            return (s.WanderYaw, 0f, 2.4f, false);
        }
        float target = s.WanderYaw;
        if (s.ShutDoor && TrySteerThroughDoor(in s, out float doorYaw))
            target = doorYaw;
        else if (MathF.Abs(s.Pos.X - s.HomeX) > 12f)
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
            States[idx].TeleportZ = 0f; States[idx].Summoned = false;
            ClearExtras(ref States[idx]);
            return idx;
        }
        catch { return -1; }
    }

    private static bool UpdateKingSlime(ref MobState s, NPC npc, Player3D player)
    {
        if (!KingSlimeAI(ref s, npc, player))
            return false;
        float halfW = npc.width / 32f;
        float height = npc.height / 16f;
        // Spawned, grown, teleported or built over: never inside terrain.
        if (!Unbury(ref s, halfW, height))
        {
            // No room for him anywhere near: hold still, so he can still teleport out.
            s.Vel = Vector3.Zero;
            s.OnGround = true;
            return true;
        }

        bool wasOnGround = s.OnGround;
        float prevY = s.Pos.Y;
        s.Vel.Y = MathF.Max(s.Vel.Y - 0.3f * PxTick, -10f * PxTick); // vanilla gravity and fall speed
        // Up before across, so a leap is not stopped by the step he is leaving.
        bool rising = s.Vel.Y > 0f;
        if (rising)
            MoveAxis(ref s, ref s.Vel.Y, Tick, axis: 1, halfW, height, wasOnGround, allowStep: false);
        MoveAxis(ref s, ref s.Vel.X, Tick, axis: 0, halfW, height, wasOnGround && !rising, allowStep: true);
        MoveAxis(ref s, ref s.Vel.Z, Tick, axis: 2, halfW, height, wasOnGround && !rising, allowStep: true);
        if (!rising)
            MoveAxis(ref s, ref s.Vel.Y, Tick, axis: 1, halfW, height, wasOnGround, allowStep: false);
        // Vanilla lets him fall through platforms to a player wholly below him.
        if (s.Vel.Y <= 0f && player.Position.Y + Player.defaultHeight / 16f >= s.Pos.Y)
            TryLandOnPlatform(ref s, prevY, halfW);
        return true;
    }

    // Vanilla aiStyle 15 with depth: its velocity.X is the speed along DashDir,
    // the horizontal way to the player, picked where vanilla calls TargetClosest.
    // ai[] and localAI[] keep vanilla's meaning, so leaving 3D mid-fight keeps state.
    // False once he has despawned.
    private static bool KingSlimeAI(ref MobState s, NPC npc, Player3D player)
    {
        float ratio = (float)npc.life / Math.Max(1, npc.lifeMax);
        npc.aiAction = 0;
        if (npc.ai[3] == 0f && npc.life > 0)
            npc.ai[3] = npc.lifeMax; // life at the last release of slimes
        if (npc.localAI[3] == 0f)
        {
            npc.localAI[3] = 1f;
            npc.ai[0] = -100f;
        }
        if (s.DashDir == Vector3.Zero)
            FacePlayer(ref s, player);

        Vector3 center = s.Pos + Vector3.Up * (npc.height / 32f);
        Vector3 target = player.Position + Vector3.Up * (Player.defaultHeight / 32f);
        bool dead = Main.LocalPlayer?.dead == true;
        bool leaving = dead || Vector3.Distance(center, target) > 3000f / 16f;
        if (leaving)
        {
            npc.EncourageDespawn(10);
            if (npc.ai[1] != 5f)
            {
                npc.ai[0] = 0f; npc.ai[1] = 5f; npc.ai[2] = 0f;
            }
        }

        // ai[2] and localAI[0] count the ticks out of sight or 10 tiles apart in height.
        if (!dead && npc.timeLeft > 10 && npc.ai[2] >= 300f && npc.ai[1] < 5f && s.OnGround)
        {
            npc.ai[0] = 0f; npc.ai[1] = 5f; npc.ai[2] = 0f;
            Vector3 spot = TeleportSpot(npc, player, center, target);
            npc.localAI[1] = spot.X * 16f;
            npc.localAI[2] = -spot.Y * 16f;
            s.TeleportZ = spot.Z;
        }
        if (!InSight(center, target) || MathF.Abs(s.Pos.Y + npc.height / 16f - player.Position.Y) > 10f)
        {
            npc.ai[2]++;
            npc.localAI[0]++;
        }
        else
            npc.localAI[0] = MathF.Max(0f, npc.localAI[0] - 1f);

        bool teleporting = npc.ai[1] is 5f or 6f;
        bool hidden = false;
        float windUp = 1f;
        if (npc.ai[1] == 5f) // melts away over 60 ticks
        {
            npc.aiAction = 1;
            npc.ai[0]++;
            windUp = 0.5f + 0.5f * Math.Clamp((60f - npc.ai[0]) / 60f, 0f, 1f);
            if (npc.ai[0] >= 60f)
            {
                if (leaving)
                {
                    npc.active = false;
                    return false;
                }
                hidden = true;
                s.Pos = npc.localAI[2] > 0f
                    ? new Vector3(npc.localAI[1] / 16f, -npc.localAI[2] / 16f, s.TeleportZ > 0f ? s.TeleportZ : player.Position.Z)
                    : player.Position;
                s.Vel = Vector3.Zero;
                s.OnGround = false;
                npc.ai[0] = 0f; npc.ai[1] = 6f;
                try { SoundEngine.PlaySound(SoundID.Item8, npc.Center); } catch { }
            }
        }
        else if (npc.ai[1] == 6f) // and grows back over 30
        {
            npc.ai[0]++;
            windUp = 0.5f + 0.5f * Math.Clamp(npc.ai[0] / 30f, 0f, 1f);
            if (npc.ai[0] >= 30f)
            {
                npc.ai[0] = 0f; npc.ai[1] = 0f;
                FacePlayer(ref s, player);
            }
        }
        npc.dontTakeDamage = npc.hide = hidden;

        Vector2 heading = new(s.DashDir.X, s.DashDir.Z);
        Vector2 speed = new Vector2(s.Vel.X, s.Vel.Z) / PxTick;
        if (s.OnGround)
        {
            speed *= 0.8f;
            if (speed.Length() < 0.1f)
                speed = Vector2.Zero;
            if (!teleporting)
            {
                // The wait between leaps shortens as he loses life.
                npc.ai[0] += 2f;
                if (ratio < 0.8f) npc.ai[0] += 1f;
                if (ratio < 0.6f) npc.ai[0] += 1f;
                if (ratio < 0.4f) npc.ai[0] += 2f;
                if (ratio < 0.2f) npc.ai[0] += 3f;
                if (ratio < 0.1f) npc.ai[0] += 4f;
                if (npc.ai[0] >= 0f)
                {
                    FacePlayer(ref s, player);
                    // Two leaps, a short quick one, then a high one.
                    (float up, float across, float wait, float next) = npc.ai[1] == 3f ? (13f, 3.5f, -200f, 0f)
                        : npc.ai[1] == 2f ? (6f, 4.5f, -120f, 3f)
                        : (8f, 4f, -120f, npc.ai[1] + 1f);
                    s.Vel.Y = up * PxTick;
                    s.OnGround = false;
                    speed += new Vector2(s.DashDir.X, s.DashDir.Z) * across;
                    npc.ai[0] = wait;
                    npc.ai[1] = next;
                    try { SoundEngine.PlaySound(SoundID.Splash, npc.Center); } catch { }
                }
                else if (npc.ai[0] >= -30f)
                    npc.aiAction = 1; // crouches before the leap
            }
        }
        else
        {
            float along = Vector2.Dot(speed, heading);
            if (along < (Main.getGoodWorld ? 6f : 3f))
                speed = heading * (along > -0.1f ? along + 0.2f : along * 0.93f);
        }
        s.Vel.X = speed.X * PxTick;
        s.Vel.Z = speed.Y * PxTick;

        if (npc.life <= 0)
            return true;
        npc.scale = (ratio * 0.5f + 0.75f) * windUp * (Main.getGoodWorld ? 1f + ratio : 1f);
        npc.width = (int)(98f * npc.scale);
        npc.height = (int)(92f * npc.scale);

        // 1-3 slimes each time he has lost another 5% of his life.
        if (Main.netMode != NetmodeID.MultiplayerClient && npc.life + (int)(npc.lifeMax * 0.05) < npc.ai[3])
        {
            npc.ai[3] = npc.life;
            int count = Main.rand.Next(1, 4);
            for (int k = 0; k < count; k++)
                ReleaseSlime(s.Pos, npc.width / 32f, npc.height / 16f);
        }
        return true;
    }

    // A slime thrown out of his body, at its own depth inside his footprint.
    private static void ReleaseSlime(Vector3 bottom, float halfW, float height)
    {
        int type = Main.expertMode && Main.rand.Next(4) == 0 ? NPCID.SlimeSpiked : NPCID.BlueSlime;
        float reach = MathF.Max(0f, halfW - 0.75f);
        Vector3 at = bottom + new Vector3((Main.rand.NextFloat() * 2f - 1f) * reach,
            Main.rand.NextFloat() * MathF.Max(0f, height - 2f), (Main.rand.NextFloat() * 2f - 1f) * reach);
        int idx = SpawnStamped(type, new Vector2(at.X * 16f, -at.Y * 16f), at.Z);
        if (idx < 0)
            return;
        NPC slime = Main.npc[idx];
        slime.ai[0] = -1000 * Main.rand.Next(3);
        ref MobState s = ref States[idx];
        s.Summoned = true;
        s.Vel = new Vector3(Main.rand.Next(-15, 16), Main.rand.Next(0, 31), Main.rand.Next(-15, 16)) * (0.1f * PxTick);
        Unbury(ref s, Math.Clamp(slime.width / 32f, 0.28f, 1.25f), Math.Clamp(slime.height / 16f, 0.65f, 3f));
    }

    // Vanilla's pick: ground up to 10 tiles around the player but not within 7,
    // or right on the player when out of sight, 2000px away or long stuck.
    private static Vector3 TeleportSpot(NPC npc, Player3D player, Vector3 center, Vector3 target)
    {
        if (npc.localAI[0] >= 360f || Vector3.Distance(center, target) > 2000f / 16f)
        {
            npc.localAI[0] = MathF.Min(npc.localAI[0], 360f);
            return player.Position;
        }
        if (!InSight(center, target))
            return player.Position;
        int px = (int)MathF.Floor(player.Position.X);
        int pz = (int)MathF.Floor(player.Position.Z);
        int py = (int)MathF.Floor(-target.Y); // tile row, growing downwards
        for (int i = 0; i < 100; i++)
        {
            int dx = Main.rand.Next(-10, 11), dz = Main.rand.Next(-10, 11), up = Main.rand.Next(0, 11);
            if (up <= 7 && Math.Abs(dx) <= 7 && Math.Abs(dz) <= 7)
                continue;
            int x = px + dx, y = py - up, z = pz + dz;
            if (World3D.IsSolid(x, y, z))
                continue;
            while (y < Main.maxTilesY - 1 && !World3D.IsSolid(x, y + 1, z))
                y++;
            if (!WorldGen.InWorld(x, y) || (Main.tile[x, y].LiquidAmount > 0 && Main.tile[x, y].LiquidType == LiquidID.Lava))
                continue;
            return new Vector3(x + 0.5f, -(y + 1), z + 0.5f);
        }
        return player.Position;
    }

    internal static bool InSight(Vector3 from, Vector3 to)
    {
        int steps = (int)(Vector3.Distance(from, to) / 0.4f) + 1;
        for (int i = 1; i < steps; i++)
        {
            Vector3 p = Vector3.Lerp(from, to, i / (float)steps);
            if (World3D.IsSolid((int)MathF.Floor(p.X), -(int)MathF.Floor(p.Y) - 1, (int)MathF.Floor(p.Z)))
                return false;
        }
        return true;
    }

    private static void FacePlayer(ref MobState s, Player3D player)
    {
        float dx = player.Position.X - s.Pos.X;
        float dz = player.Position.Z - s.Pos.Z;
        if (dx * dx + dz * dz > 0.0001f)
            s.Yaw = YawFromVector(dx, dz);
        s.DashDir = new Vector3(-MathF.Sin(s.Yaw), 0f, -MathF.Cos(s.Yaw));
    }

    // Moves a body that overlaps terrain to the nearest free spot, up or sideways.
    // False when there is none within 40 tiles; the body then stays where it was.
    private static bool Unbury(ref MobState s, float halfW, float height)
    {
        if (Fits(s.Pos, halfW, height))
            return true;
        Vector3 at = s.Pos;
        for (float d = 0.25f; d <= 40f; d += d < 2f ? 0.25f : 1f)
            for (int way = 0; way < 6; way++)
            {
                s.Pos = at + d * way switch
                {
                    0 => Vector3.Up,
                    1 => Vector3.Left,
                    2 => Vector3.Right,
                    3 => Vector3.Forward,
                    4 => Vector3.Backward,
                    _ => Vector3.Down,
                };
                if (Fits(s.Pos, halfW, height))
                    return true;
            }
        s.Pos = at;
        return false;
    }

    // Same box as AabbHitsSolid, but done at the first solid voxel: the search
    // above tries hundreds of spots.
    private static bool Fits(Vector3 pos, float halfW, float height)
    {
        for (int y = (int)MathF.Floor(pos.Y); y <= (int)MathF.Floor(pos.Y + height - Eps); y++)
            for (int x = (int)MathF.Floor(pos.X - halfW); x <= (int)MathF.Floor(pos.X + halfW - Eps); x++)
                for (int z = (int)MathF.Floor(pos.Z - halfW); z <= (int)MathF.Floor(pos.Z + halfW - Eps); z++)
                    if (World3D.IsSolid(x, -y - 1, z))
                        return false;
        return true;
    }

    private static void SteerEyeOfCthulhu(ref MobState s, NPC npc, Player3D player, float dt)
    {
        float hp = (float)npc.life / Math.Max(1, npc.lifeMax);
        npc.rotation = 0f; // keep sprite upright for the 3D billboard
        if (Main.dayTime || Main.LocalPlayer?.dead == true)
        {
            // Vanilla aiStyle 4: climbs away and despawns once off screen.
            s.Vel.Y += 0.04f * PxTick;
            npc.EncourageDespawn(10);
            return;
        }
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
        return World3D.IsSolid((int)MathF.Floor(px), -(int)MathF.Floor(s.Pos.Y + 1.5f) - 1, (int)MathF.Floor(pz))
            && !Ramps3D.Climbs(s.Pos, px, pz);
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
            return !Ramps3D.Climbs(s.Pos, px, pz);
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
        out int minIx, out int maxIx, out int minIy, out int maxIy, out int minIz, out int maxIz, Vector3 from = default, int axis = -1)
    {
        if (Ramps3D.On)
            return Ramps3D.Hits(from, s.Pos, halfW, height, axis, out minIx, out maxIx, out minIy, out maxIy, out minIz, out maxIz);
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
        Vector3 from = s.Pos;
        switch (axis)
        {
            case 0: s.Pos.X += velocity * dt; break;
            case 2: s.Pos.Z += velocity * dt; break;
            case 1: s.Pos.Y += velocity * dt; break;
        }
        if (axis != 1 && Ramps3D.On)
        {
            Ramps3D.Follow(ref s.Pos, halfW, MathF.Abs(velocity * dt), wasOnGround && s.Vel.Y <= 0f);
            if (s.Pos.Y != prevY && AabbHitsSolid(ref s, halfW, height, out _, out _, out _, out _, out _, out _, from, axis))
                s.Pos.Y = prevY;
        }
        if (!AabbHitsSolid(ref s, halfW, height, out int minIx, out int maxIx, out int minIy, out int maxIy, out int minIz, out int maxIz, from, axis))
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
                    float landingY = Ramps3D.On ? Ramps3D.LandTop : maxIy + 1f;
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
        // Ranged mobs keep vanilla's AI, translated in Enemy3D.Ranged.cs.
        return !TerrariumSystem.Active3D || !Enemy3D.IsControlling(npc) || Enemy3D.RunsVanillaAI(npc);
    }

    public override bool CanHitPlayer(NPC npc, Player target, ref int cooldownSlot)
    {
        if (Enemy3D.IsPassive(npc))
            return false; // critters/town NPCs never damage the player
        if (TerrariumSystem.Active3D && target == Main.LocalPlayer)
        {
            if (npc.type == NPCID.Deerclops)
                return true; // its own boxes decide, claws included (Enemy3D.Deerclops.cs)
            if (Enemy3D.IsHive(npc) || Enemy3D.IsSkeletron(npc) || Enemy3D.IsBrain(npc) || Enemy3D.IsBossWorm(npc)
                || Enemy3D.IsSwungBoss(npc) || Enemy3D.IsWallPart(npc))
                return Enemy3D.SkeletronTouches(npc);
            float dz = MathF.Abs(Enemy3D.GetZ(npc) - TerrariumSystem.Player.Position.Z);
            float tolerance = npc.boss ? Math.Clamp(npc.width / 32f, 1.0f, 3.6f) + 0.75f : 1.35f;
            if (dz > tolerance)
                return false; // different Z layer: dodge by sidestepping
        }
        return true;
    }
}
