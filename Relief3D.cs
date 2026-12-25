using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace Terrarium3D;

// How the land above the underground goes into the depth. Stretched: every hill and hole of the
// 2D map runs from glass to glass. Round: hills slope down on every side, and holes and caves are
// about as deep as they are wide, each near another part of the depth; or, Centered, all in its middle.
public enum LandShape { Stretched, Round, Centered }

// The round land. The 2D map is a slice that winds through the depth, and each shape in it is
// turned into the 3D one it would be a slice of:
//   - land: a row of a hill is a disc as wide as the row, so narrow tops end near the middle and
//     the flanks come down in front and behind, to the ground the hill stands on;
//   - air under that ground: the balls that fit the 2D opening, so a shaft is a round shaft, a
//     tunnel a tube and a cave mouth a mouth.
// Away from the slice the land also bends: a layer has the height and the cover of a column some
// way to the left or right, so no slope, stripe of ice or stream runs straight from glass to glass.
// The shore of an ocean only bends out into the water, which has no water to spare for the land.
// Buildings keep the stretched land as far as they reach into the depth, blended in.
// It is all worked out once from the original tiles (Natural3D), so no edit reshapes it.
internal static class Relief3D
{
    internal static LandShape Shape { get; private set; } // tests start Stretched

    internal const int NoClaim = -2, Air = -1;

    private const int HoleHalf = 40;    // openings up to twice this wide are holes in the ground
    private const int HillHalf = 45;    // land up to twice this wide is a hill on the ground
    private const int MaxRadius = 44;
    private const int Blend = 16;       // tiles from a kept column to fully round land
    internal const int Widen = 22;       // rows above the surface line where openings start to widen
    private const int NearTop = 14;     // rows under the ground's top where a building keeps the whole column
    private const int GrassRows = 26;   // how far down holes grass grows on bare soil

    // Changes at once. Whoever stands where land closes goes to the middle.
    internal static void SetShape(LandShape shape)
    {
        if (Shape == shape)
            return;
        Shape = shape;
        World3D.NotifyReshaped();
        if (TerrariumSystem.Active3D)
            TerrariumSystem.Player.LeaveRock();
    }

    internal sealed class Plan
    {
        public int Version, Surface, Width, Depth, First, Rows;
        public bool[] Round;        // per column
        public bool[] Sea;          // per column: open water all the way, or the shore beside it
        public bool[] Fixed;        // per column: stretched on every layer (the dungeon's entrance)
        public int Span;            // layers from the slice that a building takes up
        public sbyte[] Bend;        // per column and layer: how far to the side its cover comes from
        public short[] Top;         // first ground row per column and layer
        public sbyte[] Drift;       // per column: how far the 2D map's slice lies from the middle layer
        public short[] High;        // per column: the row in the sky where it is back in the middle
        public int[] Ground, Land;  // per column: the 2D ground, and the same with its holes closed
        public ushort[] Cover, Under; // per column: its top block, and the one below grass
        public ushort[] Fill;       // per cell from row First on: the rock beside an opening + 1, or 0
        // Per column at a hole lined with evil stone: that stone + 1, and the layers it goes from the middle.
        public ushort[] Lining;
        public byte[] Wet;          // per column: how far from the slice a pool up on a hill goes, or 255
        public byte[] Ring;
        // Per cell from row First on: layers the opening reaches from the middle, 0 for rock.
        public byte[] Reach;
        public bool[] Kept;         // per cell: a building is near, so up to Span the stretched rules decide

        public bool Claims(int x, int away) => Round[x] || !Fixed[x] && (Sea[x] || away >= Span);
    }

    private static readonly object Gate = new();
    private static volatile Plan _plan;

    internal static Plan GetPlan(int depth, int surface)
        => Shape == LandShape.Stretched || depth < 60 ? null : Current(depth, surface);

    internal static int DriftFast(Plan p, int tx, int ty, int depth, int surface)
        => Shape != LandShape.Round || p == null || tx < 0 || tx >= p.Width ? 0
            : ty < surface - Widen ? Drift(p, tx, ty)
            : CrimsonVeins3D.Drift(tx, ty, depth, surface);

