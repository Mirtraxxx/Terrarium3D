using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace Terrarium3D;

// Mobs that attack at range keep vanilla's own AI. While it runs, the player is
// swung around the mob into its X/Y plane, so every 2D distance in vanilla is the
// 3D one and X runs along the horizontal line through both; line of sight and the
// caster's teleport are answered from the voxels. Afterwards X speed, shots and
// spawns are swung back. Timers, ranges, projectiles and damage are vanilla's,
// because vanilla's code produces them.
public static partial class Enemy3D
{
    // Vanilla has no data saying who attacks at range.
    private static readonly bool[] Ranged = RangedTypes();

    private static Entity _frame; // the mob or shot whose vanilla AI is running swung
    private static Vector3 _at; // where it was in 3D when that began
    private static float _hx, _hz; // vanilla's +X in X/Z
    private static float _cx; // its center X, px
    private static readonly int[] Spawns = new int[8], Shots = new int[16];
    private static int _spawns, _shots;

    private static bool[] RangedTypes()
    {
        var ranged = new bool[NPCID.Count];
        foreach (int type in new[]
        {
            // walkers that stop to shoot or throw
            109, 110, 111, 206, 214, 215, 216, 243, 251, 290, 291, 292, 293, 350, 379, 380, 381, 382, 389,
            409, 411, 415, 424, 425, 426, 449, 450, 451, 452, 463, 468, 471, 481,
            498, 499, 500, 501, 502, 503, 504, 505, 506, 520, 631,
            143, 145, // snowmen
            163, 236, // black recluse and jungle creeper: web spit, expert only
            184, 204, 535, 658, 659, // slimes
            24, 29, 32, 45, 172, 281, 282, 283, 284, 285, 286, 533, // casters
            25, 30, 33, 112, 516, 665, 666, // what casters and spitters throw as NPCs
            42, 176, 231, 232, 233, 234, 235, 94, 139, 619, // hornets and other spitters
            48, 62, 66, 156, // harpy and demons
            122, 169, 268, // hoverers
            69, 250, 289, 347, 407, 420, 472, 541, 628,
            410, 423, // the Stardust spider thrown by 409, and the Nebula beast
            101, 260, 261, // the clinger, the giant fungi bulb and its spore
            237, 238, // black recluse and jungle creeper on a wall
            // non-boss NPCs whose vanilla AI drives events, spawns, buffs, items, or state changes
            399, // Martian Probe (scans, flees, starts Martian Madness)
            422, 493, 507, 517, // Celestial Pillars (spawns, attacks, debuffs)
            548, 549, // Eternia Crystal & Old One's Army lane portal
            105, 106, 123, 354, 376, 579, 589, 686, // bound NPCs & Clumsy Balloon Slime
            195, 374, // Lost Girl -> Nymph, Truffle Worm -> digger
            85, 629, 473, 474, 475, 476, // Mimics & Biome Mimics (Jungle Mimic shoots items)
            480, 421, // Medusa (Stoned debuff), Brain Suckler (latches + Obstructed)
            405, 406, 427, 428, // Star Cells (split/regrow), Alien Larva/Grub lifecycle
            477, 478, // Mothron & Mothron Egg
            383, 384, 386, 387, 388, 390, 416, // Martian Officer/Bubble, Engineer/Turret, Drone, Scutlix/Drakomire Riders
            618, 624, // Dreadnautilus, Gnome (turns to statue in sunlight)
            555, 556, 557, 561, 562, 563, 564, 565, 570, 571, 576, 577, 578, // Old One's Army casters/spawners/ranged
            158, 159, 198, 348, 482, 483, // Vampire/Bat, Lihzahrd, Nutcracker, Granite Golem/Elemental
            210, 211, 222, // bees and their queen (Enemy3D.QueenBee.cs)
            668, // Deerclops (Enemy3D.Deerclops.cs)
            4, 125, 126, 127, 128, 129, 130, 131, // the Eye of Cthulhu, the Twins and Skeletron Prime (Enemy3D.Swung.cs)
            370, 371, 372, 373, 657, // Duke Fishron, his bubbles and sharks, and Queen Slime
            439, 440, 454, 455, 456, 457, 458, 459, 521, 522, 523, // the Cultist (Enemy3D.Cultist.cs)
            262, 263, 264, 265, // Plantera, her hooks, vines and spores (Enemy3D.Plantera.cs)
            245, 246, 247, 248, 249, // Golem (Enemy3D.Golem.cs)
            396, 397, 398, 400, 401, // the Moon Lord (Enemy3D.MoonLord.cs)
            636, // the Empress of Light (Enemy3D.Empress.cs)
        })
            ranged[type] = true;
        return ranged;
    }

