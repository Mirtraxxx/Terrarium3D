using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ObjectData;

namespace Terrarium3D.Tests;

// Drives only surfaces that exist with and without Crafting3D (vanilla
// Player.AdjTiles, PlaceProp, PostUpdateEverything), so both checks can be run
// against the old code, where they fail. New members are reached by reflection.
internal static class CraftingChecks
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic
        | BindingFlags.Static | BindingFlags.Instance;
    private static bool done;

    // A flat stone floor under open air; returns the player.
    private static Player Setup(out int floor)
    {
        SyntheticWorld.Build();
        World3D.Reset();
        // No mods are loaded: give the tile hook an empty list.
        var hook = typeof(ModLoader).Assembly.GetType("Terraria.ModLoader.TileLoader").GetField("HookAdjTiles", Any);
        hook.SetValue(null, Array.CreateInstance(hook.FieldType.GetElementType(), 0));
        InitOnce();
        typeof(World3D).Assembly.GetType("Terrarium3D.Crafting3D")?.GetMethod("Reset").Invoke(null, null);
        floor = 70;
        SyntheticWorld.Fill(100, 40, 160, floor - 1, TileID.Stone);
        for (int x = 100; x <= 160; x++)
            for (int y = 40; y < floor; y++)
                SyntheticWorld.Clear(x, y);
        SyntheticWorld.Fill(100, floor, 160, floor + 3, TileID.Stone);
        OuterRoom(floor);

        Main.myPlayer = 0;
        var player = new Player();
        Main.player[0] = player;
        TerrariumSystem.SetCaptureMode(false);
        return player;
    }

    // The recipes make a tile a station (Crafting3D.IsStationTile).
    internal static void InitOnce()
    {
        if (done)
            return;
        done = true;
        TileObjectData.Initialize();
        for (int i = 0; i < Main.recipe.Length; i++)
            Main.recipe[i] ??= NewRecipe();
        // One recipe per station: nothing to gather, only the tile.
        AddRecipe(ItemID.WoodenChair, TileID.WorkBenches);
        AddRecipe(ItemID.CopperBar, TileID.Furnaces);
        typeof(Recipe).GetField("numRecipes", Any).SetValue(null, 2);
        var hooks = typeof(World3D).Assembly.GetType("Terrarium3D.Crafting3DSystem");
        if (hooks != null)
            ((ModSystem)Activator.CreateInstance(hooks)).Load();
    }

    // Organic relief bulges the other layers; flatten them too. `extra` is one
    // more override cell, as an old save would hold.
    private static void OuterRoom(int floor, (int X, int Y, int Z, int Type)? extra = null)
    {
        var xs = new List<int>();
        var ys = new List<int>();
        var zs = new List<int>();
        var vals = new List<ushort>();
        void Cell(int x, int y, int z, int val) { xs.Add(x); ys.Add(y); zs.Add(z); vals.Add((ushort)val); }
        for (int x = 100; x <= 160; x++)
            for (int z = 0; z < World3D.Depth; z++)
                for (int y = floor - 6; y <= floor; y++)
                    if (z != World3D.HomeZ)
                        Cell(x, y, z, y == floor ? TileID.Stone + 1 : 0);
        if (extra is { } e)
            Cell(e.X, e.Y, e.Z, e.Type + 1);
        World3D.ImportOverrides(xs.ToArray(), ys.ToArray(), zs.ToArray(), vals.ToArray());
    }

    private static Recipe NewRecipe()
        => (Recipe)typeof(Recipe).GetConstructors(Any).First(c => !c.IsStatic).Invoke(new object[] { null });

    private static void AddRecipe(int result, int tile)
    {
        var recipe = NewRecipe();
        recipe.createItem.type = result;
        recipe.createItem.stack = 1;
        recipe.AddTile(tile);
        Main.recipe[(int)typeof(Recipe).GetField("numRecipes", Any).GetValue(null)] = recipe;
        typeof(Recipe).GetField("numRecipes", Any).SetValue(null, Recipe.numRecipes + 1);
    }

    private static void Stand(Player player, float tx, int floor, int z)
    {
        TerrariumSystem.Player.TeleportTo(new Vector3(tx, -floor, z + 0.5f)); // not a fall from where the last check stood
        TerrariumSystem.Player.SyncToTerraria(player);
    }

    private static bool Offered(int result)
    {
        for (int i = 0; i < Main.numAvailableRecipes; i++)
            if (Main.recipe[Main.availableRecipe[i]].createItem.type == result)
                return true;
        return false;
    }

    public static void Stations()
    {
        Player player = Setup(out int floor);
        int home = World3D.HomeZ;
        Main.playerInventory = true;
        try
        {
            foreach (int z in new[] { home + 20, home })
            {
                SyntheticWorld.Fill(100, floor, 160, floor + 3, TileID.Stone);
                int bench = z == home ? 110 : 130, furnace = bench + 4;
                Stand(player, 150.5f, floor, z);
                player.AdjTiles();
                Checks.Assert(!Offered(ItemID.WoodenChair) && !Offered(ItemID.CopperBar), $"z={z}: offered before placing");

                Checks.Assert(World3D.PlaceProp(bench, floor - 1, z, TileID.WorkBenches), $"z={z}: workbench not placed");
                Checks.Assert(World3D.PlaceProp(furnace, floor - 1, z, TileID.Furnaces), $"z={z}: furnace not placed");

                // Beside them, and three layers in front.
                foreach (int stand in new[] { z, z + 3 })
                {
                    Stand(player, bench + 2.5f, floor, stand);
                    player.AdjTiles();
                    Checks.Assert(Offered(ItemID.WoodenChair), $"z={z} from {stand}: no workbench recipe");
                    Checks.Assert(Offered(ItemID.CopperBar), $"z={z} from {stand}: no furnace recipe");
                }
                // Away sideways, then away in depth.
                foreach (var (x, stand) in new[] { (150.5f, z), (bench + 2.5f, z + 12) })
                {
                    Stand(player, x, floor, stand);
                    player.AdjTiles();
                    Checks.Assert(!Offered(ItemID.WoodenChair) && !Offered(ItemID.CopperBar), $"z={z}: still offered at x={x} z={stand}");
                }

                if (z == home)
                {
                    int cells = 0;
                    for (int x = furnace - 2; x <= furnace + 2; x++)
                        for (int y = floor - 3; y < floor; y++)
                            if (Main.tile[x, y].HasTile && Main.tile[x, y].TileType == TileID.Furnaces)
                                cells++;
                    Checks.Assert(cells == 6, $"HomeZ furnace is {cells} tiles, not 3x2");
                }
            }
        }
        finally { Main.playerInventory = false; }
    }

    // Old saves hold stations as one override cell.
    public static void LegacyProps()
    {
        Player player = Setup(out int floor);
        int z = World3D.HomeZ + 10;
        OuterRoom(floor, (120, floor - 1, z, TileID.WorkBenches));
        Main.playerInventory = true;
        try
        {
            Stand(player, 121.5f, floor, z);
            player.AdjTiles();
            Checks.Assert(Offered(ItemID.WoodenChair), "single-cell workbench from an old save is not a station");
        }
        finally { Main.playerInventory = false; }
    }

    // A station off HomeZ: the pickaxe removes it and gives its item back.
    public static void Mining()
    {
        Player player = Setup(out int floor);
        var mine = typeof(World3D).Assembly.GetType("Terrarium3D.Crafting3D")?.GetMethod("TryMine");
        Checks.Assert(mine != null, "non-solid stations cannot be mined");
        // Filled from the mods' items at load; only this entry is needed.
        var drops = (IDictionary<(int, int), int>)typeof(ModLoader).Assembly
            .GetType("Terraria.ModLoader.TileLoader").GetField("tileTypeAndTileStyleToItemType", Any).GetValue(null);
        drops[(TileID.WorkBenches, 0)] = ItemID.WorkBench;
        for (int i = 0; i < Main.item.Length; i++)
            Main.item[i] = new Item();
        int z = World3D.HomeZ + 20;
        Checks.Assert(World3D.PlaceProp(130, floor - 1, z, TileID.WorkBenches), "workbench not placed");
        Main.playerInventory = true;
        Stand(player, 131.5f, floor, z);
        player.AdjTiles();
        Main.playerInventory = false;
        Checks.Assert(Offered(ItemID.WoodenChair), "no workbench recipe before mining");
        // Looking down +x at the second tile of the bench.
        var eye = new Vector3(133.5f, -(floor - 0.5f), z + 0.5f);
        Checks.Assert((bool)mine.Invoke(null, new object[] { eye, -Vector3.UnitX, 6f, true }), "nothing to mine");
        Checks.Assert(!World3D.TryGetOverride(130, floor - 1, z, out _), "the prop is still there");
        Checks.Assert(Main.item.Any(i => i.active && i.type == ItemID.WorkBench), "no workbench item dropped");
        Main.playerInventory = true;
        try
        {
            player.AdjTiles();
            Checks.Assert(!Offered(ItemID.WoodenChair), "recipe still offered after mining");
        }
        finally { Main.playerInventory = false; }
    }

    // Placing uses up one item; removing the voxel by hand or by bomb, also
    // after save/load, gives that same item back exactly once.
    public static void PlacingConsumes()
    {
        Player player = Setup(out int floor);
        Placing3D.Reset();
        for (int i = 0; i < Main.item.Length; i++)
            Main.item[i] = new Item();
        int z = World3D.HomeZ + 20, y = floor - 1;
        int Dropped(int type) => Main.item.Where(i => i.active && i.type == type).Sum(i => i.stack);
        // Built by hand: SetDefaults needs loaded mods.
        Item Hold(int type, int tile, int style, int stack) => player.inventory[0] = new Item
        { type = type, createTile = tile, placeStyle = style, stack = stack, maxStack = 9999, consumable = true };

        Item stone = Hold(ItemID.StoneBlock, TileID.Stone, 0, 2);
        Checks.Assert(Placing3D.Place(player, stone, 120, y, z) && stone.stack == 1, "stone not consumed");
        Checks.Assert(!Placing3D.Place(player, stone, 120, y, z) && stone.stack == 1, "a refused placement consumed stone");
        Checks.Assert(Placing3D.Place(player, stone, 124, y, z) && stone.IsAir, "last stone not consumed");
        Checks.Assert(World3D.MineBlock(120, y, z) && Dropped(ItemID.StoneBlock) == 1, "mined stone not returned");
        World3D.CarveSphereCrater(124, y, z, 0.5f);
        Checks.Assert(Dropped(ItemID.StoneBlock) == 2, "bombed stone not returned");

        // Blocks nobody placed drop on every layer too, with vanilla's drop.
        int natural = z + 5;
        Checks.Assert(World3D.MineBlock(120, floor + 1, natural) && Dropped(ItemID.StoneBlock) == 3, "natural stone gave nothing");
        World3D.PlaceBlock(120, y, z, TileID.Grass);
        Checks.Assert(World3D.MineBlock(120, y, z) && Dropped(ItemID.DirtBlock) == 1, "grass did not drop dirt");
        int stoneBefore = Dropped(ItemID.StoneBlock);
        int carved = World3D.CarveSphereCrater(140, floor + 2, World3D.HomeZ + 30, 1.5f);
        Checks.Assert(carved > 1 && Dropped(ItemID.StoneBlock) == stoneBefore + carved, "bombed natural stone lost");

        Item torch = Hold(ItemID.IceTorch, TileID.Torches, 9, 1);
        Checks.Assert(Placing3D.Place(player, torch, 128, y, z) && torch.IsAir, "torch not consumed");
        var tag = new Terraria.ModLoader.IO.TagCompound();
        Placing3D.Save(tag);
        Placing3D.Reset();
        Placing3D.Load(tag);
        Checks.Assert(World3D.MineOverrideProp(128, y, z) && Dropped(ItemID.IceTorch) == 1, "ice torch not returned");

        Item bench = Hold(ItemID.WorkBench, TileID.WorkBenches, 0, 1);
        Checks.Assert(Placing3D.Place(player, bench, 130, y, z) && bench.IsAir, "workbench not consumed");
    }

    public static void HiddenPlayerStaysPut()
    {
        Player player = Setup(out int floor);
        if (Main.instance == null)
        {
            var main = (Main)RuntimeHelpers.GetUninitializedObject(typeof(Main));
            // Already "visible", so setting it again never reaches SDL.
            typeof(Game).GetFields(Any).Single(f => f.Name.EndsWith("isMouseVisible", StringComparison.OrdinalIgnoreCase))
                .SetValue(main, true);
            typeof(Main).GetField("instance", Any).SetValue(null, main);
        }
        for (int i = 0; i < Main.npc.Length; i++)
            Main.npc[i] ??= new NPC();
        Main.gameMenu = false;
        Stand(player, 120.5f, floor, World3D.HomeZ + 20);
        Vector2 stand = player.Bottom;
        var system = new TerrariumSystem();
        Main.playerInventory = true;
        try
        {
            for (int tick = 0; tick < 60; tick++)
            {
                // What vanilla's update does to the hidden player: gravity and A/D.
                player.velocity += new Vector2(0.4f, 0.4f);
                player.position += player.velocity;
                system.PostUpdateEverything();
            }
            float off = Vector2.Distance(player.Bottom, stand) / 16f;
            Checks.Assert(off < 0.01f, $"hidden player drifted {off:F1} tiles with the inventory open");

            // Autopause off: Terraria still calls the hook, so the 3D world must run.
            TerrariumSystem.Player.Position.Y += 3f;
            float top = TerrariumSystem.Player.Position.Y;
            for (int tick = 0; tick < 60; tick++)
                system.PostUpdateEverything();
            Checks.Assert(TerrariumSystem.Player.Position.Y < top - 2f, "the 3D world froze with the inventory open");
            var keys = TerrariumSystem.WalkKeys(new KeyboardState(Keys.W, Keys.LeftAlt, Keys.LeftControl, Keys.Space));
            Checks.Assert(keys.GetPressedKeys().Length == 2 && keys.IsKeyDown(Keys.W) && keys.IsKeyDown(Keys.Space),
                "an inventory shortcut reached the 3D world");
        }
        finally { Main.playerInventory = false; }
    }
}
