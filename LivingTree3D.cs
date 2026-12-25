using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria.GameContent;
using ReLogic.Content;
using Terraria;
using Terraria.ID;

namespace Terrarium3D;

// The biome's mother tree: what a Living Tree is off the middle layer, which stays
// vanilla. Grown once per tree from the frozen map (a round crown of leaf clumps,
// boughs all around, roots arching far into the depth) and stored as one bit per
// layer for every (x, y) it covers, so chunks built apart always agree.
internal static class LivingTree3D
{
    private const int Strip = 32;
    private const int Reach = 96;      // tiles from its trunk a tree can stick out
    private const int Corridor = 2;    // |z - HomeZ| that keeps the 2D map's way in

    internal sealed class Tree
    {
        public Rectangle Box;          // tiles
        public int Depth, HomeZ;
        public ushort Wood, Leaves;
        public UInt128[] WoodBits, LeafBits; // by (y, x) of Box; bit z
        public short[] Roof;           // by (x, z) of Box: the highest row with leaves
        public bool[] Hollow;          // by (y, x): the room inside the trunk
        public int Base, RoomHalf;     // the ground row at the trunk; half the room's depth
    }

    private static readonly object Gate = new();
    private static int _version = -1, _depth;
    private static LandShape _shape;
    private static readonly Dictionary<int, Tree[]> Near = new();
    private static readonly HashSet<long> Seen = new();

    // A tree of the 2D map: its trunk and its separate masses of leaves, largest first.
    internal sealed record Found((int X0, int X1, int Top, int Bottom) Trunk, List<Rectangle> Clumps)
    {
        public Tree Grown;
        public int Left => Math.Min(Trunk.X0, Clumps[0].Left);
        public int Right => Math.Max(Trunk.X1, Clumps[0].Right);
        public int Top => Math.Min(Trunk.Top, Clumps.Min(c => c.Top));
    }

    private static List<Found> _found;
    private static int _foundVersion = -1;

    // Every one in the world. The land is shaped around them, so this reads nothing but the map.
    internal static List<Found> All()
    {
        Natural3D.Ensure();
        lock (Gate)
        {
            if (_found != null && _foundVersion == Natural3D.Version)
                return _found;
            Seen.Clear();
            _found = new();
            _foundVersion = Natural3D.Version;
            int bottom = Math.Min(Main.maxTilesY, (int)Main.worldSurface);
            for (int x = 0; x < Main.maxTilesX; x++)
                for (int y = 10; y < bottom; y++)
                {
                    NaturalTile n = Natural3D.At(x, y);
                    if (n.HasTile && IsWood(n.TileType) && !Seen.Contains(Key(x, y)))
                        Grow(x, y);
                }
            return _found;
        }
    }

    private static bool IsWood(ushort type) => type is TileID.LivingWood or TileID.LivingMahogany;
    private static bool IsLeaf(ushort type) => type is TileID.LeafBlock or TileID.LivingMahoganyLeaves;

    private static Tree[] Around(int tx)
    {
        Natural3D.Ensure();
        lock (Gate)
        {
            if (Natural3D.Version != _version || World3D.Depth != _depth || Relief3D.Shape != _shape)
            {
                _version = Natural3D.Version;
                _depth = World3D.Depth;
                _shape = Relief3D.Shape;
                Near.Clear();
                foreach (Found f in All())
                    f.Grown = null;
            }
            int strip = tx / Strip;
            return Near.TryGetValue(strip, out var near) ? near : Gather(strip);
        }
    }

    // Apart from Around: its closure would be allocated on every lookup.
    private static Tree[] Gather(int strip)
    {
        var found = new List<Tree>();
        foreach (Found f in All())
            if (f.Trunk.X0 < (strip + 1) * Strip + Reach && f.Trunk.X1 > strip * Strip - Reach
                && (f.Grown ??= new Builder(f.Trunk, f.Clumps).Build()) is var t && t.Box.Left < (strip + 1) * Strip && t.Box.Right > strip * Strip)
                found.Add(t);
        found.Sort((a, b) => a.Box.X - b.Box.X);
        return Near[strip] = found.ToArray();
    }

    // Pre-populates every strip overlapping [x0, x1) on the main thread so parallel workers only read.
    internal static bool OverlapsBox(int x0, int y0, int x1, int y1, int depth)
    {
        if (depth < 60 || All().Count == 0)
            return false;
        int s0 = x0 / Strip, s1 = (x1 - 1) / Strip;
        bool any = false;
        for (int s = s0; s <= s1; s++)
        {
            Tree[] near = Around(s * Strip);
            if (any) continue;
            for (int k = 0; k < near.Length; k++)
            {
                Rectangle b = near[k].Box;
                if (x1 > b.Left && x0 < b.Right && y1 > b.Top && y0 < b.Bottom)
                {
                    any = true;
                    break;
                }
            }
        }
        return any;
    }

    internal static Tree[] StripBuilt(int tx) => Near[tx / Strip];

    internal static void ColumnFromStrip(Tree[] near, int tx, int ty, out UInt128 wood, out UInt128 leaves, out ushort woodType, out ushort leafType)
    {
        wood = leaves = 0;
        woodType = TileID.LivingWood;
        leafType = TileID.LeafBlock;
        for (int k = 0; k < near.Length; k++)
        {
            Tree t = near[k];
            if (!t.Box.Contains(tx, ty))
                continue;
            int i = (ty - t.Box.Y) * t.Box.Width + tx - t.Box.X;
            if (t.WoodBits[i] != 0) woodType = t.Wood;
            if (t.LeafBits[i] != 0) leafType = t.Leaves;
            wood |= t.WoodBits[i];
            leaves |= t.LeafBits[i];
        }
    }