    private static bool IsRanged(NPC npc)
        => npc.type > 0 && npc.type < Ranged.Length && Ranged[npc.type]
            && (npc.type is not (NPCID.BlackRecluse or NPCID.JungleCreeper
                or NPCID.BlackRecluseWall or NPCID.JungleCreeperWall) || Main.expertMode);

    // Ranged mobs vanilla leashes to the tile in ai[0], ai[1].
    private static bool IsAnchored(NPC npc) => npc.type is NPCID.Clinger or NPCID.GiantFungiBulb;

    // World-pinned non-boss event NPCs that stay on the 2D map's depth layer.
    private static bool IsWorldLandmark(NPC npc)
        => npc.type is NPCID.LunarTowerVortex or NPCID.LunarTowerStardust or NPCID.LunarTowerNebula or NPCID.LunarTowerSolar
            or NPCID.DD2EterniaCrystal or NPCID.DD2LanePortal;

    internal static bool RunsVanillaAI(NPC npc)
        => npc.whoAmI >= 0 && npc.whoAmI < States.Length && Main.npc[npc.whoAmI] == npc
            && States[npc.whoAmI].Active && (IsRanged(npc) || IsWallPart(npc))
            && (Main.LocalPlayer?.dead != true || npc.type is NPCID.QueenBee or NPCID.Deerclops || IsSwungBoss(npc)
                || IsWallPart(npc)); // they have to leave

