using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameContent.ItemDropRules;
using Terraria.ID;

namespace Terrarium3D.Tests;

// Queen Bee through the game's own code, each of her states started from the same place
// in vanilla 2D and in 3D (which state she picks next is random, so whole fights diverge).
public static class QueenBeeChecks
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private const int FloorY = 150; // MovementChecks.Flat
    private const int Px = 160;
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
        bool day = Main.dayTime, downed = NPC.downedQueenBee;
        double surface = Main.worldSurface;
        Failed.Clear();
        try
        {
            World();
            foreach (var (expert, life, enrage) in new[]
            {
                (false, 1f, 0), (true, 1f, 0), (true, 0.45f, 0), (true, 0.08f, 0), (false, 1f, 1), (true, 0.45f, 2),
            })
                Same(expert, life, enrage);
            Dodged();
            DepthEdges();
            BeesAndStingers();
            Walled();
            HiveBee();
            Contact();
            Arrival();
            Toggle();
            Leaves();
            Killed();
            Drawing();
        }
        finally
        {
            RangedChecks.Mode(false);
            Main.GameMode = mode;
            Main.dayTime = day;
            Main.worldSurface = surface;
            NPC.downedBoss3 = false;
            NPC.downedQueenBee = downed;
            if (player != null) player.dead = false;
            Empty();
            Enemy3D.Reset();
            World3D.Reset();
        }
        Checks.Assert(Failed.Count == 0, $"{Failed.Count} broken:\n  " + string.Join("\n  ", Failed));
    }

    private static void Expect(bool ok, string what)
    {
        if (!ok) Failed.Add(what);
    }

    private static void World()
    {
        RangedChecks.Setup();
        player = Main.player[0];
        if (hit == null)
        {
            var global = new Enemy3DGlobalNPC();
            hit = new Hook(typeof(Main).Assembly.GetType("Terraria.ModLoader.NPCLoader").GetMethod("CanHitPlayer", Any),
                new CanHit((CanHitOrig orig, NPC npc, Player target, ref int slot)
                    => global.CanHitPlayer(npc, target, ref slot) && orig(npc, target, ref slot)));
            // Boss messages go to a chat window that needs fonts.
            names = new Hook(typeof(Lang).GetMethod("GetNPCNameValue", new[] { typeof(int) }),
                new Func<Func<int, string>, int, string>((_, _) => ""));
            chat = new Hook(typeof(Main).GetMethod("NewText", new[] { typeof(string), typeof(byte), typeof(byte), typeof(byte) }),
                new Action<Action<string, byte, byte, byte>, string, byte, byte, byte>((_, _, _, _, _) => { }));
        }
        Main.BestiaryTracker ??= new Terraria.GameContent.Bestiary.BestiaryUnlocksTracker();
        foreach (int type in new[] { (int)NPCID.QueenBee, NPCID.Bee, NPCID.BeeSmall })
            ContentSamples.NpcBestiaryCreditIdsByNpcNetIds[type] = "QueenBee";
        if (Main.ItemDropSolver == null)
        {
            var drops = new ItemDropDatabase();
            drops.Populate();
            Main.ItemDropsDB = drops;
            Main.ItemDropSolver = new ItemDropResolver(drops);
        }
        var xs = new List<int>(); var ys = new List<int>(); var zs = new List<int>();
        for (int x = Px - 50; x <= Px + 50; x++)
            for (int y = FloorY - 45; y < FloorY; y++)
                for (int z = 0; z < World3D.Depth; z++)
                {
                    xs.Add(x); ys.Add(y); zs.Add(z);
                }
        World3D.ImportOverrides(xs.ToArray(), ys.ToArray(), zs.ToArray(), new ushort[xs.Count]);
    }

    private static void Empty()
    {
        foreach (NPC n in Main.npc) n.active = false;
        foreach (Projectile p in Main.projectile) p.active = false;
        foreach (Item i in Main.item) i.active = false;
    }

    // An empty arena; enrage 1 is outside the jungle, 2 also above the surface.
    private static void Fresh(bool in3D, float playerZ, bool expert = false, int enrage = 0, int x = Px)
    {
        Empty();
        Enemy3D.Reset();
        Main.rand = new Terraria.Utilities.UnifiedRandom(5);
        Main.GameMode = expert ? GameModeID.Expert : GameModeID.Normal;
        Main.worldSurface = enrage == 2 ? 200 : 60;
        player.ZoneJungle = enrage == 0;
        player.dead = false;
        threeD = in3D;
        RangedChecks.Mode(in3D);
        Stand(new Vector3(x + 0.5f, -FloorY, in3D ? playerZ : Home));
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

    // `offset` in tiles from the player's center to hers.
    private static NPC Spawn(int type, Vector3 offset, float state = 0f)
    {
        var sample = new NPC();
        sample.SetDefaults(type);
        Vector3 at = Me + offset;
        int i = (int)typeof(Enemy3D).GetMethod("SpawnStamped", Any).Invoke(null, new object[]
            { type, new Vector2(at.X * 16f, -at.Y * 16f + sample.height / 2f), at.Z });
        Checks.Assert(i >= 0, $"fixture: could not spawn NPC {type}");
        Main.npc[i].ai[0] = state;
        return Main.npc[i];
    }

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
        for (int i = 0; i < Main.maxProjectiles; i++)
            if (Main.projectile[i].active)
                Main.projectile[i].Update(i);
    }

    private static int Touch()
    {
        Body.SyncToTerraria(player);
        Heal();
        typeof(Player).GetMethod("Update_NPCCollision", Any).Invoke(player, null);
        return Life - player.statLife;
    }

    private static Vector3 At(NPC n) => new(n.Center.X / 16f, -n.Center.Y / 16f, threeD ? Enemy3D.GetZ(n) : Home);
    private static Vector3 Me => Body.Position + Vector3.Up * (Player.defaultHeight / 32f);
    private static float Level(Vector3 v) => MathF.Sqrt(v.X * v.X + v.Z * v.Z);
    private static bool IsCharge(NPC n) => n.ai[0] == 0f && n.ai[1] % 2f == 1f && n.ai[2] == 0f;
    private static Vector3 Bearing(float degrees) => new(MathF.Cos(MathHelper.ToRadians(degrees)), 0f, MathF.Sin(MathHelper.ToRadians(degrees)));

    // ---- each state against vanilla ----

    private sealed class Round
    {
        public int Charges, Ticks, Longest, Brake, Defense, Damage, MaxLife;
        public float Speed, Aim = 1f, Closest = float.MaxValue, Bend = 1f;
        public bool Ended;

        public override string ToString()
            => $"{Charges} charges at {Speed:0.0} px/tick, longest {Longest}, brake {Brake}, round {Ticks} ticks, "
             + $"closest {Closest:0.0}, defense {Defense}, damage {Damage}, life {MaxLife}";
    }

    private static Round Charges(bool in3D, bool expert, float life, int enrage, float degrees, float playerZ)
    {
        Fresh(in3D, playerZ, expert, enrage);
        NPC bee = Spawn(NPCID.QueenBee, Bearing(degrees) * 25f + Vector3.Up * 8f);
        bee.life = (int)(bee.lifeMax * life);
        return Follow(bee, 3000);
    }

    // Line-ups and charges until she picks another attack.
    private static Round Follow(NPC bee, int limit)
    {
        var r = new Round { MaxLife = bee.lifeMax };
        int since = 0, braking = 0;
        bool was = IsCharge(bee);
        Vector3 along = Vector3.Zero;
        for (; r.Ticks < limit; r.Ticks++)
        {
            Vector3 before = At(bee), aim = Vector3.Normalize(Me - before);
            Heal();
            Tick();
            r.Defense = bee.defense;
            r.Damage = bee.damage;
            Vector3 moved = At(bee) - before;
            if (threeD) Expect(At(bee).Z > 1f && At(bee).Z < World3D.Depth - 1f, "she left the world's depth");
            bool now = IsCharge(bee);
            if (now && !was)
            {
                r.Charges++;
                since = 0;
                r.Speed = MathF.Max(r.Speed, moved.Length() * 16f);
                along = Vector3.Normalize(moved);
                r.Aim = MathF.Min(r.Aim, Vector3.Dot(along, aim));
            }
            else if (now)
                r.Bend = MathF.Min(r.Bend, Vector3.Dot(along, Vector3.Normalize(moved)));
            if (now) { r.Longest = Math.Max(r.Longest, ++since); r.Closest = MathF.Min(r.Closest, Vector3.Distance(At(bee), Me)); }
            was = now;
            braking = bee.ai[2] == 1f && bee.ai[0] == 0f ? braking + 1 : 0;
            r.Brake = Math.Max(r.Brake, braking);
            if (bee.ai[0] != 0f) { r.Ended = true; break; }
        }
        return r;
    }

    private sealed class Hover
    {
        public int Ticks, Count, First = -1, Gap, Damage;
        public float Speed, Height, Low = float.MaxValue, High, FromHer, Toward = 1f; // Height is the mean: she swings

        public override string ToString()
            => $"{Count} (first {First}, every {Gap}) at {Speed:0.0} px/tick, damage {Damage}, {Ticks} ticks, height {Height:0.0} ({Low:0.0} to {High:0.0}), "
             + $"born within {FromHer:0.0} tiles, toward {Toward:0.00}";
    }

    // State 1 (bees) or 3 (stingers) until she picks another attack.
    private static Hover Attack(bool in3D, int state, bool expert, float life, int enrage, float degrees)
    {
        Fresh(in3D, Home + 14f, expert, enrage);
        NPC bee = Spawn(NPCID.QueenBee, Bearing(degrees) * 10f + Vector3.Up * (state == 1 ? 12f : 18f), state);
        bee.life = (int)(bee.lifeMax * life);
        var h = new Hover();
        int last = 0;
        for (; h.Ticks < 2000 && bee.ai[0] == state; h.Ticks++)
        {
            Heal();
            Tick();
            float up = At(bee).Y - Me.Y;
            h.Height += (up - h.Height) / (h.Ticks + 1);
            h.Low = MathF.Min(h.Low, up);
            h.High = MathF.Max(h.High, up);
            int before = h.Count;
            Vector3 at = default, v = default;
            if (state == 1)
                foreach (NPC n in Main.npc)
                {
                    if (!n.active || n.type is not (NPCID.Bee or NPCID.BeeSmall)) continue;
                    h.Count++;
                    at = At(n);
                    Vector3 vel = in3D ? Velocity(n) : new Vector3(n.velocity.X, -n.velocity.Y, 0f);
                    v = vel;
                    n.active = false;
                }
            else
                foreach (Projectile p in Main.projectile)
                {
                    if (!p.active || p.type != ProjectileID.QueenBeeStinger) continue;
                    h.Count++;
                    h.Damage = p.damage;
                    float vz = in3D ? Projectile3D.GetVz(p) : 0f;
                    v = new Vector3(p.velocity.X, -p.velocity.Y, vz);
                    at = new Vector3(p.Center.X / 16f, -p.Center.Y / 16f, in3D ? Projectile3D.GetZ(p) : Home);
                    p.active = false;
                }
            if (h.Count == before) continue;
            if (h.First < 0) h.First = h.Ticks; else h.Gap = Math.Max(h.Gap, h.Ticks - last);
            last = h.Ticks;
            h.Speed = MathF.Max(h.Speed, v.Length());
            h.FromHer = MathF.Max(h.FromHer, Vector3.Distance(at, At(bee)));
            Vector3 to = Me - at;
            if (Level(to) > 6f) h.Toward = MathF.Min(h.Toward, (v.X * to.X + v.Z * to.Z) / (Level(v) * Level(to)));
        }
        return h;
    }

    // Vanilla never damps her up and down while she shoots, so a thousandth of a pixel at the
    // start changes the whole swing: mean, lowest and highest over many starts.
    private static Vector3 Swing(bool in3D, bool expert, float life, int enrage)
    {
        float sum = 0f, low = float.MaxValue, high = 0f;
        int ticks = 0;
        for (float px = 0.13f; ticks < 8000; px += 0.97f)
        {
            Fresh(in3D, Home + 14f, expert, enrage);
            NPC bee = Spawn(NPCID.QueenBee, Bearing(in3D ? 45f : 0f) * 10f + Vector3.Up * 18f, 3f);
            bee.life = (int)(bee.lifeMax * life);
            bee.position.Y += px;
            if (in3D) Enemy3D.Resume(); // takes the height from the NPC
            for (int t = 0; t < 2000 && bee.ai[0] == 3f; t++, ticks++)
            {
                Heal();
                Tick();
                float up = At(bee).Y - Me.Y;
                sum += up;
                low = MathF.Min(low, up);
                high = MathF.Max(high, up);
            }
        }
        return new Vector3(sum / ticks, low, high);
    }

    // Depth included, px per tick, Y up.
    private static Vector3 Velocity(NPC n)
    {
        object s = ((Array)typeof(Enemy3D).GetField("States", Any).GetValue(null)).GetValue(n.whoAmI);
        return (Vector3)s.GetType().GetField("Vel").GetValue(s) * (16f / 60f);
    }

    private static void Same(bool expert, float life, int enrage)
    {
        string label = $"{(expert ? "Expert" : "Normal")} {life:P0} enrage {enrage}";
        void Near(string what, float vanilla, float ours, float slack)
            => Expect(MathF.Abs(vanilla - ours) <= slack, $"{label} {what}: 3D {ours:0.##}, vanilla {vanilla:0.##}");
        Round flat = Charges(false, expert, life, enrage, 0f, Home);
        Console.WriteLine($"  {label}\n    charge 2D      {flat}");
        foreach (float degrees in new[] { 0f, 90f, 45f, 200f })
        {
            allocated = 0;
            Round deep = Charges(true, expert, life, enrage, degrees, Home);
            Console.WriteLine($"    charge 3D {degrees,3:0}° {deep}");
            string at = $"charge {degrees:0}° ";
            Near(at + "count", flat.Charges, deep.Charges, 0);
            Near(at + "speed", flat.Speed, deep.Speed, 0.1f);
            Near(at + "round ticks", flat.Ticks, deep.Ticks, 6);
            Near(at + "longest", flat.Longest, deep.Longest, 3);
            Near(at + "brake", flat.Brake, deep.Brake, 1);
            Near(at + "defense", flat.Defense, deep.Defense, 0);
            Near(at + "damage", flat.Damage, deep.Damage, 0);
            Near(at + "life", flat.MaxLife, deep.MaxLife, 0);
            Expect(deep.Aim > 0.999f && deep.Bend > 0.999f && deep.Closest < 1.5f,
                $"{label} {at}: aim {deep.Aim:0.000}, bend {deep.Bend:0.000}, closest {deep.Closest:0.0}");
            Expect(allocated / Math.Max(1, deep.Ticks) < 64, $"{label}: {allocated / Math.Max(1, deep.Ticks)} bytes per tick");
        }
        foreach (int state in new[] { 1, 3 })
        {
            string what = state == 1 ? "bees" : "stingers";
            Hover f = Attack(false, state, expert, life, enrage, 0f);
            Console.WriteLine($"    {what} 2D      {f}");
            foreach (float degrees in new[] { 90f, 45f })
            {
                Hover d = Attack(true, state, expert, life, enrage, degrees);
                Console.WriteLine($"    {what} 3D {degrees,2:0}° {d}");
                Near(what + " count", f.Count, d.Count, 1);
                Near(what + " first", f.First, d.First, 2);
                Near(what + " interval", f.Gap, d.Gap, state == 1 ? 1 : f.Gap); // stingers wait until she is above
                Near(what + " ticks", f.Ticks, d.Ticks, 2);
                Near(what + " speed", f.Speed, d.Speed, 0.15f);
                Near(what + " damage", f.Damage, d.Damage, 0);
                if (state == 1) Near(what + " height", f.Height, d.Height, 0.5f);
                Expect(d.Count > 0 && d.FromHer < 5f, $"{label} {what}: {d.Count}, born {d.FromHer:0.0} tiles from her");
                Expect(d.Toward > 0.99f, $"{label} {what}: not toward the player in X/Z ({d.Toward:0.00})");
            }
        }
        Vector3 swing = Swing(false, expert, life, enrage), deepSwing = Swing(true, expert, life, enrage);
        Console.WriteLine($"    shooting height, mean/lowest/highest: 2D {swing.X:0.0}/{swing.Y:0.0}/{swing.Z:0.0}, 3D {deepSwing.X:0.0}/{deepSwing.Y:0.0}/{deepSwing.Z:0.0}");
        Near("mean shooting height", swing.X, deepSwing.X, 1f);
        Near("lowest shooting height", swing.Y, deepSwing.Y, 2.5f);
        Near("highest shooting height", swing.Z, deepSwing.Z, 2.5f);
        // State 2 (gets above the player) and 4 (comes back from too far).
        var ticks = new int[2, 2];
        foreach (bool in3D in new[] { false, true })
        {
            Fresh(in3D, Home, expert, enrage);
            NPC bee = Spawn(NPCID.QueenBee, Bearing(in3D ? 60f : 0f) * 40f, 2f);
            while (bee.ai[0] == 2f && ticks[in3D ? 1 : 0, 0] < 1500) { Heal(); Tick(); ticks[in3D ? 1 : 0, 0]++; }
            Expect(bee.ai[0] == 1f, $"{label}: state 2 went to {bee.ai[0]}");
            Fresh(in3D, Home, expert, enrage);
            bee = Spawn(NPCID.QueenBee, new Vector3(195f, 5f, in3D ? 30f : 0f), 2f);
            Heal(); Tick(); Tick();
            Expect(bee.ai[0] == 4f, $"{label}: too far but in state {bee.ai[0]}");
            while (bee.ai[0] == 4f && ticks[in3D ? 1 : 0, 1] < 1500) { Heal(); Tick(); ticks[in3D ? 1 : 0, 1]++; }
        }
        Near("rise ticks", ticks[0, 0], ticks[1, 0], 5);
        Near("return ticks", ticks[0, 1], ticks[1, 1], 8);
    }

    // ---- what only 3D has ----

    // Sidestepping a charge: it stays straight and still ends.
    private static void Dodged()
    {
        Fresh(true, Home);
        NPC bee = Spawn(NPCID.QueenBee, Bearing(0f) * 25f + Vector3.Up * 2f);
        for (int t = 0; t < 300 && !IsCharge(bee); t++) Tick();
        Expect(IsCharge(bee), "dodge: never charged");
        Tick();
        Vector3 was = At(bee);
        Tick();
        Vector3 along = Vector3.Normalize(At(bee) - was);
        Stand(Body.Position + new Vector3(0f, 0f, 6f));
        int ticks = 0;
        float bend = 1f, closest = float.MaxValue;
        for (; ticks < 300 && IsCharge(bee); ticks++)
        {
            was = At(bee);
            Heal();
            Tick();
            if (IsCharge(bee)) bend = MathF.Min(bend, Vector3.Dot(along, Vector3.Normalize(At(bee) - was)));
            closest = MathF.Min(closest, Vector3.Distance(At(bee), Me));
        }
        Expect(ticks < 120 && bend > 0.999f && closest > 5f, $"dodge: {ticks} ticks, bend {bend:0.000}, closest {closest:0.0}");
        Console.WriteLine($"  dodged: over after {ticks} ticks, closest {closest:0.0} tiles, straight {bend:0.000}");
    }

    // The player at the world's first and last layers, attacked from in front, from beside
    // and at a slant: no charge hangs there.
    private static void DepthEdges()
    {
        int longest = 0, slowest = 0;
        Round vanilla = Charges(false, false, 1f, 0, 0f, Home);
        foreach (float z in new[] { 2f, World3D.Depth - 2f })
            foreach (float degrees in new[] { 0f, 30f, 60f, 85f, 90f })
            {
                Round r = Charges(true, false, 1f, 0, z < Home ? degrees : -degrees, z);
                longest = Math.Max(longest, r.Longest);
                slowest = Math.Max(slowest, r.Ticks);
                Expect(r.Ended && r.Charges == vanilla.Charges && r.Ticks < vanilla.Ticks * 2 && r.Closest < 3f,
                    $"player at depth {z}, from {degrees}°: ended {r.Ended}, {r}");
            }
        Console.WriteLine($"  depth edges: longest charge {longest} ticks (vanilla {vanilla.Longest}), longest round {slowest} (vanilla {vanilla.Ticks})");
        // Backing off with the edge behind her she still gets her distance, along X.
        Fresh(true, 8f);
        NPC bee = Spawn(NPCID.QueenBee, new Vector3(0.5f, 40f, -4f));
        for (int t = 0; t < 150 && bee.ai[1] == 0f; t++) { Heal(); Tick(); }
        float away = Level(At(bee) - Me);
        Expect(away > 12f, $"edge line-up: only {away:0.0} tiles from the player");
        Console.WriteLine($"  edge line-up: {away:0.0} tiles away");
    }

    private static int WaitForHurt(int ticks)
    {
        for (int t = 0; t < ticks; t++)
        {
            Heal();
            Tick();
            int hurt = Life - player.statLife;
            if (hurt == 0) hurt = Touch();
            if (hurt > 0) return hurt;
        }
        return 0;
    }

    // Released and shot from another depth, they reach the player and hurt.
    private static void BeesAndStingers()
    {
        foreach (int state in new[] { 1, 3 })
        {
            var hurt = new int[2];
            foreach (bool in3D in new[] { false, true })
            {
                Fresh(in3D, Home + 14f);
                NPC bee = Spawn(NPCID.QueenBee, Bearing(in3D ? 90f : 0f) * -10f + Vector3.Up * (state == 1 ? 12f : 18f), state);
                bool made = false;
                // Aim is loose: let her shoot until something hits, but not hurt anyone herself.
                for (int t = 0; t < 600 && hurt[in3D ? 1 : 0] == 0; t++)
                {
                    Heal();
                    Tick();
                    made |= state == 1 ? Main.npc.Any(n => n.active && n.type is NPCID.Bee or NPCID.BeeSmall)
                        : Main.projectile.Any(p => p.active && p.type == ProjectileID.QueenBeeStinger);
                    if (made && state == 1) bee.active = false;
                    if (bee.ai[0] != state) break;
                    hurt[in3D ? 1 : 0] = state == 1 && made ? WaitForHurt(600) : Life - player.statLife;
                }
                Expect(made, $"{(in3D ? "3D" : "2D")} state {state} made nothing");
            }
            string what = state == 1 ? "bee" : "stinger";
            Expect(hurt[0] > 0 && hurt[1] > 0, $"{what} hurt: 3D {hurt[1]}, vanilla {hurt[0]}");
            Console.WriteLine($"  {what} hurts {hurt[0]} in 2D, {hurt[1]} from another depth");
        }
    }

    // A wall across the depth: she neither releases nor shoots through it, and it stops a bee.
    private static void Walled()
    {
        const int gap = 8;
        int wall = (int)Home + gap;
        for (int x = Px - 50; x <= Px + 50; x++)
            for (int y = FloorY - 45; y < FloorY; y++)
                World3D.PlaceBlock(x, y, wall, TileID.Stone);
        foreach (int state in new[] { 1, 3 })
        {
            Fresh(true, Home + 14f);
            NPC bee = Spawn(NPCID.QueenBee, new Vector3(0f, 12f, -20f), state);
            int through = 0;
            for (int t = 0; t < 300; t++)
            {
                Heal();
                Tick();
                if (At(bee).Z > wall - 1f) break;
                through += Main.npc.Count(n => n.active && n.type is NPCID.Bee or NPCID.BeeSmall)
                    + Main.projectile.Count(p => p.active && p.type == ProjectileID.QueenBeeStinger);
            }
            Expect(through == 0, $"state {state}: attacked through a wall across the depth");
        }
        Fresh(true, Home + 14f);
        NPC small = Spawn(NPCID.Bee, new Vector3(0f, 1f, -12f));
        Expect(WaitForHurt(400) == 0 && At(small).Z < wall + 0.5f, "a bee went through a wall across the depth");
        World();
    }

    // A bee with no queen about, from a broken hive.
    private static void HiveBee()
    {
        foreach (int type in new[] { NPCID.Bee, NPCID.BeeSmall })
        {
            Fresh(true, Home + 14f);
            NPC bee = Spawn(type, new Vector3(6f, 3f, -14f));
            float start = At(bee).Z;
            Tick();
            Expect(new Enemy3DGlobalNPC().PreAI(bee), $"hive bee {type} is not on vanilla's AI");
            int hurt = WaitForHurt(900);
            Expect(hurt > 0 && At(bee).Z - start > 10f, $"hive bee {type}: hurt {hurt}, came {At(bee).Z - start:0.0} layers");
            Console.WriteLine($"  hive bee {type}: came {At(bee).Z - start:0.0} layers and hurt {hurt}");
        }
    }

    private static void Contact()
    {
        foreach (int type in new[] { NPCID.QueenBee, NPCID.Bee })
        {
            Fresh(true, Home + 14f);
            NPC bee = Spawn(type, Vector3.Zero);
            int same = Touch();
            Expect(same >= bee.damage * 0.8f && same <= bee.damage * 1.2f, $"NPC {type} contact: {same} damage, vanilla about {bee.damage}");
            float reach = bee.width / 32f + Player3D.HalfWidth;
            Vector3 feet = Body.Position;
            Stand(feet + new Vector3(0f, 0f, reach + 0.2f));
            Expect(Touch() == 0, $"NPC {type} hurts from {reach + 0.2f:0.0} tiles in depth");
            Stand(feet - new Vector3(0f, 0f, reach - 0.2f));
            Expect(Touch() > 0, $"NPC {type} does not hurt from {reach - 0.2f:0.0} tiles in depth");
        }
    }

    // As NPC.SpawnOnPlayer brings her: beside the screen, and the game stays in 3D.
    private static void Arrival()
    {
        float widest = 0f;
        for (int n = 0; n < 6; n++)
        {
            Fresh(true, Home + 5f);
            Main.rand = new Terraria.Utilities.UnifiedRandom(n);
            NPC.SpawnBoss((Px + 70) * 16, (FloorY - 10) * 16, NPCID.QueenBee, 0);
            NPC bee = Main.npc.First(b => b.active && b.type == NPCID.QueenBee);
            Expect(Enemy3D.IsBossSupportedIn3D(bee), "3D does not support her");
            for (int t = 0; t < 3; t++) Tick();
            widest = MathF.Max(widest, MathF.Abs(At(bee).Z - Body.Position.Z));
            Round r = Follow(bee, 3000);
            Expect(r.Ended && r.Closest < 1.5f, $"arrival {n}: {r}");
        }
        Expect(widest > 10f, $"she always arrives at the player's depth ({widest:0.0})");
        Console.WriteLine($"  arrival: up to {widest:0.0} layers off the player's");
    }

    // 3D off and on again in the middle of a charge along depth.
    private static void Toggle()
    {
        Fresh(true, Home + 14f);
        NPC bee = Spawn(NPCID.QueenBee, new Vector3(1f, 2f, -25f));
        for (int t = 0; t < 300 && !IsCharge(bee); t++) { Heal(); Tick(); }
        for (int t = 0; t < 5; t++) { Heal(); Tick(); }
        Expect(IsCharge(bee), "toggle: no charge to interrupt");
        int life = bee.life -= 100;
        float count = bee.ai[1], speed = Level(Velocity(bee)), z = Enemy3D.GetZ(bee);
        threeD = false;
        RangedChecks.Mode(false);
        Heal();
        Tick();
        Expect(MathF.Abs(MathF.Abs(bee.velocity.X) - speed) < 0.2f && bee.ai[1] == count && bee.life == life,
            $"to 2D: speed {bee.velocity.X:0.0}, was {speed:0.0}; charge {bee.ai[1]}, was {count}");
        Round flat = Follow(bee, 2000);
        Expect(flat.Ended, $"to 2D: hung in {bee.ai[0]}/{bee.ai[1]}/{bee.ai[2]}");

        // And back, from a 2D charge.
        bee.ai[0] = bee.ai[1] = bee.ai[2] = 0f;
        for (int t = 0; t < 600 && !IsCharge(bee); t++) { Heal(); Tick(); }
        for (int t = 0; t < 5; t++) { Heal(); Tick(); }
        Expect(IsCharge(bee), "toggle: no 2D charge to interrupt");
        count = bee.ai[1];
        Vector2 at = bee.Center;
        speed = bee.velocity.X;
        threeD = true;
        RangedChecks.Mode(true);
        Enemy3D.Resume();
        Heal();
        Tick();
        Expect(Vector2.Distance(at, bee.Center) < 30f && MathF.Abs(Enemy3D.GetZ(bee) - z) < 1f && bee.ai[1] == count
            && MathF.Abs(Velocity(bee).X - speed) < 0.2f,
            $"to 3D: moved {Vector2.Distance(at, bee.Center):0} px, depth {Enemy3D.GetZ(bee):0.0} was {z:0.0}, speed {Velocity(bee).X:0.0} was {speed:0.0}");
        Round deep = Follow(bee, 2000);
        Expect(deep.Ended && deep.Closest < 25f, $"to 3D: hung in {bee.ai[0]}/{bee.ai[1]}/{bee.ai[2]}");
        Console.WriteLine($"  toggled in a charge: 2D goes on for {flat.Ticks} ticks, 3D for {deep.Ticks}");

        // Switched on for the first time in the middle of a 2D fight.
        Fresh(false, Home);
        bee = Spawn(NPCID.QueenBee, new Vector3(20f, 2f, 0f));
        Enemy3D.Reset();
        for (int t = 0; t < 300 && !IsCharge(bee); t++) { Heal(); Tick(); }
        threeD = true;
        RangedChecks.Mode(true);
        Enemy3D.Resume();
        Expect(Follow(bee, 2000).Ended, "first switch to 3D: she hung");
    }

    private static void Leaves()
    {
        var gone = new int[2];
        foreach (bool in3D in new[] { false, true })
        {
            Fresh(in3D, Home + 14f);
            NPC bee = Spawn(NPCID.QueenBee, new Vector3(in3D ? 0f : 1f, 10f, in3D ? -10f : 0f));
            for (int t = 0; t < 5; t++) { Heal(); Tick(); }
            player.dead = true;
            int i = in3D ? 1 : 0;
            gone[i] = -1;
            for (int t = 0; t < 1200 && gone[i] < 0; t++)
            {
                Tick();
                if (t == 1) Expect(bee.ai[0] == 5f, $"player dead, state {bee.ai[0]}");
                if (!bee.active) gone[i] = t;
            }
            player.dead = false;
        }
        Expect(gone[0] > 0 && Math.Abs(gone[0] - gone[1]) <= 15, $"player dead: gone at tick {gone[1]}, vanilla {gone[0]}");
        Expect(!NPC.downedQueenBee, "leaving counted as a kill");
        Console.WriteLine($"  player dead: gone at {gone[0]}/{gone[1]}");
    }

    // Swings, shoots or casts at her along depth until she loses life.
    private static int Use(NPC bee, int weapon)
    {
        var item = new Item();
        item.SetDefaults(weapon);
        player.inventory[player.selectedItem] = item;
        player.inventory[54].SetDefaults(ItemID.WoodenArrow);
        player.inventory[54].stack = 999;
        player.statMana = player.statManaMax2 = 200;
        Melee3D.Reset();
        RangedMagic3D.Reset();
        Vector3 at = Enemy3D.GetWorldCenter(bee);
        Stand(new Vector3(at.X, at.Y - 1.5f, at.Z + bee.width / 32f + (weapon == ItemID.NightsEdge ? 1.2f : 7f)));
        Vector3 eye = Body.Position + Vector3.Up * 1.5f, aim = Vector3.Normalize(at - eye);
        int life = bee.life;
        if (!Melee3D.TryAttack(player, Body, eye, aim, out _))
            WeaponShots.Use(player, Body, eye, aim);
        for (int t = 0; t < 90 && bee.active && bee.life == life; t++)
        {
            Headless.CoolImmunity();
            Melee3D.Update(1f / 60f, player, Body);
            WeaponShots.Tick(player, Body);
        }
        return life - Math.Max(0, bee.life);
    }

    private static void Killed()
    {
        NPC.downedQueenBee = false;
        Fresh(true, Home + 14f);
        NPC bee = Spawn(NPCID.QueenBee, new Vector3(0f, 12f, -10f));
        for (int t = 0; t < 10; t++) { Heal(); Tick(); }
        foreach (int weapon in new[] { (int)ItemID.NightsEdge, ItemID.WoodenBow, ItemID.WandofSparking })
            Expect(Use(bee, weapon) > 0, $"weapon {weapon} never hurt her");
        bee.life = 1;
        Expect(!NPC.downedQueenBee, "downed before the kill");
        Use(bee, ItemID.NightsEdge);
        Tick();
        int[] loot = Main.item.Take(Main.maxItems).Where(i => i.active).Select(i => i.type).ToArray();
        Expect(!bee.active && NPC.downedQueenBee, $"kill: active {bee.active}, downed {NPC.downedQueenBee}");
        Expect(loot.Contains(ItemID.BeeWax), "she dropped no Bee Wax: " + string.Join(", ", loot));
        NPC.downedQueenBee = false;
    }

    // The quad from cameras all around and above: always whole, and facing as she flies.
    private static void Drawing()
    {
        var quad = new VertexPositionColorTexture[12];
        var frame = new Rectangle(0, 0, 120, 100);
        foreach (float flight in new[] { 0f, 90f, 215f })
        {
            Fresh(true, Home);
            NPC bee = Spawn(NPCID.QueenBee, -Bearing(flight) * 25f + Vector3.Up);
            for (int t = 0; t < 300 && !IsCharge(bee); t++) { Heal(); Tick(); }
            Heal();
            Tick();
            Expect(bee.localAI[0] == 1f, "no charge frames in a charge");
            bee.frame.Y = 1100;
            bee.VanillaFindFrame(100, false, bee.type);
            Expect(bee.frame.Y < 400, $"charge frame {bee.frame.Y / 100}, vanilla 0 to 3");
            Vector3 goes = Vector3.Normalize(Velocity(bee)), center = default;
            foreach (float height in new[] { 0f, 10f, -25f, 60f })
                for (int around = 5; around < 360; around += 30)
                {
                    Vector3 middle = Enemy3D.GetWorldBottom(bee) + Vector3.Up * (frame.Height / 32f);
                    Vector3 eye = middle + Bearing(around) * 6f + Vector3.Up * height;
                    Vector3 right = Renderer3D.BillboardRight(Vector3.Normalize(middle - eye));
                    Enemy3D.HiveQuad(bee, right, eye, frame, 120, 1200, Color.White, quad);
                    center = (quad[0].Position + quad[2].Position) / 2f;
                    Vector3 across = quad[1].Position - quad[0].Position, up = quad[2].Position - quad[1].Position;
                    Vector3 face = Vector3.Normalize(Vector3.Cross(across, up));
                    float seen = MathF.Abs(Vector3.Dot(face, Vector3.Normalize(eye - middle)));
                    Expect(seen > 0.99f && MathF.Abs(across.Length() - 7.5f) < 0.01f && MathF.Abs(up.Length() - 6.25f) < 0.01f
                        && Vector3.Distance(center, middle) < 0.01f,
                        $"flight {flight}, camera {around}/{height}: seen {seen:0.00}, {across.Length():0.0} x {up.Length():0.0} tiles");
                    float side = Vector3.Dot(goes, right);
                    if (MathF.Abs(side) > 0.15f) // the texture's left edge is her head
                        Expect(quad[0].TextureCoordinate.X > quad[1].TextureCoordinate.X == side > 0f,
                            $"flight {flight}, camera {around}/{height}: looks the wrong way");
                }
            // Straight at the camera there is no side: she keeps the one she had.
            Vector3 rightOf = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, goes));
            var kept = new HashSet<bool>();
            for (int n = -5; n <= 5; n++)
            {
                Vector3 right = Vector3.Normalize(rightOf + goes * (n * 0.01f));
                Enemy3D.HiveQuad(bee, right, Me, frame, 120, 1200, Color.White, quad);
                kept.Add(quad[0].TextureCoordinate.X > quad[1].TextureCoordinate.X);
            }
            Expect(kept.Count == 1, "she flickers between sides flying at the camera");
        }
        // Hovering she looks at the player, from any side, with vanilla's hover frames.
        Fresh(true, Home);
        NPC queen = Spawn(NPCID.QueenBee, new Vector3(0f, 12f, 10f), 1f);
        for (int t = 0; t < 10; t++) { Heal(); Tick(); }
        queen.VanillaFindFrame(100, false, queen.type);
        Expect(queen.localAI[0] == 0f && queen.frame.Y >= 400, $"hover frame {queen.frame.Y / 100}, vanilla 4 to 11");
        Enemy3D.HiveQuad(queen, Vector3.UnitZ, Vector3.Zero, frame, 120, 1200, Color.White, quad);
        Expect(quad[0].TextureCoordinate.X < quad[1].TextureCoordinate.X, "hovering she looks away from the player");
        // A bee flying along depth tilts to the side it goes on screen.
        NPC bug = Main.npc[0].active && Main.npc[0].type == NPCID.Bee ? Main.npc[0] : Spawn(NPCID.Bee, new Vector3(0f, 2f, -20f));
        for (int t = 0; t < 180; t++) { Heal(); Tick(); if (Velocity(bug).Z > 2f) break; }
        Enemy3D.HiveQuad(bug, Vector3.UnitZ, Enemy3D.GetWorldCenter(bug) - Vector3.UnitX * 5f, frame, 120, 1200, Color.White, quad);
        Expect(quad[1].Position.Y < quad[0].Position.Y && quad[0].TextureCoordinate.X > quad[1].TextureCoordinate.X,
            $"a bee does not tilt and look the way it flies in depth ({Velocity(bug)})");
    }
}
