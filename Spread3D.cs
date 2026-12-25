using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace Terrarium3D;

// Biome conversion through the depth. Natural3D keeps deciding the shape of
// every voxel off the middle layer; this only remembers, per (x, y) column,
// which vanilla conversion reached it, and swaps the material on the way out.
// A conversion made by vanilla's random spread starts at the middle layer and
// works outwards; any other (Hardmode stripes, sprays, powder, thrown water)
// takes the whole depth at once.
public static class Spread3D
{
    private const string Key = "spread";
    internal const int LayerTicks = 1800;  // the front gains one layer this often
    private const int Ragged = 9;          // layers one column's front lags another's
    private const double DrainMs = 2;      // per tick, when thousands of tiles convert at once
    private const int FlushTicks = 20, MaxRegions = 256;

    private readonly record struct Change(int X, int Y, ushort From, byte Conversion, bool Slow, bool Wall);
    private readonly record struct Front(byte From, long Start);

    // Column-major like Main.tile. 0: never converted, else 1 + BiomeConversionID.
    private static byte[] _mark;
    private static int _width, _height;
    private static long _clock;
    // Columns whose front is still on its way, by 64x64 bucket.
    private static readonly Dictionary<int, Dictionary<int, Front>> Growing = new();

    // Hooks fill this from any thread (the Hardmode stripes run off the main
    // one); only the main thread empties it. Saving runs off the main thread
    // too: Gate keeps it from reading half a tick.
    private static readonly object Inbox = new(), Gate = new();
    private static List<Change> _incoming = new();
    private static List<Change> _pending = new();
    private static int _next;
    private static readonly Dictionary<int, World3D.EditRegion> Dirty = new();
    private static int _sinceFlush;

    [ThreadStatic] internal static int RandomUpdate; // inside vanilla's random spread

    public static void Reset()
    {
        lock (Gate)
        {
            lock (Inbox)
                _incoming.Clear();
            _pending.Clear();
            _next = 0;
            _mark = null;
            _clock = 0;
            Growing.Clear();
            Dirty.Clear();
        }
    }

    internal static void Record(int x, int y, int from, int conversion, bool wall)
    {
        if (Main.netMode != NetmodeID.SinglePlayer || WorldGen.gen)
            return;
        if (conversion == BiomeConversionID.PurificationPowder)
            conversion = BiomeConversionID.Purity;
        if (conversion < 0 || conversion > BiomeConversionID.Chlorophyte)
            return; // another mod's biome: no material to show for it
        lock (Inbox)
            _incoming.Add(new Change(x, y, (ushort)from, (byte)conversion, RandomUpdate > 0, wall));
    }

    // Once a tick, on the main thread.
    internal static void Update()
    {
        lock (Gate)
        {
            Drain(DrainMs);
            if (WorldGen.AllowedToSpreadInfections)
                Advance();
            if (Dirty.Count > 0 && (++_sinceFlush >= FlushTicks || _next >= _pending.Count))
                Notify();
        }
    }

    // Everything recorded so far, now.
    internal static void Flush()
    {
        lock (Gate)
        {
            Drain(double.PositiveInfinity);
            Notify();
        }
    }