    private static void OnVanillaAI(On_NPC.orig_VanillaAI orig, NPC npc)
    {
        if (_frame != null || !TerrariumSystem.Active3D || Main.gameMenu || Main.netMode != NetmodeID.SinglePlayer
            || !RunsVanillaAI(npc) || !IsControlling(npc) || IsWallPart(npc))
        {
            orig(npc);
            return;
        }
        ref MobState s = ref States[npc.whoAmI];
        Player body = Main.player[Main.myPlayer];
        Vector3 goal = TerrariumSystem.Player.Position;
        _spawns = _shots = 0;
        // An anchored mob's plane runs through its anchor, not through the mob.
        bool rooted = IsAnchored(npc);
        Vector3 at = rooted ? new Vector3(npc.ai[0] + 0.5f, -npc.ai[1] - 0.5f, World3D.Home((int)npc.ai[0], (int)npc.ai[1]) + 0.5f) : s.Pos;
        float centerX = rooted ? npc.ai[0] * 16f + 8f : npc.Center.X;
        Vector2 real = EnterPlane(npc, at, centerX, ref s.HeadingX, ref s.HeadingZ);
        Vector2 stood = npc.position;
        if (rooted)
            npc.position.X = centerX + ((s.Pos.X - at.X) * _hx + (s.Pos.Z - at.Z) * _hz) * 16f - npc.width / 2f;
        // A caster's sphere aims once, on its first tick, and then flies straight.
        bool flying = npc.aiStyle == NPCAIStyleID.Spell && npc.type != NPCID.SolarFlare && npc.target != 255;
        bool teleporting = s.Spot != default && npc.ai[2] != 0f && npc.ai[3] != 0f;
        // Yaw is the way it faces in the world, so passing the player does not turn it around.
        int facing = -MathF.Sin(s.Yaw) * _hx - MathF.Cos(s.Yaw) * _hz < 0f ? -1 : 1;
        npc.velocity = Swung(s.Vel);
        if (s.OnGround)
            npc.velocity.Y = 0f;
        npc.oldVelocity = Swung(s.OldVel);
        npc.oldPosition = npc.position - npc.velocity; // vanilla counts a walker that did not move as stuck
        npc.collideX = s.CollideX;
        npc.collideY = s.CollideY;
        npc.direction = npc.spriteDirection = facing;
        npc.wet = Liquid3D.IsPointSubmerged(s.Pos + Vector3.Up * (npc.height / 32f), out _);

        try
        {
            orig(npc);
            // Vanilla's memory of where it aimed (Diabolist fire) goes back to the real player.
            Vector2 aimed = body.Center;
            for (int i = 0; i < _shots; i++)
            {
                Projectile p = Main.projectile[Shots[i]];
                if (p.ai[0] == aimed.X && p.ai[1] == aimed.Y)
                    p.ai[0] = real.X + body.width / 2f;
            }
        }
        finally
        {
            LeavePlane(real);
            if (rooted)
                npc.position.X = stood.X;
        }

        for (int i = 0; i < _spawns; i++) // some are thrown after NewNPC returns
        {
            NPC spawned = Main.npc[Spawns[i]];
            States[Spawns[i]].Vel = SwungBack(spawned.velocity);
        }
        if (npc.type == NPCID.ForceBubble)
        {
            int owner = (int)npc.ai[0];
            if (owner >= 0 && owner < Main.maxNPCs && Main.npc[owner].active && States[owner].Active)
            {
                s.Pos = States[owner].Pos;
                s.Vel = Vector3.Zero;
                return;
            }
        }
        if (npc.type == NPCID.NebulaHeadcrab && npc.ai[0] == 1f)
        {
            s.Pos = TerrariumSystem.Player.Position + new Vector3(0f, Player3D.Height - npc.height / 32f, 0f);
            s.Vel = Vector3.Zero;
            return;
        }
        // Casters and the Nebula brain go to the spot TeleportAround picked; anything else
        // that moved itself this far did so within the swung plane.
        bool cast = teleporting && npc.ai[2] == 0f;
        if (cast || Vector2.DistanceSquared(npc.position, stood) > 48f * 48f)
        {
            s.Pos = cast ? s.Spot : Unswung(npc.Center.X, npc.Bottom.Y);
            s.Spot = Vector3.Zero;
            s.Pos.Z = Math.Clamp(s.Pos.Z, MinZ, World3D.Depth - MinZ);
            s.Vel = Vector3.Zero;
            s.OnGround = false;
            return;
        }
        if (flying)
            return;

        Vector2 v = npc.velocity;
        if (s.OnGround && npc.aiStyle is NPCAIStyleID.Fighter or NPCAIStyleID.Snowman or NPCAIStyleID.Unicorn)
        {
            // A fighter off the 2D map's layer hops at that map's tiles, not at its own: drop
            // those, but not the leaps at a player above it nor the ones these three attack with.
            if (npc.aiStyle == NPCAIStyleID.Fighter && MathF.Abs(s.Pos.Z - World3D.HomeZAt(npc.Center)) >= 1f
                && goal.Y - s.Pos.Y < 1.5f
                && npc.type is not (NPCID.VortexRifleman or NPCID.VortexHornetQueen or NPCID.GigaZapper))
                v.Y = MathF.Max(v.Y, 0f);
            // And the wall really ahead is only known here.
            if (v.Y >= 0f && MathF.Abs(v.X) > 0.2f && TallWallAhead(ref s)
                && !DoorAhead(s, npc, DoorProbe, out _, out _))
                v.Y = -7f;
        }
        if (npc.direction != 0)
            s.Yaw = YawFromVector(_hx * npc.direction, _hz * npc.direction);
        // Knockback across the line to the player is not vanilla's to see: let it die out.
        float forward = s.Vel.X * _hx + s.Vel.Z * _hz;
        Vector2 across = new Vector2(s.Vel.X - forward * _hx, s.Vel.Z - forward * _hz) * 0.9f;
        if (rooted)
        {
            // Vanilla leashes it only within the plane: draw it back into that.
            Vector3 off = s.Pos - at;
            float within = off.X * _hx + off.Z * _hz;
            across = new Vector2(off.X - within * _hx, off.Z - within * _hz) * -2f;
        }
        s.Vel = SwungBack(v) + new Vector3(across.X, 0f, across.Y);
    }

