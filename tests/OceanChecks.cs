using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.ID;
namespace Terrarium3D.Tests;

// Ocean fixture: x=2..65, seabed sloping from y=114 to y=148, sea level
// y=118, water from 118 down to the seabed, Sand 6 thick, Stone below.
// worldSurface=120 and rockLayer=170 come from SyntheticWorld.Build().
public static class OceanChecks
{
    private const int ChunkW = 18, ChunkH = 34;
    private const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public;

    public static int SeabedY(int x) => (int)Math.Round(114 + (x - 2) * 34.0 / 63.0);

    private static void Fresh()
    {
        SyntheticWorld.Build();
        RefWorld3D.Reset();
        World3D.Reset();
        Liquid3D.Reset();
    }

    private static void SetDry(int x, int y, ushort type)
    {
        SyntheticWorld.Set(x, y, type);
        Tile t = Main.tile[x, y];
        t.WallType = 0;
        t.LiquidAmount = 0;
        t.LiquidType = 0;
    }

    private static void BuildOcean()
    {
        for (int x = 2; x <= 65; x++)
        {
            int seabed = SeabedY(x);
            for (int y = 100; y < seabed; y++)
            {
                SyntheticWorld.Clear(x, y);
                Tile t = Main.tile[x, y];
                t.WallType = 0;
                t.LiquidAmount = 0;
                t.LiquidType = 0;
                if (y >= 118)
                {
                    t.LiquidType = LiquidID.Water;
                    t.LiquidAmount = 255;
                }
            }
            for (int y = seabed; y <= seabed + 5 && y < SyntheticWorld.Height; y++)
                SetDry(x, y, TileID.Sand);
            for (int y = seabed + 6; y <= seabed + 20 && y < SyntheticWorld.Height; y++)
                SetDry(x, y, TileID.Stone);
        }
    }

    public static void Run()
    {
        try
        {
            Fresh();
            BuildOcean();
            Relief();
            HomeFidelity();
            Watertight();
            LiquidCachedEqualsFull();
            InlandAndReference();
        }
        finally
        {
            Fresh();
        }
    }

    private static int TopSolidY(int tx, int z)
    {
        for (int y = Math.Max(100, SeabedY(tx) - 4); y < 180; y++)
            if (World3D.IsSolid(tx, y, z))
                return y;
        return -1;
    }

    private static void Relief()
    {
        int depth = World3D.Depth;
        // Shallow shoreline (2D seabed 118) and deep seabed (2D seabed 140).
        foreach (var (tx, label) in new[] { (10, "shallow shoreline"), (50, "deep seabed") })
        {
            Checks.Assert(SeabedY(tx) is 118 or 140, $"{label} fixture tx={tx} seabed {SeabedY(tx)}");
            var heights = new List<int>();
            for (int z = 1; z <= depth - 2; z++)
                heights.Add(TopSolidY(tx, z));
            Checks.Assert(heights.All(h => h >= 0), $"{label}: no solid seabed at some z");
            int distinct = new HashSet<int>(heights).Count;
            int range = heights.Max() - heights.Min();
            Checks.Assert(distinct >= 5 && range >= 4,
                $"{label} tx={tx}: {distinct} distinct seabed heights, range {range}");
            int maxStep = 0;
            for (int i = 1; i < heights.Count; i++)
                maxStep = Math.Max(maxStep, Math.Abs(heights[i] - heights[i - 1]));
            Checks.Assert(maxStep <= 2, $"{label} tx={tx}: seabed jumps {maxStep} between adjacent z");
        }
        // Deep ocean water stays open across the full interior depth.
        Checks.Assert(SeabedY(60) > 135, "deep-ocean fixture tx=60 seabed must be below 135");
        for (int z = 1; z <= depth - 2; z++)
            Checks.Assert(!World3D.IsSolid(60, 135, z), $"deep ocean at y=135 must be open at z={z}");
        Checks.Assert(World3D.IsSolid(60, 135, 0) && World3D.IsSolid(60, 135, depth - 1),
            "deep ocean at y=135 must be sealed at z=0 and z=Depth-1");
    }

