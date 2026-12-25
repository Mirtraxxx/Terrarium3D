using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using Mono.Cecil.Cil;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.GameContent.Achievements;
using Terraria.GameContent.Events;
using Terraria.GameContent.UI.Chat;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;
using Terraria.ObjectData;
using Terraria.Utilities;

namespace Terrarium3D.Tests;

// 3D right-click routing through vanilla's TileInteractionsUse:
// locked chests (Golden, Shadow, Biome), dressers on and off Home, Lihzahrd Temple Door,
// beds, signs, levers, switches, Lihzahrd Altar, Eternia Crystal Stand, clocks,
// modded TileLoader.RightClick, plain-block pass-through, and Potion of Return portals.
internal static class RightClick3DChecks
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic
        | BindingFlags.Static | BindingFlags.Instance;
    private static bool _loaded;
    private static readonly List<IDisposable> SpawnStubs = new();

    private sealed class CountingChatMonitor : IChatMonitor
    {
        public int Count;
        public void NewText(string newText, byte R = byte.MaxValue, byte G = byte.MaxValue, byte B = byte.MaxValue) => Count++;
        public void NewTextMultiline(string text, bool force = false, Color c = default, int WidthLimit = -1) => Count++;
        public void DrawChat(bool drawingPlayerChat) { }
        public void Clear() { }
        public void Update() { }
        public void Offset(int linesOffset) { }
        public void ResetOffset() { }
        public void OnResolutionChange() { }
    }

    // Holding the button on a lever must not flick it over and over, while holding it to build keeps building.
    private static void OnePressOneInteraction()
    {
        var press = new RightPress3D();
        press.Track(true);
        Checks.Assert(press.CanInteract && press.CanPlace, "a fresh press can do nothing");
        press.Interacted();
        press.Track(true);
        Checks.Assert(!press.CanInteract, "a held button interacts again");
        Checks.Assert(!press.CanPlace, "a held button places a block after opening something");
        press.Track(false);
        press.Track(true);
        Checks.Assert(press.CanInteract, "a second press does not interact");
        press.Placed();
        press.Track(true);
        Checks.Assert(press.CanPlace, "holding the button stops building after one block");
        Checks.Assert(!press.CanInteract, "building a row flicks what it passes");
    }

    private static void InitOnce()
    {
        if (_loaded)
            return;
        _loaded = true;
        Main.rand ??= new UnifiedRandom(1234);
        Main.SceneMetrics ??= new SceneMetrics();
        // Stub window/lighting calls inside Player.Spawn before Teleport3D compiles On_Player.Spawn.
        foreach (var (type, name) in new[]
        {
            (typeof(Main), "NotifyOfEvent"),
            (typeof(Lighting), "Clear"),
            (typeof(Player), "ForceUpdateBiomes"),
        })
        {
            var m = type.GetMethod(name, Any);
            if (m != null)
                SpawnStubs.Add(new ILHook(m, il => { il.Body.Instructions.Clear(); il.IL.Emit(OpCodes.Ret); }));
        }
        if (typeof(TileObjectData).GetField("_data", Any).GetValue(null) == null)
            TileObjectData.Initialize();
        foreach (string typeName in new[]
        {
            "Terraria.ModLoader.TileLoader",
            "Terraria.ModLoader.ItemLoader",
            "Terraria.ModLoader.PlayerLoader",
            "Terraria.ModLoader.BuffLoader",
            "Terraria.ModLoader.WallLoader",
            "Terraria.ModLoader.NPCLoader",
        })
        {
            var t = typeof(ModLoader).Assembly.GetType(typeName);
            if (t == null)
                continue;
            foreach (var f in t.GetFields(Any))
            {
                if (!f.IsStatic || f.GetValue(null) != null)
                    continue;
                if (f.FieldType.IsArray && f.Name.StartsWith("Hook", StringComparison.Ordinal))
                    f.SetValue(null, Array.CreateInstance(f.FieldType.GetElementType(), 0));
            }
        }
        var chestSys = typeof(World3D).Assembly.GetType("Terrarium3D.Chest3DSystem");
        if (chestSys != null)
            ((ModSystem)Activator.CreateInstance(chestSys)).Load();
        new Teleport3D().Load();
    }

    private static void PlaceGrid(int left, int top, int width, int height, ushort type, int baseFx = 0, int baseFy = 0)
    {
        for (int dx = 0; dx < width; dx++)
            for (int dy = 0; dy < height; dy++)
                SyntheticWorld.Set(left + dx, top + dy, type, baseFx + dx * 18, baseFy + dy * 18);
    }

    private static int CreateChest(int left, int top)
    {
        for (int i = 0; i < Main.chest.Length; i++)
        {
            if (Main.chest[i] != null)
                continue;
            var c = new Chest { x = left, y = top, name = "" };
            for (int s = 0; s < c.item.Length; s++)
                c.item[s] = new Item();
            Main.chest[i] = c;
            return i;
        }
        throw new Exception("No free Main.chest slot");
    }

    private static void ClearInventory(Player player)
    {
        for (int i = 0; i < player.inventory.Length; i++)
            player.inventory[i] = new Item();
        for (int i = 0; i < player.bank4.item.Length; i++)
            player.bank4.item[i] = new Item();
    }

    private static void Stand(Player player, float tx, int floor, float z)
    {
        TerrariumSystem.Player.Position = new Vector3(tx, -floor, z);
        TerrariumSystem.Player.SyncToTerraria(player);
    }

    private static Vector3 Eye() => TerrariumSystem.Player.Position + new Vector3(0f, Player3D.EyeHeight, 0f);

    public static void Run()
    {
        OnePressOneInteraction();
        SyntheticWorld.Build();
        InitOnce();
        World3D.Reset();
        Crafting3D.Reset();
        Placing3D.Reset();
        Chest3D.Reset();
        Door3D.Reset();
        Array.Clear(Main.chest, 0, Main.chest.Length);
        Array.Clear(Main.sign, 0, Main.sign.Length);
        for (int i = 0; i < Main.item.Length; i++)
            Main.item[i] = new Item();
        for (int i = 0; i < Main.npc.Length; i++)
            Main.npc[i] = new NPC { whoAmI = i };
        for (int i = 0; i < Main.projectile.Length; i++)
            Main.projectile[i] = new Projectile { whoAmI = i };

        const int floor = 70;
        Main.spawnTileX = 240;
        Main.spawnTileY = floor;
        for (int x = 60; x <= 260; x++)
        {
            for (int y = 50; y < floor; y++)
            {
                SyntheticWorld.Clear(x, y);
                SyntheticWorld.Wall(x, y, WallID.None);
            }
            for (int y = floor; y <= floor + 3; y++)
                SyntheticWorld.Set(x, y, TileID.Stone);
        }

        // Open off-HomeZ corridor with solid floor for off-Home dresser & Potion of Return tests.
        int offZ = World3D.HomeZ + 12;
        var xs = new List<int>();
        var ys = new List<int>();
        var zs = new List<int>();
        var vals = new List<ushort>();
        for (int x = 100; x <= 180; x++)
            for (int z = offZ - 4; z <= offZ + 4; z++)
                for (int y = floor - 8; y <= floor; y++)
                {
                    xs.Add(x);
                    ys.Add(y);
                    zs.Add(z);
                    vals.Add((ushort)(y == floor ? TileID.Stone + 1 : 0));
                }
        World3D.ImportOverrides(xs.ToArray(), ys.ToArray(), zs.ToArray(), vals.ToArray());

        Main.myPlayer = 0;
        Main.gameMenu = false;
        Main.netMode = NetmodeID.SinglePlayer;
        Main.worldName = "TestWorld";
        typeof(WorldGen).GetField("lastMaxTilesY", Any)?.SetValue(null, Main.maxTilesY);
        var player = new Player { whoAmI = 0, chest = -1, sign = -1, width = 20, height = 42, active = true, gravDir = 1f };
        ClearInventory(player);
        Main.player[0] = player;

        var activeProp = typeof(TerrariumSystem).GetProperty("Active3D", Any);
        var interact = typeof(TerrariumSystem).GetMethod("TryInteractNearbyChestOrDoor", Any);
        var rangeCheck = typeof(Player).GetMethod("HandleBeingInChestRange", Any);
        TerrariumSystem.SetCaptureMode(false);
        var sys = new TerrariumSystem();
        var chestSys = new Chest3DSystem();

        bool prevHardmode = Main.hardMode;
        bool prevPlantera = NPC.downedPlantBoss;
        bool prevClothes = Main.clothesWindow;
        bool prevDd2 = DD2Event.Ongoing;

        int wiringHits = 0, lastWireX = -1, lastWireY = -1;
        int bossSummoned = -1;
        int dd2Summons = 0;
        var chatMonitor = new CountingChatMonitor();
        IChatMonitor prevChatMonitor = Main.chatMonitor;
        Main.chatMonitor = chatMonitor;
        int modTileX = -1, modTileY = -1;
        bool modTileClicked = false;

        using var openHook = new Hook(typeof(Player).GetMethod("OpenChest"),
            new Action<Action<Player, int, int, int>, Player, int, int, int>((_, p, x, y, idx) =>
            {
                p.chest = idx;
                p.chestX = x;
                p.chestY = y;
                Main.playerInventory = true;
            }));
        using var recipeHook = new Hook(typeof(Recipe).GetMethod("FindRecipes"),
            new Action<Action<bool>, bool>((_, _) => { }));
        using var achHook = new Hook(typeof(AchievementsHelper).GetMethod("HandleSpecialEvent"),
            new Action<Action<Player, int>, Player, int>((_, _, _) => { }));
        using var wireHook = new Hook(typeof(Wiring).GetMethod("HitSwitch"),
            new Action<Action<int, int>, int, int>((_, x, y) => { wiringHits++; lastWireX = x; lastWireY = y; }));
        using var spawnBossHook = new Hook(typeof(NPC).GetMethod("SpawnOnPlayer"),
            new Action<Action<int, int>, int, int>((_, _, type) => bossSummoned = type));
        using var dd2FailHook = new Hook(typeof(DD2Event).GetMethod("WouldFailSpawningHere"),
            new Func<Func<int, int, bool>, int, int, bool>((_, _, _) => false));
        using var dd2SummonHook = new Hook(typeof(DD2Event).GetMethod("SummonCrystal"),
            new Action<Action<int, int, int>, int, int, int>((_, _, _, _) => dd2Summons++));
        using var clothesHook = new Hook(typeof(Main).GetMethod("OpenClothesWindow"),
            new Action<Action>(_ => Main.clothesWindow = true));
        using var rightClickHook = new Hook(typeof(TileLoader).GetMethod("RightClick"),
            new Func<Func<int, int, bool>, int, int, bool>((orig, x, y) =>
            {
                if (x == modTileX && y == modTileY)
                {
                    modTileClicked = true;
                    return true;
                }
                return orig(x, y);
            }));

        bool Click(Vector3 aim)
        {
            Vector3 eye = Eye();
            return (bool)interact.Invoke(sys, new object[] { player, eye, Vector3.Normalize(aim - eye) });
        }

        try
        {
            // 1. Locked chests: Golden Dungeon, Shadow, Jungle Biome, Desert Biome (Containers2).
            var lockedCases = new (string Name, ushort Tile, int FrameX, int KeyItem, bool ConsumesKey, bool NeedsPlantera, int X)[]
            {
                ("GoldenChest", TileID.Containers, 72, ItemID.GoldenKey, true, false, 80),
                ("ShadowChest", TileID.Containers, 144, ItemID.ShadowKey, false, false, 88),
                ("JungleChest", TileID.Containers, 828, ItemID.JungleKey, true, true, 96),
                ("DesertChest", TileID.Containers2, 468, ItemID.DungeonDesertKey, true, true, 104),
            };

            foreach (var c in lockedCases)
            {
                PlaceGrid(c.X, floor - 2, 2, 2, c.Tile, c.FrameX, 0);
                int idx = CreateChest(c.X, floor - 2);
                Checks.Assert(Chest.IsLocked(c.X, floor - 2), $"{c.Name}: fixture is not locked");

                int hz = World3D.HomeOf(c.X, floor - 2);
                Stand(player, c.X - 2f, floor, hz + 0.5f);
                Vector3 aim = new(c.X + 0.5f, -(floor - 1.5f), hz + 0.5f);

                // Without a key: must NOT open and must stay locked.
                ClearInventory(player);
                player.chest = -1;
                NPC.downedPlantBoss = true;
                Click(aim);
                Checks.Assert(player.chest == -1 && Chest.IsLocked(c.X, floor - 2),
                    $"{c.Name}: opened or unlocked with 0 keys (chest={player.chest}, locked={Chest.IsLocked(c.X, floor - 2)})");

                // Biome chests must stay locked before Plantera even with the key.
                if (c.NeedsPlantera)
                {
                    NPC.downedPlantBoss = false;
                    player.inventory[0].SetDefaults(c.KeyItem);
                    player.inventory[0].stack = 2;
                    Click(aim);
                    Checks.Assert(player.chest == -1 && Chest.IsLocked(c.X, floor - 2) && player.inventory[0].stack == 2,
                        $"{c.Name}: unlocked before Plantera (locked={Chest.IsLocked(c.X, floor - 2)}, keys={player.inventory[0].stack})");
                    NPC.downedPlantBoss = true;
                }

                // With the right key: first click unlocks (consuming key iff ConsumesKey), second opens.
                player.inventory[0].SetDefaults(c.KeyItem);
                player.inventory[0].stack = 2;
                player.chest = -1;
                bool unlockClick = Click(aim);
                int expectedKeys = c.ConsumesKey ? 1 : 2;
                Checks.Assert(unlockClick && !Chest.IsLocked(c.X, floor - 2) && player.inventory[0].stack == expectedKeys,
                    $"{c.Name}: failed to unlock with key (click={unlockClick}, locked={Chest.IsLocked(c.X, floor - 2)}, keys={player.inventory[0].stack})");
                Checks.Assert(player.chest == -1, $"{c.Name}: should unlock on first click before opening");

                bool openClick = Click(aim);
                Checks.Assert(openClick && player.chest == idx,
                    $"{c.Name}: failed to open after unlocking (click={openClick}, chest={player.chest}, expected {idx})");
                player.chest = -1;
            }

            // 2. Dresser on Home: top row opens chest storage, bottom row opens clothes window.
            int dresserX = 114;
            PlaceGrid(dresserX, floor - 2, 3, 2, TileID.Dressers, 0, 0);
            int dresserIdx = CreateChest(dresserX, floor - 2);
            int dresserHz = World3D.HomeOf(dresserX, floor - 2);
            Stand(player, dresserX - 2f, floor, dresserHz + 0.5f);
            player.chest = -1;
            Main.clothesWindow = false;
            Checks.Assert(Click(new Vector3(dresserX + 0.5f, -(floor - 1.5f), dresserHz + 0.5f)) && player.chest == dresserIdx,
                $"Home dresser top row did not open storage (chest={player.chest}, expected {dresserIdx})");
            player.chest = -1;
            Main.clothesWindow = false;
            Checks.Assert(Click(new Vector3(dresserX + 0.5f, -(floor - 0.5f), dresserHz + 0.5f)) && Main.clothesWindow && player.chest == -1,
                $"Home dresser bottom row did not open clothes window (clothes={Main.clothesWindow}, chest={player.chest})");
            Main.clothesWindow = false;

            // 3. Dresser off Home: place, top row storage + range close + mining protection + save/load, bottom row clothes.
            Item dresserItem = new() { type = ItemID.Dresser, netID = ItemID.Dresser, stack = 2, maxStack = 9999, createTile = TileID.Dressers, consumable = true };
            Checks.Assert(Placing3D.Place(player, dresserItem, 114, floor - 1, offZ),
                "Dresser off Home could not be placed");
            Stand(player, 114.5f, floor, offZ - 2.5f);
            player.chest = -1;
            Main.clothesWindow = false;
            Checks.Assert(Click(new Vector3(114.5f, -(floor - 1.5f), offZ + 0.5f)) && player.chest >= 0,
                $"Off-Home dresser top row did not open storage (chest={player.chest})");
            Main.chest[player.chest].item[0].SetDefaults(ItemID.GoldBar);
            Main.chest[player.chest].item[0].stack = 4;
            // Walking away in Z closes it.
            Stand(player, 114.5f, floor, offZ + 12.5f);
            rangeCheck.Invoke(player, null);
            Checks.Assert(player.chest == -1, "Off-Home dresser did not close when walking away in Z");
            // Bottom row opens clothes window.
            Stand(player, 114.5f, floor, offZ - 2.5f);
            Main.clothesWindow = false;
            Checks.Assert(Click(new Vector3(114.5f, -(floor - 0.5f), offZ + 0.5f)) && Main.clothesWindow,
                "Off-Home dresser bottom row did not open clothes window");
            Main.clothesWindow = false;
            // Save/load preserves items in off-Home dresser.
            var wTag = new TagCompound();
            var cTag = new TagCompound();
            sys.SaveWorldData(wTag);
            chestSys.SaveWorldData(cTag);
            World3D.Reset();
            Chest3D.Reset();
            sys.LoadWorldData(wTag);
            chestSys.LoadWorldData(cTag);
            Stand(player, 114.5f, floor, offZ - 2.5f);
            player.chest = -1;
            Checks.Assert(Click(new Vector3(114.5f, -(floor - 1.5f), offZ + 0.5f)) && player.chest >= 0
                && Main.chest[player.chest].item[0].type == ItemID.GoldBar && Main.chest[player.chest].item[0].stack == 4,
                "Off-Home dresser lost its items after reload");
            player.chest = -1;
            // Filled off-Home dresser cannot be mined.
            Vector3 dresserEye = Eye();
            Vector3 dresserAim = new(114.5f, -(floor - 1.5f), offZ + 0.5f);
            Chest3D.TryMine(dresserEye, Vector3.Normalize(dresserAim - dresserEye), 6f, instant: true);
            Checks.Assert(Chest3D.TryFindAt(114, floor - 1, offZ, out _),
                "Filled off-Home dresser was mined while non-empty");

            // 4. Lihzahrd Temple Door: locked without Temple Key, unlocks with Temple Key, then opens.
            int doorX = 124;
            SyntheticWorld.Set(doorX, floor - 4, TileID.LihzahrdBrick);
            for (int row = 0; row < 3; row++)
                SyntheticWorld.Set(doorX, floor - 3 + row, TileID.ClosedDoor, 0, 594 + row * 18);
            Checks.Assert(WorldGen.IsLockedDoor(doorX, floor - 2), "Temple door fixture is not locked");
            int doorHz = World3D.HomeOf(doorX, floor - 2);
            Stand(player, doorX - 2.5f, floor, doorHz + 0.5f);
            Vector3 doorAim = new(doorX + 0.5f, -(floor - 1.5f), doorHz + 0.5f);
            ClearInventory(player);
            Click(doorAim);
            Checks.Assert(Main.tile[doorX, floor - 2].TileType == TileID.ClosedDoor && WorldGen.IsLockedDoor(doorX, floor - 2),
                "Temple door opened or unlocked without a Temple Key");

            player.inventory[0].SetDefaults(ItemID.TempleKey);
            player.inventory[0].stack = 2;
            Checks.Assert(Click(doorAim) && !WorldGen.IsLockedDoor(doorX, floor - 2) && player.inventory[0].stack == 1,
                $"Temple door did not unlock with Temple Key (locked={WorldGen.IsLockedDoor(doorX, floor - 2)}, keys={player.inventory[0].stack})");

            // 5. Bed in a valid room: bottom half sets spawn, second click removes spawn.
            int roomL = 130, roomR = 144, roomTop = floor - 8;
            for (int x = roomL; x <= roomR; x++)
            {
                SyntheticWorld.Set(x, roomTop, TileID.WoodBlock);
                for (int y = roomTop + 1; y < floor; y++)
                    SyntheticWorld.Wall(x, y, WallID.Wood);
            }
            for (int y = roomTop; y <= floor; y++)
            {
                SyntheticWorld.Set(roomL, y, TileID.WoodBlock);
                SyntheticWorld.Set(roomR, y, TileID.WoodBlock);
            }
            int bedX = 135;
            PlaceGrid(bedX, floor - 2, 4, 2, TileID.Beds, 0, 0);
            Checks.Assert(Player.CheckSpawn(bedX + 2, floor), "Bed room fixture failed Player.CheckSpawn");
            int bedHz = World3D.HomeOf(bedX, floor - 2);
            Stand(player, bedX - 1.5f, floor, bedHz + 0.5f);
            Vector3 bedBottomAim = new(bedX + 0.5f, -(floor - 0.5f), bedHz + 0.5f);
            player.RemoveSpawn();
            Checks.Assert(Click(bedBottomAim) && player.SpawnX != -1 && player.SpawnY != -1,
                $"Bed right-click did not set spawn (SpawnX={player.SpawnX}, SpawnY={player.SpawnY})");
            Checks.Assert(Click(bedBottomAim) && player.SpawnX == -1 && player.SpawnY == -1,
                $"Second bed right-click did not remove spawn (SpawnX={player.SpawnX}, SpawnY={player.SpawnY})");

            // 6. Sign: right-click reads sign, second click closes it.
            int signX = 148;
            PlaceGrid(signX, floor - 2, 2, 2, TileID.Signs, 0, 0);
            Main.sign[0] = new Sign { x = signX, y = floor - 2, text = "Hello 3D" };
            int signHz = World3D.HomeOf(signX, floor - 2);
            Stand(player, signX - 2f, floor, signHz + 0.5f);
            Vector3 signAim = new(signX + 0.5f, -(floor - 1.5f), signHz + 0.5f);
            player.sign = -1;
            Checks.Assert(Click(signAim) && player.sign == 0 && Main.npcChatText == "Hello 3D",
                $"Sign right-click failed (sign={player.sign}, text='{Main.npcChatText}')");
            Checks.Assert(Click(signAim) && player.sign == -1, "Second sign right-click did not close sign");

            // 7. Lever and Switch: right-click fires Wiring.HitSwitch.
            int leverX = 156;
            PlaceGrid(leverX, floor - 2, 2, 2, TileID.Lever, 0, 0);
            int leverHz = World3D.HomeOf(leverX, floor - 2);
            Stand(player, leverX - 2f, floor, leverHz + 0.5f);
            wiringHits = 0;
            Checks.Assert(Click(new Vector3(leverX + 0.5f, -(floor - 1.5f), leverHz + 0.5f)) && wiringHits == 1,
                $"Lever right-click did not trigger wiring (hits={wiringHits})");

            int switchX = 162;
            SyntheticWorld.Set(switchX, floor - 2, TileID.Switches, 0, 0);
            int switchHz = World3D.HomeOf(switchX, floor - 2);
            Stand(player, switchX - 2f, floor, switchHz + 0.5f);
            wiringHits = 0;
            Checks.Assert(Click(new Vector3(switchX + 0.5f, -(floor - 1.5f), switchHz + 0.5f)) && wiringHits == 1
                && lastWireX == switchX && lastWireY == floor - 2,
                $"Switch right-click did not trigger wiring (hits={wiringHits}, at {lastWireX},{lastWireY})");

            // 8. Lihzahrd Altar: consumes Power Cell and summons Golem when Hardmode + post-Plantera.
            int altarX = 170;
            PlaceGrid(altarX, floor - 2, 3, 2, TileID.LihzahrdAltar, 0, 0);
            int altarHz = World3D.HomeOf(altarX, floor - 2);
            Stand(player, altarX - 2f, floor, altarHz + 0.5f);
            Main.hardMode = true;
            NPC.downedPlantBoss = true;
            ClearInventory(player);
            player.inventory[0].SetDefaults(ItemID.LihzahrdPowerCell);
            player.inventory[0].stack = 2;
            bossSummoned = -1;
            Checks.Assert(Click(new Vector3(altarX + 1.5f, -(floor - 1.5f), altarHz + 0.5f))
                && bossSummoned == NPCID.Golem && player.inventory[0].stack == 1,
                $"Lihzahrd Altar right-click failed (boss={bossSummoned}, cells={player.inventory[0].stack})");

            // 9. Eternia Crystal Stand: consumes Eternia Crystal and summons crystal.
            int standX = 180;
            PlaceGrid(standX, floor - 4, 3, 4, TileID.ElderCrystalStand, 0, 0);
            int standHz = World3D.HomeOf(standX, floor - 4);
            Stand(player, standX - 2f, floor, standHz + 0.5f);
            DD2Event.Ongoing = false;
            ClearInventory(player);
            player.inventory[0].SetDefaults(ItemID.DD2ElderCrystal);
            player.inventory[0].stack = 2;
            dd2Summons = 0;
            Checks.Assert(Click(new Vector3(standX + 1.5f, -(floor - 1.5f), standHz + 0.5f))
                && dd2Summons == 1 && player.inventory[0].stack == 1,
                $"Eternia Crystal Stand right-click failed (summons={dd2Summons}, crystals={player.inventory[0].stack})");

            // 10. Grandfather Clock: announces time.
            int clockX = 190;
            PlaceGrid(clockX, floor - 5, 2, 5, TileID.GrandfatherClocks, 0, 0);
            int clockHz = World3D.HomeOf(clockX, floor - 5);
            Stand(player, clockX - 2f, floor, clockHz + 0.5f);
            chatMonitor.Count = 0;
            Checks.Assert(Click(new Vector3(clockX + 0.5f, -(floor - 1.5f), clockHz + 0.5f)) && chatMonitor.Count > 0,
                $"Grandfather Clock right-click failed (texts={chatMonitor.Count})");

            // 11. Modded tile: aimed tile reaches TileLoader.RightClick.
            modTileX = 198;
            modTileY = floor - 1;
            PlaceGrid(modTileX, modTileY, 2, 1, TileID.WorkBenches, 0, 0);
            int modHz = World3D.HomeOf(modTileX, modTileY);
            Stand(player, modTileX - 2f, floor, modHz + 0.5f);
            modTileClicked = false;
            Checks.Assert(Click(new Vector3(modTileX + 0.5f, -(modTileY + 0.5f), modHz + 0.5f)) && modTileClicked,
                "Aimed Home tile did not reach TileLoader.RightClick");
            modTileX = -1;

            // 12. Plain Stone block: returns false so block placement still runs.
            int stoneX = 208;
            SyntheticWorld.Set(stoneX, floor - 2, TileID.Stone);
            int stoneHz = World3D.Home(stoneX, floor - 2);
            Stand(player, stoneX - 2.5f, floor, stoneHz + 0.5f);
            Checks.Assert(!Click(new Vector3(stoneX + 0.5f, -(floor - 1.5f), stoneHz + 0.5f)),
                "Plain Stone block wrongly consumed right-click");

            // 13. Potion of Return home portal: returns player and 3D body (including off-Home Z).
            Stand(player, 160f, floor, offZ + 0.5f);
            player.DoPotionOfReturnTeleportationAndSetTheComebackPoint();
            Checks.Assert(player.PotionOfReturnHomePosition.HasValue && player.PotionOfReturnOriginalUsePosition.HasValue,
                "Potion of Return did not create home/origin portals");
            Vector2 homePortal = player.PotionOfReturnHomePosition.Value;
            float portalZ = World3D.HomeZAt(homePortal);
            Vector3 portalCenter = new(homePortal.X / 16f, -(homePortal.Y - 21f) / 16f, portalZ);
            Stand(player, portalCenter.X - 2.5f, floor, portalZ);
            bool returned = Click(portalCenter);
            Checks.Assert(returned && !player.PotionOfReturnHomePosition.HasValue
                && MathF.Abs(TerrariumSystem.Player.Position.X - 160f) < 1.5f
                && MathF.Abs(TerrariumSystem.Player.Position.Z - (offZ + 0.5f)) < 1.5f,
                $"Potion of Return portal right-click failed (returned={returned}, pos={TerrariumSystem.Player.Position}, expected X~160 Z~{offZ + 0.5f})");
        }
        finally
        {
            Main.chatMonitor = prevChatMonitor;
            Main.hardMode = prevHardmode;
            NPC.downedPlantBoss = prevPlantera;
            Main.clothesWindow = prevClothes;
            DD2Event.Ongoing = prevDd2;
            player.chest = -1;
            player.sign = -1;
            player.PotionOfReturnHomePosition = null;
            player.PotionOfReturnOriginalUsePosition = null;
            Main.playerInventory = false;
            activeProp?.SetValue(null, false);
            Array.Clear(Main.chest, 0, Main.chest.Length);
            Array.Clear(Main.sign, 0, Main.sign.Length);
            World3D.Reset();
            Crafting3D.Reset();
            Placing3D.Reset();
            Chest3D.Reset();
            Door3D.Reset();
        }
    }
}
