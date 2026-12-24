using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using static Terrarium3D.Tests.BossArena;

namespace Terrarium3D.Tests;

// The later bosses that run vanilla's AI swung, against vanilla: Duke Fishron, Queen Slime, the Cultist, Plantera, Golem, the Empress and
// the Moon Lord.
public static class LateBossChecks
{
    public static void Fishron() => BossArena.Run(FishronFights, FishronDodged, FishronTornado);
    public static void QueenSlime() => BossArena.Run(QueenFights, QueenTeleports, QueenSmashes);
    public static void Cultist() => BossArena.Run(CultistFights, CultistRitual, CultistLightning, CultistDoom);
    public static void Plantera() => BossArena.Run(PlanteraFights, PlanteraHangs);
    public static void Golem() => BossArena.Run(GolemFights, GolemHolds, GolemGaze);
    public static void MoonLord() => BossArena.Run(MoonTimes, MoonStands, MoonShoots, MoonDies);
    public static void Empress() => BossArena.Run(EmpressFights, EmpressLances, EmpressSun);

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

    // ---- the Lunatic Cultist ----

    private static NPC Called(Vector3 at, float life = 1f, bool in3D = true, bool expert = false)
    {
        Fresh(in3D, Home, expert);
        NPC he = Spawn(NPCID.CultistBoss, at);
        he.life = (int)(he.lifeMax * life);
        for (int t = 0; t < 421; t++) Tick(_ => { });
        return he;
    }

    // Every attack in turn, his likenesses joining in after the ritual. Vanilla has them right over
    // the player, and here they lean out to where they can be seen: as far away, but he flies a few
    // ticks longer to it each time.
    private static void CultistFights()
    {
        foreach (float life in new[] { 1f, 0.4f })
            Same($"Cultist at {life:P0}", (deep, side) => Meet(NPCID.CultistBoss, deep, side, false, life, life == 1f ? 3400 : 3350, n => (int)n.ai[0]), 30, 6.5f, 0.6f, loose: 0.4f);
    }

    private static NPC[] Likenesses(NPC he) => Main.npc.Where(n => n.active && n.type == NPCID.CultistBossClone && n.ai[3] == he.whoAmI).ToArray();

    private static void CultistRitual()
    {
        foreach (Vector3 at in new[] { new Vector3(12f, 9f, 0f), new Vector3(-6f, 9f, 9f), new Vector3(0f, 12f, -3f) })
        {
            NPC he = Called(at);
            for (int round = 0; round < 2; round++)
            {
                he.ai[0] = 5f; he.ai[1] = 0f;
                for (int t = 0; t < 60; t++) Tick();
                Projectile circle = Main.projectile.FirstOrDefault(p => p.active && p.type == ProjectileID.CultistRitual);
                Expect(circle != null, "no circle");
                if (circle == null) return;
                Vector3 middle = new(circle.Center.X / 16f, -circle.Center.Y / 16f, Projectile3D.GetZ(circle)), line = Me - middle;
                line.Y = 0f;
                NPC[] ring = Likenesses(he).Append(he).ToArray();
                Expect(ring.Length == 3 + 2 * round, $"{ring.Length} stand around the circle in round {round}");
                foreach (NPC n in ring)
                {
                    Vector3 off = At(n) - middle;
                    Expect(MathF.Abs(off.Length() - 11.25f) < 0.6f, $"NPC {n.type} stands {off.Length():0.0} from the circle's middle");
                    Expect(line.Length() < 0.5f || MathF.Abs(Vector3.Dot(off, Vector3.Normalize(line))) < 0.6f, $"NPC {n.type} stands {Vector3.Dot(off, line)} out of the ring");
                    Expect(At(n).Y - n.height / 32f > -FloorY - 0.5f, $"NPC {n.type} stands in the ground");
                }
                for (int i = 0; i < ring.Length; i++)
                    for (int j = 0; j < i; j++)
                        Expect(Vector3.Distance(At(ring[i]), At(ring[j])) > 6f, "two stand in one place");
                if (round == 1)
                {
                    ring[0].justHit = true; // a likeness was hit: the ritual fails for the player
                    for (int t = 0; t < 330; t++) Tick();
                    NPC head = Main.npc.FirstOrDefault(n => n.active && n.type == NPCID.CultistDragonHead);
                    Expect(head != null, "no dragon came");
                    if (head != null) CheckDragon(head);
                    break;
                }
                he.ai[0] = 0f; he.ai[1] = 0f; he.ai[3] = 0f;
                circle.active = false;
                for (int t = 0; t < 41; t++) Tick(); // and gather over the player
                float steps = he.ai[1] / 2f;
                Expect(he.ai[0] == 1f && steps > 0f, "they do not gather");
                for (int t = 0; t < steps * 2f && he.ai[0] == 1f; t++) Tick();
                NPC[] all = Likenesses(he).Append(he).ToArray();
                foreach (NPC n in all)
                    Expect((At(n) - Me).Length() is > 11f and < 19.5f, $"NPC {n.type} gathers {(At(n) - Me).Length():0.0} from the player");
                Expect(all.All(n => all.All(m => m == n || Vector3.Distance(At(n), At(m)) > 4f)), "they gather in one place");
                Vector3 before = At(he);
                for (int t = 0; t < 10; t++) Tick();
                Expect(all.All(n => ((Vector3)State(n, "Vel")).Length() < 0.01f) && Vector3.Distance(before, At(he)) < 0.01f, "they do not stop where they gathered");

                // Fireballs from each of them, at the player.
                he.ai[0] = 3f; he.ai[1] = 0f;
                int shots = 0;
                for (int t = 0; t < 60; t++)
                    Tick(p =>
                    {
                        if (p.type != ProjectileID.CultistBossFireBallClone) return;
                        shots++;
                        Vector3 from = new(p.Center.X / 16f, -p.Center.Y / 16f, Projectile3D.GetZ(p)), way = new(p.velocity.X, -p.velocity.Y, Projectile3D.GetVz(p));
                        Expect(all.Any(n => n.type == NPCID.CultistBossClone && Vector3.Distance(At(n), from) < 3f), $"a fireball out of nothing, at {from - Me}");
                        Expect(Vector3.Dot(Vector3.Normalize(way), Vector3.Normalize(Me - from)) > 0.8f, "a likeness shoots past the player");
                    });
                Expect(shots == all.Length - 1, $"{shots} fireballs from {all.Length - 1} likenesses");
            }
        }
    }