    internal readonly struct ColumnView
    {
        private readonly Plan _p;
        private readonly int _tx, _ty, _center, _topBase, _surface;
        private readonly NaturalTile _t;
        private readonly byte _reach, _ring;
        private readonly ushort _lining, _besideFill;
        private readonly bool _kept, _living, _solid, _loose, _roundOrSea;
        public readonly bool Active, AtLand;

        public ColumnView(Plan p, int tx, int ty, int surface, in NaturalTile t)
        {
            _p = p; _tx = tx; _ty = ty; _surface = surface; _t = t;
            _center = p.Depth / 2 + Drift(p, tx, ty);
            _topBase = tx * p.Depth;
            AtLand = ty >= p.Land[tx] - 24;
            _roundOrSea = p.Round[tx] || p.Sea[tx];
            Active = _roundOrSea || !p.Fixed[tx];
            if (!Active)
            {
                _reach = 0; _ring = 0; _lining = 0; _besideFill = 0;
                _kept = _living = _solid = _loose = false;
                return;
            }
            int row = ty - p.First;
            int cellIdx = row >= 0 ? tx * p.Rows + row : -1;
            _kept = cellIdx >= 0 && p.Kept[cellIdx];
            _reach = cellIdx >= 0 ? p.Reach[cellIdx] : (byte)0;
            _besideFill = cellIdx >= 0 ? p.Fill[cellIdx] : (ushort)0;
            _lining = p.Lining[tx];
            _ring = p.Ring[tx];
            _living = Living(t);
            _solid = IsSolid(t);
            _loose = ty < p.Ground[tx];
        }

        public int At(int z, bool besideTree = false)
        {
            if (!Active || (!besideTree && _living))
                return NoClaim;
            Plan p = _p;
            int away = Math.Abs(z - _center);
            if ((!_roundOrSea && away < p.Span) || (_kept && away < p.Span))
                return NoClaim;
            int top = p.Top[_topBase + z];
            if (_ty < top)
                return Air;
            bool solid = _solid && !besideTree;
            if (_reach >= away && !besideTree)
                return _loose && solid && away <= 3 ? _t.TileType : Air;
            int from = Math.Clamp(_tx + p.Bend[_topBase + z], 0, p.Width - 1);
            ushort cover = p.Cover[from], under = p.Under[from];
            bool ring = _lining != 0 && away <= _ring;
            if (_ty == top)
                return ring ? _lining - 1 : cover;
            ushort rock = under;
            if (solid && !Building(_t) && !(_ty - top <= 3 && _t.TileType is TileID.Stone or TileID.ClayBlock))
                rock = Soil(_t.TileType);
            else if (!solid && _ty >= p.Land[_tx] && _besideFill > 0)
                rock = (ushort)(_besideFill - 1);
            if (_lining != 0 && !ring && Evil(rock) && _ty < _surface - Widen)
                rock = under;
            // Like in 2D, soil has grass on it where it is open to the air, here on this layer.
            if (rock == under && _ty - top < GrassRows || solid && Soil(_t.TileType) != _t.TileType)
                if (Open(p, _tx, _ty, z, away))
                    return solid && Soil(_t.TileType) != _t.TileType ? _t.TileType : cover;
            return rock;
        }
    }

    // What the round land has in a voxel off the middle: a block type, Air, or NoClaim.
    // `besideTree`: past the surface of the Living Tree the 2D map has there.
    internal static int At(int tx, int ty, int z, int depth, int surface, bool besideTree = false)
    {
        if (Shape == LandShape.Stretched || depth < 60 || ty >= surface + 2)
            return NoClaim;
        return new ColumnView(Current(depth, surface), tx, ty, surface, Natural3D.At(tx, ty)).At(z, besideTree);
    }

    // Over a deep chasm the 2D ground is its far bottom, so its rim counts as sky; not here.
    internal static bool AtLand(int tx, int ty, int depth, int surface)
        => Shape != LandShape.Stretched && depth >= 60 && ty < surface + 2 && ty >= Current(depth, surface).Land[tx] - 24;

    // The first ground row of a layer, or -1 where the stretched land decides.
    internal static int GroundRow(int tx, int z, int depth)
    {
        if (Shape == LandShape.Stretched || depth < 60 || tx < 0 || tx >= Main.maxTilesX)
            return -1;
        Plan p = Current(depth, (int)Main.worldSurface);
        int away = Math.Abs(z - depth / 2 - Drift(p, tx, p.Land[tx]));
        return away >= 2 && p.Claims(tx, away) ? p.Top[tx * depth + z] : -1;
    }

    // Whether a cell of a cave in the 2D map is in the open air on this layer.
    internal static bool Uncovered(int tx, int ty, int z, int depth)
        => ty < GroundRow(tx, z, depth) && Main.tile[tx, ty].WallType == Natural3D.At(tx, ty).WallType;

    // ---- where in the depth ----

    private const int Wander = 44;      // farthest the slice goes from the middle: 4 layers from the glass
    private const float Stride = 62f;   // layers it could move between one side and the next
    private const int Sink = 50;        // rows over which it returns to the middle, underground
    private const int Above = 75, Rise = 25; // and over the land, where the sky islands are
    private const int TreeWander = 22;  // a Living Tree fills much of the depth: this far off it still leaves a way past

    // The 2D map says nothing about the depth of what it shows, so its slice winds through the
    // land: one hill lies near the front glass, the next hole near the back.
    internal static int Drift(int tx, int ty, int depth, int surface)
        => Shape != LandShape.Round || depth < 60 || tx < 0 || tx >= Main.maxTilesX ? 0
            : ty < surface - Widen ? Drift(Current(depth, surface), tx, ty)
            : CrimsonVeins3D.Drift(tx, ty, depth, surface);

    private static int Drift(Plan p, int tx, int ty)
    {
        int most = p.Drift[tx];
        if (most == 0)
            return 0;
        float share = Math.Min((p.Surface - Widen - ty) / (float)Sink, (ty - p.High[tx]) / (float)Math.Clamp(p.Land[tx] - 2 - p.High[tx], 1, Rise));
        return share >= 1f ? most : share <= 0f ? 0 : (int)MathF.Round(most * Smooth(share));
    }

