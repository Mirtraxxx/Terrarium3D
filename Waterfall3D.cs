using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReLogic.Content;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.ModLoader;

namespace Terrarium3D;

// Vanilla's WaterfallManager in 3D: the falls out of half bricks and the curtains under rain and
// snow clouds. It only reads the world. The middle layer walks vanilla's own path; the water gets
// thickness over the layers beside it.
//
// Geometry is cached per 16-column strip of the window around the player. A strip is rebuilt when
// an edit touches it or when the one-strip-per-frame sweep finds its tiles changed, and the meshes
// are recomposed from the strips. A frame without changes only hashes one strip.
public static class Waterfall3D
{
    internal const int RadiusX = 180, RadiusY = 112, StripWidth = 16;
    private const int RowStep = 32, Reach = 100; // vanilla's longest fall
    internal const int SliceSpacing = 3;         // rain curtains: one plane every so many tiles
    internal const int Rain = -1, Snow = -2;     // materials; 0 and up are vanilla waterfall styles
    private const float Inset = 0.1f;            // the outer layers end inside their voxels
    // A sightline crosses several rain planes, where vanilla draws one curtain: each is fainter.
    private const float PlaneAlpha = 0.65f;

    // ---- vanilla's walk ----

    // One SpriteBatch.Draw of vanilla's waterfall; Source.X is the position inside one animation frame.
    internal struct Sprite
    {
        public int Tx, Ty;   // the step that drew it
        public float X, Y;   // world pixels
        public Rectangle Source;
        public bool Flip;
        public float Alpha;
        public int Style;
        public int Flow; // the way the water leaves this tile sideways, 0: down
    }

    internal struct Step
    {
        public int X, Y, First; // tile and index of its first sprite
        public int Dir;
    }

    internal sealed class Path
    {
        public readonly List<Sprite> Sprites = new();
        public readonly List<Step> Steps = new();
        public int Max;  // vanilla's length limit
        public int Dir;  // last sideways direction

        public void Clear()
        {
            Sprites.Clear();
            Steps.Clear();
            Dir = 0;
        }
    }

    internal static int MaxFall => (int)(75f * Main.gfxQuality) + 25;
    internal static int RainLength => MaxFall / 4;
    internal static int SnowLength => MaxFall / 2;

    // FindWaterfalls' rule for a half brick with liquid spilling past it. Type is 0, 1, 14 or 25.
    internal static bool IsSource(int x, int y, out int type)
    {
        type = 0;
        if (x < 2 || x >= Main.maxTilesX - 2 || y < 1 || y >= Main.maxTilesY - 2)
            return false;
        Tile tile = Main.tile[x, y];
        if (!tile.HasTile || !tile.IsHalfBlock)
            return false;
        Tile above = Main.tile[x, y - 1];
        if (above.LiquidAmount >= 16 && !WorldGen.SolidTile(above))
            return false;
        Tile left = Main.tile[x - 1, y], right = Main.tile[x + 1, y];
        if (left.LiquidAmount <= 160 && right.LiquidAmount <= 160)
            return false;
        if (!Open(left) && !Open(right))
            return false;
        type = Is(above, LiquidID.Lava) || Is(right, LiquidID.Lava) || Is(left, LiquidID.Lava) ? 1
            : Is(above, LiquidID.Honey) || Is(right, LiquidID.Honey) || Is(left, LiquidID.Honey) ? 14
            : Is(above, LiquidID.Shimmer) || Is(right, LiquidID.Shimmer) || Is(left, LiquidID.Shimmer) ? 25 : 0;
        return true;

        static bool Open(Tile t) => t.LiquidAmount == 0 && !WorldGen.SolidTile(t) && t.Slope == 0;
        static bool Is(Tile t, int liquid) => t.LiquidType == liquid;
    }