    private static void CheckDragon(NPC head)
    {
        for (int t = 0; t < 200; t++) Tick();
        NPC[] body = Main.npc.Where(n => n.active && n.type is > NPCID.CultistDragonHead and <= NPCID.CultistDragonTail).ToArray();
        Expect(body.Length == 30, $"a dragon of {body.Length}");
        foreach (NPC n in body.Where(n => n.ai[1] > 0f)) // vanilla takes slot 0 for none
            Expect(MathF.Abs(Vector3.Distance(At(n), At(Main.npc[(int)n.ai[1]])) - 36f / 16f) < 1.3f, $"a segment {Vector3.Distance(At(n), At(Main.npc[(int)n.ai[1]])):0.0} behind the one ahead");
        float closest = float.MaxValue, far = 0f;
        for (int t = 0; t < 600; t++)
        {
            Tick();
            closest = MathF.Min(closest, (At(head) - Me).Length());
            far = MathF.Max(far, (At(head) - Me).Length());
        }
        Console.WriteLine($"  the dragon came within {closest:0.0} and went {far:0.0} away");
        Expect(closest < 2.5f && far < 80f, $"the dragon came within {closest:0.0} and went {far:0.0} away");
    }

    // The orb hangs over him; its bolts reach the player from any side, and hit all along their length.
    private static void CultistLightning()
    {
        foreach (float side in new[] { 0f, 90f, 215f })
        {
            NPC he = Called(Bearing(side) * 10f + Vector3.Up * 9f);
            he.ai[0] = 4f; he.ai[1] = 0f;
            var touches = typeof(Projectile3D).GetMethod("TrailTouches", Any);
            float closest = float.MaxValue;
            int bolts = 0, hits = 0;
            for (int t = 0; t < 260; t++)
            {
                Tick();
                foreach (Projectile p in Main.projectile.Where(p => p.active && p.type == ProjectileID.CultistBossLightningOrbArc))
                {
                    bolts++;
                    if ((bool)touches.Invoke(null, new object[] { p, player.getRect() })) hits++;
                    for (int i = 0; Projectile3D.Was(p, i, out Vector3 at); i++)
                        closest = MathF.Min(closest, Vector3.Distance(at, Me));
                }
            }
            Console.WriteLine($"  lightning from {side}: within {closest:0.0}, {hits} of {bolts} ticks on the player");
            Expect(closest < 2f && hits > 0, $"lightning from {side} passes {closest:0.0} from the player");
        }
    }

