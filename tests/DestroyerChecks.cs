using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using static Terrarium3D.Tests.BossArena;

namespace Terrarium3D.Tests;

// The Destroyer through the game's own code, against vanilla.
public static class DestroyerChecks
{
    public static void Run() => BossArena.Run(FirstPass, Fight, Lasers, Probes, Leaves, Dies, Toggle);

    private static NPC Head(bool in3D, float side, bool expert = false, float away = 40f, float up = -12f, float z = 0f)
    {
        Fresh(in3D, Home + z, expert);
        NPC head = Spawn(NPCID.TheDestroyer, Bearing(side) * away + Vector3.Up * up);
        return head;
    }

    // Until it has come and gone once nothing is left to chance: the same path, turned to its side.
    private static void FirstPass()
    {
        foreach (float side in new[] { 0f, 90f, 215f })
        {
            var path = new Vector3[2, 200];
            int shared = 200; // ticks until it runs out of depth, which vanilla has no word for
            for (int deep = 0; deep < 2; deep++)
            {
                NPC head = Head(deep == 1, deep == 1 ? side : 0f);
                for (int t = 0; t < 200; t++)
                {
                    Tick(_ => { });
                    if (deep == 1 && MathF.Abs(At(head).Z - World3D.Depth / 2f) > World3D.Depth / 2f - 2f) shared = Math.Min(shared, t);
                    Vector3 off = At(head) - Me;
                    path[deep, t] = new(Vector3.Dot(off, Bearing(deep == 1 ? side : 0f)), off.Y, 0f);
                }
            }
            float worst = Enumerable.Range(0, shared).Max(t => Vector3.Distance(path[0, t], path[1, t]));
            Console.WriteLine($"  first {shared} ticks from {side:0}°: at most {worst:0.0} tiles from vanilla's path");
            Expect(shared > 60 && worst < (side == 0f ? 0.5f : 6f), $"first pass from {side:0}° is {worst:0.0} tiles off vanilla's");
        }
        NPC h = Head(true, 90f);
        for (int t = 0; t < 400; t++) Tick(_ => { });
        var body = Main.npc.Where(n => n.active && Enemy3D.IsDestroyer(n)).ToArray();
        Expect(body.Length == NPC.GetDestroyerSegmentsCount() + 2, $"{body.Length} segments");
        foreach (NPC n in body.Where(n => n != h))
        {
            float gap = Vector3.Distance(At(n), At(Main.npc[(int)n.ai[1]])) * 16f;
            Expect(MathF.Abs(gap - (int)(44f * n.scale)) < 1.5f, $"segments {gap:0.0} px apart");
            Expect(n.realLife == h.whoAmI && n.alpha == 0, $"segment {n.whoAmI}: realLife {n.realLife}, alpha {n.alpha}");
        }
    }

    private static void Fight()
    {
        foreach (bool expert in new[] { false, true })
        {
            var all = new (int Passes, float Fast, float Mean, int Hurt)[2];
            for (int deep = 0; deep < 2; deep++)
            {
                NPC head = Head(deep == 1, 60f, expert, z: deep * 9f);
                bool near = false;
                for (int t = 0; t < 1800; t++)
                {
                    Vector3 before = At(head);
                    Tick(_ => { });
                    Heal();
                    float far = Vector3.Distance(At(head), Me);
                    if (far < 6f && !near) all[deep].Passes++;
                    near = far < 6f || near && far < 12f;
                    all[deep].Fast = MathF.Max(all[deep].Fast, Vector3.Distance(At(head), before) * 16f);
                    all[deep].Mean += far / 1800f;
                    all[deep].Hurt = Math.Max(all[deep].Hurt, Touch());
                }
            }
            Console.WriteLine($"  {(expert ? "Expert" : "Normal")} half a minute, vanilla then 3D: {all[0]} {all[1]}");
            Expect(all[1].Passes * 2 >= all[0].Passes && all[1].Passes <= all[0].Passes * 2, $"passes: 3D {all[1].Passes}, vanilla {all[0].Passes}");
            Near("fastest", all[0].Fast, all[1].Fast, 4f);
            Near("mean distance", all[0].Mean, all[1].Mean, all[0].Mean * 0.35f);
            Near("damage", all[0].Hurt, all[1].Hurt, 0);
        }
    }

