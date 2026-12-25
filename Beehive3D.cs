using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace Terrarium3D;

// Underground jungle beehives in 3D: rounded, closed hanging bodies with a thick
// hive shell, inner ledges and pedestals, honey pooled in supported basins at the
// bottom, a rounded entrance archway, and a jungle cavern + enclosing mud/rock
// around them. Built once per hive from frozen Natural3D tiles so live edits
// never reshape off-Home layers, and HomeZ itself is never overridden.
internal static class Beehive3D
{
    private const int Strip = 32;
    private const int PadX = 14;
    private const int PadY = 12;
    private const int MinHiveTiles = 60;
    private const int MinHiveWalls = 30;
    private const int MaxComponentCells = 25000;

    internal sealed class Hive
    {
        public Rectangle BodyBox;       // tight bounds of the 2D hive tiles/walls
        public Rectangle Box;           // BodyBox + padding, clamped to world
        public int Depth, HomeZ, CenterZ;
        public int EntryX, EntryY, EntryZ;
        public List<(int X, int Y)> Larvas = new();
        public ushort Rock;             // host rock around this hive (usually Mud)
        public UInt128[] HiveBits;      // TileID.Hive
        public UInt128[] RockBits;      // enclosing rock / mud
        public UInt128[] AirBits;       // explicitly carved air (chamber, entrance, cave pocket)
        public UInt128[] HoneyBits;     // LiquidID.Honey inside supported chamber basins
        public byte[] HoneyFill;        // per (y, x) fill amount 1..255 for HoneyBits
        public bool[] HasHoneyCol;      // per (y, x): any HoneyBits bit set

        internal int Index(int tx, int ty) => (ty - Box.Y) * Box.Width + (tx - Box.X);
    }

    internal sealed record Found(Rectangle BodyBox, List<(int X, int Y)> Cells)
    {
        public Hive Built;
    }

    private static int _version = -1, _depth = -1;
    private static List<Found> _found;
    private static int _foundVersion = -1;
    private static readonly Dictionary<int, Hive[]> Near = new();

    public static void Reset()
    {
        _version = -1;
        _depth = -1;
        _found = null;
        _foundVersion = -1;
        Near.Clear();
    }

    internal static List<Found> AllFound()
    {
        Natural3D.Ensure();
        if (_found != null && _foundVersion == Natural3D.Version)
            return _found;
        _found = new();
        _foundVersion = Natural3D.Version;
        int w = Main.maxTilesX, h = Main.maxTilesY;
        if (w <= 0 || h <= 0)
            return _found;
        int yStart = Math.Max(0, (int)Main.worldSurface - 20);
        int yEnd = Math.Min(h, World3D.UnderworldY);
        if (yEnd <= yStart)
            return _found;

        var visited = new HashSet<long>();
        for (int x = 0; x < w; x++)
        {
            for (int y = yStart; y < yEnd; y++)
            {
                NaturalTile t = Natural3D.At(x, y);
                if (!t.HasTile || t.TileType != TileID.Hive)
                    continue;
                long key = Key(x, y);
                if (visited.Contains(key))
                    continue;
                var found = FloodHive(x, y, yStart, yEnd, visited);
                if (found != null)
                    _found.Add(found);
            }
        }
        return _found;
    }

    private static long Key(int x, int y) => ((long)x << 20) | (uint)y;

    private static bool IsHiveBodyTile(NaturalTile t)
        => t.HasTile && (t.TileType is TileID.Hive or TileID.Larva or TileID.HoneyBlock)
           || t.WallType == WallID.HiveUnsafe;

    private static bool IsHoneyLiquid(NaturalTile t)
        => !IsSolidTile(t) && t.LiquidAmount > 0 && t.LiquidType == LiquidID.Honey;

    private static bool IsNonHoneyLiquid(NaturalTile t)
        => !IsSolidTile(t) && t.LiquidAmount > 0 && t.LiquidType != LiquidID.Honey;

    private static bool IsSolidTile(NaturalTile t)
        => t.HasTile && t.TileType < Main.tileSolid.Length && t.TileType < Main.tileSolidTop.Length
           && Main.tileSolid[t.TileType] && !Main.tileSolidTop[t.TileType];

    private static Found FloodHive(int sx, int sy, int yStart, int yEnd, HashSet<long> visited)
    {
        int w = Main.maxTilesX, h = Main.maxTilesY;
        var cells = new List<(int X, int Y)>();
        var queue = new Queue<(int X, int Y)>();
        long sk = Key(sx, sy);
        visited.Add(sk);
        queue.Enqueue((sx, sy));
        int minX = sx, maxX = sx, minY = sy, maxY = sy;
        int hiveTiles = 0, hiveWalls = 0;

        while (queue.Count > 0 && cells.Count < MaxComponentCells)
        {
            var (x, y) = queue.Dequeue();
            NaturalTile t = Natural3D.At(x, y);
            cells.Add((x, y));
            if (x < minX) minX = x;
            if (x > maxX) maxX = x;
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;
            if (t.HasTile && t.TileType == TileID.Hive) hiveTiles++;
            if (t.WallType == WallID.HiveUnsafe) hiveWalls++;

            for (int dir = 0; dir < 4; dir++)
            {
                int nx = x + (dir == 0 ? 1 : dir == 1 ? -1 : 0);
                int ny = y + (dir == 2 ? 1 : dir == 3 ? -1 : 0);
                if (nx < 0 || nx >= w || ny < Math.Max(0, yStart - 10) || ny >= Math.Min(h, yEnd + 10))
                    continue;
                long nk = Key(nx, ny);
                if (visited.Contains(nk))
                    continue;
                NaturalTile nt = Natural3D.At(nx, ny);
                if (IsHiveBodyTile(nt) || IsHoneyLiquid(nt))
                {
                    visited.Add(nk);
                    queue.Enqueue((nx, ny));
                }
            }
        }
        if (hiveTiles < MinHiveTiles || hiveWalls < MinHiveWalls)
            return null;
        return new Found(new Rectangle(minX, minY, maxX - minX + 1, maxY - minY + 1), cells);
    }