    // A hole keeps its place in the depth, a hill nearly; the slice moves over the flat land between them.
    private static void Winding(Plan p, float[] round)
    {
        static float Side(int knot)
        {
            uint h = unchecked((uint)(knot * 73856093 ^ Main.worldID * 19349663));
            h ^= h >> 13; h *= 0x5bd1e995u; h ^= h >> 15;
            // Alternating halves: never a long stretch on one side.
            float far = 0.45f + 0.55f * (h % 1000) / 1000f;
            return ((knot & 1) == 0 ? far : -far) * ((h >> 12) % 4 == 0 ? 0.25f : 1f);
        }
        int width = p.Width;
        int[] land = p.Land;
        for (int x = 0; x < width; x++)
            p.High[x] = (short)(land[x] - Above);
        // Sky islands are round about the middle, however low they float.
        foreach (var island in SkyIsland3D.All())
            for (int x = Math.Max(0, island.X0); x < Math.Min(width, island.X0 + island.W); x++)
                p.High[x] = (short)Math.Max(p.High[x], Math.Min(island.Y0 + island.H + 1, land[x] - 3));
        if (Shape != LandShape.Round)
            return;
        int[] floor = Slide(Slide(land, HillHalf, highest: false), HillHalf, highest: true);
        // How far the slice may move at a column, how far it could have by there, and the layers
        // it has to lie between to be in the middle at whatever keeps the stretched land.
        float[] turn = new float[width], way = new float[width], low = new float[width], high = new float[width];
        for (int x = 0; x < width; x++)
        {
            bool hole = Math.Abs(p.Ground[x] - land[x]) > 1, hill = floor[x] - land[x] > 4
                || Math.Abs(land[Math.Min(width - 1, x + 4)] - land[Math.Max(0, x - 4)]) > 2;
            turn[x] = hole ? 0.08f : hill ? 0.35f : 0.8f;
        }
        var trees = LivingTree3D.All();
        foreach (var tree in trees)
            for (int x = Math.Max(0, tree.Left); x <= Math.Min(width - 1, tree.Right); x++)
            {
                turn[x] = 0f;
                p.High[x] = Math.Min(p.High[x], (short)(tree.Top - 10 - Rise));
            }
        for (int x = 0; x < width; x++)
        {
            way[x] = x == 0 ? 0f : way[x - 1] + turn[x];
            high[x] = round[x] <= 0f || DungeonEntrance3D.Owns(x) ? 0f : Wander;
            low[x] = -high[x];
        }
        // No column asks for more than the slice can move from the ones beside it.
        void Settle()
        {
            for (int x = 1; x < width; x++)
                (low[x], high[x]) = (MathF.Max(low[x], low[x - 1] - turn[x]), MathF.Min(high[x], high[x - 1] + turn[x]));
            for (int x = width - 2; x >= 0; x--)
                (low[x], high[x]) = (MathF.Max(low[x], low[x + 1] - turn[x + 1]), MathF.Min(high[x], high[x + 1] + turn[x + 1]));
        }
        Settle();
        foreach (var tree in trees)
        {
            int left = Math.Clamp(tree.Left, 0, width - 1), right = Math.Clamp(tree.Right, 0, width - 1);
            float side = Side(tree.Trunk.X0), at = MathF.Sign(side) * MathHelper.Lerp(12f, TreeWander, Math.Abs(side));
            at = Between(at, left);
            for (int x = left; x <= right; x++)
                low[x] = high[x] = at;
            Settle();
        }
        for (int x = 0; x < width; x++)
        {
            int knot = (int)(way[x] / Stride);
            low[x] = high[x] = Between(MathHelper.Lerp(Side(knot), Side(knot + 1), Smooth(way[x] / Stride - knot)) * Wander, x);
        }
        Settle();
        for (int x = 0; x < width; x++)
            p.Drift[x] = round[x] <= 0f ? (sbyte)0 : (sbyte)MathF.Round((low[x] + high[x]) / 2);

        float Between(float side, int x) => low[x] > high[x] ? (low[x] + high[x]) / 2 : Math.Clamp(side, low[x], high[x]);
    }

    // Blocks that hang in the air over the ground.
    private static bool Loose(Plan p, int tx, int ty) => ty < p.Ground[tx];

    // Whether one of the six blocks around a block of land is air.
    private static bool Open(Plan p, int tx, int ty, int z, int away)
    {
        bool Hollow(int x, int y, int from)
        {
            int row = y - p.First;
            return x >= 0 && x < p.Width && row >= 0 && row < p.Rows
                && !p.Kept[x * p.Rows + row] && p.Reach[x * p.Rows + row] >= from;
        }
        bool Below(int x, int layer) => x >= 0 && x < p.Width && layer >= 0 && layer < p.Depth
            && !p.Fixed[x] && p.Top[x * p.Depth + layer] > ty;
        return Hollow(tx - 1, ty, away) || Hollow(tx + 1, ty, away) || Hollow(tx, ty - 1, away) || Hollow(tx, ty + 1, away)
            || Hollow(tx, ty, Math.Max(1, away - 1)) || Below(tx - 1, z) || Below(tx + 1, z) || Below(tx, z - 1) || Below(tx, z + 1);
    }

    // The first ground row under open sky in a layer or the ones beside it, so the lowest of them,
    // or -1 where the 2D map's own light holds.
    internal static int SkyRow(int tx, int z, int depth)
    {
        int row = -1;
        for (int x = tx - 1; x <= tx + 1; x++)
            for (int l = Math.Max(0, z - 1); l <= Math.Min(depth - 1, z + 1); l++)
                row = Math.Max(row, GroundRow(x, l, depth));
        return row;
    }