    private static void Lasers()
    {
        var shots = new int[2];
        for (int deep = 0; deep < 2; deep++)
        {
            Head(deep == 1, 90f, away: 15f, up: 25f, z: deep * 12f);
            for (int t = 0; t < 200; t++)
            {
                if (t == 60) // all of them at once instead of by chance
                    foreach (NPC n in Main.npc)
                        if (n.active && n.type == NPCID.TheDestroyerBody) n.localAI[0] = 30000f;
                Tick(p =>
                {
                    if (p.type != ProjectileID.DeathLaser) return;
                    shots[deep]++;
                    if (deep == 0) return;
                    Vector3 to = Me - new Vector3(p.Center.X / 16f, -p.Center.Y / 16f, Projectile3D.GetZ(p));
                    var v = new Vector3(p.velocity.X, -p.velocity.Y, Projectile3D.GetVz(p));
                    Expect(to.Length() < 6f || Vector3.Dot(Vector3.Normalize(to), Vector3.Normalize(v)) > 0.95f, "a laser misses the player's depth");
                    Near("laser speed", 8f, v.Length(), 1.8f);
                });
            }
        }
        Console.WriteLine($"  lasers of all segments: vanilla {shots[0]}, 3D {shots[1]}");
        Expect(shots[0] > 5 && shots[1] > shots[0] / 2 && shots[1] < shots[0] * 2, $"lasers: 3D {shots[1]}, vanilla {shots[0]}");
    }

    private static void Probes()
    {
        Head(true, 90f, z: -20f);
        for (int t = 0; t < 120; t++) Tick(_ => { });
        NPC body = Main.npc.Where(n => n.active && n.type == NPCID.TheDestroyerBody && Enemy3D.GetZ(n) is > 3f and < 90f)
            .MaxBy(n => MathF.Abs(Enemy3D.GetZ(n) - Home));
        int i = NPC.NewNPC(new EntitySource_Parent(body), (int)body.Center.X, (int)body.Bottom.Y, NPCID.Probe);
        Tick(_ => { });
        Expect(Vector3.Distance(At(Main.npc[i]), At(body)) < 4f, $"a probe {Vector3.Distance(At(Main.npc[i]), At(body)):0.0} tiles from its segment");
    }

    private static void Leaves()
    {
        foreach (bool dead in new[] { true, false })
        {
            var gone = new int[2];
            for (int deep = 0; deep < 2; deep++)
            {
                NPC head = Head(deep == 1, 0f, up: 6f);
                for (int t = 0; t < 30; t++) Tick(_ => { });
                player.dead = dead;
                Main.dayTime = !dead;
                while (head.active && gone[deep] < 1500) { gone[deep]++; Tick(_ => { }); }
                Expect(!Main.npc.Any(n => n.active && Enemy3D.IsDestroyer(n)), "segments stay behind");
            }
            Console.WriteLine($"  {(dead ? "player dead" : "day")}: gone at {gone[1]}/{gone[0]}");
            Near("ticks to leave", gone[0], gone[1], 10);
        }
        player.dead = false;
    }

    private static void Dies()
    {
        NPC head = Head(true, 90f);
        for (int t = 0; t < 100; t++) Tick(_ => { });
        NPC hit = Main.npc.Last(n => n.active && n.type == NPCID.TheDestroyerBody);
        int life = head.life;
        hit.StrikeNPC(new NPC.HitInfo { Damage = 100, SourceDamage = 100, Knockback = 0f, HitDirection = 1 });
        Expect(head.life < life, "a hit on the body does not hurt the head");
        hit.StrikeNPC(new NPC.HitInfo { Damage = 1000000, SourceDamage = 1000000, Knockback = 0f, HitDirection = 1 });
        for (int t = 0; t < 90; t++) Tick(_ => { });
        Expect(!Main.npc.Any(n => n.active && Enemy3D.IsDestroyer(n)), $"{Main.npc.Count(n => n.active && Enemy3D.IsDestroyer(n))} segments outlive it");
    }

    private static void Toggle()
    {
        NPC head = Head(true, 90f, z: 10f);
        for (int t = 0; t < 200; t++) Tick(_ => { });
        Enemy3D.Flatten();
        RangedChecks.Mode(false);
        ThreeD = false;
        for (int t = 0; t < 60; t++) Tick(_ => { });
        Vector2 left = head.Center;
        Enemy3D.Resume();
        RangedChecks.Mode(true);
        ThreeD = true;
        Tick(_ => { });
        Expect(Vector2.Distance(left, head.Center) < 40f, $"it jumped {Vector2.Distance(left, head.Center):0} px coming back");
        Expect(Main.npc.Count(n => n.active && Enemy3D.IsDestroyer(n)) == NPC.GetDestroyerSegmentsCount() + 2, "it lost segments on the way");
    }
}