    // Swings the player around `who` into its X/Y plane. +X points at them and stays on
    // the side it was: what passes the player finds them at -X, as in 2D, so directions
    // vanilla keeps in ai[] still mean the same way. Returns where the player really is.
    // `at` is the point in 3D behind the pixel column `centerX`.
    internal static Vector2 EnterPlane(Entity who, Vector3 at, float centerX, ref float headingX, ref float headingZ)
    {
        Vector3 goal = TerrariumSystem.Player.Position;
        float dx = goal.X - at.X, dz = goal.Z - at.Z;
        float flat = MathF.Sqrt(dx * dx + dz * dz);
        float along = headingX == 0f && headingZ == 0f ? dx : dx * headingX + dz * headingZ;
        float side = along < 0f ? -1f : 1f;
        if (flat > 0.05f)
            (headingX, headingZ) = (side * dx / flat, side * dz / flat);
        else if (headingX == 0f && headingZ == 0f)
            headingX = 1f;
        return HoldPlane(who, at, centerX, headingX, headingZ);
    }

    // The same for a plane that is given: the player is seen where they are along it.
    internal static Vector2 HoldPlane(Entity who, Vector3 at, float centerX, float headingX, float headingZ)
    {
        (_hx, _hz) = (headingX, headingZ);
        _cx = centerX;
        _at = at;
        _frame = who;
        Player body = Main.player[Main.myPlayer];
        Vector2 real = body.position;
        Vector3 goal = TerrariumSystem.Player.Position;
        body.position.X = _cx + ((goal.X - at.X) * _hx + (goal.Z - at.Z) * _hz) * 16f - body.width / 2f;
        return real;
    }

    internal static void LeavePlane(Vector2 real)
    {
        _frame = null;
        Main.player[Main.myPlayer].position = real;
    }

    // 3D velocity (tiles/s, +Y up) as vanilla's px/tick in the swung plane, and back.
    private static Vector2 Swung(Vector3 v)
        => new Vector2(v.X * _hx + v.Z * _hz, -v.Y) / PxTick;

    private static Vector3 SwungBack(Vector2 v)
    {
        float along = v.X * PxTick;
        return new Vector3(along * _hx, -v.Y * PxTick, along * _hz);
    }

    // The voxel space point behind a pixel of the swung plane.
    private static Vector3 Unswung(float x, float y)
    {
        float along = (x - _cx) / 16f;
        return new Vector3(_at.X + _hx * along, -y / 16f, _at.Z + _hz * along);
    }

    // A projectile vanilla's AI just created in the swung plane: put it, and its
    // velocity, where that plane really is.
    internal static bool PlaceShot(NPC npc, Projectile p, out float z, out float vz)
    {
        if (PlaceTownShot(npc, out z, out vz))
            return true;
        z = vz = 0f;
        if (_frame != npc)
            return false;
        _turned = null;
        if (p.type == ProjectileID.InsanityShadowHostile && npc.type == NPCID.Deerclops)
        {
            PlaceHand(p, out z, out vz);
            return true;
        }
        if (_aims)
        {
            AimShot(npc, p, out z, out vz);
            return true;
        }
        if (PlaceDoubleShot(npc, p, out z, out vz) || PlaceGaze(npc, p, out z, out vz) || PlaceGlory(npc, p, out z, out vz)
            || PlacePhantasm(npc, p, out z, out vz))
            return true;
        PlaceInPlane(p, out z, out vz);
        if (_shots < Shots.Length)
            Shots[_shots++] = p.whoAmI;
        return true;
    }

