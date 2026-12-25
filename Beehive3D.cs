using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace Terrarium3D;

// Underground jungle beehives in 3D: a rounded, ribbed hanging shell anchored to
// the ceiling, a domed chamber with curved honey dams and a round larva stump,
// a walkable entrance archway above the honey, and a mossy cavern enclosing it.
// Built once per world from Natural3D so player edits never reshape off-Home layers.
// HomeZ stays vanilla, and LandShape.Stretched leaves the old hive untouched.
internal static class Beehive3D
{
    private const int StripShift = 5; // 32-tile strips
    private const int PadX = 14;
    private const int PadY = 12;
    private const int MinHiveTiles = 60;
    private const int MinHiveWalls = 30;
    private const int MaxComponentCells = 25000;

    internal sealed class Hive
    {
        public Rectangle BodyBox;
        public Rectangle Box;
        public int Depth, HomeZ, CenterZ;
        public int EntryX, EntryY, EntryZ, EntrySide;
        public List<(int X, int Y)> Larvas = new();
        public ushort Rock;
        public UInt128[] HiveBits;
        public UInt128[] RockBits;
        public UInt128[] AirBits;
        public UInt128[] HoneyBits;
        public byte[] HoneyFill;
        public bool[] HasHoneyCol;

        internal int Index(int tx, int ty) => (ty - Box.Y) * Box.Width + (tx - Box.X);
    }

    private sealed class Index
    {
        public readonly int Version, Depth;
        public readonly int MinX, SpanX, MinY, SpanY;
        public readonly Hive[][] Strips;
        public readonly Hive[] All;

        public Index(int version, int depth, Hive[] all, Hive[][] strips, int minX, int endX, int minY, int endY)
        {
            Version = version;
            Depth = depth;
            All = all;
            Strips = strips;
            MinX = minX;
            SpanX = Math.Max(0, endX - minX);
            MinY = minY;
            SpanY = Math.Max(0, endY - minY);
        }

        public static Index Empty(int version, int depth)
            => new(version, depth, Array.Empty<Hive>(), Array.Empty<Hive[]>(), 0, 0, 0, 0);
    }

    private static volatile Index _index;
    private static readonly object _building = new();

    public static void Reset() => _index = null;

    // Lock-free fast lookup. Returns null when inactive (Stretched / shallow depth)
    // or when (tx, ty) lies outside every hive strip.
    private static Hive[] Lookup(int tx, int ty, int depth)
    {
        if (Relief3D.Shape == LandShape.Stretched || depth < 60)
            return null;
        Index idx = _index;
        int ver = Natural3D.Version;
        if (idx == null || idx.Version != ver || idx.Depth != depth)
            idx = Built(depth);
        if ((uint)(tx - idx.MinX) >= (uint)idx.SpanX || (uint)(ty - idx.MinY) >= (uint)idx.SpanY)
            return null;
        return idx.Strips[tx >> StripShift];
    }

    // Every mesh thread asks at once in a new world: one builds, the rest wait for it.
    private static Index Built(int depth)
    {
        lock (_building)
        {
            Index idx = _index;
            return idx != null && idx.Version == Natural3D.Version && idx.Depth == depth ? idx : BuildIndex(depth);
        }
    }

    private static Index BuildIndex(int depth)
    {
        Natural3D.Ensure();
        int ver = Natural3D.Version;
        int w = Main.maxTilesX, h = Main.maxTilesY;
        if (w <= 0 || h <= 0)
            return _index = Index.Empty(ver, depth);

        int yStart = Math.Max(0, (int)Main.worldSurface - 20);
        int yEnd = Math.Min(h, World3D.UnderworldY);
        if (yEnd <= yStart)
            return _index = Index.Empty(ver, depth);

        var visited = new HashSet<long>();
        var built = new List<Hive>();
        for (int x = 0; x < w; x++)
        {
            for (int y = yStart; y < yEnd; y++)
            {
                NaturalTile t = Natural3D.At(x, y);
                if (!t.HasTile || t.TileType != TileID.Hive)
                    continue;
                if (visited.Contains(CellKey(x, y)))
                    continue;
                var cells = FloodHive(x, y, yStart, yEnd, visited, out Rectangle body, out int hiveTiles, out int hiveWalls);
                if (hiveTiles < MinHiveTiles || hiveWalls < MinHiveWalls)
                    continue;
                built.Add(new Builder(body, cells, depth).Build());
            }
        }

        if (built.Count == 0)
            return _index = Index.Empty(ver, depth);

        int stripCount = (w >> StripShift) + 2;
        var buckets = new List<Hive>[stripCount];
        int minX = int.MaxValue, endX = int.MinValue, minY = int.MaxValue, endY = int.MinValue;
        foreach (Hive hv in built)
        {
            if (hv.Box.Left < minX) minX = hv.Box.Left;
            if (hv.Box.Right > endX) endX = hv.Box.Right;
            if (hv.Box.Top < minY) minY = hv.Box.Top;
            if (hv.Box.Bottom > endY) endY = hv.Box.Bottom;
            int s0 = Math.Max(0, hv.Box.Left >> StripShift);
            int s1 = Math.Min(stripCount - 1, (hv.Box.Right - 1) >> StripShift);
            for (int s = s0; s <= s1; s++)
                (buckets[s] ??= new List<Hive>()).Add(hv);
        }

        var strips = new Hive[stripCount][];
        for (int s = 0; s < stripCount; s++)
            if (buckets[s] != null)
                strips[s] = buckets[s].ToArray();

        return _index = new Index(ver, depth, built.ToArray(), strips, minX, endX, minY, endY);
    }

    internal static IReadOnlyList<Hive> AllBuilt()
    {
        if (Relief3D.Shape == LandShape.Stretched || World3D.Depth < 60)
            return Array.Empty<Hive>();
        int depth = World3D.Depth;
        Index idx = _index;
        if (idx == null || idx.Version != Natural3D.Version || idx.Depth != depth)
            idx = Built(depth);
        return idx.All;
    }

    internal static bool IsInsideHive(int tx, int ty)
    {
        Hive[] near = Lookup(tx, ty, World3D.Depth);
        if (near == null) return false;
        for (int k = 0; k < near.Length; k++)
            if (near[k].Box.Contains(tx, ty))
                return true;
        return false;
    }

    internal static bool ColumnHasHoney(int tx, int ty)
    {
        Hive[] near = Lookup(tx, ty, World3D.Depth);
        if (near == null) return false;
        for (int k = 0; k < near.Length; k++)
        {
            Hive h = near[k];
            if (h.Box.Contains(tx, ty) && h.HasHoneyCol[h.Index(tx, ty)])
                return true;
        }
        return false;
    }

