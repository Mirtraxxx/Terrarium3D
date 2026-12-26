using System;
using System.Reflection;
using MonoMod.RuntimeDetour;
using Terraria;

namespace Terrarium3D.Tests;

// The smallest Terraria initialisation World3D needs: no window, no GraphicsDevice.
public static class Headless
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic
        | BindingFlags.Static | BindingFlags.Instance;
    private static bool done;
    private static Hook killHook, placeHook;

    // The hit immunity NPC.UpdateNPC counts down, for loops that tick only the weapons.
    internal static void CoolImmunity()
    {
        foreach (var npc in Terraria.Main.npc)
            for (int i = 0; npc != null && i < npc.immune.Length; i++)
                if (npc.immune[i] > 0)
                    npc.immune[i]--;
    }

    public static void Init()
    {
        if (done)
            return;
        done = true;
        // Main's static constructor combines paths with SavePath.
        typeof(Main).Assembly.GetType("Terraria.Program").GetField("SavePath", Any)
            .SetValue(null, System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Terrarium3D.Tests"));
        Main.dedServ = true; // sound becomes a no-op
        Main.netMode = 0;
        // tileSolid, tileSolidTop, tileFrameImportant, wallHouse, TileID.Sets.
        foreach (string name in new[] { "Initialize_TileAndNPCData1",
            "Initialize_TileAndNPCData1_Part2", "Initialize_TileAndNPCData2" })
            typeof(Main).GetMethod(name, Any).Invoke(null, null);
        for (int i = 0; i < Main.liquid.Length; i++)
            Main.liquid[i] = new Liquid();
        for (int i = 0; i < Main.liquidBuffer.Length; i++)
            Main.liquidBuffer[i] = new LiquidBuffer();
        for (int i = 0; i < Main.item.Length; i++)
            Main.item[i] = new Item();
        for (int i = 0; i < Main.dust.Length; i++)
            Main.dust[i] = new Dust();
        Main.player[0] ??= new Player();
        Main.recipe[0] ??= (Recipe)typeof(Recipe).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance)[0]
            .Invoke(new object[] { null });
        var tileLoader = typeof(Main).Assembly.GetType("Terraria.ModLoader.TileLoader");
        var hookRc = tileLoader?.GetField("HookRightClick", Any);
        if (hookRc != null && hookRc.GetValue(null) == null)
            hookRc.SetValue(null, Array.CreateInstance(hookRc.FieldType.GetElementType(), 0));

        // The real KillTile / PlaceTile need loaded mod hooks, items and dust.
        // Replace them with the only part the voxel rules can see.
        killHook = new Hook(typeof(WorldGen).GetMethod("KillTile", Any),
            new Action<Action<int, int, bool, bool, bool>, int, int, bool, bool, bool>(
                (_, i, j, fail, effectOnly, _) =>
                {
                    if (fail || effectOnly)
                        return; // dust only: a grappling hook latching leaves the tile
                    Tile t = Main.tile[i, j];
                    t.HasTile = false;
                }));
        placeHook = new Hook(typeof(WorldGen).GetMethod("PlaceTile", Any),
            new Func<Func<int, int, int, bool, bool, int, int, bool>, int, int, int, bool, bool, int, int, bool>(
                (_, i, j, type, _, _, _, _) =>
                {
                    Tile t = Main.tile[i, j];
                    t.HasTile = true;
                    t.TileType = (ushort)type;
                    return true;
                }));
    }

    public static Tilemap NewTilemap(int width, int height)
        => (Tilemap)typeof(Tilemap).GetConstructors(Any)[0]
            .Invoke(new object[] { (ushort)width, (ushort)height });
}