    // The same for what a shot whose AI runs swung lets go of.
    internal static bool PlaceShot(Projectile parent, Projectile p, out float z, out float vz)
    {
        z = vz = 0f;
        if (_frame != parent)
            return false;
        _turned = null;
        PlaceInPlane(p, out z, out vz);
        return true;
    }

    // The plane of the shot just placed.
    internal static (float X, float Z) PlaneHeading => _turned ?? (_hx, _hz);

    private static void PlaceInPlane(Projectile p, out float z, out float vz)
    {
        Vector3 at = Unswung(p.Center.X, p.Center.Y);
        z = Math.Clamp(at.Z, 0f, World3D.Depth - 0.01f);
        p.position.X = at.X * 16f - p.width / 2f;
        float along = p.velocity.X;
        p.velocity.X = along * _hx;
        vz = along * _hz;
    }

    private static void Place(int i)
    {
        NPC npc = Main.npc[i];
        ref MobState s = ref States[i];
        Initialize(ref s, npc, i);
        s.Pos = Unswung(npc.Center.X, npc.Bottom.Y);
        s.Pos.Z = Math.Clamp(s.Pos.Z, MinZ, World3D.Depth - MinZ);
        npc.Bottom = new Vector2(s.Pos.X * 16f, npc.Bottom.Y);
        if (Coasts(npc)) // thrown along this plane, and keeps it
            (s.HeadingX, s.HeadingZ) = (_hx, _hz);
        if (_spawns < Spawns.Length)
            Spawns[_spawns++] = i;
    }

    // Vanilla's velocity, moved through the voxels.
    private static void MoveRanged(ref MobState s, NPC npc, float dt, float halfW, float height, bool wasOnGround)
    {
        if (!npc.noGravity)
            s.Vel.Y = MathF.Max(s.Vel.Y - npc.gravity * PxTick, -npc.maxFallSpeed * PxTick);
        Vector3 before = s.OldVel = s.Vel;
        if (npc.noTileCollide)
        {
            s.Pos += s.Vel * dt;
            s.OnGround = s.CollideX = s.CollideY = false;
            return;
        }
        float prevY = s.Pos.Y;
        bool walks = !npc.noGravity;
        MoveAxis(ref s, ref s.Vel.X, dt, axis: 0, halfW, height, wasOnGround, allowStep: walks);
        MoveAxis(ref s, ref s.Vel.Z, dt, axis: 2, halfW, height, wasOnGround, allowStep: walks);
        MoveAxis(ref s, ref s.Vel.Y, dt, axis: 1, halfW, height, wasOnGround, allowStep: false);
        if (walks && s.Vel.Y <= 0f && !(IsSwungBoss(npc) && TerrariumSystem.Player.Position.Y + Player3D.Height < s.Pos.Y)) // a boss drops through to a player below
            TryLandOnPlatform(ref s, prevY, halfW);
        if (!walks)
            s.OnGround = false;
        s.CollideX = (s.Vel.X == 0f && before.X != 0f) || (s.Vel.Z == 0f && before.Z != 0f);
        s.CollideY = s.Vel.Y == 0f && before.Y != 0f;
    }