    private static void Drain(double budget)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            if (_next >= _pending.Count)
            {
                // The stripes leave millions of slots behind.
                if (_pending.Capacity > 1 << 16)
                    _pending = new();
                _pending.Clear();
                _next = 0;
                lock (Inbox)
                    (_incoming, _pending) = (_pending, _incoming);
                if (_pending.Count == 0)
                    return;
            }
            while (_next < _pending.Count)
            {
                Take(_pending[_next++]);
                if ((_next & 63) == 0 && clock.Elapsed.TotalMilliseconds >= budget)
                    return;
            }
        }
    }

    private static void Take(in Change c)
    {
        if (c.X < 0 || c.Y < 0 || c.X >= Main.maxTilesX || c.Y >= Main.maxTilesY)
            return;
        NaturalTile natural = Natural3D.At(c.X, c.Y);
        EnsureMarks();
        if (c.Wall)
        {
            // A block that can convert speaks for its column itself.
            if (natural.WallType == WallID.None || Speaks(c.X, c.Y, c.Conversion))
                return;
        }
        // Only the world's own block passes through, not one put where it stood.
        else if (!natural.HasTile || _mark[c.X * _height + c.Y] == 0
            && Convert(c.From, BiomeConversionID.Purity) != Convert(natural.TileType, BiomeConversionID.Purity))
            return;
        Set(c.X, c.Y, c.Conversion, c.Slow);

        // Air, dirt, ore and mined cells never convert, yet the depth draws rock
        // there, copied from a block this near: give them that block's biome.
        Reach(c, 0, -1, World3D.InfluenceUp);
        Reach(c, 0, 1, World3D.InfluenceDown);
        Reach(c, -1, 0, World3D.InfluenceDown);
        Reach(c, 1, 0, World3D.InfluenceDown);
    }

    private static void Reach(in Change c, int dx, int dy, int length)
    {
        for (int d = 1; d <= length; d++)
        {
            int x = c.X + dx * d, y = c.Y + dy * d;
            if (x < 0 || y < 0 || x >= Main.maxTilesX || y >= Main.maxTilesY || Speaks(x, y, c.Conversion))
                return;
            Set(x, y, c.Conversion, c.Slow);
        }
    }

    // The world's block is still there and this conversion is about its kind.
    private static bool Speaks(int x, int y, int conversion)
    {
        NaturalTile natural = Natural3D.At(x, y);
        if (!natural.HasTile || !Subject(natural.TileType, conversion))
            return false;
        Tile now = Main.tile[x, y];
        return now.HasTile && Subject(now.TileType, conversion);
    }

    private static bool Subject(ushort type, int conversion)
        => Convertible(type) || Convert(type, conversion) != type;

    private static void EnsureMarks()
    {
        if (_mark != null && _width == Main.maxTilesX && _height == Main.maxTilesY)
            return;
        _width = Main.maxTilesX;
        _height = Main.maxTilesY;
        _mark = new byte[_width * _height];
        Growing.Clear();
    }

    private static int Bucket(int x, int y) => (x >> 6) << 12 | y >> 6;

    private static long Phase(int bucket) => unchecked((uint)bucket * 2654435761u) % LayerTicks;

    // Whole layers, counted on the bucket's own beat so its chunks remesh together.
    private static long Layers(int bucket, long start)
        => (_clock + Phase(bucket)) / LayerTicks - (start + Phase(bucket)) / LayerTicks;

    private static void Set(int x, int y, byte conversion, bool slow)
    {
        int cell = x * _height + y;
        int current = _mark[cell] - 1;
        // Purifying leaves sand, snow and forest as they are.
        if (conversion == BiomeConversionID.Purity
            && current is BiomeConversionID.Sand or BiomeConversionID.Snow or BiomeConversionID.Dirt)
            return;
        byte mark = (byte)(conversion + 1);
        int bucket = Bucket(x, y);
        Dictionary<int, Front> fronts = Growing.GetValueOrDefault(bucket);
        if (!slow)
        {
            if (fronts != null && fronts.Remove(cell) && fronts.Count == 0)
                Growing.Remove(bucket);
        }
        else if (_mark[cell] != mark)
        {
            byte from = _mark[cell];
            if (fronts != null && fronts.TryGetValue(cell, out Front front)
                && Layers(bucket, front.Start) < World3D.HomeZ / 2)
                from = front.From; // most of the depth never got the last one
            if (fronts == null)
                Growing[bucket] = fronts = new();
            fronts[cell] = new Front(from, _clock);
        }
        _mark[cell] = mark;
        Touch(bucket, x, y);
    }

    private static void Advance()
    {
        _clock++;
        List<int> done = null;
        foreach (var (bucket, fronts) in Growing)
        {
            if ((_clock + Phase(bucket)) % LayerTicks != 0)
                continue;
            List<int> arrived = null;
            foreach (var (cell, front) in fronts)
            {
                int x = cell / _height, y = cell % _height;
                Touch(bucket, x, y);
                if (Layers(bucket, front.Start) >= Math.Max(World3D.Home(x, y), World3D.Depth - World3D.Home(x, y)) + Ragged)
                    (arrived ??= new()).Add(cell);
            }
            if (arrived != null)
                foreach (int cell in arrived)
                    fronts.Remove(cell);
            if (fronts.Count == 0)
                (done ??= new()).Add(bucket);
        }
        if (done != null)
            foreach (int bucket in done)
                Growing.Remove(bucket);
    }

    private static void Touch(int bucket, int x, int y)
    {
        Dirty[bucket] = Dirty.TryGetValue(bucket, out var r)
            ? new(Math.Min(r.MinTx, x), Math.Min(r.MinTy, y), Math.Max(r.MaxTx, x), Math.Max(r.MaxTy, y))
            : new(x, y, x, y);
    }

    private static void Notify()
    {
        _sinceFlush = 0;
        if (Dirty.Count > MaxRegions)
        {
            int x0 = int.MaxValue, y0 = int.MaxValue, x1 = 0, y1 = 0;
            foreach (var r in Dirty.Values)
                (x0, y0, x1, y1) = (Math.Min(x0, r.MinTx), Math.Min(y0, r.MinTy), Math.Max(x1, r.MaxTx), Math.Max(y1, r.MaxTy));
            World3D.NotifyBackgroundEdits(x0, y0, x1, y1);
        }
        else
            foreach (var r in Dirty.Values)
                World3D.NotifyBackgroundEdits(r.MinTx, r.MinTy, r.MaxTx, r.MaxTy);
        Dirty.Clear();
    }

    internal static bool HasMarks => _mark != null;

    // True when this column shows any conversion at all. `table`, type to type,
    // then holds for all its layers, unless the front is still on its way.
    internal static bool Marked(int x, int y, out ushort[] table)
    {
        table = null;
        if (_mark == null)
            return false;
        int cell = x * _height + y;
        byte mark = _mark[cell];
        if (mark == 0)
            return false;
        if (Growing.Count == 0 || !Growing.TryGetValue(Bucket(x, y), out var fronts) || !fronts.ContainsKey(cell))
            table = Table(mark - 1);
        return true;
    }

    // The conversion layer z of an in-world column shows, as a mark.
    private static byte Shown(int x, int y, int z)
    {
        if (_mark == null)
            return 0;
        int cell = x * _height + y;
        byte mark = _mark[cell];
        if (mark == 0 || Growing.Count == 0)
            return mark;
        int bucket = Bucket(x, y);
        if (!Growing.TryGetValue(bucket, out var fronts) || !fronts.TryGetValue(cell, out Front front))
            return mark;
        int lag = (int)(World3D.SmoothNoise(x * 0.17f, y * 0.17f, z * 0.21f) * Ragged);
        return Math.Abs(z - World3D.Home(x, y)) + lag <= Layers(bucket, front.Start) ? mark : front.From;
    }

    // What a generated voxel of `type` is made of after the column's conversion.
    internal static ushort Apply(int x, int y, int z, ushort type)
    {
        byte mark = Shown(x, y, z);
        return mark == 0 || z == World3D.Home(x, y) ? type : // the middle is Main.tile's
            Convert(type, mark - 1);
    }

    // False while the front has not brought layer z what the middle has.
    internal static bool Arrived(int x, int y, int z)
        => Growing.Count == 0 || y < 0 || y >= Main.maxTilesY
            || Shown(x, y, z) == _mark[x * _height + y];

    private static bool Convertible(ushort type)
        => Main.tileMoss[type] || TileID.Sets.Conversion.Stone[type] || TileID.Sets.Conversion.Grass[type]
            || TileID.Sets.Conversion.GolfGrass[type] || TileID.Sets.Conversion.Ice[type]
            || TileID.Sets.Conversion.Sand[type] || TileID.Sets.Conversion.HardenedSand[type]
            || TileID.Sets.Conversion.Sandstone[type] || TileID.Sets.Conversion.JungleGrass[type]
            || TileID.Sets.Conversion.MushroomGrass[type];

    // Per conversion, built on first use: a chunk asks tens of thousands of times.
    private static readonly ushort[][] Tables = new ushort[BiomeConversionID.Chlorophyte + 1][];

    internal static ushort Convert(ushort type, int conversion) => Table(conversion)[type];

    private static ushort[] Table(int conversion)
    {
        ushort[] table = Tables[conversion];
        if (table != null)
            return table;
        table = new ushort[Main.tileSolid.Length];
        for (int i = 0; i < table.Length; i++)
            table[i] = Converted((ushort)i, conversion);
        return Tables[conversion] = table;
    }

    // WorldGen.Convert's table for solid blocks, without a tile to write to.
    // None of it turns a solid block into anything else than another one.
    private static ushort Converted(ushort type, int conversion)
    {
        bool stone = TileID.Sets.Conversion.Stone[type], rock = stone || Main.tileMoss[type];
        bool golf = TileID.Sets.Conversion.GolfGrass[type], grass = TileID.Sets.Conversion.Grass[type];
        bool jungle = TileID.Sets.Conversion.JungleGrass[type], ice = TileID.Sets.Conversion.Ice[type];
        bool sand = TileID.Sets.Conversion.Sand[type], hard = TileID.Sets.Conversion.HardenedSand[type];
        bool sandstone = TileID.Sets.Conversion.Sandstone[type];
        bool loose = TileID.Sets.Conversion.Snow[type] || TileID.Sets.Conversion.Dirt[type];
        switch (conversion)
        {
            case BiomeConversionID.Corruption:
                return rock ? TileID.Ebonstone : jungle ? TileID.CorruptJungleGrass : grass ? TileID.CorruptGrass
                    : ice ? TileID.CorruptIce : sand ? TileID.Ebonsand : hard ? TileID.CorruptHardenedSand
                    : sandstone ? TileID.CorruptSandstone : type;
            case BiomeConversionID.Crimson:
                return rock ? TileID.Crimstone : jungle ? TileID.CrimsonJungleGrass : grass ? TileID.CrimsonGrass
                    : ice ? TileID.FleshIce : sand ? TileID.Crimsand : hard ? TileID.CrimsonHardenedSand
                    : sandstone ? TileID.CrimsonSandstone : type;
            case BiomeConversionID.Hallow:
                return rock ? TileID.Pearlstone : golf ? TileID.GolfGrassHallowed : grass ? TileID.HallowedGrass
                    : ice ? TileID.HallowedIce : sand ? TileID.Pearlsand : hard ? TileID.HallowHardenedSand
                    : sandstone ? TileID.HallowSandstone : type;
            case BiomeConversionID.GlowingMushroom:
                return type == TileID.JungleGrass ? TileID.MushroomGrass : type;
            case BiomeConversionID.Sand:
                return grass || sand || loose ? TileID.Sand : hard ? TileID.HardenedSand
                    : rock || ice || sandstone ? TileID.Sandstone : type;
            case BiomeConversionID.Snow:
                return grass || sand || hard || loose ? TileID.SnowBlock
                    : rock || ice || sandstone ? TileID.IceBlock : type;
            case BiomeConversionID.Dirt:
                return stone || ice || sandstone ? TileID.Stone : golf ? TileID.GolfGrass : grass ? TileID.Grass
                    : sand || hard || loose ? TileID.Dirt : type;
            case BiomeConversionID.Chlorophyte:
                return type switch
                {
                    TileID.CorruptJungleGrass or TileID.CrimsonJungleGrass or TileID.CorruptGrass
                        or TileID.CrimsonGrass or TileID.Grass or TileID.GolfGrass or TileID.GolfGrassHallowed
                        or TileID.HallowedGrass => TileID.JungleGrass,
                    TileID.Dirt => TileID.Mud,
                    TileID.Ebonstone or TileID.Crimstone => TileID.Stone,
                    TileID.Ebonsand or TileID.Crimsand => TileID.Sand,
                    TileID.CorruptHardenedSand or TileID.CrimsonHardenedSand => TileID.HardenedSand,
                    TileID.CorruptSandstone or TileID.CrimsonSandstone => TileID.Sandstone,
                    _ => type
                };
            default: // purity
                return type == TileID.GolfGrassHallowed ? TileID.GolfGrass
                    : jungle || TileID.Sets.Conversion.MushroomGrass[type] ? TileID.JungleGrass
                    : grass ? type == TileID.GolfGrass ? type : TileID.Grass : stone ? TileID.Stone : sand ? TileID.Sand
                    : hard ? TileID.HardenedSand : sandstone ? TileID.Sandstone : ice ? TileID.IceBlock : type;
        }
    }

    // A world saved in Hardmode before the depth followed: read what reached the
    // middle off the difference to the remembered one.
    private static void CatchUp()
    {
        foreach (int cell in Natural3D.ChangedCells)
        {
            int x = cell / Main.maxTilesY, y = cell % Main.maxTilesY;
            NaturalTile n = Natural3D.At(x, y);
            Tile now = Main.tile[x, y];
            if (n.HasTile && now.HasTile && now.TileType != n.TileType
                && !World3D.TryGetOverride(x, y, World3D.Home(x, y), out _))
                foreach (int conversion in new[] { BiomeConversionID.Corruption, BiomeConversionID.Crimson,
                    BiomeConversionID.Hallow, BiomeConversionID.Purity })
                    if (Convert(n.TileType, conversion) == now.TileType)
                    {
                        Record(x, y, n.TileType, conversion, false);
                        break;
                    }
            int wall = now.WallType;
            if (n.WallType != WallID.None && wall != n.WallType)
            {
                if (WallID.Sets.Corrupt[wall])
                    Record(x, y, 0, BiomeConversionID.Corruption, true);
                else if (WallID.Sets.Crimson[wall])
                    Record(x, y, 0, BiomeConversionID.Crimson, true);
                else if (WallID.Sets.Hallow[wall])
                    Record(x, y, 0, BiomeConversionID.Hallow, true);
            }
        }
        Flush();
    }

    public static void Save(TagCompound tag)
    {
        lock (Gate)
            Write(tag);
    }

    private static void Write(TagCompound tag)
    {
        Change[] waiting;
        lock (Inbox)
            waiting = [.. _pending.GetRange(_next, _pending.Count - _next), .. _incoming];
        if (_mark == null && waiting.Length == 0 && !Main.hardMode)
            return;
        var bytes = new MemoryStream();
        using (var w = new BinaryWriter(new DeflateStream(bytes, CompressionLevel.Fastest, true)))
        {
            w.Write(Main.maxTilesX);
            w.Write(Main.maxTilesY);
            w.Write(_clock);
            var marks = _mark.AsSpan();
            for (int i = 0, end = 0; ; end = i)
            {
                int skip = marks[i..].IndexOfAnyExcept((byte)0);
                if (skip < 0)
                    break;
                i += skip;
                byte mark = marks[i];
                int length = marks[i..].IndexOfAnyExcept(mark);
                if (length < 0)
                    length = marks.Length - i;
                w.Write7BitEncodedInt(length);
                w.Write7BitEncodedInt(i - end);
                w.Write(mark);
                i += length;
                if (i >= marks.Length)
                    break;
            }
            w.Write7BitEncodedInt(0);
            foreach (var fronts in Growing.Values)
                foreach (var (cell, front) in fronts)
                {
                    w.Write(cell);
                    w.Write(front.From);
                    w.Write(front.Start);
                }
            w.Write(-1);
            w.Write(waiting.Length);
            foreach (Change c in waiting)
            {
                w.Write(c.X);
                w.Write(c.Y);
                w.Write(c.From);
                w.Write(c.Conversion);
                w.Write(c.Slow);
                w.Write(c.Wall);
            }
        }
        tag[Key] = bytes.ToArray();
    }

    // After the tiles, Natural3D and the overrides are in.
    public static void Load(TagCompound tag)
    {
        Reset();
        if (!tag.ContainsKey(Key))
        {
            if (Main.hardMode)
                CatchUp();
            return;
        }
        using var r = new BinaryReader(new DeflateStream(
            new MemoryStream(tag.GetByteArray(Key)), CompressionMode.Decompress));
        if (r.ReadInt32() != Main.maxTilesX || r.ReadInt32() != Main.maxTilesY)
            return;
        _clock = r.ReadInt64();
        EnsureMarks();
        int at = 0;
        for (int length; (length = r.Read7BitEncodedInt()) > 0; at += length)
        {
            at += r.Read7BitEncodedInt();
            byte mark = r.ReadByte();
            if (at < 0 || at + length > _mark.Length)
                return;
            _mark.AsSpan(at, length).Fill(mark);
        }
        for (int cell; (cell = r.ReadInt32()) >= 0 && cell < _mark.Length;)
        {
            var front = new Front(r.ReadByte(), r.ReadInt64());
            int bucket = Bucket(cell / _height, cell % _height);
            if (!Growing.TryGetValue(bucket, out var fronts))
                Growing[bucket] = fronts = new();
            fronts[cell] = front;
        }
        for (int left = r.ReadInt32(); left > 0; left--)
            _incoming.Add(new Change(r.ReadInt32(), r.ReadInt32(), r.ReadUInt16(), r.ReadByte(),
                r.ReadBoolean(), r.ReadBoolean()));
    }
}