    private static void CultistDoom()
    {
        NPC he = Called(new Vector3(9f, 9f, 4f), 0.3f, expert: true);
        he.ai[0] = 8f; he.ai[1] = 0f;
        for (int t = 0; t < 70; t++) Tick();
        NPC[] dooms = Main.npc.Where(n => n.active && n.type == NPCID.AncientDoom).ToArray();
        Expect(dooms.Length > 0, "no doom");
        foreach (NPC doom in dooms)
        {
            Vector3 off = At(doom) - Me;
            Expect(MathF.Max(MathF.Abs(off.X), MathF.Abs(off.Z)) is > 6f and < 21.5f, $"doom {off} from the player");
        }
        int shots = 0;
        for (int t = 0; t < 420; t++)
            Tick(p => shots += p.type == ProjectileID.AncientDoomProjectile ? 1 : 0);
        Expect(shots == 4 * dooms.Length, $"{shots} shots from {dooms.Length} dooms");

        he = Called(new Vector3(9f, 9f, 4f), 0.3f); // his lights curve, but only within the plane they were thrown in
        he.ai[0] = 7f; he.ai[1] = 0f;
        for (int t = 0; t < 6; t++) Tick(_ => { });
        NPC[] lights = Main.npc.Where(n => n.active && n.type == NPCID.AncientLight).ToArray();
        Expect(lights.Length == 5, $"{lights.Length} lights");
        Vector3 from = At(he);
        Vector3[] ways = lights.Select(n => Vector3.Normalize((Vector3)State(n, "Vel"))).ToArray();
        Vector3 mean = Vector3.Normalize(ways.Aggregate((a, b) => a + b)), at = Vector3.Normalize(Me - from);
        Expect(Vector3.Dot(mean, at) > 0.95f, $"the lights go {mean}, the player is at {at}");
        Expect(ways.Max(w => ways.Max(v => MathF.Acos(MathHelper.Clamp(Vector3.Dot(w, v), -1f, 1f)))) is > 0.5f and < 1.3f, "the lights do not fan out");
        Vector3[] starts = lights.Select(At).ToArray();
        for (int t = 0; t < 150; t++)
        {
            Tick(_ => { });
            for (int i = 0; i < lights.Length; i++)
                Expect(!lights[i].active || MathF.Abs(Vector3.Dot(At(lights[i]) - starts[i], Vector3.Normalize(new Vector3(-ways[i].Z, 0f, ways[i].X)))) < 0.3f, "a light left its plane");
        }
    }

    // ---- Plantera ----

    // Her hooks take hold of blocks at random, so she moves differently each time: what she shoots,
    // how fast she is and how near she gets are the same.
    private static void PlanteraFights()
    {
        int tall = Main.maxTilesY;
        InJungle();
        foreach (var (expert, life) in new[] { (false, 1f), (false, 0.45f), (true, 0.2f) })
            Same($"Plantera {(expert ? "Expert" : "Normal")} {life:P0}", (deep, side) => Meet(NPCID.Plantera, deep, side, expert, life, 1800, _ => 0),
                0, 7f, 0.9f, loose: 0.35f);
        OutOfJungle(tall); // there she is enraged
        Same("Plantera enraged", (deep, side) => Meet(NPCID.Plantera, deep, side, false, 1f, 900, _ => 0), 0, 7f, aimed: false, loose: 0.35f);
    }

    // Under the surface and over hell, which this small world has no room for.
    private static void InJungle()
    {
        player.ZoneJungle = true;
        Main.worldSurface = 60;
        Main.maxTilesY = 600;
    }

    private static void OutOfJungle(int tall)
    {
        player.ZoneJungle = false;
        Main.maxTilesY = tall;
    }

    private static void PlanteraHangs()
    {
        int tall = Main.maxTilesY;
        InJungle();
        Fresh(true, Home, expert: true);
        NPC her = Spawn(NPCID.Plantera, new Vector3(18f, 14f, 10f));
        for (int t = 0; t < 400; t++) Tick(_ => { });
        NPC[] hooks = Main.npc.Where(n => n.active && n.type == NPCID.PlanterasHook).ToArray();
        Expect(hooks.Length == 3, $"{hooks.Length} hooks");
        bool deep = false;
        var still = new int[3];
        for (int t = 0; t < 1500; t++)
        {
            Tick(_ => { });
            for (int i = 0; i < 3; i++)
            {
                Vector3 at = At(hooks[i]);
                still[i] = ((Vector3)State(hooks[i], "Vel")).Length() > 0.05f ? 0 : still[i] + 1;
                if (still[i] < 3) continue;
                deep |= MathF.Abs(at.Z - Home) > 4f;
                Expect(World3D.IsSolid((int)MathF.Floor(at.X), (int)MathF.Floor(-at.Y), (int)MathF.Floor(at.Z)), $"a hook holds on to nothing at {at - Me}");
            }
            Vector3 mean = hooks.Aggregate(Vector3.Zero, (a, n) => a + At(n)) / 3f;
            Expect(t < 300 || (At(her) - mean).Length() < 55f, $"she is {(At(her) - mean).Length():0} from her hooks");
        }
        Expect(deep, "every hook holds on to the 2D map's own layer");
        her.life = her.lifeMax / 3;
        for (int t = 0; t < 200; t++) Tick(_ => { });
        NPC[] vines = Main.npc.Where(n => n.active && n.type == NPCID.PlanterasTentacle).ToArray();
        Expect(vines.Length >= 17, $"{vines.Length} vines");
        float spread = vines.Max(n => At(n).Z) - vines.Min(n => At(n).Z);
        Console.WriteLine($"  {vines.Length} vines over {spread:0} tiles of depth");
        Expect(spread > 10f, "her vines lie in one plane");
        foreach (NPC n in vines)
        {
            NPC root = n.ai[3] > 0f ? Main.npc[(int)n.ai[3] - 1] : her;
            Expect((At(n) - At(root)).Length() is > 4f and < 28f, $"a vine {(At(n) - At(root)).Length():0} from its root");
        }
        OutOfJungle(tall);
    }

