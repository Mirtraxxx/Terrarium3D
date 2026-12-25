using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ObjectData;

namespace Terrarium3D.Tests;

// LandShape.Round on a stretch of land copied from the user's screenshots: a big hill with a
// cave mouth under it, a bent burrow, a narrow crack and a shaft with a shelf; then a lake and a house.
internal static class ReliefChecks
{
    internal const int Surface = 330, Hill = 480, Holes = 640, Lake = 905, House = 965, Chasm = 255, Cut = 300;
    internal static int Width { get; private set; }

    private static double Tab(double x, params double[] t)
    {
        if (x <= t[0]) return t[1];
        for (int i = 2; i < t.Length; i += 2)
            if (x <= t[i]) return t[i - 1] + (t[i + 1] - t[i - 1]) * (x - t[i - 2]) / (t[i] - t[i - 2]);
        return t[^1];
    }

    internal static int Ground(int x)
    {
        double wave = 2.2 * Math.Sin(x * 0.11) + 1.4 * Math.Sin(x * 0.29);
        if (x is >= Lake - 6 and <= Lake + 40 or >= House - 5 and <= House + 25) return 266;
        if (x < Hill - 80 || x > Holes + 220) return (int)(266 + (x is > Lake - 25 and < House + 45 ? 0 : 1) * (wave * 1.5 + 5 * Math.Sin(x * 0.031)));
        if (x < Holes)
        {
            double h = x - Hill, dx = h - 32.5, q = Math.Abs(dx) / (dx > 0 ? 28 : 38);
            double land = Tab(h, -80, 54, -40, 66, -8, 74, 20, 78, 68, 77.4, 90, 78, 100, 79.6, 108, 83, 118, 85, 160, 88);
            double dome = q < 1 ? 77.5 + 43 * Math.Pow(1 - Math.Pow(q, 2.4), dx > 0 ? 0.385 : 0.5) : 0;
            if (h is > 48 and < 68) land = Tab(h, 48, 65.5, 58, 66, 66, 70, 68, 76);
            return 320 - (int)Math.Round(Math.Max(dome, land));
        }
        double g = Tab(x - Holes, 0, 89, 16, 96, 18, 99, 20, 103, 25, 110.5, 31, 115.5, 41, 115.5, 52, 108, 54, 114, 75, 113, 84, 111, 100, 112,
            128, 111.5, 150, 112, 158, 110.6, 174, 111.5, 176, 104, 187, 97, 192, 91, 204, 86, 220, 86);
        return 352 - (int)Math.Round(g);
    }

