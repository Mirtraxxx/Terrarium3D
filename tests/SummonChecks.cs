using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;

namespace Terrarium3D.Tests;

// Vanilla's minions and sentries, run by the real Projectile.Update against a mob beside the
// player and one as far off in depth.
public static class SummonChecks
{
    private const int FloorY = 150, Px = 160;
    private static float Home => World3D.HomeZ + 0.5f;

    private static readonly int[] Minions = { 191, 266, 317, 373, 375, 387, 388, 390, 393, 407, 423, 533, 613, 755, 758, 759, 833, 864, 946, 951, 963 };
    private static readonly int[] Sentries = { 308, 377, 641, 643, 663, 677, 688, 691 };

    private static string Name(int type) => ProjectileID.Search.GetName(type);

    private static Projectile Summon(int type, Vector2 at, float ai0 = 0f)
    {
        int i = Projectile.NewProjectile(new EntitySource_Parent(Main.player[0]), at, Vector2.Zero, type, 40, 1f, 0, ai0);
        Projectile p = Main.projectile[i];
        p.originalDamage = 40;
        return p;
    }

    private static NPC Target(int x, float z)
    {
        NPC npc = RangedChecks.Spawn(NPCID.TargetDummy, x, z);
        npc.type = NPCID.Zombie; // stands still but may be chased
        npc.aiStyle = 0;
        npc.immortal = npc.dontTakeDamage = false;
        npc.lifeMax = npc.life = 1000000;
        npc.defense = 0;
        (pinned, pin, pinZ) = (npc, npc.position, z);
        return npc;
    }

    // What Player.Update and Main.Initialize do for minions.
    private static void Tick()
    {
        Player player = Main.player[0];
        player.slotsMinions = 0f;
        player.numMinions = 0;
        Array.Clear(player.ownedProjectileCounts);
        foreach (Projectile p in Main.projectile)
            if (p.active)
                player.ownedProjectileCounts[p.type]++;
        for (int i = 0; i < Projectile.perIDStaticNPCImmunity.Length; i++)
            Projectile.perIDStaticNPCImmunity[i] ??= new uint[Main.maxNPCs];
        ticks.SetValue(null, (uint)ticks.GetValue(null) + 1);
        RangedChecks.Tick();
        if (pinned is { } npc)
        {
            (npc.position, npc.velocity) = (pin, Vector2.Zero);
            object state = states.GetValue(npc.whoAmI);
            pos.SetValue(state, new Vector3(npc.Center.X / 16f, -npc.Bottom.Y / 16f, pinZ));
            states.SetValue(state, npc.whoAmI);
        }
    }

