using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.GameContent.ItemDropRules;
using Terraria.ID;

namespace Terrarium3D.Tests;

// An empty arena where a boss fights a player who stands still, through the game's own code:
// the same start in vanilla 2D and in 3D, from any side.
public static class BossArena
{
    public const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    public const int FloorY = 150; // MovementChecks.Flat
    public const int Px = 160;
    public const int Life = 100000;

    public static Player player;
    public static bool ThreeD;
    public static long Allocated, AllocatingTicks;
    public static readonly List<string> Failed = new();
    public static float Home => World3D.HomeZ + 0.5f;
    public static Player3D Body => TerrariumSystem.Player;
    public static Vector3 Me => Body.Position + Vector3.Up * (Player.defaultHeight / 32f);

    private static Hook hit, chat, names;
    private delegate bool CanHitOrig(NPC npc, Player target, ref int slot);
    private delegate bool CanHit(CanHitOrig orig, NPC npc, Player target, ref int slot);

    public static void Run(params Action[] checks)
    {
        SyntheticWorld.Build();
        int mode = Main.GameMode, spread = Main.DefaultDamageVariationPercent;
        bool day = Main.dayTime, hard = Main.hardMode;
        double surface = Main.worldSurface;
        Failed.Clear();
        try
        {
            World();
            Main.DefaultDamageVariationPercent = 0; // contact damage is compared, not the dice on it
            foreach (Action check in checks)
                check();
        }
        finally
        {
            RangedChecks.Mode(false);
            Main.GameMode = mode;
            Main.DefaultDamageVariationPercent = spread;
            Main.dayTime = day;
            Main.hardMode = hard;
            Main.worldSurface = surface;
            if (player != null) player.dead = false;
            Empty();
            Enemy3D.Reset();
            World3D.Reset();
        }
        Checks.Assert(Failed.Count == 0, $"{Failed.Count} broken:\n  " + string.Join("\n  ", Failed.Distinct().Take(40)));
    }

    public static void Expect(bool ok, string what)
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
        for (int type = 1; type < NPCID.Count; type++)
            ContentSamples.NpcBestiaryCreditIdsByNpcNetIds.TryAdd(type, "NPC" + type);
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

    public static void Empty()
    {
        foreach (NPC n in Main.npc) n.active = false;
        foreach (Projectile p in Main.projectile) p.active = false;
        foreach (Item i in Main.item) i.active = false;
        foreach (Dust d in Main.dust) if (d != null) d.active = false; // a full list rolls fewer dice
        foreach (Gore g in Main.gore) if (g != null) g.active = false;
    }

    public static void Fresh(bool in3D, float playerZ, bool expert = false, bool night = true, int seed = 5)
    {
        Empty();
        Enemy3D.Reset();
        Main.rand = new Terraria.Utilities.UnifiedRandom(seed);
        Main.GameMode = expert ? GameModeID.Expert : GameModeID.Normal;
        Main.dayTime = !night;
        Main.time = 1000;
        Main.hardMode = true;
        player.dead = false;
        player.gross = player.tongued = false; // the Wall of Flesh's
        Main.wofNPCIndex = -1;
        Body.Velocity = Vector3.Zero; // bosses lead a moving player
        ThreeD = in3D;
        RangedChecks.Mode(in3D);
        Stand(new Vector3(Px + 0.5f, -FloorY, in3D ? playerZ : Home));
    }

    public static void Stand(Vector3 feet)
    {
        Body.Position = feet;
        Body.SyncToTerraria(player);
        Heal();
    }

    public static void Heal()
    {
        player.statLife = player.statLifeMax = player.statLifeMax2 = Life;
        player.immune = false;
        player.immuneTime = 0;
        Array.Clear(player.hurtCooldowns, 0, player.hurtCooldowns.Length);
    }

    // `offset` in tiles from the player's center to its.
    public static NPC Spawn(int type, Vector3 offset)
    {
        var sample = new NPC();
        sample.SetDefaults(type);
        Vector3 at = Me + offset;
        Main.npc[0].active = true; // vanilla calls bosses into slot 1 and on: a worm reads 0 as nobody
        int i = (int)typeof(Enemy3D).GetMethod("SpawnStamped", Any).Invoke(null, new object[]
            { type, new Vector2(at.X * 16f, -at.Y * 16f + sample.height / 2f), at.Z });
        Main.npc[0].active = false;
        Checks.Assert(i >= 0, $"fixture: could not spawn NPC {type}");
        Main.npc[i].target = 0;
        return Main.npc[i];
    }