    // Vanilla's teleport rule, around the player in X and Z instead of X alone.
    private static bool TeleportAround(NPC npc, ref Vector2 chosenTile, int range, int clearance, int fluff, bool inAir)
    {
        ref MobState s = ref States[npc.whoAmI];
        Vector3 player = TerrariumSystem.Player.Position;
        int px = (int)MathF.Floor(player.X), pz = (int)MathF.Floor(player.Z);
        int py = (int)MathF.Floor(-player.Y - Player3D.Height / 2f); // tile row, growing downwards
        int nx = (int)MathF.Floor(s.Pos.X), nz = (int)MathF.Floor(s.Pos.Z), ny = (int)MathF.Floor(-s.Pos.Y);
        bool dungeon = (npc.type == NPCID.DarkCaster || npc.type is >= 281 and <= 286) && !NPC.AnyNPCs(NPCID.SkeletronHead);
        for (int attempt = 0; attempt < 100; attempt++)
        {
            int x = px + Main.rand.Next(-range, range + 1), z = pz + Main.rand.Next(-range, range + 1);
            if (Math.Max(Math.Abs(x - px), Math.Abs(z - pz)) <= clearance)
                continue;
            for (int y = py + Main.rand.Next(-range, range + 1); y < py + range; y++)
            {
                if ((Math.Abs(x - nx) <= 1 && Math.Abs(z - nz) <= 1 && Math.Abs(y - ny) <= 1)
                    || (!inAir && !World3D.IsSolid(x, y, z)))
                    continue;
                if (!WorldGen.InWorld(x, y, 10))
                    break;
                Tile above = Main.tile[x, y - 1];
                if ((dungeon && !Main.wallDungeon[above.WallType])
                    || (above.LiquidAmount > 0 && above.LiquidType == LiquidID.Lava))
                    continue;
                bool room = true;
                int top = y - fluff - (inAir ? 0 : 3), bottom = inAir ? y + fluff : y - 1;
                for (int i = x - fluff; i <= x + fluff && room; i++)
                    for (int j = top; j <= bottom && room; j++)
                        for (int k = z - fluff; k <= z + fluff && room; k++)
                            room = !World3D.IsSolid(i, j, k);
                if (room)
                {
                    s.Spot = new Vector3(x + 0.5f, inAir ? -y - npc.height / 32f : -y, z + 0.5f);
                    // Vanilla only needs a tile to remember; Spot is where it goes.
                    chosenTile = new Vector2((int)npc.Center.X / 16, (int)npc.Bottom.Y / 16);
                    return true;
                }
                break;
            }
        }
        return false;
    }

    private static bool DoorInReach(int x, int y)
        => _frame is NPC npc && OnDoorway(States[npc.whoAmI], WalkerHalfWidth(npc), World3D.HomeOf(x, y))
            && (x * 16 + 8 - npc.Center.X) * npc.direction * _hx > 0f;

    // The edit itself is in the world, not the swung plane: opening cuts what hangs there.
    private static bool OpenInFrame(On_WorldGen.orig_OpenDoor orig, int i, int j, int direction)
    {
        Entity frame = _frame;
        bool done = false;
        _frame = null;
        try { World3D.EditTiles(i, j, () => done = orig(i, j, direction)); }
        finally { _frame = frame; }
        return done;
    }

    private static bool GateInFrame(On_WorldGen.orig_ShiftTallGate orig, int i, int j, bool closing, bool forced)
    {
        Entity frame = _frame;
        bool done = false;
        _frame = null;
        try { World3D.EditTiles(i, j, () => done = orig(i, j, closing, forced)); }
        finally { _frame = frame; }
        return done;
    }

