using System;
using System.Collections.Generic;
using Terraria;
using Terraria.GameContent.Generation;
using Terraria.ID;
using Terraria.Utilities;
using Terraria.WorldBuilding;

namespace Terrarium3D.Tests;

// Proves CaveHeight3D raises cave ceilings at 2x and 3x, keeps floors, protects the
// surface, ocean, underworld and tiny pockets, leaves Normal untouched, and repeats
// identically for the same seed without touching WorldGen.genRand.
public static class CaveHeightChecks
{
    private const int Width = 420, Height = 1200, Surface = 300, Rock = 440, Ocean = 70;

    public static void Run()
    {
        Headless.Init();
        CheckPassRegistration();

        var baseline = BuildWorld();
        var normal = RunMode(CaveHeight.Normal, 12345);
        AssertEqual(baseline, normal, "Normal must leave every tile identical");

        var dbl = RunMode(CaveHeight.Double, 12345);
        var dblAgain = RunMode(CaveHeight.Double, 12345);
        AssertEqual(dbl, dblAgain, "2x with the same seed must repeat identically");

        var dblOther = RunMode(CaveHeight.Double, 54321);
        Assert(!SameTiles(dbl, dblOther), "different seeds must vary the raised ceilings");

        var trp = RunMode(CaveHeight.Triple, 12345);
        var trpAgain = RunMode(CaveHeight.Triple, 12345);
        AssertEqual(trp, trpAgain, "3x with the same seed must repeat identically");

        var (nP25, nMed, nP75) = MeasureHeights(baseline);
        var (dP25, dMed, dP75) = MeasureHeights(dbl);
        var (tP25, tMed, tP75) = MeasureHeights(trp);

        Assert(dMed >= nMed * 1.5, $"2x median {dMed} did not grow enough over Normal {nMed}");
        Assert(dP75 > nP75 * 1.5, $"2x p75 {dP75} did not grow enough over Normal {nP75}");
        Assert(tMed > dMed && tMed >= nMed * 2.0, $"3x median {tMed} should beat 2x {dMed} and >=2x Normal {nMed}");
        Assert(tP75 > dP75, $"3x p75 {tP75} should exceed 2x p75 {dP75}");

        foreach (var (name, tiles) in new[] { ("2x", dbl), ("3x", trp) })
        {
            CheckFloorsKept(baseline, tiles, name);
            CheckProtectedZones(baseline, tiles, name);
            CheckTinyPocket(baseline, tiles, name);
            CheckNoFallingOverAir(tiles, name);
        }
    }

    private static void CheckPassRegistration()
    {
        var tasks = new List<GenPass>
        {
            new PassLegacy("Tunnels", (_, _) => { }, 10),
            new PassLegacy("Shinies", (_, _) => { }, 10),
            new PassLegacy("Webs", (_, _) => { }, 10),
        };
        double weight = 30;
        CaveHeight3D.AddPasses(tasks, ref weight, CaveHeight.Normal, 12345);
        Assert(tasks.Count == 3 && weight == 30, "Normal must add no pass");

        CaveHeight3D.AddPasses(tasks, ref weight, CaveHeight.Double, 12345);
        Assert(tasks.Count == 4 && tasks[1].Name == CaveHeight3D.PassName && weight > 30,
            "2x must insert before Shinies");

        // Fallback when Shinies is removed by another mod.
        var fallback = new List<GenPass> { new PassLegacy("Webs", (_, _) => { }, 10) };
        double w2 = 10;
        CaveHeight3D.AddPasses(fallback, ref w2, CaveHeight.Triple, 12345);
        Assert(fallback.Count == 2 && fallback[0].Name == CaveHeight3D.PassName,
            "3x must fall back before Webs when Shinies is absent");

        // Missing all anchor passes must not crash or insert.
        var custom = new List<GenPass> { new PassLegacy("OtherModPass", (_, _) => { }, 10) };
        double w3 = 10;
        CaveHeight3D.AddPasses(custom, ref w3, CaveHeight.Double, 12345);
        Assert(custom.Count == 1 && w3 == 10, "unknown pass list must not crash or insert");
    }