    // WaterfallManager.DrawWaterfall for one source, recording instead of drawing. The variable
    // names follow the decompiled code so the two can be compared.
    internal static void Walk(int x, int y, int style, Path path)
    {
        path.Clear();
        int num11 = 0, num14 = 0, num15 = 0, num16 = 0, num17 = 0, num18 = 0, num19 = 0, num29 = 0;
        int num21 = MaxFall;
        bool tileSolid546 = Main.tileSolid[546];
        Main.tileSolid[546] = false;
        try
        {
            for (int k = 0; k < num21 && num29 < 2; k++)
            {
                if (x < 2 || x >= Main.maxTilesX - 2 || y < 1 || y >= Main.maxTilesY - 2)
                    break;
                Tile tile2 = Main.tile[x, y];
                if (tile2.HasUnactuatedTile && Main.tileSolid[tile2.TileType] && !Main.tileSolidTop[tile2.TileType]
                    && !TileID.Sets.Platforms[tile2.TileType] && tile2.BlockType == BlockType.Solid)
                    break;
                Tile tile4 = Main.tile[x - 1, y], tile6 = Main.tile[x, y + 1], tile8 = Main.tile[x + 1, y];
                if (WorldGen.SolidTile(tile6) && !tile2.IsHalfBlock)
                    num11 = 8;
                else if (num15 != 0)
                    num11 = 0;
                int num30 = 0, num31 = num17, num32 = 0, num33 = 0;
                bool flag2 = false;
                if (tile6.TopSlope && !tile2.IsHalfBlock && tile6.TileType != TileID.Platforms)
                {
                    flag2 = true;
                    num30 = num32 = num16 = num17 = (int)tile6.Slope == 1 ? 1 : -1;
                    num33 = 1;
                }
                else if ((!WorldGen.SolidTile(tile6) && !tile6.BottomSlope && !tile2.IsHalfBlock)
                    || (!tile6.HasTile && !tile2.IsHalfBlock))
                {
                    num29 = 0;
                    num33 = 1;
                }
                else if ((WorldGen.SolidTile(tile4) || tile4.TopSlope || tile4.LiquidAmount > 0)
                    && !WorldGen.SolidTile(tile8) && tile8.LiquidAmount == 0)
                {
                    if (num16 == -1)
                        num29++;
                    num32 = 1;
                    num16 = 1;
                }
                else if ((WorldGen.SolidTile(tile8) || tile8.TopSlope || tile8.LiquidAmount > 0)
                    && !WorldGen.SolidTile(tile4) && tile4.LiquidAmount == 0)
                {
                    if (num16 == 1)
                        num29++;
                    num32 = -1;
                    num16 = -1;
                }
                else if (((!WorldGen.SolidTile(tile8) && !tile2.TopSlope) || tile8.LiquidAmount == 0)
                    && !WorldGen.SolidTile(tile4) && !tile2.TopSlope && tile4.LiquidAmount == 0)
                {
                    num32 = num16;
                }
                else
                {
                    num29++;
                }
                if (num29 >= 2)
                {
                    num16 *= -1;
                    num32 *= -1;
                }
                int num34 = -1;
                if (style != 1 && style != 14 && style != 25)
                {
                    if (tile6.HasTile)
                        num34 = tile6.TileType;
                    if (tile2.HasTile)
                        num34 = tile2.TileType;
                }
                if (num34 == TileID.RainbowBrick)
                    style = 2;
                else if (num34 is >= 262 and <= 268)
                    style = 15 + num34 - 262;
                if (num34 != -1)
                    TileLoader.ChangeWaterfallStyle(num34, ref style);

                float alpha = Alpha(num21, style, y, k, tile2);
                path.Steps.Add(new Step { X = x, Y = y, First = path.Sprites.Count, Dir = num16 });
                int num43 = tile2.LiquidAmount / 16;
                int px = x * 16, py = y * 16;
                if (flag2 && num16 != num31)
                {
                    const int num44 = 2;
                    bool right = num31 == 1;
                    Emit(style, right ? px - 16 : px, py + 16 - num44, 0, 24, 32, 16 - num43 - num44, right);
                }
                if (num14 == 0 && num30 != 0 && num15 == 1 && num16 != num17)
                {
                    num30 = 0;
                    num16 = num17;
                    Emit(style, px - 16, py + 16, 0, 24, 32, 16 - num43, true);
                }
                if (num18 != 0 && num32 == 0 && num33 == 1)
                    Emit(style, px, py + num11 + 8, 0, 0, 16, 16 - num43 - 8, num16 == 1);
                if (num11 == 8 && num15 == 1 && num18 == 0)
                {
                    if (num17 == -1)
                        Emit(num19, px, py, 0, 24, 32, 8, false);
                    else
                        Emit(num19, px - 16, py, 0, 24, 32, 8, true);
                }
                if (num30 != 0 && num14 == 0)
                {
                    bool right = num31 == 1;
                    Emit(num19, right ? px - 16 : px, py, 0, 24, 32, 16 - num43, right);
                }
                if (num33 == 1 && num30 == 0 && num18 == 0)
                {
                    bool right = num16 != -1;
                    if (num15 == 0)
                        Emit(style, px, py + num11, 0, 0, 16, 16 - num43, right);
                    else
                        Emit(num19, right ? px - 16 : px, py, 0, 24, 32, 16 - num43, right);
                }
                else if (num32 == 1 || num32 == -1)
                {
                    if (tile2.LiquidAmount <= 0 || tile2.IsHalfBlock)
                    {
                        if (num30 == num32)
                        {
                            for (int m = 0; m < 8; m++)
                            {
                                int dx = m * 2;
                                int source = num32 == 1 ? 14 - m * 2 : m * 2;
                                int drop = num32 == 1 ? dx : 14 - m * 2;
                                num11 = 8;
                                if (num14 == 0 && (num32 == 1 ? m < 2 : m > 5))
                                    drop = 4;
                                Emit(style, px + dx, py + num11 + drop, 16 + source, 0, 2, 16 - num11, true);
                            }
                        }
                        else
                        {
                            int height = TileID.Sets.BlocksWaterDrawingBehindSelf[tile2.TileType]
                                || TileID.Sets.BlocksWaterDrawingBehindSelf[tile6.TileType] ? 8 : 16;
                            Emit(style, px, py + num11, 16, 0, 16, height, num32 == 1);
                        }
                    }
                }
                else if (num32 == 0 && num33 == 0)
                {
                    if (tile2.LiquidAmount <= 0 || tile2.IsHalfBlock)
                        Emit(style, px, py + num11, 16, 0, 16, 16, false);
                    k = 1000;
                }
                if (tile2.LiquidAmount > 0 && !tile2.IsHalfBlock)
                    k = 1000;
                num15 = num33;
                num17 = num16;
                num14 = num32;
                x += num32;
                y += num33;
                num18 = num30;
                num19 = style;
                if (Cloudy(tile4) || Cloudy(tile8) || Cloudy(tile6))
                    num21 = (int)(40f * (Main.maxTilesX / 4200f) * Main.gfxQuality);
                path.Dir = num16;

                void Emit(int sheet, int atX, int atY, int sx, int sy, int width, int height, bool flip)
                {
                    if (height > 0)
                        path.Sprites.Add(new Sprite
                        {
                            Tx = path.Steps[^1].X, Ty = path.Steps[^1].Y, X = atX, Y = atY,
                            Source = new Rectangle(sx, sy, width, height), Flip = flip, Alpha = alpha, Style = sheet,
                            Flow = num32,
                        });
                }
            }
        }
        finally
        {
            Main.tileSolid[546] = tileSolid546;
        }
        path.Max = num21;

        static bool Cloudy(Tile t) => t.HasTile && t.TileType is TileID.Cloud or TileID.RainCloud;
    }

    private static float Alpha(int length, int style, int y, int step, Tile tile)
    {
        float alpha = style switch
        {
            1 => 1f,
            14 => 0.8f,
            25 => 0.75f,
            _ => tile.WallType != 0 || y >= Main.worldSurface ? 0.6f : 1f,
        };
        if (step > length - 10)
            alpha *= Math.Max(0, length - step) / 10f;
        return alpha;
    }

    // ---- geometry ----

    // Corners as seen from outside: top left, top right, bottom right, bottom left.
    internal struct Quad
    {
        public Vector3 A, B, C, D;
        public float U0, V0, U1, V1;
        public float TopAlpha, BottomAlpha;
        public int Lx, Ly; // the tile whose light it takes
        public int Material;
    }

    private sealed class Strip
    {
        public int Index, Top;
        public bool Dirty;
        public ulong Signature, FlowVersion, Built;
        public readonly List<Quad> Quads = new();
    }

    private sealed class Mesh
    {
        public VertexPositionColorTexture[] Vertices = Array.Empty<VertexPositionColorTexture>();
        public int Count;
        public DynamicVertexBuffer Buffer;
        public bool Dirty;
    }

    private static readonly Dictionary<int, Strip> _strips = new();
    private static readonly Stack<Strip> _idle = new();
    private static readonly List<int> _leaving = new();
    private static readonly Dictionary<int, Mesh> _meshes = new();
    private static readonly List<World3D.EditRegion> _edits = new();
    private static readonly List<(int X, int Y, int Z, ushort Type)> _placed = new(); // clouds built off the 2D map
    private static readonly HashSet<long> _columns = new();
    private static readonly Path _path = new();
    private static ushort[] _voxels = Array.Empty<ushort>();
    private static (int, int, int, int) _worldKey;
    private static int _version = -1, _cursor, _style = -1, _lightVersion;
    private static ulong _composed;
    private static bool _underground, _stale;

    internal static IEnumerable<Quad> Quads
    {
        get
        {
            foreach (Strip strip in _strips.Values)
                foreach (Quad quad in strip.Quads)
                    yield return quad;
        }
    }

    // How many strips the last update rebuilt: zero in a settled world.
    internal static int Rebuilt { get; private set; }

    // vanilla: WaterfallManager.Draw maps each water style to its waterfall sheet.
    internal static int WaterfallStyle()
    {
        int water = Main.waterStyle;
        if (water >= 15)
            return LoaderManager.Get<WaterStylesLoader>().Get(water)?.ChooseWaterfallStyle() ?? 0;
        return water switch { 2 => 3, 3 => 4, 4 => 5, 5 => 6, 6 => 7, 7 => 8, 8 => 9, 9 => 10, 10 => 13, 12 => 23, 13 => 24, _ => 0 };
    }

