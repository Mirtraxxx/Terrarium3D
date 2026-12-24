using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace Terrarium3D;

// One tile as it was before anyone edited it: only what the voxel rules read,
// under the same names as Terraria's Tile.
internal struct NaturalTile
{
    public ushort Type, Wall;
    public byte LiquidAmount;
    public byte Bits; // has tile, actuated, liquid type (2), frame column (2), frame row, player-removed

    public readonly bool HasTile => (Bits & 1) != 0;
    public readonly bool IsActuated => (Bits & 2) != 0;
    public readonly ushort TileType => Type;
    public readonly ushort WallType => Wall;
    public readonly int LiquidType => Bits >> 2 & 3;
    public readonly short TileFrameX => (short)((Bits >> 4 & 3) * 18); // mod 72
    public readonly short TileFrameY => (short)((Bits >> 6 & 1) * 18); // mod 36
    public readonly bool Touched => (Bits & 128) != 0;

    public static NaturalTile From(Tile t)
    {
        var n = new NaturalTile { Wall = t.WallType, LiquidAmount = t.LiquidAmount };
        int bits = 0;
        if (t.HasTile)
        {
            n.Type = t.TileType;
            bits = t.IsActuated ? 3 : 1;
            // Autotile frames of plain blocks change with every neighbour.
            if (n.Type < Main.tileFrameImportant.Length && Main.tileFrameImportant[n.Type]
                || n.Type is TileID.Containers or TileID.Containers2 or TileID.OpenDoor)
                bits |= (t.TileFrameX / 18 & 3) << 4 | (t.TileFrameY / 18 & 1) << 6;
        }
        if (n.LiquidAmount > 0)
            bits |= (t.LiquidType & 3) << 2;
        n.Bits = (byte)bits;
        return n;
    }

    // The block itself: not its wall or liquid.
    public readonly bool SameTile(in NaturalTile o) => Type == o.Type && ((Bits ^ o.Bits) & 0b0111_0011) == 0;

    public readonly bool Same(in NaturalTile o)
        => SameTile(o) && Wall == o.Wall && LiquidAmount == o.LiquidAmount && ((Bits ^ o.Bits) & 0b1100) == 0;
}

// The world as it was first seen. Every voxel off the middle layer is generated
// from it, so mining, building or moving liquid changes only the edited voxels.
// Saved as the cells that differ from the live world, not as a whole copy.
public static class Natural3D
{
    private const string Key = "natural";

    private static NaturalTile[] _tiles; // column-major, like Main.tile
    private static int _width, _height;
    private static readonly HashSet<int> _changed = new(); // cells that must be saved

    // Changes whenever the original tiles do: anything computed from them is stale.
    internal static int Version { get; private set; } = 1;

    public static void Reset()
    {
        Version++;
        _tiles = null;
        _changed.Clear();
    }

    internal static NaturalTile At(int x, int y)
    {
        if (_tiles == null || _width != Main.maxTilesX || _height != Main.maxTilesY)
            Capture();
        return _tiles[x * _height + y];
    }

    // True while the live block is still the original one.
    internal static bool Unchanged(int x, int y) => NaturalTile.From(Main.tile[x, y]).SameTile(At(x, y));

    // After Load: the cells whose live tile may differ from the remembered one.
    internal static IEnumerable<int> ChangedCells => _changed;

    public static void Ensure()
    {
        if (Main.maxTilesX > 0 && Main.maxTilesY > 0)
            At(0, 0);
    }

    private static void Capture()
    {
        _width = Main.maxTilesX;
        _height = Main.maxTilesY;
        _changed.Clear();
        Version++;
        _tiles = new NaturalTile[_width * _height];
        for (int x = 0; x < _width; x++)
            for (int y = 0; y < _height; y++)
                _tiles[x * _height + y] = NaturalTile.From(Main.tile[x, y]);
    }

    // The player removed the original object here: whatever stands there next is theirs.
    internal static void Touch(int x, int y)
    {
        if (_tiles == null || x < 0 || y < 0 || x >= _width || y >= _height)
            return;
        _tiles[x * _height + y].Bits |= 128;
        _changed.Add(x * _height + y);
    }

    // A chest that came with the world, not one somebody put down.
    internal static bool IsOriginalChest(int tx, int ty)
    {
        if (tx < 0 || ty < 0 || tx >= Main.maxTilesX || ty >= Main.maxTilesY)
            return false;
        Tile t = Main.tile[tx, ty];
        if (!t.HasTile)
            return false;
        int ax = tx - (t.TileFrameX % 36 >= 18 ? 1 : 0), ay = ty - (t.TileFrameY % 36 >= 18 ? 1 : 0);
        if (ax < 0 || ay < 0)
            return false;
        NaturalTile n = At(ax, ay);
        return n.HasTile && n.Type == t.TileType && n.TileFrameX % 36 == 0 && n.TileFrameY == 0 && !n.Touched;
    }