    internal static void Build(int width = 1200)
    {
        SyntheticWorld.Build();
        Width = width;
        Main.maxTilesX = width;
        Main.maxTilesY = 700;
        Main.worldSurface = Surface;
        Main.rockLayer = 420;
        Main.spawnTileX = 600;
        Main.spawnTileY = 240;
        Main.tile = Headless.NewTilemap(width + 1, 701);
        var rng = new Random(5);
        for (int x = 0; x < width; x++)
        {
            int g = Ground(x);
            for (int y = g; y < 700; y++)
            {
                double patch = Math.Sin(x * 0.21 + 2 * Math.Sin(y * 0.13)) * Math.Sin(y * 0.24 + Math.Sin(x * 0.09));
                Set(x, y, y > g + 4 && patch > 0.72 ? TileID.Stone : y > g + 4 && patch < -0.86 ? TileID.ClayBlock : y > Surface + 40 ? TileID.Stone : TileID.Dirt);
                if (y > g + 1) Main.tile[x, y].WallType = WallID.DirtUnsafe;
            }
        }
        // The cave under the hill, then its tunnel.
        for (int x = Hill + 21; x < Hill + 62; x++)
        {
            double h = x - Hill;
            int roof = 320 - (int)Tab(h, 21, 82, 24, 84.3, 31, 85.2, 41, 87.2, 48, 89.3, 60, 90.4);
            int floor = 320 - (int)Tab(h, 21, 76, 24, 73.6, 31, 72.4, 36, 70, 40, 68, 44, 66);
            for (int y = roof; y < floor; y++) Dig(x, y);
        }
        Tunnel(3, Hill + 41, 253, Hill + 20, 258, Hill + 4, 272, Hill - 30, 284, Hill - 52, 300);
        // The bent burrow, the crack, the shaft with its shelf, and two caves nobody sees from above.
        Tunnel(6, Holes + 52, 245, Holes + 60, 252, Holes + 69, 259.5, Holes + 74, 268, Holes + 72, 276, Holes + 65.6, 280);
        Tunnel(1.6, Holes + 84, 241, Holes + 90, 247, Holes + 99, 259);
        for (int y = 230; y < 262; y++)
        {
            int left = y < 251 ? 128 : 133, right = y < 254 ? 143 : 143 - (y - 254);
            for (int x = left + Math.Max(0, y - 257); x <= right; x++) Dig(Holes + x, y);
        }
        for (int x = Holes + 128; x < Holes + 131; x++) for (int y = 238; y < 243; y++) Set(x, y, TileID.Dirt);
        Tunnel(9, Holes + 118, 272, Holes + 120, 273);
        Tunnel(8, Holes + 160, 266, Holes + 161, 270);
        // A chasm lined with ebonstone, and a hill with a tunnel all the way under it.
        for (int x = Chasm - 9; x <= Chasm + 9; x++)
            for (int y = Ground(x); y < Surface + 30; y++)
                if (Math.Abs(x - Chasm) <= 4) Dig(x, y); else Set(x, y, TileID.Ebonstone);
        for (int x = Cut; x <= Cut + 80; x++)
            for (int y = 247; y < 254; y++)
            {
                Set(x, y, TileID.Dirt);
                for (int below = 254; below < Ground(x); below++) Main.tile[x, below].WallType = WallID.FlowerUnsafe;
            }
        Tunnel(9, Chasm - 30, Surface + 26, Chasm + 30, Surface + 28);
        // Lake: 30 wide, 9 deep.
        for (int x = Lake; x <= Lake + 30; x++)
        {
            double u = (x - Lake - 15) / 15.5;
            for (int y = 266; y <= 266 + (int)(9 * Math.Sqrt(Math.Max(0, 1 - u * u))); y++)
            {
                Dig(x, y);
                if (y > 266) { Tile t = Main.tile[x, y]; t.LiquidAmount = 255; }
            }
        }
        for (int x = 1; x < width - 1; x++)
            for (int y = 180; y < Surface + 30; y++)
            {
                if (Main.tile[x, y] is not { HasTile: true, TileType: TileID.Dirt }) continue;
                for (int i = 0; i < 9; i++)
                    if (!Main.tile[x + i % 3 - 1, y + i / 3 - 1].HasTile) { Main.tile[x, y].TileType = TileID.Grass; break; }
            }
        for (int x = House; x <= House + 14; x++)
            for (int y = 257; y <= 266; y++)
            {
                bool shell = x == House || x == House + 14 || y == 257 || y == 266;
                Dig(x, y);
                if (shell) Set(x, y, TileID.WoodBlock);
                Main.tile[x, y].WallType = shell ? (ushort)0 : WallID.Wood;
            }
        World3D.Reset();
    }

    private static void Set(int x, int y, ushort type)
    {
        Tile t = Main.tile[x, y];
        t.HasTile = true;
        t.TileType = type;
    }

    private static void Dig(int x, int y)
    {
        Tile t = Main.tile[x, y];
        t.HasTile = false;
    }

    private static void Tunnel(double radius, params double[] at)
    {
        for (int i = 0; i + 3 < at.Length; i += 2)
            for (double t = 0; t <= 1; t += 0.02)
            {
                double cx = at[i] + (at[i + 2] - at[i]) * t, cy = at[i + 1] + (at[i + 3] - at[i + 1]) * t;
                for (int x = (int)(cx - radius); x <= cx + radius; x++)
                    for (int y = (int)(cy - radius); y <= cy + radius; y++)
                        if ((x - cx) * (x - cx) + (y - cy) * (y - cy) <= radius * radius) Dig(x, y);
            }
    }

    private static int Top(int x, int z)
    {
        int y = 150;
        while (y < 400 && !World3D.IsSolid(x, y, z)) y++;
        return y;
    }

    private static string Middle()
    {
        var shape = new System.Text.StringBuilder();
        for (int x = 300; x < 900; x += 3)
            for (int y = 190; y < Surface; y++)
                for (int z = World3D.HomeZ - 1; z <= World3D.HomeZ + 1; z++)
                    shape.Append(World3D.IsSolid(x, y, z) ? '#' : '.');
        return shape.ToString();
    }

