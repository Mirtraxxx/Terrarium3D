using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace Terrarium3D.Tests;

public static class ToolChecks
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private const int FloorY = 150;
    private static bool _loadersReady;
    private static Hook _combatTextHook, _savePlayerHook;

    private static void EnsureLoaders()
    {
        if (_loadersReady)
            return;
        _loadersReady = true;
        _combatTextHook = new Hook(
            typeof(CombatText).GetMethod("NewText", new[] { typeof(Rectangle), typeof(Color), typeof(string), typeof(bool), typeof(bool) }),
            new Func<Func<Rectangle, Color, string, bool, bool, int>, Rectangle, Color, string, bool, bool, int>((_, _, _, _, _, _) => Main.maxCombatText));
        _savePlayerHook = new Hook(
            typeof(Player).GetMethod("SavePlayer", Any),
            new Action<Action<Terraria.IO.PlayerFileData, bool>, Terraria.IO.PlayerFileData, bool>((_, _, _) => { }));
        Main.SceneMetrics ??= new SceneMetrics();
        Main.rand ??= new Terraria.Utilities.UnifiedRandom(42);
        Framing.Initialize();
        if (typeof(Terraria.ObjectData.TileObjectData).GetField("_data", Any).GetValue(null) == null)
            Terraria.ObjectData.TileObjectData.Initialize();
        foreach (string loader in new[] { "ItemLoader", "TileLoader", "WallLoader", "PlayerLoader", "CombinedHooks" })
        {
            Type t = typeof(Main).Assembly.GetType("Terraria.ModLoader." + loader);
            if (t == null) continue;
            foreach (FieldInfo f in t.GetFields(Any))
            {
                if (f.IsStatic && f.FieldType.IsArray && f.GetValue(null) == null
                    && (f.Name.StartsWith("Hook") || f.Name.StartsWith("hook")))
                    f.SetValue(null, Array.CreateInstance(f.FieldType.GetElementType(), 0));
            }
        }
    }

    private static Player SetupArena()
    {
        SyntheticWorld.Build();
        EnsureLoaders();
        Main.gameMenu = false;
        Main.netMode = 0;
        Main.myPlayer = 0;
        Main.worldSurface = 120;
        Main.rockLayer = 220;
        Main.hardMode = false;
        Main.getGoodWorld = false;
        for (int i = 0; i < Main.player.Length; i++)
            Main.player[i] ??= new Player { whoAmI = i };
        for (int i = 0; i < Main.item.Length; i++)
            Main.item[i] = new Item();
        for (int i = 0; i < Main.projectile.Length; i++)
            Main.projectile[i] = new Projectile { whoAmI = i };
        for (int x = 100; x <= 260; x++)
        {
            for (int y = FloorY - 15; y < FloorY; y++)
            {
                SyntheticWorld.Clear(x, y);
                Tile ct = Main.tile[x, y];
                ct.LiquidAmount = 0;
                ct.IsActuated = false;
                ct.Slope = 0;
                ct.IsHalfBlock = false;
            }
            SyntheticWorld.Set(x, FloorY, TileID.Stone);
            Tile ft = Main.tile[x, FloorY];
            ft.LiquidAmount = 0;
            ft.IsActuated = false;
            ft.Slope = 0;
            ft.IsHalfBlock = false;
        }
        World3D.Reset();
        Placing3D.Reset();
        SandboxHooks.InstantMine = false;
        SandboxHooks.HasMiningTarget = false;
        SandboxHooks.MiningProgress = 0f;

        var p = new Player { whoAmI = 0, active = true };
        p.ConsumedLifeCrystals = 15;
        p.ConsumedLifeFruit = 20;
        p.statLife = p.statLifeMax = p.statLifeMax2 = 500;
        p.pickSpeed = 1f;
        p.position = new Vector2(150 * 16f, FloorY * 16f - Player.defaultHeight);
        Main.player[0] = p;
        TerrariumSystem.Player.Position = new Vector3(150.5f, -FloorY, World3D.HomeZ + 0.5f);
        TerrariumSystem.Player.Velocity = Vector3.Zero;
        return p;
    }

    private static Item MakePick(int id, int pick, int useTime, int tileBoost = 0, bool channel = false) => new()
    {
        type = id,
        pick = pick,
        useTime = useTime,
        useAnimation = useTime,
        tileBoost = tileBoost,
        channel = channel,
        stack = 1,
        maxStack = 1,
        attackSpeedOnlyAffectsWeaponAnimation = true
    };

    private static int SwingUntilBreak(TerrariumSystem sys, MethodInfo updateMine, Player p, int tx, int ty, int z, int maxSwings)
    {
        var hit = new Raycast3D.HitResult(tx, ty, z, -1, 0, 0, 2f);
        for (int s = 1; s <= maxSwings; s++)
        {
            updateMine.Invoke(sys, new object[] { p, hit, Vector3.UnitX });
            if (!World3D.IsSolid(tx, ty, z))
                return s;
        }
        return -1;
    }

    private sealed class FakeModTile : ModTile
    {
        public FakeModTile(ushort type, int minPick, float mineResist)
        {
            typeof(ModTile).GetProperty("Type", Any).SetValue(this, type);
            MinPick = minPick;
            MineResist = mineResist;
        }
    }

    // The right tool aims at and breaks every kind of object in the game: books, torches, rails, furniture.
    public static void EveryObject()
    {
        Player p = SetupArena();
        var sys = new TerrariumSystem();
        MethodInfo updateMine = typeof(TerrariumSystem).GetMethod("UpdateMiningProgress", Any);
        Item tool = MakePick(ItemID.PickaxeAxe, 250, 10);
        tool.axe = 50;
        tool.hammer = 100;
        p.inventory[0] = tool;
        p.selectedItem = 0;
        Main.hardMode = true;
        const int x = 180;
        int tried = 0;
        var missed = new List<string>();
        for (ushort type = 0; type < TileID.Count; type++)
        {
            bool platform = TileID.Sets.Platforms[type];
            if (Main.tileSolid[type] && !Main.tileSolidTop[type] || Main.tileCut[type] || World3D.IsTree(type)
                || type is TileID.MysticSnakeRope or TileID.Cobweb)
                continue;
            tried++;
            if (platform)
                World3D.Reset(); // a dug platform stays dug when the test puts the next one there
            var data = Terraria.ObjectData.TileObjectData.GetTileData(type, 0);
            int width = data?.Width ?? 1, height = data?.Height ?? 1, top = FloorY - height;
            World3D.EditTiles(new World3D.EditRegion(x, top, x + width - 1, FloorY - 1), () =>
            {
                for (int i = 0; i < width; i++)
                    for (int j = 0; j < height; j++)
                        SyntheticWorld.Set(x + i, top + j, type, i * 18, j * 18);
                return true;
            });
            int layer = platform ? World3D.Home(x, top) : PropTarget3D.LayerOf(x, top);
            var eye = new Vector3(x + 0.5f, -top - 0.1f, layer + 3f);
            int swings = 0;
            for (; swings < 12 && Main.tile[x, top].HasTile; swings++)
            {
                if (!PropTarget3D.TryFind(eye, -Vector3.UnitZ, 6f, tool, out Raycast3D.HitResult hit) || hit.Tx != x || hit.Ty != top)
                    break;
                updateMine.Invoke(sys, new object[] { p, hit, -Vector3.UnitZ });
            }
            if (Main.tile[x, top].HasTile)
                missed.Add($"{TileID.Search.GetName(type)} ({(swings == 0 ? "not aimed at" : "does not break")})");
            World3D.EditTiles(new World3D.EditRegion(x, top, x + width - 1, FloorY - 1), () =>
            {
                for (int i = 0; i < width; i++)
                    for (int j = 0; j < height; j++)
                        SyntheticWorld.Clear(x + i, top + j);
                return true;
            });
        }
        Main.hardMode = false;
        Console.WriteLine($"  {tried} kinds of object, {missed.Count} missed");
        Checks.Assert(missed.Count == 0, string.Join(", ", missed));
        SyntheticWorld.Set(x, FloorY - 1, TileID.Books);
        Checks.Assert(!PropTarget3D.TryFind(new Vector3(x + 0.5f, -FloorY + 0.5f, PropTarget3D.LayerOf(x, FloorY - 1) + 3f), -Vector3.UnitZ, 6f,
            new Item { type = ItemID.CopperBroadsword, damage = 8 }, out _), "a sword mines books");
    }

    // Item 1: Pickaxe power gates (vanilla + modded MinPick/MineResist),
    // pickSpeed/useTime cooldown, tileBoost reach, on HomeZ and off HomeZ.
    public static void Pickaxe()
    {
        Player p = SetupArena();
        var sys = new TerrariumSystem();
        MethodInfo updateMine = typeof(TerrariumSystem).GetMethod("UpdateMiningProgress", Any);
        FieldInfo cooldownField = typeof(TerrariumSystem).GetField("_mineCooldown", Any);

        Item copper = MakePick(ItemID.CopperPickaxe, 35, 15, tileBoost: -1);
        Item gold = MakePick(ItemID.GoldPickaxe, 55, 17, tileBoost: 0);
        Item nightmare = MakePick(ItemID.NightmarePickaxe, 65, 15, tileBoost: 0);
        Item molten = MakePick(ItemID.MoltenPickaxe, 100, 18, tileBoost: 0);
        Item cobaltPick = MakePick(ItemID.CobaltPickaxe, 110, 13, tileBoost: 0);
        Item mythrilPick = MakePick(ItemID.MythrilPickaxe, 150, 10, tileBoost: 0);
        Item adamantitePick = MakePick(ItemID.AdamantitePickaxe, 180, 7, tileBoost: 0);
        Item pickaxeAxe = MakePick(ItemID.PickaxeAxe, 200, 7, tileBoost: 0);
        Item picksaw = MakePick(ItemID.Picksaw, 210, 6, tileBoost: 1);
        Item laserDrill = MakePick(ItemID.LaserDrill, 210, 6, tileBoost: 10, channel: true);

        void PlaceAt(int tx, int ty, int z, ushort tileType)
        {
            if (z == World3D.HomeZ)
            {
                SyntheticWorld.Set(tx, ty, tileType);
                World3D.Reset();
            }
            else
            {
                World3D.MineBlock(tx, ty, z);
                Checks.Assert(World3D.PlaceBlock(tx, ty, z, tileType), $"failed to place tile {tileType} at ({tx},{ty},{z})");
            }
        }

        void AssertBlocked(Item tool, int tx, int ty, int z, ushort tileType, string label)
        {
            PlaceAt(tx, ty, z, tileType);
            p.inventory[0] = tool;
            p.selectedItem = 0;
            SandboxHooks.HasMiningTarget = false;
            SandboxHooks.MiningProgress = 0f;
            int hits = SwingUntilBreak(sys, updateMine, p, tx, ty, z, 12);
            Checks.Assert(hits == -1, $"{label} (z={z}): broke in {hits} hits with pick={tool.pick}, should be blocked");
            Checks.Assert(SandboxHooks.MiningProgress == 0f, $"{label} (z={z}): too-weak pickaxe left progress {SandboxHooks.MiningProgress}");
        }

        void AssertBreaks(Item tool, int tx, int ty, int z, ushort tileType, int expectedHits, string label)
        {
            PlaceAt(tx, ty, z, tileType);
            p.inventory[0] = tool;
            p.selectedItem = 0;
            int hits = SwingUntilBreak(sys, updateMine, p, tx, ty, z, expectedHits + 5);
            Checks.Assert(hits == expectedHits, $"{label} (z={z}): broke in {hits} hits, expected {expectedHits} (pick={tool.pick})");
        }

        // Test both on HomeZ and off HomeZ (HomeZ + 20)
        foreach (int z in new[] { World3D.HomeZ, World3D.HomeZ + 20 })
        {
            // Dungeon brick ABOVE ground (y = 100 <= worldSurface 120): Copper breaks in 6 hits (35/2 = 17 -> 6*17=102)
            AssertBreaks(copper, 140, 100, z, TileID.BlueDungeonBrick, 6, "dungeon brick above ground");

            // Dungeon brick BELOW ground (y = 148 > 120, x = 140 < 0.35*500=175): Copper & Nightmare blocked, Molten breaks in 2 hits
            AssertBlocked(copper, 140, 148, z, TileID.BlueDungeonBrick, "dungeon brick below ground (copper)");
            AssertBlocked(nightmare, 140, 148, z, TileID.BlueDungeonBrick, "dungeon brick below ground (nightmare)");
            AssertBreaks(molten, 140, 148, z, TileID.BlueDungeonBrick, 2, "dungeon brick below ground (molten)");

            // Hellstone (65%): Copper & Gold blocked, Nightmare breaks in 4 hits (65/2 = 32 -> 4 hits)
            AssertBlocked(copper, 142, 148, z, TileID.Hellstone, "hellstone (copper)");
            AssertBlocked(gold, 142, 148, z, TileID.Hellstone, "hellstone (gold)");
            AssertBreaks(nightmare, 142, 148, z, TileID.Hellstone, 4, "hellstone (nightmare)");

            // Hardmode ores: Cobalt (100%), Mythril (110%), Adamantite (150%), Chlorophyte (200%)
            AssertBlocked(nightmare, 144, 148, z, TileID.Cobalt, "cobalt (nightmare)");
            AssertBreaks(molten, 144, 148, z, TileID.Cobalt, 2, "cobalt (molten)");

            AssertBlocked(molten, 145, 148, z, TileID.Mythril, "mythril (molten)");
            AssertBreaks(cobaltPick, 145, 148, z, TileID.Mythril, 3, "mythril (cobalt)");

            AssertBlocked(cobaltPick, 146, 148, z, TileID.Adamantite, "adamantite (cobalt)");
            AssertBreaks(mythrilPick, 146, 148, z, TileID.Adamantite, 3, "adamantite (mythril)");

            AssertBlocked(adamantitePick, 147, 148, z, TileID.Chlorophyte, "chlorophyte (adamantite)");
            AssertBreaks(pickaxeAxe, 147, 148, z, TileID.Chlorophyte, 3, "chlorophyte (pickaxe axe)");

            // Lihzahrd Brick (210%): Pickaxe Axe (200%) blocked, Picksaw (210%) breaks in 2 hits (210/4 = 52 -> 2 hits)
            AssertBlocked(copper, 148, 148, z, TileID.LihzahrdBrick, "lihzahrd (copper)");
            AssertBlocked(pickaxeAxe, 148, 148, z, TileID.LihzahrdBrick, "lihzahrd (pickaxe axe)");
            AssertBreaks(picksaw, 148, 148, z, TileID.LihzahrdBrick, 2, "lihzahrd (picksaw)");

            // Normal pace check: Copper Pickaxe on Dirt (2 hits) and Stone (3 hits)
            AssertBreaks(copper, 149, 148, z, TileID.Dirt, 2, "dirt (copper)");
            AssertBreaks(copper, 149, 148, z, TileID.Stone, 3, "stone (copper)");
        }

        // Modded MinPick & MineResist check (on HomeZ and off HomeZ)
        ushort modType = TileID.Count;
        var tilesList = (IList<ModTile>)typeof(TileLoader).GetField("tiles", Any).GetValue(null);
        int prevTileCount = TileLoader.TileCount;
        bool[] origSolid = Main.tileSolid, origTop = Main.tileSolidTop, origNoFail = Main.tileNoFail,
            origDungeon = Main.tileDungeon, origRope = Main.tileRope, origAxe = Main.tileAxe, origHammer = Main.tileHammer;
        try
        {
            static void Grow(ref bool[] arr, int size) { Array.Resize(ref arr, size); }
            int newSize = modType + 1;
            Grow(ref Main.tileSolid, newSize); Main.tileSolid[modType] = true;
            Grow(ref Main.tileSolidTop, newSize); Main.tileSolidTop[modType] = false;
            Grow(ref Main.tileNoFail, newSize); Main.tileNoFail[modType] = false;
            Grow(ref Main.tileDungeon, newSize); Main.tileDungeon[modType] = false;
            Grow(ref Main.tileRope, newSize); Main.tileRope[modType] = false;
            Grow(ref Main.tileAxe, newSize); Main.tileAxe[modType] = false;
            Grow(ref Main.tileHammer, newSize); Main.tileHammer[modType] = false;
            tilesList.Add(new FakeModTile(modType, minPick: 120, mineResist: 2f));
            typeof(TileLoader).GetField("nextTile", Any).SetValue(null, newSize);

            foreach (int z in new[] { World3D.HomeZ, World3D.HomeZ + 20 })
            {
                AssertBlocked(cobaltPick, 152, 148, z, modType, "modded tile MinPick=120 (cobalt 110)");
                // Mythril 150 / MineResist 2f = 75 -> 2 hits to reach 100
                AssertBreaks(mythrilPick, 152, 148, z, modType, 2, "modded tile MineResist=2 (mythril 150)");
            }
        }
        finally
        {
            if (tilesList.Count > 0 && tilesList[^1] is FakeModTile)
                tilesList.RemoveAt(tilesList.Count - 1);
            typeof(TileLoader).GetField("nextTile", Any).SetValue(null, prevTileCount);
            Main.tileSolid = origSolid;
            Main.tileSolidTop = origTop;
            Main.tileNoFail = origNoFail;
            Main.tileDungeon = origDungeon;
            Main.tileRope = origRope;
            Main.tileAxe = origAxe;
            Main.tileHammer = origHammer;
            SyntheticWorld.Clear(152, 148);
            World3D.Reset();
        }

        // Mining speed: pickSpeed & useTime (and drills ignore pickSpeed like vanilla)
        PlaceAt(153, 148, World3D.HomeZ, TileID.Stone);
        p.inventory[0] = copper;
        p.selectedItem = 0;
        p.pickSpeed = 1.0f;
        updateMine.Invoke(sys, new object[] { p, new Raycast3D.HitResult(153, 148, World3D.HomeZ, -1, 0, 0, 2f), Vector3.UnitX });
        float cdBase = (float)cooldownField.GetValue(sys);

        p.pickSpeed = 0.25f;
        updateMine.Invoke(sys, new object[] { p, new Raycast3D.HitResult(153, 148, World3D.HomeZ, -1, 0, 0, 2f), Vector3.UnitX });
        float cdFast = (float)cooldownField.GetValue(sys);
        Checks.Assert(MathF.Abs(cdBase - 15f / 60f) < 0.005f, $"base pick cooldown was {cdBase:F3}s, expected 0.250s");
        Checks.Assert(cdFast < 0.08f, $"pickSpeed=0.25 cooldown was {cdFast:F3}s, expected ~0.050s");

        // A swing lasts exactly its ticks, and the setting makes it that much shorter.
        for (int ticks = 1; ticks <= 40; ticks++)
        {
            int took = 0;
            for (float left = ticks / 60f; left > 0f; took++)
                left = TerrariumSystem.CoolDown(left, 1f / 60f);
            Checks.Assert(took == ticks, $"a swing of {ticks} ticks took {took}");
        }
        Checks.Assert(MathF.Abs(Building3D.MineCooldown(cdBase, 2) - cdBase / 2f) < 1e-5f, "the setting does not speed up mining");

        // Drill (channel=true) uses useTime directly, unaffected by pickSpeed
        PlaceAt(154, 148, World3D.HomeZ, TileID.LihzahrdBrick);
        p.inventory[0] = laserDrill;
        p.pickSpeed = 0.25f;
        updateMine.Invoke(sys, new object[] { p, new Raycast3D.HitResult(154, 148, World3D.HomeZ, -1, 0, 0, 2f), Vector3.UnitX });
        float cdDrill = (float)cooldownField.GetValue(sys);
        Checks.Assert(MathF.Abs(cdDrill - 6f / 60f) < 0.005f, $"drill cooldown was {cdDrill:F3}s, expected 0.100s");

        // tileBoost reach check
        MethodInfo toolReach = typeof(TerrariumSystem).GetMethod("ToolReach", Any);
        Checks.Assert(toolReach != null, "TerrariumSystem.ToolReach missing");
        float rCopper = (float)toolReach.Invoke(null, new object[] { p, copper, 7f, false });
        float rMolten = (float)toolReach.Invoke(null, new object[] { p, molten, 7f, false });
        float rPicksaw = (float)toolReach.Invoke(null, new object[] { p, picksaw, 7f, false });
        float rLaser = (float)toolReach.Invoke(null, new object[] { p, laserDrill, 7f, false });
        Checks.Assert(rCopper < rMolten && rMolten < rPicksaw && rPicksaw < rLaser && MathF.Abs((rLaser - rMolten) - 10f) < 0.01f,
            $"tileBoost reach wrong: copper={rCopper}, molten={rMolten}, picksaw={rPicksaw}, laser={rLaser}");

        // Mining swell progress & InstantMine still work
        PlaceAt(155, 148, World3D.HomeZ, TileID.Stone);
        p.inventory[0] = copper;
        p.pickSpeed = 1f;
        updateMine.Invoke(sys, new object[] { p, new Raycast3D.HitResult(155, 148, World3D.HomeZ, -1, 0, 0, 2f), Vector3.UnitX });
        Checks.Assert(SandboxHooks.HasMiningTarget && SandboxHooks.MiningProgress >= 0.30f && SandboxHooks.MiningProgress < 0.50f,
            $"mining swell progress wrong after 1 hit: has={SandboxHooks.HasMiningTarget}, prog={SandboxHooks.MiningProgress}");

        SandboxHooks.InstantMine = true;
        PlaceAt(156, 148, World3D.HomeZ, TileID.Stone);
        int instantHits = SwingUntilBreak(sys, updateMine, p, 156, 148, World3D.HomeZ, 3);
        SandboxHooks.InstantMine = false;
        Checks.Assert(instantHits == 1, $"InstantMine took {instantHits} hits");
    }

    private static Item MakeTool(int id, int pick = 0, int axe = 0, int hammer = 0, int useTime = 15, int tileBoost = 0) => new()
    {
        type = id,
        pick = pick,
        axe = axe,
        hammer = hammer,
        useTime = useTime,
        useAnimation = useTime,
        tileBoost = tileBoost,
        stack = 1,
        maxStack = 1,
        attackSpeedOnlyAffectsWeaponAnimation = true
    };

    // Item 2: Axe power/speed on trees & cactus, hammer power on Shadow Orbs & walls,
    // Demon/Crimson Altar hardmode + >=80% hammer gate (hurts for half HP if not allowed),
    // and vanilla block sloping on HomeZ with 3D mesh geometry for half/sloped blocks.
    public static void AxeAndHammer()
    {
        Player p = SetupArena();
        var sys = new TerrariumSystem();
        MethodInfo updateMine = typeof(TerrariumSystem).GetMethod("UpdateMiningProgress", Any);
        MethodInfo chopTree = typeof(TerrariumSystem).GetMethod("TryChopTree", Any);
        FieldInfo cooldownField = typeof(TerrariumSystem).GetField("_mineCooldown", Any);

        // 1. Axe power & speed on Trees and Cactus
        Item copperAxe = MakeTool(ItemID.CopperAxe, axe: 7, useTime: 21);
        Item moltenHamaxe = MakeTool(ItemID.MoltenHamaxe, axe: 30, hammer: 70, useTime: 14);

        int ChopCount(Item axe, ushort tileType, int tx, int ty, out float cd)
        {
            SyntheticWorld.Set(tx, ty, tileType);
            World3D.Reset();
            p.inventory[0] = axe;
            p.selectedItem = 0;
            float z = World3D.GetPropZ(tx, ty, tileType);
            var eye = new Vector3(tx + 0.5f, -ty - 0.5f, z + 2.5f);
            cd = 0f;
            for (int hit = 1; hit <= 30; hit++)
            {
                bool did = (bool)chopTree.Invoke(sys, new object[] { eye, -Vector3.UnitZ });
                Checks.Assert(did, $"axe failed to hit {tileType} on swing {hit}");
                cd = (float)cooldownField.GetValue(sys);
                if (!Main.tile[tx, ty].HasTile)
                    return hit;
            }
            return -1;
        }

        // Copper Axe (axe=7 -> 8 dmg/hit -> 13 hits, cd=21/60=0.35s) vs Molten Hamaxe (axe=30 -> 36 dmg/hit -> 3 hits, cd=14/60)
        int copperTreeHits = ChopCount(copperAxe, TileID.Trees, 140, FloorY - 1, out float copperTreeCd);
        int moltenTreeHits = ChopCount(moltenHamaxe, TileID.Trees, 142, FloorY - 1, out float moltenTreeCd);
        int copperCactusHits = ChopCount(copperAxe, TileID.Cactus, 144, FloorY - 1, out _);
        Checks.Assert(copperTreeHits == 13, $"copper axe tree took {copperTreeHits} hits, expected 13");
        Checks.Assert(moltenTreeHits == 3, $"molten hamaxe tree took {moltenTreeHits} hits, expected 3");
        Checks.Assert(MathF.Abs(copperTreeCd - 21f / 60f) < 0.005f, $"copper axe cd={copperTreeCd:F3}s, expected 0.350s");
        Checks.Assert(MathF.Abs(moltenTreeCd - 14f / 60f) < 0.005f, $"molten hamaxe cd={moltenTreeCd:F3}s, expected 0.233s");
        Checks.Assert(copperCactusHits == 4, $"copper axe cactus took {copperCactusHits} hits, expected 4");

        // 2. Hammer power on Shadow Orbs
        Item woodHammer = MakeTool(ItemID.WoodenHammer, hammer: 25, useTime: 25);
        Item copperHammer = MakeTool(ItemID.CopperHammer, hammer: 35, useTime: 23);
        Item pwnhammer = MakeTool(ItemID.Pwnhammer, hammer: 80, useTime: 19);

        int HitSpecialUntilBreak(Item tool, ushort tileType, int tx, int ty, int maxSwings)
        {
            SyntheticWorld.Set(tx, ty, tileType);
            World3D.Reset();
            p.inventory[0] = tool;
            p.selectedItem = 0;
            var hit = new Raycast3D.HitResult(tx, ty, World3D.HomeZ, -1, 0, 0, 2f);
            for (int s = 1; s <= maxSwings; s++)
            {
                updateMine.Invoke(sys, new object[] { p, hit, Vector3.UnitX });
                if (!Main.tile[tx, ty].HasTile)
                    return s;
            }
            return -1;
        }

        Checks.Assert(HitSpecialUntilBreak(woodHammer, TileID.ShadowOrbs, 146, FloorY - 1, 10) == 4, "wooden hammer shadow orb should take 4 hits");
        Checks.Assert(HitSpecialUntilBreak(pwnhammer, TileID.ShadowOrbs, 146, FloorY - 1, 10) == 2, "pwnhammer shadow orb should take 2 hits");

        // 3. Demon Altar: pre-Hardmode or hammer < 80 fails and hurts player for half HP; Hardmode + hammer >= 80 breaks in 2 hits
        Main.hardMode = false;
        p.statLife = 500;
        p.immune = false;
        p.immuneTime = 0;
        Checks.Assert(HitSpecialUntilBreak(pwnhammer, TileID.DemonAltar, 148, FloorY - 1, 1) == -1, "altar broke pre-hardmode");
        Checks.Assert(p.statLife < 400, $"hitting altar pre-hardmode did not hurt player (life={p.statLife})");

        Main.hardMode = true;
        p.statLife = 500;
        p.immune = false;
        p.immuneTime = 0;
        Checks.Assert(HitSpecialUntilBreak(copperHammer, TileID.DemonAltar, 148, FloorY - 1, 1) == -1, "altar broke with hammer<80");
        Checks.Assert(p.statLife < 400, $"hitting altar with weak hammer did not hurt player (life={p.statLife})");

        p.statLife = 500;
        p.immune = false;
        p.immuneTime = 0;
        int altarHits = HitSpecialUntilBreak(pwnhammer, TileID.DemonAltar, 148, FloorY - 1, 5);
        Checks.Assert(altarHits == 2 && p.statLife == 500, $"pwnhammer hardmode altar took {altarHits} hits, life={p.statLife}");

        // 4. Wall hammering: CanPlayerSmashWall + hammer * 1.5 damage
        MethodInfo hammerWall = typeof(TerrariumSystem).GetMethod("TryHammerWallAt", Any);
        Checks.Assert(hammerWall != null, "TerrariumSystem.TryHammerWallAt missing");
        // Enclosed 3x3 unsafe dirt wall -> center cannot be hammered
        Checks.Assert(!Main.wallHouse[WallID.DirtUnsafe], "2D ref failed: DirtUnsafe is a house wall");
        for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
                SyntheticWorld.Wall(155 + dx, FloorY - 3 + dy, WallID.DirtUnsafe);
        p.inventory[0] = pwnhammer;
        p.selectedItem = 0;
        hammerWall.Invoke(sys, new object[] { p, 155, FloorY - 3, Vector3.UnitZ });
        Checks.Assert(Main.tile[155, FloorY - 3].WallType == WallID.DirtUnsafe, "broke enclosed natural wall");
        // House wall (Wood): wooden hammer (25 * 1.5 = 37) takes 3 hits; pwnhammer (80 * 1.5 = 120) takes 1 hit
        SyntheticWorld.Wall(160, FloorY - 3, WallID.Wood);
        p.inventory[0] = woodHammer;
        int wallHits = 0;
        for (int s = 1; s <= 5 && Main.tile[160, FloorY - 3].WallType != WallID.None; s++)
        {
            hammerWall.Invoke(sys, new object[] { p, 160, FloorY - 3, Vector3.UnitZ });
            wallHits = s;
        }
        Checks.Assert(wallHits == 3 && Main.tile[160, FloorY - 3].WallType == WallID.None, $"wood hammer wall took {wallHits} hits, expected 3");
        SyntheticWorld.Wall(161, FloorY - 3, WallID.Wood);
        p.inventory[0] = pwnhammer;
        hammerWall.Invoke(sys, new object[] { p, 161, FloorY - 3, Vector3.UnitZ });
        Checks.Assert(Main.tile[161, FloorY - 3].WallType == WallID.None, "pwnhammer did not break house wall in 1 hit");

        // 5. Block sloping on HomeZ + 3D mesh renders half-block & sloped wedge
        MethodInfo poundBlock = typeof(TerrariumSystem).GetMethod("TryPoundBlock", Any);
        Checks.Assert(poundBlock != null, "TerrariumSystem.TryPoundBlock missing");
        SyntheticWorld.Set(165, FloorY - 1, TileID.Stone);
        World3D.Reset();
        p.inventory[0] = pwnhammer;
        var blockHit = new Raycast3D.HitResult(165, FloorY - 1, World3D.HomeZ, -1, 0, 0, 2f);
        Checks.Assert((bool)poundBlock.Invoke(sys, new object[] { p, blockHit, Vector3.UnitX }), "pound 1 failed");
        Checks.Assert(Main.tile[165, FloorY - 1].IsHalfBlock && Main.tile[165, FloorY - 1].Slope == 0, "click 1 did not make half block");

        var seenSlopes = new HashSet<SlopeType>();
        for (int i = 0; i < 4; i++)
        {
            Checks.Assert((bool)poundBlock.Invoke(sys, new object[] { p, blockHit, Vector3.UnitX }), $"pound slope {i} failed");
            seenSlopes.Add(Main.tile[165, FloorY - 1].Slope);
        }
        Checks.Assert(seenSlopes.Count == 4 && !seenSlopes.Contains(SlopeType.Solid), $"did not cycle all 4 slopes: {string.Join(",", seenSlopes)}");
        Checks.Assert((bool)poundBlock.Invoke(sys, new object[] { p, blockHit, Vector3.UnitX }), "pound back to solid failed");
        Checks.Assert(!Main.tile[165, FloorY - 1].IsHalfBlock && Main.tile[165, FloorY - 1].Slope == SlopeType.Solid, "did not return to solid block");

        // Verify 3D chunk mesh actually emits half-block and wedge vertices on HomeZ
        Checks.Assert(World3D.PlaceBlock(170, FloorY - 1, World3D.HomeZ, TileID.Stone), "place half block");
        Tile halfT = Main.tile[170, FloorY - 1];
        halfT.IsHalfBlock = true;
        Checks.Assert(World3D.PlaceBlock(174, FloorY - 1, World3D.HomeZ, TileID.Stone), "place slope block");
        Tile slopeT = Main.tile[174, FloorY - 1];
        slopeT.Slope = SlopeType.SlopeDownLeft;
        var renderer = (Renderer3D)typeof(RendererChecks).GetMethod("NewRenderer", Any).Invoke(null, null);
        typeof(RendererChecks).GetMethod("Settle", Any).Invoke(null, new object[] { renderer,
            typeof(RendererChecks).GetMethod("View", Any).Invoke(null, new object[] { 172, FloorY - 2, false }) });
        var chunk = renderer.Chunks.Single(c => c.Core.Contains(170, FloorY - 1));
        float yBot = -FloorY;
        float yTop = -(FloorY - 1);
        var halfVerts = chunk.CpuVertices.Where(v =>
            v.Position.X >= 169.99f && v.Position.X <= 171.01f
            && v.Position.Y >= yBot + 0.01f && v.Position.Y <= yTop + 0.01f
            && v.Position.Z >= World3D.HomeZ - 0.01f && v.Position.Z <= World3D.HomeZ + 1.01f).ToList();
        Checks.Assert(halfVerts.Count > 0 && halfVerts.Max(v => v.Position.Y) <= yBot + 0.51f,
            $"half-block mesh not half height (count={halfVerts.Count}, maxY={(halfVerts.Count > 0 ? halfVerts.Max(v => v.Position.Y) : 0)})");
        var slopeChunk = renderer.Chunks.Single(c => c.Core.Contains(174, FloorY - 1));
        var slopeVerts = slopeChunk.CpuVertices.Where(v =>
            v.Position.X >= 173.99f && v.Position.X <= 175.01f
            && v.Position.Y >= yBot + 0.01f && v.Position.Y <= yTop + 0.01f
            && v.Position.Z >= World3D.HomeZ - 0.01f && v.Position.Z <= World3D.HomeZ + 1.01f).ToList();
        // SlopeDownLeft has no vertex at top-right (x=175, y=yTop)
        bool hasTopRight = slopeVerts.Any(v => MathF.Abs(v.Position.X - 175f) < 0.01f && MathF.Abs(v.Position.Y - yTop) < 0.01f);
        bool hasTopLeft = slopeVerts.Any(v => MathF.Abs(v.Position.X - 174f) < 0.01f && MathF.Abs(v.Position.Y - yTop) < 0.01f);
        Checks.Assert(slopeVerts.Count > 0 && hasTopLeft && !hasTopRight,
            $"SlopeDownLeft mesh wrong (count={slopeVerts.Count}, topLeft={hasTopLeft}, topRight={hasTopRight})");
    }

    // Item 3: Actuated blocks are non-solid in 3D for player, mobs and projectiles,
    // remain visible/targetable, and are drawn dimmed (~40% brightness).
    public static void ActuatedBlocks()
    {
        Player p = SetupArena();
        int hz = World3D.HomeZ;
        int offZ = hz + 20;

        // 1. Actuated wall on HomeZ: non-solid, still visible (TryGetTileType == true)
        for (int y = FloorY - 3; y <= FloorY - 1; y++)
        {
            Checks.Assert(World3D.PlaceBlock(160, y, hz, TileID.Stone), "place wall on HomeZ");
            Tile t = Main.tile[160, y];
            t.IsActuated = true;
        }
        Checks.Assert(!World3D.IsSolid(160, FloorY - 1, hz), "actuated stone on HomeZ is still solid");
        Checks.Assert(World3D.TryGetTileType(160, FloorY - 1, hz, out ushort actType) && actType == TileID.Stone,
            "actuated stone disappeared from TryGetTileType");

        // Actuated platform on HomeZ is non-solid too
        SyntheticWorld.Set(162, FloorY - 2, TileID.Platforms);
        Tile plat = Main.tile[162, FloorY - 2];
        plat.IsActuated = true;
        World3D.Reset();
        // Re-place our HomeZ wall after Reset
        for (int y = FloorY - 3; y <= FloorY - 1; y++)
        {
            SyntheticWorld.Set(160, y, TileID.Stone);
            Tile t = Main.tile[160, y];
            t.IsActuated = true;
        }
        World3D.Reset();
        Checks.Assert(!World3D.IsPlatform(162, FloorY - 2, hz), "actuated platform on HomeZ is still a platform");

        // 2. Player3D passes right through actuated HomeZ wall
        var body = new Player3D { Position = new Vector3(157.5f, -FloorY, hz + 0.5f) };
        for (int t = 0; t < 120; t++)
            body.Walk(1f / 60f, 1f, 0f, false, false, false, p);
        Checks.Assert(body.Position.X > 161.5f, $"Player3D blocked by actuated wall: x={body.Position.X:F2}");

        // 3. Mob (Enemy3D) passes right through actuated HomeZ wall
        RangedChecks.Setup();
        Main.dayTime = false;
        // Build actuated wall across HomeZ +/- 1 with solid flanking walls at HomeZ +/- 2 so the zombie must pass through it
        for (int y = FloorY - 5; y <= FloorY - 1; y++)
        {
            SyntheticWorld.Set(160, y, TileID.Stone);
            Tile t = Main.tile[160, y];
            t.IsActuated = true;
        }
        World3D.Reset();
        for (int y = FloorY - 5; y <= FloorY - 1; y++)
        {
            World3D.SetActuated(160, y, hz - 1, true);
            World3D.SetActuated(160, y, hz + 1, true);
            World3D.PlaceBlock(160, y, hz - 2, TileID.Stone);
            World3D.PlaceBlock(160, y, hz + 2, TileID.Stone);
        }
        RangedChecks.Stand(164, hz + 0.5f);
        NPC zombie = RangedChecks.Spawn(NPCID.Zombie, 158, hz + 0.5f);
        PropertyInfo active3D = typeof(TerrariumSystem).GetProperty("Active3D", Any);
        active3D.SetValue(null, true);
        try
        {
            for (int t = 0; t < 240 && Enemy3D.GetWorldCenter(zombie).X <= 161.5f; t++)
            {
                zombie.life = zombie.lifeMax;
                Main.player[0].statLife = 500;
                RangedChecks.Tick();
            }
            float zomX = Enemy3D.GetWorldCenter(zombie).X;
            zombie.active = false;
            Checks.Assert(zomX > 161f, $"Enemy3D blocked by actuated wall: x={zomX:F2}");

            // 4. Projectiles pass through actuated wall both on HomeZ and off HomeZ
            ProjectileChecks.Setup();
            active3D.SetValue(null, true);
            for (int y = FloorY - 3; y <= FloorY - 1; y++)
            {
                SyntheticWorld.Set(160, y, TileID.Stone);
                Tile t = Main.tile[160, y];
                t.IsActuated = true;
            }
            World3D.Reset();
            // Clear corridor off HomeZ so only our placed actuated wall stands at x=160, z=offZ
            for (int x = 155; x <= 165; x++)
                for (int y = FloorY - 4; y <= FloorY - 1; y++)
                    World3D.MineBlock(x, y, offZ);
            MethodInfo setActuated = typeof(World3D).GetMethod("SetActuated", Any);
            Checks.Assert(setActuated != null, "World3D.SetActuated missing");
            for (int y = FloorY - 3; y <= FloorY - 1; y++)
            {
                Checks.Assert(World3D.PlaceBlock(160, y, offZ, TileID.Stone), "place off-HomeZ wall");
                setActuated.Invoke(null, new object[] { 160, y, offZ, true });
                Checks.Assert(!World3D.IsSolid(160, y, offZ), "off-HomeZ actuated stone is still solid");
            }
            // Fire projectile on HomeZ and off HomeZ through x=160
            foreach (float projZ in new[] { hz + 0.5f, offZ + 0.5f })
            {
                TerrariumSystem.Player.Position = new Vector3(157.5f, -FloorY, projZ);
                TerrariumSystem.Player.SyncToTerraria(Main.player[0]);
                int idx = Projectile.NewProjectile(new Terraria.DataStructures.EntitySource_Parent(Main.player[0]),
                    157.5f * 16f, (FloorY - 2) * 16f + 8f, 8f, 0f, ProjectileID.WoodenArrowFriendly, 10, 0f, 0);
                Projectile pr = Main.projectile[idx];
                pr.aiStyle = 0; // straight flight
                for (int t = 0; t < 20 && pr.active; t++)
                    pr.Update(idx);
                Checks.Assert(pr.active && pr.Center.X / 16f > 162f,
                    $"projectile at z={projZ} blocked by actuated wall (active={pr.active}, x={pr.Center.X / 16f:F2})");
                pr.active = false;
            }
        }
        finally
        {
            active3D.SetValue(null, false);
        }

        // 5. Visual dimming in 3D chunk mesh (normal vs actuated stone on HomeZ)
        SetupArena();
        Checks.Assert(World3D.PlaceBlock(170, FloorY - 1, hz, TileID.Stone), "place normal stone");
        Checks.Assert(World3D.PlaceBlock(174, FloorY - 1, hz, TileID.Stone), "place actuated stone");
        Tile dimT = Main.tile[174, FloorY - 1];
        dimT.IsActuated = true;
        var renderer = (Renderer3D)typeof(RendererChecks).GetMethod("NewRenderer", Any).Invoke(null, null);
        typeof(RendererChecks).GetMethod("Settle", Any).Invoke(null, new object[] { renderer,
            typeof(RendererChecks).GetMethod("View", Any).Invoke(null, new object[] { 172, FloorY - 2, false }) });
        float yBot = -FloorY, yTop = -(FloorY - 1);
        float AvgBrightness(int tx)
        {
            var chunk = renderer.Chunks.Single(c => c.Core.Contains(tx, FloorY - 1));
            var verts = chunk.CpuVertices.Where(v =>
                v.Position.X >= tx - 0.01f && v.Position.X <= tx + 1.01f
                && v.Position.Y >= yBot + 0.01f && v.Position.Y <= yTop + 0.01f
                && v.Position.Z >= hz - 0.01f && v.Position.Z <= hz + 1.01f).ToList();
            Checks.Assert(verts.Count > 0, $"no mesh vertices at ({tx}, {FloorY - 1}, {hz})");
            return verts.Average(v => (v.Color.R + v.Color.G + v.Color.B) / 3f);
        }
        float normalBright = AvgBrightness(170);
        float actuatedBright = AvgBrightness(174);
        Checks.Assert(actuatedBright < normalBright * 0.55f && actuatedBright > normalBright * 0.20f,
            $"actuated block not dimmed to ~40%: normal={normalBright:F1}, actuated={actuatedBright:F1}");
    }

    // Item 4: Sand, silt, slush and other falling blocks fall when their support is mined
    // or blown up off the vanilla 2D layer too, land, stack, hurt like vanilla, and settle
    // with zero idle work.
    public static void FallingBlocks()
    {
        Player p = SetupArena();
        int offZ = World3D.HomeZ + 20;
        // Clear open air corridor at offZ from FloorY-12..FloorY-1 and ensure solid floor at FloorY
        for (int x = 140; x <= 190; x++)
        {
            for (int y = FloorY - 12; y < FloorY; y++)
                World3D.MineBlock(x, y, offZ);
            if (!World3D.IsSolid(x, FloorY, offZ))
                World3D.PlaceBlock(x, FloorY, offZ, TileID.Stone);
        }

        Type fbType = typeof(World3D).Assembly.GetType("Terrarium3D.FallingBlocks3D");
        Checks.Assert(fbType != null, "FallingBlocks3D class missing");
        MethodInfo step = fbType.GetMethod("Step", Any);
        PropertyInfo activeCount = fbType.GetProperty("ActiveCount", Any);
        PropertyInfo pendingCount = fbType.GetProperty("PendingCount", Any);
        Checks.Assert(step != null && activeCount != null && pendingCount != null, "FallingBlocks3D API missing");

        void SettleFalling(Player pl, Player3D p3d, int maxTicks = 180)
        {
            for (int t = 0; t < maxTicks; t++)
            {
                step.Invoke(null, new object[] { pl, p3d, 32 });
                if ((int)activeCount.GetValue(null) == 0 && (int)pendingCount.GetValue(null) == 0)
                    break;
            }
        }

        // 1. Mining support beneath stacked Sand + Silt + Slush off HomeZ -> all 3 fall and stack in order
        Checks.Assert(World3D.PlaceBlock(150, FloorY - 4, offZ, TileID.Stone), "place support");
        Checks.Assert(World3D.PlaceBlock(150, FloorY - 5, offZ, TileID.Sand), "place sand");
        Checks.Assert(World3D.PlaceBlock(150, FloorY - 6, offZ, TileID.Silt), "place silt");
        Checks.Assert(World3D.PlaceBlock(150, FloorY - 7, offZ, TileID.Slush), "place slush");

        Checks.Assert(World3D.MineBlock(150, FloorY - 4, offZ), "mine support");
        SettleFalling(null, null);

        Checks.Assert(!World3D.IsSolid(150, FloorY - 5, offZ) && !World3D.IsSolid(150, FloorY - 6, offZ) && !World3D.IsSolid(150, FloorY - 7, offZ),
            "falling blocks stayed floating after support mined");
        Checks.Assert(World3D.TryGetTileType(150, FloorY - 1, offZ, out ushort b1) && b1 == TileID.Sand, $"bottom landed block was {b1}, expected Sand");
        Checks.Assert(World3D.TryGetTileType(150, FloorY - 2, offZ, out ushort b2) && b2 == TileID.Silt, $"middle landed block was {b2}, expected Silt");
        Checks.Assert(World3D.TryGetTileType(150, FloorY - 3, offZ, out ushort b3) && b3 == TileID.Slush, $"top landed block was {b3}, expected Slush");

        // 2. Explosion (CarveSphereCrater) beneath Ebonsand, Crimsand, Pearlsand, ShellPile off HomeZ
        ushort[] others = { TileID.Ebonsand, TileID.Crimsand, TileID.Pearlsand, TileID.ShellPile };
        for (int i = 0; i < others.Length; i++)
        {
            int x = 156 + i * 3;
            Checks.Assert(World3D.PlaceBlock(x, FloorY - 4, offZ, TileID.Stone), "place blast support");
            Checks.Assert(World3D.PlaceBlock(x, FloorY - 5, offZ, others[i]), $"place {others[i]}");
            World3D.CarveSphereCrater(x, FloorY - 4, offZ, 0.5f);
        }
        SettleFalling(null, null);
        for (int i = 0; i < others.Length; i++)
        {
            int x = 156 + i * 3;
            Checks.Assert(World3D.TryGetTileType(x, FloorY - 1, offZ, out ushort landed) && landed == others[i],
                $"blasted falling block {others[i]} did not land at ({x}, {FloorY - 1}, {offZ}), got {landed}");
        }

        // 3. Falling sand hurts player at same Z, does NOT hurt player on another Z
        Checks.Assert(World3D.PlaceBlock(172, FloorY - 5, offZ, TileID.Stone), "place drop support");
        Checks.Assert(World3D.PlaceBlock(172, FloorY - 6, offZ, TileID.Sand), "place drop sand");
        p.statLife = 500; p.immune = false; p.immuneTime = 0;
        TerrariumSystem.Player.Position = new Vector3(172.5f, -FloorY, offZ + 0.5f);
        World3D.MineBlock(172, FloorY - 5, offZ);
        SettleFalling(p, TerrariumSystem.Player);
        Checks.Assert(p.statLife < 500, $"falling sand did not hurt player at same Z (life={p.statLife})");

        Checks.Assert(World3D.PlaceBlock(175, FloorY - 5, offZ, TileID.Stone), "place drop support 2");
        Checks.Assert(World3D.PlaceBlock(175, FloorY - 6, offZ, TileID.Sand), "place drop sand 2");
        p.statLife = 500; p.immune = false; p.immuneTime = 0;
        TerrariumSystem.Player.Position = new Vector3(175.5f, -FloorY, offZ + 10.5f);
        World3D.MineBlock(175, FloorY - 5, offZ);
        SettleFalling(p, TerrariumSystem.Player);
        Checks.Assert(p.statLife == 500, $"falling sand hurt player 10 layers away (life={p.statLife})");

        // 4. Falling sand hurts an active mob at the same Z
        RangedChecks.Setup();
        for (int y = FloorY - 10; y < FloorY; y++)
            World3D.MineBlock(178, y, offZ);
        if (!World3D.IsSolid(178, FloorY, offZ))
            World3D.PlaceBlock(178, FloorY, offZ, TileID.Stone);
        NPC mob = RangedChecks.Spawn(NPCID.Zombie, 178, offZ + 0.5f);
        mob.life = mob.lifeMax = 200;
        Checks.Assert(World3D.PlaceBlock(178, FloorY - 5, offZ, TileID.Stone), "place mob support");
        Checks.Assert(World3D.PlaceBlock(178, FloorY - 6, offZ, TileID.Sand), "place mob sand");
        World3D.MineBlock(178, FloorY - 5, offZ);
        SettleFalling(null, null);
        Checks.Assert(mob.life < 200, $"falling sand did not hurt mob (life={mob.life})");
        mob.active = false;

        // 5. Chest protection: sand directly supporting a 3D chest does NOT fall
        Checks.Assert(World3D.PlaceBlock(182, FloorY - 3, offZ, TileID.Stone), "place chest base");
        Checks.Assert(World3D.PlaceBlock(182, FloorY - 4, offZ, TileID.Sand), "place sand under chest");
        Checks.Assert(World3D.PlaceBlock(183, FloorY - 4, offZ, TileID.Stone), "place chest right support");
        Checks.Assert(Chest3D.Place(182, FloorY - 5, offZ, TileID.Containers, 0, ItemID.Chest), "place 3D chest");
        Checks.Assert(World3D.MineBlock(182, FloorY - 3, offZ), "mine under sand supporting chest");
        SettleFalling(null, null);
        Checks.Assert(World3D.TryGetTileType(182, FloorY - 4, offZ, out ushort underChest) && underChest == TileID.Sand,
            "sand supporting a 3D chest fell");

        // 6. Settled state does zero work and allocates 0 bytes
        Checks.Assert((int)activeCount.GetValue(null) == 0 && (int)pendingCount.GetValue(null) == 0, "falling blocks did not settle");
        var stepFn = step.CreateDelegate<Action<Player, Player3D, int>>();
        stepFn(p, TerrariumSystem.Player, 32); // warm JIT
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 60; i++)
            stepFn(p, TerrariumSystem.Player, 32);
        long allocAfter = GC.GetAllocatedBytesForCurrentThread();
        Checks.Assert(allocAfter - allocBefore == 0, $"settled FallingBlocks3D.Step allocated {allocAfter - allocBefore} bytes");
    }

    // Holding Shift picks the tool for what the crosshair is on and letting go brings the item back; any kind
    // of torch can be quick-placed, keeps its own colour and comes back as itself; the Smart Cursor builds past
    // an edge and keeps torches apart.
    public static void SmartTools()
    {
        Player p = SetupArena();
        var sys = new TerrariumSystem();
        int home = World3D.HomeZ, off = home + 20;
        for (int i = 0; i < p.inventory.Length; i++)
            p.inventory[i] = new Item();
        Item sword = p.inventory[0] = new Item { type = ItemID.CopperShortsword, stack = 1 };
        p.inventory[3] = MakeTool(ItemID.CopperPickaxe, pick: 35);
        p.inventory[4] = MakeTool(ItemID.CopperAxe, axe: 7);
        p.inventory[5] = MakeTool(ItemID.CopperHammer, hammer: 35);
        Item ice = p.inventory[20] = new Item { type = ItemID.IceTorch, stack = 5, maxStack = 9999, consumable = true, createTile = TileID.Torches, placeStyle = 9 };
        p.selectedItem = 0;

        SyntheticWorld.Set(140, FloorY - 1, TileID.Trees);
        SyntheticWorld.Set(146, FloorY - 1, TileID.DemonAltar);
        World3D.Reset();
        MethodInfo aimed = typeof(TerrariumSystem).GetMethod("AimedStrategy", Any);
        FieldInfo aimEye = typeof(TerrariumSystem).GetField("_aimEye", Any), aimDir = typeof(TerrariumSystem).GetField("_aimDir", Any);
        PropertyInfo target = typeof(TerrariumSystem).GetProperty("CurrentTarget", Any);
        void Look(Vector3 eye, Vector3 at, int expected, string what)
        {
            Vector3 dir = Vector3.Normalize(at - eye);
            aimEye.SetValue(sys, eye);
            aimDir.SetValue(sys, dir);
            target.SetValue(null, Raycast3D.Cast(eye, dir, 7f, out Raycast3D.HitResult hit) ? hit : null);
            object[] args = { p, 0, 0 };
            int strategy = (int)aimed.Invoke(sys, args);
            SmartTools3D.Select(p, (int)args[1], (int)args[2], strategy, keepTool: false);
            Checks.Assert(p.selectedItem == expected, $"Shift on {what} holds slot {p.selectedItem}, expected {expected}");
        }
        Vector3 TreeSpot(int x, ushort type) => new(x + 0.5f, -FloorY + 0.5f, World3D.GetPropZ(x, FloorY - 1, type));
        try
        {
            void OpenAround(Vector3 at)
            {
                for (int x = (int)at.X - 4; x <= (int)at.X + 4; x++)
                for (int y = FloorY - 4; y < FloorY; y++)
                for (int z = (int)at.Z - 1; z <= (int)at.Z + 1; z++)
                    if (World3D.IsSolid(x, y, z))
                        World3D.MineBlock(x, y, z);
            }
            Vector3 stand = new(125.5f, -FloorY + 2.5f, home + 0.5f);
            Look(stand, stand - Vector3.UnitY, 3, "the ground");
            Vector3 tree = TreeSpot(140, TileID.Trees);
            OpenAround(tree);
            Look(tree + new Vector3(-3f, 0f, 0f), tree, 4, "a tree");
            Vector3 altar = TreeSpot(146, TileID.DemonAltar);
            OpenAround(altar);
            Look(altar + new Vector3(3f, 0f, 0f), altar, 5, "an altar");
            Look(stand + Vector3.UnitY * 7f, stand + Vector3.UnitY * 7f + Vector3.UnitX, 20, "open air");
            Checks.Assert(p.nonTorch == 0, "Shift forgot the item to go back to");
            p.selectedItem = 3;
            SmartTools3D.Select(p, 125, 140, SmartTools3D.FarLight, keepTool: true);
            Checks.Assert(p.selectedItem == 3, "digging through a wall swapped the pickaxe for a torch");
            p.controlTorch = false;
            p.SmartSelectLookup();
            Checks.Assert(p.selectedItem == 0 && p.HeldItem == sword, "letting go of Shift did not bring the item back");

            // Quick torch with no plain torch in the bag.
            Checks.Assert(SmartTools3D.FindTorch(p, wet: false) == ice, "the quick torch key ignores ice torches");
            Checks.Assert(SmartTools3D.FindTorch(p, wet: true) == null, "an ice torch burns under water");
            World3D.MineBlock(130, FloorY - 1, off);
            Checks.Assert(Placing3D.Place(p, ice, 130, FloorY - 1, off) && ice.stack == 4, "ice torch not placed off the middle");
            ContentSamples.ItemsByType.TryAdd(ItemID.IceTorch, ice);
            Checks.Assert(SmartTools3D.TorchStyle(130, FloorY - 1, off) == 9, "an ice torch burns like a plain one");
            Checks.Assert(Placing3D.Take(130, FloorY - 1, off, TileID.Torches).Item == ItemID.IceTorch, "an ice torch comes back as another");

            // An axe shows the piece of tree it cuts: the one looked at, or with the Smart Cursor the foot of the trunk.
            MethodInfo find = typeof(TerrariumSystem).GetMethod("FindChopCell", Any), chop = typeof(TerrariumSystem).GetMethod("TryChopTree", Any);
            bool wasSmart = SandboxHooks.SmartCursorActive, wasInstant = SandboxHooks.InstantMine;
            try
            {
                SandboxHooks.InstantMine = true;
                p.selectedItem = 4;
                foreach (bool smart in new[] { false, true })
                    foreach (bool branch in new[] { false, true })
                    {
                        int foot = FloorY - 1, aimY = FloorY - 4, aimX = branch ? 159 : 160;
                        for (int y = FloorY - 8; y <= foot; y++)
                            SyntheticWorld.Set(160, y, TileID.Trees);
                        SyntheticWorld.Set(159, aimY, TileID.Trees, 44, 198);
                        World3D.Reset();
                        SandboxHooks.SmartCursorActive = smart;
                        Vector3 at = new(aimX + 0.5f, -aimY - 0.5f, World3D.GetPropZ(160, foot, TileID.Trees)), from = at + new Vector3(0f, 0f, 3f);
                        var cut = (SmartTools3D.Point3?)find.Invoke(null, new object[] { from, -Vector3.UnitZ, 6.5f });
                        var expected = smart ? (160, foot) : (aimX, aimY);
                        Checks.Assert(cut is { } c && (c.X, c.Y) == expected && c.Z == (int)MathF.Floor(at.Z), $"smart {smart}, branch {branch}: the axe shows {cut}, expected {expected}");
                        chop.Invoke(sys, new object[] { from, -Vector3.UnitZ });
                        Checks.Assert(!Main.tile[expected.Item1, expected.Item2].HasTile, $"smart {smart}, branch {branch}: the axe cut something else than it showed");
                    }
            }
            finally
            {
                (SandboxHooks.SmartCursorActive, SandboxHooks.InstantMine) = (wasSmart, wasInstant);
            }

            // Smart Cursor: past a ledge, and torches apart.
            for (int x = 200; x <= 220; x++)
            for (int y = FloorY - 8; y <= FloorY + 6; y++)
            for (int z = off - 10; z <= off + 10; z++)
                World3D.MineBlock(x, y, z);
            for (int x = 200; x <= 205; x++)
                World3D.PlaceBlock(x, FloorY, off, TileID.Stone);
            var body = new Player3D { Position = new Vector3(205.5f, -FloorY, off + 0.5f) };
            Vector3 eye = body.Position + new Vector3(0f, Player3D.EyeHeight, 0f);
            Vector3 ahead = Vector3.Normalize(new Vector3(206.9f, -FloorY - 0.5f, off + 0.5f) - eye);
            Checks.Assert(!Raycast3D.Cast(eye, ahead, 7f, out _), "the ledge is in the way of this check");
            Checks.Assert(SmartTools3D.FindBuildCell(eye, ahead, 7f, body, false, out var next) && next == new SmartTools3D.Point3(206, FloorY, off),
                $"building past a ledge went to {next}");
            Vector3 down = Vector3.Normalize(new Vector3(202.5f, -FloorY, off + 0.5f) - eye);
            Checks.Assert(SmartTools3D.FindTorchCell(eye, down, 7f, out var lit) && lit == new SmartTools3D.Point3(202, FloorY - 1, off), $"first torch went to {lit}");
            Checks.Assert(World3D.PlaceProp(lit.X, lit.Y, lit.Z, TileID.Torches), "first torch not placed");
            Checks.Assert(!SmartTools3D.FindTorchCell(eye, down, 7f, out var second)
                || Math.Max(Math.Abs(second.X - lit.X), Math.Max(Math.Abs(second.Y - lit.Y), Math.Abs(second.Z - lit.Z))) > SmartTools3D.TorchSpacing,
                $"a second torch crowds the first at {second}");

            // Smart Cursor with a pickaxe: a tunnel the player fits through, and not a block more.
            foreach (var (way, side, rows, what) in new[]
            {
                (new Vector3(1f, -0.2f, 0.1f), 0f, 3, "level"), (new Vector3(0.1f, 0.2f, -1f), 0f, 3, "level into the depth"),
                (new Vector3(-1f, 0f, 0f), 0.3f, 6, "level, standing across two blocks"), (new Vector3(0.05f, -1f, 0.1f), 0f, 1, "straight down"),
                (new Vector3(1f, -0.8f, 0f), 0f, 0, "down a slope"), (new Vector3(0.7f, 0.7f, 0.7f), 0f, 0, "up into a corner"),
            })
            {
                const int X = 250, Y = FloorY + 40;
                SyntheticWorld.Fill(X - 14, Y - 14, X + 14, Y + 14, TileID.Stone);
                World3D.Reset();
                for (int y = Y - 3; y < Y; y++)
                    for (int z = off; z <= off + 1; z++)
                        World3D.MineBlock(X, y, z);
                var digger = new Player3D { Position = new Vector3(X + 0.5f, -Y, off + 0.5f + side), OnGround = true };
                Vector3 look = Vector3.Normalize(way), start = digger.Position;
                var dug = new HashSet<SmartTools3D.Point3>();
                float before = 0f;
                for (int i = 0; i < 200 && Vector3.Distance(start, digger.Position) < 6f; i++)
                {
                    Vector3 from = digger.Position + new Vector3(0f, Player3D.EyeHeight, 0f);
                    if (SmartTools3D.FindDigCell(digger, from, look, 7f, out Raycast3D.HitResult block))
                    {
                        Checks.Assert(World3D.IsSolid(block.Tx, block.Ty, block.Z), $"{what}: the next block is air");
                        Checks.Assert(block.Distance >= before - 2.8f, $"{what}: it jumps from {before} back to {block.Distance}");
                        before = block.Distance;
                        World3D.MineBlock(block.Tx, block.Ty, block.Z);
                        dug.Add(new(block.Tx, block.Ty, block.Z));
                    }
                    if (i % 3 == 2) // follow the tunnel, as far as the body fits
                    {
                        float main = MathF.Max(MathF.Abs(look.X), MathF.Max(MathF.Abs(look.Y), MathF.Abs(look.Z)));
                        Vector3 move = new(MathF.Abs(look.X) * 3f < main ? 0f : look.X, MathF.Abs(look.Y) * 3f < main ? 0f : look.Y, MathF.Abs(look.Z) * 3f < main ? 0f : look.Z);
                        while (Vector3.Distance(start, digger.Position) < 6f && Fits(digger.Position + Vector3.Normalize(move) * 0.1f))
                            digger.Position += Vector3.Normalize(move) * 0.1f;
                    }
                }
                Checks.Assert(Vector3.Distance(start, digger.Position) >= 6f, $"{what}: the player got stuck after {Vector3.Distance(start, digger.Position)} blocks, {dug.Count} dug");
                if (rows > 0)
                    foreach (var slice in dug.GroupBy(c => way.X * way.X > 0.5f ? c.X : way.Z * way.Z > 0.5f ? c.Z : c.Y).SkipLast(7))
                        Checks.Assert(slice.Count() == rows, $"{what}: {slice.Count()} blocks in a slice, not {rows}");
            }

            static bool Fits(Vector3 feet)
            {
                for (float x = -1f; x <= 1f; x++)
                    for (float z = -1f; z <= 1f; z++)
                        for (float y = 0.03f; y < Player3D.Height; y += 0.4f)
                            if (World3D.IsSolid((int)MathF.Floor(feet.X + x * 0.32f), (int)MathF.Floor(-feet.Y - y), (int)MathF.Floor(feet.Z + z * 0.32f)))
                                return false;
                return true;
            }
        }
        finally
        {
            target.SetValue(null, null);
            p.nonTorch = -1;
            World3D.Reset();
            Placing3D.Reset();
        }
    }

    // Item 5: Grass seeds and Staff/Axe of Regrowth convert only matching unactuated
    // target blocks (never open air or wrong base), on Home and off-Home layers;
    // Extractinator accepts silt, slush and desert fossil and drops vanilla loot.
    public static void SeedsRegrowthExtractinator()
    {
        Player p = SetupArena();
        int hz = World3D.HomeZ;
        int offZ = hz + 20;
        for (int x = 140; x <= 190; x++)
            for (int y = FloorY - 8; y < FloorY; y++)
                World3D.MineBlock(x, y, offZ);

        // 1. Grass seeds MUST NOT place floating grass in open air
        Item grassSeed = new() { type = ItemID.GrassSeeds, createTile = TileID.Grass, stack = 5, maxStack = 9999, consumable = true };
        Checks.Assert(!Placing3D.Place(p, grassSeed, 150, FloorY - 2, hz) && grassSeed.stack == 5,
            "grass seeds placed floating grass in open air on HomeZ");
        Checks.Assert(!Placing3D.Place(p, grassSeed, 150, FloorY - 2, offZ) && grassSeed.stack == 5,
            "grass seeds placed floating grass in open air off HomeZ");

        // Grass seeds MUST NOT convert stone or mud or actuated dirt
        SyntheticWorld.Set(151, FloorY - 1, TileID.Stone);
        SyntheticWorld.Set(152, FloorY - 1, TileID.Mud);
        SyntheticWorld.Set(153, FloorY - 1, TileID.Dirt);
        Tile actDirt = Main.tile[153, FloorY - 1];
        actDirt.IsActuated = true;
        World3D.Reset();
        Checks.Assert(!Placing3D.Place(p, grassSeed, 151, FloorY - 1, hz) && grassSeed.stack == 5, "grass seeds converted stone");
        Checks.Assert(!Placing3D.Place(p, grassSeed, 152, FloorY - 1, hz) && grassSeed.stack == 5, "grass seeds converted mud");
        Checks.Assert(!Placing3D.Place(p, grassSeed, 153, FloorY - 1, hz) && grassSeed.stack == 5, "grass seeds converted actuated dirt");

        // Grass seeds convert unactuated Dirt on HomeZ and off HomeZ
        SyntheticWorld.Set(154, FloorY - 1, TileID.Dirt);
        World3D.Reset();
        Checks.Assert(Placing3D.Place(p, grassSeed, 154, FloorY - 1, hz) && grassSeed.stack == 4
            && Main.tile[154, FloorY - 1].TileType == TileID.Grass,
            "grass seeds failed to convert dirt on HomeZ");

        Checks.Assert(World3D.PlaceBlock(154, FloorY - 1, offZ, TileID.Dirt), "place off-Home dirt");
        Checks.Assert(Placing3D.Place(p, grassSeed, 154, FloorY - 1, offZ) && grassSeed.stack == 3
            && World3D.TryGetTileType(154, FloorY - 1, offZ, out ushort offGrass) && offGrass == TileID.Grass,
            "grass seeds failed to convert dirt off HomeZ");

        // Jungle grass seeds require Mud, NOT Dirt
        Item jungleSeed = new() { type = ItemID.JungleGrassSeeds, createTile = TileID.JungleGrass, stack = 3, maxStack = 9999, consumable = true };
        SyntheticWorld.Set(155, FloorY - 1, TileID.Dirt);
        SyntheticWorld.Set(156, FloorY - 1, TileID.Mud);
        World3D.Reset();
        Checks.Assert(!Placing3D.Place(p, jungleSeed, 155, FloorY - 1, hz) && jungleSeed.stack == 3, "jungle seeds converted dirt");
        Checks.Assert(Placing3D.Place(p, jungleSeed, 156, FloorY - 1, hz) && jungleSeed.stack == 2
            && Main.tile[156, FloorY - 1].TileType == TileID.JungleGrass,
            "jungle seeds failed to convert mud");

        // 2. Staff of Regrowth & Axe of Regrowth: Dirt->Grass, Stone->Moss, GrayBrick->MossBrick, NOT air/sand/actuated dirt
        MethodInfo tryRegrowth = typeof(Placing3D).GetMethod("TryUseRegrowth", Any);
        Checks.Assert(tryRegrowth != null, "Placing3D.TryUseRegrowth missing");
        Item staff = new() { type = ItemID.StaffofRegrowth, createTile = TileID.Grass, stack = 1, maxStack = 1 };
        Item axe = new() { type = ItemID.AcornAxe, createTile = TileID.Grass, axe = 30, stack = 1, maxStack = 1 };

        SyntheticWorld.Set(160, FloorY - 1, TileID.Dirt);
        SyntheticWorld.Set(161, FloorY - 1, TileID.Stone);
        SyntheticWorld.Set(162, FloorY - 1, TileID.GrayBrick);
        SyntheticWorld.Set(163, FloorY - 1, TileID.Sand);
        World3D.Reset();
        // Air and sand refused
        Checks.Assert(!(bool)tryRegrowth.Invoke(null, new object[] { p, staff, 164, FloorY - 2, hz }), "staff worked on air");
        Checks.Assert(!(bool)tryRegrowth.Invoke(null, new object[] { p, staff, 163, FloorY - 1, hz }), "staff worked on sand");
        // Dirt -> Grass (not consumed)
        Checks.Assert((bool)tryRegrowth.Invoke(null, new object[] { p, staff, 160, FloorY - 1, hz })
            && Main.tile[160, FloorY - 1].TileType == TileID.Grass && staff.stack == 1,
            "staff did not convert dirt to grass");
        // Axe of Regrowth: Stone -> Moss, GrayBrick -> MossBrick
        Checks.Assert((bool)tryRegrowth.Invoke(null, new object[] { p, axe, 161, FloorY - 1, hz })
            && Main.tileMoss[Main.tile[161, FloorY - 1].TileType] && axe.stack == 1,
            $"axe of regrowth did not grow moss on stone (got {Main.tile[161, FloorY - 1].TileType})");
        Checks.Assert((bool)tryRegrowth.Invoke(null, new object[] { p, axe, 162, FloorY - 1, hz })
            && TileID.Sets.tileMossBrick[Main.tile[162, FloorY - 1].TileType] && axe.stack == 1,
            $"axe of regrowth did not grow moss on gray brick (got {Main.tile[162, FloorY - 1].TileType})");
        // Off-Home Dirt -> Grass
        World3D.MineBlock(160, FloorY - 1, offZ);
        Checks.Assert(World3D.PlaceBlock(160, FloorY - 1, offZ, TileID.Dirt), "place off-Home dirt for regrowth");
        Checks.Assert((bool)tryRegrowth.Invoke(null, new object[] { p, staff, 160, FloorY - 1, offZ })
            && World3D.TryGetTileType(160, FloorY - 1, offZ, out ushort rgOff) && rgOff == TileID.Grass,
            "staff did not convert dirt off HomeZ");

        // 3. Extractinator accepts Silt, Slush and Desert Fossil and consumes 1 + spawns loot (refuses Dirt)
        MethodInfo tryExtract = typeof(Placing3D).GetMethod("TryUseExtractinator", Any);
        Checks.Assert(tryExtract != null, "Placing3D.TryUseExtractinator missing");
        SyntheticWorld.Set(170, FloorY - 1, TileID.Extractinator);
        World3D.Reset();
        p.position = new Vector2(168 * 16f, FloorY * 16f - Player.defaultHeight);
        Item dirtItem = new() { type = ItemID.DirtBlock, createTile = TileID.Dirt, stack = 5, maxStack = 9999, consumable = true };
        Checks.Assert(!(bool)tryExtract.Invoke(null, new object[] { p, dirtItem, 170, FloorY - 1, hz, TileID.Extractinator })
            && dirtItem.stack == 5, "extractinator accepted dirt");

        foreach (int inputId in new[] { ItemID.SiltBlock, ItemID.SlushBlock, ItemID.DesertFossil })
        {
            for (int i = 0; i < Main.item.Length; i++)
                Main.item[i] = new Item();
            Item input = new() { type = inputId, stack = 3, maxStack = 9999, consumable = true };
            bool used = (bool)tryExtract.Invoke(null, new object[] { p, input, 170, FloorY - 1, hz, TileID.Extractinator });
            int dropped = Main.item.Count(i => i.active && i.stack > 0);
            Checks.Assert(used && input.stack == 2, $"extractinator rejected item {inputId} (used={used}, stack={input.stack})");
            Checks.Assert(dropped > 0, $"extractinator dropped nothing for item {inputId}");
        }
    }

    // A platform clears where it hides an enemy and where the player passes through it, and nowhere else;
    // a platform placed off the 2D layer keeps its own wood after a save.
    public static void PlatformClearing()
    {
        Player p = SetupArena();
        Enemy3D.Reset();
        for (int i = 0; i < Main.maxNPCs; i++) Main.npc[i] = new NPC { whoAmI = i };
        NPC boss = Main.npc[0];
        float z = World3D.HomeZ + 0.5f;
        const int X = 200, Y = FloorY - 20;
        for (int x = X - 6; x <= X + 24; x++)
            for (int y = Y - 24; y <= Y + 16; y++)
                for (int k = World3D.HomeZ - 4; k <= World3D.HomeZ + 4; k++)
                    World3D.MineBlock(x, y, k);
        var body = new Player3D { Position = new Vector3(X + 0.5f, -Y, z), OnGround = true };
        PlatformClearing3D Seen(float bossY)
        {
            (boss.active, boss.boss, boss.lifeMax, boss.life, boss.width, boss.height) = (true, true, 2800, 2800, 96, 96);
            boss.Center = new Vector2((X + 12.5f) * 16f, bossY * 16f);
            var clearing = new PlatformClearing3D();
            for (int i = 0; i < 30; i++) clearing.Update(body.Position + new Vector3(0f, Player3D.EyeHeight, 0f), Vector3.UnitX, body, false, 0.1f);
            return clearing;
        }
        float Floor(PlatformClearing3D clearing, float x, float up) => clearing.Alpha(new Vector3(X + 0.5f + x, -Y + up, z));

        var above = Seen(Y - 14);                       // sight line crosses the floor 8 up about 6 blocks on
        Checks.Assert(Floor(above, 6f, 8f) < 0.3f, $"floor in front of the boss stays {Floor(above, 6f, 8f)}");
        Checks.Assert(Floor(above, -5f, 8f) == 1f && Floor(above, 6f, 0f) == 1f && Floor(above, 14f, 20f) == 1f,
            "cleared a floor that hides nothing");
        float last = Floor(above, -5f, 8f);
        for (float x = -5f; x < 20f; x += 0.25f)
        {
            float now = Floor(above, x, 8f);
            Checks.Assert(MathF.Abs(now - last) < 0.35f, $"hard edge at {x}: {last} to {now}");
            last = now;
        }
        var level = Seen(Y - 3);                        // on the player's own floor
        for (float x = 0f; x < 16f; x += 0.5f)
            Checks.Assert(Floor(level, x, 0f) == 1f, $"the shared floor cleared at {x}: {Floor(level, x, 0f)}");

        boss.active = false;
        var pass = new PlatformClearing3D();
        void Tick(float vy, bool ground, bool down, int times)
        {
            (body.Velocity.Y, body.OnGround, body.DroppingThrough) = (vy, ground, down);
            for (int i = 0; i < times; i++) pass.Update(body.Position + new Vector3(0f, Player3D.EyeHeight, 0f), Vector3.UnitX, body, false, 1f / 60f);
        }
        Tick(0f, true, false, 5);
        Checks.Assert(!pass.Any, "clears while standing still");
        Tick(9f, false, false, 1);
        Checks.Assert(Floor(pass, 0f, 4f) > 0.8f, "pops clear on the first frame of a jump");
        Tick(9f, false, false, 12);
        Checks.Assert(Floor(pass, 0f, 4f) < 0.2f && Floor(pass, 0f, 0f) == 1f && Floor(pass, 9f, 4f) == 1f, "jump clears the wrong floor");
        Tick(0f, true, false, 30);
        Checks.Assert(!pass.Any, "stays clear after landing");
        Tick(-6f, false, true, 12);
        Checks.Assert(Floor(pass, 0f, -1f) < 0.2f && Floor(pass, 0f, -5f) == 1f, "drop clears the wrong floor");

        // Standing on a floor: looking down at it shows what is below, looking ahead or laying it does not.
        PlatformClearing3D Looking(float degrees, bool building)
        {
            (body.Velocity.Y, body.OnGround, body.DroppingThrough) = (0f, true, false);
            (float sin, float cos) = MathF.SinCos(MathHelper.ToRadians(degrees));
            var clearing = new PlatformClearing3D();
            for (int i = 0; i < 30; i++)
                clearing.Update(body.Position + new Vector3(0f, Player3D.EyeHeight, 0f), new Vector3(cos, -sin, 0f), body, building, 0.1f);
            return clearing;
        }
        float ahead = Player3D.EyeHeight / MathF.Tan(MathHelper.ToRadians(50f));
        Checks.Assert(MathF.Abs(Floor(Looking(50f, false), ahead, 0f) - 0.05f) < 0.02f, "looking down at the floor does not show what is below");
        Checks.Assert(Floor(Looking(50f, false), -2f, 0f) == 1f && Floor(Looking(50f, false), 14f, 0f) == 1f, "the floor beside the crosshair cleared");
        // As soft on screen at the far side as at the near one: no step of the view shows an edge.
        for (float at = 5f; at < 85f; at += 2f)
        {
            float SeenAt(float degrees) => Floor(Looking(50f, false), Player3D.EyeHeight / MathF.Tan(MathHelper.ToRadians(degrees)), 0f);
            Checks.Assert(MathF.Abs(SeenAt(at) - SeenAt(at + 2f)) < 0.08f * 0.95f / 0.6f, $"the spot has a hard edge {at} degrees down");
        }
        // The circle focuses like an eye: a sweeping aim only thins the floor, a resting one clears it, step by step.
        var focus = new PlatformClearing3D();
        float Aim(float degrees)
        {
            (float sin, float cos) = MathF.SinCos(MathHelper.ToRadians(degrees));
            focus.Update(body.Position + new Vector3(0f, Player3D.EyeHeight, 0f), new Vector3(cos, -sin, 0f), body, false, 1f / 60f);
            return Floor(focus, Player3D.EyeHeight / MathF.Tan(MathHelper.ToRadians(degrees)), 0f);
        }
        float seen = 1f;
        for (int i = 0; i < 60; i++) seen = Aim(50f + 15f * MathF.Sin(i * 0.2f)); // about 180 degrees a second
        Checks.Assert(seen is > 0.3f and < 0.55f, $"a sweeping aim shows the floor at {seen}");
        for (int i = 0; i < 90; i++)
        {
            float now = Aim(50f);
            Checks.Assert(MathF.Abs(now - seen) < 0.08f, $"the focus jumps from {seen} to {now}");
            seen = now;
        }
        Checks.Assert(seen < 0.06f, $"a resting aim leaves the floor at {seen}");
        Checks.Assert(focus.Alpha(new Vector3(X + 0.5f + ahead, -Y, z), 1f) == 1f, "the platform's outline cleared with its middle");
        Checks.Assert(!Looking(5f, false).Any, "clears while looking ahead");
        Checks.Assert(MathF.Abs(Floor(Looking(50f, true), ahead, 0f) - 0.4f) < 0.02f, "with platforms in hand the floor does not thin under the crosshair");

        int off = World3D.HomeZ + 3;
        Item stone = new();
        stone.SetDefaults(ItemID.StonePlatform);
        stone.stack = 5;
        ContentSamples.ItemsByType[stone.type] = stone; // the game fills this while loading
        int row = stone.placeStyle * 18;
        Checks.Assert(row > 0 && Placing3D.Place(p, stone, X, Y, off), "stone platform not placed");
        var rows = new Dictionary<(int Tx, int Ty, int Z), int>();
        var saved = new Terraria.ModLoader.IO.TagCompound();
        Placing3D.Save(saved);
        Placing3D.Load(saved);
        Placing3D.CopyPlatformRows(new Rectangle(X - 2, Y - 2, 4, 4), rows);
        Checks.Assert(rows.TryGetValue((X, Y, off), out int kept) && kept == row, "placed stone platform forgot its look");
        Placing3D.Take(X, Y, off, TileID.Platforms);
        Placing3D.CopyPlatformRows(new Rectangle(X - 2, Y - 2, 4, 4), rows);
        Checks.Assert(rows.Count == 0, "a removed platform is still remembered");
        World3D.Reset();
        Placing3D.Reset();
    }

    // Smart Cursor platform laying: starting from one platform, holding the button while facing
    // each horizontal direction extends an unbroken row of 10 with 10 items consumed and the
    // highlighted cell matching the placed cell every time; looking up builds block-by-block
    // stairs; turning sideways widens a row; speed follows useTime * tileSpeed; off stays untouched.
    // Blocks go down faster by the player's setting, but not with a boss about or right after a hit.
    public static void BuildingSpeed()
    {
        SetupArena();
        for (int i = 0; i < Main.npc.Length; i++) Main.npc[i] = new NPC { whoAmI = i };
        Building3D.Reset();
        float At(int times) => Building3D.Cooldown(0.18f, times);
        Checks.Assert(At(1) == 0.18f && MathF.Abs(At(3) - 0.06f) < 1e-5f, "the setting does not speed up placing");
        NPC foe = Main.npc[3];
        foe.SetDefaults(NPCID.EyeofCthulhu);
        foe.active = true;
        Checks.Assert(At(3) == 0.18f, "placing is fast in a boss fight");
        foe.SetDefaults(NPCID.Zombie);
        foe.active = true;
        Checks.Assert(At(3) < 0.1f, "an enemy that is only there slows placing");
        uint was = Main.GameUpdateCount;
        var now = typeof(Main).GetField("_gameUpdateCount", BindingFlags.NonPublic | BindingFlags.Static);
        foe.playerInteraction[Main.myPlayer] = true;
        new Building3DNPC().HitEffect(foe, default);
        Checks.Assert(At(3) == 0.18f, "placing is fast right after a hit");
        now.SetValue(null, was + Building3D.Calm);
        Checks.Assert(At(3) < 0.1f, "placing stays slow long after the fight");
        now.SetValue(null, was);
        foe.active = false;
        Building3D.Reset();
    }

    public static void PlatformLaying()
    {
        Player p = SetupArena();
        var sys = new TerrariumSystem();
        int off = World3D.HomeZ + 20;
        const int StartX = 200, Y = FloorY - 4;
        bool prevSmart = SandboxHooks.SmartCursorActive;
        var playerProp = typeof(TerrariumSystem).GetProperty("Player", Any);
        var body = (Player3D)playerProp.GetValue(null);
        Vector3 prevPos = body.Position;
        bool prevGround = body.OnGround;
        var targetProp = typeof(TerrariumSystem).GetProperty("CurrentTarget", Any);
        var tryPlace = typeof(TerrariumSystem).GetMethod("TryFindPlaceCell", Any);

        Item plat = new()
        {
            type = ItemID.WoodPlatform,
            createTile = TileID.Platforms,
            stack = 200,
            maxStack = 9999,
            consumable = true,
            useTime = 10,
        };
        p.inventory[0] = plat;
        p.selectedItem = 0;
        p.tileSpeed = 1f;

        void ClearPocket()
        {
            for (int x = StartX - 18; x <= StartX + 18; x++)
                for (int y = Y - 16; y <= Y + 8; y++)
                    for (int z = off - 18; z <= off + 18; z++)
                    {
                        if (World3D.IsPlatform(x, y, z))
                            World3D.MinePlatform(x, y, z);
                        else
                            World3D.MineBlock(x, y, z);
                    }
        }

        bool FindCell(Vector3 eye, Vector3 dir, out SmartTools3D.Point3 cell)
        {
            targetProp.SetValue(null, Raycast3D.Cast(eye, dir, 7f, out Raycast3D.HitResult hit) ? hit : null);
            object[] args = { p, eye, dir, default(SmartTools3D.Point3) };
            bool ok = (bool)tryPlace.Invoke(sys, args);
            cell = (SmartTools3D.Point3)args[3];
            return ok;
        }

        try
        {
            SandboxHooks.SmartCursorActive = true;
            // 1. Extend along all 4 horizontal directions while holding right-click and walking.
            var dirs = new (int Fx, int Fz, string Label)[]
            {
                (1, 0, "+X"), (-1, 0, "-X"), (0, 1, "+Z"), (0, -1, "-Z")
            };
            foreach (var (fx, fz, label) in dirs)
            {
                ClearPocket();
                int before = plat.stack;
                Checks.Assert(World3D.PlaceBlock(StartX, Y, off, TileID.Platforms, 0), $"{label}: starter platform");
                body.Position = new Vector3(StartX + 0.5f, -Y, off + 0.5f);
                body.OnGround = true;
                Vector3 dir = new(fx, 0f, fz);
                float cd = 0f;
                int placed = 0;
                for (int tick = 0; tick < 600 && placed < 10; tick++)
                {
                    cd -= 1f / 60f;
                    // Walk slowly forward along the newly extended row.
                    var nextPos = body.Position + new Vector3(fx * 0.08f, 0f, fz * 0.08f);
                    int tx = (int)MathF.Floor(nextPos.X), tz = (int)MathF.Floor(nextPos.Z);
                    if (World3D.IsPlatform(tx, Y, tz))
                        body.Position = nextPos;
                    Vector3 eye = body.Position + new Vector3(0f, Player3D.EyeHeight, 0f);
                    if (cd <= 0f)
                    {
                        Checks.Assert(FindCell(eye, dir, out var cell), $"{label} step {placed}: no place cell");
                        Checks.Assert(SmartTools3D.PlaceTarget == cell, $"{label} step {placed}: highlight {SmartTools3D.PlaceTarget} != placed {cell}");
                        Checks.Assert(body.CanPlaceAt(cell.X, cell.Y, cell.Z), $"{label} step {placed}: overlaps player at {cell}");
                        Checks.Assert(World3D.InBounds(cell.X, cell.Y, cell.Z), $"{label} step {placed}: out of bounds {cell}");
                        Checks.Assert(Placing3D.Place(p, plat, cell.X, cell.Y, cell.Z), $"{label} step {placed}: Place failed at {cell}");
                        placed++;
                        cd = TerrariumSystem.ToolCooldown(p, plat, usePickSpeed: false, extraMultiplier: p.tileSpeed);
                    }
                }
                Checks.Assert(placed == 10, $"{label}: placed {placed}, expected 10");
                Checks.Assert(before - plat.stack == 10, $"{label}: consumed {before - plat.stack} items, expected 10");
                for (int k = 0; k <= 10; k++)
                    Checks.Assert(World3D.IsPlatform(StartX + fx * k, Y, off + fz * k),
                        $"{label}: gap in row at step {k}");
            }

            // 2. Stairs looking clearly up (+X, pitch up).
            {
                ClearPocket();
                int before = plat.stack;
                Checks.Assert(World3D.PlaceBlock(StartX, Y, off, TileID.Platforms, 0), "stairs: starter platform");
                body.Position = new Vector3(StartX + 0.5f, -Y, off + 0.5f);
                body.OnGround = true;
                Vector3 dir = Vector3.Normalize(new Vector3(1f, 0.5f, 0f));
                int placed = 0;
                for (int step = 0; step < 10; step++)
                {
                    Vector3 eye = body.Position + new Vector3(0f, Player3D.EyeHeight, 0f);
                    Checks.Assert(FindCell(eye, dir, out var cell), $"stairs step {step}: no place cell");
                    Checks.Assert(SmartTools3D.PlaceTarget == cell, $"stairs step {step}: highlight {SmartTools3D.PlaceTarget} != placed {cell}");
                    Checks.Assert(cell == new SmartTools3D.Point3(StartX + step + 1, Y - step - 1, off),
                        $"stairs step {step}: expected ({StartX + step + 1},{Y - step - 1},{off}), got {cell}");
                    Checks.Assert(body.CanPlaceAt(cell.X, cell.Y, cell.Z), $"stairs step {step}: overlaps player");
                    Checks.Assert(Placing3D.Place(p, plat, cell.X, cell.Y, cell.Z), $"stairs step {step}: Place failed");
                    body.Position = new Vector3(cell.X + 0.5f, -cell.Y, cell.Z + 0.5f);
                    placed++;
                }
                Checks.Assert(placed == 10 && before - plat.stack == 10, $"stairs: consumed {before - plat.stack}, expected 10");
                for (int k = 0; k <= 10; k++)
                    Checks.Assert(World3D.IsPlatform(StartX + k, Y - k, off), $"stairs: gap at step {k}");
            }

            // Looking down at the edge being laid keeps the row level, from its end and from further back.
            // Only a crosshair nearer the lower step starts stairs down.
            {
                ClearPocket();
                for (int x = StartX - 3; x <= StartX; x++)
                    Checks.Assert(World3D.PlaceBlock(x, Y, off, TileID.Platforms, 0), "look down: base row");
                foreach (int back in new[] { 0, 1, 2, 3 })
                    foreach (float degrees in new[] { 0f, 20f, 35f, 50f, 65f })
                    {
                        body.Position = new Vector3(StartX - back + 0.5f, -Y, off + 0.5f);
                        (float sin, float cos) = MathF.SinCos(MathHelper.ToRadians(degrees));
                        Checks.Assert(FindCell(body.Position + new Vector3(0f, Player3D.EyeHeight, 0f), new Vector3(cos, -sin, 0f), out var cell)
                            && cell == new SmartTools3D.Point3(StartX + 1, Y, off), $"look down {degrees} from {back} back: got {cell}");
                    }
                body.Position = new Vector3(StartX + 0.5f, -Y, off + 0.5f);
                (float s, float c) = MathF.SinCos(MathHelper.ToRadians(78f));
                Checks.Assert(FindCell(body.Position + new Vector3(0f, Player3D.EyeHeight, 0f), new Vector3(c, -s, 0f), out var step)
                    && step == new SmartTools3D.Point3(StartX + 1, Y + 1, off), $"stairs down: got {step}");
            }

            // 3. Widening a one-block row into a two-wide floor.
            {
                ClearPocket();
                int before = plat.stack;
                for (int x = StartX; x < StartX + 5; x++)
                    Checks.Assert(World3D.PlaceBlock(x, Y, off, TileID.Platforms, 0), "widen: base row");
                body.Position = new Vector3(StartX + 0.5f, -Y, off + 0.5f);
                Vector3 eye = body.Position + new Vector3(0f, Player3D.EyeHeight, 0f);
                Checks.Assert(FindCell(eye, Vector3.UnitZ, out var firstSide)
                    && firstSide == new SmartTools3D.Point3(StartX, Y, off + 1)
                    && SmartTools3D.PlaceTarget == firstSide, $"widen: first side cell was {firstSide}");
                Checks.Assert(Placing3D.Place(p, plat, firstSide.X, firstSide.Y, firstSide.Z), "widen: place first side");
                body.Position = new Vector3(StartX + 0.5f, -Y, off + 1.5f);
                for (int i = 1; i < 5; i++)
                {
                    eye = body.Position + new Vector3(0f, Player3D.EyeHeight, 0f);
                    Checks.Assert(FindCell(eye, Vector3.UnitX, out var nextSide)
                        && nextSide == new SmartTools3D.Point3(StartX + i, Y, off + 1)
                        && SmartTools3D.PlaceTarget == nextSide, $"widen step {i}: got {nextSide}");
                    Checks.Assert(Placing3D.Place(p, plat, nextSide.X, nextSide.Y, nextSide.Z), $"widen step {i}: Place failed");
                    body.Position = new Vector3(nextSide.X + 0.5f, -Y, off + 1.5f);
                }
                Checks.Assert(before - plat.stack == 5, $"widen: consumed {before - plat.stack}, expected 5");
                for (int x = StartX; x < StartX + 5; x++)
                    Checks.Assert(World3D.IsPlatform(x, Y, off) && World3D.IsPlatform(x, Y, off + 1), $"widen: missing floor at x={x}");
            }

            // 4. Placement speed follows useTime and vanilla tileSpeed bonus.
            float baseCd = TerrariumSystem.ToolCooldown(p, plat, usePickSpeed: false, extraMultiplier: 1f);
            float fastCd = TerrariumSystem.ToolCooldown(p, plat, usePickSpeed: false, extraMultiplier: 1f / 1.5f);
            Checks.Assert(MathF.Abs(baseCd - 10f / 60f) < 0.002f, $"base cooldown {baseCd} != {10f / 60f}");
            Checks.Assert(fastCd < baseCd, $"Brick Layer tileSpeed did not speed up placement ({fastCd} vs {baseCd})");

            // 5. Smart cursor OFF stays unchanged (aiming into empty air past the ledge does not place).
            SandboxHooks.SmartCursorActive = false;
            SmartTools3D.PlaceTarget = null;
            ClearPocket();
            Checks.Assert(World3D.PlaceBlock(StartX, Y, off, TileID.Platforms, 0), "off: starter platform");
            body.Position = new Vector3(StartX + 0.5f, -Y, off + 0.5f);
            Vector3 offEye = body.Position + new Vector3(0f, Player3D.EyeHeight, 0f);
            Checks.Assert(!FindCell(offEye, Vector3.UnitX, out _) && SmartTools3D.PlaceTarget == null,
                "smart cursor off should not smart-extend a platform in empty air");

            // 6. Aiming at a platform builds against the side aimed at. Stacking one on another keeps both.
            ClearPocket();
            Checks.Assert(World3D.PlaceBlock(StartX, Y + 1, off, TileID.Stone, 0) && World3D.PlaceBlock(StartX, Y, off, TileID.Platforms, 0), "stack: base");
            body.Position = new Vector3(StartX - 1.5f, -Y - 1f, off + 0.5f);
            for (int k = 1; k <= 2; k++)
            {
                Vector3 top = new(StartX + 0.5f, -Y + k - 1f, off + 0.5f), from = body.Position + new Vector3(0f, Player3D.EyeHeight + k, 0f);
                int stack = plat.stack;
                Checks.Assert(FindCell(from, Vector3.Normalize(top - from), out var over) && over == new SmartTools3D.Point3(StartX, Y - k, off)
                    && SmartTools3D.PlaceTarget == over, $"stack {k}: got {over}, shown {SmartTools3D.PlaceTarget}");
                Checks.Assert(Placing3D.Place(p, plat, over.X, over.Y, over.Z) && plat.stack == stack - 1, $"stack {k}: not placed");
                for (int below = 0; below <= k; below++)
                    Checks.Assert(World3D.IsPlatform(StartX, Y - below, off), $"stack {k}: the platform {below} up broke");
            }
            int left = plat.stack;
            Checks.Assert(!Placing3D.Place(p, plat, StartX, Y, off) && plat.stack == left, "a platform was replaced by another");
            Vector3 beside = body.Position + new Vector3(0f, 0.8f, 0f), edge = new(StartX, -Y - 0.2f, off + 0.5f);
            Checks.Assert(FindCell(beside, Vector3.Normalize(edge - beside), out var next) && next == new SmartTools3D.Point3(StartX - 1, Y, off), $"beside a platform: got {next}");
        }
        finally
        {
            SandboxHooks.SmartCursorActive = prevSmart;
            SmartTools3D.PlaceTarget = null;
            targetProp.SetValue(null, null);
            body.Position = prevPos;
            body.OnGround = prevGround;
            World3D.Reset();
            Placing3D.Reset();
        }
    }
}
