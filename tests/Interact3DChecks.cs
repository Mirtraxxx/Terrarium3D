using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;
using Terraria.ObjectData;

namespace Terrarium3D.Tests;

// Portable storage (Piggy Bank, Safe, Defender's Forge, Void Vault) and buff stations
// (Crystal Ball, Ammo Box, Bewitching Table, Sharpening Station, War Table, Slice of Cake)
// on right-click at HomeZ and off HomeZ.
internal static class Interact3DChecks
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
        var tileLoader = typeof(ModLoader).Assembly.GetType("Terraria.ModLoader.TileLoader");
        foreach (string field in new[] { "HookAdjTiles", "HookRightClick" })
        {
            var f = tileLoader.GetField(field, Any);
            if (f != null && f.GetValue(null) == null)
                f.SetValue(null, Array.CreateInstance(f.FieldType.GetElementType(), 0));
        }
        var buffLoader = typeof(ModLoader).Assembly.GetType("Terraria.ModLoader.BuffLoader");
        var reApply = buffLoader?.GetField("HookReApply", Any);
        if (reApply != null && reApply.GetValue(null) == null)
            reApply.SetValue(null, Array.CreateInstance(reApply.FieldType.GetElementType(), 0));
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
        Chest3D.Reset();
        Array.Clear(Main.chest, 0, Main.chest.Length);
        for (int i = 0; i < Main.item.Length; i++)
            Main.item[i] = new Item();
        floor = 70;
        for (int x = 80; x <= 220; x++)
        {
            for (int y = 50; y < floor; y++)
                SyntheticWorld.Clear(x, y);
            for (int y = floor; y <= floor + 3; y++)
                SyntheticWorld.Set(x, y, TileID.Stone);
        }
        var xs = new List<int>();
        var ys = new List<int>();
        var zs = new List<int>();
        var vals = new List<ushort>();
        for (int x = 80; x <= 220; x++)
            for (int z = 0; z < World3D.Depth; z++)
                if (z != World3D.HomeZ)
                    for (int y = floor - 10; y <= floor; y++)
                    {
                        xs.Add(x);
                        ys.Add(y);
                        zs.Add(z);
                        vals.Add((ushort)(y == floor ? TileID.Stone + 1 : 0));
                    }
        World3D.ImportOverrides(xs.ToArray(), ys.ToArray(), zs.ToArray(), vals.ToArray());

        Main.myPlayer = 0;
        Main.gameMenu = false;
        var player = new Player { chest = -1, width = 20, height = 42, disableVoidBag = -1 };
        Main.player[0] = player;
        TerrariumSystem.SetCaptureMode(false);
        return player;
    }

    private static void Stand(Player player, float tx, int floor, float z)
    {
        TerrariumSystem.Player.Position = new Vector3(tx, -floor, z);
        TerrariumSystem.Player.SyncToTerraria(player);
    }

    private static Item MakePlaceable(int itemType, int tileType)
        => new() { type = itemType, netID = itemType, stack = 5, maxStack = 9999, createTile = tileType, consumable = true };

    private static int BuffTimeOf(Player p, int buffId)
    {
        int idx = p.FindBuffIndex(buffId);
        return idx >= 0 ? p.buffTime[idx] : 0;
    }

    public static void Run()
    {
        Player player = Setup(out int floor);
        int home = World3D.HomeZ;
        int offZ = home + 14;

        var activeProp = typeof(TerrariumSystem).GetProperty("Active3D", Any);
        var interact = typeof(TerrariumSystem).GetMethod("TryInteractNearbyChestOrDoor", Any);
        var rangeCheck = typeof(Player).GetMethod("HandleBeingInChestRange", Any);
        var sys = new TerrariumSystem();
        var craftSys = new Crafting3DSystem();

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
            var banks = new (string Name, int Item, int Tile, int ExpectedChest, bool NeedsTable)[]
            {
                ("PiggyBank", ItemID.PiggyBank, TileID.PiggyBank, -2, true),
                ("Safe", ItemID.Safe, TileID.Safes, -3, false),
                ("DefendersForge", ItemID.DefendersForge, TileID.DefendersForge, -4, false),
                ("VoidVault", ItemID.VoidVault, TileID.VoidVault, -5, false),
            };
            var buffs = new (string Name, int Item, int Tile, int BuffId, int MinTime, bool NeedsTable)[]
            {
                ("CrystalBall", ItemID.CrystalBall, TileID.CrystalBall, BuffID.Clairvoyance, 100000, true),
                ("AmmoBox", ItemID.AmmoBox, TileID.AmmoBox, BuffID.AmmoBox, 100000, false),
                ("BewitchingTable", ItemID.BewitchingTable, TileID.BewitchingTable, BuffID.Bewitched, 100000, false),
                ("SharpeningStation", ItemID.SharpeningStation, TileID.SharpeningStation, BuffID.Sharpened, 100000, false),
                ("WarTable", ItemID.WarTable, TileID.WarTable, BuffID.WarTable, 100000, false),
                ("SliceOfCake", ItemID.SliceOfCake, TileID.SliceOfCake, BuffID.SugarRush, 7000, false),
            };

            foreach (int z in new[] { home, offZ })
            {
                int cursorX = 95;
                // 1. Portable banks
                foreach (var b in banks)
                {
                    int placeY = floor - 1;
                    if (b.NeedsTable)
                    {
                        Item bench = MakePlaceable(ItemID.WorkBench, TileID.WorkBenches);
                        Checks.Assert(Placing3D.Place(player, bench, cursorX, floor - 1, z), $"z={z}: bench under {b.Name} not placed");
                        placeY = floor - 2;
                    }
                    Item item = MakePlaceable(b.Item, b.Tile);
                    Checks.Assert(Placing3D.Place(player, item, cursorX, placeY, z), $"z={z}: {b.Name} not placed");

                    Stand(player, cursorX - 2f, floor, z + 0.5f);
                    var eye = TerrariumSystem.Player.Position + new Vector3(0f, Player3D.EyeHeight, 0f);
                    var aim = new Vector3(cursorX + 0.5f, -(placeY - 0.5f), z + 0.5f);
                    player.chest = -1;
                    bool used = (bool)interact.Invoke(sys, new object[] { player, eye, Vector3.Normalize(aim - eye) });
                    Checks.Assert(used && player.chest == b.ExpectedChest,
                        $"z={z}: right-click on {b.Name} gave used={used}, chest={player.chest} (expected {b.ExpectedChest})");

                    // Stays open beside it.
                    rangeCheck.Invoke(player, null);
                    Checks.Assert(player.chest == b.ExpectedChest, $"z={z}: {b.Name} closed while standing beside it");

                    // Closes when walking away in Z.
                    Stand(player, cursorX - 2f, floor, z + 12.5f);
                    rangeCheck.Invoke(player, null);
                    Checks.Assert(player.chest == -1, $"z={z}: {b.Name} did not close after walking away in Z");

                    // Re-open and verify second right-click toggles closed.
                    Stand(player, cursorX - 2f, floor, z + 0.5f);
                    Checks.Assert((bool)interact.Invoke(sys, new object[] { player, eye, Vector3.Normalize(aim - eye) })
                        && player.chest == b.ExpectedChest, $"z={z}: {b.Name} reopen failed");
                    Checks.Assert((bool)interact.Invoke(sys, new object[] { player, eye, Vector3.Normalize(aim - eye) })
                        && player.chest == -1, $"z={z}: {b.Name} did not toggle closed on second right-click");

                    cursorX += 8;
                }

                // 2. Buff stations
                foreach (var st in buffs)
                {
                    int placeY = floor - 1;
                    if (st.NeedsTable)
                    {
                        Item bench = MakePlaceable(ItemID.WorkBench, TileID.WorkBenches);
                        Checks.Assert(Placing3D.Place(player, bench, cursorX, floor - 1, z), $"z={z}: bench under {st.Name} not placed");
                        placeY = floor - 2;
                    }
                    Item item = MakePlaceable(st.Item, st.Tile);
                    Checks.Assert(Placing3D.Place(player, item, cursorX, placeY, z), $"z={z}: {st.Name} not placed");

                    player.ClearBuff(st.BuffId);
                    Stand(player, cursorX - 2f, floor, z + 0.5f);
                    var eye = TerrariumSystem.Player.Position + new Vector3(0f, Player3D.EyeHeight, 0f);
                    var aim = new Vector3(cursorX + 0.5f, -(placeY - 0.5f), z + 0.5f);
                    bool used = (bool)interact.Invoke(sys, new object[] { player, eye, Vector3.Normalize(aim - eye) });
                    int time = BuffTimeOf(player, st.BuffId);
                    Checks.Assert(used && time >= st.MinTime,
                        $"z={z}: right-click on {st.Name} gave used={used}, buffTime={time} (expected >= {st.MinTime})");

                    cursorX += 8;
                }
            }

            // 3. Off-HomeZ banks and buff stations survive save/load and still work on right-click.
            var worldTag = new TagCompound();
            var craftTag = new TagCompound();
            sys.SaveWorldData(worldTag);
            craftSys.SaveWorldData(craftTag);
            World3D.Reset();
            Crafting3D.Reset();
            sys.LoadWorldData(worldTag);
            craftSys.LoadWorldData(craftTag);

            // Safe at x=103, offZ and SharpeningStation at x=151, offZ.
            Stand(player, 101f, floor, offZ + 0.5f);
            var eyeReload = TerrariumSystem.Player.Position + new Vector3(0f, Player3D.EyeHeight, 0f);
            var safeAim = new Vector3(103.5f, -(floor - 1.5f), offZ + 0.5f);
            player.chest = -1;
            Checks.Assert((bool)interact.Invoke(sys, new object[] { player, eyeReload, Vector3.Normalize(safeAim - eyeReload) })
                && player.chest == -3, "Safe off HomeZ failed to open after reload");
            player.chest = -1;

            // Mining the off-HomeZ Safe removes it.
            var drops = (IDictionary<(int, int), int>)typeof(ModLoader).Assembly
                .GetType("Terraria.ModLoader.TileLoader").GetField("tileTypeAndTileStyleToItemType", Any).GetValue(null);
            drops[(TileID.Safes, 0)] = ItemID.Safe;
            Checks.Assert(Crafting3D.TryMine(eyeReload, Vector3.Normalize(safeAim - eyeReload), 6f, instant: true),
                "Safe off HomeZ could not be mined");
            Checks.Assert(Main.item.Any(i => i.active && i.type == ItemID.Safe), "mined Safe did not drop item");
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
            Chest3D.Reset();
        }
    }
}