    // What is drawn (FillVoxels) and what is walked on (TryGetTileType) are the same land.
    private static void Alike(string when)
    {
        const int Width = 120, Height = 90;
        var cells = new ushort[Width * Height * World3D.Depth];
        World3D.FillVoxels(Hill, 200, Width, Height, cells);
        for (int i = 0; i < cells.Length; i++)
        {
            int z = i % World3D.Depth, tile = i / World3D.Depth, x = Hill + tile % Width, y = 200 + tile / Width;
            int type = World3D.TryGetTileType(x, y, z, out ushort found) ? found + 1 : 0;
            Checks.Assert(cells[i] == type, $"{when}: {cells[i]} drawn, {type} walked on at {x},{y},{z}");
        }
    }

    // Hills and holes lie anywhere between the two glasses, and there the 2D map's layer is with them.
    private static void Spread()
    {
        if (typeof(TileObjectData).GetField("_data", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null) == null)
            TileObjectData.Initialize();
        Build();
        var middle = new bool[Width, Main.maxTilesY];
        for (int x = 0; x < Width; x++)
            for (int y = 200; y < Main.maxTilesY; y++)
                middle[x, y] = World3D.IsSolid(x, y, World3D.HomeZ);
        Relief3D.SetShape(LandShape.Round);
        int nearest = World3D.Depth, farthest = 0;
        for (int x = 1; x < Width - 1; x++)
        {
            int home = World3D.Home(x, Ground(x) - 1);
            (nearest, farthest) = (Math.Min(nearest, home), Math.Max(farthest, home));
            Checks.Assert(Math.Abs(home - World3D.Home(x + 1, Ground(x) - 1)) <= 1, $"the 2D map's layer jumps at {x}");
            for (int y = 200; y < Main.maxTilesY; y++)
                Checks.Assert(World3D.IsSolid(x, y, World3D.Home(x, y)) == middle[x, y], $"the 2D map is not on its layer at {x},{y}");
        }
        Checks.Assert(nearest < 24 && farthest > 72, $"hills and holes only lie between layers {nearest} and {farthest}");
        foreach (var (from, to, what) in new[] { (Holes + 130, Holes + 144, "shaft"), (Holes + 90, Holes + 98, "crack") })
            Checks.Assert(Math.Abs(World3D.Home(from, 262) - World3D.Home(to, 262)) <= 2, $"the {what} is slanted");
        Alike("spread out");

        // Off the middle, a tile of the 2D map is mined, built and used where it is.
        int at = Enumerable.Range(Hill, 300).First(x => Math.Abs(World3D.Home(x, Ground(x)) - World3D.HomeZ) > 25
            && Enumerable.Range(x, 6).All(i => Ground(i) == Ground(x)));
        int top = Ground(at), layer = World3D.Home(at, top);
        World3D.MineBlock(at, top, World3D.HomeZ);
        Checks.Assert(Main.tile[at, top].HasTile, "digging at the middle took the 2D tile");
        Checks.Assert(World3D.MineBlock(at, top, layer) && !Main.tile[at, top].HasTile, "digging on its layer left the 2D tile");
        Checks.Assert(World3D.PlaceBlock(at, top, layer, TileID.Stone) && Main.tile[at, top].HasTile, "a block on its layer is not in the 2D map");
        Checks.Assert(World3D.PlaceProp(at + 1, top - 1, layer, TileID.Torches) || World3D.Home(at + 1, top - 1) != layer, "no torch on its layer");
        Checks.Assert((int)World3D.GetPropZ(at + 1, top - 1, TileID.Torches) == World3D.Home(at + 1, top - 1), "the torch is drawn elsewhere");
        int bench = Enumerable.Range(at + 2, 3).First(x => World3D.Home(x, top - 1) != World3D.Home(x + 1, top - 1) || x == at + 4);
        int benchLayer = World3D.Home(bench, top - 1);
        Checks.Assert(Crafting3D.Place(bench, top - 1, benchLayer, TileID.WorkBenches, 0) && Main.tile[bench + 1, top - 1].TileType == TileID.WorkBenches,
            "no workbench on its layer");
        for (int x = bench; x <= bench + 1; x++)
        {
            Checks.Assert((int)World3D.GetPropZ(x, top - 1, TileID.WorkBenches) == benchLayer, "the workbench is drawn in two halves");
            Checks.Assert(Crafting3D.TryFindAt(x, top - 1, benchLayer, out _), "the workbench cannot be used where it stands");
        }
        var feet = new Vector2(at * 16 + 8, top * 16 - 8);
        Checks.Assert((int)World3D.HomeZAt(feet) == World3D.Home(at, top - 1), "the 2D position is on another layer");
        var player = new Player3D();
        player.SyncFromTerraria(new Player { position = feet - new Vector2(10, 34) });
        Checks.Assert(player.CurrentLayer == player.HomeLayer + 1 && Math.Abs(player.Position.Z - layer) <= 2, "3D starts off the 2D map's layer");
        Alike("after building");
        Relief3D.SetShape(LandShape.Stretched);
        World3D.Reset();
    }

