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

// The Brain of Cthulhu and his Creepers through the game's own code (NPC.UpdateNPC,
// Player.Update_NPCCollision, the 3D weapons), as vanilla 2D and in 3D with the
// player off HomeZ. Vanilla times his teleports and charges by chance, so those are
// compared as averages over long fights.
public static class BrainChecks
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private const int FloorY = 150; // MovementChecks.Flat
    private const int Px = 160;
    private const int Life = 100000;

    private static Hook ai, hit, chat, names;
    private static Player player;
    private static bool threeD;
    private static long allocated; // by Enemy3D.Update
    private static readonly List<string> Failed = new();
    private static float Home => World3D.HomeZ + 0.5f;
    private static Player3D Body => TerrariumSystem.Player;

    public static void Run()
    {
        SyntheticWorld.Build(); // Main must be initialised before it is touched
        int mode = Main.GameMode;
        bool day = Main.dayTime, downed = NPC.downedBoss2, meteor = WorldGen.spawnMeteor;
        Failed.Clear();
        try
        {
            foreach (bool expert in new[] { false, true })
            {
                string label = expert ? "Expert" : "Normal";
                Swarm flat = Guarded(false, expert), deep = Guarded(true, expert);
                Console.WriteLine($"  {label} phase 1, 2D {flat}\n  {label} phase 1, 3D {deep}");
                Compare(label, flat, deep);
                Chase open = Opened(false, expert), wide = Opened(true, expert);
                Console.WriteLine($"  {label} phase 2, 2D {open}\n  {label} phase 2, 3D {wide}");
                Compare(label, open, wide);
            }
            Contact();
            Weapons();
            Knockback();
            Toggle();
            Leaves(dies: true);
            Leaves(dies: false);
            Vertices();
        }
        finally
        {
            Mode(false);
            Main.GameMode = mode;
            Main.dayTime = day;
            NPC.downedBoss2 = downed;
            WorldGen.spawnMeteor = meteor;
            NPC.crimsonBoss = -1;
            if (player != null) player.dead = player.ZoneCrimson = false;
            foreach (NPC n in Main.npc) n.active = false;
            foreach (Item i in Main.item) i.active = false;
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
        => typeof(TerrariumSystem).GetProperty("Active3D", Any).SetValue(null, threeD = on);

    private delegate bool CanHitOrig(NPC npc, Player target, ref int slot);
    private delegate bool CanHit(CanHitOrig orig, NPC npc, Player target, ref int slot);

    // The Brain as SpawnBoss makes him, 20 tiles up and to the side.
    private static NPC Setup(bool in3D, bool expert)
    {
        player = ProjectileChecks.Setup();
        for (int i = 1; i < Main.player.Length; i++)
            Main.player[i] = new Player { whoAmI = i };
        Type loader = typeof(Main).Assembly.GetType("Terraria.ModLoader.NPCLoader");
        foreach (FieldInfo field in loader.GetFields(Any))
            if (field.IsStatic && field.Name.StartsWith("Hook") && field.FieldType.IsArray && field.GetValue(null) == null)
                field.SetValue(null, Array.CreateInstance(field.FieldType.GetElementType(), 0));
        if (ai == null)
        {
            // No mod is loaded: call the mod's GlobalNPC where NPCLoader would.
            var global = new Enemy3DGlobalNPC();
            ai = new Hook(typeof(NPC).GetMethod("AI", Any), new Action<Action<NPC>, NPC>((orig, self) =>
            {
                if (global.PreAI(self))
                    orig(self);
            }));
            hit = new Hook(loader.GetMethod("CanHitPlayer", Any), new CanHit((CanHitOrig orig, NPC npc, Player target, ref int slot)
                => global.CanHitPlayer(npc, target, ref slot) && orig(npc, target, ref slot)));
            // Boss messages go to a chat window that needs fonts.
            names = new Hook(typeof(Lang).GetMethod("GetNPCNameValue", new[] { typeof(int) }),
                new Func<Func<int, string>, int, string>((_, _) => ""));
            chat = new Hook(typeof(Main).GetMethod("NewText", new[] { typeof(string), typeof(byte), typeof(byte), typeof(byte) }),
                new Action<Action<string, byte, byte, byte>, string, byte, byte, byte>((_, _, _, _, _) => { }));
        }
        Main.BestiaryTracker ??= new Terraria.GameContent.Bestiary.BestiaryUnlocksTracker();
        foreach (int type in new[] { (int)NPCID.BrainofCthulhu, NPCID.Creeper }) // kills are recorded by these ids
            Terraria.ID.ContentSamples.NpcBestiaryCreditIdsByNpcNetIds[type] = "Brain";
        if (Main.ItemDropSolver == null)
        {
            var drops = new ItemDropDatabase();
            drops.Populate();
            Main.ItemDropsDB = drops;
            Main.ItemDropSolver = new ItemDropResolver(drops);
        }
        var xs = new List<int>(); var ys = new List<int>(); var zs = new List<int>();
        for (int x = 105; x <= 215; x++)
            for (int y = FloorY - 45; y < FloorY; y++)
                for (int z = 1; z < World3D.Depth - 1; z++)
                {
                    xs.Add(x); ys.Add(y); zs.Add(z);
                }
        World3D.ImportOverrides(xs.ToArray(), ys.ToArray(), zs.ToArray(), new ushort[xs.Count]);
        for (int i = 0; i < Main.npc.Length; i++)
            Main.npc[i] = new NPC { whoAmI = i };
        Enemy3D.Reset();
        Main.rand = new Terraria.Utilities.UnifiedRandom(5);
        Main.GameMode = expert ? GameModeID.Expert : GameModeID.Normal;
        Main.dayTime = false;
        NPC.downedBoss2 = false;
        NPC.crimsonBoss = -1;
        Main.screenPosition = new Vector2(Px * 16 - 960, FloorY * 16 - 540);
        Main.screenWidth = 1920;
        Main.screenHeight = 1080;
        player.ZoneCrimson = true;
        Mode(in3D);
        Stand(new Vector3(Px + 0.5f, -FloorY, in3D ? Home + 6f : Home));
        NPC.SpawnBoss((Px + 20) * 16, (FloorY - 20) * 16, NPCID.BrainofCthulhu, 0);
        Tick();
        return Main.npc.Take(Main.maxNPCs).First(n => n.active && n.type == NPCID.BrainofCthulhu);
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

    private static NPC[] Creepers() => Main.npc.Take(Main.maxNPCs).Where(n => n.active && n.type == NPCID.Creeper).ToArray();

    private static void Tick()
    {
        Body.SyncToTerraria(player);
        if (!Main.IsNPCActiveAndOneOfTypes(NPC.crimsonBoss, NPCID.BrainofCthulhu)) // Main.DoUpdateInWorld
            NPC.crimsonBoss = -1;
        for (int i = 0; i < Main.maxNPCs; i++)
            if (Main.npc[i].active)
                Main.npc[i].UpdateNPC(i);
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        if (threeD)
            Enemy3D.Update(1f / 60f, Body);
        allocated += GC.GetAllocatedBytesForCurrentThread() - bytes;
    }

    // Vanilla's contact rule, against the hidden player where the 3D one stands.
    private static int Touch()
    {
        Body.SyncToTerraria(player);
        Heal();
        typeof(Player).GetMethod("Update_NPCCollision", Any).Invoke(player, null);
        return Life - player.statLife;
    }

    // Center in tiles, depth included: in 2D the vanilla slice.
    private static Vector3 At(NPC n) => new(n.Center.X / 16f, -n.Center.Y / 16f, threeD ? Enemy3D.GetZ(n) : Home);
    private static Vector3 Me => Body.Position + Vector3.Up * (Player.defaultHeight / 32f);
    private static float Flat(Vector3 v) => MathF.Sqrt(v.X * v.X + v.Z * v.Z);
    private static bool Buried(Vector3 at) => threeD
        ? World3D.IsSolid((int)MathF.Floor(at.X), (int)MathF.Floor(-at.Y), (int)MathF.Floor(at.Z))
        : WorldGen.SolidTile((int)MathF.Floor(at.X), (int)MathF.Floor(-at.Y));

    // The landings of either phase: when, how far from the player and on which side.
    private sealed class Landings
    {
        public int Count, InTiles, Fade, Reappear;
        public float Every, Near = float.MaxValue, Far, Low = float.MaxValue, High;
        public readonly int[] Sides = new int[4];
        private int since, faded, landed, free;

        public void See(NPC brain, float before, int t, float idle, float fading, float back)
        {
            float state = brain.ai[0];
            if (state == before) return;
            if (state == fading) { Every += t - free; since = t; }
            else if (before == fading)
            {
                Count++;
                faded = t - since;
                Fade = Math.Max(Fade, faded);
                landed = t;
                // Where vanilla put him, before that tick's step.
                Vector3 at = new(brain.ai[1] + 0.01f, -brain.ai[2] - 0.01f, threeD ? Enemy3D.GetZ(brain) : Home);
                Vector3 off = at - Me;
                float flat = Flat(off), up = MathF.Abs(off.Y);
                Near = MathF.Min(Near, flat); Far = MathF.Max(Far, flat);
                Low = MathF.Min(Low, up); High = MathF.Max(High, up);
                if (Buried(at)) InTiles++;
                Sides[MathF.Abs(off.X) > MathF.Abs(off.Z) ? off.X > 0f ? 0 : 1 : off.Z > 0f ? 2 : 3]++;
            }
            else if (state == idle && before == back) { Reappear = Math.Max(Reappear, t - landed); free = t; }
        }

        public override string ToString()
            => $"{Count} teleports after {Every / Math.Max(1, Count):0} ticks, fade {Fade}/{Reappear}, landing {Near:0.0}-{Far:0.0} tiles off and {Low:0.0}-{High:0.0} up or down, "
             + $"sides {string.Join("/", Sides)}, {InTiles} in tiles";
    }

    private sealed class Swarm
    {
        public readonly Landings Spots = new();
        public int Creepers, CreeperLife, CreeperDamage, BrainLife, BrainDamage, BrainDefense, CreeperDefense, Charges, Hurt;
        public float Drift, ChargeSpeed, ChargeAim = 1f, Rate, Across, Depth, Along, ChargeTop, Middle;
        public readonly int[] From = new int[4];
        public bool Unhurt = true;
        public long Bytes;

        public override string ToString()
            => $"{Creepers} Creepers, life {BrainLife}/{CreeperLife}, damage {BrainDamage}/{CreeperDamage}, defense {BrainDefense}/{CreeperDefense}, drift {Drift:0.00} px/tick, {Spots}; "
             + $"{Charges} charges ({Rate * 1000f:0.0} per 1000 Creeper ticks) at {ChargeSpeed:0.0} px/tick (top {ChargeTop:0.0}) from sides {string.Join("/", From)}, {Hurt} hits; "
             + $"swarm spread (rms tiles) {Along:0.00} along, {Across:0.00} across, {Depth:0.00} across in depth, median distance {Middle:0.00}; {Bytes} B per tick";
    }

    private static Swarm Guarded(bool in3D, bool expert)
    {
        NPC brain = Setup(in3D, expert);
        var f = new Swarm();
        NPC[] creepers = Creepers();
        f.Creepers = creepers.Length;
        f.CreeperLife = creepers[0].lifeMax; f.CreeperDamage = creepers[0].damage; f.CreeperDefense = creepers[0].defense;
        f.BrainLife = brain.lifeMax; f.BrainDamage = brain.damage; f.BrainDefense = brain.defense;
        var states = new float[Main.maxNPCs];
        var medians = new List<float>();
        double across = 0, depth = 0, along = 0;
        long idle = 0, seen = 0;
        const int ticks = 12000;
        allocated = 0;
        for (int t = 1; t <= ticks; t++)
        {
            float before = brain.ai[0];
            Vector3 was = At(brain);
            Tick();
            f.Spots.See(brain, before, t, 0f, 1f, 2f);
            f.Unhurt &= brain.dontTakeDamage;
            if (before != 1f) f.Drift = MathF.Max(f.Drift, Vector3.Distance(was, At(brain)) * 16f);
            Vector3 home = At(brain), way = Vector3.Normalize(Me - home);
            // Across the line to the player: vertically in its own plane (all 2D has), and beside it.
            Vector3 beside = Vector3.Normalize(new Vector3(-way.Z, 0f, way.X)), up = Vector3.Cross(way, beside);
            foreach (NPC c in creepers)
            {
                float speed = new Vector3(c.velocity.X, -c.velocity.Y, in3D ? Depth(c) : 0f).Length();
                if (c.ai[0] == 1f && states[c.whoAmI] == 0f)
                {
                    f.Charges++;
                    f.ChargeSpeed = MathF.Max(f.ChargeSpeed, speed);
                    Vector3 to = Me - At(c), v = new(c.velocity.X, -c.velocity.Y, in3D ? Depth(c) : 0f);
                    if (to.Length() > 2f) f.ChargeAim = MathF.Min(f.ChargeAim, Vector3.Dot(Vector3.Normalize(to), Vector3.Normalize(v)));
                    f.From[MathF.Abs(to.X) > MathF.Abs(to.Z) ? to.X < 0f ? 0 : 1 : to.Z < 0f ? 2 : 3]++;
                }
                if (c.ai[0] == 1f) f.ChargeTop = MathF.Max(f.ChargeTop, speed);
                else
                {
                    idle++;
                    Vector3 off = At(c) - home;
                    if (off.Length() < 12f) // gathered, not still crossing after a teleport
                    {
                        seen++;
                        along += MathF.Pow(Vector3.Dot(off, way), 2f);
                        across += MathF.Pow(Vector3.Dot(off, up), 2f);
                        depth += MathF.Pow(Vector3.Dot(off, beside), 2f);
                        if (t % 50 == 0) medians.Add(off.Length());
                    }
                }
                states[c.whoAmI] = c.ai[0];
            }
            if (t % 10 == 0 && Touch() > 0) f.Hurt++;
        }
        f.Bytes = allocated / ticks;
        f.Rate = f.Charges / (float)idle;
        f.Along = (float)Math.Sqrt(along / seen); f.Across = (float)Math.Sqrt(across / seen); f.Depth = (float)Math.Sqrt(depth / seen);
        medians.Sort();
        f.Middle = medians[medians.Count / 2];
        Expect(Creepers().Length == f.Creepers, $"{Creepers().Length} of {f.Creepers} Creepers left with nobody hurting them");
        return f;
    }

    // Depth speed in px/tick, read where the mod keeps it.
    private static float Depth(NPC n)
    {
        object state = ((Array)typeof(Enemy3D).GetField("States", Any).GetValue(null)).GetValue(n.whoAmI);
        return ((Vector3)state.GetType().GetField("Vel").GetValue(state)).Z / 3.75f;
    }

    private static void Same(string what, float vanilla, float ours, float slack)
        => Expect(MathF.Abs(vanilla - ours) <= slack, $"{what}: 3D {ours:0.##}, vanilla {vanilla:0.##}");

    private static void Compare(string label, Landings flat, Landings deep, float near, float far)
    {
        Same($"{label} fade ticks", flat.Fade, deep.Fade, 0);
        Same($"{label} reappearing ticks", flat.Reappear, deep.Reappear, 0);
        Same($"{label} ticks between teleports", flat.Every / flat.Count, deep.Every / deep.Count, flat.Every / flat.Count * 0.25f);
        Expect(deep.Near > near - 2f && deep.Far < far + 2f && deep.Low > near - 3f && deep.High < far + 3f,
            $"{label} landings outside vanilla's {near}-{far} tiles: {deep}");
        Expect(deep.InTiles == 0, $"{label}: {deep.InTiles} landings in tiles");
        Expect(deep.Sides.All(n => n > deep.Count / 12), $"{label}: landings not all around the player: {string.Join("/", deep.Sides)}");
    }

    private static void Compare(string label, Swarm flat, Swarm deep)
    {
        Same($"{label} Creepers", flat.Creepers, deep.Creepers, 0);
        Same($"{label} Creeper life", flat.CreeperLife, deep.CreeperLife, 0);
        Same($"{label} Creeper damage", flat.CreeperDamage, deep.CreeperDamage, 0);
        Same($"{label} Creeper defense", flat.CreeperDefense, deep.CreeperDefense, 0);
        Same($"{label} Brain life", flat.BrainLife, deep.BrainLife, 0);
        Same($"{label} Brain damage", flat.BrainDamage, deep.BrainDamage, 0);
        Same($"{label} Brain defense", flat.BrainDefense, deep.BrainDefense, 0);
        Same($"{label} drift", flat.Drift, deep.Drift, 0.05f);
        Compare($"{label} phase 1", flat.Spots, deep.Spots, 12f, 40f);
        Same($"{label} charge speed", flat.ChargeSpeed, deep.ChargeSpeed, 0.05f);
        Same($"{label} fastest charge", flat.ChargeTop, deep.ChargeTop, 0.5f);
        Same($"{label} charge rate", flat.Rate, deep.Rate, flat.Rate * 0.2f);
        Expect(deep.ChargeAim > 0.98f, $"{label}: a charge went off the player (cos {deep.ChargeAim:0.00})");
        Expect(deep.From.All(n => n > deep.Charges / 12), $"{label}: charges not from all sides: {string.Join("/", deep.From)}");
        Expect(flat.Unhurt && deep.Unhurt, $"{label}: the Brain could be hurt while Creepers live");
        Expect(deep.Hurt > 0, $"{label}: no Creeper ever hurt the player");
        // 2D has one axis across the way to the player, 3D two that share the same motion:
        // the swarm is as wide as vanilla's over both, and round.
        float wide = MathF.Sqrt(deep.Across * deep.Across + deep.Depth * deep.Depth);
        Expect(deep.Depth > deep.Across * 0.75f, $"{label}: the swarm is flat: {deep.Depth:0.00} tiles in depth, {deep.Across:0.00} across");
        Same($"{label} swarm width", flat.Across, wide, flat.Across * 0.25f);
        Expect(deep.Bytes < 512, $"{label}: {deep.Bytes} bytes allocated per tick");
    }

    private sealed class Chase
    {
        public readonly Landings Spots = new();
        public float Top, DepthTop;
        public int Hurt, Wait = -1;

        public override string ToString() => $"opens after {Wait} ticks, top {Top:0.0} px/tick ({DepthTop:0.0} in depth), {Spots}, {Hurt} hits";
    }

    private static Chase Opened(bool in3D, bool expert)
    {
        NPC brain = Setup(in3D, expert);
        for (int t = 0; t < 30; t++) Tick();
        foreach (NPC c in Creepers()) c.active = false;
        var f = new Chase();
        for (int t = 1; t <= 12000; t++)
        {
            float before = brain.ai[0];
            Vector3 was = At(brain);
            Tick();
            if (brain.ai[0] < 0f && f.Wait < 0) f.Wait = t;
            f.Spots.See(brain, before, t, -1f, -2f, -3f);
            if (before != -2f)
            {
                f.Top = MathF.Max(f.Top, Vector3.Distance(was, At(brain)) * 16f);
                f.DepthTop = MathF.Max(f.DepthTop, MathF.Abs(At(brain).Z - was.Z) * 16f);
            }
            if (t % 10 == 0 && Touch() > 0) f.Hurt++;
            // Frames 4 to 7 are the opened Brain; without textures a frame is 1 px high.
            if (t > 10) Expect(!brain.dontTakeDamage && brain.frame.Y is >= 4 and <= 7, $"phase 2 at {t}: invulnerable {brain.dontTakeDamage}, frame {brain.frame.Y}");
            if (Failed.Count > 20) break;
        }
        return f;
    }

    private static void Compare(string label, Chase flat, Chase deep)
    {
        Same($"{label} opening", flat.Wait, deep.Wait, 1);
        Same($"{label} chase speed", flat.Top, deep.Top, 0.8f);
        Expect(deep.Top <= 8.01f && deep.DepthTop > 4f, $"{label} chase: {deep.Top:0.0} px/tick, {deep.DepthTop:0.0} in depth");
        Compare($"{label} phase 2", flat.Spots, deep.Spots, 10f, 12f);
        Expect(deep.Hurt > 0, $"{label}: the open Brain never hurt the player");
    }

    // A part hurts where it really is, and not from another depth.
    private static void Contact()
    {
        NPC brain = Setup(true, false);
        for (int t = 0; t < 30; t++) Tick();
        NPC[] creepers = Creepers();
        foreach (NPC part in new[] { brain, creepers[0] })
        {
            foreach (NPC other in creepers.Append(brain)) other.active = other == part;
            Vector3 at = At(part);
            float reach = part.width / 32f + Player3D.HalfWidth;
            int Hurt(float dz)
            {
                Stand(new Vector3(at.X, at.Y - Player.defaultHeight / 32f, at.Z + dz));
                return Touch();
            }
            int same = Hurt(0f);
            string name = part == brain ? "Brain" : "Creeper";
            Expect(same >= part.damage * 0.8f && same <= part.damage * 1.2f, $"{name} contact: {same} damage, vanilla about {part.damage}");
            foreach (int side in new[] { -1, 1 })
                Expect(Hurt(side * (reach + 0.2f)) == 0 && Hurt(side * (reach - 0.2f)) > 0, $"{name} reach in depth is not {reach:0.0} tiles");
        }
    }

    // Swings, shoots or casts at a part from a few tiles off, along depth, until it loses life.
    private static int Attack(NPC part, int weapon)
    {
        var item = new Item();
        item.SetDefaults(weapon);
        player.inventory[player.selectedItem] = item;
        player.inventory[54].SetDefaults(ItemID.WoodenArrow);
        player.inventory[54].stack = 999;
        player.statMana = player.statManaMax2 = 200;
        Melee3D.Reset();
        RangedMagic3D.Reset();
        Vector3 at = Enemy3D.GetWorldCenter(part);
        Stand(new Vector3(at.X, at.Y - 1.5f, at.Z + part.width / 32f + (weapon == ItemID.NightsEdge ? 1.2f : 5f)));
        Vector3 eye = Body.Position + Vector3.Up * 1.5f, aim = Vector3.Normalize(at - eye);
        int life = part.life;
        bool used = Melee3D.TryAttack(player, Body, eye, aim, out _) || WeaponShots.Use(player, Body, eye, aim);
        for (int t = 0; t < 90 && part.active && part.life == life; t++)
        {
            Headless.CoolImmunity();
            Melee3D.Update(1f / 60f, player, Body);
            WeaponShots.Tick(player, Body);
        }
        Expect(used, $"weapon {weapon} did not fire");
        return life - Math.Max(0, part.life);
    }

    private static void Weapons()
    {
        NPC brain = Setup(true, false);
        for (int t = 0; t < 30; t++) Tick();
        NPC[] creepers = Creepers();
        foreach (NPC c in creepers.Skip(1)) c.active = false;
        NPC last = creepers[0];
        var weapons = new[] { ((int)ItemID.NightsEdge, "melee"), ((int)ItemID.WoodenBow, "ranged"), ((int)ItemID.WandofSparking, "magic") };
        foreach (var (weapon, name) in weapons)
        {
            Expect(Attack(brain, weapon) == 0, $"{name} hurt the Brain while a Creeper lives");
            last.life = last.lifeMax;
            last.ai[0] = 1f;
            Expect(Attack(last, weapon) > 0, $"{name} never hurt a Creeper");
            Tick();
            Expect(last.ai[0] == 0f, $"{name} did not break off a Creeper's charge");
        }
        last.life = 1;
        Attack(last, ItemID.NightsEdge);
        for (int t = 0; t < 3; t++) Tick();
        Expect(!last.active && brain.ai[0] == -1f && !brain.dontTakeDamage, $"last Creeper dead: Creeper {last.active}, ai {brain.ai[0]}, invulnerable {brain.dontTakeDamage}");
        foreach (var (weapon, name) in weapons)
            Expect(Attack(brain, weapon) > 0, $"{name} never hurt the open Brain");
        foreach (Item item in Main.item) item.active = false;
        brain.life = 1;
        Expect(!NPC.downedBoss2, "downed before the kill");
        Attack(brain, ItemID.NightsEdge);
        Tick();
        Expect(!brain.active && NPC.downedBoss2, $"kill: Brain active {brain.active}, downedBoss2 {NPC.downedBoss2}");
        int[] loot = Main.item.Take(Main.maxItems).Where(i => i.active).Select(i => i.type).ToArray();
        Expect(loot.Contains(ItemID.CrimtaneOre), $"loot: {string.Join(", ", loot)}");
        Console.WriteLine($"  kill: loot {string.Join(", ", loot.Distinct())}");
        foreach (Item item in Main.item) item.active = false;
    }

    // The same blow on a part coming at the player: along X in 2D, along depth in 3D.
    private static void Knockback()
    {
        foreach (int type in new[] { (int)NPCID.BrainofCthulhu, NPCID.Creeper })
        {
            var after = new Vector2[2];
            foreach (bool in3D in new[] { false, true })
            {
                NPC brain = Setup(in3D, false);
                NPC part = type == NPCID.Creeper ? Creepers()[0] : brain;
                part.dontTakeDamage = false;
                Vector3 at = At(part);
                Stand(new Vector3(at.X, at.Y, at.Z) - (in3D ? Vector3.UnitZ : Vector3.UnitX) * 8f);
                part.velocity = new Vector2(in3D ? 0f : -8f, 0f);
                if (in3D) SetVel(part, new Vector3(0f, 0f, -8f * 3.75f));
                part.SimpleStrikeNPC(20, 1, false, 6f, null, false, 0f, true);
                after[in3D ? 1 : 0] = new Vector2(in3D ? Depth(part) : part.velocity.X, part.velocity.Y);
                if (in3D) Expect(MathF.Abs(part.velocity.X) < 0.01f, $"NPC {type} knocked sideways: {part.velocity.X:0.00}");
            }
            Expect(Vector2.Distance(after[0], after[1]) < 0.02f && after[0].X > -7.5f, $"NPC {type} knockback: 3D {after[1]}, vanilla {after[0]}");
            Console.WriteLine($"  knockback on {type}: 2D {after[0]}, 3D {after[1]}");
        }
    }

    private static void SetVel(NPC n, Vector3 velocity)
    {
        var states = (Array)typeof(Enemy3D).GetField("States", Any).GetValue(null);
        object state = states.GetValue(n.whoAmI);
        state.GetType().GetField("Vel").SetValue(state, velocity);
        states.SetValue(state, n.whoAmI);
    }

    // 3D, 2D for a while, and 3D again: one fight.
    private static void Toggle()
    {
        NPC brain = Setup(true, false);
        for (int t = 0; t < 600; t++) Tick();
        float depth = At(brain).Z;
        Mode(false);
        for (int t = 0; t < 900 || brain.ai[0] != 1f; t++) Tick();
        NPC[] parts = Creepers().Append(brain).ToArray();
        var was = parts.Select(At).ToArray();
        float spotX = brain.ai[1], spotY = brain.ai[2];
        Mode(true);
        Enemy3D.Resume();
        Tick();
        Expect(parts.Length == 21 && parts.All(n => n.active), $"{parts.Length} parts after the switch");
        for (int i = 0; i < parts.Length; i++)
        {
            Vector3 moved = (At(parts[i]) - was[i]) * new Vector3(1f, 1f, 0f);
            Expect(moved.Length() < 1f, $"part {i} jumped {moved.Length():0.0} tiles back in 3D");
        }
        Expect(MathF.Abs(At(brain).Z - depth) < 0.5f, $"the Brain's depth went from {depth:0.0} to {At(brain).Z:0.0}");
        for (int t = 0; t < 60 && brain.ai[0] == 1f; t++) Tick();
        Expect(Vector2.Distance(brain.Center / 16f, new Vector2(spotX, spotY)) < 0.5f, "the teleport begun in 2D did not end at its tile");
    }

    private static void Leaves(bool dies)
    {
        string why = dies ? "player dead" : "out of the Crimson";
        var gone = new int[2];
        foreach (bool in3D in new[] { false, true })
        {
            NPC brain = Setup(in3D, false);
            for (int t = 0; t < 100; t++) Tick();
            if (dies) player.dead = true;
            else player.ZoneCrimson = false;
            int i = in3D ? 1 : 0;
            gone[i] = -1;
            for (int t = 0; t < 2000 && gone[i] < 0; t++)
            {
                Tick();
                if (!brain.active && Creepers().Length == 0) gone[i] = t;
            }
            player.dead = false;
        }
        Expect(gone[0] > 0 && gone[1] > 0 && Math.Abs(gone[0] - gone[1]) <= 10, $"{why}: gone at tick {gone[1]}, vanilla {gone[0]}");
        Expect(!NPC.downedBoss2, $"{why}: counted as a kill");
        Console.WriteLine($"  {why}: gone at {gone[0]}/{gone[1]}");
    }

    // What is sent to the screen, from any side: full size, facing the eye, the right
    // frame, vanilla's fade, and three copies a quarter turn apart.
    private static void Vertices()
    {
        NPC brain = Setup(true, true);
        for (int t = 0; t < 30; t++) Tick();
        NPC creeper = Creepers()[0];
        var quad = new VertexPositionColorTexture[6];
        var copies = new Vector3[4];
        brain.life = brain.lifeMax / 2;
        foreach (NPC part in new[] { brain, creeper })
        {
            var frame = part == brain ? new Rectangle(0, 5 * 180, 200, 180) : new Rectangle(0, 0, 40, 38);
            int height = part == brain ? 8 * 180 : 38;
            Vector2 size = new Vector2(frame.Width, frame.Height) * part.scale / 16f;
            foreach (var (view, away) in new[] { ("front", new Vector3(0f, 1f, 20f)), ("side", new Vector3(20f, 1f, 0f)),
                ("below", new Vector3(1f, -12f, 1.5f)), ("above", new Vector3(0.3f, 25f, 1f)) })
                for (int turn = 0; turn < (part == brain ? 4 : 1); turn++)
                {
                    Vector3 middle = Middle(part, turn, Vector3.UnitX, Vector3.Zero);
                    Vector3 eye = middle + away, right = Vector3.Normalize(Vector3.Cross(-away, Vector3.Up));
                    int count = Enemy3D.BrainQuad(part, turn, right, eye, frame, frame.Width, height, Color.White, quad);
                    Vector3 across = quad[1].Position - quad[0].Position, up = quad[5].Position - quad[0].Position;
                    float facing = MathF.Abs(Vector3.Dot(Vector3.Normalize(Vector3.Cross(across, up)), Vector3.Normalize(away)));
                    string name = $"NPC {part.type} turn {turn} from {view}";
                    Expect(count == 6 && facing > 0.999f, $"{name}: a sliver, facing {facing:0.00}");
                    Expect(MathF.Abs(across.Length() - size.X) < 0.01f && MathF.Abs(up.Length() - size.Y) < 0.01f, $"{name}: {across.Length():0.0}x{up.Length():0.0}, sprite {size}");
                    Expect(up.Y > 0f, $"{name}: upside down");
                    Expect(MathF.Abs(quad[5].TextureCoordinate.Y * height - frame.Y) <= 0.51f && MathF.Abs(quad[0].TextureCoordinate.Y * height - frame.Bottom) <= 0.51f,
                        $"{name}: wrong frame");
                }

            Vector3 Middle(NPC n, int turn, Vector3 right, Vector3 eye)
            {
                Enemy3D.BrainQuad(n, turn, right, eye, frame, frame.Width, height, Color.White, quad);
                return (quad[0].Position + quad[2].Position) / 2f;
            }
            if (part == creeper)
            {
                Expect(Vector3.Distance(Middle(creeper, 0, Vector3.UnitX, Vector3.Zero), At(creeper)) < 0.01f, "a Creeper is not drawn at its center");
                continue;
            }
            for (int turn = 0; turn < 4; turn++) copies[turn] = Middle(brain, turn, Vector3.UnitX, Vector3.Zero);
            // Main.DrawNPCDirect: bottom of the sprite 4 + 50 * scale px under the hitbox.
            float bottom = copies[0].Y - size.Y / 2f, vanilla = -(brain.Bottom.Y + 4f + 50f * brain.scale) / 16f;
            Expect(MathF.Abs(bottom - vanilla) < 0.01f, $"the Brain's sprite ends at {bottom:0.00}, vanilla {vanilla:0.00}");
        }
        for (int turn = 1; turn < 4; turn++)
        {
            Vector3 a = copies[turn - 1] - Body.Position, b = copies[turn] - Body.Position;
            Expect(MathF.Abs(Flat(a) - Flat(b)) < 0.01f && MathF.Abs(a.Y - b.Y) < 0.01f && MathF.Abs(a.X * b.X + a.Z * b.Z) < 0.05f,
                $"copy {turn} is not a quarter turn from the last: {a}, {b}");
        }
        foreach (var (left, alpha, real, copy) in new[] { (1f, 0, 255, 0), (0.75f, 0, 255, 64), (0.5f, 0, 255, 255), (0.1f, 0, 255, 255), (0.5f, 155, 100, 100), (0.5f, 255, 0, 0) })
        {
            brain.life = (int)(brain.lifeMax * left);
            brain.alpha = alpha;
            int Shown(int turn)
            {
                Enemy3D.BrainQuad(brain, turn, Vector3.UnitX, Vector3.Zero, new Rectangle(0, 0, 200, 180), 200, 1440, brain.GetAlpha(Color.White), quad);
                return quad[0].Color.A;
            }
            Expect(Math.Abs(Shown(0) - real) <= 1 && Math.Abs(Shown(2) - copy) <= 1, $"life {left}, alpha {alpha}: drawn at {Shown(0)}, copies at {Shown(2)}, vanilla {real} and {copy}");
            Expect(Enemy3D.HidesShadow(brain) == (alpha > 0 || copy > 0), $"life {left}, alpha {alpha}: shadow hidden {Enemy3D.HidesShadow(brain)}");
        }
        Main.GameMode = GameModeID.Normal;
        Expect(Enemy3D.CopyStrength(brain) == 0f, "copies outside Expert");
        var order = Enumerable.Range(0, Main.maxNPCs + 1).Select(Enemy3D.DrawSlot).Where(i => i >= 0).ToArray();
        Expect(order.Length == Main.maxNPCs && order.Distinct().Count() == Main.maxNPCs && order[^1] == brain.whoAmI, "the Brain is not drawn last, or a slot is skipped");
    }
}