    private static int FloorDiv(int value, int by) => value >= 0 ? value / by : -((-value + by - 1) / by);

    internal static void Update(int px, int py, bool underground)
    {
        Rebuilt = 0;
        var worldKey = (Main.worldID, Main.maxTilesX, Main.maxTilesY, World3D.Depth);
        if (worldKey != _worldKey)
        {
            Reset();
            _worldKey = worldKey;
        }
        int style = WaterfallStyle();
        if (style != _style)
        {
            _style = style;
            foreach (Strip strip in _strips.Values)
                strip.Dirty = true;
        }
        if (underground != _underground)
        {
            _underground = underground;
            _stale = true;
        }
        if (underground && _lightVersion != CaveLight3D.LiveVersion)
        {
            _lightVersion = CaveLight3D.LiveVersion;
            _stale = true;
        }
        ReadEdits();

        int first = Math.Max(0, FloorDiv(px - RadiusX, StripWidth));
        int last = Math.Min((Main.maxTilesX - 1) / StripWidth, FloorDiv(px + RadiusX, StripWidth));
        if (first > last)
            return;
        int top = FloorDiv(py - RadiusY - Reach, RowStep) * RowStep;

        _leaving.Clear();
        foreach (int index in _strips.Keys)
            if (index < first || index > last)
                _leaving.Add(index);
        foreach (int index in _leaving)
        {
            Strip strip = _strips[index];
            _stale |= strip.Quads.Count > 0;
            strip.Quads.Clear();
            _idle.Push(strip);
            _strips.Remove(index);
        }

        for (int index = first; index <= last; index++)
        {
            if (!_strips.TryGetValue(index, out Strip strip))
            {
                strip = _idle.Count > 0 ? _idle.Pop() : new Strip();
                strip.Index = index;
                Rebuild(strip, top);
                _strips.Add(index, strip);
            }
            else if (strip.Dirty || Math.Abs(strip.Top - top) > RowStep) // edited, or a teleport up or down
                Rebuild(strip, top);
        }

        // The sweep: tiles change without telling anyone (liquid, rain, doors, vanilla's own code).
        _cursor = _cursor < first || _cursor >= last ? first : _cursor + 1;
        Strip swept = _strips[_cursor];
        bool flowed = swept.Quads.Count > 0 && swept.FlowVersion != (ulong)LiquidFlow3D.Version
            && Main.GameUpdateCount - swept.Built >= 60;
        if (swept.Top != top || flowed)
            Rebuild(swept, top);
        else if (Signature(swept.Index, top) != swept.Signature)
        {
            Rebuild(swept, top);
            // A path walks sideways into the strips beside its own.
            for (int beside = _cursor - 1; beside <= _cursor + 1; beside += 2)
                if (_strips.TryGetValue(beside, out Strip near) && near.Quads.Count > 0)
                    near.Dirty = true;
        }

        // Light changes with the time of day and with torches.
        if (_meshes.Count > 0 && Main.GameUpdateCount - _composed >= 60)
            _stale = true;
        if (_stale)
            Compose();
    }

    private static void ReadEdits()
    {
        if (_version == World3D.Version)
            return;
        _edits.Clear();
        bool known = World3D.TryGetEditsSince(_version, _edits);
        _version = World3D.Version;
        bool needPlaced = !known;
        if (!needPlaced)
            foreach (World3D.EditRegion region in _edits)
                if (!region.Background && !region.OverrideOnly)
                {
                    needPlaced = true;
                    break;
                }
        if (needPlaced)
            ReadPlaced();
        if (!known)
        {
            foreach (Strip strip in _strips.Values)
                strip.Dirty = true;
            return;
        }
        foreach (World3D.EditRegion region in _edits)
        {
            if (region.Background)
                continue;
            for (int index = FloorDiv(region.MinTx - StripWidth, StripWidth);
                index <= FloorDiv(region.MaxTx + StripWidth, StripWidth); index++)
                if (_strips.TryGetValue(index, out Strip strip))
                    strip.Dirty = true;
        }
    }

    private static void ReadPlaced()
    {
        _placed.Clear();
        World3D.ExportOverrides(out int[] xs, out int[] ys, out int[] zs, out ushort[] values);
        for (int i = 0; i < xs.Length; i++)
        {
            int type = values[i] - 1;
            if (type is TileID.RainCloud or TileID.SnowCloud && zs[i] != World3D.Home(xs[i], ys[i]))
                _placed.Add((xs[i], ys[i], zs[i], (ushort)type));
        }
    }

    // Everything a strip's own sources and paths read from the 2D map.
    private static ulong Signature(int index, int top)
    {
        ulong hash = 14695981039346656037UL;
        int x1 = Math.Min(Main.maxTilesX, (index + 1) * StripWidth);
        int y1 = Math.Min(Main.maxTilesY, top + 2 * RadiusY + Reach + 2 * RowStep);
        for (int x = index * StripWidth; x < x1; x++)
        for (int y = Math.Max(0, top); y < y1; y++)
        {
            Tile t = Main.tile[x, y];
            bool solid = t.HasTile;
            byte liquid = t.LiquidAmount;
            if (!solid && liquid == 0)
                continue;
            ulong state = (uint)(y * 4096 + x) | (ulong)liquid << 32;
            if (solid)
                state ^= (ulong)t.TileType << 40 | (ulong)((int)t.BlockType + 1) << 56 | (t.IsActuated ? 1UL << 61 : 0);
            if (liquid > 0)
                state ^= (ulong)t.LiquidType << 62;
            hash = unchecked((hash ^ state) * 1099511628211UL);
        }
        return hash;
    }

    private static void Rebuild(Strip strip, int top)
    {
        Rebuilt++;
        int before = strip.Quads.Count;
        strip.Quads.Clear();
        strip.Top = top;
        strip.Dirty = false;
        strip.Signature = Signature(strip.Index, top);
        strip.FlowVersion = (ulong)LiquidFlow3D.Version;
        strip.Built = Main.GameUpdateCount;

        int x0 = Math.Max(2, strip.Index * StripWidth), x1 = Math.Min(Main.maxTilesX - 2, (strip.Index + 1) * StripWidth);
        int y0 = Math.Max(1, top), y1 = Math.Min(Main.maxTilesY - 2, top + 2 * RadiusY + Reach + 2 * RowStep);
        _columns.Clear();
        for (int x = x0; x < x1; x++)
        {
            int run = 0;
            for (int y = y0; y <= y1; y++)
            {
                bool cloud = false;
                if (y < y1)
                {
                    Tile t = Main.tile[x, y];
                    NaturalTile natural = Natural3D.At(x, y); // the other layers keep a cloud mined off the middle one
                    cloud = t.HasTile && IsRaining(t.TileType) || natural.HasTile && IsRaining(natural.TileType);
                    if (t.IsHalfBlock && IsSource(x, y, out int type))
                        AddFall(strip.Quads, x, y, type);
                }
                if (cloud)
                    run++;
                else if (run > 0)
                {
                    AddRain(strip.Quads, x, y - run, run);
                    run = 0;
                }
            }
        }
        AddIslandRain(strip.Quads, x0, x1, y0, y1);
        foreach (var (x, y, z, type) in _placed)
            if (x >= x0 && x < x1 && y >= y0 && y < y1)
                AddColumn(strip.Quads, x, y, z, type);
        _stale |= before > 0 || strip.Quads.Count > 0;
    }