    internal static bool OverlapsBox(int x0, int y0, int x1, int y1, int depth)
    {
        if (Relief3D.Shape == LandShape.Stretched || depth < 60)
            return false;
        Index idx = _index;
        if (idx == null || idx.Version != Natural3D.Version || idx.Depth != depth)
            idx = Built(depth);
        if (idx.SpanX == 0 || x1 <= idx.MinX || x0 >= idx.MinX + idx.SpanX
            || y1 <= idx.MinY || y0 >= idx.MinY + idx.SpanY)
            return false;
        int s0 = Math.Max(0, x0 >> StripShift), s1 = Math.Min(idx.Strips.Length - 1, (x1 - 1) >> StripShift);
        for (int s = s0; s <= s1; s++)
            if (idx.Strips[s] is { } list)
                foreach (Hive h in list)
                    if (x1 > h.Box.Left && x0 < h.Box.Right && y1 > h.Box.Top && y0 < h.Box.Bottom)
                        return true;
        return false;
    }

    internal readonly struct ColumnMask(UInt128 hive, UInt128 air, UInt128 rock, ushort rockType, bool multiRock)
    {
        public readonly UInt128 OwnedBits = hive | air | rock;
        public bool Active => OwnedBits != 0 || multiRock;

        // Priority when overlapping hives share a box: shell > air/honey > enclosing rock.
        public bool TryGetVoxel(int tx, int ty, int z, int homeZ, int depth, out bool isSolid, out ushort tileType)
        {
            isSolid = false; tileType = 0;
            if (!Active || z == homeZ || z < 0 || z >= depth)
                return false;
            UInt128 bit = UInt128.One << z;
            if ((OwnedBits & bit) == 0)
                return false;
            if ((hive & bit) != 0) { isSolid = true; tileType = TileID.Hive; return true; }
            if ((air & bit) != 0) return true;
            if (multiRock) return TryGetMultiRock(tx, ty, bit, depth, out isSolid, out tileType);
            isSolid = true; tileType = rockType;
            return true;
        }

        public bool Owns(int z, int homeZ, int depth)
            => Active && z != homeZ && z >= 0 && z < depth && ((OwnedBits & (UInt128.One << z)) != 0);
    }

    private static bool TryGetMultiRock(int tx, int ty, UInt128 bit, int depth, out bool isSolid, out ushort tileType)
    {
        isSolid = false; tileType = 0;
        if (Lookup(tx, ty, depth) is not { } near) return false;
        foreach (Hive h in near)
            if (h.Box.Contains(tx, ty) && (h.RockBits[h.Index(tx, ty)] & bit) != 0)
                (isSolid, tileType) = (true, h.Rock);
        return isSolid;
    }

    internal static ColumnMask GetColumn(int tx, int ty, int depth)
    {
        if (Lookup(tx, ty, depth) is not { } near)
            return default;
        UInt128 hive = 0, air = 0, rock = 0;
        ushort rockType = TileID.Mud;
        bool hasRock = false, multiRock = false;
        foreach (Hive h in near)
        {
            if (!h.Box.Contains(tx, ty)) continue;
            int i = h.Index(tx, ty);
            hive |= h.HiveBits[i];
            air |= h.AirBits[i] | h.HoneyBits[i];
            UInt128 rb = h.RockBits[i];
            if (rb != 0)
            {
                if (hasRock && h.Rock != rockType) multiRock = true;
                hasRock = true; rockType = h.Rock; rock |= rb;
            }
        }
        return new ColumnMask(hive, air, rock, rockType, multiRock);
    }

    internal static bool TryGetVoxel(int tx, int ty, int z, int homeZ, int depth, out bool isSolid, out ushort tileType)
    {
        isSolid = false; tileType = 0;
        return z != homeZ && z >= 0 && z < depth && GetColumn(tx, ty, depth).TryGetVoxel(tx, ty, z, homeZ, depth, out isSolid, out tileType);
    }

    internal static bool Owns(int tx, int ty, int z, int homeZ, int depth)
        => z != homeZ && z >= 0 && z < depth && GetColumn(tx, ty, depth).Owns(z, homeZ, depth);

    internal static bool TryQueryLiquid(int tx, int ty, int z, out bool hasHoney, out int liquidType, out float fill)
    {
        hasHoney = false;
        liquidType = LiquidID.Honey;
        fill = 0f;
        int depth = World3D.Depth;
        if (z < 0 || z >= depth)
            return false;
        Hive[] near = Lookup(tx, ty, depth);
        if (near == null)
            return false;
        if (z == World3D.Home(tx, ty))
            return false;

        UInt128 bit = UInt128.One << z;
        bool owned = false, blockedByHive = false;
        byte bestFill = 0;
        for (int k = 0; k < near.Length; k++)
        {
            Hive h = near[k];
            if (!h.Box.Contains(tx, ty)) continue;
            int i = h.Index(tx, ty);
            if (((h.HiveBits[i] | h.RockBits[i] | h.AirBits[i] | h.HoneyBits[i]) & bit) == 0)
                continue;
            owned = true;
            if ((h.HiveBits[i] & bit) != 0)
                blockedByHive = true;
            else if ((h.HoneyBits[i] & bit) != 0 && (h.RockBits[i] & bit) == 0 && h.HoneyFill[i] > bestFill)
                bestFill = h.HoneyFill[i];
        }
        if (!owned) return false;
        if (!blockedByHive && bestFill > 0)
        {
            hasHoney = true;
            fill = bestFill >= 255 ? 1f : bestFill / 255f;
        }
        return true;
    }

    private static long CellKey(int x, int y) => ((long)x << 20) | (uint)y;
    private static bool IsHiveBody(NaturalTile t) => t.HasTile && (t.TileType is TileID.Hive or TileID.Larva or TileID.HoneyBlock) || t.WallType == WallID.HiveUnsafe;
    private static bool IsHoney(NaturalTile t) => !IsSolid(t) && t.LiquidAmount > 0 && t.LiquidType == LiquidID.Honey;
    private static bool IsOtherLiquid(NaturalTile t) => !IsSolid(t) && t.LiquidAmount > 0 && t.LiquidType != LiquidID.Honey;
    private static bool IsSolid(NaturalTile t)
        => t.HasTile && t.TileType < Main.tileSolid.Length && t.TileType < Main.tileSolidTop.Length
           && Main.tileSolid[t.TileType] && !Main.tileSolidTop[t.TileType];

