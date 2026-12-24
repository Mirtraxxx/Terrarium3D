using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Terraria;
using Terraria.ID;

namespace Terrarium3D.Tests;

// Wide caves: big caverns open far into the depth, tunnels do not, and nothing
// else moves.
public static class DepthWideChecks
{
    private const int W = SyntheticWorld.Width, H = SyntheticWorld.Height;

    // Looked up by name, so this also runs (and fails) on code with a single width.
    internal static void Width(string name)
    {
        PropertyInfo field = typeof(World3D).Assembly.GetType("Terrarium3D.CaveDepth3D")
            .GetProperty("Width", BindingFlags.NonPublic | BindingFlags.Static);
        field?.SetValue(null, Enum.Parse(field.PropertyType, name));
        World3D.Reset();
        RefWorld3D.Reset();
    }

    // A big cavern with a pool, a cabin and ore in it, and a long low tunnel.
    private static void Build()
    {
        SyntheticWorld.Build();
        for (int x = 20; x < 300; x++)
            for (int y = 185; y < 290; y++)
            {
                SyntheticWorld.Set(x, y, TileID.Stone);
                SyntheticWorld.Wall(x, y, WallID.CaveUnsafe);
                Tile t = Main.tile[x, y];
                t.LiquidAmount = 0;
            }
        // The cavern: 90 x 30, flat floored.
        for (int x = 40; x < 130; x++)
        {
            double u = (x - 85) / 45.0;
            int top = 232 - 6 - (int)(24 * Math.Sqrt(Math.Max(0, 1 - u * u)));
            for (int y = top; y < 232; y++)
                SyntheticWorld.Clear(x, y);
        }
        SyntheticWorld.Pool(100, 232, 108, 233, LiquidID.Water);
        SyntheticWorld.Room(56, 224, 66, 231, TileID.WoodBlock, WallID.Wood);
        for (int x = 72; x < 78; x++)
            SyntheticWorld.Set(x, 232, TileID.Gold);
        // The tunnel: 4 high, winding.
        for (int x = 160; x < 280; x++)
            for (int y = 0; y < 4; y++)
                SyntheticWorld.Clear(x, 230 + y + (int)Math.Round(3 * Math.Sin(x * 0.07)));
        World3D.Reset();
        RefWorld3D.Reset();
    }

    private static ushort[] Fill()
    {
        var cells = new ushort[W * H * World3D.Depth];
        World3D.FillVoxels(0, 0, W, H, cells);
        return cells;
    }

    private static bool Solid(int cell) => cell != 0 && Main.tileSolid[cell - 1] && !Main.tileSolidTop[cell - 1];

    // Open layers in each air tile of a region.
    private static List<int> Widths(ushort[] cells, int x0, int x1, int y0, int y1)
    {
        int depth = World3D.Depth;
        var widths = new List<int>();
        for (int x = x0; x < x1; x++)
            for (int y = y0; y < y1; y++)
            {
                if (Main.tile[x, y].HasTile) continue;
                int open = 0;
                for (int z = 0; z < depth; z++)
                    if (!Solid(cells[(y * W + x) * depth + z])) open++;
                widths.Add(open);
            }
        widths.Sort();
        return widths;
    }

    private static bool Untouchable(int x, int y)
    {
        for (int dx = -2; dx <= 2; dx++)
            for (int dy = -2; dy <= 2; dy++)
            {
                if (x + dx < 0 || x + dx >= W || y + dy < 0 || y + dy >= H) continue;
                Tile t = Main.tile[x + dx, y + dy];
                if (t.LiquidAmount > 0 || t.WallType != WallID.None && (Main.wallHouse[t.WallType]
                    || World3D.IsConstructedRoomWall(t.WallType)))
                    return true;
            }
        return false;
    }

