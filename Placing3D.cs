using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Audio;
using Terraria.DataStructures;
using Terraria.GameContent;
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

    // The sheet row of placed platforms that are not plain wood. Voxels only store the tile type.
    private static readonly Dictionary<(int Tx, int Ty, int Z), int> PlatformRows = new();

    public static void Reset()
    {
        PlacedItems.Clear();
        PlatformRows.Clear();
    }

    private static void Remember((int Tx, int Ty, int Z) at, int itemType)
    {
        PlacedItems[at] = itemType;
        if (ContentSamples.ItemsByType.TryGetValue(itemType, out Item item) && item.placeStyle > 0 && SmartTools3D.IsPlatformItem(item))
            PlatformRows[at] = item.placeStyle * 18;
        else
            PlatformRows.Remove(at);
    }

    internal static void CopyPlatformRows(Rectangle tiles, Dictionary<(int Tx, int Ty, int Z), int> into)
    {
        into.Clear();
        foreach (var (at, row) in PlatformRows)
            if (tiles.Contains(at.Tx, at.Ty))
                into[at] = row;
    }

    // The item a player placed at this cell off the vanilla layer, 0 if none.
    internal static int PlacedItem(int tx, int ty, int z) => PlacedItems.GetValueOrDefault((tx, ty, z));

    public static bool Place(Player player, Item item, int tx, int ty, int z)
    {
        int type = item.createTile;
        if (item.IsAir || type < TileID.Dirt)
            return false;
        if (IsGrassSeedTile(type))
            return TryPlantSeed(player, item, tx, ty, z, type);
        if (SmartTools3D.DrownsAt(item, tx, ty, z))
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
            Remember((tx, ty, z), paid.type);
        if (--paid.stack <= 0)
            paid.TurnToAir();
        return true;
    }

    // Matches vanilla Player.PlaceThing_Tiles_BlockPlacementForAssortedThings.
    public static bool IsGrassSeedTile(int type)
        => type >= 0 && ((type < TileID.Sets.Grass.Length && TileID.Sets.Grass[type] && type != 477 && type != 492)
            || (type < TileID.Sets.GrassSpecial.Length && TileID.Sets.GrassSpecial[type])
            || (type < TileID.Sets.NeedsGrassFraming.Length && TileID.Sets.NeedsGrassFraming[type]));

    private static int RequiredBaseTile(int type)
    {
        if (type < TileID.Sets.Grass.Length && TileID.Sets.Grass[type])
            return TileID.Dirt;
        if (type < TileID.Sets.GrassSpecial.Length && TileID.Sets.GrassSpecial[type])
            return TileID.Mud;
        return TileID.Sets.NeedsGrassFramingDirt[type];
    }

    private static bool TryPlantSeed(Player player, Item item, int tx, int ty, int z, int tileType)
    {
        if (!World3D.InBounds(tx, ty, z) || World3D.IsActuated(tx, ty, z))
            return false;
        if (!World3D.TryGetTileType(tx, ty, z, out ushort cur) || cur != RequiredBaseTile(tileType))
            return false;
        if (!World3D.ConvertBlock(tx, ty, z, (ushort)tileType))
            return false;
        if (item.consumable && ItemLoader.ConsumeItem(item, player) && --item.stack <= 0)
            item.TurnToAir();
        try { SoundEngine.PlaySound(SoundID.Dig); } catch { }
        return true;
    }

    private static readonly ushort[] MossAndBrickIds =
    {
        182, 515, 180, 513, 179, 512, 183, 516, 181, 514, 381, 517,
        534, 535, 536, 537, 539, 540, 625, 626, 627, 628
    };

    private static readonly ushort[] DefaultMossIds = { 182, 180, 179, 183, 181 };
    private static readonly ushort[] DefaultMossBrickIds = { 515, 513, 512, 516, 514 };

    private static ushort PickDominantMoss(int cx, int cy, bool brick)
    {
        Span<int> counts = stackalloc int[MossAndBrickIds.Length];
        int x0 = Math.Max(0, cx - 25), x1 = Math.Min(Main.maxTilesX - 1, cx + 25);
        int y0 = Math.Max(0, cy - 25), y1 = Math.Min(Main.maxTilesY - 1, cy + 25);
        for (int x = x0; x <= x1; x++)
        {
            for (int y = y0; y <= y1; y++)
            {
                Tile t = Main.tile[x, y];
                if (!t.HasTile)
                    continue;
                int idx = Array.IndexOf(MossAndBrickIds, t.TileType);
                if (idx >= 0)
                    counts[idx]++;
            }
        }
        int bestCount = 0;
        ushort bestType = 0;
        for (int i = 0; i < counts.Length; i++)
        {
            if (counts[i] > bestCount)
            {
                bestCount = counts[i];
                bestType = MossAndBrickIds[i];
            }
        }
        if (bestCount == 0)
        {
            ushort[] defaults = brick ? DefaultMossBrickIds : DefaultMossIds;
            int pick = Main.rand != null ? Main.rand.Next(defaults.Length) : 0;
            return defaults[pick];
        }
        // Pairs are (moss, brick); flip to the requested variant.
        int pairIdx = Array.IndexOf(MossAndBrickIds, bestType);
        return brick ? MossAndBrickIds[pairIdx | 1] : MossAndBrickIds[pairIdx & ~1];
    }

    // Staff of Regrowth (213) and Axe of Regrowth (5295): converts unactuated
    // Dirt -> Grass, Stone -> Moss, and GrayBrick -> MossBrick on the aimed block.
    public static bool TryUseRegrowth(Player player, Item item, int tx, int ty, int z)
    {
        if (item == null || item.type is not (ItemID.StaffofRegrowth or ItemID.AcornAxe))
            return false;
        if (!World3D.InBounds(tx, ty, z) || World3D.IsActuated(tx, ty, z))
            return false;
        if (!World3D.TryGetTileType(tx, ty, z, out ushort cur))
            return false;
        ushort target;
        if (cur == TileID.Dirt)
            target = TileID.Grass;
        else if (cur == TileID.Stone)
            target = PickDominantMoss(tx, ty, brick: false);
        else if (cur == TileID.GrayBrick)
            target = PickDominantMoss(tx, ty, brick: true);
        else
            return false;

        if (!World3D.ConvertBlock(tx, ty, z, target))
            return false;
        try { SoundEngine.PlaySound(SoundID.Dig); } catch { }
        return true;
    }

    private static readonly Action<Player, int, int> VanillaExtractinatorUse = typeof(Player)
        .GetMethod("ExtractinatorUse", BindingFlags.NonPublic | BindingFlags.Instance)
        .CreateDelegate<Action<Player, int, int>>();

    public static bool IsExtractinatorItem(Item item)
        => item != null && !item.IsAir
            && (item.chlorophyteExtractinatorConsumable
                || (item.type >= 0 && item.type < ItemID.Sets.ExtractinatorMode.Length
                    && ItemID.Sets.ExtractinatorMode[item.type] >= 0));

    // Scans along the aim ray for an Extractinator or Chlorophyte Extractinator on any layer.
    public static bool TryFindExtractinator(Vector3 eye, Vector3 dir, float maxDist,
        out int tx, out int ty, out int z, out ushort blockType)
    {
        tx = ty = z = 0;
        blockType = 0;
        for (float d = 0.2f; d <= maxDist; d += 0.15f)
        {
            Vector3 p = eye + dir * d;
            int cx = (int)MathF.Floor(p.X), cy = (int)MathF.Floor(-p.Y), cz = (int)MathF.Floor(p.Z);
            if (!World3D.InBounds(cx, cy, cz))
                continue;
            if (Crafting3D.TryFindAt(cx, cy, cz, out var st)
                && st.Type is TileID.Extractinator or TileID.ChlorophyteExtractinator)
            {
                tx = cx; ty = cy; z = cz; blockType = (ushort)st.Type;
                return true;
            }
            if (cz == World3D.HomeOf(cx, cy) && Main.tile[cx, cy].HasTile
                && Main.tile[cx, cy].TileType is TileID.Extractinator or TileID.ChlorophyteExtractinator)
            {
                tx = cx; ty = cy; z = cz; blockType = Main.tile[cx, cy].TileType;
                return true;
            }
            if (World3D.TryGetOverride(cx, cy, cz, out ushort ov)
                && ov is TileID.Extractinator or TileID.ChlorophyteExtractinator)
            {
                tx = cx; ty = cy; z = cz; blockType = ov;
                return true;
            }
        }
        return false;
    }

    // Feeds Silt, Slush, Desert Fossil (or Chlorophyte Extractinator trade items) into
    // an aimed Extractinator using vanilla's ExtractinatorUse loot table.
    public static bool TryUseExtractinator(Player player, Item item, int tx, int ty, int z, ushort blockType)
    {
        if (player == null || item == null || item.IsAir || item.stack <= 0)
            return false;
        if (blockType is not (TileID.Extractinator or TileID.ChlorophyteExtractinator))
            return false;

        if (blockType == TileID.ChlorophyteExtractinator
            && ItemTrader.ChlorophyteExtractinator.TryGetTradeOption(item, out var option))
        {
            Item3D.RecordDropHint(tx + 0.5f, -ty - 0.5f, z + 0.5f);
            item.stack -= option.TakingItemStack;
            if (item.stack <= 0)
                item.TurnToAir();
            Spawn(tx, ty, option.GivingITemType, option.GivingItemStack);
            try { SoundEngine.PlaySound(SoundID.Grab); } catch { }
            return true;
        }

        if (item.type < 0 || item.type >= ItemID.Sets.ExtractinatorMode.Length)
            return false;
        int extractMode = ItemID.Sets.ExtractinatorMode[item.type];
        if (extractMode < 0)
            return false;

        int oldMx = Main.mouseX, oldMy = Main.mouseY;
        Vector2 oldScreen = Main.screenPosition;
        int oldTx = Player.tileTargetX, oldTy = Player.tileTargetY;
        try
        {
            Main.screenPosition = new Vector2(tx * 16f, ty * 16f);
            Main.mouseX = 0;
            Main.mouseY = 0;
            Player.tileTargetX = tx;
            Player.tileTargetY = ty;
            Item3D.RecordDropHint(tx + 0.5f, -ty - 0.5f, z + 0.5f);
            VanillaExtractinatorUse(player, extractMode, blockType);
        }
        finally
        {
            Main.mouseX = oldMx;
            Main.mouseY = oldMy;
            Main.screenPosition = oldScreen;
            Player.tileTargetX = oldTx;
            Player.tileTargetY = oldTy;
        }
        if (item.consumable && ItemLoader.ConsumeItem(item, player) && --item.stack <= 0)
            item.TurnToAir();
        try { SoundEngine.PlaySound(SoundID.Grab); } catch { }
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
        PlatformRows.Remove((tx, ty, z));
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
                Remember((cells[i], cells[i + 1], cells[i + 2]), type);
    }
}

public sealed class Placing3DSystem : ModSystem
{
    public override void ClearWorld() => Placing3D.Reset();
    public override void SaveWorldData(TagCompound tag) => Placing3D.Save(tag);
    public override void LoadWorldData(TagCompound tag) => Placing3D.Load(tag);
}
