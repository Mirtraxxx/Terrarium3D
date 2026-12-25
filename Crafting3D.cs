using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;
using Terraria.ObjectData;

namespace Terrarium3D;

/// <summary>
/// Crafting stations in the 3D world. A station placed off HomeZ is one override
/// at its top-left cell plus an entry here (the other footprint cells stay out of
/// Overrides so the renderer draws it once). A station placed at HomeZ is the
/// vanilla tile plus an entry, so it renders where it was put. Overrides of a
/// station type without an entry (old single-cell saves) count as 1x1 stations.
/// </summary>
public static class Crafting3D
{
    public readonly record struct Station(int Tx, int Ty, int Z, int Type, int Style, int Width, int Height)
    {
        public bool Covers(int tx, int ty) => tx >= Tx && tx < Tx + Width && ty >= Ty && ty < Ty + Height;
    }

    private const int SwingsToBreak = 3;
    private static readonly Dictionary<(int, int, int), Station> Placed = new();
    private static HashSet<int> _stationTiles;
    private static int _stationRecipeCount = -1;
    private static (int, int, int) _mining;
    private static int _swings;

    public static void Reset()
    {
        Placed.Clear();
        _stationTiles = null;
        _swings = 0;
    }

    public static bool IsStationTile(int type)
    {
        if (type < 0 || type >= TileLoader.TileCount)
            return false;
        if (_stationTiles == null || _stationRecipeCount != Recipe.numRecipes)
        {
            _stationRecipeCount = Recipe.numRecipes;
            // The tiles vanilla AdjTiles treats as another station.
            _stationTiles = new HashSet<int> { 77, 302, 133, 134, 354, 469, 487, 355 };
            for (int i = 0; i < Recipe.numRecipes; i++)
                foreach (int tile in Main.recipe[i].requiredTile)
                    _stationTiles.Add(tile);
            for (int t = 0; t < TileLoader.TileCount; t++)
                if (TileID.Sets.CountsAsWaterSource[t] || TileID.Sets.CountsAsHoneySource[t]
                    || TileID.Sets.CountsAsLavaSource[t] || TileID.Sets.CountsAsShimmerSource[t]
                    || TileLoader.GetTile(t)?.AdjTiles.Length > 0)
                    _stationTiles.Add(t);
            _stationTiles.Remove(-1);
        }
        return _stationTiles.Contains(type);
    }

    public static bool IsPlacedObject(int type) => IsStationTile(type) || Interact3D.IsRightClickProp(type);

    internal static IEnumerable<Station> GetPlacedOffHome()
    {
        foreach (Station s in Placed.Values)
            if (!AtHome(s) && IsAlive(s))
                yield return s;
    }

    private static bool IsSolidType(int type) => Main.tileSolid[type] && !Main.tileSolidTop[type];

    private static bool AtHome(in Station s) => s.Z == World3D.Home(s.Tx, s.Ty);

    // An entry is stale once its tile or override was destroyed by anything else.
    private static bool IsAlive(in Station s)
    {
        if (AtHome(s))
            return Main.tile[s.Tx, s.Ty].HasTile && Main.tile[s.Tx, s.Ty].TileType == s.Type;
        return World3D.TryGetOverride(s.Tx, s.Ty, s.Z, out ushort type) && type == s.Type;
    }

    public static bool IsPlacedAtHome(int tx, int ty)
    {
        if (Placed.Count == 0)
            return false;
        foreach (Station s in Placed.Values)
            if (AtHome(s) && s.Covers(tx, ty) && IsAlive(s))
                return true;
        return false;
    }

    // Where the renderer draws a vanilla (HomeZ) multi-tile object: at the
    // prop depth of its top-left cell.
    private static float HomePropZ(int tx, int ty, Tile t)
    {
        TileObjectData data = TileObjectData.GetTileData(t);
        if (data != null)
        {
            tx -= t.TileFrameX % data.CoordinateFullWidth / 18;
            ty -= t.TileFrameY % data.CoordinateFullHeight / 18;
        }
        return World3D.GetPropZ(tx, ty, t.TileType);
    }