    public static void Tick(Action<Projectile> born = null)
    {
        Body.SyncToTerraria(player);
        for (int i = 0; i < Main.maxNPCs; i++)
            if (Main.npc[i].active)
                Main.npc[i].UpdateNPC(i);
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        if (ThreeD)
            Enemy3D.Update(1f / 60f, Body);
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Allocated += bytes;
        if (bytes > 0) AllocatingTicks++;
        for (int i = 0; i < Main.maxProjectiles; i++)
            if (Main.projectile[i].active)
            {
                if (born != null) { born(Main.projectile[i]); Main.projectile[i].active = false; }
                else Main.projectile[i].Update(i);
            }
    }

    public static int Touch()
    {
        Body.SyncToTerraria(player);
        Heal();
        typeof(Player).GetMethod("Update_NPCCollision", Any).Invoke(player, null);
        return Life - player.statLife;
    }

    public static Vector3 At(NPC n) => new(n.Center.X / 16f, -n.Center.Y / 16f, ThreeD ? Enemy3D.GetZ(n) : Home);
    public static float Level(Vector3 v) => MathF.Sqrt(v.X * v.X + v.Z * v.Z);
    public static Vector3 Bearing(float degrees) => new(MathF.Cos(MathHelper.ToRadians(degrees)), 0f, MathF.Sin(MathHelper.ToRadians(degrees)));

    public static object State(NPC n, string field)
    {
        object s = ((Array)typeof(Enemy3D).GetField("States", Any).GetValue(null)).GetValue(n.whoAmI);
        return s.GetType().GetField(field).GetValue(s);
    }

    // What a boss does over a while against a player who does not move.
    public sealed class Trace
    {
        public readonly List<(int Tick, int Phase)> Phases = new();
        public readonly SortedDictionary<int, (int Count, float Speed, int Damage, float Toward)> Shots = new();
        public float Closest = float.MaxValue, Fastest, Height, Away, Reach;
        public int Ticks, Damage, Defense, Hurt;

        public override string ToString()
            => $"phases {string.Join(" ", Phases.Take(10).Select(p => $"{p.Phase}@{p.Tick}"))}{(Phases.Count > 10 ? $" ..{Phases.Count}" : "")}; closest {Closest:0.0}, "
             + $"fastest {Fastest:0.0}, mean height {Height:0.0}, mean distance {Away:0.0}, touched for {Hurt}; "
             + string.Join(" ", Shots.Select(s => $"shot {s.Key}: {s.Value.Count} at {s.Value.Speed:0.0} for {s.Value.Damage}, toward {s.Value.Toward:0.00}"));
    }

    // `aimed`: which shots are meant for the player; how well they are is Toward, 1 at
    // best: the mean, for vanilla scatters many of them at random.
    public static Trace Follow(NPC boss, int ticks, Func<NPC, int> phase, bool touch = false)
    {
        var t = new Trace();
        for (; t.Ticks < ticks && boss.active; t.Ticks++)
        {
            Heal();
            Vector3 before = At(boss);
            Tick(p =>
            {
                Vector3 at = new(p.Center.X / 16f, -p.Center.Y / 16f, ThreeD ? Projectile3D.GetZ(p) : Home);
                Vector3 v = new(p.velocity.X, -p.velocity.Y, ThreeD ? Projectile3D.GetVz(p) : 0f), to = Me - at;
                t.Shots.TryGetValue(p.type, out var s);
                float toward = v.LengthSquared() > 0.01f && to.LengthSquared() > 4f ? Vector3.Dot(Vector3.Normalize(v), Vector3.Normalize(to)) : 1f;
                t.Shots[p.type] = (s.Count + 1, MathF.Max(s.Speed, v.Length()), p.damage, s.Toward + (toward - s.Toward) / (s.Count + 1));
            });
            if (ThreeD) Expect(At(boss).Z > 1f && At(boss).Z < World3D.Depth - 1f, $"NPC {boss.type} left the world's depth");
            Vector3 off = At(boss) - Me;
            t.Closest = MathF.Min(t.Closest, off.Length());
            t.Fastest = MathF.Max(t.Fastest, (At(boss) - before).Length() * 16f);
            t.Height += (off.Y - t.Height) / (t.Ticks + 1);
            t.Away += (Level(off) - t.Away) / (t.Ticks + 1);
            t.Reach = MathF.Max(t.Reach, Level(off));
            t.Damage = Math.Max(t.Damage, boss.damage);
            t.Defense = Math.Max(t.Defense, boss.defense);
            if (touch) t.Hurt = Math.Max(t.Hurt, Touch());
            int now = phase(boss);
            if (t.Phases.Count == 0 || t.Phases[^1].Phase != now)
                t.Phases.Add((t.Ticks, now));
        }
        return t;
    }

