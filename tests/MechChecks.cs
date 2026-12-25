using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using static Terrarium3D.Tests.BossArena;

namespace Terrarium3D.Tests;

// The Twins and Skeletron Prime against vanilla, each phase from the same place.
public static class MechChecks
{
    public static void Run() => BossArena.Run(Twins, EyeOfCthulhu, Dodged, Prime, Arms, Leaving, EdgeOfDepth, Toggle);

    private static int Phase(NPC n) => (int)(n.ai[0] * 10 + n.ai[1]);

    private static Trace Twin(int type, bool in3D, float side, bool expert, float life, int ticks)
    {
        Fresh(in3D, Home, expert);
        NPC eye = Spawn(type, Bearing(side) * 20f + Vector3.Up * 12f);
        eye.life = (int)(eye.lifeMax * life);
        return Follow(eye, ticks, Phase, true);
    }

    // Vanilla's fight with its rests between dashes, the spin its mouth opens in, and the mouth in the picture.
    private static void EyeOfCthulhu()
    {
        Twin(NPCID.EyeofCthulhu, true, 0f, false, 1f, 200); // the first servant loads tables that would count as its own
        foreach (var (expert, life, ticks) in new[] { (false, 1f, 1300), (false, 0.45f, 1100), (true, 0.6f, 700) })
            Same($"Eye of Cthulhu {(expert ? "Expert" : "Normal")} {life:P0}", (deep, side) => Twin(NPCID.EyeofCthulhu, deep, side, expert, life, ticks), 8, 2.5f, 0.9f);
        Fresh(true, Home);
        NPC eye = Spawn(NPCID.EyeofCthulhu, Bearing(40f) * 14f + Vector3.Up * 8f);
        int height = Math.Max(1, eye.frame.Height);
        for (int t = 0; t < 30; t++) Tick();
        Expect(eye.frame.Y < height * 3, $"the Eye starts with its mouth open ({eye.frame})");
        eye.life = (int)(eye.lifeMax * 0.45f);
        for (int t = 0; t < 260; t++) Tick();
        Expect(eye.ai[0] == 3f && eye.frame.Y >= height * 3, $"the Eye's mouth did not open: phase {eye.ai[0]}, picture {eye.frame}");
    }

    private static void Twins()
    {
        foreach (int type in new[] { (int)NPCID.Retinazer, NPCID.Spazmatism })
            foreach (var (expert, life, ticks) in new[] { (false, 1f, 1100), (true, 0.3f, 1100) })
                Same($"NPC {type} {(expert ? "Expert" : "Normal")} {life:P0}", (deep, side) => Twin(type, deep, side, expert, life, ticks), 8, 2.5f, 0.9f);
    }

    // A charge stays straight past a player who stepped aside, and goes where they were.
    private static void Dodged()
    {
        foreach (int type in new[] { (int)NPCID.Retinazer, NPCID.Spazmatism })
        {
            Fresh(true, Home);
            NPC eye = Spawn(type, Bearing(40f) * 14f + Vector3.Up * 5f);
            eye.ai[1] = 1f;
            Tick(_ => { });
            Tick(_ => { });
            Vector3 way = Vector3.Normalize((Vector3)State(eye, "Vel"));
            Stand(Body.Position + new Vector3(-6f, 0f, 9f));
            float bend = 1f;
            for (int t = 0; t < 40; t++)
            {
                Tick(_ => { });
                bend = MathF.Min(bend, Vector3.Dot(way, Vector3.Normalize((Vector3)State(eye, "Vel"))));
            }
            Expect(bend > 0.9999f, $"NPC {type}: a dodged charge bends ({bend:0.0000})");
        }
    }

    private static NPC Head(bool in3D, float side, bool expert, int seed = 5)
    {
        Fresh(in3D, Home, expert, true, seed);
        return Spawn(NPCID.SkeletronPrime, Bearing(side) * 12f + Vector3.Up * 20f);
    }

    private static void Prime()
        => Same("Prime's head", (deep, side) =>
        {
            NPC head = Head(deep, side, false);
            Tick(_ => { });
            foreach (NPC n in Main.npc) if (n.active && n != head) n.active = false;
            return Follow(head, 1500, Phase, true);
        }, 6, 3f);