    public static void Save(TagCompound tag)
    {
        if (_tiles == null)
            return;
        for (int x = 0; x < _width; x++)
            for (int y = 0; y < _height; y++)
                if (!NaturalTile.From(Main.tile[x, y]).Same(_tiles[x * _height + y]))
                    _changed.Add(x * _height + y);
        if (_changed.Count == 0)
            return;

        var cells = new int[_changed.Count];
        _changed.CopyTo(cells);
        Array.Sort(cells);
        var modTiles = new Dictionary<ushort, string>();
        var modWalls = new Dictionary<ushort, string>();
        var bytes = new MemoryStream();
        using (var w = new BinaryWriter(new DeflateStream(bytes, CompressionLevel.Optimal, true)))
        {
            w.Write(_width);
            w.Write(_height);
            w.Write(cells.Length);
            int last = 0;
            foreach (int cell in cells)
            {
                NaturalTile n = _tiles[cell];
                w.Write7BitEncodedInt(cell - last);
                last = cell;
                w.Write(n.Type);
                w.Write(n.Wall);
                w.Write(n.LiquidAmount);
                w.Write(n.Bits);
                // Modded ids change between sessions: keep their names.
                if (n.Type >= TileID.Count)
                    modTiles[n.Type] = TileID.Search.GetName(n.Type);
                if (n.Wall >= WallID.Count)
                    modWalls[n.Wall] = WallID.Search.GetName(n.Wall);
            }
        }
        var saved = new TagCompound { ["cells"] = bytes.ToArray() };
        SaveNames(saved, "tile", modTiles);
        SaveNames(saved, "wall", modWalls);
        tag[Key] = saved;
    }

    // Call after the world's tiles are loaded and before anything reads voxels.
    public static void Load(TagCompound tag)
    {
        Reset();
        if (!tag.ContainsKey(Key))
            return;
        Capture();
        TagCompound saved = tag.GetCompound(Key);
        var tiles = LoadNames(saved, "tile", name => TileID.Search.TryGetId(name, out int id) ? id : -1);
        var walls = LoadNames(saved, "wall", name => WallID.Search.TryGetId(name, out int id) ? id : -1);
        using var r = new BinaryReader(new DeflateStream(
            new MemoryStream(saved.GetByteArray("cells")), CompressionMode.Decompress));
        if (r.ReadInt32() != _width || r.ReadInt32() != _height)
            return;
        int count = r.ReadInt32(), cell = 0;
        for (int i = 0; i < count; i++)
        {
            cell += r.Read7BitEncodedInt();
            var n = new NaturalTile
            {
                Type = r.ReadUInt16(), Wall = r.ReadUInt16(),
                LiquidAmount = r.ReadByte(), Bits = r.ReadByte()
            };
            if (n.Type >= TileID.Count)
            {
                if (tiles.TryGetValue(n.Type, out int id) && id >= 0)
                    n.Type = (ushort)id;
                else
                    (n.Type, n.Bits) = (0, (byte)(n.Bits & 0b1000_1100)); // its mod is gone
            }
            if (n.Wall >= WallID.Count)
                n.Wall = walls.TryGetValue(n.Wall, out int id) && id >= 0 ? (ushort)id : (ushort)0;
            if (cell < 0 || cell >= _tiles.Length)
                break;
            _tiles[cell] = n;
            _changed.Add(cell);
        }
        Version++;
    }

    private static void SaveNames(TagCompound tag, string kind, Dictionary<ushort, string> names)
    {
        if (names.Count == 0)
            return;
        var ids = new List<int>();
        var list = new List<string>();
        foreach (var (id, name) in names)
        {
            ids.Add(id);
            list.Add(name);
        }
        tag[kind + "Ids"] = ids.ToArray();
        tag[kind + "Names"] = list;
    }

    private static Dictionary<int, int> LoadNames(TagCompound tag, string kind, Func<string, int> find)
    {
        var map = new Dictionary<int, int>();
        if (!tag.ContainsKey(kind + "Ids"))
            return map;
        int[] ids = tag.GetIntArray(kind + "Ids");
        IList<string> names = tag.GetList<string>(kind + "Names");
        for (int i = 0; i < ids.Length && i < names.Count; i++)
            map[ids[i]] = find(names[i]);
        return map;
    }
}

public sealed class Natural3DTile : GlobalTile
{
    public override void KillTile(int i, int j, int type, ref bool fail, ref bool effectOnly, ref bool noItem)
    {
        if (fail || effectOnly || type is not (TileID.Containers or TileID.Containers2))
            return;
        Tile t = Main.tile[i, j];
        Natural3D.Touch(i - (t.TileFrameX % 36 >= 18 ? 1 : 0), j - (t.TileFrameY % 36 >= 18 ? 1 : 0));
    }
}