    public static void Run()
    {
        string[] names = { "Larga", "Gigante" };
        PropertyInfo field = typeof(World3D).Assembly.GetType("Terrarium3D.CaveDepth3D")
            .GetProperty("Width", BindingFlags.NonPublic | BindingFlags.Static);
        object shipped = field?.GetValue(null);
        try
        {
            Width("Today");
            Build();
            int depth = World3D.Depth, home = World3D.HomeZ, surface = (int)Main.worldSurface;
            ushort[] today = Fill();
            var hallToday = Widths(today, 70, 100, 210, 228);
            var tunnelToday = Widths(today, 180, 260, 224, 240);
            long floatToday = Floating(today);

            foreach (var (name, least, most) in new[] { ("Larga", 54, 70), ("Gigante", 72, 90) })
            {
                Width(name);
                ushort[] wide = Fill();
                var hall = Widths(wide, 70, 100, 210, 228);
                var tunnel = Widths(wide, 180, 260, 224, 240);
                int median = hall[hall.Count / 2], narrow = tunnel[tunnel.Count / 2];
                Console.WriteLine($"  {name,-8} cavern: {hallToday[hallToday.Count / 2]} -> {median} open layers "
                    + $"(10% {hall[hall.Count / 10]}, 90% {hall[hall.Count * 9 / 10]}); "
                    + $"tunnel: {tunnelToday[tunnelToday.Count / 2]} -> {narrow} (widest {tunnel[^1]})");
                Checks.Assert(median >= least && median <= most, $"{name}: a big cavern opens {median} of {depth} layers");
                Checks.Assert(narrow <= tunnelToday[tunnelToday.Count / 2] + 2 && tunnel[^1] <= tunnelToday[^1] + 4,
                    $"{name}: the tunnel widened to {narrow} (widest {tunnel[^1]})");
                Checks.Assert(hall[hall.Count * 9 / 10] - hall[hall.Count / 10] >= 10, $"{name}: the cavern is equally wide everywhere");

                long pillars = 0, rubble = 0;
                for (int y = 0; y < H; y++)
                    for (int x = 0; x < W; x++)
                    {
                        bool keep = Untouchable(x, y), air = !Main.tile[x, y].HasTile;
                        for (int z = 0; z < depth; z++)
                        {
                            int i = (y * W + x) * depth + z;
                            int a = today[i], b = wide[i];
                            Checks.Assert(Math.Abs(z - home) > 1 || a == b, $"{name}: HomeZ +/- 1 changed at {x},{y},{z}");
                            Checks.Assert(!keep || a == b, $"{name}: changed beside a room or liquid at {x},{y},{z}: {a} -> {b}");
                            Checks.Assert(Ore(a) == Ore(b) && (!Ore(a) || a == b), $"{name}: ore changed at {x},{y},{z}: {a} -> {b}");
                            Checks.Assert(y < surface || z != 0 && z != depth - 1 || !Solid(a) || Solid(b),
                                $"{name}: hole in the glass at {x},{y},{z}");
                        }
                        // Rock standing free in the cavern's air, far from the middle and from any 2D rock.
                        if (air && x >= 70 && x < 100 && y >= 214 && y < 224)
                            for (int z = home - 36; z <= home + 36; z++)
                                if (Math.Abs(z - home) >= 16 && Solid(wide[(y * W + x) * depth + z])
                                    && !Solid(wide[(y * W + x) * depth + z - 4]) && !Solid(wide[(y * W + x) * depth + z + 4]))
                                    pillars++;
                        // The row over the flat 2D floor, which used to be bare from end to end.
                        if (x >= 70 && x < 98 && y == 231)
                            for (int z = home - 24; z <= home + 24; z++)
                                if (Math.Abs(z - home) >= 5 && Solid(wide[(y * W + x) * depth + z]))
                                    rubble++;
                    }
                Checks.Assert(pillars > 50, $"{name}: a bare hangar ({pillars} pillar voxels)");
                Checks.Assert(rubble > 40, $"{name}: the floor still runs flat into the depth ({rubble} raised)");
                long floating = Floating(wide);
                Checks.Assert(floating <= floatToday, $"{name}: {floating} floating voxels, {floatToday} today");
            }

            // The other depth promises (the suite runs them on the shipped width).
            foreach (string name in names)
            {
                if (field != null && name == shipped.ToString()) continue;
                Width(name);
                DepthChecks.Rules();
                DepthChecks.Edits();
                DepthChecks.Chests();
            }
        }
        finally
        {
            if (field != null)
                field.SetValue(null, shipped);
            World3D.Reset();
            RefWorld3D.Reset();
        }
    }

    private static bool Ore(int cell) => cell != 0
        && (cell - 1 < TileID.Sets.Ore.Length && TileID.Sets.Ore[cell - 1] || cell - 1 is >= 63 and <= 68);

    // Solid voxels cut off from the biggest body of solid.
    private static long Floating(ushort[] c)
    {
        int d = World3D.Depth;
        var seen = new bool[c.Length];
        var queue = new int[c.Length];
        long all = 0, biggest = 0;
        for (int start = 0; start < c.Length; start++)
        {
            if (seen[start] || !Solid(c[start])) continue;
            int head = 0, tail = 0;
            queue[tail++] = start;
            seen[start] = true;
            void Visit(int j) { if (!seen[j] && Solid(c[j])) { seen[j] = true; queue[tail++] = j; } }
            while (head < tail)
            {
                int i = queue[head++], z = i % d, x = i / d % W, y = i / d / W;
                if (z > 0) Visit(i - 1);
                if (z < d - 1) Visit(i + 1);
                if (x > 0) Visit(i - d);
                if (x < W - 1) Visit(i + d);
                if (y > 0) Visit(i - W * d);
                if (y < H - 1) Visit(i + W * d);
            }
            all += tail;
            biggest = Math.Max(biggest, tail);
        }
        return all - biggest;
    }
}