    // What the trees add to one column: a bit for every layer.
    internal static void Column(int tx, int ty, out UInt128 wood, out UInt128 leaves, out ushort woodType, out ushort leafType)
        => ColumnFromStrip(Around(tx), tx, ty, out wood, out leaves, out woodType, out leafType);

    // ---- what drawing needs ----

    // The trees over a chunk, or null: they only read what was built here.
    internal static Tree[] Over(Rectangle tiles)
    {
        if (World3D.Depth < 60)
            return null;
        List<Tree> over = null;
        for (int x = tiles.Left; ; x = Math.Min(x + Strip, tiles.Right - 1))
        {
            foreach (Tree t in Around(x))
                if (t.Box.Intersects(tiles) && !(over ??= new()).Contains(t))
                    over.Add(t);
            if (x >= tiles.Right - 1)
                return over?.ToArray();
        }
    }

    // How much of the sky the crown takes from a voxel (0..1), how many rows below
    // the topmost leaf it is, and whether it is the tree's skin out under the sky
    // (not in the ground, not lining the room inside the trunk).
    internal static float Cover(Tree[] trees, int tx, int ty, int z, out int under, out bool open)
    {
        float cover = 0;
        under = 0;
        open = false;
        bool lining = false;
        foreach (Tree t in trees)
        {
            int x = tx - t.Box.X, y = ty - t.Box.Y;
            if (x < 0 || x >= t.Box.Width || y < 0 || ty > t.Base + 2)
                continue;
            open |= y < t.Box.Height && ty <= t.Base;
            int covered = 0;
            for (int dx = -1; dx <= 1; dx++)
                for (int dz = -1; dz <= 1; dz++)
                {
                    int nx = x + dx * 2, nz = z + dz * 2;
                    if (nx >= 0 && nx < t.Box.Width && nz >= 0 && nz < t.Depth && ty > t.Roof[nx * t.Depth + nz] + 1)
                        covered++;
                }
            cover = Math.Max(cover, covered / 9f);
            if (t.Roof[x * t.Depth + z] != short.MaxValue)
                under = Math.Max(under, ty - t.Roof[x * t.Depth + z]);
            if (Math.Abs(z - t.HomeZ) <= t.RoomHalf)
                for (int dx = Math.Max(0, x - 1); dx <= Math.Min(t.Box.Width - 1, x + 1); dx++)
                    for (int dy = Math.Max(0, y - 1); dy <= Math.Min(t.Box.Height - 1, y + 1); dy++)
                        lining |= t.Hollow[dy * t.Box.Width + dx];
        }
        open &= !lining;
        return cover;
    }

    // ---- finding trees ----

    private static long Key(int x, int y) => (long)x << 20 | (uint)y;

    private static bool Living(int x, int y)
    {
        if (x < 0 || x >= Main.maxTilesX || y < 0 || y >= Main.maxTilesY)
            return false;
        NaturalTile n = Natural3D.At(x, y);
        return n.HasTile && (IsWood(n.TileType) || IsLeaf(n.TileType)) || n.WallType == WallID.LivingWoodUnsafe;
    }

    private static bool Trunkish(int x, int y)
    {
        NaturalTile n = Natural3D.At(x, y);
        return n.HasTile && IsWood(n.TileType) || !n.HasTile && n.WallType == WallID.LivingWoodUnsafe;
    }

    private static bool Ground(int x, int y)
    {
        if (x < 0 || x >= Main.maxTilesX || y < 0 || y >= Main.maxTilesY)
            return true;
        NaturalTile n = Natural3D.At(x, y);
        return n.HasTile && Main.tileSolid[n.TileType] && !Main.tileSolidTop[n.TileType]
            && !IsWood(n.TileType) && !IsLeaf(n.TileType);
    }

    // Everything connected to this piece of wood, then one tree per trunk in it.
    private static void Grow(int x, int y)
    {
        var cells = new List<(int X, int Y)> { (x, y) };
        Seen.Add(Key(x, y));
        int limit = (int)Main.worldSurface + 10, leaves = 0, minX = x, maxX = x;
        for (int i = 0; i < cells.Count && cells.Count < 60000; i++)
        {
            var (cx, cy) = cells[i];
            minX = Math.Min(minX, cx);
            maxX = Math.Max(maxX, cx);
            NaturalTile n = Natural3D.At(cx, cy);
            if (n.HasTile && IsLeaf(n.TileType)) leaves++;
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                    if (cy + dy < limit && Living(cx + dx, cy + dy) && Seen.Add(Key(cx + dx, cy + dy)))
                        cells.Add((cx + dx, cy + dy));
        }
        if (leaves < 60)
            return; // bare wood: a beam, a root room

        // A trunk column stands in open air for many rows.
        var columns = new SortedDictionary<int, List<int>>();
        foreach (var (cx, cy) in cells)
            if (Trunkish(cx, cy) && Exposed(cx, cy))
            {
                if (!columns.TryGetValue(cx, out var rows))
                    columns[cx] = rows = new();
                rows.Add(cy);
            }
        var trunks = new List<(int X0, int X1, int Top, int Bottom)>();
        foreach (var (cx, rows) in columns)
        {
            rows.Sort();
            int start = rows[0], best = 0, top = 0, bottom = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                if (i > 0 && rows[i] - rows[i - 1] > 3)
                    start = rows[i];
                if (rows[i] - start >= best)
                    (best, top, bottom) = (rows[i] - start, start, rows[i]);
            }
            if (best < 10)
                continue;
            int last = trunks.Count - 1;
            if (last >= 0 && cx - trunks[last].X1 <= 2)
                trunks[last] = (trunks[last].X0, cx, Math.Min(top, trunks[last].Top), Math.Max(bottom, trunks[last].Bottom));
            else
                trunks.Add((cx, cx, top, bottom));
        }
        trunks.RemoveAll(t => t.X1 - t.X0 > 14);
        if (trunks.Count == 0)
            return;