    internal static IReadOnlyList<Hive> AllBuilt()
    {
        EnsureCache();
        var list = new List<Hive>();
        foreach (Found f in AllFound())
            list.Add(f.Built ??= new Builder(f, _depth).Build());
        return list;
    }

    private static void EnsureCache()
    {
        Natural3D.Ensure();
        int depth = World3D.Depth;
        if (Natural3D.Version != _version || depth != _depth)
        {
            _version = Natural3D.Version;
            _depth = depth;
            Near.Clear();
            foreach (Found f in AllFound())
                f.Built = null;
        }
    }

    private static Hive[] Around(int tx)
    {
        EnsureCache();
        if (_depth < 60)
            return Array.Empty<Hive>();
        int strip = tx / Strip;
        return Near.TryGetValue(strip, out var near) ? near : Gather(strip);
    }

    private static Hive[] Gather(int strip)
    {
        int s0 = strip * Strip, s1 = s0 + Strip;
        var list = new List<Hive>();
        foreach (Found f in AllFound())
        {
            int bx0 = f.BodyBox.Left - PadX, bx1 = f.BodyBox.Right + PadX;
            if (bx0 >= s1 || bx1 <= s0)
                continue;
            Hive built = f.Built ??= new Builder(f, _depth).Build();
            if (built.Box.Left < s1 && built.Box.Right > s0)
                list.Add(built);
        }
        var arr = list.Count == 0 ? Array.Empty<Hive>() : list.ToArray();
        Near[strip] = arr;
        return arr;
    }

    internal static bool IsInsideHive(int tx, int ty)
    {
        if (tx < 0 || tx >= Main.maxTilesX || ty < 0 || ty >= Main.maxTilesY)
            return false;
        foreach (Hive h in Around(tx))
            if (h.Box.Contains(tx, ty))
                return true;
        return false;
    }

    internal static bool ColumnHasHoney(int tx, int ty)
    {
        if (tx < 0 || tx >= Main.maxTilesX || ty < 0 || ty >= Main.maxTilesY)
            return false;
        foreach (Hive h in Around(tx))
            if (h.Box.Contains(tx, ty) && h.HasHoneyCol[h.Index(tx, ty)])
                return true;
        return false;
    }

    // Priority across overlapping hive boxes:
    // 1. Hive shell (solid Hive)
    // 2. Honey / carved chamber or cavern air
    // 3. Enclosing rock padding (only if no other hive claimed shell/air/honey)
    internal static bool TryGetVoxel(int tx, int ty, int z, int homeZ, out bool isSolid, out ushort tileType)
    {
        isSolid = false;
        tileType = 0;
        if (z == homeZ || z < 0 || tx < 0 || tx >= Main.maxTilesX || ty < 0 || ty >= Main.maxTilesY)
            return false;
        Hive[] near = Around(tx);
        if (near.Length == 0 || z >= _depth)
            return false;
        UInt128 bit = UInt128.One << z;
        bool anyAir = false, anyRock = false;
        ushort rockType = TileID.Mud;
        for (int k = 0; k < near.Length; k++)
        {
            Hive h = near[k];
            if (!h.Box.Contains(tx, ty))
                continue;
            int idx = h.Index(tx, ty);
            if ((h.HiveBits[idx] & bit) != 0)
            {
                isSolid = true;
                tileType = TileID.Hive;
                return true;
            }
            if (((h.AirBits[idx] | h.HoneyBits[idx]) & bit) != 0)
                anyAir = true;
            else if ((h.RockBits[idx] & bit) != 0)
            {
                anyRock = true;
                rockType = h.Rock;
            }
        }
        if (anyAir)
        {
            isSolid = false;
            tileType = 0;
            return true;
        }
        if (anyRock)
        {
            isSolid = true;
            tileType = rockType;
            return true;
        }
        return false;
    }

    internal static bool Owns(int tx, int ty, int z, int homeZ)
    {
        if (z == homeZ || z < 0 || tx < 0 || tx >= Main.maxTilesX || ty < 0 || ty >= Main.maxTilesY)
            return false;
        Hive[] near = Around(tx);
        if (near.Length == 0 || z >= _depth)
            return false;
        UInt128 bit = UInt128.One << z;
        for (int k = 0; k < near.Length; k++)
        {
            Hive h = near[k];
            if (!h.Box.Contains(tx, ty))
                continue;
            int idx = h.Index(tx, ty);
            if (((h.HiveBits[idx] | h.RockBits[idx] | h.AirBits[idx] | h.HoneyBits[idx]) & bit) != 0)
                return true;
        }
        return false;
    }