    private static void Arms()
    {
        foreach (int type in new[] { (int)NPCID.PrimeCannon, NPCID.PrimeSaw, NPCID.PrimeVice, NPCID.PrimeLaser })
            Same($"Prime's arm {type}", (deep, side) =>
            {
                NPC head = Head(deep, side, false);
                Tick(_ => { });
                foreach (NPC n in Main.npc) if (n.active && n != head && n.type != type) n.active = false;
                NPC arm = Main.npc.First(n => n.active && n.type == type);
                return Follow(arm, 1590, n => (int)n.ai[2] * 10 + (head.ai[1] != 0f ? 1 : 0), true);
            }, 45, 6f, aimed: type == NPCID.PrimeLaser, loose: 0.25f);
        // At rest they are on both sides of the head as it faces the player, not in front of it or behind.
        NPC h = Head(true, 60f, false);
        for (int t = 0; t < 250; t++) Tick(_ => { });
        Vector3 to = Me - At(h);
        to = new Vector3(to.X, 0f, to.Z);
        float yaw = (float)State(h, "Yaw");
        var side = new Vector3(-MathF.Cos(yaw), 0f, MathF.Sin(yaw));
        foreach (NPC n in Main.npc.Where(n => n.active && Enemy3D.IsPrimeArm(n)))
        {
            Vector3 off = At(n) - At(h);
            float along = Vector3.Dot(off, side), ahead = Vector3.Cross(off, side).Y;
            Expect(along * -n.ai[0] > 1f && MathF.Abs(ahead) < 1.5f, $"arm {n.type} rests {along:0.0} beside and {ahead:0.0} before the head");
        }
    }

    // Their whole attack, with the player at another depth: every strike must reach them.
    private static void Leaving()
    {
        foreach (int type in new[] { (int)NPCID.EyeofCthulhu, NPCID.Retinazer, NPCID.SkeletronPrime })
            foreach (bool dead in new[] { true, false })
            {
                Fresh(true, Home + 10f, false, dead);
                NPC boss = Spawn(type, Bearing(70f) * 10f + Vector3.Up * 10f);
                Tick(_ => { });
                player.dead = dead;
                if (type == NPCID.SkeletronPrime && !dead) // by day he goes for the kill instead
                {
                    int hurt = 0;
                    for (int t = 0; t < 200; t++) { Tick(_ => { }); hurt = Math.Max(hurt, Touch()); }
                    Expect(hurt >= 1000, $"Prime by day hit for {hurt}");
                    continue;
                }
                int gone = 0;
                while (boss.active && gone++ < 2500) Tick(_ => { });
                Console.WriteLine($"  NPC {type} left after {gone} ticks ({(dead ? "player dead" : "day")})");
                Expect(!boss.active, $"NPC {type} does not leave ({(dead ? "player dead" : "day")})");
                Expect(Main.npc.Count(n => n.active) == 0, $"NPC {type} left its arms behind");
            }
        player.dead = false;
    }

    private static void EdgeOfDepth()
    {
        foreach (float z in new[] { 3f, World3D.Depth - 3f })
            foreach (int type in new[] { (int)NPCID.EyeofCthulhu, NPCID.Retinazer, NPCID.Spazmatism, NPCID.SkeletronPrime })
            {
                Fresh(true, z);
                NPC boss = Spawn(type, new Vector3(1f, 12f, z < 10f ? 14f : -14f));
                Trace t = Follow(boss, 1100, Phase, true);
                Console.WriteLine($"  NPC {type} with the player at depth {z:0}: {t}");
                Expect(t.Phases.Count > 1 && t.Closest < 4.5f, $"NPC {type} at the edge of depth: {t}");
            }
    }

    private static void Toggle()
    {
        foreach (int type in new[] { (int)NPCID.Retinazer, NPCID.SkeletronPrime })
        {
            Fresh(true, Home + 12f);
            NPC boss = Spawn(type, new Vector3(1f, 14f, 15f));
            for (int t = 0; t < 60; t++) Tick(_ => { });
            float away = Level(At(boss) - Me);
            Enemy3D.Flatten();
            RangedChecks.Mode(false);
            ThreeD = false;
            Expect(MathF.Abs(MathF.Abs(boss.Center.X / 16f - Me.X) - away) < 0.5f, $"NPC {type}: {away:0.0} away in 3D, {MathF.Abs(boss.Center.X / 16f - Me.X):0.0} in 2D");
            for (int t = 0; t < 60; t++) Tick(_ => { });
            Vector2 left = boss.Center;
            Enemy3D.Resume();
            RangedChecks.Mode(true);
            ThreeD = true;
            Tick(_ => { });
            Expect(boss.active && Vector2.Distance(left, boss.Center) < 40f, $"NPC {type} jumped {Vector2.Distance(left, boss.Center):0} px coming back");
        }
    }
}