    private static void HomeFidelity()
    {
        int home = World3D.HomeZ;
        foreach (int z in new[] { home - 1, home, home + 1 })
            for (int x = 2; x <= 65; x++)
                for (int y = 100; y < 180; y++)
                {
                    Tile t = Main.tile[x, y];
                    bool vanillaSolid = t.HasTile && t.TileType < Main.tileSolid.Length
                        && t.TileType < Main.tileSolidTop.Length
                        && Main.tileSolid[t.TileType] && !Main.tileSolidTop[t.TileType];
                    bool got = World3D.TryGetTileType(x, y, z, out ushort type);
                    Checks.Assert(got == vanillaSolid && (!vanillaSolid || type == t.TileType),
                        $"HomeZ+/-1 fidelity at {x},{y},z={z}: expected {vanillaSolid}/{t.TileType}, got {got}/{type}");
                    Checks.Assert(World3D.IsSolid(x, y, z) == vanillaSolid,
                        $"HomeZ+/-1 IsSolid at {x},{y},z={z}");
                    if (!vanillaSolid)
                        Checks.Assert(!World3D.TryGetPlatformType(x, y, z, out _),
                            $"HomeZ+/-1 platform at {x},{y},z={z}");
                }
    }

    private static void Watertight()
    {
        int depth = World3D.Depth;
        for (int x = 2; x <= 65; x++)
        {
            int seabed = SeabedY(x);
            for (int z = 1; z <= depth - 2; z++)
            {
                // Dips carve at most 3 rows; rows seabed+3..seabed+8
                // (sand bottom + stone) must stay solid at every z.
                for (int dy = 3; dy <= 8 && seabed + dy < SyntheticWorld.Height; dy++)
                    Checks.Assert(World3D.IsSolid(x, seabed + dy, z),
                        $"hollow hole below seabed at {x},{seabed + dy},z={z}");
                int yMax = seabed > 118 ? Math.Min(seabed + 2, SyntheticWorld.Height - 1) : seabed - 1;
                for (int y = 119; y <= yMax; y++)
                {
                    if (World3D.IsSolid(x, y, z))
                        continue;
                    Checks.Assert(Liquid3D.IsPointSubmerged(
                        new Vector3(x + 0.5f, -(y + 0.5f), z + 0.5f), out _),
                        $"underwater air pocket at {x},{y},z={z} (2D seabed {seabed})");
                }
            }
        }
    }

    private static List<(ulong Hash, int Count)> LiquidSequence(bool fresh)
    {
        Fresh();
        BuildOcean();
        Main.myPlayer = 0;
        Main.player[0] = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
        var rebuild = typeof(Liquid3D).GetMethod("Rebuild", Any);
        var meshes = new[] { typeof(Liquid3D).GetField("Clear", Any).GetValue(null),
            typeof(Liquid3D).GetField("Molten", Any).GetValue(null) };
        var vertices = meshes[0].GetType().GetField("Vertices", Any);
        var count = meshes[0].GetType().GetField("Count", Any);
        var steps = new List<(ulong, int)>();
        void Take(string kind, int cx, int cy)
        {
            if (fresh) Liquid3D.Reset();
            rebuild.Invoke(null, new object[] { cx, cy, World3D.Depth, false, cy > 165 });
            ulong hash = 14695981039346656037;
            int total = 0;
            void Mix(float f) => hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(f)) * 1099511628211;
            foreach (var mesh in meshes)
            {
                var v = (VertexPositionColorTexture[])vertices.GetValue(mesh);
                int n = (int)count.GetValue(mesh);
                total += n;
                for (int i = 0; i < n; i++)
                {
                    Mix(v[i].Position.X); Mix(v[i].Position.Y); Mix(v[i].Position.Z);
                    hash = (hash ^ v[i].Color.PackedValue) * 1099511628211;
                    Mix(v[i].TextureCoordinate.X); Mix(v[i].TextureCoordinate.Y);
                }
            }
            steps.Add((hash, total));
        }