    // Returns true if Beehive3D governs liquid at (tx, ty, z) (off HomeZ).
    // When true, hasHoney indicates whether Honey is present (fill 0..1).
    internal static bool TryQueryLiquid(int tx, int ty, int z, out bool hasHoney, out int liquidType, out float fill)
    {
        hasHoney = false;
        liquidType = LiquidID.Honey;
        fill = 0f;
        if (tx < 0 || tx >= Main.maxTilesX || ty < 0 || ty >= Main.maxTilesY || z < 0)
            return false;
        Hive[] near = Around(tx);
        if (near.Length == 0 || z >= _depth)
            return false;
        int homeZ = World3D.Home(tx, ty);
        if (z == homeZ)
            return false;
        UInt128 bit = UInt128.One << z;
        bool owned = false;
        byte bestFill = 0;
        for (int k = 0; k < near.Length; k++)
        {
            Hive h = near[k];
            if (!h.Box.Contains(tx, ty))
                continue;
            int idx = h.Index(tx, ty);
            if (((h.HiveBits[idx] | h.RockBits[idx] | h.AirBits[idx] | h.HoneyBits[idx]) & bit) == 0)
                continue;
            owned = true;
            if ((h.HoneyBits[idx] & bit) != 0 && (h.HiveBits[idx] & bit) == 0 && (h.RockBits[idx] & bit) == 0)
            {
                byte f = h.HoneyFill[idx];
                if (f > bestFill)
                    bestFill = f;
            }
        }
        if (!owned)
            return false;
        // Double-check no hive has solid Hive/Rock winning over honey at this cell
        if (bestFill > 0)
        {
            for (int k = 0; k < near.Length; k++)
            {
                Hive h = near[k];
                if (!h.Box.Contains(tx, ty))
                    continue;
                int idx = h.Index(tx, ty);
                if ((h.HiveBits[idx] & bit) != 0)
                    return true; // solid wins -> hasHoney stays false
            }
            hasHoney = true;
            fill = bestFill >= 255 ? 1f : bestFill / 255f;
        }
        return true;
    }

    // ---- Hive builder ----

    private sealed class Builder
    {
        private readonly Found _found;
        private readonly Hive _h;
        private readonly int _w, _hh, _depth, _home, _seed;
        private readonly bool[] _body, _isHive2D, _isHoney2D, _isChamber2D, _isLarva2D, _nonHoneyNear;
        private readonly float[] _dOut, _dLedge, _zOuter, _zInner;