    private static List<(int X, int Y)> FloodHive(int sx, int sy, int yStart, int yEnd, HashSet<long> visited,
        out Rectangle body, out int hiveTiles, out int hiveWalls)
    {
        int w = Main.maxTilesX, h = Main.maxTilesY;
        var cells = new List<(int X, int Y)>();
        var queue = new Queue<(int X, int Y)>();
        visited.Add(CellKey(sx, sy));
        queue.Enqueue((sx, sy));
        int minX = sx, maxX = sx, minY = sy, maxY = sy;
        hiveTiles = hiveWalls = 0;

        while (queue.Count > 0 && cells.Count < MaxComponentCells)
        {
            var (x, y) = queue.Dequeue();
            NaturalTile t = Natural3D.At(x, y);
            cells.Add((x, y));
            if (x < minX) minX = x; if (x > maxX) maxX = x;
            if (y < minY) minY = y; if (y > maxY) maxY = y;
            if (t.HasTile && t.TileType == TileID.Hive) hiveTiles++;
            if (t.WallType == WallID.HiveUnsafe) hiveWalls++;

            for (int dir = 0; dir < 4; dir++)
            {
                int nx = x + (dir == 0 ? 1 : dir == 1 ? -1 : 0);
                int ny = y + (dir == 2 ? 1 : dir == 3 ? -1 : 0);
                if (nx < 0 || nx >= w || ny < Math.Max(0, yStart - 10) || ny >= Math.Min(h, yEnd + 10))
                    continue;
                long nk = CellKey(nx, ny);
                if (visited.Contains(nk)) continue;
                NaturalTile nt = Natural3D.At(nx, ny);
                if (IsHiveBody(nt) || IsHoney(nt))
                {
                    visited.Add(nk);
                    queue.Enqueue((nx, ny));
                }
            }
        }
        body = new Rectangle(minX, minY, maxX - minX + 1, maxY - minY + 1);
        return cells;
    }

    // ---- Builder ----

    private sealed class Builder
    {
        private readonly List<(int X, int Y)> _cells;
        private readonly Hive _h;
        private readonly int _w, _hh, _depth, _home, _seed;
        private readonly bool[] _body, _isHive, _isHoney, _isChamber, _isLarva, _waterNear, _isPedestal;
        private readonly float[] _dOut, _dLedge, _zOuter, _zInner;

