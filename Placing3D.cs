using System.Collections.Generic;
using System.Linq;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace Terrarium3D;

/// <summary>
/// Placing a tile from the inventory uses up the item, as in vanilla. Vanilla
/// tiles (HomeZ) and crafting stations drop their own item; for every other
/// placed voxel the item is remembered here and dropped when it is removed.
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
        bool placed = isProp
            ? World3D.PlaceProp(tx, ty, z, type, item.placeStyle, player.direction)
            : World3D.PlaceBlock(tx, ty, z, type, item.placeStyle);
        if (!placed)
            return false;

        if (paid == item && !item.consumable || !ItemLoader.ConsumeItem(paid, player))
            return true;
        Tile tile = Main.tile[tx, ty];
        bool vanillaDrops = z == World3D.HomeZ && tile.HasTile && tile.TileType == type;
        if (!vanillaDrops && !Crafting3D.IsStationTile(type))
            PlacedItems[(tx, ty, z)] = paid.type;
        if (--paid.stack <= 0)
            paid.TurnToAir();
        return true;
    }

    // Called by World3D whenever a voxel is removed or replaced.
    internal static void Drop(int tx, int ty, int z)
    {
        if (PlacedItems.Count == 0 || !PlacedItems.Remove((tx, ty, z), out int type))
            return;
        Item3D.RecordDropHint(tx + 0.5f, -ty - 0.5f, z + 0.5f);
        int index = Item.NewItem(new EntitySource_TileBreak(tx, ty), tx * 16, ty * 16, 16, 16, type);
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