    private static ushort Soil(ushort type) => type switch
    {
        TileID.Grass or TileID.CorruptGrass or TileID.CrimsonGrass or TileID.HallowedGrass => TileID.Dirt,
        TileID.JungleGrass or TileID.MushroomGrass => TileID.Mud,
        _ => type,
    };

    private static bool LivingTree(ushort type)
        => type is TileID.LeafBlock or TileID.LivingMahoganyLeaves or TileID.LivingWood or TileID.LivingMahogany;

    private static bool Living(NaturalTile t)
        => t.HasTile && LivingTree(t.TileType) || t.WallType == WallID.LivingWoodUnsafe;

    private static bool IsSolid(NaturalTile t)
        => t.HasTile && t.TileType < Main.tileSolid.Length && t.TileType < Main.tileSolidTop.Length
            && Main.tileSolid[t.TileType] && !Main.tileSolidTop[t.TileType];

    private static Plan Current(int depth, int surface)
    {
        Natural3D.Ensure();
        Plan p = _plan;
        if (Fits(p, depth, surface))
            return p;
        lock (Gate)
        {
            p = _plan;
            return Fits(p, depth, surface) ? p : _plan = Build(depth, surface);
        }
    }

    private static bool Fits(Plan p, int depth, int surface)
        => p != null && p.Version == Natural3D.Version && p.Depth == depth && p.Surface == surface && p.Width == Main.maxTilesX
            && p.Span == World3D.RoomDepth / 2 + 3;

    private static Plan Build(int depth, int surface)
    {
        int width = Main.maxTilesX, bottom = Math.Min(Main.maxTilesY, surface + 2);
        var ground = new int[width];
        int first = bottom - 1;
        for (int x = 0; x < width; x++)
            ground[x] = Math.Min(Natural3D.GroundTop(x), bottom - 1);
        UnderTrees(ground);
        var below = (int[])ground.Clone(); // the ground under land that a tunnel cuts off
        Undermined(ground);
        foreach (int row in ground)
            first = Math.Min(first, row);
        first = Math.Max(0, first - 12);
        var p = new Plan
        {
            Version = Natural3D.Version, Surface = surface, Width = width, Depth = depth,
            First = first, Rows = bottom - first,
            Round = new bool[width], Top = new short[width * depth],
            Cover = new ushort[width], Under = new ushort[width], Reach = new byte[width * (bottom - first)],
            // Rows count down, so the highest ground is the smallest row.
            Ground = ground, Land = Slide(Slide(ground, HoleHalf, highest: true), HoleHalf, highest: false),
            Fill = new ushort[width * (bottom - first)], Drift = new sbyte[width], High = new short[width], Lining = new ushort[width], Ring = new byte[width],
            Wet = new byte[width], Sea = new bool[width], Fixed = new bool[width], Span = World3D.RoomDepth / 2 + 3, Bend = new sbyte[width * depth],
            Kept = new bool[width * (bottom - first)],
        };
        var (west, east) = Shores(ground);
        for (int x = 0; x < width; x++)
            (p.Sea[x], p.Fixed[x]) = (x < west || x > east, DungeonEntrance3D.Owns(x));
        float[] round = RoundShare(p, ground, surface);
        for (int x = 0; x < width; x++)
            p.Round[x] = round[x] > 0f;
        Winding(p, round);
        Covers(p);
        Tops(p, ground, below, round);
        Openings(p, ground, round);
        Pools(p);
        Rocks(p);
        return p;
    }

    // The land a Living Tree stands on, not its crown.
    private static void UnderTrees(int[] ground)
    {
        for (int x = 0; x < ground.Length; x++)
            if (Living(Natural3D.At(x, ground[x])))
                for (int y = ground[x]; y < Main.maxTilesY; y++)
                    if (Natural3D.At(x, y) is var t && IsSolid(t) && !Living(t) && Rock(t.TileType))
                    {
                        ground[x] = Math.Min(y, (int)Main.worldSurface);
                        break;
                    }
        foreach (var tree in LivingTree3D.All())
        {
            int left = Math.Max(0, tree.Trunk.X0 - 4), right = Math.Min(ground.Length - 1, tree.Trunk.X1 + 4);
            for (int x = left + 1; x < right; x++)
                ground[x] = (int)MathF.Round(MathHelper.Lerp(ground[left], ground[right], (x - left) / (float)(right - left)));
        }
    }

    // Land cut off from the ground by a tunnel under it still is land, not something in the air.
    private static void Undermined(int[] ground)
    {
        const int Above = 60, Gap = 20, Enough = 60;
        int width = ground.Length;
        var found = (int[])ground.Clone();
        var seen = new HashSet<(int X, int Y)>();
        var next = new Stack<(int X, int Y)>();
        var piece = new List<(int X, int Y)>();
        bool Hangs(int x, int y) => x >= 0 && x < width && y >= Math.Max(0, ground[x] - Above) && y < ground[x]
            && Natural3D.At(x, y) is var t && IsSolid(t) && Rock(t.TileType);
        for (int x = 0; x < width; x++)
            for (int y = Math.Max(0, ground[x] - Gap); y < ground[x]; y++)
            {
                if (!Hangs(x, y) || !seen.Add((x, y)))
                    continue;
                piece.Clear();
                next.Push((x, y));
                while (next.TryPop(out var at))
                {
                    piece.Add(at);
                    foreach (var to in new[] { (at.X - 1, at.Y), (at.X + 1, at.Y), (at.X, at.Y - 1), (at.X, at.Y + 1) })
                        if (Hangs(to.Item1, to.Item2) && seen.Add(to))
                            next.Push(to);
                }
                if (piece.Count >= Enough)
                    foreach (var at in piece)
                        found[at.X] = Math.Min(found[at.X], at.Y);
            }
        found.CopyTo(ground, 0);
    }