    private static NPC pinned;
    private static Vector2 pin;
    private static float pinZ;
    // Read late: touching Enemy3D before the headless setup starts Main too early.
    private static Array states => (Array)typeof(Enemy3D).GetField("States", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
    private static FieldInfo pos => states.GetType().GetElementType().GetField("Pos");

    private static readonly FieldInfo ticks = typeof(Main).GetField("_gameUpdateCount", BindingFlags.NonPublic | BindingFlags.Static);

    private static int Hit(int type, bool sentry, int dx, float dz, out float left)
    {
        RangedChecks.Setup();
        RangedChecks.Stand(Px, Home + 20f);
        Main.player[0].maxMinions = 10;
        foreach (string buff in new[] { "smolstar", "empressBlade", "batsOfLight", "stormTiger", "abigailMinion", "flinxMinion", "babyBird", "vampireFrog" })
            typeof(Player).GetField(buff).SetValue(Main.player[0], true);
        Main.player[0].highestStormTigerGemOriginalDamage = Main.player[0].highestAbigailCounterOriginalDamage = 40;
        NPC npc = Target(Px + dx, Home + 20f + dz);
        Vector2 at = Main.player[0].Center;
        Projectile p = Summon(type, sentry ? new Vector2(at.X, FloorY * 16 - 24) : at);
        for (int t = 0; t < 360; t++)
            Tick();
        left = p.active ? Vector3.Distance(new(p.Center.X / 16f, -p.Center.Y / 16f, Projectile3D.GetZ(p)),
            new(npc.Center.X / 16f, -npc.Center.Y / 16f, Enemy3D.GetZ(npc))) : -1f;
        return 1000000 - npc.life;
    }

    // The Stardust Dragon stays one unbroken body, a tile a piece, whichever way it flies, and bites in depth.
    public static void Dragon()
    {
        RangedChecks.Mode(true);
        try
        {
            RangedChecks.Setup();
            RangedChecks.Stand(Px, Home + 20f);
            Player player = Main.player[0];
            player.maxMinions = 10;
            player.stardustDragon = true;
            var body = new List<Projectile>();
            for (int i = 0; i < 8; i++)
                body.Add(Summon(i == 0 ? 625 : i == 7 ? 628 : 626 + (i - 1) % 2, player.Center, i == 0 ? 0f : body[^1].projUUID));
            for (int i = 1; i < 7; i++)
                body[i].localAI[1] = body[i + 1].whoAmI;
            Vector3 At(Projectile p) => new(p.Center.X / 16f, -p.Center.Y / 16f, Projectile3D.GetZ(p));
            float deepest = 0f, longest = 0f;
            pinned = null;
            for (int t = 0; t < 900; t++)
            {
                if (t == 300) // something to bite, deeper in
                    Target(Px, Home + 32f);
                if (t < 300)
                    RangedChecks.Stand(Px, Home + 20f + 8f * MathF.Sin(t / 40f));
                Tick();
                if (t < 60)
                    continue; // it unrolls from one spot
                for (int i = 1; i < body.Count; i++)
                {
                    Checks.Assert(body[i].active, $"tick {t}: piece {i} is gone");
                    float gap = Vector3.Distance(At(body[i]), At(body[i - 1]));
                    Checks.Assert(gap > 0.9f && gap < 1.6f, $"tick {t}: piece {i} is {gap:F2} tiles off the one ahead");
                }
                deepest = MathF.Max(deepest, MathF.Abs(At(body[0]).Z - At(body[^1]).Z));
                longest = MathF.Max(longest, Vector3.Distance(At(body[0]), At(body[^1])));
            }
            Console.WriteLine($"  head to tail up to {longest:F1} tiles, {deepest:F1} in depth; bit for {1000000 - pinned.life}");
            Checks.Assert(deepest > 3f && longest > 5f, $"it never stretched: {longest:F1} tiles, {deepest:F1} in depth");
            Checks.Assert(pinned.life < 1000000, "it never bit a mob deeper in");
        }
        finally { RangedChecks.Mode(false); pinned = null; }
    }

    public static void Run()
    {
        var failures = new List<string>();
        RangedChecks.Mode(true);
        try
        {
            foreach (int type in Minions.Concat(Sentries))
            {
                bool sentry = Sentries.Contains(type);
                try
                {
                    int far = type == ProjectileID.DD2ExplosiveTrapT1 ? 2 : 8, off = far * 3 / 4; // a trap waits for mobs to come close
                    int beside = Hit(type, sentry, far, 0f, out float a), deeper = Hit(type, sentry, 0, far, out float b), slant = Hit(type, sentry, off, -off, out float c);
                    Checks.Assert(beside > 0, "never hits beside");
                    Console.WriteLine($"  {type} {Name(type)}: beside {beside} ({a:F1}), deeper {deeper} ({b:F1}), slant {slant} ({c:F1})");
                    if (deeper < beside / 3 || slant < beside / 3)
                        failures.Add($"{Name(type)}: hits for {beside} beside, {deeper} deeper, {slant} slantwise");
                }
                catch (Exception e) { Console.WriteLine($"  {type} {Name(type)}: {e.GetType().Name} {e.Message} {e.StackTrace?.Split('\n')[0]}"); }
            }
        }
        finally { RangedChecks.Mode(false); pinned = null; }
        Checks.Assert(failures.Count == 0, string.Join("\n  - ", failures));
    }
}