    // ---- Golem ----

    private static NPC Part(int type) => Main.npc.FirstOrDefault(n => n.active && n.type == type);

    private static NPC Wake(Vector3 at, float life = 1f, bool headless = false, bool in3D = true)
    {
        Fresh(in3D, Home);
        NPC golem = Spawn(NPCID.Golem, at);
        for (int t = 0; t < 20; t++) Tick(_ => { });
        if (headless)
            Part(NPCID.GolemHead).StrikeInstantKill();
        golem.life = (int)(golem.lifeMax * life);
        if (Part(NPCID.GolemHead) is { } head)
            head.life = (int)(head.lifeMax * life);
        return golem;
    }

    private static void GolemFights()
    {
        int tall = Main.maxTilesY;
        InJungle();
        Follow(Wake(new Vector3(22f, 4f, 0f), 0.7f, true), 700, _ => 0); // what is only allocated once
        foreach (var (life, headless, ticks) in new[] { (1f, false, 1500), (0.35f, false, 600), (0.7f, true, 600), (0.15f, true, 500) })
            Same($"Golem {life:P0}{(headless ? " without its head" : "")}", (deep, side) =>
                Follow(Wake(Bearing(side) * 22f + Vector3.Up * 4f, life, headless, deep), ticks, n => (int)n.ai[0], true), 6, 3f, 0.9f, loose: 0.15f, dice: 0.25f);
        OutOfJungle(tall);
        Follow(Wake(new Vector3(22f, 4f, 0f), 0.7f, true), 700, _ => 0);
        Same("Golem out of its temple", (deep, side) =>
            Follow(Wake(Bearing(side) * 22f + Vector3.Up * 4f, 0.7f, true, deep), 700, n => (int)n.ai[0], true), 6, 3f, 0.9f, loose: 0.15f, dice: 0.25f);
    }

    // Its head sits on it and its fists hang at its sides, wherever it leaps. One is thrown at the
    // player and comes back.
    private static void GolemHolds()
    {
        int tall = Main.maxTilesY;
        InJungle();
        NPC golem = Wake(new Vector3(9f, 3.2f, 14f)), head = Part(NPCID.GolemHead);
        NPC[] fists = { Part(NPCID.GolemFistLeft), Part(NPCID.GolemFistRight) };
        int thrown = 0, home = 0;
        var waited = new[] { 999f, 999f };
        float near = float.MaxValue;
        for (int t = 0; t < 1500; t++)
        {
            Tick(_ => { });
            Vector3 off = At(head) - At(golem);
            Expect(MathF.Abs(off.Y - 57f / 16f) < 0.1f && Level(off) < 0.3f, $"its head is at {off}");
            Vector3 to = Me - At(golem);
            Vector3 ahead = new Vector3(to.X, 0f, to.Z) / MathF.Max(Level(to), 0.01f);
            int resting = 0;
            for (int i = 0; i < 2; i++)
            {
                NPC fist = fists[i];
                bool waits = fist.ai[0] == 0f && fist.ai[1] > waited[i];
                waited[i] = fist.ai[0] == 0f ? fist.ai[1] : 999f;
                Vector3 at = At(fist) - At(golem);
                if (fist.ai[0] == 2f)
                {
                    thrown += fist.ai[1] == 1f ? 1 : 0;
                    near = MathF.Min(near, (At(fist) - Me).Length());
                }
                else if (waits)
                {
                    home++;
                    resting++;
                    Expect(MathF.Abs(Level(at) - 5f) < 0.6f, $"a fist rests {at} from it");
                    Expect(Level(to) < 3f || MathF.Abs(Vector3.Dot(at, ahead)) < 1.5f, $"a fist rests {Vector3.Dot(at, ahead):0.0} in front of it");
                }
            }
            Expect(Level(At(fists[0]) - At(fists[1])) > 8f || resting < 2, "both fists are on one side");
        }
        Console.WriteLine($"  fists thrown {thrown} times, at rest for {home}, as near as {near:0.0}");
        Expect(thrown > 3 && home > 300, $"fists thrown {thrown} times, at rest for {home}");
        Expect(near < 1.5f, $"no fist comes nearer than {near:0.0}");
        OutOfJungle(tall);
    }

