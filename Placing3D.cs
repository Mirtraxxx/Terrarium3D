using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace Terrarium3D;

/// <summary>
/// Placing a tile from the inventory uses up the item, and every removed voxel
/// drops one, on all layers. Vanilla drops its own tiles (HomeZ); this class
/// drops the rest, remembering placed items because voxels store no style.
/// </summary>
public static class Placing3D
{
    private static readonly Dictionary<(int Tx, int Ty, int Z), int> PlacedItems = new();

    public static void Reset() => PlacedItems.Clear();

    public static bool Place(Player player, Item item, int tx, int ty, int z)
    {
        int type = item.createTile;
        if (item.IsAir || type < TileID.Dirt)
            return false;
        // Wands (living wood, leaves) place their material instead of themselves.
        Item paid = item;
        if (item.tileWand > 0)
        {
            paid = player.inventory.Take(58).FirstOrDefault(i => i != null && i.type == item.tileWand && i.stack > 0);
            if (paid == null)
                return false;
        }

        bool isPlatform = type < TileID.Sets.Platforms.Length && TileID.Sets.Platforms[type];
        bool isProp = !isPlatform && (type == TileID.Torches || type == TileID.Campfire
            || (type < Main.tileSolid.Length && !Main.tileSolid[type]));
        bool placed = Chest3D.IsChestTile(type)
            ? Chest3D.Place(tx, ty, z, type, item.placeStyle, paid.type)
            : Door3D.IsClosedDoorTile(type)
                ? Door3D.Place(tx, ty, z, type, item.placeStyle, paid.type)
                : isProp
                    ? World3D.PlaceProp(tx, ty, z, type, item.placeStyle, player.direction)
                    : World3D.PlaceBlock(tx, ty, z, type, item.placeStyle);
        if (!placed)
            return false;

        if (paid == item && !item.consumable || !ItemLoader.ConsumeItem(paid, player))
            return true;
        Tile tile = Main.tile[tx, ty];
        bool vanillaDrops = z == World3D.Home(tx, ty) && tile.HasTile && tile.TileType == type;
        if (!vanillaDrops && !Crafting3D.IsPlacedObject(type) && !Chest3D.IsChestTile(type) && !Door3D.IsClosedDoorTile(type))
            PlacedItems[(tx, ty, z)] = paid.type;
        if (--paid.stack <= 0)
            paid.TurnToAir();
        return true;
    }

    private delegate void VanillaDrops(int x, int y, Tile tile, out int item, out int stack,
        out int secondItem, out int secondStack, bool includeLargeObjectDrops);

    private static readonly VanillaDrops GetVanillaDrops = typeof(WorldGen)
        .GetMethod("KillTile_GetItemDrops", BindingFlags.NonPublic | BindingFlags.Static)
        .CreateDelegate<VanillaDrops>();

    // Called by World3D just before a voxel that vanilla will not drop is
    // removed: the item that was placed there, else what its tile drops.
    internal static void Drop(int tx, int ty, int z, int tileType)
    {
        var (item, stack) = Take(tx, ty, z, tileType);
        Item3D.RecordDropHint(tx + 0.5f, -ty - 0.5f, z + 0.5f);
        Spawn(tx, ty, item, stack);
    }

    // tileType -1: only a placed item counts.
    internal static (int Item, int Stack) Take(int tx, int ty, int z, int tileType)
    {
        if (PlacedItems.Remove((tx, ty, z), out int placed))
            return (placed, 1);
        if (tileType < 0)
            return (0, 0);
        if (Crafting3D.IsPlacedObject(tileType) && Crafting3D.TryFindAt(tx, ty, z, out var station))
            return (TileLoader.GetItemDropFromTypeAndStyle(tileType, station.Style), 1);
        if (tileType >= TileID.Count)
            return (TileLoader.GetItemDropFromTypeAndStyle(tileType), 1);

        // Vanilla reads the type from a map cell, so lend it this one.
        Tile cell = Main.tile[tx, ty];
        var (active, type, frameX, frameY) = (cell.HasTile, cell.TileType, cell.TileFrameX, cell.TileFrameY);
        try
        {
            cell.HasTile = true;
            (cell.TileType, cell.TileFrameX, cell.TileFrameY) = ((ushort)tileType, 0, 0);
            GetVanillaDrops(tx, ty, cell, out int item, out int stack, out _, out _, false);
            return (item, stack);
        }
        finally
        {
            cell.HasTile = active;
            (cell.TileType, cell.TileFrameX, cell.TileFrameY) = (type, frameX, frameY);
        }
    }

    internal static void Spawn(int tx, int ty, int item, int stack)
    {
        if (item <= 0 || stack <= 0)
            return;
        int index = Item.NewItem(new EntitySource_TileBreak(tx, ty), tx * 16, ty * 16, 16, 16, item, stack);
        Main.item[index].TryCombiningIntoNearbyItems(index);
    }

    // Items are saved by name: modded ids change between sessions.
    public static void Save(TagCompound tag)
    {
        if (PlacedItems.Count == 0)
            return;
        List<int> types = PlacedItems.Values.Distinct().ToList();
        tag["placedNames"] = types.Select(ItemID.Search.GetName).ToList();
        tag["placedCells"] = PlacedItems
            .SelectMany(p => new[] { p.Key.Tx, p.Key.Ty, p.Key.Z, types.IndexOf(p.Value) }).ToArray();
    }

    public static void Load(TagCompound tag)
    {
        Reset();
        IList<string> names = tag.GetList<string>("placedNames");
        int[] cells = tag.GetIntArray("placedCells");
        for (int i = 0; i + 3 < cells.Length; i += 4)
            if (cells[i + 3] < names.Count && ItemID.Search.TryGetId(names[cells[i + 3]], out int type))
                PlacedItems[(cells[i], cells[i + 1], cells[i + 2])] = type;
    }
}

public sealed class Placing3DSystem : ModSystem
{
    public override void ClearWorld() => Placing3D.Reset();
    public override void SaveWorldData(TagCompound tag) => Placing3D.Save(tag);
    public override void LoadWorldData(TagCompound tag) => Placing3D.Load(tag);
}