        var crowns = new List<(int X, int Y)>[trunks.Count];
        for (int i = 0; i < crowns.Length; i++)
            crowns[i] = new();
        foreach (var (cx, cy) in cells)
        {
            NaturalTile n = Natural3D.At(cx, cy);
            if (!n.HasTile || !IsLeaf(n.TileType))
                continue;
            int best = 0;
            for (int i = 1; i < trunks.Count; i++)
                if (Math.Abs(cx * 2 - trunks[i].X0 - trunks[i].X1) < Math.Abs(cx * 2 - trunks[best].X0 - trunks[best].X1))
                    best = i;
            crowns[best].Add((cx, cy));
        }
        for (int i = 0; i < trunks.Count; i++)
            if (Clumps(crowns[i]) is { Count: > 0 } clumps && clumps[0].Width >= 14) // a real crown, not a small ornament
                _found.Add(new Found(trunks[i], clumps));
    }

    private static bool Exposed(int x, int y)
    {
        for (int side = -1; side <= 1; side += 2)
            for (int d = 1; d <= 12; d++)
            {
                int cx = x + side * d;
                if (cx < 0 || cx >= Main.maxTilesX)
                    break;
                if (Trunkish(cx, y))
                    continue;
                NaturalTile n = Natural3D.At(cx, y);
                if ((!n.HasTile || !Main.tileSolid[n.TileType]) && n.WallType == WallID.None)
                    return true;
                break;
            }
        return false;
    }

    // The separate masses of leaves, largest first.
    private static List<Rectangle> Clumps(List<(int X, int Y)> leaves)
    {
        var left = new HashSet<(int, int)>(leaves);
        var clumps = new List<(int Count, Rectangle Box)>();
        var queue = new Queue<(int X, int Y)>();
        foreach (var seed in leaves)
        {
            if (!left.Remove(seed))
                continue;
            queue.Enqueue(seed);
            int count = 0, x0 = seed.X, x1 = seed.X, y0 = seed.Y, y1 = seed.Y;
            while (queue.Count > 0)
            {
                var (x, y) = queue.Dequeue();
                count++;
                (x0, x1, y0, y1) = (Math.Min(x0, x), Math.Max(x1, x), Math.Min(y0, y), Math.Max(y1, y));
                foreach (var next in new[] { (x + 1, y), (x - 1, y), (x, y + 1), (x, y - 1) })
                    if (left.Remove(next))
                        queue.Enqueue(next);
            }
            if (count >= 16)
                clumps.Add((count, new Rectangle(x0, y0, x1 - x0 + 1, y1 - y0 + 1)));
        }
        clumps.Sort((a, b) => b.Count != a.Count ? b.Count - a.Count : a.Box.X - b.Box.X);
        return clumps.ConvertAll(c => c.Box);
    }

    // ---- growing one tree ----

    private sealed class Builder
    {
        private readonly Tree _t;
        private readonly (int X0, int X1, int Top, int Bottom) _trunk;
        private readonly List<Rectangle> _clumps;
        private readonly float _axis, _size, _waist;
        private readonly int _gate;    // the layer of the way through
        private readonly int _base;    // the ground row at the trunk
        private uint _random;

        public Builder((int X0, int X1, int Top, int Bottom) trunk, List<Rectangle> clumps)
        {
            _trunk = trunk;
            _clumps = clumps;
            _axis = (trunk.X0 + trunk.X1 + 1) * 0.5f;
            _random = Mix((uint)(trunk.X0 * 73856093 ^ trunk.Bottom * 19349663 ^ Main.worldID * 83492791));
            _size = Math.Clamp(clumps[0].Width * 0.5f, 8f, 24f);

            var grounds = new List<int>();
            for (int d = 2; d <= 5; d++)
                foreach (int x in new[] { trunk.X0 - d, trunk.X1 + d })
                    grounds.Add(GroundBelow(x, trunk.Bottom - 14));
            grounds.Sort();
            _base = Math.Min(grounds[grounds.Count / 3], trunk.Bottom + 8);

            int depth = World3D.Depth, reach = (int)(_size * 2.4f) + 14;
            int x0 = trunk.X0 - reach, x1 = trunk.X1 + reach, y0 = trunk.Top, y1 = _base + 44;
            foreach (var c in clumps)
            {
                x0 = Math.Min(x0, c.Left - 6);
                x1 = Math.Max(x1, c.Right + 6);
                y0 = Math.Min(y0, c.Top - 8);
            }
            x0 = Math.Max(x0, 0);
            y0 = Math.Max(y0, 0);
            var box = new Rectangle(x0, y0, Math.Min(x1, Main.maxTilesX - 1) - x0 + 1, Math.Min(y1, Main.maxTilesY - 1) - y0 + 1);
            NaturalTile wood = default;
            for (int y = trunk.Bottom; y >= trunk.Top && !(wood.HasTile && IsWood(wood.TileType)); y--)
                wood = Natural3D.At(trunk.X0, y);
            bool mahogany = wood.TileType == TileID.LivingMahogany;
            _t = new Tree
            {
                Box = box, Depth = depth, HomeZ = World3D.Home((int)_axis, _base - 1),
                Wood = mahogany ? TileID.LivingMahogany : TileID.LivingWood,
                Leaves = mahogany ? TileID.LivingMahoganyLeaves : TileID.LeafBlock,
                WoodBits = new UInt128[box.Width * box.Height],
                LeafBits = new UInt128[box.Width * box.Height],
                Roof = new short[box.Width * depth],
                Hollow = new bool[box.Width * box.Height],
                Base = _base,
                RoomHalf = Math.Max(depth / 2 - World3D.RoomZMin, World3D.RoomZMax - depth / 2) + 1,
            };
            float half = (trunk.X1 - trunk.X0 + 1) * 0.5f;
            _waist = Math.Clamp(half * 2f + _size * 0.6f, 13f, 20f);
            _gate = _t.HomeZ + (_t.HomeZ > depth / 2 ? -1 : 1) * Math.Max(12, (int)(_waist * 0.7f));
        }

        // The vanilla layer returns to the middle of the depth under the ground.
        private int HomeAt(int y) => y < _base ? _t.HomeZ : World3D.Home((int)_axis, y);

        // The land's top in a layer.
        private int GroundAt(float x, float z)
            => Relief3D.GroundRow((int)x, Math.Clamp((int)z, 0, _t.Depth - 1), _t.Depth) is >= 0 and int row ? row : GroundBelow((int)x, _base - 24);

        private static int GroundBelow(int x, int y)
        {
            y = Math.Max(y, 0);
            for (int end = y + 48; y < end && !Ground(x, y); y++) { }
            return y;
        }

        private static uint Mix(uint h)
        {
            h ^= h >> 13;
            h *= 0x5bd1e995u;
            return h ^ (h >> 15);
        }

        // Next number of this tree's own sequence, in [lo, hi).
        private float Next(float lo, float hi)
        {
            _random = Mix(_random + 0x9e3779b9u);
            return lo + (hi - lo) * ((_random & 0xFFFF) / 65536f);
        }

        // Smooth value noise in [-1, 1] over (x, y).
        private static float Noise(float x, float y, int seed)
        {
            int ix = (int)MathF.Floor(x), iy = (int)MathF.Floor(y);
            float fx = x - ix, fy = y - iy;
            fx = fx * fx * (3 - 2 * fx);
            fy = fy * fy * (3 - 2 * fy);
            float At(int a, int b) => (Mix(Mix((uint)(a * 7349 + b * 9173 + seed * 11717 + Main.worldID * 331))) & 0xFFFF) / 32767.5f - 1f;
            return MathHelper.Lerp(MathHelper.Lerp(At(ix, iy), At(ix + 1, iy), fx),
                MathHelper.Lerp(At(ix, iy + 1), At(ix + 1, iy + 1), fx), fy);
        }

        // Sets the layers from z0 to z1 (centres inside) of one cell.
        private void Set(UInt128[] bits, int x, int y, float z0, float z1)
        {
            if (!_t.Box.Contains(x, y))
                return;
            int a = Math.Max(3, (int)MathF.Ceiling(z0 - 0.5f)), b = Math.Min(_t.Depth - 4, (int)MathF.Floor(z1 - 0.5f));
            if (b >= a)
                bits[(y - _t.Box.Y) * _t.Box.Width + x - _t.Box.X] |= ((UInt128.One << (b - a + 1)) - 1) << a;
        }

        // An ellipsoid; `rough` wrinkles its surface.
        private void Ball(UInt128[] bits, Vector3 c, float rx, float ry, float rz, float rough = 0f)
        {
            int seed = (int)(c.X * 7 + c.Y * 13 + c.Z * 29);
            for (int y = (int)(c.Y - ry - 1); y <= c.Y + ry + 1; y++)
                for (int x = (int)(c.X - rx - 1); x <= c.X + rx + 1; x++)
                {
                    float u = (x + 0.5f - c.X) / rx, v = (y + 0.5f - c.Y) / ry;
                    float s = 1f - u * u - v * v;
                    if (rough > 0f) s += rough * Noise(x * 0.42f, y * 0.42f, seed);
                    if (s <= 0f)
                        continue;
                    float half = rz * MathF.Sqrt(Math.Min(s, 1f));
                    float near = half, far = half;
                    if (rough > 0f)
                    {
                        near *= 1f + rough * Noise(x * 0.31f, y * 0.31f, seed + 1);
                        far *= 1f + rough * Noise(x * 0.31f, y * 0.31f, seed + 2);
                    }
                    Set(bits, x, y, c.Z - near, c.Z + far);
                }
        }

        // A limb from a to b: thick to thin, lifted by `arch` in the middle, wandering sideways.
        private Vector3 Limb(Vector3 a, Vector3 b, float thick, float thin, float arch, float sag, float wander, float at)
        {
            float length = Vector3.Distance(a, b);
            Vector3 side = new Vector3(-(b.Z - a.Z), 0, b.X - a.X);
            side = side.LengthSquared() > 0.01f ? Vector3.Normalize(side) : Vector3.UnitX;
            float phase = Next(0, MathHelper.TwoPi);
            Vector3 mid = default;
            for (int i = 0, n = (int)(length * 1.6f) + 2; i <= n; i++)
            {
                float f = i / (float)n;
                Vector3 p = Vector3.Lerp(a, b, f);
                p.Y = MathHelper.Lerp(a.Y, b.Y, MathF.Pow(f, sag)) - arch * MathF.Sin(MathF.PI * f);
                p += side * (wander * MathF.Sin(f * MathF.PI * 2f + phase) * MathF.Sin(MathF.PI * f));
                float r = MathHelper.Lerp(thick, thin, f) * (1f + 0.22f * MathF.Sin(f * 17f + phase * 3f)); // knots
                Ball(_t.WoodBits, p, r, r, r);
                if (f <= at) mid = p;
            }
            return mid;
        }

        private static Vector2 Turn(float degrees)
        {
            var (sin, cos) = MathF.SinCos(MathHelper.ToRadians(degrees));
            return new Vector2(cos, sin);
        }

        // As far along `way` as the depth allows.
        private float Fit(float z, float way, float length, float margin)
        {
            float room = way > 0 ? _t.Depth - margin - z : z - margin;
            return MathF.Abs(way) < 0.01f ? length : Math.Min(length, Math.Max(0, room) / MathF.Abs(way));
        }

        private void Pad(Vector3 c, float r, float ry)
        {
            Ball(_t.LeafBits, c, r * 0.75f, ry, r * 0.75f, 0.55f);
            for (int i = 0; i < 6; i++)
            {
                Vector2 way = Turn(i * 60 + Next(0, 60));
                float lr = r * Next(0.38f, 0.55f);
                Ball(_t.LeafBits, c + new Vector3(way.X * r * 0.7f, Next(-ry * 0.6f, ry * 0.5f), way.Y * r * 0.7f),
                    lr, Math.Max(2.2f, ry * 0.75f), lr, 0.55f);
            }
        }

        // The great head of leaves, as deep as it is wide: a core and clumps all around it.
        private void Crown(Rectangle c)
        {
            float cx = c.X + c.Width * 0.5f, cy = c.Y + c.Height * 0.5f, ry = c.Height * 0.5f;
            float r = Math.Min(c.Width * 0.5f, Math.Min(28f, _t.Depth * 0.5f - 8f));
            var centre = new Vector3(cx, cy, _t.HomeZ);
            Ball(_t.LeafBits, centre, r * 0.55f, ry * 0.72f, r * 0.55f, 0.35f);
            float start = Next(0, 360);
            void Ring(int count, float from, float to, float low, float high)
            {
                for (int i = 0; i < count; i++)
                {
                    Vector2 way = Turn(start + i * 360f / count + Next(-13, 13));
                    float lr = r * Next(from, to), out_ = r - lr * Next(0.7f, 1f);
                    Ball(_t.LeafBits, centre + new Vector3(way.X * out_, ry * Next(low, high), way.Y * out_),
                        lr, Math.Min(lr * 0.78f, ry * 0.5f), lr, 0.6f);
                }
                start += 180f / count;
            }
            Ring(8, 0.29f, 0.4f, -0.1f, 0.42f);  // the skirt
            Ring(7, 0.3f, 0.4f, -0.45f, -0.1f);  // the shoulders
            for (int i = 0; i < 4; i++)          // the top
            {
                Vector2 way = Turn(start + i * 90 + Next(-25, 25));
                float lr = r * Next(0.27f, 0.38f), out_ = r * Next(0.15f, 0.45f);
                Ball(_t.LeafBits, centre + new Vector3(way.X * out_, ry * Next(-0.72f, -0.55f), way.Y * out_),
                    lr, Math.Min(lr * 0.85f, ry * 0.42f), lr, 0.6f);
            }
        }

        // The foot of the tree: where a root leaves the trunk, how far it runs, how high and how
        // wide it is where it starts and where it ends, and how much it bends on its way.
        private readonly record struct Root(float Angle, float Length, float High, float Low, float Wide, float Thin, float Bend);

        private void Trunk()
        {
            float half = (_trunk.X1 - _trunk.X0 + 1) * 0.5f, waist = _waist, neck = Math.Max(half + 2f, waist * 0.72f);
            int top = _clumps[0].Y + _clumps[0].Height / 2, home = _t.HomeZ, depth = _t.Depth;
            const int Under = 22;
            Root[] roots = Grown(waist);
            float[] ridge = new float[72]; // the trunk's folds run down into the roots
            for (int i = 0; i < ridge.Length; i++)
                foreach (Root root in roots)
                {
                    float off = MathF.Abs(MathF.IEEERemainder(i * 5f - root.Angle, 360f)) / 15f;
                    ridge[i] = MathF.Max(ridge[i], MathF.Max(0f, 1f - off * off));
                }

            // The vanilla trunk is thinner: a fold leads in to it, instead of a slit one layer wide.
            float Fold(float edge, float dz) => MathHelper.Lerp(edge, half + 1f, MathF.Exp(-dz * dz / 7f));
            for (int y = top; y <= _base + Under; y++)
            {
                float f = Math.Clamp((y - top) / (float)Math.Max(1, _base - 12 - top), 0f, 1f);
                float r = MathHelper.Lerp(neck, waist, f), lean = Noise(y * 0.07f, 0, 17) * 0.8f;
                if (y > _base + 2) // below the ground it narrows again, where the ground is washed away
                    r = MathHelper.Lerp(waist, 2.5f, (y - _base - 2) / (float)(Under - 2));
                int most = (int)(r * 1.2f) + 2, middle = HomeAt(y);
                for (int x = (int)_axis - most; x <= (int)_axis + most; x++)
                    for (int z = middle - most; z <= middle + most; z++)
                    {
                        float dx = x + 0.5f - _axis - lean, dz = z - middle;
                        float angle = MathHelper.ToDegrees(MathF.Atan2(dz, dx)) + 360f;
                        float bark = MathF.Cos(MathHelper.ToRadians(angle) * 11f + y * 0.05f);
                        float edge = r * (0.94f + (0.08f + 0.1f * f) * ridge[(int)(angle / 5f) % 72] + 0.03f * bark);
                        if (dx * dx + dz * dz <= edge * edge && Math.Abs(dx) <= Fold(edge, dz))
                            Wood(x, y, z);
                    }
            }

            // Everything at its foot rises out of the ground: no root ever hangs over a gap.
            int reach = (int)waist + 34;
            for (int x = (int)_axis - reach; x <= (int)_axis + reach; x++)
                for (int z = 0; z < depth; z++)
                {
                    float dx = x + 0.5f - _axis, dz = z - home, far = MathF.Sqrt(dx * dx + dz * dz);
                    float high = 0f, flare = 1f - (far - waist + 1f) / 11f;
                    if (flare > 0f)
                        high = 17f * MathF.Min(flare, 1f) * MathF.Min(flare, 1f);
                    foreach (Root root in roots)
                    {
                        Vector2 way = Turn(root.Angle);
                        float along = dx * way.X + dz * way.Y, u = (along - waist + 4f) / (root.Length - waist + 4f);
                        if (u < 0f || u > 1f)
                            continue;
                        float side = dz * way.X - dx * way.Y - root.Bend * MathF.Sin(u * 4.4f);
                        float wide = MathHelper.Lerp(root.Wide, root.Thin, u) * (1f + 0.12f * MathF.Sin(along * 0.45f + root.Angle));
                        float round = 1f - MathF.Pow(MathF.Abs(side) / wide, 3f);
                        if (round <= 0f)
                            continue;
                        float crest = (root.Low + (root.High - root.Low) * MathF.Pow(1f - u, 1.8f)) * MathF.Pow(round, 0.6f);
                        // Where two of them meet the wood fills the corner.
                        float gap = MathF.Max(0f, 5f - MathF.Abs(crest - high));
                        high = MathF.Max(crest, high) + (high > 0f ? gap * gap * 0.05f : 0f);
                    }
                    if (high < 0.5f || Math.Abs(dx) > Fold(reach, dz))
                        continue;
                    int ground = (int)GroundAt(x, z);
                    // Up the slopes beside the glass a root digs in instead of climbing with them.
                    high = Math.Min(high, Math.Max(6f, ground - _base + 19f - Math.Clamp((far - waist) * 0.4f, 0f, 7f)));
                    for (int y = ground - (int)MathF.Round(high + 0.7f * Noise(x * 0.3f, z * 0.3f, 23)); y <= ground + 2; y++)
                        Wood(x, y, z);
                }

            // The way through: a gate between the roots, beside the vanilla trunk.
            int gate = _gate;
            for (int x = (int)_axis - reach; x <= (int)_axis + reach; x++)
            {
                float middle = gate + 1.3f * MathF.Sin((x - _axis) * 0.13f);
                int floor = (int)GroundAt(x, middle);
                for (int z = (int)middle - 5; z <= (int)middle + 5; z++)
                {
                    float off = MathF.Abs(z + 0.5f - middle) / 4.2f;
                    if (off >= 1f)
                        continue;
                    int tall = (int)MathF.Round(8.5f * MathF.Sqrt(1f - off * off));
                    for (int y = floor - tall; y < floor; y++)
                        if (_t.Box.Contains(x, y))
                            _t.WoodBits[(y - _t.Box.Y) * _t.Box.Width + x - _t.Box.X] &= ~(UInt128.One << z);
                }
            }
        }

        private void Wood(int x, int y, int z)
        {
            if (z >= 0 && z < _t.Depth && _t.Box.Contains(x, y))
                _t.WoodBits[(y - _t.Box.Y) * _t.Box.Width + x - _t.Box.X] |= UInt128.One << z;
        }

        // One great root to either glass, too high to jump, and shorter ones along the way.
        private Root[] Grown(float waist)
        {
            var roots = new List<Root>();
            int open = _gate > _t.HomeZ ? 1 : -1; // the side with the gate has the longer way to the glass
            foreach (int side in new[] { 1, -1 })
            {
                float glass = side > 0 ? _t.Depth - _t.HomeZ : _t.HomeZ;
                roots.Add(new Root(side * (90f + Next(-9, 9)), glass + 12f, 19f, 9f, 6.5f, 4.5f, Next(1.5f, 3f)));
                foreach (float angle in side == open ? new[] { 52f, 128f } : new[] { 30f, 58f, 122f, 150f })
                    roots.Add(new Root(side * (angle + Next(-7, 7)), waist + Next(14, 27), Next(12, 17), 1.5f, Next(4.2f, 5.4f), 2.2f, Next(-3.5f, 3.5f)));
            }
            return roots.ToArray();
        }

        private void Boughs()
        {
            int height = _base - _clumps[0].Bottom;
            if (height < 14)
                return;
            float[] angles = { 68, 248, 115, 295, 90, 270 };
            int count = height >= 30 ? 6 : 4;
            for (int i = 0; i < count; i++)
            {
                Vector2 way = Turn(angles[i] + Next(-16, 16));
                var from = new Vector3(_axis + way.X * _waist * 0.5f, _base - height * (0.5f + 0.45f * (i + Next(0, 0.6f)) / count), _t.HomeZ + way.Y * _waist * 0.5f);
                float length = Fit(from.Z, way.Y, Math.Clamp(_size * Next(0.75f, 1.05f), 11f, 24f), 12);
                var to = from + new Vector3(way.X * length, -Next(3, 7), way.Y * length);
                Limb(from, to, 2.2f, 1.2f, -Next(0.5f, 2f), 1f, 1.5f, 0f);
                Pad(to + new Vector3(0, -1, 0), Next(4.5f, 7f), Next(2.6f, 3.4f));
            }
        }

        public Tree Build()
        {
            for (int i = 0; i < _clumps.Count; i++)
            {
                Rectangle c = _clumps[i];
                if (i == 0)
                    Crown(c);
                else
                    Pad(new Vector3(c.X + c.Width * 0.5f, c.Y + c.Height * 0.5f, _t.HomeZ),
                        Math.Min(c.Width * 0.5f, 10f), c.Height * 0.45f);
            }
            Trunk();
            Boughs();
            Clear();
            return _t;
        }

        // Keeps the middle layer, the room inside the trunk and the way to it as they are.
        private void Clear()
        {
            Rectangle box = _t.Box;
            Array.Fill(_t.Roof, short.MaxValue);
            for (int y = box.Top; y < box.Bottom; y++)
            {
                int row = y; // for Band
                UInt128 Band(int x, int half) => ((UInt128.One << (2 * half + 1)) - 1) << (World3D.Home(x, row) - half);
                for (int x = box.Left; x < box.Right; x++)
                {
                    int i = (y - box.Y) * box.Width + x - box.X;
                    NaturalTile n = Natural3D.At(x, y);
                    UInt128 keep = Band(x, 0);
                    if (n.WallType == WallID.LivingWoodUnsafe && !(n.HasTile && Main.tileSolid[n.TileType] && !Main.tileSolidTop[n.TileType]))
                    {
                        keep |= Band(x, _t.RoomHalf);
                        _t.Hollow[i] = true;
                    }
                    else if (World3D.IsConstructedRoomWall(n.WallType) && !World3D.IsLivingWall(n.WallType))
                        keep = UInt128.MaxValue; // somebody's house
                    if (y >= _base - 10 && !Ground(x, y) && !(n.HasTile && IsWood(n.TileType)))
                        keep |= Band(x, Corridor);
                    _t.WoodBits[i] &= ~keep;
                    _t.LeafBits[i] &= ~keep & ~_t.WoodBits[i];
                    for (UInt128 left = _t.LeafBits[i]; left != 0; left &= left - 1)
                    {
                        int z = (ulong)left != 0 ? System.Numerics.BitOperations.TrailingZeroCount((ulong)left)
                            : 64 + System.Numerics.BitOperations.TrailingZeroCount((ulong)(left >> 64));
                        ref short roof = ref _t.Roof[(x - box.X) * _t.Depth + z];
                        roof = Math.Min(roof, (short)y);
                    }
                }
            }
        }
    }
}