    // The free head's two beams come out of two eyes and meet at the player.
    private static void GolemGaze()
    {
        int tall = Main.maxTilesY;
        InJungle();
        foreach (float side in new[] { 0f, 60f, 200f })
        {
            Wake(Bearing(side) * 22f + Vector3.Up * 4f, 0.2f, true);
            var pair = new System.Collections.Generic.List<Vector3>();
            int pairs = 0;
            for (int t = 0; t < 1200; t++)
            {
                pair.Clear();
                Tick(p =>
                {
                    if (p.type != ProjectileID.EyeBeam) return;
                    Vector3 at = new(p.Center.X / 16f, -p.Center.Y / 16f, Projectile3D.GetZ(p)), v = new(p.velocity.X, -p.velocity.Y, Projectile3D.GetVz(p));
                    pair.Add(at);
                    v.Normalize();
                    float miss = Vector3.Cross(Me - at, v).Length();
                    Expect(miss < 0.3f, $"a beam from {side:0}° misses by {miss:0.0}");
                });
                if (pair.Count != 2) continue;
                pairs++;
                Vector3 apart = pair[1] - pair[0], look = Me - (pair[0] + pair[1]) / 2f;
                Expect(MathF.Abs(apart.Length() - 28f / 16f) < 0.3f, $"its eyes are {apart.Length():0.0} apart");
                Expect(Level(look) < 2f || MathF.Abs(Vector3.Dot(Vector3.Normalize(apart), Vector3.Normalize(new Vector3(look.X, 0f, look.Z)))) < 0.2f, "one beam is behind the other");
            }
            Expect(pairs > 0, "it shoots no beams");
        }
        OutOfJungle(tall);
    }

    // ---- the Empress of Light ----

    private static NPC Bloom(Vector3 at, bool in3D, bool expert, bool second)
    {
        Fresh(in3D, Home, expert);
        NPC she = Spawn(NPCID.HallowBoss, at);
        she.alpha = 0;
        she.ai[0] = 1f;
        she.ai[3] = second ? 1f : 0f;
        if (second) she.life = she.lifeMax * 2 / 5;
        return she;
    }

    private static void EmpressFights()
    {
        Follow(Bloom(new Vector3(20f, 12f, 0f), true, true, true), 1500, _ => 0); // what is only allocated once
        foreach (var (expert, second) in new[] { (false, false), (true, false), (true, true) })
            Same($"Empress {(expert ? "Expert" : "Normal")}, phase {(second ? 2 : 1)}", (deep, side) =>
                Follow(Bloom(Bearing(side) * 20f + Vector3.Up * 12f, deep, expert, second), 1500, n => n.ai[0] == 9f ? 8 : (int)n.ai[0], true), 6, 4f, aimed: false, loose: 0.15f, sides: new[] { 0f, 20f, 200f }); // she dashes further than the world is deep
    }

    private static Vector3 ShotAt(Projectile p) => new(p.Center.X / 16f, -p.Center.Y / 16f, Projectile3D.GetZ(p));
    private static Vector3 Points(Projectile p) => Projectile3D.Heading(p) * MathF.Cos(p.ai[0]) - Vector3.Up * MathF.Sin(p.ai[0]);