    private static bool IsRaining(ushort type) => type is TileID.RainCloud or TileID.SnowCloud;

    private static bool OnSlice(int x, int z) => (x % SliceSpacing) == 1 || (z - World3D.HomeZ) % SliceSpacing == 0;

    // The cloud voxels of one vertical run of cloud tiles, on every layer.
    private static void AddRain(List<Quad> quads, int x, int y, int run)
    {
        int depth = World3D.Depth, size = (run + 1) * depth;
        if (_voxels.Length < size)
            _voxels = new ushort[Math.Max(size, 2 * _voxels.Length)];
        World3D.FillVoxels(x, y, 1, run + 1, _voxels);
        for (int row = 0; row < run; row++)
        for (int z = 0; z < depth; z++)
        {
            int type = _voxels[row * depth + z] - 1;
            if (type is TileID.RainCloud or TileID.SnowCloud && OnSlice(x, z)
                && !Blocks(_voxels[(row + 1) * depth + z] - 1))
                AddColumn(quads, x, y + row, z, (ushort)type);
        }
    }

    private static bool Blocks(int type) => type >= 0 && type < Main.tileSolid.Length && type < Main.tileSolidTop.Length
        && Main.tileSolid[type] && !Main.tileSolidTop[type];

    // A round island's dark puffs rain too, also where the 2D map has no cloud tile.
    private static void AddIslandRain(List<Quad> quads, int x0, int x1, int y0, int y1)
    {
        SkyIsland3D.EnsureBuilt();
        foreach (SkyIsland3D.Island island in SkyIsland3D.HorizonIslands)
        {
            if (island.X0 >= x1 || island.X0 + island.W <= x0 || island.Y0 - 16 >= y1 || island.Y0 + island.H + 16 <= y0)
                continue;
            for (int x = Math.Max(x0, island.X0); x < Math.Min(x1, island.X0 + island.W); x++)
            for (int z = 0; z < island.Depth; z++)
            {
                if (z == World3D.Home(x, 0) || !OnSlice(x, z))
                    continue;
                var (_, bottom, _, _) = island.Horizon(x, z);
                int y = bottom - 1;
                if (bottom <= 0 || y < y0 || y >= y1 || !island.Solid(x, y, z, out ushort material) || !IsRaining(material)
                    || IsRaining(Natural3D.At(x, y).TileType) && Natural3D.At(x, y).HasTile)
                    continue;
                if (World3D.TryGetTileType(x, y, z, out ushort type) && IsRaining(type) && !World3D.IsSolid(x, y + 1, z))
                    AddColumn(quads, x, y, z, type);
            }
        }
    }

    // How full of liquid a voxel is, by the same rules the liquid meshes follow.
    internal static float LiquidFill(int x, int y, int z)
    {
        if (x < 0 || y < 0 || x >= Main.maxTilesX || y >= Main.maxTilesY)
            return 0f;
        bool home = z == World3D.Home(x, y);
        if (!home && LiquidFlow3D.ColumnHasAnyOverride(x, y))
            return LiquidFlow3D.TryGet(x, y, z, out _, out float flow) ? flow : 0f;
        if (!home && SkyIsland3D.IsInsideIsland(x, y))
            return SkyIsland3D.TryGetWater(x, y, z, out _, out float sky) ? sky : 0f;
        if (!home && Beehive3D.TryQueryLiquid(x, y, z, out bool hasHoney, out _, out float honey))
            return hasHoney ? honey : 0f;
        Tile tile = Main.tile[x, y];
        if (tile.LiquidAmount > 0)
            return tile.LiquidAmount / 255f;
        return !home && Liquid3D.TryGetOceanDipWater(x, y, z, out float dip) ? dip : 0f;
    }

    // Rain or snow under the cloud voxel (x, y, z): down to the first solid voxel or liquid surface.
    private static void AddColumn(List<Quad> quads, int x, int y, int z, ushort cloud)
    {
        if (!OnSlice(x, z) || !_columns.Add((long)x << 32 | (long)y << 8 | (uint)z))
            return;
        bool snow = cloud == TileID.SnowCloud;
        int length = snow ? SnowLength : RainLength;
        float top = -(y + 1), end = top - length;
        for (int below = y + 1; below <= y + length; below++)
        {
            if (World3D.IsSolid(x, below, z))
            {
                end = -below;
                break;
            }
            float fill = LiquidFill(x, below, z);
            if (fill > 0f)
            {
                end = -below - 1 + fill;
                break;
            }
        }
        if (end >= top)
            return;
        // vanilla fades the last eight tiles of the full length, wherever the curtain stops
        float fade = top - (length - 8);
        if (end >= fade)
            Plane(top, end, 1f, 1f);
        else
        {
            Plane(top, fade, 1f, 1f);
            Plane(fade, end, 1f, Math.Clamp((end - (top - length)) / 8f, 0f, 1f));
        }

        void Plane(float from, float to, float alphaFrom, float alphaTo)
        {
            // The texture is two columns wide and two rows high: a tile is half of it.
            float v0 = -from * 0.5f, v1 = -to * 0.5f;
            var quad = new Quad
            {
                V0 = v0, V1 = v1, TopAlpha = alphaFrom * PlaneAlpha, BottomAlpha = alphaTo * PlaneAlpha,
                Lx = x, Ly = y, Material = snow ? Snow : Rain,
            };
            if ((z - World3D.HomeZ) % SliceSpacing == 0)
            {
                quad.U0 = (x & 1) * 0.5f;
                quad.U1 = quad.U0 + 0.5f;
                quad.A = new Vector3(x, from, z + 0.5f);
                quad.B = new Vector3(x + 1, from, z + 0.5f);
                quad.C = new Vector3(x + 1, to, z + 0.5f);
                quad.D = new Vector3(x, to, z + 0.5f);
                quads.Add(quad);
            }
            if (x % SliceSpacing == 1)
            {
                quad.U0 = (z & 1) * 0.5f;
                quad.U1 = quad.U0 + 0.5f;
                quad.A = new Vector3(x + 0.5f, from, z);
                quad.B = new Vector3(x + 0.5f, from, z + 1);
                quad.C = new Vector3(x + 0.5f, to, z + 1);
                quad.D = new Vector3(x + 0.5f, to, z);
                quads.Add(quad);
            }
        }
    }

    // ---- waterfalls in depth ----

    private const int SheetFrame = 32, AtlasWidth = 48; // one animation frame, then a strip for the sides

