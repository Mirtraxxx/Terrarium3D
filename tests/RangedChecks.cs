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
}
