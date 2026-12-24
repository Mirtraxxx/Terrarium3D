using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.GameContent.ItemDropRules;
using Terraria.ID;

namespace Terrarium3D.Tests;

// The Eater of Worlds through the game's own code (NPC.NewNPC, UpdateNPC, checkDead,
// Player.Update_NPCCollision, the 3D weapons), as vanilla 2D and in 3D.
public static class EaterOfWorldsChecks
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private const int FloorY = 150; // MovementChecks.Flat
    private const int Px = 200;
    private const int Life = 100000;

    private static Hook hit, chat, names;
    private static Player player;
    private static bool threeD;
    private static long allocated;
    private static readonly List<string> Failed = new();
    private static float Home => World3D.HomeZ + 0.5f;
    private static Player3D Body => TerrariumSystem.Player;

    private delegate bool CanHitOrig(NPC npc, Player target, ref int slot);
    private delegate bool CanHit(CanHitOrig orig, NPC npc, Player target, ref int slot);

    public static void Run()
    {
        SyntheticWorld.Build();
        int mode = Main.GameMode;
        bool day = Main.dayTime, downed = NPC.downedBoss2;
        Failed.Clear();
        try
        {
            foreach (bool expert in new[] { false, true })
            {
                SamePlane(expert);
                Hunt(expert);
                Splits(expert);
            }
            Edges();
            Dig();
            Contact();
            Spit();
            Leaves();
            Toggle();
            Drawing();
        }
        finally
        {
            Mode(false);
            Main.GameMode = mode;
            Main.dayTime = day;
            NPC.downedBoss2 = downed;
            WorldGen.spawnMeteor = false;
            if (player != null) player.dead = false;
            foreach (NPC n in Main.npc) n.active = false;
            foreach (Item item in Main.item) item.active = false;
            Enemy3D.Reset();
            World3D.Reset();
        }
        Checks.Assert(Failed.Count == 0, $"{Failed.Count} broken:\n  " + string.Join("\n  ", Failed));
    }

    private static void Expect(bool ok, string what)
    {
        if (!ok) Failed.Add(what);
    }

    private static void Mode(bool on)
    {
        threeD = on;
        typeof(TerrariumSystem).GetProperty("Active3D", Any).SetValue(null, on);
    }

    private static void Setup(bool in3D, bool expert, float z)
    {
        RangedChecks.Setup(); // the mod's hooks, installed once for all checks
        player = Main.player[0];
        player.ZoneCorrupt = true;
        Type loader = typeof(Main).Assembly.GetType("Terraria.ModLoader.NPCLoader");
        if (hit == null)
        {
            // No mod is loaded: ask the mod's GlobalNPC where NPCLoader would.
            var global = new Enemy3DGlobalNPC();
            hit = new Hook(loader.GetMethod("CanHitPlayer", Any), new CanHit((CanHitOrig orig, NPC npc, Player target, ref int slot)
                => global.CanHitPlayer(npc, target, ref slot) && orig(npc, target, ref slot)));
            names = new Hook(typeof(Lang).GetMethod("GetNPCNameValue", new[] { typeof(int) }),
                new Func<Func<int, string>, int, string>((_, _) => ""));
            chat = new Hook(typeof(Main).GetMethod("NewText", new[] { typeof(string), typeof(byte), typeof(byte), typeof(byte) }),
                new Action<Action<string, byte, byte, byte>, string, byte, byte, byte>((_, _, _, _, _) => { }));
        }
        Main.BestiaryTracker ??= new Terraria.GameContent.Bestiary.BestiaryUnlocksTracker();
        foreach (int type in new[] { 13, 14, 15, 666 }) // kills are recorded by these ids
            ContentSamples.NpcBestiaryCreditIdsByNpcNetIds[type] = "Eater";
        if (Main.ItemDropSolver == null)
        {
            var drops = new ItemDropDatabase();
            drops.Populate();
            Main.ItemDropsDB = drops;
            Main.ItemDropSolver = new ItemDropResolver(drops);
        }
        foreach (Item item in Main.item) item.active = false;
        Enemy3D.Reset();
        Main.rand = new Terraria.Utilities.UnifiedRandom(5);
        Main.GameMode = expert ? GameModeID.Expert : GameModeID.Normal;
        Main.dayTime = false;
        Main.time = 1000;
        NPC.downedBoss2 = false;
        Main.screenPosition = new Vector2(Px * 16 - 960, FloorY * 16 - 540);
        Main.screenWidth = 1920;
        Main.screenHeight = 1080;
        Mode(in3D);
        Stand(new Vector3(Px + 0.5f, -FloorY, z));
    }

    // Every layer flat, as the 2D map is: air down to the floor, but for the blocks asked for.
    private static void FlatLayers(int x0, int x1, int top, int z0, int z1, Func<int, int, int, bool> block = null)
    {
        var xs = new List<int>(); var ys = new List<int>(); var zs = new List<int>();
        for (int x = x0; x <= x1; x++)
            for (int y = top; y < FloorY; y++)
                for (int z = z0; z <= z1; z++)
                {
                    xs.Add(x); ys.Add(y); zs.Add(z);
                }
        World3D.ImportOverrides(xs.ToArray(), ys.ToArray(), zs.ToArray(), 
            xs.Select((x, i) => (ushort)(block?.Invoke(x, ys[i], zs[i]) == true ? TileID.Stone + 1 : 0)).ToArray());
    }

    private static void Stand(Vector3 feet)
    {
        Body.Position = feet;
        Body.SyncToTerraria(player);
        Heal();
    }

    private static void Heal()
    {
        player.statLife = player.statLifeMax = player.statLifeMax2 = Life;
        player.immune = false;
        player.immuneTime = 0;
        Array.Clear(player.hurtCooldowns, 0, player.hurtCooldowns.Length);
    }

    // As vanilla's boss summon: from slot 1, underground, off to one side.
    private static NPC Summon(float? z = null, int dx = -45)
    {
        int i = NPC.NewNPC(NPC.GetBossSpawnSource(0), (Px + dx) * 16 + 8, (FloorY + 12) * 16, NPCID.EaterofWorldsHead, 1);
        if (z is { } depth)
            Put(Main.npc[i], depth);
        return Main.npc[i];
    }

    private static readonly Array States = (Array)typeof(Enemy3D).GetField("States", Any).GetValue(null);

    // Stamps a depth, and where the NPC now is, into the 3D state.
    private static void Put(NPC n, float z, Vector3? direction = null)
    {
        object s = States.GetValue(n.whoAmI);
        Type type = s.GetType();
        type.GetField("Active").SetValue(s, true);
        type.GetField("Pos").SetValue(s, new Vector3(n.Center.X / 16f, -n.Bottom.Y / 16f, z));
        type.GetField("Vel").SetValue(s, Vector3.Zero);
        if (direction is { } d)
            type.GetField("DashDir").SetValue(s, d);
        States.SetValue(s, n.whoAmI);
    }

    private static bool Eater(NPC n) => n.active && n.type is 13 or 14 or 15 && n.active;
    private static NPC[] Worm() => Main.npc.Take(Main.maxNPCs).Where(Eater).ToArray();
    private static Vector3 At(NPC n) => new(n.Center.X / 16f, -n.Center.Y / 16f, threeD ? Enemy3D.GetZ(n) : Home);
    private static Vector3 Me => Body.Position + Vector3.Up * (Player.defaultHeight / 32f);

    private static void Tick()
    {
        Body.SyncToTerraria(player);
        for (int i = 0; i < Main.maxNPCs; i++)
            if (Main.npc[i].active)
                Main.npc[i].UpdateNPC(i);
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        if (threeD)
            Enemy3D.Update(1f / 60f, Body);
        allocated += GC.GetAllocatedBytesForCurrentThread() - bytes;
    }

    private static int Touch()
    {
        Body.SyncToTerraria(player);
        Heal();
        typeof(Player).GetMethod("Update_NPCCollision", Any).Invoke(player, null);
        return Life - player.statLife;
    }

    private static void Kill(NPC n)
    {
        n.life = 0;
        n.HitEffect();
        n.checkDead();
        n.active = false;
    }

    // Worst error of the spacing vanilla keeps between a segment and the one ahead, px.
    private static float Loose()
    {
        float worst = 0f;
        foreach (NPC n in Worm())
            if (n.type != NPCID.EaterofWorldsHead)
                worst = MathF.Max(worst, MathF.Abs(Vector3.Distance(At(n), At(Main.npc[(int)n.ai[1]])) * 16f - (int)(n.width * n.scale)));
        return worst;
    }

    // On the vanilla layer, with the player on it too, 3D must be vanilla to the pixel. After
    // the player jumps aside, rounding can tip a tile's edge a tick apart: then only roughly.
    private static void SamePlane(bool expert)
    {
        const int ticks = 700;
        string label = expert ? "Expert" : "Normal";
        var path = new Vector3[2, ticks];
        var alpha = new int[2, ticks];
        var stats = new string[2];
        for (int m = 0; m < 2; m++)
        {
            Setup(m == 1, expert, Home);
            NPC head = Summon(m == 1 ? Home : null);
            for (int t = 0; t < ticks; t++)
            {
                Heal();
                if (t == 350) Stand(Body.Position + new Vector3(14f, 6f, 0f));
                Tick();
                path[m, t] = At(head);
                alpha[m, t] = Worm().Sum(n => n.alpha);
            }
            stats[m] = string.Join(" ", Worm().GroupBy(n => n.type).OrderBy(g => g.Key)
                .Select(g => $"{g.Key}x{g.Count()} life {g.First().lifeMax} damage {g.First().damage} defense {g.First().defense}"));
        }
        float early = 0f, late = 0f;
        int faded = 0;
        for (int t = 0; t < ticks; t++)
        {
            float off = Vector3.Distance(path[0, t], path[1, t]) * 16f;
            if (t < 350) early = MathF.Max(early, off);
            late = MathF.Max(late, off);
            if (t < 350 && alpha[0, t] != alpha[1, t]) faded++;
        }
        Console.WriteLine($"  {label} same plane: head at most {early:0.00} px from vanilla in 350 ticks, {late:0.00} in {ticks}; fade differs on {faded} of the 350; {stats[1]}");
        Expect(stats[0] == stats[1], $"{label}: vanilla {stats[0]}, 3D {stats[1]}");
        Expect(early < 0.1f && late < 96f, $"{label}: the head strays {early:0.0} then {late:0.0} px from vanilla's path");
        Expect(faded == 0, $"{label}: fade differs on {faded} ticks");
    }

    // Off HomeZ, with the player changing depth: speed, reach, chain.
    private static void Hunt(bool expert)
    {
        string label = expert ? "Expert" : "Normal";
        var top = new float[2];
        var hits = new int[2];
        float loose = 0f, nearest = float.MaxValue, tail = 0f, headTravel = 0f;
        for (int m = 0; m < 2; m++)
        {
            float z = m == 1 ? Home + 14f : Home;
            Setup(m == 1, expert, z);
            if (m == 1) FlatLayers(120, 280, FloorY - 45, World3D.HomeZ - 20, World3D.HomeZ + 36);
            NPC head = Summon();
            Tick();
            if (m == 1)
            {
                float spread = Worm().Max(n => At(n).Z) - Worm().Min(n => At(n).Z);
                Expect(MathF.Abs(At(head).Z - z) <= 13f && spread < 0.6f, $"{label}: starts at depth {At(head).Z:0.0}, segments {spread:0.0} apart");
            }
            int expected = 2 + (expert ? 70 : 65);
            Expect(Worm().Length == expected, $"{label}: {Worm().Length} segments after a tick, vanilla makes {expected}");
            float headZ = At(head).Z, tailZ = At(Worm().First(n => n.type == 15)).Z;
            allocated = 0;
            for (int t = 0; t < 1800; t++)
            {
                if (m == 1 && t == 600) Stand(Body.Position + new Vector3(0f, 0f, 12f));
                if (m == 1 && t == 1200) Stand(Body.Position + new Vector3(0f, 0f, -30f));
                Vector3 before = At(head);
                Heal();
                Tick();
                if (Touch() > 0) hits[m]++;
                Heal();
                top[m] = MathF.Max(top[m], Vector3.Distance(before, At(head)) * 16f);
                if (m == 0) continue;
                loose = MathF.Max(loose, Loose());
                headTravel = MathF.Max(headTravel, MathF.Abs(At(head).Z - headZ));
                tail = MathF.Max(tail, MathF.Abs(At(Worm().First(n => n.type == 15)).Z - tailZ));
                if (t >= 1200) nearest = MathF.Min(nearest, Vector3.Distance(At(head), Me));
            }
        }
        Console.WriteLine($"  {label} hunt: top speed {top[0]:0.0}/{top[1]:0.0} px, ticks touching {hits[0]}/{hits[1]}, spacing off by {loose:0.00} px, "
            + $"head {headTravel:0.0} and tail {tail:0.0} tiles in depth, {nearest:0.0} tiles from the player after they moved 30 layers, {allocated / 1800} B per tick");
        Expect(MathF.Abs(top[0] - top[1]) < 2.5f, $"{label}: top speed 3D {top[1]:0.0}, vanilla {top[0]:0.0}");
        Expect(loose < 0.2f, $"{label}: a segment is {loose:0.00} px off its spacing");
        // It is 160 tiles long, so in half a minute the tail has only cut the head's corners.
        Expect(headTravel > 12f && tail > 4f, $"{label}: depth travelled by head {headTravel:0.0}, tail {tail:0.0}");
        Expect(nearest < 2.5f && hits[1] > 0, $"{label}: comes no nearer than {nearest:0.0} tiles, {hits[1]} hits");
        Expect(allocated / 1800 < 512, $"{label}: {allocated / 1800} bytes per tick");
    }

    private static string Shape() => string.Join(" ", Worm().Select(n =>
        $"{n.whoAmI}:{n.type}{(n.type == 13 ? "" : "<" + (int)n.ai[1])}{(n.type == 15 ? "" : ">" + (int)n.ai[0])} {n.life}/{n.lifeMax} {n.damage}/{n.defense}"));

    private static void Splits(bool expert)
    {
        string label = expert ? "Expert" : "Normal";
        var shapes = new string[2, 4];
        for (int m = 0; m < 2; m++)
        {
            Setup(m == 1, expert, m == 1 ? Home + 10f : Home);
            NPC head = Summon();
            for (int t = 0; t < 120; t++) Tick();
            NPC[] worm = Worm();
            worm[30].life = worm[30].lifeMax / 2; // the share of life survives the change of type
            worm[29].life = worm[29].lifeMax / 2;
            int step = 0;
            foreach (NPC victim in new[] { Main.npc[(int)worm[29].ai[0]], head, worm.First(n => n.type == 15) })
            {
                Kill(victim);
                Tick();
                shapes[m, step++] = Shape();
                Expect(!NPC.downedBoss2, $"{label}: downedBoss2 with {Worm().Length} segments left");
            }
            if (m == 1)
            {
                NPC[] heads = Worm().Where(n => n.type == 13).ToArray();
                Vector3[] from = heads.Select(At).ToArray();
                for (int t = 0; t < 120; t++) Tick();
                Expect(heads.Length == 2, $"{label}: {heads.Length} heads after the cuts");
                for (int i = 0; i < heads.Length; i++)
                    Expect(Vector3.Distance(from[i], At(heads[i])) > 3f, $"{label}: split worm {i} does not move");
                Expect(Loose() < 0.2f, $"{label}: split worms are {Loose():0.0} px loose");
            }
            // The rest, from the back, so nothing dies on its own.
            int guard = 0;
            while (Worm().Length > 0 && guard++ < 100)
            {
                Expect(!NPC.downedBoss2, $"{label}: downed early");
                foreach (Item item in Main.item) item.active = false;
                Kill(Worm().Last());
                if (Worm().Length > 0) Tick();
            }
            Expect(NPC.downedBoss2, $"{label} {(m == 1 ? "3D" : "2D")}: the last segment does not count as the boss");
            shapes[m, 3] = Main.item.Take(Main.maxItems).Any(i => i.active).ToString();
        }
        for (int step = 0; step < 4; step++)
            Expect(shapes[0, step] == shapes[1, step], $"{label} cut {step}: vanilla {shapes[0, step]}\n    3D {shapes[1, step]}");
        Expect(shapes[1, 3] == "True", $"{label}: no loot from the last segment");
        Console.WriteLine($"  {label} cuts: middle, head and tail as vanilla; downedBoss2 and loot with the last segment");
    }

    // The player near the first and the last layer: it goes past the edge, but comes back.
    private static void Edges()
    {
        foreach (bool expert in new[] { false, true })
            foreach (float z in new[] { 2f, World3D.Depth - 2f })
            {
                Setup(true, expert, z);
                FlatLayers(150, 250, FloorY - 30, (int)MathF.Max(0f, z - 12f), (int)MathF.Min(World3D.Depth - 1, z + 12f));
                // From within the world, straight across the depth: the hardest run past the edge.
                NPC head = Summon(z < Home ? z + 40f : z - 40f, 0);
                float past = 0f;
                int visits = 0, outside = 0, longest = 0;
                bool near = false;
                for (int t = 0; t < 3600; t++)
                {
                    Heal();
                    Tick();
                    float at = At(head).Z, over = MathF.Max(-at, at - World3D.Depth);
                    past = MathF.Max(past, over);
                    longest = Math.Max(longest, outside = over > 0f ? outside + 1 : 0);
                    float d = Vector3.Distance(At(head), Me);
                    if (d < 3f && !near) visits++;
                    near = d < 6f && (near || d < 3f);
                }
                string label = $"{(expert ? "Expert" : "Normal")} player at z {z:0}";
                Console.WriteLine($"  {label}: head at most {past:0.0} tiles past the edge, {longest} ticks at a time, reached the player {visits} times in a minute");
                Expect(past < 60f && longest < 600 && visits >= 3, $"{label}: {past:0.0} tiles past the edge for {longest} ticks, {visits} visits");
            }
    }

    // It digs in what is solid on its own layers, not in the 2D map.
    private static void Dig()
    {
        const int x = Px + 20, y = FloorY - 25;
        float z = Home + 12f;
        var digs = new float[2];
        for (int m = 0; m < 2; m++)
        {
            Setup(true, false, z);
            // A block only there (m 1), or only in the 2D map (m 0).
            bool there = m == 1;
            FlatLayers(150, 260, FloorY - 45, World3D.HomeZ + 2, World3D.HomeZ + 24, (i, j, k) => there && i == x && j == y && k == (int)z);
            if (!there) SyntheticWorld.Set(x, y, TileID.Stone);
            NPC head = Main.npc[NPC.NewNPC(NPC.GetBossSpawnSource(0), x * 16 + 8, y * 16 + 27, NPCID.EaterofWorldsHead, 1)];
            Put(head, z);
            Tick();
            digs[m] = head.localAI[0];
        }
        Expect(digs[0] == 0f && digs[1] == 1f, $"digging: beside the 2D map's block {digs[0]}, in its own layer's {digs[1]}");
    }

    private static void Contact()
    {
        Setup(true, false, Home + 14f);
        FlatLayers(120, 280, FloorY - 45, World3D.HomeZ - 4, World3D.HomeZ + 36);
        NPC head = Summon();
        for (int t = 0; t < 60; t++) Tick();
        foreach (NPC part in new[] { head, Main.npc[(int)head.ai[0]], Worm().First(n => n.type == 15) })
        {
            // Alone, in the open, so that no neighbour hurts in its place.
            foreach (NPC n in Worm()) n.active = n == part;
            part.position = new Vector2(Px * 16, (FloorY - 20) * 16);
            Put(part, Home + 14f);
            Vector3 at = At(part);
            var under = new Vector3(at.X, at.Y - Player.defaultHeight / 32f, at.Z);
            Stand(under);
            int same = Touch();
            Expect(same >= part.damage * 0.8f && same <= part.damage * 1.2f, $"type {part.type}: {same} damage, vanilla about {part.damage}");
            float reach = part.width / 32f + Player3D.HalfWidth;
            Stand(under + new Vector3(0f, 0f, reach + 0.1f));
            Expect(Touch() == 0, $"type {part.type} hurts from {reach + 0.1f:0.0} tiles in depth");
            Stand(under - new Vector3(0f, 0f, reach - 0.1f));
            Expect(Touch() > 0, $"type {part.type} does not hurt from {reach - 0.1f:0.0} tiles in depth");

            Expect(Shoot(part) > 0, $"type {part.type}: an arrow does not hurt it at its depth");
            foreach (NPC n in Main.npc) if (n.type is 13 or 14 or 15 && n.life > 0) n.active = true;
        }
        var other = new NPC { whoAmI = 150, active = true };
        other.SetDefaults(NPCID.DevourerHead);
        other.active = true;
        Main.npc[150] = other;
        Expect(!Enemy3D.IsControlling(other) && !Enemy3D.IsBossSupportedIn3D(other), "a Devourer is no longer left to vanilla");
        Expect(Enemy3D.IsBossSupportedIn3D(head), "the Eater is not a 3D boss");
    }

    private static int Shoot(NPC part)
    {
        var bow = new Item();
        bow.SetDefaults(ItemID.WoodenBow);
        player.inventory[player.selectedItem] = bow;
        player.inventory[54].SetDefaults(ItemID.WoodenArrow);
        player.inventory[54].stack = 99;
        RangedMagic3D.Reset();
        Vector3 at = Enemy3D.GetWorldCenter(part);
        Stand(new Vector3(at.X, at.Y - 1.5f, at.Z + 7f));
        Vector3 eye = Body.Position + Vector3.Up * 1.5f;
        int life = part.life;
        RangedMagic3D.TryUse(player, Body, eye, Vector3.Normalize(at - eye), out _);
        for (int t = 0; t < 60 && part.life == life; t++)
            RangedMagic3D.Update(1f / 60f, player, Body);
        return life - part.life;
    }

    // Expert spit: vanilla's rate, the segment's depth, and it flies at the 3D player.
    private static void Spit()
    {
        var count = new int[2];
        var speed = new float[2];
        int hurt = 0;
        float offDepth = 0f;
        for (int m = 0; m < 2; m++)
        {
            Setup(m == 1, true, m == 1 ? Home + 14f : Home);
            if (m == 1) FlatLayers(120, 280, FloorY - 45, World3D.HomeZ - 20, World3D.HomeZ + 36);
            Main.worldSurface = 400; // bodies spit only above the surface
            Summon();
            var seen = new bool[Main.maxNPCs];
            for (int t = 0; t < 2400; t++)
            {
                Heal();
                Tick();
                foreach (NPC n in Main.npc.Take(Main.maxNPCs))
                {
                    bool spit = n.active && n.type == NPCID.VileSpitEaterOfWorlds;
                    if (spit && !seen[n.whoAmI])
                    {
                        count[m]++;
                        if (m == 1) offDepth = MathF.Max(offDepth, Worm().Min(w => Vector3.Distance(At(w), At(n))));
                    }
                    else if (spit)
                        speed[m] = MathF.Max(speed[m], m == 1 ? Speed(n) : n.velocity.Length());
                    seen[n.whoAmI] = spit;
                }
            }
        }
        // One spit, from 9 layers away, with and without a wall that only that depth has.
        foreach (bool wall in new[] { false, true })
        {
            Setup(true, true, Home + 14f);
            FlatLayers(120, 280, FloorY - 45, World3D.HomeZ - 4, World3D.HomeZ + 36,
                (x, y, z) => wall && z == World3D.HomeZ + 9 && y >= FloorY - 12 && Math.Abs(x - Px) <= 8);
            int i = NPC.NewNPC(NPC.GetBossSpawnSource(0), Px * 16 + 8, FloorY * 16 - 24, NPCID.VileSpitEaterOfWorlds, 0, 0f, 1f);
            Put(Main.npc[i], Home + 5f);
            int damage = 0;
            for (int t = 0; t < 120 && Main.npc[i].active && damage == 0; t++)
            {
                Tick();
                damage = Touch();
            }
            if (!wall) hurt = damage;
            Expect(damage > 0 != wall, $"spit {(wall ? "through a wall" : "in the open")}: {damage} damage");
        }
        Console.WriteLine($"  spit: {count[0]}/{count[1]} in 2400 ticks, {speed[0]:0.0}/{speed[1]:0.0} px per tick, born {offDepth:0.0} tiles from a segment, {hurt} damage");
        Expect(count[0] > 5 && count[1] > count[0] / 3 && count[1] < count[0] * 3, $"spits: 3D {count[1]}, vanilla {count[0]}");
        Expect(MathF.Abs(speed[0] - speed[1]) < 0.3f, $"spit speed: 3D {speed[1]:0.0}, vanilla {speed[0]:0.0}");
        Expect(offDepth < 2.5f, $"a spit starts {offDepth:0.0} tiles from the worm");
    }

    private static float Speed(NPC n)
    {
        object s = States.GetValue(n.whoAmI);
        return ((Vector3)s.GetType().GetField("Vel").GetValue(s)).Length() / 3.75f;
    }

    private static void Leaves()
    {
        foreach (bool dies in new[] { true, false })
        {
            var gone = new int[2];
            for (int m = 0; m < 2; m++)
            {
                Setup(m == 1, false, m == 1 ? Home + 8f : Home);
                Summon();
                for (int t = 0; t < 200; t++) Tick();
                if (dies) player.dead = true;
                else player.ZoneCorrupt = false;
                gone[m] = -1;
                for (int t = 0; t < 2500 && gone[m] < 0; t++)
                {
                    Tick();
                    if (Worm().Length == 0) gone[m] = t;
                }
                player.dead = false;
            }
            string label = dies ? "player dead" : "no corruption";
            Console.WriteLine($"  {label}: gone at {gone[0]}/{gone[1]}");
            Expect(gone[0] >= 0 && gone[1] >= 0 && Math.Abs(gone[0] - gone[1]) <= gone[0] / 4 + 30, $"{label}: gone at {gone[1]}, vanilla {gone[0]}");
            Expect(!NPC.downedBoss2, $"{label}: leaving counted as a kill");
        }
    }

    // V in the middle of the fight, there and back, cut in between.
    private static void Toggle()
    {
        Setup(true, false, Home + 14f);
        FlatLayers(120, 280, FloorY - 45, World3D.HomeZ - 4, World3D.HomeZ + 36);
        NPC head = Summon();
        for (int t = 0; t < 300; t++) Tick();
        float depth = At(head).Z;
        int count = Worm().Length;
        Mode(false);
        for (int t = 0; t < 200; t++) { Heal(); Tick(); }
        Expect(Worm().Length == count, $"2D kept {Worm().Length} of {count} segments");
        Kill(Worm()[20]);
        for (int t = 0; t < 100; t++) { Heal(); Tick(); }
        var flat = Worm().ToDictionary(n => n.whoAmI, n => n.Center);
        Mode(true);
        Enemy3D.Resume();
        Tick();
        float jump = Worm().Max(n => Vector2.Distance(n.Center, flat[n.whoAmI]));
        Console.WriteLine($"  toggle: largest move on the way back {jump:0.0} px, depth {depth:0.0} to {At(head).Z:0.0}, spacing off by {Loose():0.00} px");
        Expect(Worm().Length == count - 1 && Worm().Count(n => n.type == 13) == 2, $"after 2D: {Worm().Length} segments, {Worm().Count(n => n.type == 13)} heads");
        Expect(jump < 60f && MathF.Abs(At(head).Z - depth) < 2f && Loose() < 0.2f, $"back in 3D: moved {jump:0.0} px, depth {depth:0.0} to {At(head).Z:0.0}, {Loose():0.0} px loose");
        // Summoned in 2D, seen in 3D for the first time.
        Setup(false, false, Home + 14f);
        Summon();
        for (int t = 0; t < 200; t++) Tick();
        flat = Worm().ToDictionary(n => n.whoAmI, n => n.Center);
        Mode(true);
        Enemy3D.Resume();
        Tick();
        jump = Worm().Max(n => Vector2.Distance(n.Center, flat[n.whoAmI]));
        Expect(jump < 20f && Loose() < 0.2f, $"a worm from 2D: moved {jump:0.0} px, {Loose():0.0} px loose");
    }

    // ---- drawing ----

    // A made-up sprite: a round body, with two mandibles or legs in front when asked,
    // and a hole through the middle.
    private static Color[] Sprite(int w, int h, bool mandibles, bool hole)
    {
        var px = new Color[w * h];
        for (int y = 4; y < h - 4; y++)
            for (int x = 0; x < w; x++)
            {
                bool on = mandibles && y < h / 3 ? x is >= 6 and < 12 || (x >= w - 12 && x < w - 6) : x >= 8 && x < w - 8;
                if (hole && Math.Abs(x - w / 2) < 3 && Math.Abs(y - h * 2 / 3) < 3) on = false;
                if (on) px[y * w + x] = Color.White;
            }
        return px;
    }

    private static void Drawing()
    {
        const int w = 56, h = 72;
        Setup(true, false, Home + 14f);
        var into = new VertexPositionColorTexture[Enemy3D.EaterVertices];
        var frame = new Rectangle(0, 0, w, h);
        var directions = new[]
        {
            Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitZ, Vector3.Up, Vector3.Down,
            Vector3.Normalize(new Vector3(1f, 0.6f, -0.8f)),
        };
        var eyes = new[]
        {
            Vector3.UnitZ * 9f, -Vector3.UnitX * 9f, Vector3.Up * 9f, Vector3.Down * 9f,
            new Vector3(0.3f, 9f, 0.2f), new Vector3(5f, 2f, -6f),
        };
        float thinnest = float.MaxValue;
        foreach (bool mandibles in new[] { false, true })
        {
            Color[] sprite = Sprite(w, h, mandibles, true);
            var outline = Enemy3D.ReadOutline(sprite, w, h);
            NPC n = Main.npc[1] = new NPC { whoAmI = 1 };
            n.SetDefaults(NPCID.EaterofWorldsHead);
            n.active = true;
            n.position = new Vector2(Px * 16, (FloorY - 20) * 16);
            foreach (Vector3 along in directions)
                foreach (Vector3 from in eyes)
                {
                    Put(n, Home + 14f, along);
                    Vector3 center = Enemy3D.GetWorldCenter(n), eye = center + from, look = Vector3.Normalize(-from);
                    Vector3 right = Vector3.Cross(look, Vector3.Up);
                    right = right.LengthSquared() < 1e-6f ? Vector3.UnitX : Vector3.Normalize(right);
                    Vector3 up = Vector3.Cross(right, look);
                    int count = Enemy3D.EaterBody(n, outline, right, eye, frame, w, h, Color.White, into);
                    string label = $"{(mandibles ? "mandibles" : "body")} along {along} from {from}";
                    Expect(count == into.Length, $"{label}: {count} vertices");
                    Expect(into.All(v => float.IsFinite(v.Position.LengthSquared()) && v.TextureCoordinate.X is >= 0f and <= 1f && v.TextureCoordinate.Y is >= 0f and <= 1f),
                        $"{label}: broken vertex");
                    // Its front is ahead: vertices lie along the direction by their row in the sprite.
                    for (int i = 0; i < Enemy3D.Bands * Enemy3D.Sides * 6; i++)
                    {
                        float ahead = Vector3.Dot(into[i].Position - center, along) * 16f, row = h / 2f - into[i].TextureCoordinate.Y * h;
                        if (MathF.Abs(ahead - row) > 0.6f) { Expect(false, $"{label}: row {row:0.0} drawn {ahead:0.0} px ahead"); break; }
                    }
                    // What is seen: rays through a grid of points, keeping only opaque texels.
                    (float wide, float tall, bool middle) = Seen(into, count, sprite, w, h, center, right, up);
                    thinnest = MathF.Min(thinnest, MathF.Min(wide, tall));
                    Expect(MathF.Min(wide, tall) > 24f, $"{label}: looks {wide:0} by {tall:0} px, a sliver");
                    Expect(middle, $"{label}: nothing drawn at the middle of the segment");
                }

            // From the side it is the sprite itself: holes and the gap between mandibles stay empty.
            Put(n, Home + 14f, Vector3.Up);
            Vector3 c = Enemy3D.GetWorldCenter(n);
            int total = Enemy3D.EaterBody(n, outline, Vector3.UnitX, c + Vector3.UnitZ * 900f, frame, w, h, Color.White, into);
            int wrong = 0;
            for (int y = 1; y < h; y += 3)
                for (int x = 1; x < w; x += 3)
                {
                    float girth = 0.92f + 0.08f * Math.Clamp((y + 0.5f - 4f) / (h - 8f), 0f, 1f);
                    bool opaque = sprite[y * w + x].A > 0;
                    if (Neighbours(sprite, w, h, x, y, opaque) != 9) continue; // not on an outline
                    // The camera looks along -Z with its right at +X, and so does the picture.
                    var p = new Vector2((x + 0.5f - w / 2f) * girth, h / 2f - y - 0.5f) / 16f;
                    float side = Vector3.Dot(into[0].Position - c, Vector3.UnitX) >= 0f ? 1f : -1f; // side 0 is the sprite's right
                    if (Hit(into, total, sprite, w, h, c, Vector3.UnitX * side, Vector3.Up, p) != opaque) wrong++;
                }
            Expect(wrong == 0, $"{(mandibles ? "mandibles" : "body")}: {wrong} points unlike the sprite from the side");
        }

        // Neighbours in a real, bent worm: the bodies overlap at every joint.
        Setup(true, true, Home + 14f);
        Summon();
        for (int t = 0; t < 700; t++) { Heal(); Tick(); }
        var plain = Enemy3D.ReadOutline(null, w, h);
        Expect(plain.Half.All(x => x == w / 2f) && plain.Row[0] == 0f && plain.Row[^1] == h, "unreadable texture: not a plain full-width body");
        Expect(Enemy3D.ReadOutline(new Color[w * h], w, h).Half.All(x => x == w / 2f), "blank texture: not a plain body");
        var solid = Enemy3D.ReadOutline(Sprite(w, h, false, false), w, h);
        float least = float.MaxValue;
        foreach (NPC n in Worm().Where(n => n.type != 13))
        {
            Vector3 a = Enemy3D.GetWorldCenter(n), b = Enemy3D.GetWorldCenter(Main.npc[(int)n.ai[1]]), way = Vector3.Normalize(b - a);
            float front = Reach(n, way, solid, frame, into, a), back = Reach(Main.npc[(int)n.ai[1]], -way, solid, frame, into, b);
            least = MathF.Min(least, front + back - Vector3.Distance(a, b));
        }
        Expect(least > 0f, $"a gap of {-least * 16f:0.0} px between two segments");
        NPC one = Worm()[3];
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        Enemy3D.EaterBody(one, solid, Vector3.UnitX, Me, frame, w, h, Color.White, into);
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Expect(bytes == 0, $"{bytes} bytes allocated per segment drawn");
        Console.WriteLine($"  drawing: never thinner than {thinnest:0} px on screen from {directions.Length * eyes.Length} views, joints overlap by {least * 16f:0.0} px or more");
    }

    private static float Reach(NPC n, Vector3 way, Enemy3D.Outline o, Rectangle frame, VertexPositionColorTexture[] into, Vector3 center)
    {
        int count = Enemy3D.EaterBody(n, o, Vector3.UnitX, Me, frame, frame.Width, frame.Height, Color.White, into);
        float most = 0f;
        for (int i = 0; i < count; i++)
            most = MathF.Max(most, Vector3.Dot(into[i].Position - center, way));
        return most;
    }

    private static int Neighbours(Color[] sprite, int w, int h, int x, int y, bool opaque)
    {
        int same = 0;
        for (int j = y - 1; j <= y + 1; j++)
            for (int i = x - 1; i <= x + 1; i++)
                if ((i >= 0 && j >= 0 && i < w && j < h && sprite[j * w + i].A > 0) == opaque) same++;
        return same;
    }

    private static (float Wide, float Tall, bool Middle) Seen(VertexPositionColorTexture[] v, int count, Color[] sprite, int w, int h,
        Vector3 center, Vector3 right, Vector3 up)
    {
        float x0 = 99f, x1 = -99f, y0 = 99f, y1 = -99f;
        for (int y = -40; y <= 40; y += 4)
            for (int x = -40; x <= 40; x += 4)
                if (Hit(v, count, sprite, w, h, center, right, up, new Vector2(x + 0.13f, y + 0.17f) / 16f))
                {
                    x0 = MathF.Min(x0, x); x1 = MathF.Max(x1, x);
                    y0 = MathF.Min(y0, y); y1 = MathF.Max(y1, y);
                }
        return (x1 - x0, y1 - y0, x0 <= 0f && x1 >= 0f && y0 <= 0f && y1 >= 0f);
    }

    // Whether anything opaque is drawn at a point of the picture (seen in parallel).
    private static bool Hit(VertexPositionColorTexture[] v, int count, Color[] sprite, int w, int h, Vector3 center, Vector3 right, Vector3 up, Vector2 p)
    {
        Vector2 On(int i) => new(Vector3.Dot(v[i].Position - center, right), Vector3.Dot(v[i].Position - center, up));
        for (int i = 0; i < count; i += 3)
        {
            Vector2 a = On(i), b = On(i + 1) - a, c = On(i + 2) - a, q = p - a;
            float area = b.X * c.Y - b.Y * c.X;
            if (MathF.Abs(area) < 1e-9f) continue;
            float s = (q.X * c.Y - q.Y * c.X) / area, t = (b.X * q.Y - b.Y * q.X) / area;
            if (s < 0f || t < 0f || s + t > 1f) continue;
            Vector2 uv = v[i].TextureCoordinate + (v[i + 1].TextureCoordinate - v[i].TextureCoordinate) * s
                + (v[i + 2].TextureCoordinate - v[i].TextureCoordinate) * t;
            int x = Math.Clamp((int)(uv.X * w), 0, w - 1), y = Math.Clamp((int)(uv.Y * h), 0, h - 1);
            if (sprite[y * w + x].A > 0) return true;
        }
        return false;
    }
}