        public Builder(Found found, int depth)
        {
            _found = found;
            _depth = depth;
            _home = depth / 2;
            Rectangle b = found.BodyBox;
            int x0 = Math.Max(0, b.Left - PadX);
            int y0 = Math.Max(0, b.Top - PadY);
            int x1 = Math.Min(Main.maxTilesX - 1, b.Right - 1 + PadX);
            int y1 = Math.Min(Main.maxTilesY - 1, b.Bottom - 1 + PadY);
            var box = new Rectangle(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
            _w = box.Width;
            _hh = box.Height;
            int n = _w * _hh;
            _seed = unchecked(b.Left * 73856093 ^ b.Top * 19349663 ^ Main.worldID * 83492791);

            _h = new Hive
            {
                BodyBox = b,
                Box = box,
                Depth = depth,
                HomeZ = _home,
                Rock = PickRock(box),
                HiveBits = new UInt128[n],
                RockBits = new UInt128[n],
                AirBits = new UInt128[n],
                HoneyBits = new UInt128[n],
                HoneyFill = new byte[n],
                HasHoneyCol = new bool[n],
            };
            _body = new bool[n];
            _isHive2D = new bool[n];
            _isHoney2D = new bool[n];
            _isChamber2D = new bool[n];
            _isLarva2D = new bool[n];
            _nonHoneyNear = new bool[n];
            _dOut = new float[n];
            _dLedge = new float[n];
            _zOuter = new float[n];
            _zInner = new float[n];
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

        private static uint Mix(uint h)
        {
            h ^= h >> 13;
            h *= 0x5bd1e995u;
            return h ^ (h >> 15);
        }

        private static float Hash(int x, int y, int s)
            => (Mix(Mix((uint)(x * 7349 + y * 9173 + s * 11717))) & 0xFFFF) / 32767.5f - 1f;

        private static float Noise(float x, float y, int s)
        {
            int ix = (int)MathF.Floor(x), iy = (int)MathF.Floor(y);
            float fx = x - ix, fy = y - iy;
            fx = fx * fx * (3f - 2f * fx);
            fy = fy * fy * (3f - 2f * fy);
            return MathHelper.Lerp(
                MathHelper.Lerp(Hash(ix, iy, s), Hash(ix + 1, iy, s), fx),
                MathHelper.Lerp(Hash(ix, iy + 1, s), Hash(ix + 1, iy + 1, s), fx), fy);
        }

        private int Idx(int lx, int ly) => ly * _w + lx;

        public Hive Build()
        {
            int x0 = _h.Box.X, y0 = _h.Box.Y;
            foreach (var (x, y) in _found.Cells)
            {
                int lx = x - x0, ly = y - y0;
                if ((uint)lx >= (uint)_w || (uint)ly >= (uint)_hh) continue;
                int i = Idx(lx, ly);
                _body[i] = true;
                NaturalTile t = Natural3D.At(x, y);
                if (t.HasTile && t.TileType == TileID.Hive)
                    _isHive2D[i] = true;
                else
                {
                    _isChamber2D[i] = true;
                    if (t.HasTile && t.TileType == TileID.Larva)
                    {
                        _isLarva2D[i] = true;
                        _h.Larvas.Add((x, y));
                    }
                    if (IsHoneyLiquid(t))
                        _isHoney2D[i] = true;
                }
            }

            // Mark cells near non-honey liquid (e.g. jungle water pools on top of a hive).
            for (int ly = 0; ly < _hh; ly++)
                for (int lx = 0; lx < _w; lx++)
                {
                    if (!IsNonHoneyLiquid(Natural3D.At(x0 + lx, y0 + ly)))
                        continue;
                    for (int dy = -1; dy <= 3; dy++)
                        for (int dx = -2; dx <= 2; dx++)
                        {
                            int nx = lx + dx, ny = ly + dy;
                            if ((uint)nx < (uint)_w && (uint)ny < (uint)_hh)
                                _nonHoneyNear[Idx(nx, ny)] = true;
                        }
                }

            // Exact 2D Euclidean distance from inside _body to outside _body.
            ComputeEDT(_body, true, _dOut);
            float maxDist = 0f;
            for (int i = 0; i < _body.Length; i++)
                if (_dOut[i] > maxDist) maxDist = _dOut[i];

            // Cap depth radius so hives look plump & rounded without spanning both glasses.
            float maxR = Math.Clamp(Math.Min(_depth * 0.5f - 14f, 24f), 10f, 25f);
            float shell = Math.Clamp(MathF.Round(maxDist * 0.24f), 3.5f, 5.5f);

            // Deterministic off-center Z shift, keeping HomeZ comfortably inside the chamber.
            int maxShift = Math.Min(10, Math.Max(0, (int)(maxDist * 0.42f)));
            float shiftPick = (Mix((uint)_seed ^ 0x9E3779B9u) & 0xFFFF) / 32767.5f - 1f;
            // Bias slightly away from dead zero so hives feel organically placed in depth.
            if (MathF.Abs(shiftPick) < 0.25f) shiftPick = shiftPick < 0 ? -0.45f : 0.45f;
            int shift = maxShift > 0 ? (int)MathF.Round(shiftPick * maxShift) : 0;
            // Ensure at least a 4-layer margin from each glass.
            int cz = Math.Clamp(_home + shift, (int)maxR + 4, _depth - 1 - (int)maxR - 4);
            // Make sure the chamber still cuts cleanly across HomeZ.
            int safeRange = Math.Max(2, (int)(Math.Min(maxDist, maxR) - shell - 3));
            cz = Math.Clamp(cz, _home - safeRange, _home + safeRange);
            _h.CenterZ = cz;

            // Compute outer & inner Z half-thickness via exact separable sphere-union envelope.
            var rOutSq = new float[_w * _hh];
            var rInSq = new float[_w * _hh];
            for (int ly = 0; ly < _hh; ly++)
                for (int lx = 0; lx < _w; lx++)
                {
                    int i = Idx(lx, ly);
                    if (!_body[i]) continue;
                    float d = Math.Min(_dOut[i], maxR);
                    // Subtle horizontal beehive ribbing & organic lobe wobble.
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

            // Distance inside 2D inner Hive ledges (away from the outer wall).
            var innerHiveMask = new bool[_w * _hh];
            for (int i = 0; i < innerHiveMask.Length; i++)
                innerHiveMask[i] = _isHive2D[i] && _dOut[i] >= shell;
            ComputeEDT(innerHiveMask, true, _dLedge);

            // 1) Carve outer rounded hive body (solid Hive), hollow chamber (Air), and inner ledges.
            for (int ly = 0; ly < _hh; ly++)
                for (int lx = 0; lx < _w; lx++)
                {
                    int i = Idx(lx, ly);
                    float zo = _zOuter[i];
                    if (zo < 0.4f) continue;

                    // Slight organic front/back asymmetry so the silhouette never looks flat-mirrored.
                    float wob = Noise(lx * 0.16f, ly * 0.16f, _seed + 21) * 1.4f;
                    float wob2 = Noise(lx * 0.16f, ly * 0.16f, _seed + 29) * 1.4f;
                    float front = Math.Max(0.5f, zo + (zo > 3f ? wob : 0f));
                    float back = Math.Max(0.5f, zo + (zo > 3f ? wob2 : 0f));

                    int zLo = Math.Max(3, (int)MathF.Ceiling(cz - front));
                    int zHi = Math.Min(_depth - 4, (int)MathF.Floor(cz + back));
                    // Always keep HomeZ +/- 1 tightly sealed by the body silhouette if _body[i] is true.
                    if (_body[i])
                    {
                        zLo = Math.Min(zLo, _home - 1);
                        zHi = Math.Max(zHi, _home + 1);
                    }
                    if (zHi < zLo) continue;

                    SetRange(_h.HiveBits, i, zLo, zHi);

                    // Hollow interior chamber.
                    float zi = _zInner[i];
                    if (zi >= 0.8f)
                    {
                        int cLo = Math.Max(zLo + 2, (int)MathF.Ceiling(cz - zi));
                        int cHi = Math.Min(zHi - 2, (int)MathF.Floor(cz + zi));
                        if (cHi >= cLo)
                        {
                            ClearRange(_h.HiveBits, i, cLo, cHi);
                            SetRange(_h.AirBits, i, cLo, cHi);
                        }
                    }

                    // Preserve the 2D chamber shape closely right beside HomeZ (HomeZ +/- 1).
                    if (_isChamber2D[i])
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

            // 2) Restore sculpted rounded inner Hive ledges / divider ridges / ceiling cusps.
            for (int ly = 0; ly < _hh; ly++)
                for (int lx = 0; lx < _w; lx++)
                {
                    int i = Idx(lx, ly);
                    if (!innerHiveMask[i]) continue;
                    // Protrude proportionally to ledge thickness, tapering rounded off HomeZ.
                    float half = Math.Clamp(1.8f + _dLedge[i] * 2.1f + Noise(lx * 0.25f, ly * 0.25f, _seed + 41) * 0.9f, 1.8f, 8.5f);
                    // Lower divider walls adjacent to honey pools extend deeper so pools at different
                    // heights stay cleanly dammed instead of spilling across HomeZ into open air.
                    bool nearHoney = false;
                    for (int dy = -2; dy <= 2 && !nearHoney; dy++)
                        for (int dx = -2; dx <= 2 && !nearHoney; dx++)
                        {
                            int nx = lx + dx, ny = ly + dy;
                            if ((uint)nx < (uint)_w && (uint)ny < (uint)_hh && _isHoney2D[Idx(nx, ny)])
                                nearHoney = true;
                        }
                    if (nearHoney)
                        half = Math.Max(half, _zOuter[i] + 2f);
                    int lLo = Math.Max(3, (int)MathF.Ceiling(_home - half));
                    int lHi = Math.Min(_depth - 4, (int)MathF.Floor(_home + half));
                    if (nearHoney)
                    {
                        lLo = 3;
                        lHi = _depth - 4;
                    }
                    // Keep the chamber walls intact: only add inside AirBits (or HomeZ +/- 1).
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

            // 3) Guarantee sturdy pedestal under each Larva and clear viewing headspace above it.
            foreach (var (lxW, lyW) in _h.Larvas)
            {
                int lx = lxW - x0, ly = lyW - y0;
                // Pedestal directly underneath (only if 2D already had Hive there).
                for (int dy = 1; dy <= 2; dy++)
                {
                    int py = ly + dy;
                    if ((uint)py >= (uint)_hh) continue;
                    int pi = Idx(lx, py);
                    if (!_isHive2D[pi]) continue;
                    for (int z = Math.Max(3, _home - 3); z <= Math.Min(_depth - 4, _home + 3); z++)
                    {
                        if (z == _home) continue;
                        SetBit(_h.HiveBits, pi, z);
                        ClearBit(_h.AirBits, pi, z);
                    }
                }
                // Clear rounded pocket around & above the larva (never carving outer shell edge).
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

            // 4) Carve honey pools strictly inside the hollow chamber & enforce full support.
            int minPoolLevelY = BuildHoneyPools();

            // 5) Carve a rounded entrance archway above all honey pools (off HomeZ).
            CarveEntrance(minPoolLevelY);

            // 6) Wrap the hanging hive in a cozy jungle cavern pocket + enclosing mud/rock.
            BuildSurroundingCavern();

            // Final Honey support safety pass: guarantees zero floating honey anywhere.
            EnforceHoneySupport();

            // Update HasHoneyCol cache.
            for (int i = 0; i < _h.HoneyBits.Length; i++)
                _h.HasHoneyCol[i] = _h.HoneyBits[i] != 0;

            return _h;
        }

        private int BuildHoneyPools()
        {
            int x0 = _h.Box.X, y0 = _h.Box.Y;
            var seen = new bool[_w * _hh];
            int minRealPoolY = int.MaxValue;

            for (int ly = 0; ly < _hh; ly++)
            {
                for (int lx = 0; lx < _w; lx++)
                {
                    int start = Idx(lx, ly);
                    if (seen[start] || !_isHoney2D[start])
                        continue;

                    // Flood-fill this 2D honey pool component.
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
                        if (cy == topY && ct.LiquidAmount > topAmt)
                            topAmt = ct.LiquidAmount;
                        if (cy > 0)
                        {
                            int above = Idx(cx, cy - 1);
                            if (!_isHive2D[above] && !_isHoney2D[above] && _body[above])
                                openAbove = true;
                        }
                        for (int dir = 0; dir < 4; dir++)
                        {
                            int nx = cx + (dir == 0 ? 1 : dir == 1 ? -1 : 0);
                            int ny = cy + (dir == 2 ? 1 : dir == 3 ? -1 : 0);
                            if ((uint)nx >= (uint)_w || (uint)ny >= (uint)_hh) continue;
                            int ni = Idx(nx, ny);
                            if (!seen[ni] && _isHoney2D[ni])
                            {
                                seen[ni] = true;
                                q.Enqueue((nx, ny));
                            }
                        }
                    }

                    // Skip tiny enclosed wall pockets (they stay solid Hive off HomeZ).
                    if (pool.Count < 8 && !openAbove)
                        continue;
                    if (topAmt == 0) topAmt = 200;
                    if (y0 + topY < minRealPoolY) minRealPoolY = y0 + topY;

                    // 3D BFS through the hollow chamber strictly at ly >= topY && ly <= botY + 2.
                    // Never enter a voxel right beside dry HomeZ air (keeps pools strictly bounded
                    // to their own basin even when a hive has two pools at different heights).
                    int maxFillY = Math.Min(_hh - 2, botY + 2);
                    var pool2D = new bool[_w * _hh];
                    foreach (var (px, py) in pool)
                        pool2D[Idx(px, py)] = true;
                    var visited3 = new HashSet<long>();
                    var q3 = new Queue<(int X, int Y, int Z)>();
                    void Seed(int sx, int sy, int sz)
                    {
                        if (sz == _home || sz < 1 || sz >= _depth - 1) return;
                        if ((uint)sx >= (uint)_w || sy < topY || sy > maxFillY) return;
                        int si = Idx(sx, sy);
                        // Don't leak past the pool's own 2D column range into a different chamber's open air.
                        if (!pool2D[si] && !_isHive2D[si] && !_isLarva2D[si]) return;
                        UInt128 bit = UInt128.One << sz;
                        if ((_h.AirBits[si] & bit) == 0 || (_h.HiveBits[si] & bit) != 0) return;
                        long k = ((long)si << 8) | (uint)sz;
                        if (visited3.Add(k))
                            q3.Enqueue((sx, sy, sz));
                    }

                    foreach (var (px, py) in pool)
                    {
                        Seed(px, py, _home - 1);
                        Seed(px, py, _home + 1);
                    }
                    // Also seed along centerZ if the pool lies inside the main chamber bowl.
                    foreach (var (px, py) in pool)
                        Seed(px, py, _h.CenterZ);

                    while (q3.Count > 0)
                    {
                        var (cx, cy, cz) = q3.Dequeue();
                        int ci = Idx(cx, cy);
                        SetBit(_h.HoneyBits, ci, cz);
                        byte f = cy == topY ? topAmt : (byte)255;
                        if (f > _h.HoneyFill[ci])
                            _h.HoneyFill[ci] = f;

                        // Spread horizontally and downward only (never climb above topY).
                        Seed(cx + 1, cy, cz);
                        Seed(cx - 1, cy, cz);
                        Seed(cx, cy, cz + 1);
                        Seed(cx, cy, cz - 1);
                        Seed(cx, cy + 1, cz);
                    }
                }
            }
            return minRealPoolY;
        }

        private void CarveEntrance(int minPoolLevelY)
        {
            int x0 = _h.Box.X, y0 = _h.Box.Y;
            int bodyTop = _found.BodyBox.Top - y0;
            int bodyBot = _found.BodyBox.Bottom - 1 - y0;
            int bodyLeft = _found.BodyBox.Left - x0;
            int bodyRight = _found.BodyBox.Right - 1 - x0;

            // Ensure the entrance sits strictly below the ceiling anchor (so it opens into the jungle cavern)
            // and strictly above all honey pools.
            int bodyHeight = _found.BodyBox.Height;
            int attachOffset = (int)(bodyHeight * 0.28f) + 3;
            int yMin = bodyTop + Math.Max(5, attachOffset);
            int yMax = Math.Min(bodyBot - 6, minPoolLevelY == int.MaxValue ? bodyBot - 6 : minPoolLevelY - y0 - 4);
            if (yMax < yMin)
            {
                yMin = Math.Max(bodyTop + 4, bodyTop + (int)(bodyHeight * 0.25f));
                yMax = Math.Min(bodyBot - 4, minPoolLevelY == int.MaxValue ? bodyBot - 4 : minPoolLevelY - y0 - 2);
            }
            if (yMax < yMin)
            {
                yMin = Math.Max(bodyTop + 3, (bodyTop + bodyBot) / 2 - 2);
                yMax = Math.Min(bodyBot - 3, yMin + 4);
            }
            int midY = (yMin + yMax) / 2;

            // Choose the side (left or right) with the shortest wall to pass through.
            int bestSide = 1, bestX = -1, bestY = midY, bestThickness = int.MaxValue;
            int[] tryYs = { midY, Math.Max(yMin, midY - 3), Math.Min(yMax, midY + 3), yMin, yMax };
            foreach (int ty in tryYs)
            {
                foreach (int side in new[] { -1, 1 })
                {
                    int startX = side < 0 ? bodyLeft : bodyRight;
                    int endX = (bodyLeft + bodyRight) / 2;
                    int wallStart = -1, wallLen = 0;
                    for (int x = startX; x != endX; x -= side)
                    {
                        if ((uint)x >= (uint)_w) break;
                        int i = Idx(x, ty);
                        if (_isHive2D[i])
                        {
                            if (wallStart < 0) wallStart = x;
                            wallLen++;
                        }
                        else if (wallStart >= 0 && _isChamber2D[i] && _zInner[i] >= 2.5f)
                        {
                            if (!_nonHoneyNear[i] && wallLen < bestThickness)
                            {
                                bestThickness = wallLen;
                                bestSide = side;
                                bestX = wallStart;
                                bestY = ty;
                            }
                            break;
                        }
                    }
                }
            }

            if (bestX < 0)
            {
                bestSide = 1;
                bestX = bodyRight;
                bestY = midY;
                bestThickness = 12;
            }

            // Place the archway off HomeZ so HomeZ stays 100% vanilla, aligned with the hive's outer side.
            int entryZ = _h.CenterZ + (_h.CenterZ >= _home ? -4 : 4);
            entryZ = Math.Clamp(entryZ, Math.Max(8, _home - 12), Math.Min(_depth - 9, _home + 12));
            if (Math.Abs(entryZ - _home) < 4)
                entryZ = _home + (_h.CenterZ >= _home ? 5 : -5);

            _h.EntryX = x0 + bestX;
            _h.EntryY = y0 + bestY;
            _h.EntryZ = entryZ;

            // Tunnel from well outside the shell (into the jungle cavern) through into the hollow chamber.
            int startX2 = bestX + bestSide * 6;
            int endX2 = bestX - bestSide * (bestThickness + 6);
            int step = startX2 <= endX2 ? 1 : -1;
            const float radY = 3.2f, radZ = 3.8f;

            for (int x = startX2; ; x += step)
            {
                if ((uint)x < (uint)_w)
                {
                    float t = Math.Abs(x - startX2) / Math.Max(1f, Math.Abs(endX2 - startX2));
                    float wobbleZ = MathF.Sin(t * MathF.PI * 1.5f) * 1.2f;
                    float wobbleY = MathF.Sin(t * MathF.PI) * 0.7f;
                    float cz = entryZ + wobbleZ;
                    float cy = bestY + wobbleY;
                    for (int dy = -(int)MathF.Ceiling(radY); dy <= (int)MathF.Ceiling(radY); dy++)
                    {
                        int y = (int)MathF.Round(cy + dy);
                        if ((uint)y >= (uint)_hh) continue;
                        int i = Idx(x, y);
                        if (_nonHoneyNear[i]) continue;
                        for (int dz = -(int)MathF.Ceiling(radZ); dz <= (int)MathF.Ceiling(radZ); dz++)
                        {
                            int z = (int)MathF.Round(cz + dz);
                            if (z == _home || z < 4 || z >= _depth - 4) continue;
                            float q = (dy * dy) / (radY * radY) + (dz * dz) / (radZ * radZ);
                            if (q > 1.0f) continue;
                            UInt128 bit = UInt128.One << z;
                            if ((_h.HoneyBits[i] & bit) != 0) continue;
                            _h.HiveBits[i] &= ~bit;
                            _h.RockBits[i] &= ~bit;
                            _h.AirBits[i] |= bit;
                        }
                    }
                }
                if (x == endX2) break;
            }
            // Carve a small organic vestibule right outside the entrance mouth so it always opens into air.
            int mx = bestX + bestSide * 4;
            for (int dx = -2; dx <= 4; dx++)
                for (int dy = -5; dy <= 4; dy++)
                    for (int dz = -6; dz <= 6; dz++)
                    {
                        int x = mx + dx * bestSide, y = bestY + dy, z = entryZ + dz;
                        if ((uint)x >= (uint)_w || (uint)y >= (uint)_hh || z == _home || z < 5 || z >= _depth - 5) continue;
                        float q = (dx * dx) / 16f + (dy * dy) / 25f + (dz * dz) / 36f;
                        if (q > 1.0f) continue;
                        int i = Idx(x, y);
                        if (_nonHoneyNear[i]) continue;
                        UInt128 bit = UInt128.One << z;
                        if ((_h.HiveBits[i] & bit) != 0 || (_h.HoneyBits[i] & bit) != 0) continue;
                        _h.RockBits[i] &= ~bit;
                        _h.AirBits[i] |= bit;
                    }
        }

        private void BuildSurroundingCavern()
        {
            int x0 = _h.Box.X, y0 = _h.Box.Y;
            int bodyTop = _found.BodyBox.Top - y0;
            int bodyHeight = _found.BodyBox.Height;
            int baseAttachY = bodyTop + (int)(bodyHeight * 0.22f); // top ~22% stays anchored to the ceiling
            int cz = _h.CenterZ;

            // Compute a smooth expanded silhouette for the jungle cave pocket around the hive.
            var caveRad = new float[_w * _hh];
            for (int ly = 0; ly < _hh; ly++)
                for (int lx = 0; lx < _w; lx++)
                {
                    int i = Idx(lx, ly);
                    if (_zOuter[i] < 0.4f) continue;
                    float pad = 6.5f + Noise(lx * 0.14f, ly * 0.14f, _seed + 53) * 4.5f;
                    float r = _zOuter[i] + pad;
                    caveRad[i] = r * r;
                }
            var caveEnv = new float[_w * _hh];
            SphereEnvelope(caveRad, caveEnv);

            for (int ly = 0; ly < _hh; ly++)
            {
                for (int lx = 0; lx < _w; lx++)
                {
                    int i = Idx(lx, ly);
                    bool keepWater = _nonHoneyNear[i];
                    // Curved organic ceiling arch instead of a flat horizontal shelf!
                    float ceilWob = Noise(lx * 0.13f, 0.5f, _seed + 71) * 5.0f;
                    int attachHere = baseAttachY + (int)MathF.Round(ceilWob);
                    float anchorFade = Math.Clamp((ly - attachHere) / 9f, 0f, 1f);
                    anchorFade = anchorFade * anchorFade * (3f - 2f * anchorFade);

                    // Add organic jungle-wall relief in depth so cavern walls curve, never go straight.
                    float wallWobL = Noise(lx * 0.15f, ly * 0.13f, _seed + 79) * 3.5f;
                    float wallWobR = Noise(lx * 0.15f, ly * 0.13f, _seed + 83) * 3.5f;
                    float caveHalf = caveEnv[i] * anchorFade;
                    int cLo = (int)MathF.Ceiling(cz - Math.Max(0f, caveHalf + wallWobL));
                    int cHi = (int)MathF.Floor(cz + Math.Max(0f, caveHalf + wallWobR));
                    // Always keep at least 5 layers of solid rock/mud before each glass.
                    cLo = Math.Max(cLo, 5);
                    cHi = Math.Min(cHi, _depth - 6);

                    int distEdgeX = Math.Min(lx, _w - 1 - lx);
                    int distEdgeY = Math.Min(ly, _hh - 1 - ly);
                    bool nearEdge = distEdgeX < 2 || distEdgeY < 2;

                    for (int z = 0; z < _depth; z++)
                    {
                        if (z == _home) continue;
                        UInt128 bit = UInt128.One << z;
                        if (((_h.HiveBits[i] | _h.HoneyBits[i] | _h.AirBits[i]) & bit) != 0)
                            continue; // hive body, honey, chamber, and entrance stay untouched

                        bool inCave = ly >= attachHere && !keepWater && caveHalf >= 1.5f && z >= cLo && z <= cHi;
                        // Keep HomeZ +/- 1 open outside the hive shell so 2D jungle tunnels keep connecting,
                        // while letting the cavern pocket clear solid mud/rock stubs around the hive belly.
                        if (Math.Abs(z - _home) <= 1 && !keepWater && !inCave)
                            continue;

                        if (inCave)
                        {
                            _h.AirBits[i] |= bit;
                            continue;
                        }

                        // Close off surrounding mud/rock solidly so there are no gaps to the sky or floating slabs.
                        if (!nearEdge || keepWater || z < 6 || z > _depth - 7 || Math.Abs(z - _home) > 10)
                            _h.RockBits[i] |= bit;
                    }
                }
            }
        }

        private void EnforceHoneySupport()
        {
            int x0 = _h.Box.X, y0 = _h.Box.Y;
            bool IsSolidOrHoneyLocal(int lx, int ly, int z)
            {
                if (z < 0 || z >= _depth)
                    return true;
                int tx = x0 + lx, ty = y0 + ly;
                if (tx < 0 || tx >= Main.maxTilesX || ty < 0 || ty >= Main.maxTilesY)
                    return true;
                if (z == _home)
                {
                    NaturalTile t = Natural3D.At(tx, ty);
                    return IsSolidTile(t) || IsHoneyLiquid(t);
                }
                if ((uint)lx >= (uint)_w || (uint)ly >= (uint)_hh)
                    return IsSolidTile(Natural3D.At(tx, ty));
                int i = Idx(lx, ly);
                UInt128 bit = UInt128.One << z;
                return ((_h.HiveBits[i] | _h.RockBits[i] | _h.HoneyBits[i]) & bit) != 0;
            }

            // Iteratively strip any honey voxel missing bottom or horizontal support until converged.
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
                            bool supported = IsSolidOrHoneyLocal(lx, ly + 1, z)
                                && IsSolidOrHoneyLocal(lx - 1, ly, z)
                                && IsSolidOrHoneyLocal(lx + 1, ly, z)
                                && IsSolidOrHoneyLocal(lx, ly, z - 1)
                                && IsSolidOrHoneyLocal(lx, ly, z + 1);
                            if (!supported)
                            {
                                _h.HoneyBits[i] &= ~bit;
                                honey &= ~bit;
                                changed = true;
                            }
                        }
                    }
            }
        }

        // Exact 2D squared Euclidean distance transform (Felzenszwalb & Huttenlocher).
        // Distance from every cell with mask[i] == target to the nearest cell with mask[i] != target.
        private void ComputeEDT(bool[] mask, bool target, float[] outDist)
        {
            const float Inf = 1e20f;
            var f = new float[_w * _hh];
            for (int i = 0; i < f.Length; i++)
                f[i] = mask[i] == target ? Inf : 0f;

            int maxDim = Math.Max(_w, _hh);
            var d = new float[maxDim];
            var v = new int[maxDim];
            var z = new float[maxDim + 1];
            var src = new float[maxDim];

            // Columns
            for (int x = 0; x < _w; x++)
            {
                for (int y = 0; y < _hh; y++) src[y] = f[Idx(x, y)];
                Edt1D(src, _hh, d, v, z);
                for (int y = 0; y < _hh; y++) f[Idx(x, y)] = d[y];
            }
            // Rows
            for (int y = 0; y < _hh; y++)
            {
                for (int x = 0; x < _w; x++) src[x] = f[Idx(x, y)];
                Edt1D(src, _w, d, v, z);
                for (int x = 0; x < _w; x++)
                    outDist[Idx(x, y)] = MathF.Sqrt(Math.Max(0f, d[x]));
            }
        }

        private static void Edt1D(float[] f, int n, float[] d, int[] v, float[] z)
        {
            int k = 0;
            v[0] = 0;
            z[0] = -1e20f;
            z[1] = 1e20f;
            for (int q = 1; q < n; q++)
            {
                float s;
                while (true)
                {
                    int r = v[k];
                    s = ((f[q] + q * q) - (f[r] + r * r)) / (2f * (q - r));
                    if (s <= z[k] && k > 0) k--;
                    else break;
                }
                k++;
                v[k] = q;
                z[k] = s;
                z[k + 1] = 1e20f;
            }
            k = 0;
            for (int q = 0; q < n; q++)
            {
                while (z[k + 1] < q) k++;
                float dx = q - v[k];
                d[q] = dx * dx + f[v[k]];
            }
        }

        // Exact separable upper envelope of spheres:
        // outHalf[x, y] = sqrt(max_{sx, sy} (rSq[sx, sy] - (x-sx)^2 - (y-sy)^2)).
        private void SphereEnvelope(float[] rSq, float[] outHalf)
        {
            var tmp = new float[_w * _hh];
            int maxDim = Math.Max(_w, _hh);
            var d = new float[maxDim];
            var v = new int[maxDim];
            var z = new float[maxDim + 1];
            var src = new float[maxDim];

            // Transform max(r^2 - d^2) = -min(-r^2 + d^2) via the same 1D EDT!
            for (int x = 0; x < _w; x++)
            {
                for (int y = 0; y < _hh; y++)
                {
                    float val = rSq[Idx(x, y)];
                    src[y] = val > 0f ? -val : 1e20f;
                }
                Edt1D(src, _hh, d, v, z);
                for (int y = 0; y < _hh; y++) tmp[Idx(x, y)] = d[y];
            }
            for (int y = 0; y < _hh; y++)
            {
                for (int x = 0; x < _w; x++) src[x] = tmp[Idx(x, y)];
                Edt1D(src, _w, d, v, z);
                for (int x = 0; x < _w; x++)
                {
                    float m = -d[x];
                    outHalf[Idx(x, y)] = m > 0f ? MathF.Sqrt(m) : 0f;
                }
            }
        }

        private static void SetBit(UInt128[] arr, int i, int z) => arr[i] |= UInt128.One << z;
        private static void ClearBit(UInt128[] arr, int i, int z) => arr[i] &= ~(UInt128.One << z);

        private static void SetRange(UInt128[] arr, int i, int z0, int z1)
        {
            if (z1 < z0) return;
            arr[i] |= ((UInt128.One << (z1 - z0 + 1)) - 1) << z0;
        }

        private static void ClearRange(UInt128[] arr, int i, int z0, int z1)
        {
            if (z1 < z0) return;
            arr[i] &= ~(((UInt128.One << (z1 - z0 + 1)) - 1) << z0);
        }
    }
}