    // Plain land, not ore or anything built or grown.
    private static bool Rock(ushort type)
        => !TileID.Sets.Ore[type] && !World3D.IsStructuralTile(type) && !LivingTree(type)
            && type is not (TileID.Cloud or TileID.RainCloud or TileID.SnowCloud);

    private static bool Evil(ushort type) => type is TileID.Ebonstone or TileID.Crimstone;

    // What the land is covered with. A hole, its lining and stray rock take it from the land beside them.
    private static void Covers(Plan p)
    {
        var own = new int[p.Width];
        for (int x = 0; x < p.Width; x++)
        {
            NaturalTile top = Natural3D.At(x, p.Ground[x]);
            own[x] = IsSolid(top) && !IsSolid(Natural3D.At(x, p.Ground[x] - 1)) && Rock(top.TileType) && p.Ground[x] <= p.Land[x] + 2 && !Evil(top.TileType)
                && top.TileType is not (TileID.Stone or TileID.ClayBlock) ? top.TileType : -1;
        }
        for (int x = 0; x < p.Width; x++)
        {
            int type = -1;
            for (int d = 0; d <= HoleHalf && type < 0; d++)
                type = Math.Max(x - d >= 0 ? own[x - d] : -1, x + d < p.Width ? own[x + d] : -1);
            if (type < 0)
                type = Natural3D.At(x, p.Ground[x]) is var t && IsSolid(t) ? t.TileType : TileID.Dirt;
            p.Cover[x] = (ushort)type;
            p.Under[x] = Soil(p.Cover[x]);
        }
    }

    // The rock beside every opening, and the evil stone around the holes in the ground.
    private static void Rocks(Plan p)
    {
        const int Lined = 18, Lip = 7;
        Parallel.For(0, p.Rows, r =>
        {
            int y = p.First + r, last = -1000;
            ushort type = 0;
            void Look(int x)
            {
                NaturalTile t = Natural3D.At(x, y);
                if (IsSolid(t))
                {
                    if (Rock(t.TileType) && t.TileType != TileID.ClayBlock)
                        (type, last) = ((ushort)(Soil(t.TileType) + 1), x);
                }
                else if (Math.Abs(x - last) <= MaxRadius && (p.Fill[x * p.Rows + r] == 0 || Math.Abs(x - last) < Math.Abs(x - _side[x])))
                    (p.Fill[x * p.Rows + r], _side[x]) = (type, last);
            }
            _side ??= Array.Empty<int>();
            if (_side.Length != p.Width) _side = new int[p.Width];
            for (int x = 0; x < p.Width; x++) Look(x);
            last = -1000;
            for (int x = p.Width - 1; x >= 0; x--) Look(x);
        });
        for (int hole = 0; hole < p.Width; hole++)
        {
            if (p.Ground[hole] <= p.Land[hole] + 2)
                continue;
            int at = hole * p.Rows + Math.Min(p.Rows - 1, p.Land[hole] + 4 - p.First);
            if (p.Fill[at] == 0 || !Evil((ushort)(p.Fill[at] - 1)) || p.Kept[at])
                continue;
            for (int x = Math.Max(0, hole - Lined); x <= Math.Min(p.Width - 1, hole + Lined); x++)
            {
                p.Lining[x] = p.Fill[at];
                if (Math.Abs(x - hole) <= Lip)
                    p.Ring[x] = Math.Max(p.Ring[x], (byte)Math.Clamp(p.Reach[at] + 5 - Math.Abs(x - hole) / 2, 0, 200));
            }
        }
    }

    [ThreadStatic] private static int[] _side;

    // ---- what stays stretched ----

    private static bool Built(int x, int y)
    {
        NaturalTile t = Natural3D.At(x, y);
        return !Living(t) && (World3D.IsRoomWallTile(x, y) || t.HasTile && World3D.IsStructuralTile(t.TileType) && !TileID.Sets.Ore[t.TileType]
                && t.TileType is not (TileID.Pots or TileID.Heart or TileID.ManaCrystal or TileID.Cloud or TileID.RainCloud));
    }

    // A block of a building, which ends where the building does.
    private static bool Building(NaturalTile t)
        => t.HasTile && World3D.IsStructuralTile(t.TileType) && !TileID.Sets.Ore[t.TileType];