    // From the user's screenshots: a patch of ice and a narrow pond in the 2D map were a straight
    // stripe and a canal from glass to glass, and walls the 2D map has over the ground hung at the glass.
    private static void Stripes()
    {
        const int Ice = 100, Pond = 170, Flowers = 130;
        Build();
        for (int x = Ice; x < Ice + 12; x++)
            for (int y = Ground(x); y < Ground(x) + 30; y++) Set(x, y, TileID.IceBlock);
        for (int x = Pond; x < Pond + 3; x++)
            for (int y = Ground(x) - 2; y < 276; y++)
            {
                Dig(x, y);
                if (y >= 268) { Tile t = Main.tile[x, y]; t.LiquidAmount = 255; }
            }
        for (int x = Flowers; x < Flowers + 20; x++)
            for (int y = Ground(x) - 12; y < Ground(x); y++) Main.tile[x, y].WallType = WallID.FlowerUnsafe;
        World3D.Reset();
        Relief3D.SetShape(LandShape.Round);
        int depth = World3D.Depth;
        for (int x = Ice; x < Ice + 12; x++)
        {
            int iced = Enumerable.Range(0, depth).Count(z => World3D.TryGetTileType(x, Top(x, z), z, out ushort type) && type == TileID.IceBlock);
            Checks.Assert(iced > 0 && iced < depth * 3 / 4, $"ice runs straight across {iced} of {depth} layers at {x}");
        }
        for (int x = Pond; x < Pond + 3; x++)
        {
            int wet = Enumerable.Range(0, depth).Count(z => Liquid3D.TryGetFill(x, 270, z, out _, out _));
            Checks.Assert(wet > 0 && wet < depth / 2, $"the pond is a canal across {wet} of {depth} layers");
        }
        foreach (int z in new[] { 0, depth - 1 })
            for (int x = Flowers; x < Flowers + 20; x++)
                Checks.Assert(Relief3D.Uncovered(x, Ground(x) - 9, z, depth), $"a sheet of wall hangs over the ground at the glass at {x}");
        Relief3D.SetShape(LandShape.Stretched);
        World3D.Reset();
    }

    // An island low over a hill was pushed aside with the hill's slice, and only a thin cut of its house was left.
    private static void LowIsland()
    {
        Build();
        Relief3D.SetShape(LandShape.Round);
        int middle = Enumerable.Range(Hill - 60, 120).MaxBy(x => Math.Abs(World3D.Home(x, Ground(x) - 1) - World3D.HomeZ));
        Checks.Assert(Math.Abs(World3D.Home(middle, Ground(middle) - 1) - World3D.HomeZ) > 12, "the hill is in the middle");
        int top = Enumerable.Range(middle - 20, 41).Min(Ground) - 26;
        for (int x = middle - 20; x <= middle + 20; x++)
        {
            int thick = (int)Math.Round(11 * Math.Sqrt(Math.Max(0, 1 - Math.Pow((x - middle) / 20.0, 2))));
            for (int y = top; y <= top + thick; y++) Set(x, y, y == top ? TileID.Grass : y < top + thick - 2 ? TileID.Dirt : TileID.Cloud);
        }
        World3D.Reset();
        Checks.Assert(SkyIsland3D.TryFind(middle, top, out var island), "no island found");
        for (int x = island.X0; x < island.X0 + island.W; x++)
            for (int y = island.Y0; y < island.Y0 + island.H; y++)
                Checks.Assert(World3D.Home(x, y) == World3D.HomeZ, $"the island is {World3D.Home(x, y) - World3D.HomeZ} layers off at {x},{y}");
        Relief3D.SetShape(LandShape.Stretched);
        World3D.Reset();
    }