// What the mother trees add to a chunk mesh: light that knows the crown is round,
// leaf tufts standing out of its surface and vines hanging under it. Decoration only.
public sealed partial class Renderer3D
{
    internal sealed partial class ChunkMesh
    {
        internal LivingTree3D.Tree[] Trees; // null away from them
        internal Texture2D Tufts, JungleTufts, Vines, JungleVines;
    }

    // Leaf clumps of vanilla's forest and jungle branch sprites, clear of the wood.
    private static readonly Rectangle[] TuftFrames = { new(8, 14, 20, 23), new(10, 45, 19, 23), new(52, 0, 19, 23) };

    private void ReadTrees(ChunkMesh mesh)
    {
        mesh.Trees = LivingTree3D.Over(mesh.Core);
        if (mesh.Trees == null)
            return;
        mesh.Tufts = BranchSheet(0);
        mesh.JungleTufts = BranchSheet(2) ?? mesh.Tufts;
        mesh.Vines = TryGetTileTextureCached(TileID.Vines, out Texture2D vines) ? vines : null;
        mesh.JungleVines = TryGetTileTextureCached(TileID.JungleVines, out vines) ? vines : mesh.Vines;
    }

    private static Texture2D BranchSheet(int style)
    {
        var asset = TextureAssets.TreeBranch[style];
        try
        {
            if (asset != null && !asset.IsLoaded)
                asset = Main.Assets.Request<Texture2D>(asset.Name, AssetRequestMode.ImmediateLoad);
        }
        catch { return null; } // headless: no asset repository
        return asset?.IsLoaded == true && asset.Value is { IsDisposed: false } tex ? tex : null;
    }