    // The first and the last column that are neither ocean nor its shore.
    private static (int West, int East) Shores(int[] ground)
    {
        const int Shore = 10, Edge = 60; // beaches lie within the outer sixth; the edge itself may be bare
        int width = ground.Length, west = 0, east = width - 1;
        for (int x = 0, dry = 0; x < width / 6 && dry < Edge; x++, dry++)
            if (WaterRow(x, ground[x]) >= 0) (west, dry) = (x + Shore, west == 0 ? 0 : Edge - Shore);
        for (int x = width - 1, dry = 0; x > width - width / 6 && dry < Edge; x--, dry++)
            if (WaterRow(x, ground[x]) >= 0) (east, dry) = (x - Shore, east == width - 1 ? 0 : Edge - Shore);
        return (west, east);
    }

    // 0 at oceans and buildings, 1 a little away from them.
    private static float[] RoundShare(Plan p, int[] ground, int surface)
    {
        int width = ground.Length;
        var away = new int[width];
        Parallel.For(0, width, x =>
        {
            bool kept = p.Sea[x] || p.Fixed[x];
            for (int y = Math.Max(0, ground[x] - 6); !kept && y < Math.Min(ground[x] + NearTop, surface + 2); y++)
                kept = Built(x, y);
            away[x] = kept ? 0 : width;
        });
        for (int x = 1; x < width; x++)
            away[x] = Math.Min(away[x], away[x - 1] + 1);
        for (int x = width - 2; x >= 0; x--)
            away[x] = Math.Min(away[x], away[x + 1] + 1);
        var share = new float[width];
        for (int x = 0; x < width; x++)
            share[x] = Smooth(Math.Clamp((away[x] - 2) / (float)Blend, 0f, 1f));
        return share;
    }

    private static float Smooth(float t) => t * t * (3f - 2f * t);

    // ---- the land ----

    // Smooth noise keeps to the middle of its range: 0..1 to about -1..1.
    private static float Spread(float noise) => Math.Clamp((noise - 0.5f) * 3f, -1f, 1f);

    private const float Swing = 34f, Patch = 26f; // tiles the land bends to either side, and its cover on top

    private static void Tops(Plan p, int[] ground, int[] below, float[] round)
    {
        int width = p.Width, depth = p.Depth, home = depth / 2;
        int[] land = p.Land;
        int[] floor = Slide(Slide(land, HillHalf, highest: false), HillHalf, highest: true);
        var flat = new float[width];
        for (int x = 0; x < width; x++)
        {
            float sum = 0;
            int n = 0;
            for (int i = Math.Max(0, x - 9); i <= Math.Min(width - 1, x + 9); i++, n++)
                sum += Math.Max(floor[i], below[i] > ground[i] ? below[i] : 0);
            flat[x] = Math.Max(land[x], sum / n);
        }
        // How far each row of the hill over a column reaches, from its top down.
        var reaches = new float[width][];
        Parallel.For(0, width, x =>
        {
            int rows = p.Fixed[x] ? 0 : Math.Max(0, (int)flat[x] - land[x]);
            var reach = reaches[x] = new float[rows];
            bool shelf = below[x] > ground[x]; // land over a gap says how high it is, not how deep: a mound as deep as it is high
            int left = 1, right = 1;
            for (int r = 0; r < rows; r++)
            {
                int y = land[x] + r;
                while (left <= MaxRadius && x - left >= 0 && land[x - left] <= y) left++;
                while (right <= MaxRadius && x + right < width && land[x + right] <= y) right++;
                float near = Math.Min(left, right) - 0.5f, radius = (Math.Min(left, MaxRadius) + Math.Min(right, MaxRadius) - 1) * 0.5f;
                if (Math.Max(left, right) > MaxRadius) // open on one side only: the end of something longer
                    radius = MaxRadius;
                float value = near > MaxRadius ? depth : 1.15f * MathF.Sqrt(Math.Max(0f, near * (2f * radius - near)));
                if (shelf)
                {
                    float end = Math.Min(1f, near / 30f);
                    value = Math.Min(value, (8f + 1.1f * rows) * (0.7f + 0.5f * r / rows) * MathF.Sqrt(end * (2f - end)));
                }
                reach[r] = r > 0 ? Math.Max(reach[r - 1], value) : value;
            }
        });
        var (high, wide) = Dams(p, ground, flat, reaches);
        Parallel.For(0, width, x =>
        {
            if (p.Fixed[x])
                return;
            for (int z = 0; z < depth; z++)
            {
                int slice = home + Drift(p, x, land[x]), away = Math.Abs(z - slice);
                float side = z < slice ? 0f : 311.7f;
                float bend = 1f + 0.5f * (World3D.SmoothNoise(x * 0.07f + side, 3.3f, z * 0.07f) - 0.5f);
                float roll = Math.Clamp((away - 3) / 12f, 0f, 1f)
                    * (6f * (World3D.SmoothNoise(x * 0.045f + side, 9.1f, z * 0.05f) - 0.5f)
                        + 2.5f * (World3D.SmoothNoise(x * 0.13f, 5.7f, z * 0.14f) - 0.5f));
                // The column this layer is like, and the one it has its cover from. Its patches are smaller.
                float far = Smooth(Math.Clamp((away - 3) / 18f, 0f, 1f));
                float sway = Swing * Spread(World3D.SmoothNoise(x * 0.024f + side, 21.7f, z * 0.05f));
                float patch = Patch * Spread(World3D.SmoothNoise(x * 0.06f + side, 33.1f, z * 0.1f));
                p.Bend[x * depth + z] = (sbyte)MathF.Round((sway + patch) * far);
                int like = x + (int)MathF.Round(sway * far);
                if (p.Sea[x])
                {
                    // Toward the land, so the shore has bays and headlands. No lower than in 2D: water fills only that.
                    like = Math.Clamp(x + (int)MathF.Round((x < width / 2 ? 1 : -1) * Math.Abs(sway) * 1.3f * far), 0, width - 1);
                    int bed = ground[x] - (int)MathF.Round(Math.Abs(roll) * 0.6f);
                    p.Top[x * depth + z] = (short)(ground[x] >= p.First + p.Rows - 1 ? p.First + p.Rows : Math.Max(1, Math.Min(bed, ground[like])));
                    continue;
                }
                if (like < 0 || like >= width || p.Sea[like] || p.Fixed[like])
                    like = x;
                float[] reach = reaches[like];
                float top = flat[like] + roll;
                for (int r = 0; r < reach.Length && land[like] + r < top; r++)
                    if (reach[r] * bend >= away - 1)
                        top = land[like] + r;
                // Past the end of a building its columns are land like any other.
                float share = Math.Max(round[x], Smooth(Math.Clamp((away - p.Span) / (float)Blend, 0f, 1f)));
                top = ground[x] + (top - ground[x]) * share;
                p.Top[x * depth + z] = (short)Math.Clamp((int)MathF.Round(away <= wide[x] ? Math.Min(top, high[x]) : top), 1, p.First + p.Rows - 1);
            }
        });
    }