    // The opaque part of a vanilla sprite, in its own pixels: every waterfall sheet shares the layout.
    internal static (int From, int To) Body(in Sprite sprite)
    {
        Rectangle source = sprite.Source;
        (int from, int to) = source.Y >= 24 ? (10, 20) : source.X < 16 && source.Width == 16 ? (10, 16) : (0, source.Width);
        return sprite.Flip ? (source.Width - to, source.Width - from) : (from, to);
    }

    private static readonly List<Sprite>[] _layers = { new(), new(), new() };

    private static void AddFall(List<Quad> quads, int x, int y, int type)
    {
        Walk(x, y, type == 0 ? _style : type, _path);
        if (_path.Sprites.Count == 0)
            return;
        int home = World3D.Home(x, y);
        for (int layer = 0; layer < 3; layer++)
        {
            _layers[layer].Clear();
            int z = home + layer - 1;
            if (layer == 1)
                _layers[1].AddRange(_path.Sprites);
            else if (z >= 0 && z < World3D.Depth)
                Follow(x, y, z, _layers[layer]);
        }
        // The layers share the middle one's path, so the same index is the same piece of water.
        for (int layer = 0; layer < 3; layer++)
        {
            int z = home + layer - 1;
            // The stream along the ground last drawn: blocks are whole cubes here, so it runs over
            // their tops and down their faces, where vanilla's follows slopes and half bricks.
            bool running = false;
            int level = 0, runX = 0, runY = 0, flow = 0;
            for (int i = 0; i < _layers[layer].Count; i++)
            {
                Sprite sprite = _layers[layer][i];
                bool back = layer == 0 || i >= _layers[layer - 1].Count;
                bool front = layer == 2 || i >= _layers[layer + 1].Count;
                bool sliver = sprite.Source.Width == 2, elsewhere = sprite.Tx != runX || sprite.Ty != runY;
                if (sliver || sprite.Source.X == 16)
                {
                    if (sliver && sprite.X != sprite.Tx * 16)
                        continue; // the other pieces of a slope
                    int top = sprite.Ty * 16 + (World3D.IsSolid(sprite.Tx, sprite.Ty, z) ? 0 : 16) - StreamDepth;
                    if (running && elsewhere && top > level + StreamDepth)
                    {
                        Sprite face = sprite;
                        face.X = sprite.Tx * 16;
                        face.Y = level;
                        face.Source = new Rectangle(0, 0, 16, top - level);
                        face.Flip = flow == 1;
                        face.Flow = 0;
                        Prism(quads, face, z, layer, back, front, true);
                    }
                    sprite.X = sprite.Tx * 16;
                    sprite.Y = top;
                    sprite.Source = new Rectangle(16, 0, 16, StreamDepth);
                    Prism(quads, sprite, z, layer, back, front, true);
                    (running, level, runX, runY) = (true, top, sprite.Tx, sprite.Ty);
                    if (sprite.Flow != 0)
                        flow = sprite.Flow;
                    continue;
                }
                bool lip = running && elsewhere && sprite.Y > level && sprite.Y - level <= 32;
                if (lip) // over the edge: it starts at the stream
                {
                    sprite.Source.Height += (int)sprite.Y - level;
                    sprite.Y = level;
                }
                if (sprite.Source is { Y: 24, Height: 8 }) // it lands in this tile
                    sprite.Source.Height = 16;
                Prism(quads, sprite, z, layer, back, front, lip);
                running &= !elsewhere;
            }
        }
    }

    private const int StreamDepth = 3; // px of water running over a block

    // The same water on a layer beside the middle one: as far as that layer lets it, then straight down.
    private static void Follow(int x, int y, int z, List<Sprite> into)
    {
        // It needs the lip on this layer and room for the liquid that spills over it.
        bool left = Main.tile[x - 1, y].LiquidAmount > 160, right = Main.tile[x + 1, y].LiquidAmount > 160;
        if (!World3D.IsSolid(x, y, z) || !(left && !World3D.IsSolid(x - 1, y, z) || right && !World3D.IsSolid(x + 1, y, z)))
            return;
        List<Step> steps = _path.Steps;
        int reached = -1;
        for (int s = 0; s < steps.Count; s++)
        {
            Step step = steps[s];
            Tile tile = Main.tile[step.X, step.Y];
            bool cut = tile.HasTile && (tile.IsHalfBlock || tile.Slope != 0); // open in 2D, a whole cube here
            if (!cut && World3D.IsSolid(step.X, step.Y, z))
                return;
            reached = s;
            int end = s + 1 < steps.Count ? steps[s + 1].First : _path.Sprites.Count;
            float fill = cut ? 0f : LiquidFill(step.X, step.Y, z);
            for (int i = step.First; i < end; i++)
                into.Add(_path.Sprites[i]);
            if (fill > 0f)
                return;
            // A stream along the ground, where this layer has no ground.
            if (s + 1 < steps.Count && steps[s + 1].Y == step.Y && !cut
                && WorldGen.SolidTile(Main.tile[step.X, step.Y + 1]) && !World3D.IsSolid(step.X, step.Y + 1, z))
                break;
        }
        if (reached < 0 || into.Count == 0)
            return;
        Step from = steps[reached];
        int style = into[^1].Style;
        for (int k = reached + 1, below = from.Y + 1; k < _path.Max && below < Main.maxTilesY - 2; k++, below++)
        {
            if (World3D.IsSolid(from.X, below, z))
                return;
            float fill = LiquidFill(from.X, below, z);
            int height = 16 - (int)(fill * 16f);
            bool mirrored = from.Dir != -1; // the piece vanilla draws for every further tile of a fall
            if (height > 0)
                into.Add(new Sprite
                {
                    Tx = from.X, Ty = below, X = mirrored ? from.X * 16 - 16 : from.X * 16, Y = below * 16,
                    Source = new Rectangle(0, 24, 32, height), Flip = mirrored,
                    Alpha = Alpha(_path.Max, style, below, k, Main.tile[from.X, below]), Style = style,
                });
            if (fill > 0f)
                return;
        }
    }