    // A Living Tree of vanilla's own making, off the middle: in the way, but not a wall.
    // The user's jungle shelf: land 100 wide over a gap, held up by nothing but a wall, with pools on it.
    internal const int Shelf = 290;
    internal static void BuildShelf()
    {
        Build();
        for (int x = Shelf; x <= Shelf + 100; x++)
        {
            int top = 240 + (int)Math.Round(1.5 * Math.Sin(x * 0.2)), ground = Ground(x);
            for (int y = 225; y < ground; y++) Dig(x, y);
            for (int y = top; y < top + 7; y++) Set(x, y, y == top || y == top + 6 ? TileID.Grass : TileID.Dirt);
            for (int y = top + 1; y < ground; y++) Main.tile[x, y].WallType = WallID.FlowerUnsafe;
        }
        foreach (var (from, to) in new[] { (Shelf + 14, Shelf + 50), (Shelf + 66, Shelf + 80) })
            for (int x = from; x <= to; x++)
                for (int y = 241; y < 244; y++)
                {
                    Dig(x, y - 3);
                    Dig(x, y);
                    Tile t = Main.tile[x, y];
                    t.LiquidAmount = 255;
                }
        for (int x = Shelf - 24; x <= Shelf - 14; x++) // and a ledge in the air with water on it
        {
            Set(x, 240, TileID.Dirt);
            if (x is Shelf - 24 or Shelf - 14) Set(x, 239, TileID.Dirt);
            else { Tile t = Main.tile[x, 239]; t.LiquidAmount = 255; }
        }
        World3D.Reset();
    }

    private static void Shelves()
    {
        BuildShelf();
        foreach (LandShape shape in new[] { LandShape.Centered, LandShape.Round })
        {
            Relief3D.SetShape(shape);
            int depth = World3D.Depth, layers = 0, wide = 0;
            for (int x = Shelf + 30; x <= Shelf + 70; x += 10)
            {
                int home = World3D.Home(x, 243);
                int high = Enumerable.Range(0, depth).Count(z => Top(x, z) < Ground(x) - 14);
                Checks.Assert(high >= 20 && high <= 72, $"{shape}: at {x} the shelf stands on {high} of {depth} layers");
                Checks.Assert(!World3D.IsSolid(x, Ground(x) - 6, World3D.Home(x, Ground(x) - 6) + 4), $"{shape}: the gap under the shelf is shut at {x}");
            }
            // Every water block has water or a wall on all sides and below, but where the 2D map spills it.
            for (int x = Shelf + 13; x <= Shelf + 81; x++)
                for (int y = 238; y < 246; y++)
                    for (int z = 0; z < depth; z++)
                    {
                        if (!Liquid3D.TryGetFill(x, y, z, out _, out _)) continue;
                        layers = Math.Max(layers, Math.Abs(z - World3D.Home(x, y)));
                        wide++;
                        foreach (var (dx, dy, dz) in new[] { (1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, 0, 1), (0, 0, -1) })
                            Checks.Assert(z + dz < 0 || z + dz >= depth || World3D.IsSolid(x + dx, y + dy, z + dz) || Liquid3D.TryGetFill(x + dx, y + dy, z + dz, out _, out _)
                                || Math.Abs(z + dz - World3D.Home(x + dx, y + dy)) <= 1, $"{shape}: the pool is open at {x + dx},{y + dy},{z + dz}");
                    }
            // Water in the air keeps to its ledge: no layer has it over open ground.
            for (int x = 1; x < Width - 1; x++)
                for (int z = 0; z < depth; z++)
                    if (Relief3D.GroundRow(x, z, depth) is > 0 and int row && Math.Abs(z - World3D.Home(x, row)) > 3)
                        for (int y = 200; y < row; y++)
                            Checks.Assert(!Liquid3D.TryGetFill(x, y, z, out _, out _), $"{shape}: water hangs in the air at {x},{y},{z}");
            Checks.Assert(wide > 800 && layers is >= 6 and <= 30, $"{shape}: the pool has {wide} blocks and goes {layers} layers from its slice");
        }
        Relief3D.SetShape(LandShape.Stretched);
        World3D.Reset();
    }