    /// <summary>The station recorded with its top-left cell at exactly this voxel.</summary>
    public static bool TryGetPlaced(int tx, int ty, int z, out Station station)
        => Placed.TryGetValue((tx, ty, z), out station) && IsAlive(station);

    /// <summary>The station occupying a voxel, at the depth where it is drawn.</summary>
    public static bool TryFindAt(int tx, int ty, int z, out Station station)
    {
        station = default;
        if (!World3D.InBounds(tx, ty, z))
            return false;
        foreach (Station s in Placed.Values)
        {
            if (s.Z == z && s.Covers(tx, ty) && IsAlive(s))
            {
                station = s;
                return true;
            }
        }
        if (World3D.TryGetOverride(tx, ty, z, out ushort type) && IsPlacedObject(type) && !IsSolidType(type))
        {
            station = new Station(tx, ty, z, type, 0, 1, 1);
            return true;
        }
        Tile t = Main.tile[tx, ty];
        if (t.HasTile && IsPlacedObject(t.TileType) && !IsSolidType(t.TileType) && !IsPlacedAtHome(tx, ty)
            && (int)MathF.Floor(HomePropZ(tx, ty, t)) == z)
        {
            station = new Station(tx, ty, World3D.Home(tx, ty), t.TileType, 0, 1, 1);
            return true;
        }
        return false;
    }

    public static bool Place(int tx, int ty, int z, int type, int style, int direction = 1)
    {
        if (!World3D.InBounds(tx, ty, z))
            return false;
        TileObjectData data = TileObjectData.GetTileData(type, style);
        int width = data?.Width ?? 1;
        int height = data?.Height ?? 1;
        int left = tx - (data?.Origin.X ?? 0);
        int top = ty - (data?.Origin.Y ?? 0);
        for (int x = left; x < left + width; x++)
            for (int y = top; y < top + height; y++)
                if (!World3D.InBounds(x, y, z) || World3D.IsSolid(x, y, z) || TryFindAt(x, y, z, out _)
                    || Chest3D.TryFindAt(x, y, z, out _)
                    || (World3D.TryGetOverride(x, y, z, out _)))
                    return false;

        if (z == World3D.Home(left, top))
        {
            // Vanilla owns its layer: it checks anchors and writes every cell with its frame.
            bool ok = data != null
                ? WorldGen.PlaceObject(tx, ty, type, mute: true, style: style, direction: direction)
                : WorldGen.PlaceTile(tx, ty, type, mute: true, forced: true, style: style);
            if (!ok || !Main.tile[tx, ty].HasTile || Main.tile[tx, ty].TileType != type)
                return false;
            Placed[(left, top, z)] = new Station(left, top, z, type, style, width, height);
        }
        else
        {
            if (data != null && data.AnchorBottom.tileCount > 0)
                for (int i = 0; i < data.AnchorBottom.tileCount; i++)
                    if (!Supports(left + data.AnchorBottom.checkStart + i, top + height, z))
                        return false;
            World3D.SetPropCell(left, top, z, type);
            Placed[(left, top, z)] = new Station(left, top, z, type, style, width, height);
        }

        Notify(left, top, width, height);
        try { Terraria.Audio.SoundEngine.PlaySound(SoundID.Dig); } catch { }
        return true;
    }

    private static bool Supports(int tx, int ty, int z)
        => World3D.IsSolid(tx, ty, z)
            || (World3D.TryGetPlatformType(tx, ty, z, out ushort platform) && TileID.Sets.Platforms[platform])
            || (TryFindAt(tx, ty, z, out Station s) && (Main.tileTable[s.Type] || Main.tileSolidTop[s.Type]));

    private static void Notify(int left, int top, int width, int height)
        => World3D.NotifyExternalTileEdits(left - 1, top - 1, left + width, top + height);