    private static uint TreeHash(int x, int y, int z, int salt)
    {
        uint h = unchecked((uint)(x * 73856093 ^ y * 19349663 ^ z * 83492791 ^ salt * 49979687));
        h ^= h >> 13;
        h *= 0x5bd1e995u;
        return h ^ (h >> 15);
    }

    private static Color TreeVoxel(ChunkMesh mesh, Color lit, ushort type, int tx, int ty, int z,
        byte[] occ, int i, int stepX, int stepY, VoxelLight3D.LightField placedField, out float treeScale)
    {
        bool leaf = type is TileID.LeafBlock or TileID.LivingMahoganyLeaves;
        bool wood = type is TileID.LivingWood or TileID.LivingMahogany;
        float cover = LivingTree3D.Cover(mesh.Trees, tx, ty, z, out int under, out bool open);
        if (!leaf && !(wood && open))
        {
            treeScale = cover > 0 ? 1f - 0.42f * cover : 1f;
            return cover > 0 ? new Color(lit.ToVector3() * treeScale) : lit; // the shade under the crown
        }

        treeScale = 1f;
        float shade = leaf ? MathHelper.Lerp(1f, 0.5f, Math.Clamp(under / 18f, 0f, 1f))
                * (0.86f + TreeHash(tx / 3, ty / 3, z / 3, 1) % 29 * 0.01f)
            : 1f - 0.3f * cover;
        Color baseLight = new Color(mesh.Daylight.ToVector3() * shade);
        float w = placedField != null ? placedField.SampleWeightOrAdjacent(tx, ty, z) : 0f;
        Color light = w > 0f ? placedField.ApplyTo(baseLight, w) : baseLight;
        if (!leaf)
            return light;

        bool jungle = type == TileID.LivingMahoganyLeaves;
        Span<(int Occluder, Vector3 Normal, int Chance, int Nx, int Ny, int Nz)> faces = stackalloc (int, Vector3, int, int, int, int)[]
        {
            (i - stepY, Vector3.Up, 26, 0, -1, 0), (i + stepY, Vector3.Down, 7, 0, 1, 0), (i - 1, Vector3.Forward, 17, 0, 0, -1),
            (i + 1, Vector3.Backward, 17, 0, 0, 1), (i - stepX, Vector3.Left, 20, -1, 0, 0), (i + stepX, Vector3.Right, 20, 1, 0, 0),
        };
        Vector3 centre = new(tx + 0.5f, -ty - 0.5f, z + 0.5f);
        Texture2D tufts = jungle ? mesh.JungleTufts : mesh.Tufts;
        if (tufts != null)
        {
            var tuftBucket = mesh.BucketInfo(Layer.TreeTop, type, tufts, 3000);
            Color tuftScale = new(0.74f, 0.8f, 0.78f);
            for (int face = 0; face < faces.Length; face++)
            {
                uint h = TreeHash(tx, ty, z, face + 2);
                if (occ[faces[face].Occluder] == 0 && h % 100 < faces[face].Chance)
                {
                    int start = tuftBucket.Faces.Count;
                    EmitTuft(tuftBucket.Faces, tufts, centre, faces[face].Normal, h >> 8,
                        new Color(light.ToVector3() * new Vector3(0.74f, 0.8f, 0.78f)), mesh.Depth);
                    tuftBucket.TagUniform(start, tuftScale, VoxelLight3D.PackCell(
                        tx + faces[face].Nx - mesh.Core.Left, ty + faces[face].Ny - mesh.Core.Top, z + faces[face].Nz));
                }
            }
        }
        Texture2D vine = jungle ? mesh.JungleVines : mesh.Vines;
        uint v = TreeHash(tx, ty, z, 9);
        // The middle layer has vanilla's own vines.
        if (vine != null && occ[i + stepY] == 0 && z != mesh.Depth / 2 && v % 100 < 5)
        {
            int length = 2 + (int)((v >> 8) % 6 * ((v >> 16) % 5) / 2); // mostly short, a few long
            var vineBucket = mesh.BucketInfo(Layer.TreeTop, type, vine, 3001);
            for (int k = 1; k <= length; k++)
            {
                if (ty + k < mesh.Padded.Bottom && occ[i + k * stepY] != 0)
                    break;
                uint piece = TreeHash(tx, ty + k, z, 10);
                var frame = k == length ? new Rectangle(18 * (4 + (int)(piece % 2)), 72, 16, 16)
                    : new Rectangle(18 * (int)(piece % 9), 18, 16, 16);
                if (!Fits(vine, frame))
                    break;
                int start = vineBucket.Faces.Count;
                EmitCrossedSprite(vineBucket.Faces, centre.X, -(ty + k) - 1, centre.Z, 1f, 1f, 2, MathHelper.PiOver4,
                    FrameUv(vine, frame), light);
                vineBucket.TagUniform(start, Color.White, VoxelLight3D.PackCell(tx - mesh.Core.Left, ty + k - mesh.Core.Top, z));
            }
        }
        return light;
    }