    // A pool is about as deep as it is wide, and round it the land is at least as high as the water:
    // `High` as far as `Wide` from the slice. Beside a building it goes on to the building's end.
    private static (int[] High, int[] Wide) Dams(Plan p, int[] ground, float[] flat, float[][] reaches)
    {
        const int Bank = 5;
        int width = ground.Length;
        int[] high = new int[width], wide = new int[width], water = new int[width];
        Array.Fill(high, int.MaxValue);
        Array.Fill(p.Wet, byte.MaxValue);
        for (int x = 0; x < width; x++)
            water[x] = p.Sea[x] || p.Fixed[x] ? -1 : WaterRow(x, ground[x]);
        bool Up(int x) => flat[x] - water[x] >= 4 && reaches[x].Length > 0;
        for (int from = 0, to; from < width; from = water[from] < 0 ? from + 1 : to)
        {
            to = from;
            if (water[from] < 0)
                continue;
            bool up = Up(from);
            // Water running down a hill is up on it only as far as its foot.
            for (; to < width && water[to] >= 0 && Up(to) == up; to++) { }
            float half = (to - from) * 0.5f;
            for (int x = from; x < to; x++)
            {
                float near = Math.Min(x - from, to - 1 - x) + 0.5f, length = 1.2f * MathF.Sqrt(near * (2f * half - near));
                // Up on a hill it is no longer than the hill.
                p.Wet[x] = (byte)Math.Clamp(up ? Math.Min(0.6f * reaches[x][0], length) : length, 2f, 40f);
                for (int i = Math.Max(0, x - Bank); i <= Math.Min(width - 1, x + Bank); i++)
                    (high[i], wide[i]) = (Math.Min(high[i], water[x]), Math.Max(wide[i], (p.Round[x] ? p.Wet[x] : Math.Max(p.Wet[x], p.Span)) + 3));
            }
        }
        return (high, wide);
    }

    // The top row of the water standing on the ground of a column, or -1.
    private static int WaterRow(int x, int ground)
    {
        int water = -1;
        for (int y = ground - 1; y >= 0 && Natural3D.At(x, y).LiquidAmount > 0; y--)
            water = y;
        return water;
    }

    // The basins of those pools: deepest where the 2D map shows them.
    private static void Pools(Plan p)
    {
        for (int x = 0; x < p.Width; x++)
        {
            if (p.Wet[x] == byte.MaxValue)
                continue;
            int water = WaterRow(x, p.Ground[x]);
            for (int y = Math.Max(water, p.First); y < p.Ground[x]; y++)
            {
                float down = (y - water) / (float)(p.Ground[x] - water);
                p.Reach[x * p.Rows + y - p.First] = (byte)Math.Max(2f, p.Wet[x] * MathF.Sqrt(1f - down * down));
            }
        }
    }

    // Whether the liquid the 2D map has here ends before this layer: it is over the land of this
    // layer, off a ledge or beside a hill with a cave in it, or past the end of a pool up on a hill.
    internal static bool Dry(int tx, int ty, int z, int depth)
    {
        if (Shape == LandShape.Stretched || depth < 60 || tx < 0 || tx >= Main.maxTilesX)
            return false;
        Plan p = Current(depth, (int)Main.worldSurface);
        int away = Math.Abs(z - depth / 2 - Drift(p, tx, ty));
        return away > 2 && !p.Sea[tx] && p.Claims(tx, away) && (ty < p.Top[tx * depth + z] || ty < p.Ground[tx] && away > p.Wet[tx]);
    }

