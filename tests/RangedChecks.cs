using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;

namespace Terrarium3D.Tests;

// Vanilla's ranged mobs in 3D: the real NPC.UpdateNPC, Enemy3D.Update and Projectile.Update.
public static class RangedChecks
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private const int FloorY = 150; // MovementChecks.Flat
    private const int Px = 160;
    private const int Life = 500;
    private static Hook ai;
    private static bool installed;
    private static Player player;
    private static float Home => World3D.HomeZ + 0.5f;

    internal static void Mode(bool threeD)
        => typeof(TerrariumSystem).GetProperty("Active3D", Any).SetValue(null, threeD);

    internal static void Setup()
    {
        player = ProjectileChecks.Setup();
        for (int i = 1; i < Main.player.Length; i++)
            Main.player[i] = new Player { whoAmI = i }; // CheckActive walks all of them
        foreach (FieldInfo field in typeof(Main).Assembly.GetType("Terraria.ModLoader.NPCLoader").GetFields(Any))
            if (field.IsStatic && field.Name.StartsWith("Hook") && field.FieldType.IsArray && field.GetValue(null) == null)
                field.SetValue(null, Array.CreateInstance(field.FieldType.GetElementType(), 0));
        if (!installed)
        {
            installed = true;
            // Reflection, so the check also builds and reports on a tree without the ranged hooks.
            typeof(Enemy3D).GetMethod("InstallHooks", Any)?.Invoke(null, null);
            // No mod is loaded: call the mod's PreAI where NPCLoader would.
            var global = new Enemy3DGlobalNPC();
            ai = new Hook(typeof(NPC).GetMethod("AI", Any), new Action<Action<NPC>, NPC>((orig, self) =>
            {
                if (global.PreAI(self))
                    orig(self);
            }));
        }
        var xs = new List<int>(); var ys = new List<int>(); var zs = new List<int>();
        for (int x = 100; x <= 220; x++)
            for (int y = FloorY - 40; y < FloorY; y++)
                for (int z = World3D.HomeZ - 4; z <= World3D.HomeZ + 40; z++)
                {
                    xs.Add(x); ys.Add(y); zs.Add(z);
                }
        World3D.ImportOverrides(xs.ToArray(), ys.ToArray(), zs.ToArray(), new ushort[xs.Count]);
        for (int i = 0; i < Main.npc.Length; i++)
            Main.npc[i] = new NPC { whoAmI = i };
        foreach (Projectile p in Main.projectile)
            p.active = false;
        Enemy3D.Reset();
        Main.rand = new Terraria.Utilities.UnifiedRandom(11);
        Main.GameMode = GameModeID.Normal;
        Main.dayTime = false;
        Main.slimeRain = false;
        Main.screenPosition = new Vector2(Px * 16 - 960, FloorY * 16 - 540);
        Main.screenWidth = 1920;
        Main.screenHeight = 1080;
    }

    internal static NPC Spawn(int type, int tx, float z)
    {
        int i = (int)typeof(Enemy3D).GetMethod("SpawnStamped", Any)
            .Invoke(null, new object[] { type, new Vector2(tx * 16 + 8, FloorY * 16), z });
        Checks.Assert(i >= 0, $"fixture: could not spawn NPC {type}");
        return Main.npc[i];
    }

    private static void Stand(float z) => Stand(Px, z);

    internal static void Stand(int x, float z)
    {
        TerrariumSystem.Player.Position = new Vector3(x + 0.5f, -FloorY, z);
        TerrariumSystem.Player.SyncToTerraria(player);
        player.statLife = player.statLifeMax = player.statLifeMax2 = Life;
        player.immune = false;
        player.immuneTime = 0;
        Array.Clear(player.hurtCooldowns, 0, player.hurtCooldowns.Length);
    }

    internal static void Tick()
    {
        TerrariumSystem.Player.SyncToTerraria(player);
        for (int i = 0; i < Main.maxNPCs; i++)
            if (Main.npc[i].active)
                Main.npc[i].UpdateNPC(i);
        Enemy3D.Update(1f / 60f, TerrariumSystem.Player);
        for (int i = 0; i < Main.maxProjectiles; i++)
            if (Main.projectile[i].active)
                Main.projectile[i].Update(i);
    }

    private sealed class Result
    {
        public int Shots, Damage, ShotDamage;
        public float Speed, MovedWhileAiming, Teleport;
        public bool SphereHit;
    }

    // Runs one mob against the standing player until it has hurt them.
    private static Result Fight(int type, int shot, bool sphere, float playerZ, int dx, bool wall, int ticks = 900)
    {
        Setup();
        Stand(playerZ);
        if (wall) // only between the two depths
            for (int x = 110; x <= 210; x++)
                for (int y = FloorY - 39; y < FloorY; y++)
                    World3D.PlaceBlock(x, y, (int)((Home + playerZ) / 2f), TileID.Stone);
        NPC npc = Spawn(type, Px - dx, Home);
        var seen = new bool[Main.maxProjectiles];
        var result = new Result();
        var trail = new List<Vector3>();
        for (int t = 0; t < ticks && !(result.Shots > 0 && (result.Damage > 0 || result.SphereHit)); t++)
        {
            npc.life = npc.lifeMax; // nothing here may kill the shooter
            Tick();
            Vector3 at = Enemy3D.GetWorldBottom(npc);
            if (trail.Count > 0 && Vector3.Distance(trail[^1], at) > 3f)
                result.Teleport = Vector3.Distance(trail[^1], at);
            trail.Add(at);
            if (!sphere)
                for (int i = 0; i < Main.maxProjectiles; i++)
                {
                    Projectile p = Main.projectile[i];
                    if (!p.active || p.type != shot) { seen[i] = false; continue; }
                    if (seen[i]) continue;
                    seen[i] = true;
                    if (result.Shots++ > 0) continue;
                    result.ShotDamage = p.damage;
                    float before = (float)typeof(Projectile3D).GetMethod("GetZ", Any).Invoke(null, new object[] { p });
                    Vector2 v = p.velocity;
                    p.Update(i);
                    float vz = ((float)typeof(Projectile3D).GetMethod("GetZ", Any).Invoke(null, new object[] { p }) - before) * 16f;
                    result.Speed = new Vector2(v.Length(), vz / (1 + p.extraUpdates)).Length();
                    result.MovedWhileAiming = trail.Count > 20 ? Vector3.Distance(trail[^1], trail[^20]) : 0f;
                }
            else
                foreach (NPC other in Main.npc)
                {
                    if (!other.active || other.type != shot) continue;
                    result.Shots = 1;
                    result.ShotDamage = other.damage;
                    int slot = 0;
                    if (other.Hitbox.Intersects(player.Hitbox)
                        && MathF.Abs(Enemy3D.GetZ(other) - playerZ) <= 1.35f
                        && new Enemy3DGlobalNPC().CanHitPlayer(other, player, ref slot))
                        result.SphereHit = true;
                }
            result.Damage = Life - player.statLife;
        }
        return result;
    }

    // Shots whose homing or launch only Projectile3D can carry into depth: each comes
    // from the mob that fires it, at a player 20 tiles deeper.
    public static void ShotHoming()
        => AtDepth(failures =>
        {
            foreach (var (name, type, shot) in new[]
            {
                ("nebula soldier", 424, 573), ("nebula brain", 420, 576), ("nebula beast", 423, 575),
                ("stardust jellyfish", 407, 539), ("ragged caster", 281, 293),
            })
                foreach (float z in new[] { Home, Home + 20f })
                {
                    Result r = Fight(type, shot, false, z, 10, wall: false, ticks: 1800);
                    if (r.Damage == 0)
                        failures.Add($"{name}: projectile {shot} never hurt the player {z - Home} tiles deeper ({r.Shots} fired)");
                }
        });

    // Shots that drift after the player without ever turning sharply.
    public static void ShotFollowing()
        => AtDepth(failures =>
        {
            foreach (var (name, type, y, velocity) in new[]
            {
                ("djinn curse", 596, 24, Vector2.Zero),
                ("dandelion seed", 836, 38, new Vector2(1f, 0f)), // hovers at the player's head
            })
                // The same 6 tiles to travel: along X, then in depth.
                foreach (var (x, z) in new[] { (Px - 6, Home), (Px, Home + 6f) })
                {
                    Setup();
                    Stand(z);
                    Main.windSpeedCurrent = 0.6f;
                    NPC from = Spawn(NPCID.Zombie, Px - 30, Home); // only the shot's source, on its own layer
                    Projectile.NewProjectile(new EntitySource_Parent(from), new Vector2(x * 16, FloorY * 16 - y),
                        velocity, type, 20, 1f, Main.myPlayer);
                    for (int t = 0; t < 900 && player.statLife == Life; t++)
                        Tick();
                    if (player.statLife == Life)
                        failures.Add($"{name}: projectile {type} never hurt the player {z - Home} tiles deeper");
                }
        });

    private static void AtDepth(Action<List<string>> run)
    {
        var failures = new List<string>();
        try
        {
            Mode(true);
            run(failures);
        }
        finally
        {
            Mode(false);
            Main.windSpeedCurrent = 0f;
            foreach (NPC n in Main.npc)
                n.active = false;
            foreach (Projectile p in Main.projectile)
                p.active = false;
            Enemy3D.Reset();
        }
        Checks.Assert(failures.Count == 0, string.Join("\n  ", failures));
    }

    // Plants on their anchor and spiders on a wall: 3D steering flew them about, mute.
    public static void Anchored()
        => AtDepth(failures =>
        {
            const int ax = Px - 8, ay = FloorY - 4;
            foreach (var (name, type, shot) in new[]
            {
                ("clinger", (int)NPCID.Clinger, 96), ("giant fungi bulb", NPCID.GiantFungiBulb, NPCID.FungiSpore),
                ("black recluse on a wall", NPCID.BlackRecluseWall, 472), ("jungle creeper on a wall", NPCID.JungleCreeperWall, 472),
            })
                foreach (bool wall in new[] { false, true })
                {
                    Setup();
                    Main.GameMode = GameModeID.Expert; // only experts' spiders spit
                    bool plant = type is NPCID.Clinger or NPCID.GiantFungiBulb;
                    // Vanilla's plants pass through tiles: their wall goes beyond the leash.
                    float deeper = wall && plant ? Home + 34f : Home + 6f;
                    Stand(deeper);
                    SyntheticWorld.Set(ax, ay, TileID.Stone); // the plant's anchor
                    for (int x = ax - 20; x <= ax + 20; x++)
                        for (int y = FloorY - 20; y < FloorY; y++)
                            Main.tile[x, y].WallType = WallID.SpiderUnsafe;
                    if (wall)
                        for (int x = 110; x <= 210; x++)
                            for (int y = FloorY - 39; y < FloorY; y++)
                                World3D.PlaceBlock(x, y, (int)deeper - 3, TileID.Stone);
                    NPC npc = Spawn(type, ax, Home);
                    if (plant)
                        (npc.ai[0], npc.ai[1]) = (ax, ay);
                    bool fired = false, hurt = false;
                    float farthest = 0f;
                    for (int t = 0; t < 3000 && !hurt; t++)
                    {
                        npc.life = npc.lifeMax;
                        Tick();
                        int slot = 0;
                        if (shot == NPCID.FungiSpore)
                            foreach (NPC spore in Main.npc)
                            {
                                if (!spore.active || spore.type != shot)
                                    continue;
                                fired = true;
                                hurt |= spore.Hitbox.Intersects(player.Hitbox) && MathF.Abs(Enemy3D.GetZ(spore) - deeper) <= 1.35f
                                    && new Enemy3DGlobalNPC().CanHitPlayer(spore, player, ref slot);
                            }
                        else
                        {
                            fired |= Main.projectile.Take(Main.maxProjectiles).Any(p => p.active && p.type == shot);
                            hurt = player.statLife < Life;
                        }
                        farthest = MathF.Max(farthest, Vector3.Distance(Enemy3D.GetWorldBottom(npc), new Vector3(ax + 0.5f, -ay, Home)));
                    }
                    Main.GameMode = GameModeID.Normal;
                    if (wall)
                    {
                        if (hurt)
                            failures.Add($"{name}: hurt the player through a wall across the depth");
                        continue;
                    }
                    if (!fired)
                        failures.Add($"{name}: never attacked");
                    else if (!hurt)
                        failures.Add($"{name}: its attack never reached the player");
                    if (npc.type != type)
                        failures.Add($"{name}: turned into NPC {npc.type}");
                    if (plant && farthest > 18f)
                        failures.Add($"{name}: strayed {farthest:0} tiles from its anchor");
                }
        });

    public static void Run()
    {
        var failures = new List<string>();
        void Check(bool ok, string what) { if (!ok) failures.Add(what); }
        float far = Home + 20f, near = Home + 8f;
        try
        {
            Mode(true);
            // name, NPC, its projectile, vanilla damage, player depth, x distance, does a wall stop it in vanilla
            foreach (var (name, type, shot, damage, z, dx) in new[]
            {
                ("archer", (int)NPCID.SkeletonArcher, 82, 35, far, 8),
                ("caster", NPCID.Necromancer, 290, 30, far, 8),
                ("hornet", NPCID.Hornet, 55, 10, near, 6),
                ("spiked slime", NPCID.SlimeSpiked, 605, 9, near, 4),
            })
            {
                Result open = Fight(type, shot, false, z, dx, wall: false);
                Check(open.Shots > 0, $"{name} never fired projectile {shot}");
                if (open.Shots == 0)
                    continue;
                Check(open.ShotDamage == damage, $"{name}: projectile damage {open.ShotDamage}, vanilla {damage}");
                Check(open.Damage > 0, $"{name}: {open.Shots} shots, player at depth {z} never hurt");
                if (type == NPCID.SkeletonArcher)
                {
                    Check(MathF.Abs(open.Speed - 11f) < 0.3f, $"archer: arrow speed {open.Speed:0.##} px/tick, vanilla 11");
                    Check(open.MovedWhileAiming < 0.2f, $"archer moved {open.MovedWhileAiming:0.##} tiles while aiming");
                }
                Result walled = Fight(type, shot, false, z, dx, wall: true);
                Check(walled.Damage == 0, $"{name}: {walled.Damage} damage through a wall across the depth");
            }

            // Sphere casters teleport and cast. Vanilla's spheres ignore tiles, so no wall case.
            Result sphere = Fight(NPCID.GoblinSorcerer, NPCID.ChaosBall, true, far, 8, wall: false, ticks: 1500);
            Check(sphere.Shots > 0, "goblin sorcerer never cast a chaos ball");
            Check(sphere.SphereHit, "chaos ball never reached the player in 3D");
            Result teleport = Fight(NPCID.GoblinSorcerer, -1, true, far, 8, wall: false, ticks: 300);
            Check(teleport.Teleport > 3f, "goblin sorcerer never teleported");

            // A mob that does not shoot keeps the 3D steering, and 2D is vanilla for all.
            Setup();
            Stand(far);
            var global = new Enemy3DGlobalNPC();
            NPC zombie = Spawn(NPCID.Zombie, Px - 8, Home);
            Check(!global.PreAI(zombie), "zombie runs vanilla AI in 3D");
            for (int t = 0; t < 300; t++)
                Tick();
            Check(!Main.projectile.Take(Main.maxProjectiles).Any(p => p.active), "zombie fired a projectile");
            Mode(false);
            NPC archer = Spawn(NPCID.SkeletonArcher, Px - 8, Home);
            Check(global.PreAI(zombie) && global.PreAI(archer), "2D mode replaces vanilla AI");
        }
        finally
        {
            Mode(false);
            foreach (NPC n in Main.npc)
                n.active = false;
            foreach (Projectile p in Main.projectile)
                p.active = false;
            Enemy3D.Reset();
        }
        Checks.Assert(failures.Count == 0, string.Join("\n  ", failures));
    }

    // Martian Probe and other non-boss NPCs whose vanilla AI triggers events,
    // transforms, spawns, or applies debuffs.
    public static void SpecialNpcs()
        => AtDepth(failures =>
        {
            void Check(bool ok, string what) { if (!ok) failures.Add(what); }
            Setup();
            var talkProp = typeof(Player).GetProperty("talkNPC", Any);
            int savedInvasion = Main.invasionType, savedSize = Main.invasionSize;
            bool savedMartian = NPC.downedGolemBoss;
            Main.BestiaryTracker ??= new Terraria.GameContent.Bestiary.BestiaryUnlocksTracker();
            ContentSamples.NpcBestiaryCreditIdsByNpcNetIds[NPCID.GoblinTinkerer] = "GoblinTinkerer";
            using var nameHook = new Hook(typeof(NPC).GetMethod("getNewNPCName", Any),
                new Func<Func<NPC, string>, NPC, string>((_, _) => "Test"));
            using var talkHook = new Hook(typeof(Player).GetMethod("SetTalkNPC", Any),
                new Action<Action<Player, int, bool>, Player, int, bool>((_, self, idx, _) => talkProp.SetValue(self, idx)));

            try
            {
                // 1. Martian Probe: scans, flees, and starts Martian Madness when player is below it in 3D,
                //    but does not scan a player 30 tiles away in depth.
                Setup();
                Main.invasionType = 0;
                Main.invasionSize = 0;
                float zOff = Home + 12f;
                Stand(Px, zOff);
                player.ConsumedLifeCrystals = 5;
                NPC probe = Spawn(NPCID.MartianProbe, Px, zOff);
                SetProbeY(probe, -(FloorY - 8));
                bool sawScan = false, sawFlee = false;
                for (int t = 0; t < 360 && Main.invasionType != InvasionID.MartianMadness; t++)
                {
                    Tick();
                    sawScan |= probe.ai[0] == 1f;
                    sawFlee |= probe.ai[0] == 2f;
                }
                Check(sawScan, "Martian Probe never scanned the player in 3D");
                Check(sawFlee, "Martian Probe never fled after scanning in 3D");
                Check(Main.invasionType == InvasionID.MartianMadness && Main.invasionSize > 0,
                    $"Martian Probe never started Martian Madness (invasionType={Main.invasionType}, size={Main.invasionSize})");

                // Far in depth (30 tiles = 480 px > 352 px): must not scan while beyond 352 px in 3D.
                Setup();
                Main.invasionType = 0;
                Stand(Px, Home + 30f);
                player.ConsumedLifeCrystals = 5;
                NPC farProbe = Spawn(NPCID.MartianProbe, Px, Home);
                SetProbeY(farProbe, -(FloorY - 8));
                bool scannedFar = false;
                for (int t = 0; t < 20; t++)
                {
                    Tick();
                    float d3d = Vector3.Distance(Enemy3D.GetWorldCenter(farProbe), TerrariumSystem.Player.Position + Vector3.Up) * 16f;
                    if (d3d > 360f && farProbe.ai[0] != 0f)
                        scannedFar = true;
                }
                Check(!scannedFar, "Martian Probe scanned a player beyond 352 px in depth");

                // 2. Bound NPC rescue (BoundGoblin -> GoblinTinkerer).
                Setup();
                Stand(Px, Home);
                NPC bound = Spawn(NPCID.BoundGoblin, Px + 2, Home);
                talkProp.SetValue(player, bound.whoAmI);
                for (int t = 0; t < 10 && bound.type == NPCID.BoundGoblin; t++)
                    Tick();
                talkProp.SetValue(player, -1);
                Check(bound.type == NPCID.GoblinTinkerer, $"Bound Goblin never rescued (type={bound.type})");

                // 3. Lost Girl -> Nymph when approached.
                Setup();
                Stand(Px, Home);
                NPC girl = Spawn(NPCID.LostGirl, Px + 4, Home);
                for (int t = 0; t < 60 && girl.type == NPCID.LostGirl; t++)
                    Tick();
                Check(girl.type == NPCID.Nymph, $"Lost Girl never transformed into Nymph (type={girl.type})");

                // 4. Truffle Worm -> Truffle Worm Digger when approached.
                Setup();
                Stand(Px, Home);
                NPC worm = Spawn(NPCID.TruffleWorm, Px + 4, Home);
                for (int t = 0; t < 120 && worm.type == NPCID.TruffleWorm; t++)
                    Tick();
                Check(worm.type == NPCID.TruffleWormDigger, $"Truffle Worm never burrowed (type={worm.type})");

                // 5. Medusa petrifies a player facing her.
                Setup();
                Stand(Px, Home);
                NPC medusa = Spawn(NPCID.Medusa, Px + 8, Home);
                bool stoned = false;
                for (int t = 0; t < 480 && !stoned; t++)
                {
                    player.direction = 1; // facing Medusa at Px + 8
                    medusa.life = medusa.lifeMax;
                    Tick();
                    stoned = player.FindBuffIndex(BuffID.Stoned) >= 0;
                }
                Check(stoned, "Medusa never petrified the player in 3D");

                // 6. Lifecycle transforms: Stardust Cell Small -> Big, Vortex Larva -> Hornet, Mothron Egg -> Spawn.
                Setup();
                Stand(Px - 12, Home);
                NPC cell = Spawn(NPCID.StardustCellSmall, Px, Home);
                NPC larva = Spawn(NPCID.VortexLarva, Px + 6, Home);
                NPC egg = Spawn(NPCID.MothronEgg, Px + 12, Home);
                for (int t = 0; t < 920; t++)
                {
                    cell.life = cell.lifeMax;
                    larva.life = larva.lifeMax;
                    egg.life = egg.lifeMax;
                    Tick();
                }
                Check(cell.type == NPCID.StardustCellBig, $"Stardust Cell Small never grew (type={cell.type})");
                Check(larva.type == NPCID.VortexHornet, $"Vortex Larva never matured (type={larva.type})");
                Check(egg.type == NPCID.MothronSpawn, $"Mothron Egg never hatched (type={egg.type})");

                // 7. Martian Officer spawns Force Bubble.
                Setup();
                Stand(Px - 10, Home);
                NPC officer = Spawn(NPCID.MartianOfficer, Px, Home);
                bool bubble = false;
                for (int t = 0; t < 30 && !bubble; t++)
                {
                    Tick();
                    bubble = Main.npc.Take(Main.maxNPCs).Any(n => n.active && n.type == NPCID.ForceBubble);
                }
                Check(bubble, "Martian Officer never spawned its Force Bubble");
            }
            finally
            {
                if (player != null) talkProp.SetValue(player, -1);
                Main.invasionType = savedInvasion;
                Main.invasionSize = savedSize;
                NPC.downedGolemBoss = savedMartian;
            }
        });

    private static void SetProbeY(NPC npc, float worldY)
    {
        npc.Bottom = new Vector2(npc.Bottom.X, -worldY * 16f);
        var states = (Array)typeof(Enemy3D).GetField("States", Any).GetValue(null);
        object st = states.GetValue(npc.whoAmI);
        FieldInfo posF = st.GetType().GetField("Pos");
        var pos = (Vector3)posF.GetValue(st);
        pos.Y = worldY;
        posF.SetValue(st, pos);
        states.SetValue(st, npc.whoAmI);
    }

    // Non-boss worms (Wyvern, Giant Worm, Digger, Bone Serpent, Crawltipede) hunt
    // the player in depth with segments following the head in 3D, and hit only at
    // their own depth.
    public static void Worms3D()
        => AtDepth(failures =>
        {
            void Check(bool ok, string what) { if (!ok) failures.Add(what); }
            var global = new Enemy3DGlobalNPC();
            foreach (var (name, headType, bodyType, tailType, gap, underground) in new[]
            {
                ("Wyvern", (int)NPCID.WyvernHead, (int)NPCID.WyvernBody, (int)NPCID.WyvernTail, 42, false),
                ("Giant Worm", (int)NPCID.GiantWormHead, (int)NPCID.GiantWormBody, (int)NPCID.GiantWormTail, 22, true),
                ("Digger", (int)NPCID.DiggerHead, (int)NPCID.DiggerBody, (int)NPCID.DiggerTail, 38, true),
                ("Bone Serpent", (int)NPCID.BoneSerpentHead, (int)NPCID.BoneSerpentBody, (int)NPCID.BoneSerpentTail, 22, true),
                ("Crawltipede", (int)NPCID.SolarCrawltipedeHead, (int)NPCID.SolarCrawltipedeBody, (int)NPCID.SolarCrawltipedeTail, 34, false),
            })
            {
                Setup();
                Main.worldSurface = underground ? FloorY - 40 : FloorY + 40;
                Main.rockLayer = Main.worldSurface + 20;
                float playerZ = Home + 20f;
                Stand(Px, playerZ);
                if (underground)
                    player.ZoneUnderworldHeight = true;
                NPC head = Spawn(headType, Px - 12, Home);
                if (!underground)
                    SetProbeY(head, -(FloorY - 22));
                if (headType == NPCID.SolarCrawltipedeHead)
                    TerrariumSystem.Player.Position = new Vector3(Px + 0.5f, -(FloorY - 24), playerZ);
                Check(Enemy3D.IsControlling(head), $"{name}: Enemy3D.IsControlling returned false");
                float startZ = Enemy3D.GetZ(head);
                int maxSegs = 0;
                float worstGap = 0f;
                float maxHeadMoveZ = 0f;
                bool bodyFollowed = false;
                for (int t = 0; t < 240; t++)
                {
                    Tick();
                    var segs = Main.npc.Take(Main.maxNPCs)
                        .Where(n => n.active && n.aiStyle == NPCAIStyleID.Worm && (n.type == headType || n.type == bodyType || n.type == tailType || n.realLife == head.whoAmI))
                        .ToArray();
                    if (segs.Length > maxSegs) maxSegs = segs.Length;
                    float hz = Enemy3D.GetZ(head);
                    maxHeadMoveZ = MathF.Max(maxHeadMoveZ, MathF.Abs(hz - startZ));
                    foreach (NPC seg in segs)
                    {
                        if (seg == head || t < 5) continue;
                        int ahead = (int)seg.ai[1];
                        if (ahead >= 0 && ahead < Main.maxNPCs && Main.npc[ahead].active)
                        {
                            float d = Vector3.Distance(Enemy3D.GetWorldCenter(seg), Enemy3D.GetWorldCenter(Main.npc[ahead])) * 16f;
                            worstGap = MathF.Max(worstGap, MathF.Abs(d - gap));
                            if (MathF.Abs(Enemy3D.GetZ(seg) - startZ) > 2f)
                                bodyFollowed = true;
                        }
                    }
                }
                Check(maxSegs >= 3, $"{name}: never spawned segments (count={maxSegs})");
                Check(maxHeadMoveZ > 3f, $"{name}: head never hunted into depth (moved {maxHeadMoveZ:0.##} tiles)");
                Check(bodyFollowed, $"{name}: segments never followed head into depth");
                Check(worstGap < 20f, $"{name}: segment spacing drifted by {worstGap:0.##} px");

                // Depth-gated contact damage.
                int cd = 0;
                TerrariumSystem.Player.Position = Enemy3D.GetWorldBottom(head);
                TerrariumSystem.Player.SyncToTerraria(player);
                Check(global.CanHitPlayer(head, player, ref cd), $"{name}: cannot hit player at same depth");
                TerrariumSystem.Player.Position = Enemy3D.GetWorldBottom(head) + new Vector3(0f, 0f, 15f);
                TerrariumSystem.Player.SyncToTerraria(player);
                Check(!global.CanHitPlayer(head, player, ref cd), $"{name}: hit player 15 layers away in depth");
            }
            WeaverStars(Check);
        });

    // The Milkyway Weaver's stars, which call more of the pillar's mobs, are drawn at its own depth.
    private static void WeaverStars(Action<bool, string> check)
    {
        Setup();
        Stand(Px, Home + 20f);
        NPC weaver = Spawn(NPCID.StardustWormHead, Px - 12, Home);
        float off = -1f;
        for (int t = 0; t < 620 && off < 0f; t++)
        {
            weaver.life = weaver.lifeMax;
            Tick();
            foreach (Projectile p in Main.projectile)
                if (p.active && p.type == ProjectileID.StardustTowerMark)
                    off = MathF.Abs(Projectile3D.GetZ(p) - Enemy3D.GetZ(weaver));
        }
        check(off >= 0f, "Milkyway Weaver never drew its stars");
        check(off < 3f, $"Milkyway Weaver's stars are {off:0.#} layers from it");
    }

    // Swimming fish and jellyfish (aiStyle 16 and 18) must only swim where there is
    // water on their own depth layer, and fall/flop like vanilla out of water.
    public static void Fish3D()
        => AtDepth(failures =>
        {
            void Check(bool ok, string what) { if (!ok) failures.Add(what); }
            foreach (var (name, type) in new[]
            {
                ("Piranha", (int)NPCID.Piranha),
                ("Shark", (int)NPCID.Shark),
                ("Goldfish", (int)NPCID.Goldfish),
                ("Blue Jellyfish", (int)NPCID.BlueJellyfish),
            })
            {
                // 1. Over dry jungle land: fish must fall to the ground and never fly up toward the player.
                Setup();
                Stand(Px + 10, Home);
                TerrariumSystem.Player.Position = new Vector3(Px + 10.5f, -(FloorY - 10), Home);
                NPC dryFish = Spawn(type, Px, Home);
                SetProbeY(dryFish, -(FloorY - 8));
                float maxRise = float.MinValue;
                bool touchedFloor = false;
                for (int t = 0; t < 180; t++)
                {
                    Tick();
                    float y = Enemy3D.GetWorldBottom(dryFish).Y;
                    maxRise = MathF.Max(maxRise, y);
                    if (y <= -FloorY + 0.25f)
                        touchedFloor = true;
                }
                Check(touchedFloor, $"{name}: floated in dry air instead of falling to the ground (endY={Enemy3D.GetWorldBottom(dryFish).Y:0.##}, floor={-FloorY})");
                Check(maxRise < -(FloorY - 8) + 2.5f, $"{name}: flew upward in dry air (maxY={maxRise:0.##}, start={-(FloorY - 8)})");

                // 2. Water only on HomeZ, dry air off HomeZ via LiquidFlow3D: must fall and not swim in ghost water.
                Setup();
                LiquidFlow3D.Reset();
                SyntheticWorld.Pool(Px - 6, FloorY - 10, Px + 6, FloorY - 1, LiquidID.Water);
                float offZ = Home + 12f;
                for (int x = Px - 6; x <= Px + 6; x++)
                    for (int y = FloorY - 10; y < FloorY; y++)
                        LiquidFlow3D.SetCell(x, y, (int)offZ, (byte)LiquidID.Water, 0);
                Checks.Assert(!Liquid3D.TryGetFill(Px, FloorY - 6, (int)offZ, out _, out _), "fixture: offZ should be dry");
                Stand(Px + 6, offZ);
                NPC ghostFish = Spawn(type, Px, offZ);
                SetProbeY(ghostFish, -(FloorY - 6));
                bool fellOffHome = false;
                for (int t = 0; t < 120; t++)
                {
                    Tick();
                    if (Enemy3D.GetWorldBottom(ghostFish).Y <= -FloorY + 0.25f)
                        fellOffHome = true;
                }
                LiquidFlow3D.Reset();
                Check(fellOffHome, $"{name}: swam in air off HomeZ over a HomeZ-only pool");

                // 3. Inside actual water on its own layer: must stay inside the water (never fly above surface).
                Setup();
                SyntheticWorld.Pool(Px - 8, FloorY - 10, Px + 8, FloorY - 1, LiquidID.Water);
                World3D.Reset();
                Stand(Px + 2, Home);
                TerrariumSystem.Player.Position = new Vector3(Px + 2.5f, -(FloorY - 18), Home); // dry player above pool
                NPC wetFish = Spawn(type, Px, Home);
                SetProbeY(wetFish, -(FloorY - 5));
                float maxWetY = float.MinValue;
                for (int t = 0; t < 240; t++)
                {
                    Tick();
                    maxWetY = MathF.Max(maxWetY, Enemy3D.GetWorldBottom(wetFish).Y);
                }
                Check(maxWetY <= -(FloorY - 10) + 1.0f, $"{name}: swam out of the water into air (maxY={maxWetY:0.##}, surface={-(FloorY - 10)})");
            }
        });
}