    /// <summary>
    /// One pickaxe swing at the station under the crosshair (Raycast3D passes
    /// through non-solid tiles). maxDist must stop at the first solid voxel.
    /// </summary>
    public static bool TryMine(Vector3 eye, Vector3 dir, float maxDist, bool instant = false)
    {
        for (float d = 0.2f; d <= maxDist; d += 0.1f)
        {
            Vector3 p = eye + dir * d;
            if (!TryFindAt((int)MathF.Floor(p.X), (int)MathF.Floor(-p.Y), (int)MathF.Floor(p.Z), out Station s))
                continue;
            // Altars are hammer-and-hardmode only; a pickaxe never breaks them.
            if (s.Type == TileID.DemonAltar)
                return false;
            if (_mining != (s.Tx, s.Ty, s.Z))
            {
                _mining = (s.Tx, s.Ty, s.Z);
                _swings = 0;
            }
            if (!instant && ++_swings < SwingsToBreak)
            {
                try { Terraria.Audio.SoundEngine.PlaySound(SoundID.Tink); } catch { }
                return true;
            }
            _swings = 0;
            Break(s);
            return true;
        }
        return false;
    }

    public static void Break(Station s)
    {
        bool vanilla = AtHome(s) && Main.tile[s.Tx, s.Ty].HasTile && Main.tile[s.Tx, s.Ty].TileType == s.Type;
        Item3D.RecordDropHint(s.Tx + s.Width * 0.5f, -(s.Ty + s.Height * 0.5f), s.Z + 0.5f);
        if (vanilla)
        {
            if (!WorldGen.CanKillTile(s.Tx, s.Ty))
                return;
            WorldGen.KillTile(s.Tx, s.Ty); // vanilla drops the item
        }
        else
        {
            if (!World3D.MineOverrideProp(s.Tx, s.Ty, s.Z))
                return;
            int item = TileLoader.GetItemDropFromTypeAndStyle(s.Type, s.Style);
            if (item > 0)
                Item.NewItem(new Terraria.DataStructures.EntitySource_TileBreak(s.Tx, s.Ty), s.Tx * 16, s.Ty * 16, s.Width * 16, s.Height * 16, item);
        }
        Placed.Remove((s.Tx, s.Ty, s.Z));
        Notify(s.Tx, s.Ty, s.Width, s.Height);
    }

    /// <summary>
    /// Player.AdjTiles for the 3D world: vanilla's reach around the 3D player,
    /// with the sideways distance applied along z as well.
    /// </summary>
    public static void AdjTiles(Player player, Vector3 feet)
    {
        int reachX = player.ateArtisanBread ? 8 : 4;
        int reachY = player.ateArtisanBread ? 7 : 3;
        for (int i = 0; i < player.adjTile.Length; i++)
        {
            player.oldAdjTile[i] = player.adjTile[i];
            player.adjTile[i] = false;
        }
        bool water = player.adjWater, honey = player.adjHoney, lava = player.adjLava, shimmer = player.adjShimmer;
        player.oldAdjWater = water;
        player.adjWater = player.adjHoney = player.adjLava = player.adjShimmer = false;
        player.alchemyTable = false;

        int px = (int)MathF.Floor(feet.X);
        int py = (int)MathF.Floor(-feet.Y);
        int pz = (int)MathF.Floor(feet.Z);
        for (int x = px - reachX; x <= px + reachX; x++)
        {
            for (int y = py - reachY; y < py + reachY; y++)
            {
                if (x < 0 || x >= Main.maxTilesX || y < 0 || y >= Main.maxTilesY)
                    continue;
                Tile t = Main.tile[x, y];
                // 3D liquid fills the whole column, so it has no depth of its own.
                if (t.LiquidAmount > 200 && !World3D.IsSolid(x, y, pz))
                {
                    player.adjWater |= t.LiquidType == LiquidID.Water;
                    player.adjLava |= t.LiquidType == LiquidID.Lava;
                    player.adjHoney |= t.LiquidType == LiquidID.Honey;
                    player.adjShimmer |= t.LiquidType == LiquidID.Shimmer;
                }
                bool homeStation = t.HasTile && IsStationTile(t.TileType);
                if (homeStation && !IsSolidType(t.TileType)
                    && Math.Abs((int)MathF.Floor(HomePropZ(x, y, t)) - pz) <= reachX)
                    Add(player, t.TileType);
                for (int z = pz - reachX; z <= pz + reachX; z++)
                {
                    if (homeStation && IsSolidType(t.TileType)
                        && World3D.TryGetTileType(x, y, z, out ushort solid) && solid == t.TileType)
                        Add(player, solid);
                    if (World3D.TryGetOverride(x, y, z, out ushort type) && IsStationTile(type))
                        Add(player, type);
                }
            }
        }
        // Footprint cells of 3D stations that have no override of their own.
        foreach (Station s in Placed.Values)
            if (IsStationTile(s.Type) && !AtHome(s) && Math.Abs(s.Z - pz) <= reachX
                && s.Tx <= px + reachX && s.Tx + s.Width > px - reachX
                && s.Ty < py + reachY && s.Ty + s.Height > py - reachY && IsAlive(s))
                Add(player, s.Type);

        if (!Main.playerInventory)
            return;
        bool changed = water != player.adjWater || honey != player.adjHoney
            || lava != player.adjLava || shimmer != player.adjShimmer;
        for (int i = 0; i < player.adjTile.Length && !changed; i++)
            changed = player.oldAdjTile[i] != player.adjTile[i];
        if (changed)
            Recipe.FindRecipes();
    }

