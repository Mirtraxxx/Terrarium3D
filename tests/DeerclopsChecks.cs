using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameContent.ItemDropRules;
using Terraria.ID;

namespace Terrarium3D.Tests;

// Deerclops through the game's own code, the same fight in vanilla 2D and in 3D. Nothing it
// chooses is random, so with the player standing still both must go through the same states.
public static class DeerclopsChecks
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private const int FloorY = 150; // MovementChecks.Flat
    private const int Px = 160;
    private const int Life = 100000;
    private const float HalfHeight = 154f / 32f;

    private static Hook hit, chat, names;
    private static Player player;
    private static bool threeD;
    private static readonly List<string> Failed = new();
    private static float Home => World3D.HomeZ + 0.5f;
    private static Player3D Body => TerrariumSystem.Player;

    private delegate bool CanHitOrig(NPC npc, Player target, ref int slot);
    private delegate bool CanHit(CanHitOrig orig, NPC npc, Player target, ref int slot);

    public static void Run()
    {
        SyntheticWorld.Build();
        int mode = Main.GameMode;
        bool downed = NPC.downedDeerclops;
        Main game = Main.instance;
        Failed.Clear();
        try
        {
            Main.instance = Shaken();
            World();
            foreach (bool expert in new[] { false, true })
            {
                foreach (float distance in new[] { 5f, 24f, 45f })
                    Same(expert, distance, 0, 1100);
                foreach (int state in new[] { 2, 3, 5 }) // rubble and screams, rare in those
                    Same(expert, 14f, state, 100);
            }
            FarAway();
            Committed();
            HitDepth();
            HandsFromAllSides();
            Terrain();
            GoesHome();
            Vanishes();
            Toggle();
            OthersUntouched();
            Killed();
            Drawing();
        }
        finally
        {
            RangedChecks.Mode(false);
            Main.GameMode = mode;
            NPC.downedDeerclops = downed;
            Main.instance = game;
            if (player != null) (player.dead, player.ZoneSnow) = (false, false);
            Empty();
            Enemy3D.Reset();
            World3D.Reset();
        }
        Checks.Assert(Failed.Count == 0, $"{Failed.Count} broken:\n  " + string.Join("\n  ", Failed));
    }

    // Its attacks shake the screen through the game object, which no check has.
    private static Main Shaken()
    {
        var game = (Main)RuntimeHelpers.GetUninitializedObject(typeof(Main));
        GC.SuppressFinalize(game);
        FieldInfo shakes = typeof(Main).GetField("CameraModifiers", Any);
        shakes.SetValue(game, Activator.CreateInstance(shakes.FieldType));
        return game;
    }

    private static void Expect(bool ok, string what)
    {
        if (!ok) Failed.Add(what);
    }

    // `pit`, in tiles, is dug through every layer but the 2D map's.
    private static void World(Rectangle pit = default)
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
        ContentSamples.NpcBestiaryCreditIdsByNpcNetIds[NPCID.Deerclops] = "Deerclops";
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
        for (int x = pit.Left; x < pit.Right; x++)
            for (int y = pit.Top; y < pit.Bottom; y++)
                for (int z = 0; z < World3D.Depth; z++)
                    if (Math.Abs(z - World3D.HomeZ) > 4)
                    {
                        xs.Add(x); ys.Add(y); zs.Add(z);
                    }
        World3D.ImportOverrides(xs.ToArray(), ys.ToArray(), zs.ToArray(), new ushort[xs.Count]);
        // Off the 2D map's layer the ground has dips, which it steps into: level them.
        for (int x = Px - 50; x <= Px + 50; x++)
            for (int z = 0; z < World3D.Depth; z++)
                if (!pit.Contains(x, FloorY) && !World3D.IsSolid(x, FloorY, z))
                    World3D.PlaceBlock(x, FloorY, z, TileID.Stone);
    }

    private static void Empty()
    {
        foreach (NPC n in Main.npc) n.active = false;
        foreach (Projectile p in Main.projectile) p.active = false;
        foreach (Item i in Main.item) i.active = false;
    }

    private static void Fresh(bool in3D, float playerZ, bool expert = false)
    {
        Empty();
        Enemy3D.Reset();
        Main.rand = new Terraria.Utilities.UnifiedRandom(5);
        Main.GameMode = expert ? GameModeID.Expert : GameModeID.Normal;
        player.ZoneSnow = true;
        player.dead = false;
        Array.Clear(player.buffType, 0, player.buffType.Length);
        Array.Clear(player.buffTime, 0, player.buffTime.Length);
        threeD = in3D;
        RangedChecks.Mode(in3D);
        Stand(new Vector3(Px + 0.5f, -FloorY, in3D ? playerZ : Home));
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
        player.velocity = Vector2.Zero;
        player.immune = false;
        player.immuneTime = 0;
        Array.Clear(player.hurtCooldowns, 0, player.hurtCooldowns.Length);
    }

    // `offset` in tiles from the player's feet to its own.
    private static NPC Spawn(Vector3 offset, float state = 0f)
    {
        Vector3 at = Body.Position + offset;
        int i = (int)typeof(Enemy3D).GetMethod("SpawnStamped", Any).Invoke(null, new object[]
            { (int)NPCID.Deerclops, new Vector2(at.X * 16f, -at.Y * 16f), at.Z });
        Checks.Assert(i >= 0, "fixture: could not spawn Deerclops");
        Main.npc[i].ai[0] = state;
        Main.npc[i].direction = offset.X > 0f ? -1 : 1; // 2D has none yet when it starts in an attack
        Main.npc[i].playerInteraction[0] = true; // Expert's hands come for who has hurt it
        return Main.npc[i];
    }

    private static void Tick()
    {
        Body.SyncToTerraria(player);
        for (int i = 0; i < Main.maxNPCs; i++)
            if (Main.npc[i].active)
                Main.npc[i].UpdateNPC(i);
        if (threeD)
            Enemy3D.Update(1f / 60f, Body);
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
    private static Vector3 At(Projectile p) => new(p.Center.X / 16f, -p.Center.Y / 16f, threeD ? Projectile3D.GetZ(p) : Home);
    private static Vector3 Way(Projectile p) => new(p.velocity.X, -p.velocity.Y, threeD ? Projectile3D.GetVz(p) : 0f);
    private static Vector3 Me => Body.Position + Vector3.Up * (Player.defaultHeight / 32f);
    private static float Level(Vector3 v) => MathF.Sqrt(v.X * v.X + v.Z * v.Z);
    private static Vector3 Bearing(float degrees) => new(MathF.Cos(MathHelper.ToRadians(degrees)), 0f, MathF.Sin(MathHelper.ToRadians(degrees)));
    private static IEnumerable<Projectile> Shots(int type) => Main.projectile.Where(p => p.active && p.type == type);

    // Made this tick: vanilla's lifetimes, one update old. Slots and identities are used again.
    private static bool New(Projectile p) => p.active && p.timeLeft == p.type switch
    {
        ProjectileID.DeerclopsIceSpike => 3599,
        ProjectileID.DeerclopsRangedProjectile => 219,
        ProjectileID.InsanityShadowHostile => 299,
        _ => -1,
    };

    private static object Field(NPC n, string name)
    {
        object s = ((Array)typeof(Enemy3D).GetField("States", Any).GetValue(null)).GetValue(n.whoAmI);
        return s.GetType().GetField(name).GetValue(s);
    }

    private static Vector3 Facing(NPC n)
    {
        if (!threeD) return new Vector3(n.direction, 0f, 0f);
        float yaw = (float)Field(n, "Yaw");
        return new Vector3(-MathF.Sin(yaw), 0f, -MathF.Cos(yaw));
    }

    // ---- the whole fight against vanilla ----

    private sealed class Fight
    {
        public readonly List<(int State, int Tick)> States = new();
        public readonly List<float> Distance = new(), Height = new();
        // Spikes and rubble: how far from it along the ground, at birth.
        public readonly List<float> Spikes = new(), Rubble = new();
        public int Hands, SpikeDamage, RubbleDamage, HandDamage;
        public float OffLine; // the farthest a spike or a rock was born from its facing line

        public override string ToString()
            => string.Join(" ", States.Select(s => $"{s.State}@{s.Tick}"))
                + $"; {Spikes.Count} spikes, {Rubble.Count} rocks, {Hands} hands";
    }

    private static Fight Watch(bool in3D, bool expert, float distance, float degrees, int state, int ticks)
    {
        Fresh(in3D, Home + 10f, expert);
        NPC deer = Spawn(Bearing(degrees) * distance, state);
        var f = new Fight();
        for (int t = 0; t < ticks; t++)
        {
            Heal();
            player.ClearBuff(BuffID.Slow);
            Tick();
            if (f.States.Count == 0 || f.States[^1].State != (int)deer.ai[0])
                f.States.Add(((int)deer.ai[0], t));
            Vector3 from = At(deer);
            f.Distance.Add(Level(Me - from));
            f.Height.Add(from.Y + FloorY - HalfHeight);
            foreach (Projectile p in Main.projectile)
            {
                if (!New(p)) continue;
                Vector3 off = At(p) - from, face = Facing(deer);
                float along = off.X * face.X + off.Z * face.Z;
                if (p.type == ProjectileID.InsanityShadowHostile)
                {
                    f.Hands++;
                    f.HandDamage = Math.Max(f.HandDamage, p.damage);
                    continue;
                }
                if (p.type == ProjectileID.DeerclopsIceSpike)
                {
                    f.Spikes.Add(along);
                    f.SpikeDamage = p.damage;
                }
                else if (p.type == ProjectileID.DeerclopsRangedProjectile)
                {
                    f.Rubble.Add(along);
                    f.RubbleDamage = p.damage;
                }
                else
                    continue;
                f.OffLine = MathF.Max(f.OffLine, Level(off - face * along));
            }
        }
        return f;
    }

    private static void Same(bool expert, float distance, int state, int ticks)
    {
        string label = $"{(expert ? "Expert" : "Normal")} from {distance} tiles, state {state}";
        Fight flat = Watch(false, expert, distance, 0f, state, ticks);
        Console.WriteLine($"  {label}\n    2D      {flat}");
        Expect(state switch { 0 => flat.Spikes.Count > 0, 2 => flat.Rubble.Count > 0, 5 => flat.Hands > 0, _ => true },
            $"{label}: vanilla made nothing to compare");
        foreach (float degrees in new[] { 0f, 270f, 315f, 200f })
        {
            Fight deep = Watch(true, expert, distance, degrees, state, ticks);
            Console.WriteLine($"    3D {degrees,3:0}° {deep}");
            string at = $"{label}, {degrees:0}°";
            bool states = flat.States.Count == deep.States.Count
                && flat.States.Zip(deep.States).All(p => p.First.State == p.Second.State && Math.Abs(p.First.Tick - p.Second.Tick) <= 3);
            Expect(states, $"{at}: states {deep}, vanilla {flat}");
            float apart = flat.Distance.Zip(deep.Distance).Max(p => MathF.Abs(p.First - p.Second));
            float higher = flat.Height.Zip(deep.Height).Max(p => MathF.Abs(p.First - p.Second));
            Expect(apart < 0.8f, $"{at}: {apart:0.00} tiles off vanilla's distance to the player");
            Expect(higher < 0.6f, $"{at}: {higher:0.00} tiles off vanilla's height");
            Expect(flat.Hands == deep.Hands && flat.HandDamage == deep.HandDamage,
                $"{at}: {deep.Hands} hands of {deep.HandDamage}, vanilla {flat.Hands} of {flat.HandDamage}");
            Expect(flat.SpikeDamage == deep.SpikeDamage && flat.RubbleDamage == deep.RubbleDamage,
                $"{at}: damage {deep.SpikeDamage}/{deep.RubbleDamage}, vanilla {flat.SpikeDamage}/{flat.RubbleDamage}");
            foreach (var (what, v, d) in new[] { ("spikes", flat.Spikes, deep.Spikes), ("rocks", flat.Rubble, deep.Rubble) })
                Expect(v.Count == d.Count && v.Zip(d).All(p => MathF.Abs(p.First - p.Second) < 1.3f),
                    $"{at}: {what} at {string.Join(" ", d.Select(x => x.ToString("0")))}, vanilla {string.Join(" ", v.Select(x => x.ToString("0")))}");
            Expect(deep.OffLine < 1.1f, $"{at}: a spike or a rock {deep.OffLine:0.0} tiles off its line");
        }
    }

    // ---- what only 3D has ----

    // Vanilla's distance rules, along depth.
    private static void FarAway()
    {
        // Past 450 px nothing hurts it; back within, it can be hurt again.
        Fresh(true, World3D.Depth - 4f);
        NPC deer = Spawn(new Vector3(0f, 0f, -40f));
        for (int t = 0; t < 32; t++) { Heal(); Tick(); }
        Expect(deer.dontTakeDamage, $"{Level(At(deer) - Me):0} tiles away in depth and it can be hurt");
        Stand(new Vector3(Body.Position.X, Body.Position.Y, At(deer).Z + 15f));
        for (int t = 0; t < 32; t++) { Heal(); Tick(); }
        Expect(!deer.dontTakeDamage, "near again and it cannot be hurt");
        // Its scream slows within 800 px, not past them.
        foreach (float gap in new[] { 45f, 55f })
        {
            if (gap + 5f > World3D.Depth) continue;
            Fresh(true, World3D.Depth - 2f);
            deer = Spawn(new Vector3(0f, 0f, -gap), 3f);
            for (int t = 0; t < 60; t++) { Heal(); Tick(); }
            Expect(player.HasBuff(BuffID.Slow) == gap < 50f, $"a scream from {gap} layers away: slowed {player.HasBuff(BuffID.Slow)}");
        }
    }

    // Sidestepping an attack: the spikes keep the line they began on, whatever the bearing.
    private static void Committed()
    {
        foreach (float degrees in new[] { 0f, 90f, 140f })
        {
            Fresh(true, Home);
            NPC deer = Spawn(Bearing(degrees) * 5f);
            for (int t = 0; t < 200 && deer.ai[0] != 1f; t++) { Heal(); Tick(); }
            Expect(deer.ai[0] == 1f, $"sidestep {degrees}°: it never struck");
            Vector3 line = Facing(deer), aside = Vector3.Cross(line, Vector3.Up);
            Stand(Body.Position + aside * 5f);
            int hurt = 0, spikes = 0;
            float bend = 1f;
            while (deer.ai[0] == 1f)
            {
                Heal();
                Tick();
                hurt = Math.Max(hurt, Math.Max(Life - player.statLife, Touch()));
                bend = MathF.Min(bend, Vector3.Dot(line, Facing(deer)));
                spikes += Shots(ProjectileID.DeerclopsIceSpike).Count(New);
            }
            Expect(hurt == 0 && bend > 0.999f && spikes == 20, $"sidestep {degrees}°: hurt {hurt}, bend {bend:0.00}, {spikes} spikes");
            for (int t = 0; t < 30; t++) { Heal(); Tick(); }
            Expect(Vector3.Dot(Facing(deer), Vector3.Normalize(Me - At(deer))) > 0.9f || deer.ai[0] != 0f, "it never turned back to the player");
        }
    }

    private static int Attacked(Vector3 offset, int state, Vector3 step, int only)
    {
        Fresh(true, Home);
        NPC deer = Spawn(offset);
        for (int t = 0; t < 3; t++) { Heal(); Tick(); } // to the ground, turned to the player
        deer.ai[0] = state;
        deer.ai[1] = 0f;
        Stand(Body.Position + step);
        int hurt = 0;
        for (int t = 0; t < 200; t++)
        {
            Heal();
            Tick();
            if (deer.ai[0] != state) deer.active = false; // only this attack
            foreach (Projectile p in Main.projectile)
                if (p.type != only) p.active = false;
            hurt = Math.Max(hurt, Life - player.statLife);
            if (deer.ai[0] != state && !Shots(only).Any()) break;
        }
        return hurt;
    }

    private static void HitDepth()
    {
        // Spikes and rubble hurt along their line, along depth as along X, and not beside it.
        foreach (float degrees in new[] { 0f, 90f, 45f })
        {
            Vector3 aside = Vector3.Cross(Bearing(degrees), Vector3.Up);
            int spike = Attacked(Bearing(degrees) * 9f, 1, Vector3.Zero, ProjectileID.DeerclopsIceSpike);
            int past = Attacked(Bearing(degrees) * 9f, 1, aside * 3f, ProjectileID.DeerclopsIceSpike);
            Expect(spike > 0 && past == 0, $"spikes from {degrees}°: {spike} on their line, {past} three tiles beside it");
            int rock = Attacked(Bearing(degrees) * 9f, 2, Vector3.Zero, ProjectileID.DeerclopsRangedProjectile);
            past = Attacked(Bearing(degrees) * 9f, 2, aside * 4f, ProjectileID.DeerclopsRangedProjectile);
            Expect(rock > 0 && past == 0, $"rubble from {degrees}°: {rock} on its line, {past} four tiles beside it");
        }

        // Its body: vanilla's box is 74 px high from the top, so one passes under it.
        Fresh(true, Home);
        NPC deer = Spawn(Vector3.Zero);
        Tick();
        Expect(Touch() == 0, "its legs hurt; in vanilla they do not");
        float reach = 60f / 32f + Player3D.HalfWidth;
        Stand(Body.Position + Vector3.Up * 5f);
        Expect(Touch() > 0, "its body does not hurt");
        Vector3 inside = Body.Position;
        Stand(inside + Vector3.UnitZ * (reach + 0.2f));
        Expect(Touch() == 0, $"its body hurts from {reach + 0.2f:0.0} layers away");
        Stand(inside + Vector3.UnitZ * (reach - 0.2f));
        Expect(Touch() > 0, $"its body does not hurt from {reach - 0.2f:0.0} layers away");

        // The claws reach 42 to 106 px ahead, on the frame they land, whichever way it faces.
        foreach (float degrees in new[] { 0f, 90f, 215f })
        {
            Fresh(true, Home);
            deer = Spawn(Bearing(degrees) * 5f);
            for (int t = 0; t < 200 && deer.ai[0] != 1f; t++) { Heal(); Tick(); }
            Vector3 ahead = Facing(deer), under = new(At(deer).X, -FloorY, At(deer).Z);
            deer.frame.Y = 15;
            foreach (var (along, aside, hurts) in new[] { (5f, 0f, true), (-5f, 0f, false), (5f, 3.5f, false), (8.5f, 0f, false) })
            {
                Stand(under + ahead * along + Vector3.Cross(ahead, Vector3.Up) * aside);
                Expect(Touch() > 0 == hurts, $"claws facing {degrees}°, {along} ahead and {aside} aside: hurts {!hurts}");
            }
            deer.frame.Y = 14;
            Stand(under + ahead * 5f);
            Expect(Touch() == 0, "the claws hurt before they land");
        }
    }

    // The scream's hands: around the player in depth too, homing on them, and they hurt.
    private static void HandsFromAllSides()
    {
        int hands = 0, hurt = 0, passed = 0;
        float deepest = 0f, widest = 0f;
        for (int seed = 0; seed < 12; seed++)
        {
            Fresh(true, Home);
            Main.rand = new Terraria.Utilities.UnifiedRandom(seed);
            NPC deer = Spawn(new Vector3(20f, 0f, 0f), 5f);
            for (int t = 0; t < 30; t++) { Heal(); Tick(); }
            var mine = Shots(ProjectileID.InsanityShadowHostile).ToArray();
            hands += mine.Length;
            deer.active = false;
            var closest = new float[mine.Length];
            Array.Fill(closest, float.MaxValue);
            foreach (Projectile p in mine)
            {
                deepest = MathF.Max(deepest, MathF.Abs(At(p).Z - Me.Z));
                widest = MathF.Max(widest, MathF.Abs(At(p).X - Me.X));
                Expect(Enemy3D.IsPlacedHand(p), "a hand has no plane");
            }
            for (int t = 0; t < 180; t++)
            {
                Heal();
                Tick();
                hurt = Math.Max(hurt, Life - player.statLife);
                for (int i = 0; i < mine.Length; i++)
                    if (mine[i].active) closest[i] = MathF.Min(closest[i], Vector3.Distance(At(mine[i]), Me));
            }
            passed += closest.Count(c => c < 3f);
        }
        Expect(hands == 72 && hurt > 0, $"{hands} hands of 72, hurting {hurt}");
        Expect(deepest > 8f && widest > 8f, $"hands start up to {widest:0.0} tiles away in X and {deepest:0.0} in depth");
        Expect(passed > hands * 3 / 4, $"only {passed} of {hands} hands came to the player");
        Console.WriteLine($"  hands: {hands}, {passed} reach the player, from up to {deepest:0.0} layers and {widest:0.0} tiles; damage {hurt}");
    }

    // Ground that is only there off the 2D map's layer: a step, a wall and a pit.
    private static void Terrain()
    {
        float z = Home + 14f;
        void Fill(int from, int to, int top, int bottom)
        {
            for (int x = from; x <= to; x++)
                for (int y = top; y <= bottom; y++)
                    for (int k = (int)z - 6; k <= (int)z + 6; k++)
                        World3D.PlaceBlock(x, y, k, TileID.Stone);
        }
        foreach (var (name, from, to, top, bottom, solid) in new[]
        {
            ("step", Px + 6, Px + 40, FloorY - 3, FloorY - 1, true),
            ("wall", Px + 10, Px + 11, FloorY - 14, FloorY - 1, true),
            ("pit", Px + 8, Px + 13, FloorY, FloorY + 4, false),
        })
        {
            World(solid ? default : new Rectangle(from, top, to - from + 1, bottom - top + 1));
            if (solid) Fill(from, to, top, bottom);
            Fresh(true, z);
            NPC deer = Spawn(new Vector3(22f, solid && name == "step" ? 3f : 0f, 0f));
            float drift = 0f;
            int buried = 0;
            for (int t = 0; t < 900 && deer.ai[0] != 1f; t++)
            {
                Heal();
                player.AddBuff(BuffID.Slow, 9999);
                Tick();
                drift = MathF.Max(drift, MathF.Abs(At(deer).Z - z));
                Vector3 feet = At(deer) - Vector3.Up * (HalfHeight - 0.1f);
                buried = World3D.IsSolid((int)feet.X, (int)MathF.Floor(-feet.Y - 1f), (int)feet.Z) ? buried + 1 : 0;
            }
            Expect(deer.ai[0] == 1f, $"{name}: it never came to the player ({Level(At(deer) - Me):0.0} tiles away, state {deer.ai[0]})");
            Expect(buried < 60, $"{name}: {buried} ticks under the ground");
            Expect(drift < 0.5f, $"{name}: it drifted {drift:0.0} layers");
        }
        // Spikes come out of the ground of their own column, not of the 2D map's.
        World();
        Fill(Px - 20, Px + 20, FloorY - 4, FloorY - 1);
        Fresh(true, z);
        Stand(new Vector3(Px + 0.5f, -FloorY + 4, z));
        NPC raised = Spawn(new Vector3(6f, 0f, 0f), 1f);
        int seen = 0;
        for (int t = 0; t < 50; t++)
        {
            Heal();
            Tick();
            foreach (Projectile p in Shots(ProjectileID.DeerclopsIceSpike))
            {
                seen++;
                Expect(MathF.Abs(At(p).Y - (-FloorY + 4.5f)) < 0.1f, $"a spike at height {At(p).Y + FloorY:0.0} over ground 4 high");
            }
        }
        Expect(seen > 0, "no spikes on raised ground");
        World();
    }

    // Player dead or gone from the snow: back to where it came from, in depth too.
    private static void GoesHome()
    {
        var steps = new List<string>();
        foreach (bool in3D in new[] { false, true })
        {
            Fresh(in3D, Home + 20f);
            NPC deer = Spawn(in3D ? new Vector3(0f, 0f, -45f) : new Vector3(45f, 0f, 0f));
            for (int t = 0; t < 240; t++) { Heal(); player.AddBuff(BuffID.Slow, 9999); Tick(); }
            Vector3 start = in3D ? new Vector3(Px + 0.5f, 0f, Home - 25f) : new Vector3(Px + 45.5f, 0f, Home);
            float far = Level(At(deer) - start);
            player.dead = true;
            int left = -1, back = -1;
            for (int t = 0; t < 1200 && back < 0; t++)
            {
                Tick();
                if (left < 0 && deer.ai[0] == 6f) left = t;
                if (Level(At(deer) - start) < 13f && deer.ai[0] == 6f) back = t;
            }
            steps.Add($"{far:0} tiles away, leaves at {left}, home at {back}");
            Expect(left >= 0 && back >= 0, $"{(in3D ? "3D" : "2D")}: {steps[^1]}, now {Level(At(deer) - start):0.0} tiles from it in state {deer.ai[0]}");

            // Too far from home for too long: it teleports there.
            deer.ai[0] = 7f;
            deer.ai[1] = 0f;
            Vector3 other = in3D ? new Vector3(Px + 30f, 0f, Home + 10f) : new Vector3(Px - 30f, 0f, Home);
            deer.position.X = other.X * 16f - deer.width / 2f;
            if (in3D)
            {
                Enemy3D.Resume();
                Array all = (Array)typeof(Enemy3D).GetField("States", Any).GetValue(null);
                object s = all.GetValue(deer.whoAmI);
                FieldInfo pos = s.GetType().GetField("Pos");
                var p = (Vector3)pos.GetValue(s);
                p.Z = other.Z;
                pos.SetValue(s, p);
                all.SetValue(s, deer.whoAmI);
            }
            for (int t = 0; t < 42; t++) Tick();
            Expect(Level(At(deer) - start) < 1.2f, $"{(in3D ? "3D" : "2D")}: teleported {Level(At(deer) - start):0.0} tiles from home");
            player.dead = false;
        }
        Console.WriteLine($"  going home: 2D {steps[0]}; 3D {steps[1]}");
    }

    private static void Vanishes()
    {
        var gone = new int[2];
        foreach (bool in3D in new[] { false, true })
        {
            Fresh(in3D, Home + 14f);
            NPC deer = Spawn(in3D ? new Vector3(0f, 0f, -20f) : new Vector3(20f, 0f, 0f));
            for (int t = 0; t < 5; t++) { Heal(); Tick(); }
            player.dead = true;
            deer.timeLeft = 0;
            for (int t = 0; t < 300 && deer.active; t++) { Tick(); gone[in3D ? 1 : 0]++; }
            Expect(!deer.active, $"{(in3D ? "3D" : "2D")}: player dead and its time is up, but it stays in state {deer.ai[0]}");
            player.dead = false;
        }
        Expect(gone[0] == gone[1] && !NPC.downedDeerclops, $"vanished after {gone[1]} ticks, vanilla {gone[0]}; downed {NPC.downedDeerclops}");
    }

    // 3D off and on again while it walks along depth and in the middle of an attack.
    private static void Toggle()
    {
        Fresh(true, Home + 14f);
        NPC deer = Spawn(new Vector3(1f, 0f, -20f));
        for (int t = 0; t < 40; t++) { Heal(); Tick(); }
        float z = At(deer).Z;
        int life = deer.life -= 100;
        threeD = false;
        RangedChecks.Mode(false);
        var flat = new HashSet<int>();
        for (int t = 0; t < 600; t++) { Heal(); Tick(); flat.Add((int)deer.ai[0]); }
        Expect(flat.Count > 1 && deer.life == life && !deer.dontTakeDamage, $"to 2D: states {string.Join(" ", flat)}, life {deer.life}");
        Vector2 at = deer.Center;
        Vector2 home = new(deer.ai[2], deer.ai[3]);
        threeD = true;
        RangedChecks.Mode(true);
        Enemy3D.Resume();
        Heal();
        Tick();
        Expect(Vector2.Distance(at, deer.Center) < 20f && MathF.Abs(At(deer).Z - z) < 1f,
            $"to 3D: moved {Vector2.Distance(at, deer.Center):0} px, depth {At(deer).Z:0.0} was {z:0.0}");
        var deep = new HashSet<int>();
        for (int t = 0; t < 900; t++) { Heal(); Tick(); deep.Add((int)deer.ai[0]); }
        Expect(deep.Contains(1) && Level(At(deer) - Me) < 12f, $"to 3D: states {string.Join(" ", deep)}, {Level(At(deer) - Me):0.0} tiles away");
        Expect(home == new Vector2(deer.ai[2], deer.ai[3]) && deer.homeTileX == (int)home.X, "it forgot its home");
    }

    // The hooks are for its own shots only.
    private static void OthersUntouched()
    {
        Fresh(true, Home + 10f);
        var other = new NPC();
        other.SetDefaults(NPCID.Zombie);
        Projectile.RandomizeInsanityShadowFor(player, true, out Vector2 at, out Vector2 way, out float a, out float b);
        Projectile p = Main.projectile[Projectile.NewProjectile(new EntitySource_Parent(other), at, way,
            ProjectileID.InsanityShadowHostile, 10, 0f, 0, a, b)];
        Expect(!Enemy3D.IsPlacedHand(p) && p.Center == at, "a hand Deerclops did not make got one of its planes");
        Expect(Collision.SolidCollision(new Vector2(Px * 16, FloorY * 16 + 4), 16, 8, true)
            && !Collision.SolidCollision(new Vector2(Px * 16, FloorY * 16 - 64), 16, 8, true), "collision outside its AI changed");
    }

    private static int Use(NPC deer, int weapon)
    {
        var item = new Item();
        item.SetDefaults(weapon);
        player.inventory[player.selectedItem] = item;
        player.inventory[54].SetDefaults(ItemID.WoodenArrow);
        player.inventory[54].stack = 999;
        player.statMana = player.statManaMax2 = 200;
        Melee3D.Reset();
        RangedMagic3D.Reset();
        Vector3 at = Enemy3D.GetWorldCenter(deer);
        Stand(new Vector3(at.X, at.Y - 1.5f, at.Z + deer.width / 32f + (weapon == ItemID.NightsEdge ? 1.2f : 7f)));
        Vector3 eye = Body.Position + Vector3.Up * 1.5f, aim = Vector3.Normalize(at - eye);
        int life = deer.life;
        if (!Melee3D.TryAttack(player, Body, eye, aim, out _))
            WeaponShots.Use(player, Body, eye, aim);
        for (int t = 0; t < 90 && deer.active && deer.life == life; t++)
        {
            Headless.CoolImmunity();
            Melee3D.Update(1f / 60f, player, Body);
            WeaponShots.Tick(player, Body);
        }
        return life - Math.Max(0, deer.life);
    }

    private static void Killed()
    {
        NPC.downedDeerclops = false;
        Fresh(true, Home + 14f);
        NPC deer = Spawn(new Vector3(0f, 0f, -10f));
        for (int t = 0; t < 10; t++) { Heal(); Tick(); }
        deer.defense = 0;
        foreach (int weapon in new[] { (int)ItemID.NightsEdge, ItemID.WoodenBow, ItemID.WandofSparking })
            Expect(Use(deer, weapon) > 0, $"weapon {weapon} never hurt it");
        deer.dontTakeDamage = true;
        Expect(Use(deer, ItemID.NightsEdge) == 0, "hurt while nothing can hurt it");
        deer.dontTakeDamage = false;
        deer.life = 1;
        Expect(!NPC.downedDeerclops, "downed before the kill");
        Use(deer, ItemID.NightsEdge);
        Tick();
        int[] loot = Main.item.Take(Main.maxItems).Where(i => i.active).Select(i => i.type).ToArray();
        Expect(!deer.active && NPC.downedDeerclops, $"kill: active {deer.active}, downed {NPC.downedDeerclops}");
        Expect(loot.Length > 0, "it dropped nothing");
        NPC.downedDeerclops = false;
    }

    // ---- drawing ----

    private static void Drawing()
    {
        var quad = new VertexPositionColorTexture[12];
        const int width = 1100, height = 1200; // five by five; the real sheet does not ship with tModLoader
        foreach (float degrees in new[] { 0f, 90f, 215f })
        {
            Fresh(true, Home);
            NPC deer = Spawn(Bearing(degrees) * 20f);
            for (int t = 0; t < 20; t++) { Heal(); Tick(); }
            Vector3 face = Facing(deer), feet = Enemy3D.GetWorldBottom(deer);
            deer.frame.Y = 13;
            Rectangle frame = Enemy3D.DeerclopsFrame(deer, width, height);
            Expect(frame.X == width / 5 * 2 && frame.Y == height / 5 * 3, $"frame 13 at {frame}");
            foreach (float up in new[] { 0f, 10f, 60f })
                for (int around = 5; around < 360; around += 30)
                {
                    Vector3 eye = feet + Bearing(around) * 9f + Vector3.Up * (5f + up);
                    Vector3 right = Renderer3D.BillboardRight(Vector3.Normalize(feet - eye));
                    Enemy3D.DeerclopsQuad(deer, right, eye, frame, width, height, Color.White, Vector2.Zero, quad);
                    Vector3 across = quad[1].Position - quad[0].Position, tall = quad[2].Position - quad[1].Position;
                    string from = $"facing {degrees}°, camera {around}°/{up}";
                    Expect(MathF.Abs(across.Length() - frame.Width / 16f) < 0.01f && MathF.Abs(tall.Length() - frame.Height / 16f) < 0.01f,
                        $"{from}: {across.Length():0.0} x {tall.Length():0.0} tiles");
                    // Its feet stay on the ground under it, however it leans or is mirrored.
                    float lowest = MathF.Min(quad[0].Position.Y, quad[2].Position.Y);
                    Expect(MathF.Abs(lowest - feet.Y) < 0.3f && tall.Y > 0f, $"{from}: feet {lowest - feet.Y:0.00} tiles off the ground");
                    bool looksRight = quad[0].TextureCoordinate.X < quad[1].TextureCoordinate.X;
                    float side = Vector3.Dot(face, right);
                    if (MathF.Abs(side) > 0.15f)
                        Expect(looksRight == side > 0f, $"{from}: looks the wrong way");
                    float anchor = Vector3.Dot(feet - quad[0].Position, right);
                    Expect(MathF.Abs(anchor - (looksRight ? 106f : frame.Width - 106f) / 16f) < 0.01f, $"{from}: stands {anchor:0.0} tiles from its edge");
                }
        }

        // Spikes lie along their way from any side, and are never a sliver seen end-on.
        Fresh(true, Home);
        NPC striker = Spawn(new Vector3(0f, 0f, 6f), 1f);
        for (int t = 0; t < 55; t++) { Heal(); Tick(); }
        int drawn = 0;
        foreach (Projectile p in Shots(ProjectileID.DeerclopsIceSpike))
        {
            drawn++;
            Vector3 root = At(p), way = Vector3.Normalize(Way(p));
            Expect(p.scale > 0f && way.Y > 0f, $"spike of scale {p.scale} pointing {way}");
            for (int around = 0; around < 360; around += 45)
            {
                Vector3 eye = root + Bearing(around) * 12f + Vector3.Up * 2f;
                Vector3 right = Renderer3D.BillboardRight(Vector3.Normalize(root - eye));
                Enemy3D.SpikeQuad(p, right, eye, 240, 200, Color.White, quad);
                Vector3 along = quad[1].Position - quad[0].Position;
                Expect(Vector3.Dot(Vector3.Normalize(along), way) > 0.999f, $"spike seen from {around}°: lies along {along}, goes {way}");
            }
            Vector3 above = root + way * 30f;
            Enemy3D.SpikeQuad(p, Vector3.UnitX, above, 240, 200, Color.White, quad);
            Vector3 lies = Vector3.Normalize(quad[1].Position - quad[0].Position);
            Expect(MathF.Abs(Vector3.Dot(lies, way)) < 0.9f, "a spike seen end-on is a sliver");
        }
        Expect(drawn > 0, "no spikes to draw");

        // A hand points where it goes, in depth too, mirrored or not.
        int hands = 0;
        for (int seed = 0; seed < 6; seed++)
        {
            Fresh(true, Home);
            Main.rand = new Terraria.Utilities.UnifiedRandom(seed);
            Spawn(new Vector3(20f, 0f, 0f), 5f);
            for (int t = 0; t < 45; t++) { Heal(); Tick(); }
            foreach (Projectile p in Shots(ProjectileID.InsanityShadowHostile))
            {
                if (p.ai[0] is >= 180f and < 300f || Way(p).Length() < 0.5f) continue; // that one swings about a pivot
                hands++;
                Vector3 way = Vector3.Normalize(Way(p)), at = At(p);
                Vector3 eye = at + Vector3.Normalize(Vector3.Cross(way, new Vector3(0.3f, 0.8f, 0.5f))) * 12f;
                Enemy3D.HandQuad(p, Vector3.UnitX, eye, 60, 40, Color.White, Vector3.Zero, quad);
                Vector3 along = Vector3.Normalize(quad[1].Position - quad[0].Position);
                Expect(Vector3.Dot(along, way) > 0.99f, $"a hand points {along}, goes {way}");
            }
        }
        Expect(hands > 5, $"{hands} hands to draw");
    }
}