    internal static void InstallHooks()
    {
        On_NPC.VanillaAI += OnVanillaAI;
        On_NPC.VanillaAI += OnQueenBeeAI;
        On_NPC.VanillaAI += OnSwungAI;
        On_NPC.VanillaAI += OnWallAI;
        InstallDeerclops();
        On_NPC.NewNPC += (orig, source, x, y, type, start, ai0, ai1, ai2, ai3, target) =>
        {
            int i = orig(source, x, y, type, start, ai0, ai1, ai2, ai3, target);
            if (_frame != null && i >= 0 && i < Main.maxNPCs)
                Place(i);
            else if (i >= 0 && i < Main.maxNPCs)
                PlaceChild(source, i);
            return i;
        };
        // Every CanHit overload ends in this one.
        On_Collision.CanHit_Point_int_int_Point_int_int += (orig, a, aw, ah, b, bw, bh) =>
            _frame == null ? orig(a, aw, ah, b, bw, bh)
                : InSight(Unswung(a.X + aw / 2, a.Y + ah / 2), Unswung(b.X + bw / 2, b.Y + bh / 2));
        On_Collision.CanHitLine += (orig, a, aw, ah, b, bw, bh) =>
            _frame == null ? orig(a, aw, ah, b, bw, bh)
                : InSight(Unswung(a.X + aw / 2, a.Y + ah / 2), Unswung(b.X + bw / 2, b.Y + bh / 2));
        // Vile spit bursts on tiles: on its own layer, not the 2D map's.
        On_Collision.SolidCollision_Vector2_int_int += (orig, position, width, height) =>
        {
            if (_frame == null)
                return orig(position, width, height);
            Vector3 at = Unswung(position.X + width / 2f, position.Y + height / 2f);
            return Projectile3D.Overlaps(new Vector2(at.X * 16f - width / 2f, position.Y), width, height,
                (int)MathF.Floor(at.Z), false);
        };
        // Golem is let through what it leapt into until there is room for all of it.
        On_Collision.SolidTiles_Vector2_int_int += (orig, position, width, height) =>
        {
            if (_frame == null)
                return orig(position, width, height);
            var body = new MobState { Pos = Unswung(position.X + width / 2f, position.Y + height) };
            return AabbHitsSolid(ref body, width / 32f, height / 16f, out _, out _, out _, out _, out _, out _);
        };
        // How far a ray gets through the voxels.
        On_Collision.LaserScan += (orig, from, way, width, most, samples) =>
        {
            if (_frame == null)
            {
                orig(from, way, width, most, samples);
                return;
            }
            const float step = 8f;
            for (int i = 0; i < samples.Length; i++)
            {
                Vector2 start = from + new Vector2(-way.Y, way.X) * ((i / (samples.Length - 1f) - 0.5f) * width), next = start + way * step;
                Vector3 at = Unswung(start.X, start.Y), along = Unswung(next.X, next.Y) - at;
                float far = 0f;
                for (; far < most && !World3D.IsSolid((int)MathF.Floor(at.X), -(int)MathF.Floor(at.Y) - 1, (int)MathF.Floor(at.Z)); far += step)
                    at += along;
                samples[i] = MathF.Min(far, most);
            }
        };
        On_NPC.AI_AttemptToFindTeleportSpot += (On_NPC.orig_AI_AttemptToFindTeleportSpot orig, NPC self, ref Vector2 tile,
            int x, int y, int range, int clearance, int fluff, bool centered, bool inAir) =>
            _frame == self ? TeleportAround(self, ref tile, range, clearance, fluff, inAir)
                : orig(self, ref tile, x, y, range, clearance, fluff, centered, inAir);
        // A door vanilla finds at the mob's X is only the mob's to use if it is ahead of it
        // on its own layer. Other tiles are the 2D map's: leave them alone.
        On_WorldGen.OpenDoor += (orig, i, j, direction) =>
            _frame == null ? orig(i, j, direction) : DoorInReach(i, j) && OpenInFrame(orig, i, j, direction);
        On_WorldGen.ShiftTallGate += (orig, i, j, closing, forced) =>
            _frame == null ? orig(i, j, closing, forced) : DoorInReach(i, j) && GateInFrame(orig, i, j, closing, forced);
        On_WorldGen.KillTile += (orig, i, j, fail, effectOnly, noItem) =>
        {
            if (_frame == null || (fail && DoorInReach(i, j))) // the knock
                orig(i, j, fail, effectOnly, noItem);
        };
        // Wall spiders drop off where the walls end; walkers do not climb back onto them.
        On_NPC.NPCCanStickToWalls += (orig, self) =>
            (_frame == null || self.aiStyle == NPCAIStyleID.Spider) && orig(self);
    }
}

public class Enemy3DRangedSystem : ModSystem
{
    public override void Load() => Enemy3D.InstallHooks();
}
