using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace Terrarium3D.Tests;

public static class ToolChecks
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private const int FloorY = 150;
    private static bool _loadersReady;

    private static void EnsureLoaders()
    {
        if (_loadersReady)
            return;
        _loadersReady = true;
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
}