        foreach (int cx in new[] { 10, 18, 26, 34, 42, 50, 58, 65 })
            Take("walk", cx, 135);
        World3D.MineBlock(30, SeabedY(30), World3D.HomeZ + 5);
        Take("mine", 32, 135);
        World3D.PlaceBlock(35, SeabedY(35), World3D.HomeZ - 6, TileID.Stone);
        Take("place", 34, 135);
        World3D.CarveSphereCrater(40, 130, World3D.HomeZ + 3, 4.5f);
        Take("crater", 40, 135);
        SyntheticWorld.Set(45, SeabedY(45), TileID.Dirt);
        World3D.NotifyExternalTileEdit(45, SeabedY(45));
        Take("external", 44, 135);
        for (int x = 55; x <= 57; x++)
            for (int y = 130; y <= 131; y++)
                Main.tile[x, y].LiquidAmount = 0;
        Take("drain", 56, 135);
        for (int x = 20; x <= 22; x++)
            for (int y = 125; y <= 126; y++)
            {
                Tile t = Main.tile[x, y];
                if (!t.HasTile)
                {
                    t.LiquidType = LiquidID.Water;
                    t.LiquidAmount = 255;
                }
            }
        Take("pour", 22, 135);
        Liquid3D.Reset();
        return steps;
    }

    private static void LiquidCachedEqualsFull()
    {
        var cached = LiquidSequence(fresh: false);
        var full = LiquidSequence(fresh: true);
        Checks.Assert(cached.Count == full.Count && cached.Count > 0, "liquid sequence empty");
        int withLiquid = 0;
        for (int i = 0; i < full.Count; i++)
        {
            Checks.Assert(cached[i] == full[i],
                $"liquid step {i}: cached {cached[i].Count}, full {full[i].Count}");
            if (full[i].Count > 0) withLiquid++;
        }
        Checks.Assert(withLiquid > full.Count / 2, "liquid sequence barely saw liquid");
        Console.WriteLine($"  {full.Count} liquid steps equal, {withLiquid} with liquid");
    }

    private static void InlandAndReference()
    {
        Fresh();
        BuildOcean();
        Checks.Assert(!World3D.IsOceanBand(279, 110) && !RefWorld3D.IsOceanBand(279, 110),
            "inland water pool must not be in the ocean band");
        Checks.Assert(Main.tile[279, 110].LiquidAmount == 255 && Main.tile[279, 110].LiquidType == LiquidID.Water,
            "inland water pool liquid changed");
        for (int z = 1; z <= World3D.Depth - 2; z++)
            Checks.Assert(!World3D.IsSolid(279, 110, z), $"inland pool must stay open at z={z}");

        var regions = new List<(int, int)>
        {
            (0, 100), (18, 100), (36, 100), (54, 100),
            (0, 130), (18, 130), (36, 130), (54, 130),
            (252, 96), (270, 96),
        };
        var expected = Capture(RefWorld3D.FillVoxels, regions);
        var actual = Capture(World3D.FillVoxels, regions);
        for (int r = 0; r < regions.Count; r++)
            for (int i = 0; i < expected[r].Length; i++)
                if (expected[r][i] != actual[r][i])
                    throw new Exception($"ocean FillVoxels at {regions[r]}: voxel {i} expected {expected[r][i]}, got {actual[r][i]}");
    }

    private static List<ushort[]> Capture(FillFn fill, List<(int Tx, int Ty)> regions)
    {
        var result = new List<ushort[]>();
        foreach (var (tx, ty) in regions)
        {
            var cells = new ushort[ChunkW * ChunkH * World3D.Depth];
            Array.Fill(cells, ushort.MaxValue);
            fill(tx, ty, ChunkW, ChunkH, cells);
            result.Add(cells);
        }
        return result;
    }
}