    // A clump of leaves half out of a face: one sheet facing out, tipped, and one
    // standing across it, which is what breaks the outline.
    private static void EmitTuft(List<VertexPositionColorTexture> bucket, Texture2D tex, Vector3 centre,
        Vector3 normal, uint h, Color light, int depth)
    {
        Rectangle frame = TuftFrames[h % 3];
        if (!Fits(tex, frame))
            return;
        UVRect rect = FrameUv(tex, frame);
        float half = 0.8f + (h >> 3) % 60 * 0.01f, turn = (h >> 9) % 628 * 0.01f;
        Vector3 u = normal.Y != 0 ? Vector3.UnitX : Vector3.Up;
        Vector3 v = Vector3.Cross(normal, u);
        (float sin, float cos) = MathF.SinCos(turn);
        (u, v) = (u * cos + v * sin, v * cos - u * sin);
        void Sheet(Vector3 middle, Vector3 across, Vector3 up)
        {
            Vector3 Point(float a, float b)
            {
                Vector3 p = middle + across * a + up * b;
                p.Z = Math.Clamp(p.Z, 0.1f, depth - 0.1f);
                return p;
            }
            EmitQuad(bucket, Point(-1, -1), Point(1, -1), Point(1, 1), Point(-1, 1),
                Vector2.UnitY, Vector2.One, Vector2.UnitX, Vector2.Zero, light, rect);
        }
        Sheet(centre + normal * 0.75f, u * half, v * half + normal * 0.55f);
        Sheet(centre + normal * 0.7f, u * half, normal * half);
    }
}