    // One sprite given depth: the stream's own width across, a layer deep, rounded at both ends.
    private static void Prism(List<Quad> quads, in Sprite sprite, int z, int layer, bool back, bool front, bool cap)
    {
        var (from, to) = Body(sprite);
        float x0 = (sprite.X + from) / 16f, x1 = (sprite.X + to) / 16f;
        float y0 = -sprite.Y / 16f, y1 = -(sprite.Y + sprite.Source.Height) / 16f;
        // Vanilla draws behind the tiles and into the water; in depth, what sinks below the floor
        // or the liquid's surface is cut off.
        int below = sprite.Ty + 1;
        float ground = float.MinValue, fill = LiquidFill(sprite.Tx, sprite.Ty, z);
        if (fill > 0f)
            ground = -below + fill;
        else if (layer == 1 ? WorldGen.SolidTile(Main.tile[sprite.Tx, below]) : World3D.IsSolid(sprite.Tx, below, z))
            ground = -below;
        else if ((fill = LiquidFill(sprite.Tx, below, z)) > 0f)
            ground = -below - 1 + fill;
        float height = sprite.Source.Height;
        if (y1 < ground)
        {
            height *= (y0 - ground) / (y0 - y1);
            y1 = ground;
        }
        if (y0 - y1 < 0.01f)
            return;
        float z0 = layer == 0 ? z + Inset : z, z1 = layer == 2 ? z + 1 - Inset : z + 1;
        float round = (x1 - x0) / 4f;
        float backInset = layer == 0 ? round : 0f, frontInset = layer == 2 ? round : 0f;

        // Atlas pixels of the sprite's body; flipped sprites run the other way.
        float left = sprite.Source.X + (sprite.Flip ? sprite.Source.Width - from : from);
        float right = sprite.Source.X + (sprite.Flip ? sprite.Source.Width - to : to);
        float v0 = sprite.Source.Y, v1 = sprite.Source.Y + height;
        bool leftward = sprite.Flow == -1;
        var quad = new Quad
        {
            V0 = v0, V1 = v1, TopAlpha = sprite.Alpha, BottomAlpha = sprite.Alpha,
            Lx = sprite.Tx, Ly = sprite.Ty, Material = sprite.Style,
        };
        if (front)
        {
            float cut = frontInset / (x1 - x0) * (right - left);
            Face(new(x0 + frontInset, y0, z1), new(x1 - frontInset, y0, z1),
                new(x1 - frontInset, y1, z1), new(x0 + frontInset, y1, z1), left + cut, right - cut);
        }
        if (back)
        {
            float cut = backInset / (x1 - x0) * (right - left);
            Face(new(x1 - backInset, y0, z0), new(x0 + backInset, y0, z0),
                new(x0 + backInset, y1, z0), new(x1 - backInset, y1, z0), right - cut, left + cut);
        }
        if (to - from < 12)
        {
            Face(new(x0 + backInset, y0, z0), new(x0 + frontInset, y0, z1),
                new(x0 + frontInset, y1, z1), new(x0 + backInset, y1, z0), SheetFrame, AtlasWidth);
            Face(new(x1 - frontInset, y0, z1), new(x1 - backInset, y0, z0),
                new(x1 - backInset, y1, z0), new(x1 - frontInset, y1, z1), SheetFrame, AtlasWidth);
        }
        if (cap) // what runs along the ground is seen from above
        {
            quad.V0 = 0;
            quad.V1 = 16;
            Face(new(x0, y0, z1), new(x0, y0, z0), new(x1, y0, z0), new(x1, y0, z1), SheetFrame, AtlasWidth);
        }

        void Face(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float u0, float u1)
        {
            if (Flowing(quad.Material))
            {
                // Our own art, fixed to the world in tiles: one sheet of water over all the pieces.
                bool side = a.X != b.X || a.Y != c.Y;
                u0 = a.X + a.Z;
                u1 = b.X + b.Z;
                quad.V0 = side ? -a.Y : leftward ? -a.X : a.X;
                quad.V1 = side ? -c.Y : leftward ? -c.X : c.X;
            }
            quad.A = a;
            quad.B = b;
            quad.C = c;
            quad.D = d;
            quad.U0 = u0;
            quad.U1 = u1;
            quads.Add(quad);
        }
    }

    // ---- meshes ----

    private static Color Light(in Quad quad)
    {
        Color light = World3D.GetTileLight(quad.Lx, quad.Ly, _underground ? CaveLight3D.OldBlockFloor : 0.5f, _underground);
        if (_underground)
            light = CaveLight3D.WarmLive(light, (quad.A.X + quad.C.X) * 0.5f, (quad.A.Y + quad.C.Y) * 0.5f, (quad.A.Z + quad.C.Z) * 0.5f);
        if (quad.Material >= 0)
            return light;
        // Clouds hang in open sky: the same daylight the falling rain takes, however far the camera is.
        if (quad.Ly >= Main.worldSurface || Main.tile[quad.Lx, quad.Ly].WallType != 0)
            return light;
        Color day = Renderer3D.SurfaceDaylight();
        return new Color(Math.Max(light.R, day.R), Math.Max(light.G, day.G), Math.Max(light.B, day.B));
    }

    // Vanilla's StylizeColor, premultiplied by the alpha as SpriteBatch takes it.
    internal static Color Stylize(Color light, int style, float alpha)
    {
        float r = light.R, g = light.G, b = light.B;
        if (Flowing(style)) // the colour the pools have
        {
            Color tint = Liquid3D.Tint(style switch { 1 => LiquidID.Lava, 14 => LiquidID.Honey, 25 => LiquidID.Shimmer, _ => LiquidID.Water },
                Liquid3D.WaterColor(Main.LocalPlayer));
            if (style == 1)
                r = g = b = 255f;
            else if (!Grey(style)) // the art brings part of the colour, so that its foam can be pale
                tint = Color.Lerp(tint, Color.White, 0.5f);
            (r, g, b) = (r * tint.R / 255f, g * tint.G / 255f, b * tint.B / 255f);
        }
        else if (style == 1)
        {
            r = Math.Max(r, 190f);
            g = Math.Max(g, 190f);
            b = Math.Max(b, 190f);
        }
        else if (style == 2 || style is >= 15 and <= 21)
            r = g = b = 255f; // the rainbow's colour is set per frame, gemspark glows
        else if (style == 25)
        {
            Color shimmer = Color.Lerp(new Color(197, 180, 255), new Color(98, 242, 255), 0.5f);
            (r, g, b) = (shimmer.R, shimmer.G, shimmer.B);
        }
        r *= alpha;
        g *= alpha;
        b *= alpha;
        if (style >= 26)
            LoaderManager.Get<WaterFallStylesLoader>().Get(style).ColorMultiplier(ref r, ref g, ref b, alpha);
        return new Color((int)r, (int)g, (int)b, (int)(255f * alpha));
    }

    private static void Compose()
    {
        _stale = false;
        _composed = Main.GameUpdateCount;
        foreach (Mesh mesh in _meshes.Values)
        {
            mesh.Count = 0;
            mesh.Dirty = true;
        }
        int lastX = int.MinValue, lastY = 0, lastMaterial = 0;
        Color light = default;
        foreach (Strip strip in _strips.Values)
            foreach (Quad quad in strip.Quads)
            {
                if (quad.Lx != lastX || quad.Ly != lastY || quad.Material != lastMaterial)
                {
                    light = Light(quad);
                    (lastX, lastY, lastMaterial) = (quad.Lx, quad.Ly, quad.Material);
                }
                if (!_meshes.TryGetValue(quad.Material, out Mesh mesh))
                    _meshes.Add(quad.Material, mesh = new Mesh { Dirty = true });
                if (mesh.Count + 6 > mesh.Vertices.Length)
                    Array.Resize(ref mesh.Vertices, Math.Max(768, mesh.Vertices.Length * 2));
                Color top = Stylize(light, quad.Material, quad.TopAlpha);
                Color bottom = quad.TopAlpha == quad.BottomAlpha ? top : Stylize(light, quad.Material, quad.BottomAlpha);
                // Rain wraps its own texture; waterfall coordinates are atlas pixels.
                float u = 1f, v = 1f;
                if (Flowing(quad.Material))
                    (u, v) = (16f / FlowWidth, 16f / FlowHeight);
                else if (quad.Material >= 0)
                {
                    u = 1f / AtlasWidth;
                    v = 1f / SheetHeight(quad.Material);
                }
                var a = new VertexPositionColorTexture(quad.A, top, new Vector2(quad.U0 * u, quad.V0 * v));
                var c = new VertexPositionColorTexture(quad.C, bottom, new Vector2(quad.U1 * u, quad.V1 * v));
                VertexPositionColorTexture[] vertices = mesh.Vertices;
                int i = mesh.Count;
                vertices[i] = a;
                vertices[i + 1] = new(quad.B, top, new Vector2(quad.U1 * u, quad.V0 * v));
                vertices[i + 2] = c;
                vertices[i + 3] = a;
                vertices[i + 4] = c;
                vertices[i + 5] = new(quad.D, bottom, new Vector2(quad.U0 * u, quad.V1 * v));
                mesh.Count += 6;
            }
    }

