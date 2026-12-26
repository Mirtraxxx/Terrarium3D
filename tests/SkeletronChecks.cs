using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameContent.ItemDropRules;
using Terraria.ID;

namespace Terrarium3D.Tests;

// A whole Skeletron fight through the game's own code (NPC.SpawnSkeletron,
// UpdateNPC, Player.Update_NPCCollision, Projectile.Update, the 3D weapons),
// run once as vanilla 2D and once in 3D with the player off HomeZ.
public static class SkeletronChecks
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
        bool day = Main.dayTime, downed = NPC.downedBoss3;
        Failed.Clear();
        try
        {
            foreach (bool expert in new[] { false, true })
            {
                string label = expert ? "Expert" : "Normal";
                Fight flat = Play(false, expert), deep = Play(true, expert);
                Console.WriteLine($"  {label} 2D {flat}\n  {label} 3D {deep}");
                Compare(label, flat, deep, expert);
            }
            Contact();
            Attacks();
            Dawn();
            PlayerDies();
            Guardian();
        }
        finally
        {
            Mode(false);
            Main.GameMode = mode;
            Main.dayTime = day;
            NPC.downedBoss3 = downed;
            Main.dungeonX = Main.dungeonY = 0;
            if (player != null) player.dead = false;
            foreach (NPC n in Main.npc) n.active = false;
            foreach (Projectile p in Main.projectile) p.active = false;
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
        => typeof(TerrariumSystem).GetProperty("Active3D", Any).SetValue(null, on);

    private static void Setup(bool in3D, bool expert)
    {
        player = ProjectileChecks.Setup();
        for (int i = 1; i < Main.player.Length; i++)
            Main.player[i] = new Player { whoAmI = i };
        foreach (FieldInfo field in typeof(Main).Assembly.GetType("Terraria.ModLoader.NPCLoader").GetFields(Any))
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
            Type loader = typeof(Main).Assembly.GetType("Terraria.ModLoader.NPCLoader");
            hit = new Hook(loader.GetMethod("CanHitPlayer", Any), new CanHit((CanHitOrig orig, NPC npc, Player target, ref int slot)
                => global.CanHitPlayer(npc, target, ref slot) && orig(npc, target, ref slot)));
        }
        // Boss messages go to a chat window that needs fonts.
        names ??= new Hook(typeof(Lang).GetMethod("GetNPCNameValue", new[] { typeof(int) }),
            new Func<Func<int, string>, int, string>((_, _) => ""));
        chat ??= new Hook(typeof(Main).GetMethod("NewText", new[] { typeof(string), typeof(byte), typeof(byte), typeof(byte) }),
            new Action<Action<string, byte, byte, byte>, string, byte, byte, byte>((_, _, _, _, _) => { }));
        Main.BestiaryTracker ??= new Terraria.GameContent.Bestiary.BestiaryUnlocksTracker();
        foreach (int type in new[] { (int)NPCID.SkeletronHead, NPCID.SkeletronHand }) // kills are recorded by these ids
            Terraria.ID.ContentSamples.NpcBestiaryCreditIdsByNpcNetIds[type] = "Skeletron";
        if (Main.ItemDropSolver == null)
        {
            var drops = new ItemDropDatabase();
            drops.Populate();
            Main.ItemDropsDB = drops;
            Main.ItemDropSolver = new ItemDropResolver(drops);
        }
        var xs = new List<int>(); var ys = new List<int>(); var zs = new List<int>();
        for (int x = 60; x <= 270; x++)
            for (int y = FloorY - 45; y < FloorY; y++)
                for (int z = World3D.HomeZ - 2; z <= World3D.HomeZ + 36; z++)
                {
                    xs.Add(x); ys.Add(y); zs.Add(z);
                }
        World3D.ImportOverrides(xs.ToArray(), ys.ToArray(), zs.ToArray(), new ushort[xs.Count]);
        for (int i = 0; i < Main.npc.Length; i++)
            Main.npc[i] = new NPC { whoAmI = i };
        foreach (Projectile p in Main.projectile)
            p.active = false;
        Enemy3D.Reset();
        Main.rand = new Terraria.Utilities.UnifiedRandom(5);
        Main.GameMode = expert ? GameModeID.Expert : GameModeID.Normal;
        Main.dayTime = false;
        Main.time = 1000;
        NPC.downedBoss3 = false;
        Main.screenPosition = new Vector2(Px * 16 - 960, FloorY * 16 - 540);
        Main.screenWidth = 1920;
        Main.screenHeight = 1080;
        Main.dungeonX = Px + 4;
        Main.dungeonY = FloorY - 1;
        threeD = in3D;
        Mode(in3D);
        Stand(new Vector3(Px + 0.5f, -FloorY, in3D ? Home + 14f : Home));
    }

    private delegate bool CanHitOrig(NPC npc, Player target, ref int slot);
    private delegate bool CanHit(CanHitOrig orig, NPC npc, Player target, ref int slot);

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

    // The Old Man, at his own depth, talked into the curse.
    private static NPC Summon()
    {
        int old = (int)typeof(Enemy3D).GetMethod("SpawnStamped", Any).Invoke(null,
            new object[] { NPCID.OldMan, new Vector2((Px + 4) * 16 + 8, FloorY * 16), threeD ? Home + 4f : Home });
        Checks.Assert(old >= 0, "fixture: no Old Man");
        Tick();
        NPC.SpawnSkeletron(Main.myPlayer);
        return Head() ?? throw new Exception("fixture: SpawnSkeletron made no head");
    }

    private static NPC Head() => Main.npc.Take(Main.maxNPCs).FirstOrDefault(n => n.active && n.type == NPCID.SkeletronHead);
    private static NPC[] Hands() => Main.npc.Take(Main.maxNPCs).Where(n => n.active && n.type == NPCID.SkeletronHand)
        .OrderBy(n => n.ai[0]).ToArray();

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

    private sealed class Fight
    {
        public int SpinStart = -1, SpinEnd = -1, FirstRaise = -1, SecondRaise = -1, Raise, Windup;
        public float HoverTop, SpinSpeed, SlamSpeed, SwipeSpeed, SlamAim = 1f, SwipeAim = 1f;
        public int HoverDefense, SpinDefense, HeadDamage, SpinDamage, HandDamage, HeadLife, HandLife;
        public float Closest = float.MaxValue, Spread, DepthTravel, Height;
        public int Slams, Swipes, Skulls, SkullDamage, SkullHurt, FirstSkull = -1;
        public float SkullSpeed, SkullGain, SkullLaunch, SkullTurn; // top; speed-up per tick; speed off the head; change in depth speed
        public long Bytes;

        public override string ToString()
            => $"spin {SpinStart}-{SpinEnd}, raises at {FirstRaise}/{SecondRaise} for {Raise}, windup {Windup}, "
             + $"hover {HoverTop:0.0} spin {SpinSpeed:0.0} slam {SlamSpeed:0.0} swipe {SwipeSpeed:0.0} px/tick, "
             + $"defense {HoverDefense}/{SpinDefense}, damage {HeadDamage}/{SpinDamage}/{HandDamage}, life {HeadLife}/{HandLife}, "
             + $"{Slams} slams {Swipes} swipes, closest {Closest:0.0}, height {Height:0.0}, {Skulls} skulls "
             + $"(first {FirstSkull}, {SkullSpeed:0.0} top px/tick ({SkullLaunch:0.0} off the head, x{SkullGain:0.000} per tick), turned {SkullTurn:0.0} in depth, {SkullDamage} damage, {SkullHurt} hits), {Bytes} B per tick";
    }

    // 1300 ticks of the fight: 800 hovering, 400 spinning, then hovering again.
    private static Fight Play(bool in3D, bool expert)
    {
        Setup(in3D, expert);
        NPC head = Summon();
        var f = new Fight { HeadLife = head.lifeMax };
        if (expert) head.life = (int)(head.lifeMax * 0.7f); // under 3/4 it spits skulls with both hands up
        var seen = new bool[Main.maxProjectiles];
        var born = new int[Main.maxProjectiles];
        var last = new float[Main.maxProjectiles];
        var deepAtBirth = new float[Main.maxProjectiles];
        var states = new float[2];
        var since = new int[2];
        var charging = new int[2];
        float headDepthStart = float.NaN;
        int raises = 0;
        allocated = 0;
        for (int t = 0; t < 1300; t++)
        {
            var before = Hands().Select(At).ToArray();
            Vector3 headBefore = At(head), me = Me;
            Heal();
            // The player changes depth twice: the hands have to come after them.
            if (in3D && (t == 450 || t == 950))
                Stand(Body.Position + new Vector3(0f, 0f, t == 450 ? 10f : -16f));
            Tick();
            NPC[] hands = Hands();
            if (t == 0)
            {
                Expect(hands.Length == 2, $"{hands.Length} hands after the first tick");
                if (in3D) Expect(MathF.Abs(At(head).Z - (Home + 4f)) < 0.5f, $"head rose at depth {At(head).Z:0.0}, the Old Man is at {Home + 4f}");
                if (hands.Length == 2) f.HandLife = hands[0].lifeMax;
            }
            if (hands.Length != 2 || !head.active)
                break;
            if (float.IsNaN(headDepthStart)) headDepthStart = At(head).Z;
            float speed = Vector3.Distance(At(head), headBefore) * 16f;
            f.DepthTravel = MathF.Max(f.DepthTravel, MathF.Abs(At(head).Z - headDepthStart));
            if (head.ai[1] == 0f)
            {
                if (t > 1 && head.ai[2] > 2f) f.HoverTop = MathF.Max(f.HoverTop, speed);
                f.HoverDefense = head.defense;
                f.HeadDamage = head.damage;
                if (t > 400 && t < 800) f.Height = At(head).Y - Me.Y;
            }
            else if (head.ai[1] == 1f)
            {
                if (f.SpinStart < 0) f.SpinStart = t;
                if (head.ai[2] > 2f) f.SpinSpeed = MathF.Max(f.SpinSpeed, speed);
                f.SpinDefense = head.defense;
                f.SpinDamage = head.damage;
                f.Closest = MathF.Min(f.Closest, Vector3.Distance(At(head), Me));
            }
            if (f.SpinStart >= 0 && f.SpinEnd < 0 && head.ai[1] == 0f) f.SpinEnd = t;
            f.HandDamage = hands[0].damage;
            f.Spread = MathF.Max(f.Spread, Vector3.Distance(At(hands[0]), At(hands[1])));
            for (int i = 0; i < 2; i++)
            {
                float state = hands[i].ai[2];
                if (state == states[i])
                    continue;
                int lasted = t - since[i];
                if (states[i] == 1f) f.Raise = Math.Max(f.Raise, lasted);
                if (states[i] == 4f) f.Windup = Math.Max(f.Windup, lasted);
                if (state == 1f)
                {
                    if (raises == 0) f.FirstRaise = t;
                    else if (raises == 1) f.SecondRaise = t;
                    raises++;
                }
                if (state == 2f || state == 5f)
                {
                    // The charge: its speed, and whether it heads for the player.
                    charging[i] = t + 1;
                    if (state == 2f) f.Slams++;
                    else f.Swipes++;
                }
                states[i] = state;
                since[i] = t;
            }
            for (int i = 0; i < 2; i++)
                if (charging[i] == t && before.Length == 2)
                {
                    Vector3 moved = At(hands[i]) - before[i], toward = me - before[i];
                    float aim = Vector3.Dot(Vector3.Normalize(moved), Vector3.Normalize(toward));
                    if (states[i] == 2f) { f.SlamSpeed = MathF.Max(f.SlamSpeed, moved.Length() * 16f); f.SlamAim = MathF.Min(f.SlamAim, aim); }
                    else if (states[i] == 5f) { f.SwipeSpeed = MathF.Max(f.SwipeSpeed, moved.Length() * 16f); f.SwipeAim = MathF.Min(f.SwipeAim, aim); }
                }
            for (int i = 0; i < Main.maxProjectiles; i++)
            {
                Projectile p = Main.projectile[i];
                if (!p.active || p.type != ProjectileID.Skull) { seen[i] = false; continue; }
                float fast = new Vector3(p.velocity, in3D ? Projectile3D.GetVz(p) : 0f).Length();
                if (!seen[i])
                {
                    born[i] = t;
                    // Vanilla shoots from a moving head: take the head's own velocity out, and the
                    // one tick of 2% the skull has already had.
                    Vector3 move = (At(head) - headBefore) * 16f;
                    Vector3 off = new Vector3(p.velocity, in3D ? Projectile3D.GetVz(p) : 0f) / 1.02f - new Vector3(move.X, -move.Y, move.Z);
                    if (t > 1) f.SkullLaunch = MathF.Max(f.SkullLaunch, off.Length()); // tick 0 places the head
                }
                else f.SkullGain = MathF.Max(f.SkullGain, fast / last[i]);
                last[i] = fast;
                if (in3D && born[i] == t) deepAtBirth[i] = Projectile3D.GetVz(p);
                if (in3D) f.SkullTurn = MathF.Max(f.SkullTurn, MathF.Abs(Projectile3D.GetVz(p) - deepAtBirth[i]));
                f.SkullSpeed = MathF.Max(f.SkullSpeed, fast);
                if (seen[i]) continue;
                seen[i] = true;
                if (f.Skulls++ == 0)
                {
                    f.FirstSkull = t;
                    f.SkullDamage = p.damage;
                }
            }
            if (player.statLife < Life && Main.projectile.Take(Main.maxProjectiles).Any(p => p.type == ProjectileID.Skull && p.active))
                f.SkullHurt++;
        }
        f.Bytes = allocated / 1300;
        return f;
    }

    private static void Compare(string label, Fight flat, Fight deep, bool expert)
    {
        void Same(string what, float vanilla, float ours, float slack)
            => Expect(MathF.Abs(vanilla - ours) <= slack, $"{label} {what}: 3D {ours:0.##}, vanilla {vanilla:0.##}");
        Same("spin start", flat.SpinStart, deep.SpinStart, 1);
        Same("spin end", flat.SpinEnd, deep.SpinEnd, 1);
        Same("first raise", flat.FirstRaise, deep.FirstRaise, 1);
        Same("second raise", flat.SecondRaise, deep.SecondRaise, 1);
        Same("raise ticks", flat.Raise, deep.Raise, 25);
        Same("swipe windup ticks", flat.Windup, deep.Windup, 25);
        Same("spin speed", flat.SpinSpeed, deep.SpinSpeed, expert ? 1.2f : 0.05f);
        Same("slam speed", flat.SlamSpeed, deep.SlamSpeed, 0.1f);
        Same("swipe speed", flat.SwipeSpeed, deep.SwipeSpeed, 0.1f);
        Same("hover height", flat.Height, deep.Height, 6f);
        Same("hover defense", flat.HoverDefense, deep.HoverDefense, 0);
        Same("spin defense", flat.SpinDefense, deep.SpinDefense, 0);
        Same("head damage", flat.HeadDamage, deep.HeadDamage, 0);
        Same("spin damage", flat.SpinDamage, deep.SpinDamage, 0);
        Same("hand damage", flat.HandDamage, deep.HandDamage, 0);
        Same("head life", flat.HeadLife, deep.HeadLife, 0);
        Same("hand life", flat.HandLife, deep.HandLife, 0);
        Expect(deep.HoverTop is > 3f && deep.HoverTop < flat.HoverTop * 1.6f + 2f, $"{label} hover speed: 3D {deep.HoverTop:0.0}, vanilla {flat.HoverTop:0.0}");
        Expect(deep.Slams >= 2 && deep.Swipes >= 2, $"{label}: {deep.Slams} slams and {deep.Swipes} swipes in 3D, vanilla {flat.Slams} and {flat.Swipes}");
        Expect(deep.SlamAim > 0.98f && deep.SwipeAim > 0.98f, $"{label}: charges not at the player in 3D (cos {deep.SlamAim:0.00}, {deep.SwipeAim:0.00})");
        Expect(deep.DepthTravel > 6f, $"{label}: the head moved only {deep.DepthTravel:0.0} tiles in depth");
        Expect(deep.Closest < 2.5f, $"{label}: the spin never reached the player ({deep.Closest:0.0} tiles)");
        Expect(deep.Spread > 18f, $"{label}: hands never more than {deep.Spread:0.0} tiles apart");
        Expect(deep.Bytes < 512, $"{label}: {deep.Bytes} bytes allocated per tick");
        if (!expert)
            Expect(flat.Skulls == 0 && deep.Skulls == 0, $"{label}: skulls {flat.Skulls}/{deep.Skulls}");
        else
        {
            Same("first skull", flat.FirstSkull, deep.FirstSkull, 81);
            Same("skull damage", flat.SkullDamage, deep.SkullDamage, 0);
            // A skull speeds up for as long as it lives, and how long that is depends on what it hits.
            Same("skull speed-up per tick", flat.SkullGain, deep.SkullGain, 0.001f);
            Same("skull launch speed", flat.SkullLaunch, deep.SkullLaunch, 0.5f);
            Expect(deep.SkullSpeed <= 18f * 1.02f, $"{label}: a skull reached {deep.SkullSpeed:0.0} px/tick, vanilla stops speeding them up at 18");
            Expect(deep.Skulls >= flat.Skulls / 2 && deep.Skulls <= flat.Skulls * 2 && flat.Skulls > 0,
                $"{label}: {deep.Skulls} skulls, vanilla {flat.Skulls}");
            Expect(deep.SkullHurt > 0, $"{label}: no skull ever hurt the player in 3D");
            Expect(deep.SkullTurn > 0.5f, $"{label}: no skull turned after the player in depth ({deep.SkullTurn:0.00} px/tick)");
        }
    }

    // A part hurts where it really is, and not from another depth.
    private static void Contact()
    {
        Setup(true, false);
        NPC head = Summon();
        for (int t = 0; t < 90; t++) Tick();
        foreach (NPC part in Hands().Append(head))
        {
            string name = part == head ? "head" : "hand";
            Vector3 at = At(part);
            Stand(new Vector3(at.X, at.Y - Player.defaultHeight / 32f, at.Z));
            int same = Touch();
            Expect(same >= part.damage * 0.8f && same <= part.damage * 1.2f, $"{name} contact: {same} damage, vanilla about {part.damage}");
            float reach = part.width / 32f + Player3D.HalfWidth;
            Stand(Body.Position + new Vector3(0f, 0f, reach + 0.6f));
            Expect(Touch() == 0, $"{name} hurts from {reach + 0.6f:0.0} tiles away in depth");
            Stand(new Vector3(at.X, at.Y - Player.defaultHeight / 32f, at.Z - reach + 0.4f));
            Expect(Touch() > 0, $"{name} does not hurt from {reach - 0.4f:0.0} tiles in depth");
        }
    }

    private static void Weapon(int type)
    {
        var item = new Item();
        item.SetDefaults(type);
        player.inventory[player.selectedItem] = item;
    }

    // Swings, shoots or casts at a part from a few tiles off, along depth, until it loses life.
    private static int Attack(NPC part, int weapon)
    {
        Weapon(weapon);
        if (player.inventory[54].IsAir)
        {
            player.inventory[54].SetDefaults(ItemID.WoodenArrow);
            player.inventory[54].stack = 999;
        }
        player.statMana = player.statManaMax2 = 200;
        Melee3D.Reset();
        RangedMagic3D.Reset();
        Vector3 at = Enemy3D.GetWorldCenter(part);
        float back = weapon == ItemID.BorealWoodSword || weapon == ItemID.NightsEdge ? part.width / 32f + 1.2f : part.width / 32f + 7f;
        Stand(new Vector3(at.X, at.Y - 1.5f, at.Z + back));
        Vector3 eye = Body.Position + Vector3.Up * 1.5f, aim = Vector3.Normalize(Enemy3D.GetWorldCenter(part) - eye);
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

    // The 3D weapons hit both hands and the head; hands die as in vanilla; so does
    // Skeletron, who opens the dungeon.
    private static void Attacks()
    {
        Setup(true, true);
        NPC head = Summon();
        for (int t = 0; t < 200; t++) Tick();
        NPC[] hands = Hands();
        foreach (var (weapon, name) in new[] { ((int)ItemID.NightsEdge, "melee"), ((int)ItemID.WoodenBow, "ranged"), ((int)ItemID.WandofSparking, "magic") })
        {
            Expect(Attack(head, weapon) > 0, $"{name} never hurt the head");
            Expect(Attack(hands[0], weapon) > 0, $"{name} never hurt a hand");
        }
        Tick();
        int guarded = head.defense;
        Expect(guarded == head.defDefense + 50, $"Expert defense with both hands: {guarded}, vanilla {head.defDefense + 50}");
        for (int i = 0; i < 2; i++)
        {
            hands[i].life = 1;
            Attack(hands[i], ItemID.NightsEdge);
            Tick();
            Expect(!hands[i].active, $"hand {i} did not die");
            Expect(head.defense == head.defDefense + 25 * (1 - i), $"Expert defense with {1 - i} hands: {head.defense}");
        }
        head.life = 1;
        Expect(!NPC.downedBoss3, "downed before the kill");
        Attack(head, ItemID.NightsEdge);
        Tick();
        Expect(!head.active && NPC.downedBoss3, $"kill: head active {head.active}, downedBoss3 {NPC.downedBoss3}");

        // Killed with both hands alive, they go with it.
        Setup(true, false);
        head = Summon();
        for (int t = 0; t < 60; t++) Tick();
        head.life = 1;
        Attack(head, ItemID.NightsEdge);
        Tick();
        Expect(!head.active && Hands().Length == 0 && NPC.downedBoss3,
            $"kill with hands: head {head.active}, {Hands().Length} hands, downedBoss3 {NPC.downedBoss3}");
        Expect(Main.item.Take(Main.maxItems).Any(i => i.active), "Skeletron dropped nothing");
        foreach (Item item in Main.item) item.active = false;
    }

    private static void Dawn()
    {
        var speed = new float[2];
        var reached = new int[2];
        foreach (bool in3D in new[] { false, true })
        {
            Setup(in3D, false);
            NPC head = Summon();
            for (int t = 0; t < 100; t++) Tick();
            Main.dayTime = true;
            Stand(new Vector3(Px + 20.5f, -FloorY, in3D ? Home + 24f : Home));
            reached[in3D ? 1 : 0] = -1;
            for (int t = 0; t < 400 && reached[in3D ? 1 : 0] < 0; t++)
            {
                Vector3 before = At(head);
                Heal();
                Tick();
                if (t > 1) speed[in3D ? 1 : 0] = MathF.Max(speed[in3D ? 1 : 0], Vector3.Distance(before, At(head)) * 16f);
                if (Vector3.Distance(At(head), Me) < 2f) reached[in3D ? 1 : 0] = t;
            }
            string name = in3D ? "3D" : "2D";
            Expect(head.ai[1] == 2f && head.damage == 1000 && head.defense >= 9999,
                $"{name} dawn: ai {head.ai[1]}, damage {head.damage}, defense {head.defense}");
            int hurt = Touch();
            Expect(reached[in3D ? 1 : 0] >= 0 && hurt >= 800, $"{name} dawn: reached at {reached[in3D ? 1 : 0]}, {hurt} damage");
        }
        Expect(MathF.Abs(speed[0] - speed[1]) < 0.2f, $"dawn speed: 3D {speed[1]:0.0}, vanilla {speed[0]:0.0}");
        Console.WriteLine($"  dawn: {speed[0]:0.0}/{speed[1]:0.0} px/tick");
    }

    private static void PlayerDies()
    {
        var gone = new int[2];
        foreach (bool in3D in new[] { false, true })
        {
            Setup(in3D, false);
            Summon();
            for (int t = 0; t < 200; t++) Tick();
            player.dead = true;
            int i = in3D ? 1 : 0;
            gone[i] = -1;
            for (int t = 0; t < 300 && gone[i] < 0; t++)
            {
                Tick();
                if (Head() == null && Hands().Length == 0) gone[i] = t;
            }
            player.dead = false;
        }
        Expect(gone[1] >= 0 && Math.Abs(gone[0] - gone[1]) <= 2, $"player dead: gone at tick {gone[1]}, vanilla {gone[0]}");
        Expect(!NPC.downedBoss3, "leaving counted as a kill");
        Console.WriteLine($"  player dead: gone at {gone[0]}/{gone[1]}");
    }

    private static void Guardian()
    {
        var speed = new float[2];
        foreach (bool in3D in new[] { false, true })
        {
            Setup(in3D, false);
            int i = NPC.NewNPC(new EntitySource_WorldGen(), (Px - 30) * 16, (FloorY - 6) * 16, NPCID.DungeonGuardian);
            NPC guardian = Main.npc[i];
            bool reached = false;
            for (int t = 0; t < 400 && !reached; t++)
            {
                Vector3 before = At(guardian);
                Heal();
                Tick();
                if (t > 1) speed[in3D ? 1 : 0] = MathF.Max(speed[in3D ? 1 : 0], Vector3.Distance(before, At(guardian)) * 16f);
                reached = Vector3.Distance(At(guardian), Me) < 2f;
            }
            string name = in3D ? "3D" : "2D";
            Expect(reached && guardian.damage == 1000 && Touch() >= 800, $"{name} Guardian: reached {reached}, damage {guardian.damage}");
            Expect(Hands().Length == 0, $"{name} Guardian grew hands");
            if (in3D)
            {
                Stand(Body.Position + new Vector3(0f, 0f, 12f));
                for (int t = 0; t < 120; t++) { Heal(); Tick(); }
                Expect(MathF.Abs(Enemy3D.GetZ(guardian) - Body.Position.Z) < 1.5f, "Guardian did not follow in depth");
                // It spins, but with its face at a player who flies back and forth over it.
                float off = 0f;
                for (int t = 0; t < 600; t++)
                {
                    Stand(new Vector3(Px + 0.5f + 12f * MathF.Sin(t / 25f), -FloorY + 8f + 6f * MathF.Sin(t / 40f), Home + 8f * MathF.Cos(t / 30f)));
                    Tick();
                    Vector3 center = Enemy3D.GetWorldCenter(guardian), to = Body.Position + Vector3.Up * Player3D.EyeHeight - center;
                    if (to.Length() < 1f) continue;
                    var look = (Vector3)typeof(Enemy3D).GetMethod("LookOf", Any).Invoke(null, new object[] { guardian });
                    Vector3 face = Vector3.TransformNormal(Vector3.UnitZ, Enemy3D.HeadStand(guardian, center, look));
                    off = MathF.Max(off, MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(face), Vector3.Normalize(to)), -1f, 1f)));
                }
                Expect(off < 0.1f, $"the Guardian's face is {MathHelper.ToDegrees(off):0} degrees off the player");
            }
        }
        Expect(MathF.Abs(speed[0] - speed[1]) < 0.2f, $"Guardian speed: 3D {speed[1]:0.0}, vanilla {speed[0]:0.0}");
    }
}