    private static int[] Slide(int[] rows, int half, bool highest)
    {
        // A window's minimum: van Herk's two running minimums.
        int n = rows.Length, size = 2 * half + 1, sign = highest ? 1 : -1, padded = n + 2 * half;
        padded += (size - padded % size) % size;
        var a = new int[padded];
        for (int i = 0; i < padded; i++)
            a[i] = sign * rows[Math.Clamp(i - half, 0, n - 1)];
        int[] from = (int[])a.Clone(), to = (int[])a.Clone();
        for (int i = 1; i < padded; i++)
            if (i % size != 0) from[i] = Math.Min(from[i - 1], a[i]);
        for (int i = padded - 2; i >= 0; i--)
            if ((i + 1) % size != 0) to[i] = Math.Min(to[i + 1], a[i]);
        var result = new int[n];
        for (int i = 0; i < n; i++)
            result[i] = sign * Math.Min(to[i], from[i + size - 1]);
        return result;
    }

    // ---- the openings ----

    private static void Openings(Plan p, int[] ground, float[] round)
    {
        int width = p.Width, rows = p.Rows + MaxRadius; // rock below shapes the openings above it
        float far = MaxRadius * MaxRadius;
        var field = new float[width * rows];
        Parallel.For(0, width, x =>
        {
            for (int r = 0; r < rows; r++)
            {
                int y = p.First + r;
                field[x * rows + r] = y >= Main.maxTilesY || y >= ground[x] && IsSolid(Natural3D.At(x, y)) ? 0f : 1e6f;
            }
        });
        Transform(field, width, rows);          // squared distance to rock
        for (int i = 0; i < field.Length; i++)
            field[i] = field[i] <= 0f ? 1e6f : -Math.Min(field[i], far);
        Transform(field, width, rows);          // minus the square of how far a ball sticks out here
        bool[] kept = p.Kept;
        Parallel.For(0, width, x =>
        {
            for (int r = 0; r < p.Rows; r++)
            {
                int y = p.First + r;
                kept[x * p.Rows + r] = y >= ground[x] + NearTop && Built(x, y);
            }
        });
        Grow(kept, width, p.Rows, 9, 7);
        Parallel.For(0, width, x =>
        {
            for (int r = 0; r < p.Rows; r++)
            {
                int i = x * p.Rows + r, y = p.First + r;
                if (y >= ground[x] && IsSolid(Natural3D.At(x, y)))
                    continue;
                float ball = MathF.Sqrt(Math.Max(1f, -field[x * rows + r]));
                float bend = 1f + 0.45f * (World3D.SmoothNoise(x * 0.11f, y * 0.11f, 7.7f) - 0.5f);
                float reach = 1.5f + 1.3f * ball * bend;
                // The caves below the surface line open far wider: widen towards them.
                float deep = Smooth(Math.Clamp((y - (p.Surface - Widen)) / 24f, 0f, 1f));
                if (y >= ground[x])
                    reach += Math.Max(0f, World3D.UndergroundHalfSpan + 6 - reach) * deep;
                // Nothing opens past the end of a building, so its rooms stay closed there.
                reach = kept[i] ? Math.Min(reach, p.Span - 1)
                    : y >= ground[x] && round[x] < 1f ? Math.Max(reach, Math.Min(reach / Math.Max(0.05f, round[x]), p.Span - 1)) : reach;
                p.Reach[i] = (byte)Math.Clamp((int)reach, 2, 200);
            }
        });
    }

    private static void Grow(bool[] cells, int width, int rows, int dx, int dy)
    {
        var tall = new bool[cells.Length];
        for (int x = 0; x < width; x++)
            for (int r = 0; r < rows; r++)
                if (cells[x * rows + r])
                    for (int k = Math.Max(0, r - dy); k <= Math.Min(rows - 1, r + dy); k++)
                        tall[x * rows + k] = true;
        for (int x = 0; x < width; x++)
            for (int r = 0; r < rows; r++)
                if (tall[x * rows + r])
                    for (int k = Math.Max(0, x - dx); k <= Math.Min(width - 1, x + dx); k++)
                        cells[k * rows + r] = true;
    }

    // Per cell the smallest of value + squared distance over all cells (Felzenszwalb).
    private static void Transform(float[] field, int width, int rows)
    {
        Parallel.For(0, width, () => new Line(rows), (x, _, line) =>
        {
            line.Run(field, x * rows, 1);
            return line;
        }, _ => { });
        Parallel.For(0, rows, () => new Line(width), (r, _, line) =>
        {
            line.Run(field, r, rows);
            return line;
        }, _ => { });
    }

    private sealed class Line(int n)
    {
        private readonly float[] _in = new float[n];
        private readonly double[] _from = new double[n + 1];
        private readonly int[] _best = new int[n];

        public void Run(float[] field, int start, int step)
        {
            for (int i = 0; i < n; i++)
                _in[i] = field[start + i * step];
            int k = 0;
            _best[0] = 0;
            _from[0] = double.NegativeInfinity;
            _from[1] = double.PositiveInfinity;
            for (int q = 1; q < n; q++)
            {
                double at;
                while (true)
                {
                    int v = _best[k];
                    at = (_in[q] - (double)_in[v] + (double)q * q - (double)v * v) / (2.0 * (q - v));
                    if (at > _from[k])
                        break;
                    k--;
                }
                _best[++k] = q;
                _from[k] = at;
                _from[k + 1] = double.PositiveInfinity;
            }
            k = 0;
            for (int q = 0; q < n; q++)
            {
                while (_from[k + 1] < q)
                    k++;
                field[start + q * step] = _in[_best[k]] + (float)(q - _best[k]) * (q - _best[k]);
            }
        }
    }
}