    // ---- textures ----

    private static readonly Dictionary<int, Texture2D[]> _textures = new();
    private static readonly Dictionary<int, int> _sheetHeights = new();

    // The pixels of a waterfall sheet, or of rain's (11 front, 12 back) and snow's (22).
    internal static Func<int, (Color[] Pixels, int Width)?> ReadSheet = ReadGameSheet;

    private static (Color[] Pixels, int Width)? ReadGameSheet(int style)
    {
        string name = style >= 26
            ? LoaderManager.Get<WaterFallStylesLoader>().Get(style)?.Texture
            : "Images/Waterfall_" + style;
        if (name == null)
            return null;
        Texture2D sheet = style >= 26
            ? ModContent.Request<Texture2D>(name, AssetRequestMode.ImmediateLoad).Value
            : Main.Assets.Request<Texture2D>(name, AssetRequestMode.ImmediateLoad).Value;
        var pixels = new Color[sheet.Width * sheet.Height];
        sheet.GetData(pixels);
        return (pixels, sheet.Width);
    }

    private static int SheetHeight(int style) => _sheetHeights.TryGetValue(style, out int height) ? height : 40;

    // One animation frame of a waterfall sheet, plus a strip of its falling water for the sides.
    internal static Color[] BuildFrame((Color[] Pixels, int Width) sheet, int frame)
    {
        int height = sheet.Pixels.Length / sheet.Width;
        var atlas = new Color[AtlasWidth * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < SheetFrame; x++)
                atlas[y * AtlasWidth + x] = sheet.Pixels[y * sheet.Width + (frame * SheetFrame + x) % sheet.Width];
            for (int x = 0; x < AtlasWidth - SheetFrame; x++)
            {
                // The rows under 24 are water all the way down; shifted per 6 px so the side is not striped.
                int row = Math.Min(height - 1, 24 + (y + 5 * (x / 6)) % Math.Max(1, height - 24));
                atlas[y * AtlasWidth + SheetFrame + x] = sheet.Pixels[row * sheet.Width + (frame * SheetFrame + 10 + x % 6) % sheet.Width];
            }
        }
        return atlas;
    }

    // Vanilla's curtain at one tick: two columns (their frames differ) over two rows (the second 1 px off).
    internal static Color[] BuildRainFrame((Color[] Pixels, int Width) front, (Color[] Pixels, int Width) back, long tick)
    {
        var texture = new Color[32 * 32];
        int foreground = (int)(tick % 8), background = 7 - (int)(tick / 3 % 8);
        for (int y = 0; y < 32; y++)
        for (int x = 0; x < 32; x++)
        {
            int at = (x - y / 16 + 32) % 32;
            bool even = at < 16;
            Vector4 near = Texel(front, (foreground + (even ? 3 : 0)) % 8, at % 16, y % 16) * 0.6f;
            Vector4 far = Texel(back, (background + (even ? 2 : 0)) % 8, at % 16, y % 16) * 0.3f;
            texture[y * 32 + x] = new Color(near + far * (1f - near.W));
        }
        return texture;
    }

    internal static Color[] BuildSnowFrame((Color[] Pixels, int Width) snow, int frame)
    {
        var texture = new Color[32 * 32];
        for (int y = 0; y < 32; y++)
        for (int x = 0; x < 32; x++)
        {
            int at = (x - y / 16 + 32) % 32;
            texture[y * 32 + x] = new Color(Texel(snow, (frame + (at < 16 ? 3 : 0)) % 8, at % 16, y % 16) * 0.6f);
        }
        return texture;
    }

    // Rain sheets hold eight 16x16 frames, 18 px apart.
    private static Vector4 Texel((Color[] Pixels, int Width) sheet, int frame, int x, int y)
        => sheet.Pixels[y * sheet.Width + Math.Min(sheet.Width - 1, frame * 18 + x)].ToVector4();

    // Water, lava, honey and shimmer flow in the same art as the 3D pools. What has a look of its
    // own (rainbow, gemspark, modded falls) keeps the game's sheet.
    internal static bool Flowing(int style) => style is 0 or 1 or >= 3 and <= 10 or 13 or 14 or 23 or 24 or 25;

    // The art is blue. Under honey, blood and shimmer it has no colour of its own.
    private static bool Grey(int style) => style is 10 or 13 or 14 or 25;

    private const int FlowWidth = 32, FlowHeight = 64;

    // Soft streaks of different lengths over a clear body, with a few threads of foam. Tiles both
    // ways; every frame it falls by a pixel or two.
    internal static Color[] BuildFlow(int frame, int frames, int style)
    {
        bool lava = style == 1, grey = Grey(style);
        var texture = new Color[FlowWidth * FlowHeight];
        for (int y = 0; y < FlowHeight; y++)
        for (int x = 0; x < FlowWidth; x++)
        {
            float v = (y - frame * FlowHeight / (float)frames) * MathF.Tau / FlowHeight, u = x * MathF.Tau / FlowWidth;
            float sway = 0.35f * MathF.Sin(v + 2f * u);
            float streak = MathF.Sin(5f * u + sway + 1.3f) + 0.7f * MathF.Sin(9f * u - sway + 2f * MathF.Sin(v))
                + 0.6f * MathF.Sin(2f * v + 3f * u) + 0.4f * MathF.Sin(3f * v - 7f * u);
            texture[y * FlowWidth + x] = lava
                ? Color.FromNonPremultiplied(streak > 1.5f ? new Vector4(1f, 1f, 0.9f, 1f) : streak > 0.3f ? new Vector4(1f, 0.8f, 0.55f, 1f)
                    : new Vector4(0.9f, 0.5f, 0.4f, 1f))
                : Color.FromNonPremultiplied(streak > 1.65f ? new Vector4(1f, 1f, 1f, 0.92f) : streak > 1.05f ? new Vector4(0.8f, 0.92f, 1f, 0.82f)
                    : streak > 0.1f ? new Vector4(0.55f, 0.8f, 1f, 0.74f) : streak > -0.9f ? new Vector4(0.42f, 0.7f, 0.97f, 0.7f)
                    : new Vector4(0.33f, 0.6f, 0.92f, 0.7f));
            if (grey)
            {
                byte light = Math.Max(texture[y * FlowWidth + x].G, texture[y * FlowWidth + x].B);
                texture[y * FlowWidth + x] = new Color(light, light, light, texture[y * FlowWidth + x].A);
            }
        }
        return texture;
    }

    private static Texture2D[] Textures(GraphicsDevice gd, int material)
    {
        if (_textures.TryGetValue(material, out Texture2D[] frames) && !frames[0].IsDisposed && frames[0].GraphicsDevice == gd)
            return frames;
        if (Flowing(material))
        {
            frames = new Texture2D[32];
            for (int i = 0; i < frames.Length; i++)
                (frames[i] = new Texture2D(gd, FlowWidth, FlowHeight)).SetData(BuildFlow(i, frames.Length, material));
        }
        else if (material == Rain)
        {
            var front = ReadSheet(11);
            var back = ReadSheet(12);
            if (front == null || back == null)
                return null;
            frames = new Texture2D[24];
            for (int i = 0; i < frames.Length; i++)
                (frames[i] = new Texture2D(gd, 32, 32)).SetData(BuildRainFrame(front.Value, back.Value, i));
        }
        else
        {
            var sheet = ReadSheet(material == Snow ? 22 : material);
            if (sheet == null)
                return null;
            int height = sheet.Value.Pixels.Length / sheet.Value.Width;
            frames = new Texture2D[material == Snow ? 8 : 16];
            for (int i = 0; i < frames.Length; i++)
            {
                if (material == Snow)
                    (frames[i] = new Texture2D(gd, 32, 32)).SetData(BuildSnowFrame(sheet.Value, i));
                else
                    (frames[i] = new Texture2D(gd, AtlasWidth, height)).SetData(BuildFrame(sheet.Value, i));
            }
            if (material >= 0 && SheetHeight(material) != height)
            {
                _sheetHeights[material] = height;
                _stale = true;
            }
        }
        _textures[material] = frames;
        return frames;
    }

    // ---- drawing ----

    private static BasicEffect _effect;

    internal static void Draw(GraphicsDevice gd, Matrix view, Matrix projection, Vector3 center, bool underground,
        float fogStart, float fogEnd, Vector3 fogColor)
    {
        Update((int)MathF.Floor(center.X), (int)MathF.Floor(-center.Y), underground);
        bool any = false;
        foreach (Mesh mesh in _meshes.Values)
            any |= mesh.Count > 0;
        if (!any)
            return;
        if (_effect == null || _effect.IsDisposed || _effect.GraphicsDevice != gd)
        {
            _effect?.Dispose();
            _effect = new BasicEffect(gd) { TextureEnabled = true, VertexColorEnabled = true, World = Matrix.Identity };
        }
        BlendState blend = gd.BlendState;
        DepthStencilState depth = gd.DepthStencilState;
        RasterizerState rasterizer = gd.RasterizerState;
        SamplerState sampler = gd.SamplerStates[0];
        Texture bound = gd.Textures[0];
        try
        {
            _effect.View = view;
            _effect.Projection = projection;
            _effect.FogEnabled = true;
            _effect.FogStart = fogStart;
            _effect.FogEnd = fogEnd;
            _effect.FogColor = fogColor;
            gd.BlendState = BlendState.AlphaBlend;
            long tick = Main.GameUpdateCount;
            // Waterfalls first, writing depth: the rain behind one stays behind it.
            gd.DepthStencilState = DepthStencilState.Default;
            gd.RasterizerState = RasterizerState.CullCounterClockwise;
            foreach (var (material, mesh) in _meshes)
                if (material >= 0)
                {
                    bool thick = material is 1 or 14 or 25, flowing = Flowing(material);
                    gd.SamplerStates[0] = flowing ? SamplerState.PointWrap : SamplerState.PointClamp;
                    DrawMesh(gd, mesh, material, flowing ? thick ? tick / 6 : tick : tick / (thick ? 7 : 3));
                }
            gd.DepthStencilState = DepthStencilState.DepthRead;
            gd.RasterizerState = RasterizerState.CullNone;
            gd.SamplerStates[0] = SamplerState.PointWrap;
            foreach (var (material, mesh) in _meshes)
                if (material < 0)
                    DrawMesh(gd, mesh, material, material == Snow ? tick / 4 : tick);
        }
        finally
        {
            gd.SetVertexBuffer(null);
            gd.Textures[0] = bound;
            gd.SamplerStates[0] = sampler;
            gd.RasterizerState = rasterizer;
            gd.DepthStencilState = depth;
            gd.BlendState = blend;
        }
    }

    private static void DrawMesh(GraphicsDevice gd, Mesh mesh, int material, long frame)
    {
        if (mesh.Count == 0 || Textures(gd, material) is not { } frames)
            return;
        if (mesh.Buffer == null || mesh.Buffer.IsDisposed || mesh.Buffer.GraphicsDevice != gd
            || mesh.Buffer.VertexCount < mesh.Count)
        {
            mesh.Buffer?.Dispose();
            mesh.Buffer = new DynamicVertexBuffer(gd, typeof(VertexPositionColorTexture), mesh.Vertices.Length,
                BufferUsage.WriteOnly);
            mesh.Dirty = true;
        }
        if (mesh.Dirty || mesh.Buffer.IsContentLost)
        {
            gd.SetVertexBuffer(null);
            mesh.Buffer.SetData(mesh.Vertices, 0, mesh.Count, SetDataOptions.Discard);
            mesh.Dirty = false;
        }
        gd.SetVertexBuffer(mesh.Buffer);
        _effect.Texture = frames[(int)(frame % frames.Length)];
        _effect.DiffuseColor = material == 2
            ? new Vector3(Main.DiscoR, Main.DiscoG, Main.DiscoB) / 255f : Vector3.One;
        foreach (EffectPass pass in _effect.CurrentTechnique.Passes)
        {
            pass.Apply();
            for (int i = 0; i < mesh.Count; i += 60000)
                gd.DrawPrimitives(PrimitiveType.TriangleList, i, Math.Min(60000, mesh.Count - i) / 3);
        }
    }

    internal static void Reset()
    {
        foreach (Strip strip in _strips.Values)
        {
            strip.Quads.Clear();
            _idle.Push(strip);
        }
        _strips.Clear();
        foreach (Mesh mesh in _meshes.Values)
            mesh.Count = 0;
        _placed.Clear();
        _version = -1;
        _style = -1;
        _worldKey = default;
        _stale = false;
    }

    internal static void Dispose()
    {
        Reset();
        foreach (Mesh mesh in _meshes.Values)
            mesh.Buffer?.Dispose();
        _meshes.Clear();
        foreach (Texture2D[] frames in _textures.Values)
            foreach (Texture2D frame in frames)
                frame?.Dispose();
        _textures.Clear();
        _sheetHeights.Clear();
        _effect?.Dispose();
        _effect = null;
        _idle.Clear();
        _voxels = Array.Empty<ushort>();
    }
}