    // One by one they come from all around and point at where the player will be; the walls of them
    // stand along the way the player runs.
    private static void EmpressLances()
    {
        foreach (Vector3 runs in new[] { Vector3.Zero, new Vector3(0f, 0f, 12f), new Vector3(9f, 3f, -9f) })
        {
            NPC she = Bloom(new Vector3(14f, 18f, 6f), true, true, true);
            int single = 0, walls = 0;
            var from = new System.Collections.Generic.List<Vector3>();
            void Stay() => typeof(Player3D).GetField("Velocity").SetValue(Body, runs);
            foreach (int attack in new[] { 4, 7, 11 })
            {
                she.ai[0] = attack;
                she.ai[1] = 0f;
                for (int t = 0; t < 100; t++)
                {
                    Stay();
                    Tick(p =>
                    {
                        if (p.type != ProjectileID.FairyQueenLance) return;
                        Vector3 way = Points(p), off = Me - ShotAt(p);
                        if (attack == 7)
                        {
                            walls++;
                            if (runs.Z == 12f)
                                Expect(MathF.Abs(off.X) < 0.1f, $"a wall stands {off.X:0.0} beside the way the player runs");
                            return;
                        }
                        single++;
                        if (attack == 4) from.Add(Vector3.Normalize(off));
                        Vector3 goal = off + runs * 1.5f;
                        Expect((goal - way * Vector3.Dot(goal, way)).Length() < 0.2f && Vector3.Dot(goal, way) > 0f, $"attack {attack}: a lance misses where the player will be by {(goal - way * Vector3.Dot(goal, way)).Length():0.0}");
                        Expect(off.Length() > (attack == 4 ? 28f : 6f), $"attack {attack}: a lance appears {off.Length():0.0} from the player");
                    });
                }
            }
            float deep = from.Max(d => d.Z) - from.Min(d => d.Z), wide = from.Max(d => d.X) - from.Min(d => d.X);
            Console.WriteLine($"  running {runs}: {single} lances one by one from {wide:0.0} x {deep:0.0} around, {walls} in walls");
            Expect(single > 50 && walls > 50, $"{single} lances and {walls} in walls");
            Expect(runs != Vector3.Zero || deep > 1.2f && wide > 1.2f, "every lance comes from one plane");
            typeof(Player3D).GetField("Velocity").SetValue(Body, Vector3.Zero);
        }
    }

    // Her dance reaches a player who walks around her, and hits only where a ray is.
    private static void EmpressSun()
    {
        NPC she = Bloom(new Vector3(8f, 10f, 0f), true, false, false);
        she.ai[0] = 6f;
        she.ai[1] = 0f;
        int hurt = 0, rays = 0, ticks = 0;
        for (int t = 0; t < 280; t++)
        {
            Stand(new Vector3(Px + 0.5f, -FloorY, Home + t * 0.03f));
            Tick();
            Projectile[] sun = Main.projectile.Where(p => p.active && p.type == ProjectileID.FairyQueenSunDance).ToArray();
            rays = Math.Max(rays, sun.Length);
            foreach (Projectile p in sun)
                Expect((ShotAt(p) - At(she)).Length() < 1f, $"a ray starts {(ShotAt(p) - At(she)).Length():0.0} from her");
            if (sun.Length == 0 || t < 60) continue;
            Vector3 off = Me - At(she), plane = Projectile3D.Heading(sun[0]);
            ticks++;
            Expect(MathF.Abs(off.X * plane.Z - off.Z * plane.X) < 1.5f, $"her dance misses the player's plane by {off.X * plane.Z - off.Z * plane.X:0.0}");
            hurt += sun.Any(p => p.Colliding(p.Hitbox, player.getRect())) ? 1 : 0;
        }
        Console.WriteLine($"  {rays} rays, on the player for {hurt} ticks of {ticks}");
        Expect(rays >= 12, $"{rays} rays");
        Expect(hurt > 5 && hurt < ticks * 0.8f, $"her rays touch the player for {hurt} ticks of {ticks}");
    }

    // ---- the Moon Lord ----

    private static NPC Rise(bool in3D, float playerZ)
    {
        Fresh(in3D, playerZ);
        NPC core = Spawn(NPCID.MoonLordCore, Vector3.Up * 9f);
        for (int t = 0; t < 62; t++)
            Tick(_ => { });
        return core;
    }

    private static NPC[] MoonParts(NPC core) => new[] { Main.npc[(int)core.localAI[0]], Main.npc[(int)core.localAI[1]], Main.npc[(int)core.localAI[2]] };

    // Every part does what it does in vanilla when it does it there, and shoots as much for as much.
    private static void MoonTimes()
    {
        Rise(true, Home); // what is only allocated once
        for (int t = 0; t < 1300; t++)
            Tick(_ => { });
        var lines = new System.Collections.Generic.List<string>[2];
        var shots = new System.Collections.Generic.SortedDictionary<int, (int Count, int Damage)>[2];
        for (int deep = 0; deep < 2; deep++)
        {
            NPC[] parts = MoonParts(Rise(deep == 1, Home));
            var line = lines[deep] = new();
            var shot = shots[deep] = new();
            var last = new float[3];
            Allocated = 0;
            for (int t = 0; t < 1300; t++)
            {
                Heal();
                Tick(p =>
                {
                    shot.TryGetValue(p.type, out var was);
                    shot[p.type] = (was.Count + 1, p.damage);
                });
                for (int i = 0; i < 3; i++)
                    if (parts[i].ai[0] != last[i] || t == 0)
                        line.Add($"{i}:{last[i] = parts[i].ai[0]}@{t}");
            }
        }
        Expect(lines[0].SequenceEqual(lines[1]), $"timetable: 3D {string.Join(" ", lines[1])}, vanilla {string.Join(" ", lines[0])}");
        Expect(shots[0].SequenceEqual(shots[1]), $"3D shoots {string.Join(" ", shots[1])}, vanilla {string.Join(" ", shots[0])}");
        Expect(Allocated / 1300 < 64, $"{Allocated / 1300} bytes per tick");
        Console.WriteLine($"  shoots {string.Join(" ", shots[1])}; {lines[1].Count} changes of attack, when vanilla's are");
    }

