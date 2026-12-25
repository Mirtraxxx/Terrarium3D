using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.ID;
using Terraria.IO;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;
using Terraria.ObjectData;

namespace Terrarium3D.Tests;

// Chests placed off the middle layer: storage, open/close on all axes, save/load
// (without polluting vanilla's .wld chests), content-mining rules, and same-x,y isolation.
internal static class Chest3DChecks
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic
        | BindingFlags.Static | BindingFlags.Instance;
    private static bool _loaded;

    private static void InitOnce()
    {
        if (_loaded)
            return;
        _loaded = true;
        if (typeof(TileObjectData).GetField("_data", Any).GetValue(null) == null)
            TileObjectData.Initialize();
        var adjHook = typeof(ModLoader).Assembly.GetType("Terraria.ModLoader.TileLoader").GetField("HookAdjTiles", Any);
        if (adjHook.GetValue(null) == null)
            adjHook.SetValue(null, Array.CreateInstance(adjHook.FieldType.GetElementType(), 0));
        var chestSys = typeof(World3D).Assembly.GetType("Terrarium3D.Chest3DSystem");
        if (chestSys != null)
            ((ModSystem)Activator.CreateInstance(chestSys)).Load();
    }

    private static Player Setup(out int floor)
    {
        SyntheticWorld.Build();
        InitOnce();
        World3D.Reset();
        Crafting3D.Reset();
        Placing3D.Reset();
        typeof(World3D).Assembly.GetType("Terrarium3D.Chest3D")?.GetMethod("Reset", Any)?.Invoke(null, null);
        Array.Clear(Main.chest, 0, Main.chest.Length);
        for (int i = 0; i < Main.item.Length; i++)
            Main.item[i] = new Item();
        floor = 70;
        for (int x = 100; x <= 160; x++)
        {
            for (int y = 50; y < floor; y++)
                SyntheticWorld.Clear(x, y);
            for (int y = floor; y <= floor + 3; y++)
                SyntheticWorld.Set(x, y, TileID.Stone);
        }
        // Flat stone floor and open air across layers near HomeZ.
        var xs = new List<int>();
        var ys = new List<int>();
        var zs = new List<int>();
        var vals = new List<ushort>();
        for (int x = 100; x <= 160; x++)
            for (int z = 0; z < World3D.Depth; z++)
                if (z != World3D.HomeZ)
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
        var player = new Player { chest = -1, width = 20, height = 42 };
        Main.player[0] = player;
        TerrariumSystem.SetCaptureMode(false);
        return player;
    }

    private static void Stand(Player player, float tx, int floor, float z)
    {
        TerrariumSystem.Player.Position = new Vector3(tx, -floor, z);
        TerrariumSystem.Player.SyncToTerraria(player);
    }

    private static Item MakeItem(int type, int stack, int createTile = -1, int style = 0)
        => new() { type = type, netID = type, stack = stack, maxStack = 9999, createTile = createTile, placeStyle = style, consumable = createTile >= 0 };

    public static void Run()
    {
        Player player = Setup(out int floor);
        int home = World3D.HomeZ;
        int zFront = home + 12, zBack = home - 12;
        int cx = 120, cy = floor - 1; // bottom-left cell directly above floor

        var activeProp = typeof(TerrariumSystem).GetProperty("Active3D", Any);
        var interact = typeof(TerrariumSystem).GetMethod("TryInteractNearbyChestOrDoor", Any);
        var rangeCheck = typeof(Player).GetMethod("HandleBeingInChestRange", Any);
        var sys = new TerrariumSystem();
        var chestSysType = typeof(World3D).Assembly.GetType("Terrarium3D.Chest3DSystem");
        var chestSys = chestSysType != null ? (ModSystem)Activator.CreateInstance(chestSysType) : null;

        // Stub OpenChest (gamepad UI has no graphics state headless) and Recipe.FindRecipes.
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

        try
        {
            // 1. Place three chests at the exact same (x, y) on three different layers:
            //    HomeZ, HomeZ + 12, and HomeZ - 12.
            Item chestItem = MakeItem(ItemID.Chest, 5, TileID.Containers, 0);
            player.inventory[0] = chestItem;

            // HomeZ chest (vanilla)
            Checks.Assert(WorldGen.PlaceChest(cx, cy, TileID.Containers, false, 0) >= 0, "HomeZ chest failed to place");
            // Off-HomeZ chests via Placing3D.Place
            Checks.Assert(Placing3D.Place(player, chestItem, cx, cy, zFront), "zFront chest failed to place");
            Checks.Assert(Placing3D.Place(player, chestItem, cx, cy, zBack), "zBack chest failed to place");
            Checks.Assert(chestItem.stack == 3, $"expected 3 chests left, got {chestItem.stack}");

            bool RightClick(int targetZ)
            {
                // Stand 2 tiles in front of the chest along X, looking straight at it.
                Stand(player, cx - 2f, floor, targetZ + 0.5f);
                var eye = TerrariumSystem.Player.Position + new Vector3(0f, Player3D.EyeHeight, 0f);
                var target = new Vector3(cx + 0.5f, -(cy - 0.5f), targetZ + 0.5f);
                return (bool)interact.Invoke(sys, new object[] { player, eye, Vector3.Normalize(target - eye) });
            }

            // 2. Open each chest, store a distinct item, and verify they never mix up.
            Checks.Assert(RightClick(home) && player.chest >= 0, "HomeZ chest did not open");
            Main.chest[player.chest].item[0] = MakeItem(ItemID.IronBar, 2);

            Checks.Assert(RightClick(zFront) && player.chest >= 0, "zFront chest did not open or has no storage");
            Main.chest[player.chest].item[0] = MakeItem(ItemID.GoldBar, 5);
            Main.chest[player.chest].name = "FrontStash";

            Checks.Assert(RightClick(zBack) && player.chest >= 0, "zBack chest did not open or has no storage");
            Main.chest[player.chest].item[0] = MakeItem(ItemID.SilverBar, 3);
            Main.chest[player.chest].name = "BackStash";

            // Re-open all three and verify isolation.
            Checks.Assert(RightClick(home) && player.chest >= 0 && Main.chest[player.chest].item[0].type == ItemID.IronBar
                && Main.chest[player.chest].item[0].stack == 2, "HomeZ chest contents mixed up");
            Checks.Assert(RightClick(zFront) && player.chest >= 0 && Main.chest[player.chest].item[0].type == ItemID.GoldBar
                && Main.chest[player.chest].item[0].stack == 5, "zFront chest contents mixed up");
            Checks.Assert(RightClick(zBack) && player.chest >= 0 && Main.chest[player.chest].item[0].type == ItemID.SilverBar
                && Main.chest[player.chest].item[0].stack == 3, "zBack chest contents mixed up");

            // 3. Stays open when standing beside it, toggles closed on second right-click,
            //    and closes when walking away in X, Y, or Z.
            Checks.Assert(RightClick(zFront) && player.chest >= 0, "zFront reopen failed");
            rangeCheck.Invoke(player, null);
            Checks.Assert(player.chest >= 0, "zFront chest closed immediately while standing beside it");
            Checks.Assert(RightClick(zFront) && player.chest == -1, "second right-click did not toggle zFront chest closed");

            foreach (var (axis, pos) in new[]
            {
                ("X", new Vector3(cx + 12f, -floor, zFront + 0.5f)),
                ("Y", new Vector3(cx - 2f, -(floor - 12), zFront + 0.5f)),
                ("Z", new Vector3(cx - 2f, -floor, zFront + 12.5f)),
            })
            {
                Checks.Assert(RightClick(zFront) && player.chest >= 0, $"zFront reopen before {axis} walk failed");
                TerrariumSystem.Player.Position = pos;
                TerrariumSystem.Player.SyncToTerraria(player);
                rangeCheck.Invoke(player, null);
                Checks.Assert(player.chest == -1, $"zFront chest did not close after walking away in {axis}");
            }

            // Walking away in Z must also close a HomeZ chest.
            Checks.Assert(RightClick(home) && player.chest >= 0, "HomeZ reopen before Z walk failed");
            Stand(player, cx - 2f, floor, home + 12.5f);
            rangeCheck.Invoke(player, null);
            Checks.Assert(player.chest == -1, "HomeZ chest did not close after walking away in Z");

            // 4. Save/load: vanilla SaveChests never writes off-HomeZ chests (even while one is open!),
            //    and mod SaveWorldData/LoadWorldData preserves items, names, and isolation.
            Checks.Assert(RightClick(zFront) && player.chest >= 0, "zFront reopen before save failed");
            using (var ms = new MemoryStream())
            using (var bw = new WatchingWriter(ms, () => Main.chest[player.chest] != null))
            {
                WorldFile.SaveChests(bw);
                // Autosave runs beside the chest window, which replaces a missing chest by an empty one.
                Checks.Assert(bw.AlwaysHeld, "the open 3D chest left its slot while the game was saving");
                ms.Position = 0;
                using var br = new BinaryReader(ms);
                short savedVanillaCount = br.ReadInt16();
                Checks.Assert(savedVanillaCount == 1,
                    $"vanilla SaveChests wrote {savedVanillaCount} chests instead of 1 (off-HomeZ chest leaked into vanilla save)");
            }
            // Still open after autosave!
            Checks.Assert(player.chest >= 0 && Main.chest[player.chest] != null
                && Main.chest[player.chest].item[0].type == ItemID.GoldBar,
                "open 3D chest was wiped by WorldFile.SaveChests");

            var worldTag = new TagCompound();
            var chestTag = new TagCompound();
            sys.SaveWorldData(worldTag);
            chestSys?.SaveWorldData(chestTag);

            // Simulate world reload: close chest, clear mod state, reload from tags.
            player.chest = -1;
            World3D.Reset();
            typeof(World3D).Assembly.GetType("Terrarium3D.Chest3D")?.GetMethod("Reset", Any)?.Invoke(null, null);
            sys.LoadWorldData(worldTag);
            chestSys?.LoadWorldData(chestTag);

            Checks.Assert(RightClick(zFront) && player.chest >= 0
                && Main.chest[player.chest].item[0].type == ItemID.GoldBar
                && Main.chest[player.chest].item[0].stack == 5
                && Main.chest[player.chest].name == "FrontStash",
                "zFront chest did not survive save/load");
            Checks.Assert(RightClick(zBack) && player.chest >= 0
                && Main.chest[player.chest].item[0].type == ItemID.SilverBar
                && Main.chest[player.chest].item[0].stack == 3
                && Main.chest[player.chest].name == "BackStash",
                "zBack chest did not survive save/load");

            // 5. Vanilla mining rules: a filled chest cannot be mined (nor its floor, nor bombed).
            var tryMine = typeof(World3D).Assembly.GetType("Terrarium3D.Chest3D")?.GetMethod("TryMine", Any);
            var eyeFront = new Vector3(cx - 2f, -(cy - 0.5f), zFront + 0.5f);
            var dirFront = Vector3.Normalize(new Vector3(cx + 0.5f, -(cy - 0.5f), zFront + 0.5f) - eyeFront);

            Checks.Assert(!World3D.MineOverrideProp(cx, cy - 1, zFront), "filled chest broken via MineOverrideProp");
            if (tryMine != null)
                tryMine.Invoke(null, new object[] { eyeFront, dirFront, 6f, true });
            Checks.Assert(RightClick(zFront) && player.chest >= 0
                && Main.chest[player.chest].item[0].type == ItemID.GoldBar,
                "filled chest was mined despite having items");
            player.chest = -1;
            Checks.Assert(!World3D.MineBlock(cx, floor, zFront), "floor under a 3D chest was mined");
            World3D.CarveSphereCrater(cx, cy, zFront, 2f);
            Checks.Assert(RightClick(zFront) && player.chest >= 0
                && Main.chest[player.chest].item[0].type == ItemID.GoldBar,
                "filled chest was destroyed by crater");

            // Quick Stack reaches it once it is closed: onto its own kind, never a kind it does not hold.
            Chest open = Main.chest[player.chest];
            player.chest = -1;
            Chest3D.HandleRange(_ => { }, player);
            var gold = new Item { type = ItemID.GoldBar, stack = 3, maxStack = 9999 };
            var iron = new Item { type = ItemID.IronBar, stack = 3, maxStack = 9999 };
            int before = open.item.Where(i => i.type == ItemID.GoldBar).Sum(i => i.stack);
            var near = new Vector3(cx + 3f, -cy, zFront + 0.5f);
            Chest3D.QuickStack(gold, near + new Vector3(0f, 0f, 60f));
            Checks.Assert(gold.stack == 3, "quick stack reached a chest 60 layers away");
            Chest3D.QuickStack(gold, near);
            Chest3D.QuickStack(iron, near);
            Checks.Assert(gold.IsAir && open.item.Where(i => i.type == ItemID.GoldBar).Sum(i => i.stack) == before + 3, "quick stack skipped a chest off the middle layer");
            Checks.Assert(iron.stack == 3, "quick stack put iron in a chest without iron");
            foreach (Item left in open.item.Where(i => i.type == ItemID.GoldBar))
                left.TurnToAir();
            Checks.Assert(RightClick(zFront), "the chest does not open again");

            // Empty the chest -> now it CAN be mined and drops its chest item.
            Main.chest[player.chest].item[0].TurnToAir();
            player.chest = -1;
            for (int i = 0; i < Main.item.Length; i++)
                Main.item[i] = new Item();
            bool broken = tryMine != null
                ? (bool)tryMine.Invoke(null, new object[] { eyeFront, dirFront, 6f, true })
                : World3D.MineOverrideProp(cx, cy - 1, zFront);
            Checks.Assert(broken, "empty 3D chest could not be mined");
            Checks.Assert(!RightClick(zFront), "mined 3D chest could still be opened");
            Checks.Assert(Main.item.Any(i => i.active && i.type == ItemID.Chest), "mined empty 3D chest did not drop a chest item");
            // Floor under the now-gone chest can be mined again.
            Checks.Assert(World3D.MineBlock(cx, floor, zFront), "floor remained locked after chest was removed");
        }
        finally
        {
            player.chest = -1;
            Main.playerInventory = false;
            activeProp?.SetValue(null, false);
            Array.Clear(Main.chest, 0, Main.chest.Length);
            World3D.Reset();
            Crafting3D.Reset();
            Placing3D.Reset();
            typeof(World3D).Assembly.GetType("Terrarium3D.Chest3D")?.GetMethod("Reset", Any)?.Invoke(null, null);
        }
    }

    private sealed class WatchingWriter(Stream stream, Func<bool> held) : BinaryWriter(stream)
    {
        public bool AlwaysHeld = true;
        public override void Write(short value)
        {
            AlwaysHeld &= held();
            base.Write(value);
        }
    }
}