    private static void Tree()
    {
        Build(2400);
        WorldGen._genRand = new Terraria.Utilities.UnifiedRandom(11);
        const int X = 1350;
        int ground = Ground(X);
        for (int x = X - 52; x <= X + 52; x++)
            for (int y = 150; y < ground - 3; y++) Dig(x, y);
        WorldGen.gen = true;
        try { Checks.Assert(WorldGen.GrowLivingTree(X, ground - 1), "vanilla grew no Living Tree here"); }
        finally { WorldGen.gen = false; }
        Relief3D.SetShape(LandShape.Round);
        int home = World3D.Home(X, ground - 1), depth = World3D.Depth;
        Checks.Assert(Math.Abs(home - World3D.HomeZ) >= 10, "the tree stands in the middle");
        // The hollow goes down to its rooms as it does in 2D, and leaves no trench beside it.
        int hollow = 0;
        for (int y = ground - 20; y < Surface + 40; y++)
            for (int x = X - 40; x <= X + 40; x++)
                if (Main.tile[x, y].WallType == WallID.LivingWoodUnsafe && !Main.tile[x, y].HasTile)
                    for (int off = -1; off <= 1; off++, hollow++)
                        Checks.Assert(!World3D.IsSolid(x, y, World3D.Home(x, y) + off), $"the hollow is shut at {x},{y}");
        Checks.Assert(hollow > 900, "the tree has no hollow");
        for (int x = X - 12; x <= X + 12; x++)
            for (int z = 4; z < depth - 4; z++)
                if (Relief3D.GroundRow(x, z, depth) is > 0 and int row && Math.Abs(z - home) > 12)
                    for (int y = row; y < row + 6; y++)
                        Checks.Assert(World3D.IsSolid(x, y, z), $"a trench beside the trunk at {x},{y},{z}");

        // Walkers: 1 wide, 3 high, jumping 5.
        const int Left = X - 70, Wide = 141;
        int top = ground - 60, high = 100;
        bool Free(int x, int y, int z) => x >= 0 && x < Wide && y >= 3 && y < high && z >= 1 && z < depth - 1
            && !World3D.IsSolid(Left + x, top + y, z) && !World3D.IsSolid(Left + x, top + y - 1, z) && !World3D.IsSolid(Left + x, top + y - 2, z);
        bool Crosses(int start, int from, int to, int climb)
        {
            var seen = new HashSet<(int, int, int, int)>();
            var next = new Queue<(int X, int Y, int Z, int Rise)>();
            void Go(int x, int y, int z, int rise)
            {
                if (z < from || z > to || y < ground - top - climb || !Free(x, y, z)) return;
                if (y + 1 < high && World3D.IsSolid(Left + x, top + y + 1, z)) rise = 0;
                if (seen.Add((x, y, z, rise))) next.Enqueue((x, y, z, rise));
            }
            Go(2, Top(Left + 2, start) - 1 - top, start, 0);
            while (next.TryDequeue(out var at))
            {
                if (at.X >= Wide - 3) return true;
                if (at.Rise < 5) Go(at.X, at.Y - 1, at.Z, at.Rise + 1);
                Go(at.X, at.Y + 1, at.Z, 5);
                Go(at.X - 1, at.Y, at.Z, at.Rise); Go(at.X + 1, at.Y, at.Z, at.Rise);
                Go(at.X, at.Y, at.Z - 1, at.Rise); Go(at.X, at.Y, at.Z + 1, at.Rise);
            }
            return false;
        }
        // Its roots are a wall from glass to glass with one gate: past it only by climbing them.
        Checks.Assert(Crosses(home, 1, depth - 2, 8), "no way through the tree without mining");
        int gate = home + (home > World3D.HomeZ ? -13 : 13);
        Checks.Assert(!Crosses(gate + 7, gate + 7, depth - 2, 5), "the tree is not in the way behind the gate");
        Checks.Assert(!Crosses(gate - 7, 1, gate - 7, 5), "the tree is not in the way before the gate");
    }