    private static ushort[] RunMode(CaveHeight mode, int seed)
    {
        BuildWorld();
        _ = WorldGen.genRand;
        WorldGen._genRand = new UnifiedRandom(9999);
        int expectedRand = new UnifiedRandom(9999).Next();
        CaveHeight3D.Raise(mode, seed, Ocean);
        Assert(WorldGen.genRand.Next() == expectedRand, $"{mode} must not touch WorldGen.genRand");
        return Snapshot();
    }

    private static int GroundY(int x)
    {
        if (x < 60) return 320; // ocean basin
        return (int)Math.Round(290 + 14 * Math.Sin(x * 0.03) + 5 * Math.Cos(x * 0.09));
    }

    private static ushort[] BuildWorld()
    {
        Main.maxTilesX = Width;
        Main.maxTilesY = Height;
        Main.worldSurface = Surface;
        Main.rockLayer = Rock;
        Main.tile = Headless.NewTilemap(Width + 1, Height + 1);

        // Fill terrain: sky, ocean, hills, dirt, stone, ash underworld.
        for (int x = 0; x < Width; x++)
        {
            int g = GroundY(x);
            for (int y = 0; y < Height; y++)
            {
                Tile t = Main.tile[x, y];
                if (y < g)
                {
                    t.HasTile = false;
                    if (x < 60 && y >= 295) { t.LiquidType = LiquidID.Water; t.LiquidAmount = 255; }
                }
                else
                {
                    t.HasTile = true;
                    t.TileType = x < 60 && y < g + 25 ? TileID.Sand
                        : y == g ? TileID.Grass
                        : y < Rock ? TileID.Dirt
                        : y >= Height - 200 ? TileID.Ash
                        : TileID.Stone;
                    if (y > g + 2 && y < Rock) t.WallType = WallID.DirtUnsafe;
                }
            }
        }

        // Sky island above the surface (must not fool ground detection).
        for (int x = 150; x < 200; x++)
            for (int y = 140; y < 152; y++)
            {
                Tile t = Main.tile[x, y];
                t.HasTile = true;
                t.TileType = y < 146 ? TileID.Dirt : TileID.Cloud;
            }

        // Several realistic walkable tunnels (heights 4..7) across dirt and cavern layers,
        // spaced far enough apart vertically that 2x and 3x can raise them cleanly.
        CarveTunnel(90, 380, 355, 5);
        CarveTunnel(100, 370, 460, 6);
        CarveTunnel(95, 375, 560, 5);
        CarveTunnel(105, 365, 670, 6);
        CarveTunnel(90, 380, 790, 7);

        // Shallow cave close to the ground (ceiling ~15 below ground) and under ocean.
        CarveTunnel(120, 210, 314, 5);
        CarveTunnel(15, 55, 370, 5);

        // Cave inside the underworld cover zone (must not be touched).
        CarveTunnel(110, 260, Height - 210, 6);

        // Tiny pocket (3x4 = 12 cells < MinCave): must stay untouched.
        for (int x = 310; x < 313; x++)
            for (int y = 510; y < 514; y++)
            {
                Tile t = Main.tile[x, y];
                t.HasTile = false;
            }

        // Dungeon brick roof above one segment and sand above another (must stay intact).
        for (int x = 140; x < 160; x++)
        {
            Tile b = Main.tile[x, 552];
            b.TileType = TileID.BlueDungeonBrick;
            Tile s = Main.tile[x, 661];
            s.TileType = TileID.Sand;
        }

        return Snapshot();

        static void CarveTunnel(int x0, int x1, int baseY, int h)
        {
            for (int x = x0; x <= x1; x++)
            {
                int floor = baseY + (int)Math.Round(3 * Math.Sin(x * 0.08));
                int height = h + ((x / 7) & 1);
                for (int y = floor - height + 1; y <= floor; y++)
                {
                    Tile t = Main.tile[x, y];
                    t.HasTile = false;
                }
            }
        }
    }

