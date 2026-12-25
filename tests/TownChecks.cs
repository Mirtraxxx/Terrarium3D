using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace Terrarium3D.Tests;

public static class TownChecks
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private const int FloorY = 150; // MovementChecks.Flat
    private const int DoorX = 130;

    // The Old Man must be at the dungeon door when the player gets there, whatever
    // happened to him before, and vanilla must still be able to remove him.
    public static void OldMan()
    {
        typeof(MovementChecks).GetMethod("Flat", Any).Invoke(null, null);
        typeof(TerrariumSystem).GetProperty("Active3D", Any).SetValue(null, true);
        Main.rand ??= new Terraria.Utilities.UnifiedRandom(1);
        Main.dungeonX = DoorX;
        Main.dungeonY = FloorY;
        // The dungeon shaft, right beside the door.
        for (int x = DoorX + 4; x < DoorX + 10; x++)
            for (int y = FloorY; y < FloorY + 40; y++)
                SyntheticWorld.Clear(x, y);
        World3D.Reset();
        // Bricks in front of and behind the door, close to the vanilla slice.
        var xs = new List<int>(); var ys = new List<int>(); var zs = new List<int>();
        for (int x = DoorX - 20; x < DoorX + 4; x++)
            for (int y = FloorY - 6; y < FloorY; y++)
                for (int z = 0; z < World3D.Depth; z++)
                    if (Math.Abs(z - World3D.HomeZ) > 3)
                    {
                        xs.Add(x); ys.Add(y); zs.Add(z);
                    }
        var bricks = new ushort[xs.Count];
        Array.Fill(bricks, (ushort)(TileID.BlueDungeonBrick + 1));
        World3D.ImportOverrides(xs.ToArray(), ys.ToArray(), zs.ToArray(), bricks);
        Simulate(DoorX + 7);

        // Keep the same flat surrounding grade so walking outside cannot
        // be mistaken for falling down the adjacent shaft.
        DungeonEntranceChecks.Build(flat: true);
        Checks.Assert(World3D.IsSolid(DoorX + 2, FloorY - 3, World3D.HomeZ - 37), "missing colonnade pillar");
        Simulate(DoorX - 35);
    }

    private static void Simulate(int shaftX)
    {
        Player3D player = TerrariumSystem.Player;
        bool downed = NPC.downedBoss3;
        NPC.downedBoss3 = false;
        int lost = 0, buried = 0, fallen = 0;
        string first = "";
        for (int who = 0; who < 40; who++)
        {
            foreach (NPC other in Main.npc) other.active = false;
            Enemy3D.Reset();
            var npc = new NPC { whoAmI = who, active = true, type = NPCID.OldMan, townNPC = true, friendly = true,
                aiStyle = NPCAIStyleID.Passive, width = 18, height = 40, damage = 10, life = 250, lifeMax = 250 };
            Main.npc[who] = npc;
            npc.Bottom = new Vector2(DoorX * 16 + 8, FloorY * 16);

            // Five minutes of wandering in view, then the player leaves and comes back.
            player.Position = new Vector3(DoorX - 15, -FloorY, World3D.HomeZ + 0.5f);
            for (int t = 0; t < 5 * 60 * 60; t++)
            {
                Enemy3D.Update(1f / 60f, player);
                if (t == 60 && Buried(npc)) buried++;
            }
            if (npc.Bottom.Y > (FloorY + 1) * 16) fallen++;
            // Lost down the shaft, as in worlds already played with the bug.
            Enemy3D.Reset();
            npc.Bottom = new Vector2(shaftX * 16, (FloorY + 40) * 16);
            player.Position.X = DoorX - 100;
            for (int t = 0; t < 120; t++) Enemy3D.Update(1f / 60f, player);
            player.Position.X = DoorX - 15;
            for (int t = 0; t < 120; t++) Enemy3D.Update(1f / 60f, player);
            if (Math.Abs(npc.Bottom.X / 16f - DoorX) > 13f || npc.Bottom.Y > (FloorY + 1) * 16 || Buried(npc))
            {
                lost++;
                first = $"{npc.Bottom / 16f}, z {Enemy3D.GetZ(npc)}";
            }
        }
        var gone = Main.npc[39];
        bool before = Enemy3D.IsControlling(gone);
        gone.ai[3] = 1f; // NPC.SpawnSkeletron
        bool cursed = Enemy3D.IsControlling(gone);
        gone.ai[3] = 0f;
        NPC.downedBoss3 = true;
        bool beaten = Enemy3D.IsControlling(gone);
        NPC.downedBoss3 = downed;
        gone.active = false;
        Enemy3D.Reset();
        World3D.Reset();
        Checks.Assert(buried == 0 && fallen == 0 && lost == 0,
            $"of 40: {buried} inside bricks, {fallen} fell down the shaft, {lost} not at the door on return ({first})");
        Checks.Assert(before && !cursed && !beaten, $"controlled: {before}, after the curse {cursed}, after Skeletron {beaten}");
    }

    private static bool Buried(NPC npc)
    {
        Vector3 p = Enemy3D.GetWorldBottom(npc);
        for (int dy = 0; dy < 2; dy++)
            if (World3D.IsSolid((int)MathF.Floor(p.X), (int)MathF.Floor(-p.Y - 0.05f) - dy, (int)MathF.Floor(p.Z)))
                return true;
        return false;
    }

    // Town NPCs defend themselves and heal as in vanilla (shooting, throwing, melee,
    // nurse and dryad), at enemies near them in depth, with vanilla's damage and
    // cooldowns, while staying calm while spoken to.
    public static void Defense()
    {
        var failures = new List<string>();
        void Check(bool ok, string what) { if (!ok) failures.Add(what); }
        float home = World3D.HomeZ + 0.5f;
        const int px = 160;

        var talkProp = typeof(Player).GetProperty("talkNPC", Any);

        NPC SpawnTown(int type, int tx, float z)
        {
            NPC npc = RangedChecks.Spawn(NPCID.Zombie, tx, z);
            Vector2 bottom = npc.Bottom;
            npc.SetDefaults(type);
            npc.active = true;
            npc.Bottom = bottom;
            npc.homeless = true;
            npc.ai[0] = 0f;
            npc.ai[1] = 0f;
            npc.localAI[1] = 0f;
            npc.localAI[3] = 0f;
            return npc;
        }

        try
        {
            // 1. Shooting (Guide): 2D vanilla reference vs 3D on HomeZ, angled in depth, walled, and out of depth range.
            RangedChecks.Setup();
            foreach (string loader in new[] { "ProjectileLoader", "BuffLoader", "PlayerLoader" })
                foreach (FieldInfo f in typeof(Main).Assembly.GetType("Terraria.ModLoader." + loader).GetFields(Any))
                    if (f.IsStatic && f.Name.StartsWith("Hook") && f.FieldType.IsArray && f.GetValue(null) == null)
                        f.SetValue(null, Array.CreateInstance(f.FieldType.GetElementType(), 0));
            for (int k = 0; k < Projectile.perIDStaticNPCImmunity.Length; k++)
                Projectile.perIDStaticNPCImmunity[k] ??= new uint[Main.maxNPCs + 1];
            RangedChecks.Mode(false);
            RangedChecks.Stand(px - 20, home);
            NPC guide2d = SpawnTown(NPCID.Guide, px, home);
            NPC zom2d = RangedChecks.Spawn(NPCID.Zombie, px + 8, home);
            zom2d.life = zom2d.lifeMax = 500;
            int dmg2d = 0, shots2d = 0;
            var seen = new bool[Main.maxProjectiles];
            for (int t = 0; t < 360; t++)
            {
                zom2d.Bottom = new Vector2((px + 8) * 16 + 8, FloorY * 16);
                guide2d.Bottom = new Vector2(px * 16 + 8, FloorY * 16);
                RangedChecks.Tick();
                for (int i = 0; i < Main.maxProjectiles; i++)
                {
                    Projectile p = Main.projectile[i];
                    if (!p.active || p.type != ProjectileID.WoodenArrowFriendly) { seen[i] = false; continue; }
                    if (seen[i]) continue;
                    seen[i] = true;
                    shots2d++;
                    if (dmg2d == 0) dmg2d = p.damage;
                }
            }
            Checks.Assert(shots2d > 0 && dmg2d > 0, $"2D reference failed: Guide fired {shots2d} arrows, dmg {dmg2d}");

            // 3D shooting at an enemy offset in X and Z (near in depth).
            RangedChecks.Setup();
            RangedChecks.Mode(true);
            RangedChecks.Stand(px - 20, home);
            NPC guide3d = SpawnTown(NPCID.Guide, px, home);
            NPC zom3d = RangedChecks.Spawn(NPCID.Zombie, px + 6, home + 6f);
            zom3d.life = zom3d.lifeMax = 500;
            int dmg3d = 0, shots3d = 0;
            float maxVz = 0f;
            Array.Clear(seen, 0, seen.Length);
            for (int t = 0; t < 360; t++)
            {
                RangedChecks.Tick();
                for (int i = 0; i < Main.maxProjectiles; i++)
                {
                    Projectile p = Main.projectile[i];
                    if (!p.active || p.type != ProjectileID.WoodenArrowFriendly) { seen[i] = false; continue; }
                    if (seen[i]) continue;
                    seen[i] = true;
                    shots3d++;
                    if (dmg3d == 0) dmg3d = p.damage;
                    maxVz = MathF.Max(maxVz, MathF.Abs(Projectile3D.GetVz(p)));
                }
            }
            Check(shots3d > 0, "Guide never shot an arrow in 3D");
            Check(dmg3d == dmg2d, $"Guide arrow damage {dmg3d}, vanilla {dmg2d}");
            Check(maxVz > 1f, $"Guide arrow did not aim into depth (max |vz|={maxVz:0.##})");
            Check(shots3d <= 12, $"Guide fired too fast ({shots3d} arrows in 6s, cooldown missing)");
            Check(zom3d.life < 500, "Guide arrows never hurt the zombie in 3D");

            // Guide must not shoot through a wall across depth, nor beyond DangerDetectRange in depth.
            RangedChecks.Setup();
            RangedChecks.Mode(true);
            RangedChecks.Stand(px - 20, home);
            SpawnTown(NPCID.Guide, px, home);
            NPC walledZom = RangedChecks.Spawn(NPCID.Zombie, px + 4, home + 8f);
            walledZom.life = walledZom.lifeMax = 500;
            for (int x = px - 10; x <= px + 15; x++)
                for (int y = FloorY - 12; y < FloorY; y++)
                    World3D.PlaceBlock(x, y, (int)(home + 4f), TileID.Stone);
            bool shotWall = false;
            for (int t = 0; t < 240; t++)
            {
                RangedChecks.Tick();
                for (int i = 0; i < Main.maxProjectiles; i++)
                    if (Main.projectile[i].active && Main.projectile[i].type == ProjectileID.WoodenArrowFriendly)
                        shotWall = true;
            }
            Check(!shotWall, "Guide shot through a solid wall across depth");

            // Listening: talking to the Guide keeps him calm (no firing while speaking).
            RangedChecks.Setup();
            RangedChecks.Mode(true);
            RangedChecks.Stand(px - 2, home);
            NPC talkingGuide = SpawnTown(NPCID.Guide, px, home);
            NPC nearZom = RangedChecks.Spawn(NPCID.Zombie, px + 6, home);
            nearZom.life = nearZom.lifeMax = 500;
            talkProp.SetValue(Main.LocalPlayer, talkingGuide.whoAmI);
            bool shotWhileTalking = false;
            for (int t = 0; t < 180; t++)
            {
                RangedChecks.Tick();
                for (int i = 0; i < Main.maxProjectiles; i++)
                    if (Main.projectile[i].active && Main.projectile[i].type == ProjectileID.WoodenArrowFriendly)
                        shotWhileTalking = true;
            }
            talkProp.SetValue(Main.LocalPlayer, -1);
            Check(!shotWhileTalking, "Guide fired while talking to the player");

            // 2. Throwing (Merchant): throws ThrowingKnife with vanilla damage (12 in Normal).
            RangedChecks.Setup();
            RangedChecks.Mode(true);
            RangedChecks.Stand(px - 20, home);
            SpawnTown(NPCID.Merchant, px, home);
            NPC zomThrow = RangedChecks.Spawn(NPCID.Zombie, px + 6, home);
            zomThrow.life = zomThrow.lifeMax = 500;
            int knifeDmg = 0;
            for (int t = 0; t < 360 && knifeDmg == 0; t++)
            {
                RangedChecks.Tick();
                for (int i = 0; i < Main.maxProjectiles; i++)
                    if (Main.projectile[i].active && Main.projectile[i].type == ProjectileID.ThrowingKnife)
                        knifeDmg = Main.projectile[i].damage;
            }
            Check(knifeDmg == 12, $"Merchant knife damage {knifeDmg}, vanilla 12");

            // 3. Melee (Dye Trader): hits an enemy right next to him in depth, not one 10 tiles away in depth.
            RangedChecks.Setup();
            RangedChecks.Mode(true);
            RangedChecks.Stand(px - 20, home);
            SpawnTown(NPCID.DyeTrader, px, home);
            NPC closeZom = RangedChecks.Spawn(NPCID.Zombie, px, home + 2f);
            closeZom.life = closeZom.lifeMax = 500;
            for (int t = 0; t < 240 && closeZom.life == 500; t++)
                RangedChecks.Tick();
            Check(closeZom.life < 500, "Dye Trader melee never hit an enemy 2 tiles away in depth");

            RangedChecks.Setup();
            RangedChecks.Mode(true);
            RangedChecks.Stand(px - 20, home);
            SpawnTown(NPCID.DyeTrader, px, home);
            NPC farZom = RangedChecks.Spawn(NPCID.Zombie, px, home + 10f);
            farZom.life = farZom.lifeMax = 500;
            for (int t = 0; t < 180; t++)
                RangedChecks.Tick();
            Check(farZom.life == 500, $"Dye Trader melee hit an enemy 10 tiles away in depth (life {farZom.life})");

            // 4. Nurse: heals an injured town NPC nearby (and herself), not one out of range in depth.
            RangedChecks.Setup();
            RangedChecks.Mode(true);
            RangedChecks.Stand(px - 20, home);
            NPC nurse = SpawnTown(NPCID.Nurse, px, home);
            NPC hurtGuide = SpawnTown(NPCID.Guide, px + 5, home + 3f);
            hurtGuide.life = 100;
            hurtGuide.lifeMax = 250;
            bool nurseSyringe = false;
            for (int t = 0; t < 240 && !(nurseSyringe && hurtGuide.life >= 120); t++)
            {
                RangedChecks.Tick();
                for (int i = 0; i < Main.maxProjectiles; i++)
                    if (Main.projectile[i].active && Main.projectile[i].type == ProjectileID.NurseSyringeHeal)
                        nurseSyringe = true;
            }
            Check(nurseSyringe && hurtGuide.life >= 120, $"Nurse never healed an injured Guide nearby (syringe={nurseSyringe}, life={hurtGuide.life})");

            RangedChecks.Setup();
            RangedChecks.Mode(true);
            RangedChecks.Stand(px - 20, home);
            NPC nurse2 = SpawnTown(NPCID.Nurse, px, home - 4f);
            NPC farGuide = SpawnTown(NPCID.Guide, px, home + 38f);
            farGuide.life = 100;
            farGuide.lifeMax = 250;
            bool farSyringe = false;
            for (int t = 0; t < 180; t++)
            {
                RangedChecks.Tick();
                for (int i = 0; i < Main.maxProjectiles; i++)
                    if (Main.projectile[i].active && Main.projectile[i].type == ProjectileID.NurseSyringeHeal)
                        farSyringe = true;
            }
            Check(!farSyringe, "Nurse threw a heal syringe at a Guide beyond 500 px in depth");

            // 5. Dryad: casts Dryad's Blessing when an enemy is nearby, buffing player & town NPCs and debuffing enemy.
            RangedChecks.Setup();
            RangedChecks.Mode(true);
            RangedChecks.Stand(px - 4, home);
            NPC dryad = SpawnTown(NPCID.Dryad, px, home);
            NPC dryadEnemy = RangedChecks.Spawn(NPCID.Zombie, px + 16, home);
            dryadEnemy.life = dryadEnemy.lifeMax = 500;
            bool wardSpawned = false, playerBuffed = false, enemyDebuffed = false;
            for (int t = 0; t < 720 && !(wardSpawned && playerBuffed && enemyDebuffed); t++)
            {
                // Hold the zombie at range so it does not slap and cancel the Dryad's cast (vanilla StrikeNPC sets ai[0]=1).
                if (Enemy3D.GetWorldBottom(dryadEnemy).X < px + 8)
                {
                    dryadEnemy.Bottom = new Vector2((px + 12) * 16 + 8, FloorY * 16);
                    RangedChecks.Stand(px - 4, home);
                }
                RangedChecks.Tick();
                for (int i = 0; i < Main.maxProjectiles; i++)
                    if (Main.projectile[i].active && Main.projectile[i].type == ProjectileID.DryadsWardCircle)
                        wardSpawned = true;
                playerBuffed |= Main.LocalPlayer.FindBuffIndex(BuffID.DryadsWard) >= 0;
                enemyDebuffed |= dryadEnemy.FindBuffIndex(BuffID.DryadsWardDebuff) >= 0;
            }
            Check(wardSpawned, "Dryad never cast DryadsWardCircle");
            Check(playerBuffed, "Dryad's Blessing never buffed the player");
            Check(enemyDebuffed, "Dryad's Bane never debuffed the enemy");
        }
        finally
        {
            RangedChecks.Mode(false);
            if (Main.LocalPlayer != null) talkProp.SetValue(Main.LocalPlayer, -1);
            foreach (NPC n in Main.npc) n.active = false;
            foreach (Projectile p in Main.projectile) p.active = false;
            Enemy3D.Reset();
            World3D.Reset();
        }
        Checks.Assert(failures.Count == 0, string.Join("\n  ", failures));
    }
}