    public static void Run()
    {
        try
        {
            Build();
            string middle = Middle();
            Relief3D.SetShape(LandShape.Centered);
            Checks.Assert(middle == Middle(), "the middle three layers changed");
            int home = World3D.HomeZ, top = Ground(Hill + 32);
            foreach (int side in new[] { -1, 1 })
            {
                int fall = Top(Hill + 32, home + side * 44) - top, half = Top(Hill + 32, home + side * 20) - top;
                Checks.Assert(fall >= 24, $"the hill is only {fall} rows lower near the glass");
                Checks.Assert(half > 1 && half < fall, $"the hill does not slope down to the glass: {half} then {fall} rows");
                Checks.Assert(World3D.IsSolid(Holes + 137, 252, home + side * 22), "the shaft runs on like a trench");
                Checks.Assert(!World3D.IsSolid(Holes + 137, 252, home + side * 5), "the shaft is not round");
                Checks.Assert(World3D.IsSolid(Holes + 94, 252, home + side * 9), "the crack runs on like a trench");
                Checks.Assert(!World3D.IsSolid(Hill + 45, 250, home + side * 9), "the cave mouth is a slit");
                Checks.Assert(World3D.IsSolid(Hill + 30, 243, home + side * 34), "the cave runs out through the glass");
                Checks.Assert(!World3D.IsSolid(House + 7, 262, home + side * 3), "the house was filled in");
            }
            // Every water block has water or a wall on all sides and below.
            for (int x = Lake - 2; x <= Lake + 32; x++)
                for (int y = 267; y < 277; y++)
                    for (int z = 0; z < World3D.Depth; z++)
                    {
                        if (Main.tile[x, y].LiquidAmount == 0 || World3D.IsSolid(x, y, z)) continue;
                        foreach (var (dx, dy, dz) in new[] { (1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, 0, 1), (0, 0, -1) })
                            Checks.Assert(z + dz < 0 || z + dz >= World3D.Depth || Main.tile[x + dx, y + dy].LiquidAmount > 0
                                || World3D.IsSolid(x + dx, y + dy, z + dz), $"the lake is open at {x + dx},{y + dy},{z + dz}");
                    }

            ushort At(int x, int y, int z) => World3D.TryGetTileType(x, y, z, out ushort t) ? t : ushort.MaxValue;
            foreach (int side in new[] { -1, 1 })
            {
                int far = home + side * 30, near = home + side * 11;
                Checks.Assert(At(Chasm, Top(Chasm, far), far) == TileID.Grass && At(Chasm + 7, Top(Chasm + 7, far), far) == TileID.Grass,
                    "the chasm leaves a stripe across the land");
                for (int x = Chasm - 20; x <= Chasm + 20; x++)
                    for (int z = 4; z < World3D.Depth - 4; z++)
                        Checks.Assert(Math.Abs(z - home) < 3 || Top(x, z) >= Relief3D.GroundRow(x, z, World3D.Depth), $"a ridge is left beside the chasm at {x},{z}");
                Checks.Assert(At(Chasm, 285, near) == TileID.Ebonstone, $"the chasm's end is not ebonstone but {At(Chasm, 285, near)}");
                Checks.Assert(Top(Cut + 40, home + side * 6) <= 250, "a hill with a tunnel under it is gone off the middle");
            }
            Alike("untouched");
            World3D.EditTiles(Hill + 32, top, () => Dig(Hill + 32, top));
            Alike("after digging");
            // The slope behind the hill is inside it in 2D, but open to the sky: grass in daylight.
            int slope = Top(Hill + 32, home + 30);
            Checks.Assert(World3D.TryGetTileType(Hill + 32, slope, home + 30, out ushort cover) && cover == TileID.Grass,
                "the slope of the hill is bare");
            DaylightChecks.Far((renderer, _) =>
            {
                Color lit = DaylightChecks.Brightest(renderer, Hill + 32, slope - 0.5f, 1, 1, Renderer3D.Layer.Opaque, Renderer3D.Layer.GrassTop);
                Checks.Assert(lit.R > 200, $"the slope of the hill is dark ({lit})");
            }, Hill + 32, 230);

            Relief3D.SetShape(LandShape.Stretched);
            Checks.Assert(Top(Hill + 32, home + 20) - top <= 2, "switching back did not bring the stretched hill back");

            Spread();
            Shelves();
            Tree();
            Stripes();
            LowIsland();

            Build(8400);
            Natural3D.Ensure();
            Natural3D.GroundTop(0);
            Relief3D.SetShape(LandShape.Round);
            var watch = Stopwatch.StartNew();
            World3D.IsSolid(Hill, 250, 5);
            Console.WriteLine($"  round land of a large world: {watch.ElapsedMilliseconds} ms");
        }
        finally
        {
            Relief3D.SetShape(LandShape.Stretched);
            World3D.Reset();
        }
    }
}