    public static void Near(string what, float vanilla, float ours, float slack)
        => Expect(MathF.Abs(vanilla - ours) <= slack, $"{what}: 3D {ours:0.##}, vanilla {vanilla:0.##}");

    // The same fight, 2D against 3D from these sides. `late` ticks any phase may be off by;
    // `dice`: how much of its shots are.
    public static void Same(string label, Func<bool, float, Trace> fight, int late = 6, float near = 1.5f, float aim = 0.97f, bool aimed = true,
        float loose = 0.08f, float[] sides = null, float dice = 0.12f)
    {
        Trace flat = fight(false, 0f);
        Console.WriteLine($"  {label}\n    2D      {flat}");
        foreach (float side in sides ?? new[] { 0f, 90f, 215f })
        {
            Allocated = AllocatingTicks = 0;
            Trace deep = fight(true, side);
            Console.WriteLine($"    3D {side,3:0}° {deep}");
            string at = $"{label} {side:0}° ";
            Expect(flat.Phases.Select(p => p.Phase).SequenceEqual(deep.Phases.Select(p => p.Phase)),
                $"{at}phases: 3D {string.Join(",", deep.Phases)}, vanilla {string.Join(",", flat.Phases)}");
            for (int i = 0; i < Math.Min(flat.Phases.Count, deep.Phases.Count); i++)
                Near($"{at}start of phase {i} ({flat.Phases[i].Phase})", flat.Phases[i].Tick, deep.Phases[i].Tick, late);
            Near(at + "closest", flat.Closest, deep.Closest, near);
            Near(at + "fastest", flat.Fastest, deep.Fastest, MathF.Max(0.6f, flat.Fastest * loose));
            Near(at + "mean height", flat.Height, deep.Height, near * 1.5f);
            Near(at + "mean distance", flat.Away, deep.Away, near * 1.5f);
            Near(at + "damage", flat.Damage, deep.Damage, 0);
            Near(at + "defense", flat.Defense, deep.Defense, 0);
            Expect(flat.Hurt > 0 == deep.Hurt > 0, $"{at}touched for {deep.Hurt}, vanilla {flat.Hurt}");
            Expect(flat.Shots.Keys.SequenceEqual(deep.Shots.Keys), $"{at}shoots {string.Join(",", deep.Shots.Keys)}, vanilla {string.Join(",", flat.Shots.Keys)}");
            foreach (int type in flat.Shots.Keys.Intersect(deep.Shots.Keys))
            {
                var (count, speed, damage, toward) = flat.Shots[type];
                Near($"{at}shots {type}", count, deep.Shots[type].Count, MathF.Max(1f, count * dice));
                Near($"{at}shot {type} speed", speed, deep.Shots[type].Speed, MathF.Max(0.6f, speed * (0.12f + loose)));
                Near($"{at}shot {type} damage", damage, deep.Shots[type].Damage, 0);
                Expect(!aimed || deep.Shots[type].Toward > MathF.Min(aim, toward - 0.03f), $"{at}shot {type} goes {deep.Shots[type].Toward:0.00} toward the player, vanilla {toward:0.00}");
            }
            // First-use setup is a few big ticks; garbage made by the fight itself keeps coming.
            Expect(AllocatingTicks * 20 < deep.Ticks || Allocated / Math.Max(1, deep.Ticks) < 64, $"{at}{Allocated / Math.Max(1, deep.Ticks)} bytes per tick");
        }
    }
}