    private static ushort[] Snapshot()
    {
        var snap = new ushort[Width * Height];
        for (int x = 0; x < Width; x++)
            for (int y = 0; y < Height; y++)
            {
                Tile t = Main.tile[x, y];
                snap[x * Height + y] = t.HasTile ? (ushort)(t.TileType + 1) : (ushort)0;
            }
        return snap;
    }

    private static bool Solid(ushort[] tiles, int x, int y)
    {
        ushort v = tiles[x * Height + y];
        if (v == 0) return false;
        int type = v - 1;
        return Main.tileSolid[type] && !Main.tileSolidTop[type];
    }

    private static (int P25, int Med, int P75) MeasureHeights(ushort[] tiles)
    {
        var heights = new List<int>();
        for (int x = 80; x < Width - 20; x++)
            for (int y = Surface + 30; y < Height - 250; y++)
            {
                if (Solid(tiles, x, y) || !Solid(tiles, x, y + 1)) continue;
                int h = 1;
                while (y - h > 0 && !Solid(tiles, x, y - h)) h++;
                if (h >= 3) heights.Add(h);
            }
        heights.Sort();
        Assert(heights.Count > 200, $"expected >200 walkable floor cells, found {heights.Count}");
        return (heights[heights.Count / 4], heights[heights.Count / 2], heights[heights.Count * 3 / 4]);
    }

    private static void CheckFloorsKept(ushort[] before, ushort[] after, string label)
    {
        for (int x = 80; x < Width - 20; x++)
            for (int y = Surface + 30; y < Height - 250; y++)
            {
                if (Solid(before, x, y) || !Solid(before, x, y + 1)) continue;
                int h = 1;
                while (y - h > 0 && !Solid(before, x, y - h)) h++;
                if (h >= 3)
                    Assert(Solid(after, x, y + 1), $"{label}: floor removed at ({x},{y + 1})");
            }
    }

    private static void CheckProtectedZones(ushort[] before, ushort[] after, string label)
    {
        for (int x = 0; x < Width; x++)
        {
            int g = GroundY(x);
            int safeTop = x < Ocean ? Rock : g + 14;
            for (int y = 0; y < safeTop; y++)
                Assert(before[x * Height + y] == after[x * Height + y],
                    $"{label}: opened surface/ocean cover at ({x},{y}) (ground={g})");
            for (int y = Height - 230; y < Height; y++)
                Assert(before[x * Height + y] == after[x * Height + y],
                    $"{label}: opened underworld cover at ({x},{y})");
        }
        // Dungeon brick strip must remain untouched.
        for (int x = 140; x < 160; x++)
            Assert(after[x * Height + 552] == TileID.BlueDungeonBrick + 1,
                $"{label}: dungeon brick carved at ({x},552)");
    }

    private static void CheckTinyPocket(ushort[] before, ushort[] after, string label)
    {
        for (int x = 308; x <= 315; x++)
            for (int y = 505; y <= 515; y++)
                Assert(before[x * Height + y] == after[x * Height + y],
                    $"{label}: tiny pocket changed at ({x},{y})");
    }

    private static void CheckNoFallingOverAir(ushort[] tiles, string label)
    {
        for (int x = 0; x < Width; x++)
            for (int y = 0; y < Height - 1; y++)
            {
                ushort v = tiles[x * Height + y];
                if (v != 0 && TileID.Sets.Falling[v - 1])
                    Assert(tiles[x * Height + y + 1] != 0, $"{label}: falling tile over air at ({x},{y})");
            }
    }

    private static bool SameTiles(ushort[] a, ushort[] b)
    {
        for (int i = 0; i < a.Length; i++)
            if (a[i] != b[i]) return false;
        return true;
    }

    private static void AssertEqual(ushort[] a, ushort[] b, string message)
        => Assert(SameTiles(a, b), message);

    private static void Assert(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }
}