    // It faces the player from off to one side in depth, whole and in the world, wherever they stand
    // and when it has to follow them far.
    private static void MoonStands()
    {
        foreach (float z in new[] { 8f, Home, World3D.Depth - 8f })
        {
            NPC core = Rise(true, z);
            NPC[] parts = MoonParts(core);
            for (int t = 0; t < 1400; t++)
            {
                if (t == 700)
                    Stand(Body.Position + new Vector3(-30f, 0f, 0f));
                if (t == 1000) // far past vanilla's leash, whatever the ground there
                    Stand(Body.Position + new Vector3(250f, 0f, 0f));
                Heal();
                Tick(_ => { });
                Vector3 at = At(core), off = Me - at;
                Expect((At(parts[2]) - at - Vector3.Up * 25f).Length() < 0.05f, $"its head is {At(parts[2]) - at} from its core");
                foreach (NPC part in parts.Append(core))
                    Expect(At(part).Z > 1f && At(part).Z < World3D.Depth - 1f, $"NPC {part.type} is at depth {At(part).Z:0.0}");
                if (t is not ((> 200 and < 700) or (> 900 and < 1000) or > 1300))
                    continue;
                Expect(MathF.Abs(Level(off) - 20f) < 2f, $"from {z:0} it stands {Level(off):0.0} away at {t}");
                Vector3 ahead = off / Level(off), aside = new(-ahead.Z, 0f, ahead.X);
                float left = Vector3.Dot(At(parts[0]) - at, aside), other = Vector3.Dot(At(parts[1]) - at, aside);
                Expect(left * other < 0f && MathF.Abs(left) is > 17f and < 46f && MathF.Abs(other) is > 17f and < 46f, $"its hands are {left:0.0} and {other:0.0} to its sides");
                foreach (NPC hand in parts.Take(2))
                    Expect(MathF.Abs(Vector3.Dot(At(hand) - at, new Vector3(ahead.X, 0f, ahead.Z))) < 6f, $"a hand is {At(hand) - at} from its core");
            }
        }
        Stand(new Vector3(Px + 0.5f, -FloorY, Home));
    }