    // Same equivalences as vanilla Player.AdjTiles.
    private static void Add(Player player, int type)
    {
        bool[] adj = player.adjTile;
        adj[type] = true;
        switch (type)
        {
            case 77: case 302: adj[17] = true; break;
            case 133: adj[17] = true; adj[77] = true; break;
            case 134: adj[16] = true; break;
            case 354: case 469: case 487: adj[14] = true; break;
            case 355: adj[13] = true; adj[14] = true; player.alchemyTable = true; break;
        }
        TileLoader.AdjTiles(player, type);
        player.adjWater |= TileID.Sets.CountsAsWaterSource[type];
        player.adjHoney |= TileID.Sets.CountsAsHoneySource[type];
        player.adjLava |= TileID.Sets.CountsAsLavaSource[type];
        player.adjShimmer |= TileID.Sets.CountsAsShimmerSource[type];
    }

    // Flat (tx, ty, z, type, style, width, height) records.
    public static int[] Export()
    {
        var data = new List<int>();
        foreach (Station s in Placed.Values)
            if (IsAlive(s))
                data.AddRange(new[] { s.Tx, s.Ty, s.Z, s.Type, s.Style, s.Width, s.Height });
        return data.ToArray();
    }

    public static void Import(int[] data)
    {
        Placed.Clear();
        for (int i = 0; i + 6 < data.Length; i += 7)
            if (World3D.InBounds(data[i], data[i + 1], data[i + 2]))
                Placed[(data[i], data[i + 1], data[i + 2])] = new Station(data[i], data[i + 1], data[i + 2],
                    data[i + 3], data[i + 4], data[i + 5], data[i + 6]);
    }
}

public class Crafting3DSystem : ModSystem
{
    public override void Load()
    {
        On_Player.AdjTiles += (orig, self) =>
        {
            if (TerrariumSystem.Active3D && self.whoAmI == Main.myPlayer)
                Crafting3D.AdjTiles(self, TerrariumSystem.Player.Position);
            else
                orig(self);
        };
    }

    public override void ClearWorld() => Crafting3D.Reset();

    public override void SaveWorldData(TagCompound tag)
    {
        int[] data = Crafting3D.Export();
        if (data.Length > 0)
            tag["stations"] = data;
    }

    public override void LoadWorldData(TagCompound tag)
    {
        if (tag.ContainsKey("stations"))
            Crafting3D.Import(tag.GetIntArray("stations"));
    }
}