        public Builder(Rectangle body, List<(int X, int Y)> cells, int depth)
        {
            _cells = cells;
            _depth = depth;
            _home = depth / 2;
            int x0 = Math.Max(0, body.Left - PadX), y0 = Math.Max(0, body.Top - PadY);
            int x1 = Math.Min(Main.maxTilesX - 1, body.Right - 1 + PadX), y1 = Math.Min(Main.maxTilesY - 1, body.Bottom - 1 + PadY);
            var box = new Rectangle(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
            _w = box.Width; _hh = box.Height;
            int n = _w * _hh;
            _seed = unchecked(body.Left * 73856093 ^ body.Top * 19349663 ^ Main.worldID * 83492791);

            _h = new Hive
            {
                BodyBox = body, Box = box, Depth = depth, HomeZ = _home, Rock = PickRock(box),
                HiveBits = new UInt128[n], RockBits = new UInt128[n],
                AirBits = new UInt128[n], HoneyBits = new UInt128[n],
                HoneyFill = new byte[n], HasHoneyCol = new bool[n],
            };
            _body = new bool[n]; _isHive = new bool[n]; _isHoney = new bool[n];
            _isChamber = new bool[n]; _isLarva = new bool[n]; _waterNear = new bool[n];
            _isPedestal = new bool[n];
            _dOut = new float[n]; _dLedge = new float[n]; _zOuter = new float[n]; _zInner = new float[n];
        }

        private static ushort PickRock(Rectangle box)
        {
            int mud = 0, stone = 0;
            for (int y = box.Top; y < box.Bottom; y++)
                for (int x = box.Left; x < box.Right; x++)
                {
                    NaturalTile t = Natural3D.At(x, y);
                    if (!t.HasTile) continue;
                    if (t.TileType is TileID.Mud or TileID.JungleGrass) mud++;
                    else if (t.TileType == TileID.Stone) stone++;
                }
            return mud >= stone / 2 ? TileID.Mud : TileID.Stone;
        }

        private static uint Mix(uint h) { h ^= h >> 13; h *= 0x5bd1e995u; return h ^ (h >> 15); }
        private static float Hash(int x, int y, int s) => (Mix(Mix((uint)(x * 7349 + y * 9173 + s * 11717))) & 0xFFFF) / 32767.5f - 1f;
        private static float Noise(float x, float y, int s)
        {
            int ix = (int)MathF.Floor(x), iy = (int)MathF.Floor(y);
            float fx = x - ix, fy = y - iy;
            fx = fx * fx * (3f - 2f * fx); fy = fy * fy * (3f - 2f * fy);
            return MathHelper.Lerp(MathHelper.Lerp(Hash(ix, iy, s), Hash(ix + 1, iy, s), fx),
                MathHelper.Lerp(Hash(ix, iy + 1, s), Hash(ix + 1, iy + 1, s), fx), fy);
        }

        private int Idx(int x, int y) => y * _w + x;

        public Hive Build()
        {
            int x0 = _h.Box.X, y0 = _h.Box.Y;
            foreach (var (x, y) in _cells)
            {
                int lx = x - x0, ly = y - y0;
                if ((uint)lx >= (uint)_w || (uint)ly >= (uint)_hh) continue;
                int i = Idx(lx, ly);
                _body[i] = true;
                NaturalTile t = Natural3D.At(x, y);
                if (t.HasTile && t.TileType == TileID.Hive) _isHive[i] = true;
                else
                {
                    _isChamber[i] = true;
                    if (t.HasTile && t.TileType == TileID.Larva) { _isLarva[i] = true; _h.Larvas.Add((x, y)); }
                    if (IsHoney(t)) _isHoney[i] = true;
                }
            }

            // Protect water/lava pools near the hive so carving never leaves non-honey liquid hanging.
            for (int ly = 0; ly < _hh; ly++)
                for (int lx = 0; lx < _w; lx++)
                {
                    if (!IsOtherLiquid(Natural3D.At(x0 + lx, y0 + ly))) continue;
                    for (int dy = -1; dy <= 3; dy++)
                        for (int dx = -2; dx <= 2; dx++)
                            if ((uint)(lx + dx) < (uint)_w && (uint)(ly + dy) < (uint)_hh)
                                _waterNear[Idx(lx + dx, ly + dy)] = true;
                }

            // Mark larva pedestal blocks so they sculpt into round stumps rather than wall-to-wall bridges.
            int larvaMidX = 0, larvaBotY = -1;
            if (_h.Larvas.Count > 0)
            {
                int sumX = 0;
                foreach (var (lxW, lyW) in _h.Larvas)
                {
                    sumX += lxW;
                    if (lyW > larvaBotY) larvaBotY = lyW;
                }
                larvaMidX = (int)MathF.Round(sumX / (float)_h.Larvas.Count) - x0;
                int pedTop = larvaBotY - y0 + 1;
                for (int py = pedTop; py <= Math.Min(_hh - 1, pedTop + 4); py++)
                    for (int px = Math.Max(0, larvaMidX - 2); px <= Math.Min(_w - 1, larvaMidX + 2); px++)
                        if (_isHive[Idx(px, py)])
                            _isPedestal[Idx(px, py)] = true;
            }

            // Exact 2D distance transform from hive interior to outside.
            ComputeEDT(_body, _dOut);
            float maxDist = 0f;
            for (int i = 0; i < _dOut.Length; i++)
                if (_dOut[i] > maxDist) maxDist = _dOut[i];

            float maxR = Math.Clamp(Math.Min(_depth * 0.5f - 14f, 24f), 10f, 25f);
            float shell = Math.Clamp(MathF.Round(maxDist * 0.24f), 3.5f, 5.5f);

            // Deterministic off-center depth offset while keeping HomeZ comfortably inside the chamber.
            int maxShift = Math.Min(10, Math.Max(0, (int)(maxDist * 0.42f)));
            float pick = (Mix((uint)_seed ^ 0x9E3779B9u) & 0xFFFF) / 32767.5f - 1f;
            if (MathF.Abs(pick) < 0.25f) pick = pick < 0 ? -0.45f : 0.45f;
            int cz = Math.Clamp(_home + (int)MathF.Round(pick * maxShift), (int)maxR + 4, _depth - 1 - (int)maxR - 4);
            int safeRange = Math.Max(2, (int)(Math.Min(maxDist, maxR) - shell - 3));
            _h.CenterZ = cz = Math.Clamp(cz, _home - safeRange, _home + safeRange);

            var rOutSq = new float[_w * _hh];
            var rInSq = new float[_w * _hh];
            for (int ly = 0; ly < _hh; ly++)
                for (int lx = 0; lx < _w; lx++)
                {
                    int i = Idx(lx, ly);
                    if (!_body[i]) continue;
                    float d = Math.Min(_dOut[i], maxR);
                    float rib = 1f;
                    if (d >= 4f)
                    {
                        float n = Noise(lx * 0.14f, ly * 0.14f, _seed + 11);
                        rib = 1f + 0.055f * MathF.Sin((y0 + ly) * 0.62f + n * 1.4f) + 0.04f * n;
                    }
                    float ro = Math.Min(maxR + 1.5f, d * rib);
                    rOutSq[i] = ro * ro;
                    float ri = Math.Max(0f, d - shell);
                    rInSq[i] = ri * ri;
                }
            SphereEnvelope(rOutSq, _zOuter);
            SphereEnvelope(rInSq, _zInner);

            var innerHive = new bool[_w * _hh];
            for (int i = 0; i < innerHive.Length; i++)
                innerHive[i] = _isHive[i] && _dOut[i] >= shell;
            ComputeEDT(innerHive, _dLedge);

            // 1) Outer rounded shell and hollow interior dome.
            for (int ly = 0; ly < _hh; ly++)
                for (int lx = 0; lx < _w; lx++)
                {
                    int i = Idx(lx, ly);
                    float zo = _zOuter[i];
                    if (zo < 0.4f) continue;
                    float front = Math.Max(0.5f, zo + (zo > 3f ? Noise(lx * 0.16f, ly * 0.16f, _seed + 21) * 1.4f : 0f));
                    float back = Math.Max(0.5f, zo + (zo > 3f ? Noise(lx * 0.16f, ly * 0.16f, _seed + 29) * 1.4f : 0f));
                    int zLo = Math.Max(3, (int)MathF.Ceiling(cz - front));
                    int zHi = Math.Min(_depth - 4, (int)MathF.Floor(cz + back));
                    if (_body[i]) { zLo = Math.Min(zLo, _home - 1); zHi = Math.Max(zHi, _home + 1); }
                    if (zHi < zLo) continue;

                    SetRange(_h.HiveBits, i, zLo, zHi);
                    if (_zInner[i] >= 0.8f)
                    {
                        int cLo = Math.Max(zLo + 2, (int)MathF.Ceiling(cz - _zInner[i]));
                        int cHi = Math.Min(zHi - 2, (int)MathF.Floor(cz + _zInner[i]));
                        if (cHi >= cLo)
                        {
                            ClearRange(_h.HiveBits, i, cLo, cHi);
                            SetRange(_h.AirBits, i, cLo, cHi);
                        }
                    }
                    if (_isChamber[i])
                    {
                        for (int dz = -1; dz <= 1; dz += 2)
                        {
                            int z = _home + dz;
                            if (z > zLo && z < zHi && z >= 3 && z <= _depth - 4)
                            {
                                ClearBit(_h.HiveBits, i, z);
                                SetBit(_h.AirBits, i, z);
                            }
                        }
                    }
                }

            // 2) Inner ledges & ceiling cusps (skip pedestals and dam walls handled separately).
            var realDam = FindRealDams();
            for (int ly = 0; ly < _hh; ly++)
                for (int lx = 0; lx < _w; lx++)
                {
                    int i = Idx(lx, ly);
                    if (!innerHive[i] || _isPedestal[i] || realDam[i]) continue;
                    float half = Math.Clamp(1.8f + _dLedge[i] * 2.1f + Noise(lx * 0.25f, ly * 0.25f, _seed + 41) * 0.9f, 1.8f, 8.5f);
                    int lLo = Math.Max(3, (int)MathF.Ceiling(_home - half));
                    int lHi = Math.Min(_depth - 4, (int)MathF.Floor(_home + half));
                    for (int z = lLo; z <= lHi; z++)
                    {
                        if (z == _home) continue;
                        UInt128 bit = UInt128.One << z;
                        if ((_h.AirBits[i] & bit) != 0 || Math.Abs(z - _home) == 1)
                        {
                            _h.HiveBits[i] |= bit;
                            _h.AirBits[i] &= ~bit;
                        }
                    }
                }

            // 3) Curved, uneven watertight dams between honey pools of different heights.
            BuildCurvedDams(realDam);

            // 4) Round tapered stump under the larva + clear viewing headspace.
            BuildLarvaStump(larvaMidX, larvaBotY - y0);

            // 5) Honey pools strictly inside their chamber basins, curved cleanly up to the dams.
            int minPoolLevelY = BuildHoneyPools();

            // 6) Rounded walkable archway through the thinnest side wall above the honey.
            CarveEntrance(minPoolLevelY);

            // 7) Hanging jungle cavern pocket + enclosing mud/rock + rounded mound meeting HomeZ floor fins.
            BuildSurroundingCavern();

            // Final support pass guarantees zero floating honey anywhere off HomeZ.
            EnforceHoneySupport();
            for (int i = 0; i < _h.HoneyBits.Length; i++)
                _h.HasHoneyCol[i] = _h.HoneyBits[i] != 0;
            return _h;
        }

        // Only vertical hive walls separating honey from lower/different-level honey or open air are dams.
        private bool[] FindRealDams()
        {
            var dam = new bool[_w * _hh];
            for (int ly = 0; ly < _hh; ly++)
                for (int lx = 0; lx < _w; lx++)
                {
                    int i = Idx(lx, ly);
                    if (!_isHive[i] || _isPedestal[i] || _dOut[i] < 3f) continue;
                    bool honeyLeft = lx > 0 && (_isHoney[Idx(lx - 1, ly)] || (lx > 1 && _isHoney[Idx(lx - 2, ly)]));
                    bool honeyRight = lx + 1 < _w && (_isHoney[Idx(lx + 1, ly)] || (lx + 2 < _w && _isHoney[Idx(lx + 2, ly)]));
                    bool honeyBelow = ly + 1 < _hh && _isHoney[Idx(lx, ly + 1)];
                    bool honeySide = honeyLeft || honeyRight;
                    if (!honeySide && !honeyBelow) continue;
                    // Pedestal-like horizontal bars sitting directly over honey aren't full dams unless they touch rock below.
                    bool supportedDown = false;
                    for (int dy = 1; dy <= 3 && ly + dy < _hh; dy++)
                        if (_isHive[Idx(lx, ly + dy)]) supportedDown = true;
                    if (honeySide && supportedDown)
                        dam[i] = true;
                }
            return dam;
        }

        private void BuildCurvedDams(bool[] realDam)
        {
            int cz = _h.CenterZ;
            // For each dam cell, curve its X smoothly along Z (zero offset at HomeZ) and raise its lip near the walls.
            for (int ly = 0; ly < _hh; ly++)
                for (int lx = 0; lx < _w; lx++)
                {
                    int i = Idx(lx, ly);
                    if (!realDam[i]) continue;
                    bool isDamTop = ly == 0 || !_isHive[Idx(lx, ly - 1)];
                    for (int z = 3; z < _depth - 3; z++)
                    {
                        if (z == _home) continue;
                        float dzHome = z - _home;
                        float anchor = Math.Clamp(MathF.Abs(dzHome) / 5f, 0f, 1f);
                        int curve = (int)MathF.Round(MathF.Sin((z - cz) * 0.17f) * 2.2f * anchor);
                        int tx = lx + curve;
                        if ((uint)tx >= (uint)_w) continue;
                        int ti = Idx(tx, ly);
                        UInt128 bit = UInt128.One << z;
                        // Only thicken/build inside the hive chamber so we never punch out of the outer shell.
                        if (((_h.AirBits[ti] | _h.HiveBits[ti]) & bit) == 0 && Math.Abs(dzHome) > 1)
                            continue;
                        // Also seal the straight connector right beside HomeZ so water never sneaks behind the curve.
                        if (Math.Abs(dzHome) <= 2 && ((_h.AirBits[i] | _h.HiveBits[i]) & bit) != 0)
                        {
                            _h.HiveBits[i] |= bit;
                            _h.AirBits[i] &= ~bit;
                        }
                        _h.HiveBits[ti] |= bit;
                        _h.AirBits[ti] &= ~bit;

                        // Uneven rim: rise +1..+2 blocks near the outer chamber walls, dip lower in the middle.
                        if (isDamTop && ly > 0)
                        {
                            float edge = Math.Clamp((MathF.Abs(z - cz) - 5f) / 9f, 0f, 1f);
                            int lift = (int)MathF.Round(edge * 1.8f + MathF.Max(0f, Noise(tx * 0.35f, z * 0.35f, _seed + 61)) * 0.9f);
                            for (int up = 1; up <= lift && ly - up >= 0; up++)
                            {
                                int ui = Idx(tx, ly - up);
                                if ((_h.AirBits[ui] & bit) != 0)
                                {
                                    _h.HiveBits[ui] |= bit;
                                    _h.AirBits[ui] &= ~bit;
                                }
                            }
                        }
                    }
                }
        }

        private void BuildLarvaStump(int larvaMidX, int larvaBotY)
        {
            if (_h.Larvas.Count == 0) return;
            int x0 = _h.Box.X, y0 = _h.Box.Y;
            // Tapered round stump under the larva: slightly narrower at the top (fits 3-wide larva),
            // flaring gently downward until it rests on solid hive floor or chamber bottom.
            int pedTop = larvaBotY + 1;
            int pedMax = Math.Min(_hh - 2, pedTop + 5);
            for (int ly = pedTop; ly <= pedMax; ly++)
            {
                float t = (ly - pedTop) / Math.Max(1f, pedMax - pedTop);
                float rx = 2.0f + t * 1.2f;
                float rz = 2.4f + t * 1.6f;
                for (int lx = Math.Max(0, larvaMidX - 4); lx <= Math.Min(_w - 1, larvaMidX + 4); lx++)
                {
                    float dx = (lx - larvaMidX) / rx;
                    if (MathF.Abs(dx) > 1.15f) continue;
                    int i = Idx(lx, ly);
                    if (ly == pedTop && !_isHive[i]) continue;
                    for (int z = Math.Max(3, _home - 5); z <= Math.Min(_depth - 4, _home + 5); z++)
                    {
                        if (z == _home) continue;
                        float dz = (z - _home) / rz;
                        float wob = Noise(lx * 0.45f, ly * 0.45f + z * 0.3f, _seed + 37) * 0.18f;
                        if (dx * dx + dz * dz <= 1.0f + wob)
                        {
                            UInt128 bit = UInt128.One << z;
                            if (((_h.AirBits[i] | _h.HiveBits[i]) & bit) != 0 || Math.Abs(z - _home) == 1)
                            {
                                _h.HiveBits[i] |= bit;
                                _h.AirBits[i] &= ~bit;
                            }
                        }
                    }
                }
            }
            // Clear rounded viewing headroom around and above each larva tile.
            foreach (var (lxW, lyW) in _h.Larvas)
            {
                int lx = lxW - x0, ly = lyW - y0;
                for (int dy = -4; dy <= 0; dy++)
                    for (int dx = -3; dx <= 3; dx++)
                    {
                        int px = lx + dx, py = ly + dy;
                        if ((uint)px >= (uint)_w || (uint)py >= (uint)_hh) continue;
                        int pi = Idx(px, py);
                        if (_dOut[pi] < 3f) continue;
                        float dist2 = (dx * dx) / 9f + ((dy + 1.5f) * (dy + 1.5f)) / 9f;
                        if (dist2 > 1.0f) continue;
                        float half = 4.5f * MathF.Sqrt(Math.Max(0f, 1f - dist2));
                        for (int z = Math.Max(3, (int)MathF.Ceiling(_home - half)); z <= Math.Min(_depth - 4, (int)MathF.Floor(_home + half)); z++)
                        {
                            if (z == _home) continue;
                            ClearBit(_h.HiveBits, pi, z);
                            SetBit(_h.AirBits, pi, z);
                        }
                    }
            }
        }

        private int BuildHoneyPools()
        {
            int x0 = _h.Box.X, y0 = _h.Box.Y;
            var seen = new bool[_w * _hh];
            int minRealPoolY = int.MaxValue;

            for (int ly = 0; ly < _hh; ly++)
                for (int lx = 0; lx < _w; lx++)
                {
                    int start = Idx(lx, ly);
                    if (seen[start] || !_isHoney[start]) continue;

                    var pool = new List<(int X, int Y)>();
                    var q = new Queue<(int X, int Y)>();
                    seen[start] = true;
                    q.Enqueue((lx, ly));
                    int topY = ly, botY = ly;
                    bool openAbove = false;
                    byte topAmt = 0;
                    while (q.Count > 0)
                    {
                        var (cx, cy) = q.Dequeue();
                        pool.Add((cx, cy));
                        if (cy < topY) topY = cy;
                        if (cy > botY) botY = cy;
                        NaturalTile ct = Natural3D.At(x0 + cx, y0 + cy);
                        if (cy == topY && ct.LiquidAmount > topAmt) topAmt = ct.LiquidAmount;
                        if (cy > 0 && !_isHive[Idx(cx, cy - 1)] && !_isHoney[Idx(cx, cy - 1)] && _body[Idx(cx, cy - 1)])
                            openAbove = true;
                        for (int dir = 0; dir < 4; dir++)
                        {
                            int nx = cx + (dir == 0 ? 1 : dir == 1 ? -1 : 0);
                            int ny = cy + (dir == 2 ? 1 : dir == 3 ? -1 : 0);
                            if ((uint)nx < (uint)_w && (uint)ny < (uint)_hh && !seen[Idx(nx, ny)] && _isHoney[Idx(nx, ny)])
                            {
                                seen[Idx(nx, ny)] = true;
                                q.Enqueue((nx, ny));
                            }
                        }
                    }

                    // Tiny enclosed wall pockets stay solid hive off HomeZ.
                    if (pool.Count < 8 && !openAbove) continue;
                    if (topAmt == 0) topAmt = 200;
                    if (y0 + topY < minRealPoolY) minRealPoolY = y0 + topY;

                    int maxFillY = Math.Min(_hh - 2, botY + 2);
                    var pool2D = new bool[_w * _hh];
                    foreach (var (px, py) in pool) pool2D[Idx(px, py)] = true;
                    var visited3 = new HashSet<long>();
                    var q3 = new Queue<(int X, int Y, int Z)>();
                    void Seed(int sx, int sy, int sz)
                    {
                        if (sz == _home || sz < 1 || sz >= _depth - 1 || (uint)sx >= (uint)_w || sy < topY || sy > maxFillY) return;
                        int si = Idx(sx, sy);
                        // Stay within this pool's 2D column basin (plus hive/larva edges) so curved dams keep pools separate.
                        if (!pool2D[si] && !_isHive[si] && !_isLarva[si]) return;
                        UInt128 bit = UInt128.One << sz;
                        if ((_h.AirBits[si] & bit) == 0 || (_h.HiveBits[si] & bit) != 0) return;
                        long k = ((long)si << 8) | (uint)sz;
                        if (visited3.Add(k)) q3.Enqueue((sx, sy, sz));
                    }

                    foreach (var (px, py) in pool) { Seed(px, py, _home - 1); Seed(px, py, _home + 1); }
                    foreach (var (px, py) in pool) Seed(px, py, _h.CenterZ);

                    while (q3.Count > 0)
                    {
                        var (cx, cy, cz) = q3.Dequeue();
                        int ci = Idx(cx, cy);
                        SetBit(_h.HoneyBits, ci, cz);
                        byte f = cy == topY ? topAmt : (byte)255;
                        if (f > _h.HoneyFill[ci]) _h.HoneyFill[ci] = f;
                        Seed(cx + 1, cy, cz); Seed(cx - 1, cy, cz);
                        Seed(cx, cy, cz + 1); Seed(cx, cy, cz - 1);
                        Seed(cx, cy + 1, cz);
                    }
                }
            return minRealPoolY;
        }

        private void CarveEntrance(int minPoolLevelY)
        {
            int x0 = _h.Box.X, y0 = _h.Box.Y;
            int bodyTop = _h.BodyBox.Top - y0, bodyBot = _h.BodyBox.Bottom - 1 - y0;
            int bodyLeft = _h.BodyBox.Left - x0, bodyRight = _h.BodyBox.Right - 1 - x0;
            int attachOffset = (int)(_h.BodyBox.Height * 0.28f) + 3;
            int yMin = bodyTop + Math.Max(5, attachOffset);
            int yMax = Math.Min(bodyBot - 6, minPoolLevelY == int.MaxValue ? bodyBot - 6 : minPoolLevelY - y0 - 4);
            if (yMax < yMin)
            {
                yMin = Math.Max(bodyTop + 4, bodyTop + (int)(_h.BodyBox.Height * 0.25f));
                yMax = Math.Min(bodyBot - 4, minPoolLevelY == int.MaxValue ? bodyBot - 4 : minPoolLevelY - y0 - 2);
            }
            if (yMax < yMin) { yMin = Math.Max(bodyTop + 3, (bodyTop + bodyBot) / 2 - 2); yMax = Math.Min(bodyBot - 3, yMin + 4); }
            int midY = (yMin + yMax) / 2;

            int bestSide = 1, bestX = -1, bestY = midY, bestThickness = int.MaxValue;
            foreach (int ty in new[] { midY, Math.Max(yMin, midY - 3), Math.Min(yMax, midY + 3), yMin, yMax })
                foreach (int side in new[] { -1, 1 })
                {
                    int startX = side < 0 ? bodyLeft : bodyRight, endX = (bodyLeft + bodyRight) / 2;
                    int wallStart = -1, wallLen = 0;
                    for (int x = startX; x != endX; x -= side)
                    {
                        if ((uint)x >= (uint)_w) break;
                        int i = Idx(x, ty);
                        if (_isHive[i]) { if (wallStart < 0) wallStart = x; wallLen++; }
                        else if (wallStart >= 0 && _isChamber[i] && _zInner[i] >= 2.5f)
                        {
                            if (!_waterNear[i] && wallLen < bestThickness)
                            { bestThickness = wallLen; bestSide = side; bestX = wallStart; bestY = ty; }
                            break;
                        }
                    }
                }
            if (bestX < 0) { bestSide = 1; bestX = bodyRight; bestY = midY; bestThickness = 12; }

            int entryZ = Math.Clamp(_h.CenterZ + (_h.CenterZ >= _home ? -4 : 4), Math.Max(8, _home - 12), Math.Min(_depth - 9, _home + 12));
            if (Math.Abs(entryZ - _home) < 4) entryZ = _home + (_h.CenterZ >= _home ? 5 : -5);
            _h.EntryX = x0 + bestX; _h.EntryY = y0 + bestY; _h.EntryZ = entryZ; _h.EntrySide = bestSide;

            int sx = bestX + bestSide * 6, ex = bestX - bestSide * (bestThickness + 6);
            int step = sx <= ex ? 1 : -1;
            const float radY = 3.2f, radZ = 3.8f;
            for (int x = sx; ; x += step)
            {
                if ((uint)x < (uint)_w)
                {
                    float t = Math.Abs(x - sx) / Math.Max(1f, Math.Abs(ex - sx));
                    float cz = entryZ + MathF.Sin(t * MathF.PI * 1.5f) * 1.2f;
                    float cy = bestY + MathF.Sin(t * MathF.PI) * 0.7f;
                    for (int dy = -4; dy <= 4; dy++)
                    {
                        int y = (int)MathF.Round(cy + dy);
                        if ((uint)y >= (uint)_hh || _waterNear[Idx(x, y)]) continue;
                        int i = Idx(x, y);
                        for (int dz = -4; dz <= 4; dz++)
                        {
                            int z = (int)MathF.Round(cz + dz);
                            if (z == _home || z < 4 || z >= _depth - 4 || (dy * dy) / (radY * radY) + (dz * dz) / (radZ * radZ) > 1f) continue;
                            UInt128 bit = UInt128.One << z;
                            if ((_h.HoneyBits[i] & bit) != 0) continue;
                            _h.HiveBits[i] &= ~bit;
                            _h.RockBits[i] &= ~bit;
                            _h.AirBits[i] |= bit;
                        }
                    }
                }
                if (x == ex) break;
            }
            // Small vestibule right outside the mouth so it always opens cleanly into the jungle cavern.
            int mx = bestX + bestSide * 4;
            for (int dx = -2; dx <= 4; dx++)
                for (int dy = -5; dy <= 4; dy++)
                    for (int dz = -6; dz <= 6; dz++)
                    {
                        int x = mx + dx * bestSide, y = bestY + dy, z = entryZ + dz;
                        if ((uint)x >= (uint)_w || (uint)y >= (uint)_hh || z == _home || z < 5 || z >= _depth - 5) continue;
                        if ((dx * dx) / 16f + (dy * dy) / 25f + (dz * dz) / 36f > 1f) continue;
                        int i = Idx(x, y);
                        if (_waterNear[i]) continue;
                        UInt128 bit = UInt128.One << z;
                        if ((_h.HiveBits[i] & bit) != 0 || (_h.HoneyBits[i] & bit) != 0) continue;
                        _h.RockBits[i] &= ~bit;
                        _h.AirBits[i] |= bit;
                    }
        }

        private void BuildSurroundingCavern()
        {
            int x0 = _h.Box.X, y0 = _h.Box.Y;
            int bodyTop = _h.BodyBox.Top - y0, bodyBot = _h.BodyBox.Bottom - 1 - y0;
            int baseAttachY = bodyTop + (int)(_h.BodyBox.Height * 0.22f);
            int cz = _h.CenterZ;

            var caveRad = new float[_w * _hh];
            for (int ly = 0; ly < _hh; ly++)
                for (int lx = 0; lx < _w; lx++)
                {
                    int i = Idx(lx, ly);
                    if (_zOuter[i] < 0.4f) continue;
                    float r = _zOuter[i] + 6.5f + Noise(lx * 0.14f, ly * 0.14f, _seed + 53) * 4.5f;
                    caveRad[i] = r * r;
                }
            var caveEnv = new float[_w * _hh];
            SphereEnvelope(caveRad, caveEnv);

            for (int ly = 0; ly < _hh; ly++)
                for (int lx = 0; lx < _w; lx++)
                {
                    int i = Idx(lx, ly);
                    bool keepWater = _waterNear[i];
                    int attachHere = baseAttachY + (int)MathF.Round(Noise(lx * 0.13f, 0.5f, _seed + 71) * 5f);
                    float fade = Math.Clamp((ly - attachHere) / 9f, 0f, 1f);
                    fade = fade * fade * (3f - 2f * fade);

                    float caveHalf = caveEnv[i] * fade;
                    int cLo = Math.Max(5, (int)MathF.Ceiling(cz - Math.Max(0f, caveHalf + Noise(lx * 0.15f, ly * 0.13f, _seed + 79) * 3.5f)));
                    int cHi = Math.Min(_depth - 6, (int)MathF.Floor(cz + Math.Max(0f, caveHalf + Noise(lx * 0.15f, ly * 0.13f, _seed + 83) * 3.5f)));
                    bool nearEdge = Math.Min(lx, _w - 1 - lx) < 2 || Math.Min(ly, _hh - 1 - ly) < 2;

                    // Round mound/root skirt meeting any solid HomeZ floor fin below the hive belly.
                    bool solidHome = ly >= bodyBot - 2 && IsSolid(Natural3D.At(x0 + lx, y0 + ly));
                    int skirtSpan = 0;
                    if (solidHome && !keepWater && _zOuter[i] < 0.4f)
                    {
                        int depthInFloor = 0;
                        for (int dy = 1; dy <= 5 && ly - dy >= 0; dy++)
                            if (IsSolid(Natural3D.At(x0 + lx, y0 + ly - dy))) depthInFloor++;
                        float n = Math.Max(0f, Noise(lx * 0.25f, ly * 0.25f, _seed + 91));
                        skirtSpan = Math.Clamp(1 + depthInFloor + (int)MathF.Round(n * 1.5f), 2, 5);
                    }

                    for (int z = 0; z < _depth; z++)
                    {
                        if (z == _home) continue;
                        UInt128 bit = UInt128.One << z;
                        if (((_h.HiveBits[i] | _h.HoneyBits[i] | _h.AirBits[i]) & bit) != 0)
                            continue;
                        if (skirtSpan > 0 && Math.Abs(z - _home) <= skirtSpan)
                        {
                            _h.RockBits[i] |= bit;
                            continue;
                        }
                        bool inCave = ly >= attachHere && !keepWater && caveHalf >= 1.5f && z >= cLo && z <= cHi;
                        if (Math.Abs(z - _home) <= 1 && !keepWater && !inCave)
                            continue;
                        if (inCave)
                        {
                            _h.AirBits[i] |= bit;
                            continue;
                        }
                        if (!nearEdge || keepWater || z < 6 || z > _depth - 7 || Math.Abs(z - _home) > 10)
                            _h.RockBits[i] |= bit;
                    }
                }
        }

        private void EnforceHoneySupport()
        {
            int x0 = _h.Box.X, y0 = _h.Box.Y;
            bool Supported(int lx, int ly, int z)
            {
                if (z < 0 || z >= _depth) return true;
                int tx = x0 + lx, ty = y0 + ly;
                if (tx < 0 || tx >= Main.maxTilesX || ty < 0 || ty >= Main.maxTilesY) return true;
                if (z == _home) { NaturalTile t = Natural3D.At(tx, ty); return IsSolid(t) || IsHoney(t); }
                if ((uint)lx >= (uint)_w || (uint)ly >= (uint)_hh) return IsSolid(Natural3D.At(tx, ty));
                int i = Idx(lx, ly);
                return ((_h.HiveBits[i] | _h.RockBits[i] | _h.HoneyBits[i]) & (UInt128.One << z)) != 0;
            }

            bool changed = true;
            while (changed)
            {
                changed = false;
                for (int ly = 0; ly < _hh; ly++)
                    for (int lx = 0; lx < _w; lx++)
                    {
                        int i = Idx(lx, ly);
                        UInt128 honey = _h.HoneyBits[i];
                        if (honey == 0) continue;
                        for (int z = 0; z < _depth; z++)
                        {
                            if (z == _home) continue;
                            UInt128 bit = UInt128.One << z;
                            if ((honey & bit) == 0) continue;
                            if (!Supported(lx, ly + 1, z) || !Supported(lx - 1, ly, z) || !Supported(lx + 1, ly, z)
                                || !Supported(lx, ly, z - 1) || !Supported(lx, ly, z + 1))
                            {
                                _h.HoneyBits[i] &= ~bit;
                                honey &= ~bit;
                                changed = true;
                            }
                        }
                    }
            }
        }

        // Exact 2D Euclidean distance transform (Felzenszwalb & Huttenlocher).
        private void ComputeEDT(bool[] mask, float[] outDist)
        {
            const float Inf = 1e20f;
            int maxDim = Math.Max(_w, _hh);
            var f = new float[_w * _hh];
            var d = new float[maxDim]; var v = new int[maxDim]; var z = new float[maxDim + 1]; var src = new float[maxDim];
            for (int i = 0; i < f.Length; i++) f[i] = mask[i] ? Inf : 0f;
            for (int x = 0; x < _w; x++)
            {
                for (int y = 0; y < _hh; y++) src[y] = f[Idx(x, y)];
                Edt1D(src, _hh, d, v, z);
                for (int y = 0; y < _hh; y++) f[Idx(x, y)] = d[y];
            }
            for (int y = 0; y < _hh; y++)
            {
                for (int x = 0; x < _w; x++) src[x] = f[Idx(x, y)];
                Edt1D(src, _w, d, v, z);
                for (int x = 0; x < _w; x++) outDist[Idx(x, y)] = MathF.Sqrt(Math.Max(0f, d[x]));
            }
        }

        // Separable upper envelope of spheres: sqrt(max(rSq - dx^2 - dy^2)).
        private void SphereEnvelope(float[] rSq, float[] outHalf)
        {
            int maxDim = Math.Max(_w, _hh);
            var tmp = new float[_w * _hh];
            var d = new float[maxDim]; var v = new int[maxDim]; var z = new float[maxDim + 1]; var src = new float[maxDim];
            for (int x = 0; x < _w; x++)
            {
                for (int y = 0; y < _hh; y++) { float val = rSq[Idx(x, y)]; src[y] = val > 0f ? -val : 1e20f; }
                Edt1D(src, _hh, d, v, z);
                for (int y = 0; y < _hh; y++) tmp[Idx(x, y)] = d[y];
            }
            for (int y = 0; y < _hh; y++)
            {
                for (int x = 0; x < _w; x++) src[x] = tmp[Idx(x, y)];
                Edt1D(src, _w, d, v, z);
                for (int x = 0; x < _w; x++) { float m = -d[x]; outHalf[Idx(x, y)] = m > 0f ? MathF.Sqrt(m) : 0f; }
            }
        }

        private static void Edt1D(float[] f, int n, float[] d, int[] v, float[] z)
        {
            int k = 0; v[0] = 0; z[0] = -1e20f; z[1] = 1e20f;
            for (int q = 1; q < n; q++)
            {
                float s;
                while ((s = ((f[q] + q * q) - (f[v[k]] + v[k] * v[k])) / (2f * (q - v[k]))) <= z[k] && k > 0) k--;
                k++; v[k] = q; z[k] = s; z[k + 1] = 1e20f;
            }
            k = 0;
            for (int q = 0; q < n; q++) { while (z[k + 1] < q) k++; float dx = q - v[k]; d[q] = dx * dx + f[v[k]]; }
        }

        private static void SetBit(UInt128[] a, int i, int z) => a[i] |= UInt128.One << z;
        private static void ClearBit(UInt128[] a, int i, int z) => a[i] &= ~(UInt128.One << z);
        private static void SetRange(UInt128[] a, int i, int z0, int z1) { if (z1 >= z0) a[i] |= ((UInt128.One << (z1 - z0 + 1)) - 1) << z0; }
        private static void ClearRange(UInt128[] a, int i, int z0, int z1) { if (z1 >= z0) a[i] &= ~(((UInt128.One << (z1 - z0 + 1)) - 1) << z0); }
    }
}
