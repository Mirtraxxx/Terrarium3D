using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using static Terrarium3D.Tests.BossArena;

namespace Terrarium3D.Tests;

// The later bosses that run vanilla's AI swung, against vanilla: Duke Fishron and Queen Slime.
public static class LateBossChecks
{
    public static void Fishron() => BossArena.Run(FishronFights, FishronDodged, FishronTornado);
    public static void QueenSlime() => BossArena.Run(QueenFights, QueenTeleports, QueenSmashes);

    private static Trace Meet(int type, bool in3D, float side, bool expert, float life, int ticks, Func<NPC, int> phase, float up = 12f)
    {
        Fresh(in3D, Home, expert);
        NPC boss = Spawn(type, Bearing(side) * 20f + Vector3.Up * up);
        boss.life = (int)(boss.lifeMax * life);
        return Follow(boss, ticks, phase, true);
    }

    // ---- Duke Fishron ----

    private static void FishronFights()
    {
        foreach (var (expert, life) in new[] { (false, 1f), (false, 0.4f), (true, 0.14f) })
            Same($"Fishron {(expert ? "Expert" : "Normal")} {life:P0}",
                (deep, side) => Meet(NPCID.DukeFishron, deep, side, expert, life, 1500, n => (int)n.ai[0]), 2, 2.5f, 0.9f);
    }

    // He passes a player who steps aside, in the line he aimed.
    private static void FishronDodged()
    {
        Fresh(true, Home);
        NPC duke = Spawn(NPCID.DukeFishron, new Vector3(20f, 12f, 0f));
        int charge = 0;
        Vector3 from = default, way = default;
        for (int t = 0; t < 700; t++)
        {
            Tick(_ => { });
            if (duke.ai[0] != 1f) { charge = 0; continue; }
            if (charge++ == 0)
            {
                from = At(duke);
                way = Vector3.Normalize((Vector3)State(duke, "Vel"));
                Expect(Vector3.Dot(way, Vector3.Normalize(Me - from)) > 0.97f, "a charge is not aimed at the player");
                Stand(new Vector3(Px + 0.5f, -FloorY, Home + (t % 2 == 0 ? 8f : -8f)));
            }
            Vector3 off = At(duke) - from;
            Expect((off - way * Vector3.Dot(off, way)).Length() < 0.5f, $"a charge bends by {(off - way * Vector3.Dot(off, way)).Length():0.0}");
        }
    }

    // A tornado stands at the depth he threw it from, or where the one that follows caught up, and
    // its sharks come out there.
    private static void FishronTornado()
    {
        foreach (float ahead in new[] { 0f, 1f })
        {
            Fresh(true, Home);
            NPC duke = Spawn(NPCID.DukeFishron, new Vector3(6f, 10f, 14f));
            duke.localAI[0] = 1f;
            duke.ai[0] = ahead == 0f ? 3f : 8f;
            duke.ai[2] = 55f;
            float from = At(duke).Z;
            int sharks = 0, pillars = 0;
            for (int t = 0; t < 400; t++)
            {
                if (t == 40) duke.active = false; // that one will do
                Tick();
                var pieces = Main.projectile.Where(p => p.active && p.type is ProjectileID.Sharknado or ProjectileID.Cthulunado).Select(Projectile3D.GetZ).ToArray();
                pillars = Math.Max(pillars, pieces.Length);
                foreach (float z in pieces)
                    Expect(MathF.Abs(z - (ahead == 1f ? Me.Z : from)) < 12f, $"a tornado at depth {z:0.0}, he at {from:0.0}, the player at {Me.Z:0.0}");
                foreach (NPC n in Main.npc.Where(n => n.active && n.type is NPCID.Sharkron or NPCID.Sharkron2 && n.ai[0] == 0f && n.ai[1] < 2f))
                {
                    sharks++;
                    Expect(pieces.Any(z => MathF.Abs(At(n).Z - z) < 0.5f), $"a shark at {At(n).Z:0.0}, tornadoes at {string.Join(" ", pieces.Distinct())}");
                }
            }
            Console.WriteLine($"  tornado {ahead}: {pillars} pieces seen, {sharks} sharks");
            Expect(pillars > 0 && sharks > 0, $"tornado {ahead}: {pillars} pieces, {sharks} sharks");
        }
    }

    // ---- Queen Slime ----

    // One attack at a time: which comes next is a roll of the dice.
    private static void QueenFights()
    {
        Meet(NPCID.QueenSlimeBoss, true, 0f, false, 1f, 60, _ => 0); // what is only allocated once
        foreach (var (attack, life, ticks) in new[] { (3, 1f, 200), (4, 1f, 170), (5, 1f, 90), (4, 0.45f, 110), (5, 0.45f, 90), (0, 0.45f, 110) })
            Same($"Queen Slime's attack {attack} at {life:P0}", (deep, side) =>
            {
                Fresh(deep, Home);
                NPC queen = Spawn(NPCID.QueenSlimeBoss, Bearing(side) * 13f + Vector3.Up * 1.8f);
                queen.life = (int)(queen.lifeMax * life);
                for (int t = 0; t < 30; t++) Tick(_ => { }); // on the ground
                queen.ai[0] = attack;
                queen.ai[1] = queen.ai[3] = 0f;
                queen.ai[2] = attack == 4 && life < 0.5f ? 1f : 0f;
                queen.localAI[0] = queen.life;
                return Follow(queen, ticks, n => (int)n.ai[0], true);
            }, 4, 1.5f, 0.9f, aimed: false);
    }

    private static void QueenTeleports()
    {
        Fresh(true, Home);
        NPC queen = Spawn(NPCID.QueenSlimeBoss, new Vector3(30f, 3.2f, 20f));
        for (int t = 0; t < 40; t++) Tick(_ => { });
        queen.ai[0] = 0f; queen.ai[1] = 0f; queen.ai[3] = 310f;
        bool sank = false;
        for (int t = 0; t < 200 && !(sank && queen.ai[0] == 1f); t++)
        {
            Tick(_ => { });
            sank |= queen.ai[0] == 2f;
        }
        Vector3 off = At(queen) - Me;
        Console.WriteLine($"  teleported to {off} from the player");
        Expect(sank, "she does not teleport");
        Expect(MathF.Max(MathF.Abs(off.X), MathF.Abs(off.Z)) is > 6f and < 11f, $"she comes up {off} away");
        for (int t = 0; t < 20; t++) Tick(_ => { });
        Expect((bool)State(queen, "OnGround"), "she comes up in the air");
    }

    private static void QueenSmashes()
    {
        Fresh(true, Home);
        NPC queen = Spawn(NPCID.QueenSlimeBoss, new Vector3(3f, 3.2f, 14f));
        for (int t = 0; t < 40; t++) Tick(_ => { });
        queen.ai[0] = 4f; queen.ai[1] = queen.ai[2] = queen.ai[3] = 0f;
        bool hit = false;
        for (int t = 0; t < 240 && !hit; t++)
            Tick(p =>
            {
                if (p.type != ProjectileID.QueenSlimeSmash) return;
                hit = true;
                Expect(MathF.Abs(Projectile3D.GetZ(p) - At(queen).Z) < 0.5f, "the wave is not where she lands");
            });
        Expect(hit, "no wave");
    }
}