// Where vanilla converts: WorldGen.Convert and GERunner report through the tile
// and wall hooks; grass spreading over a block reports nothing.
public sealed class Spread3DSystem : ModSystem
{
    public override void Load()
    {
        On_WorldGen.UpdateWorld += (orig) =>
        {
            Spread3D.RandomUpdate++;
            try { orig(); }
            finally { Spread3D.RandomUpdate--; }
        };
        On_WorldGen.SpreadInfectionToNearbyTile += (orig, x, y, conversion, range) =>
        {
            Spread3D.RandomUpdate++;
            try { orig(x, y, conversion, range); }
            finally { Spread3D.RandomUpdate--; }
        };
        On_WorldGen.SpreadGrass += (orig, i, j, dirt, grass, repeat, color) =>
        {
            int conversion = grass switch
            {
                TileID.CorruptGrass or TileID.CorruptJungleGrass => BiomeConversionID.Corruption,
                TileID.CrimsonGrass or TileID.CrimsonJungleGrass => BiomeConversionID.Crimson,
                TileID.HallowedGrass or TileID.GolfGrassHallowed => BiomeConversionID.Hallow,
                _ => -1
            };
            if (conversion < 0 || !WorldGen.InWorld(i, j))
            {
                orig(i, j, dirt, grass, repeat, color);
                return;
            }
            Tile t = Main.tile[i, j];
            bool was = t.HasTile && t.TileType != grass;
            int from = t.TileType;
            Spread3D.RandomUpdate++;
            try
            {
                orig(i, j, dirt, grass, repeat, color);
                if (was && t.TileType == grass)
                    Spread3D.Record(i, j, from, conversion, false);
            }
            finally { Spread3D.RandomUpdate--; }
        };
    }
}

public sealed class Spread3DTile : GlobalTile
{
    public override void OnTileConverted(int i, int j, int fromType, int toType, int conversionType)
        => Spread3D.Record(i, j, fromType, conversionType, false);
}

public sealed class Spread3DWall : GlobalWall
{
    public override void OnWallConverted(int i, int j, int fromType, int toType, int conversionType)
        => Spread3D.Record(i, j, fromType, conversionType, true);
}