    // Bolts go where the player will be, spheres at where they are, eyes and the tongue find them, the ray
    // sweeps over them; and what the tongue drinks heals it.
    private static void MoonShoots()
    {
        NPC core = Rise(true, Home);
        NPC[] parts = MoonParts(core);
        parts[2].life -= 5000;
        int bolts = 0, eyes = 0, found = 0, thrown = 0, swept = 0, drunk = 0;
        float tongue = float.MaxValue;
        var loose = new bool[Main.maxProjectiles];
        var near = new float[Main.maxProjectiles];
        for (int t = 0; t < 1210; t++)
        {
            Heal();
            Array.Fill(near, float.MaxValue);
            Tick();
            for (int i = 0; i < Main.maxProjectiles; i++)
            {
                Projectile p = Main.projectile[i];
                if (!p.active)
                {
                    loose[i] = false;
                    continue;
                }
                Vector3 at = ShotAt(p), v = new(p.velocity.X, -p.velocity.Y, Projectile3D.GetVz(p)), to = Me - at;
                bool first = !loose[i];
                switch (p.type)
                {
                    case ProjectileID.PhantasmalBolt when first:
                        bolts++;
                        loose[i] = true;
                        Expect(Vector3.Dot(Vector3.Normalize(v), Vector3.Normalize(to)) > 0.99f, $"a bolt flies {v} at {to}");
                        break;
                    case ProjectileID.PhantasmalSphere when p.ai[0] == -1f && first:
                        thrown++;
                        loose[i] = true;
                        Expect(MathF.Abs(v.Length() - 12f) < 0.1f && v.Z * to.Z > 0f, $"a sphere is thrown {v} at {to}");
                        break;
                    case ProjectileID.PhantasmalSphere when p.ai[0] is >= 0f and < 28f:
                        Expect((at - At(Main.npc[(int)p.ai[1]])).Length() < 1f, $"a sphere grows {(at - At(Main.npc[(int)p.ai[1]])).Length():0.0} from the hand");
                        break;
                    case ProjectileID.PhantasmalEye:
                        eyes += first ? 1 : 0;
                        loose[i] = true;
                        found += to.Length() < 3f ? 1 : 0;
                        break;
                    case ProjectileID.MoonLeech:
                        tongue = MathF.Min(tongue, to.Length());
                        break;
                    case ProjectileID.PhantasmalDeathray:
                        Vector3 way = Vector3.Normalize(v);
                        Expect((at - At(parts[2])).Length() < 2.5f, $"the ray starts {(at - At(parts[2])).Length():0.0} from its eye");
                        float past = Vector3.Dot(to, way);
                        if (past > 0f && past < p.localAI[1] / 16f && (to - way * past).Length() < 1.5f)
                            swept++;
                        break;
                }
            }
            foreach (NPC n in Main.npc)
                if (n.active && n.type == NPCID.MoonLordLeechBlob && n.ai[2] == 80f)
                {
                    drunk++;
                    Vector3 mouth = At(parts[2]) - Vector3.Up * 13.5f;
                    Expect((At(n) - mouth).Length() < (Me - mouth).Length() * 0.2f, $"a blob is {(At(n) - mouth).Length():0.0} from the mouth");
                }
        }
        Console.WriteLine($"  {bolts} bolts, {thrown} spheres thrown, {eyes} eyes near for {found} ticks, tongue as near as {tongue:0.0}, swept for {swept} ticks, {drunk} blobs, healed to {parts[2].lifeMax - parts[2].life}");
        Expect(bolts >= 10 && thrown >= 10 && eyes >= 14 && found > 10, $"{bolts} bolts, {thrown} spheres, {eyes} eyes, near for {found} ticks");
        Expect(tongue < 1f && drunk > 0 && parts[2].lifeMax - parts[2].life < 5000, $"the tongue comes as near as {tongue:0.0}, {drunk} blobs");
        Expect(swept > 3, $"the ray is on the player for {swept} ticks");
    }

    // Each part it loses goes on as an eye that hunts the player; without them its core lies open, and
    // it takes vanilla's ten seconds to die.
    private static void MoonDies()
    {
        NPC core = Rise(true, Home);
        foreach (NPC part in MoonParts(core))
        {
            part.dontTakeDamage = false;
            part.StrikeInstantKill();
            Expect(part.active && part.ai[0] == -2f, $"NPC {part.type} is not open");
        }
        NPC[] eyes = Main.npc.Where(n => n.active && n.type == NPCID.MoonLordFreeEye).ToArray();
        Expect(eyes.Length == 3, $"{eyes.Length} loose eyes");
        int hurt = 0, swept = 0;
        float near = float.MaxValue;
        for (int t = 0; t < 1400; t++)
        {
            Heal();
            Tick();
            hurt = Math.Max(hurt, Touch());
            foreach (NPC eye in eyes)
            {
                near = MathF.Min(near, (At(eye) - Me).Length());
                Expect((At(eye) - Me).Length() < 90f, $"an eye is {(At(eye) - Me).Length():0} away");
            }
            foreach (Projectile p in Main.projectile)
                if (p.active && p.type == ProjectileID.PhantasmalDeathray)
                {
                    Vector3 to = Me - ShotAt(p), way = Vector3.Normalize(new Vector3(p.velocity.X, -p.velocity.Y, Projectile3D.GetVz(p)));
                    float past = Vector3.Dot(to, way);
                    swept += past > 0f && (to - way * past).Length() < 1f ? 1 : 0;
                }
        }
        Console.WriteLine($"  loose eyes come as near as {near:0.0}, hit for {hurt}, their rays are on the player for {swept} ticks");
        Expect(near < 3f && hurt > 0 && swept > 0, $"loose eyes: near {near:0.0}, hit for {hurt}, rays on the player for {swept} ticks");
        Expect(core.ai[0] == 1f && !core.dontTakeDamage, $"its core is not open: {core.ai[0]}");
        core.StrikeInstantKill();
        Expect(core.ai[0] == 2f, "it does not start to die");
        for (int t = 0; t < 598; t++) // then it bursts into vanilla's pictures, which are not loaded here
            Tick();
        Expect(core.active && core.ai[1] == 598f && !Main.npc.Any(n => n.active && n.type == NPCID.MoonLordFreeEye), $"it is dying for {core.ai[1]} ticks");
    }
}
