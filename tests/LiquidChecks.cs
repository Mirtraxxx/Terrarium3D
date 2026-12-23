using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.ID;

namespace Terrarium3D.Tests;

// Liquid3D keeps column solidity between rebuilds. Every script step is rebuilt
// once incrementally and once from an empty cache; the vertices must be equal.
public static class LiquidChecks
{
    private const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public;

    private sealed record Step(string Kind, ulong Hash, int Count, double Ms, bool Skipped);

    public static void Incremental()
    {
        var cached = Run(fresh: false);
        var full = Run(fresh: true);
        Checks.Assert(cached.Count == full.Count, "script lengths differ");
        int liquid = 0, skipped = 0;
        for (int i = 0; i < full.Count; i++)
        {
            Checks.Assert(cached[i].Hash == full[i].Hash && cached[i].Count == full[i].Count,
                $"step {i} ({full[i].Kind}): cached {cached[i].Count} vertices, full {full[i].Count}");
            if (full[i].Count > 0) liquid++;
            // An edit the game would ignore must not have changed the picture.
            if (full[i].Skipped)
            {
                skipped++;
                Checks.Assert(full[i].Hash == full[i - 1].Hash, $"step {i} ({full[i].Kind}): skipped edit changed liquid");
            }
        }
        Checks.Assert(liquid > full.Count / 2, "the script barely saw any liquid");
        Console.WriteLine($"  {full.Count} steps equal, {liquid} with liquid, {skipped} edits skipped");
    }

    // Water must reach terrain view distance (dx 120 / dy 80, beyond the old
    // 56 / 30 cutoff), survive 8-tile walks cached == full, and not alias
    // pools 128 tiles apart in the column cache.
    public static void Range()
    {
        int radiusX = Const("LiquidRadiusX"), radiusY = Const("LiquidRadiusY");
        int viewX = (int)typeof(Renderer3D).GetField("ViewRadiusX", Any).GetValue(null);
        int viewY = (int)typeof(Renderer3D).GetField("ViewRadiusY", Any).GetValue(null);
        Checks.Assert(radiusX == viewX && radiusY == viewY, $"liquid {radiusX}/{radiusY} != terrain {viewX}/{viewY}");
        int columnsWide = Const("ColumnsWide"), columnsHigh = Const("ColumnsHigh");
        int seenWide = Const("SeenWide"), seenHigh = Const("SeenHigh");
        int skyReach = Const("SkyReach"), editMargin = Const("EditMargin");
        Checks.Assert(columnsWide > 2 * radiusX + 2 && columnsHigh > 2 * radiusY + 2,
            $"column cache {columnsWide}x{columnsHigh} too small for {radiusX}/{radiusY}");
        Checks.Assert(seenWide > 2 * (radiusX + 1 + skyReach) && seenHigh > 2 * (radiusY + 1 + editMargin),
            $"seen cache {seenWide}x{seenHigh} too small for span {radiusX + 1 + skyReach}/{radiusY + 1 + editMargin}");
        foreach (int v in new[] { columnsWide, columnsHigh, seenWide, seenHigh })
            Checks.Assert(v > 0 && (v & (v - 1)) == 0, $"cache size {v} is not a power of two");

        FreshWorld();
        SyntheticWorld.Pool(360, 150, 364, 151, LiquidID.Water); // dx = 120
        SyntheticWorld.Pool(240, 230, 244, 231, LiquidID.Water); // dy = 80
        Snapshot(232, 142, fresh: false); // warm the cache one 8-tile step away
        var distantCached = Snapshot(240, 150, fresh: false);
        var distantFull = Snapshot(240, 150, fresh: true);
        Checks.Assert(distantCached.Hash == distantFull.Hash && distantCached.Count == distantFull.Count,
            $"distant pools: cached {distantCached.Count} != full {distantFull.Count}");
        Checks.Assert(distantCached.Count > 0, "distant pools produced no vertices");
        Checks.Assert(HasVertex(distantCached.Vertices, 360, 364, 150, 151), "dx=120 pool not meshed (cached)");
        Checks.Assert(HasVertex(distantFull.Vertices, 360, 364, 150, 151), "dx=120 pool not meshed (full)");
        Checks.Assert(HasVertex(distantCached.Vertices, 240, 244, 230, 231), "dy=80 pool not meshed (cached)");
        Checks.Assert(HasVertex(distantFull.Vertices, 240, 244, 230, 231), "dy=80 pool not meshed (full)");

        for (int cx = 224, cy = 134; cx <= 256; cx += 8, cy += 8)
        {
            var walked = Snapshot(cx, cy, fresh: false);
            var full = Snapshot(cx, cy, fresh: true);
            Checks.Assert(walked.Hash == full.Hash && walked.Count == full.Count,
                $"walk {cx},{cy}: cached {walked.Count} != full {full.Count}");
        }

        FreshWorld();
        SyntheticWorld.Pool(176, 150, 180, 151, LiquidID.Water);
        SyntheticWorld.Pool(304, 150, 308, 151, LiquidID.Water); // 128 apart in X
        Snapshot(232, 142, fresh: false);
        var aliasCached = Snapshot(240, 150, fresh: false);
        var aliasFull = Snapshot(240, 150, fresh: true);
        Checks.Assert(aliasCached.Hash == aliasFull.Hash && aliasCached.Count == aliasFull.Count,
            $"alias pools: cached {aliasCached.Count} != full {aliasFull.Count}");
        Checks.Assert(HasVertex(aliasCached.Vertices, 176, 180, 150, 151), "left alias pool not meshed");
        Checks.Assert(HasVertex(aliasCached.Vertices, 304, 308, 150, 151), "right alias pool not meshed");
        Checks.Assert(HasVertex(aliasFull.Vertices, 176, 180, 150, 151), "left alias pool not meshed (full)");
        Checks.Assert(HasVertex(aliasFull.Vertices, 304, 308, 150, 151), "right alias pool not meshed (full)");
        Console.WriteLine("  distant, walk and alias pools: cached == full, all pools meshed");
    }

    // Breath follows 3D position, not the hidden HomeZ slice: water on HomeZ
    // must not drain breath at HomeZ + 20, and off-HomeZ bowl water must.
    public static void Breath3D()
    {
        const int cx = 42, top = 24, half = 22;
        SyntheticWorld.Build();
        for (int x = cx - half; x <= cx + half; x++)
        {
            int depth = (int)Math.Round(11 * Math.Sqrt(Math.Max(0, 1 - Math.Pow((x - cx) / (double)half, 2))));
            for (int y = top; y <= top + depth; y++)
                SyntheticWorld.Set(x, y, y == top ? TileID.Grass : y < top + depth - 2 ? TileID.Dirt : TileID.Cloud);
        }
        SyntheticWorld.Pool(cx - 10, top, cx + 10, top + 2, LiquidID.Water);
        SkyIsland3D.Reset();
        World3D.Reset();
        Liquid3D.Reset();
        SkyIsland3D.EnsureBuilt();
        SandboxHooks.GodMode = false;
        int home = World3D.HomeZ;
        Player local = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
        local.breathMax = 300;
        local.gills = false;
        local.accMerman = false;

        // 1. Same (x, y) as the HomeZ pool, 20 layers off HomeZ: dry 3D air.
        local.breath = local.breathMax;
        local.breathCD = 0;
        local.wet = true; // vanilla would keep this from the HomeZ water
        var dry = new Player3D { Position = new Vector3(cx + 0.5f, -(top + 1) + 0.5f, home + 20 + 0.5f) };
        for (int i = 0; i < 60; i++)
            Liquid3D.UpdatePlayerBreath(local, dry);
        Checks.Assert(!local.wet, "breath-3d: wet at HomeZ + 20 over HomeZ water");
        Checks.Assert(local.breath == local.breathMax,
            $"breath-3d: breath drained in mid-air ({local.breath} != {local.breathMax})");

        // 2. Head submerged in off-HomeZ bowl water (HomeZ may be dry there).
        int waterZ = -1;
        for (int z = home - 6; z <= home + 6; z++)
            if (z != home && SkyIsland3D.TryGetWater(cx, top, z, out _, out _))
            {
                waterZ = z;
                break;
            }
        Checks.Assert(waterZ >= 0, "breath-3d: no off-HomeZ bowl water near HomeZ");
        local.breath = local.breathMax;
        local.breathCD = 0;
        local.wet = false;
        var submerged = new Player3D { Position = new Vector3(cx + 0.5f, -(top + 3) + 0.5f, waterZ + 0.5f) };
        Checks.Assert(Liquid3D.IsHeadSubmerged(submerged, out _), "breath-3d: head not submerged in bowl water");
        for (int i = 0; i < 60; i++)
            Liquid3D.UpdatePlayerBreath(local, submerged);
        Checks.Assert(local.wet, "breath-3d: not wet in off-HomeZ bowl water");
        Checks.Assert(local.breath < local.breathMax,
            $"breath-3d: breath did not drain in 3D water ({local.breath})");
    }

    private static int Const(string name) => (int)typeof(Liquid3D).GetField(name, Any).GetValue(null);

    private static void FreshWorld()
    {
        SyntheticWorld.Build();
        World3D.Reset();
        Liquid3D.Reset();
        Main.myPlayer = 0;
        Main.player[0] = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
    }

    private static (ulong Hash, int Count, VertexPositionColorTexture[] Vertices) Snapshot(int cx, int cy, bool fresh)
    {
        typeof(World3D).GetField("lastSkyTx", Any).SetValue(null, int.MinValue);
        if (fresh) Liquid3D.Reset();
        typeof(Liquid3D).GetMethod("Rebuild", Any).Invoke(null, new object[] { cx, cy, World3D.Depth, false, cy > 165 });
        var meshes = new[] { typeof(Liquid3D).GetField("Clear", Any).GetValue(null), typeof(Liquid3D).GetField("Molten", Any).GetValue(null) };
        var verticesField = meshes[0].GetType().GetField("Vertices", Any);
        var countField = meshes[0].GetType().GetField("Count", Any);
        ulong hash = 14695981039346656037;
        int total = 0;
        var all = new List<VertexPositionColorTexture>();
        void Mix(float f) => hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(f)) * 1099511628211;
        foreach (var mesh in meshes)
        {
            var v = (VertexPositionColorTexture[])verticesField.GetValue(mesh);
            int n = (int)countField.GetValue(mesh);
            total += n;
            for (int i = 0; i < n; i++)
            {
                Mix(v[i].Position.X); Mix(v[i].Position.Y); Mix(v[i].Position.Z);
                hash = (hash ^ v[i].Color.PackedValue) * 1099511628211;
                Mix(v[i].TextureCoordinate.X); Mix(v[i].TextureCoordinate.Y);
                all.Add(v[i]);
            }
        }
        return (hash, total, all.ToArray());
    }

    private static bool HasVertex(VertexPositionColorTexture[] vertices, int x0, int x1, int y0, int y1)
    {
        foreach (var v in vertices)
            if (v.Position.X >= x0 && v.Position.X <= x1 + 1 && v.Position.Y >= -(y1 + 1) && v.Position.Y <= -y0)
                return true;
        return false;
    }

    public static void Bench()
    {
        foreach (var (name, steps) in new[] { ("cached", Run(false)), ("empty cache", Run(true)) })
        {
            var times = new SortedDictionary<string, List<double>>();
            foreach (var s in steps)
            {
                if (!times.TryGetValue(s.Kind, out var list)) times[s.Kind] = list = new();
                list.Add(s.Ms);
            }
            Console.WriteLine($"  Liquid3D.Rebuild, {name}, ms (median / worst)");
            foreach (var (kind, list) in times)
            {
                list.Sort();
                Console.WriteLine($"    {kind,-10} {list[list.Count / 2],8:F2} / {list[^1],8:F2}");
            }
        }
    }

    private static List<Step> Run(bool fresh)
    {
        SyntheticWorld.Build();
        World3D.Reset();
        Liquid3D.Reset();
        Main.myPlayer = 0;
        Main.player[0] = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));

        var rebuild = typeof(Liquid3D).GetMethod("Rebuild", Any);
        var touches = typeof(Liquid3D).GetMethod("EditsTouchLiquid", Any);
        var lastSky = typeof(World3D).GetField("lastSkyTx", Any);
        var meshes = new[] { typeof(Liquid3D).GetField("Clear", Any).GetValue(null), typeof(Liquid3D).GetField("Molten", Any).GetValue(null) };
        var vertices = meshes[0].GetType().GetField("Vertices", Any);
        var count = meshes[0].GetType().GetField("Count", Any);
        var steps = new List<Step>();
        var rng = new Random(777);
        int version = World3D.Version, lastX = int.MinValue, lastY = 0;

        void Take(string kind, int cx, int cy)
        {
            // Unlogged tile writes leave World3D's one-slot sky span stale.
            lastSky.SetValue(null, int.MinValue);
            bool samePlace = cx == lastX && cy == lastY;
            bool skipped = samePlace && World3D.Version != version
                && !(bool)touches.Invoke(null, new object[] { version });
            version = World3D.Version;
            (lastX, lastY) = (cx, cy);
            if (fresh) Liquid3D.Reset();
            var clock = Stopwatch.StartNew();
            rebuild.Invoke(null, new object[] { cx, cy, World3D.Depth, false, cy > 165 });
            double ms = clock.Elapsed.TotalMilliseconds;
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
            steps.Add(new Step(kind, hash, total, ms, skipped));
        }

        // Water pool, lava pool, sky lake.
        foreach (var (px, py) in new[] { (279, 108), (280, 250), (372, 46) })
        {
            for (int x = px - 96; x <= px + 96; x += 8) Take("walk", x, py);
            for (int y = py - 24; y <= py + 24; y += 8) Take("walk", px, y);
            Take("walk", px, py);
            for (int i = 0; i < 160; i++)
            {
                int x = px + rng.Next(-40, 41), y = py + rng.Next(-24, 25), z = rng.Next(World3D.Depth);
                if (i % 2 == 0) z = World3D.HomeZ;
                string kind;
                switch (i % 8)
                {
                    case 0: kind = "mine"; World3D.MineBlock(x, y, z); break;
                    case 1: kind = "place"; World3D.PlaceBlock(x, y, z, TileID.Stone); break;
                    case 2: kind = "crater"; World3D.CarveSphereCrater(x, y, z, 4.5f); break;
                    case 3:
                        kind = "external";
                        if (rng.Next(2) == 0) SyntheticWorld.Clear(x, y);
                        else SyntheticWorld.Set(x, y, TileID.Stone);
                        World3D.NotifyExternalTileEdit(x, y);
                        break;
                    case 4:
                        kind = "unlogged";
                        SyntheticWorld.Fill(x, y, x + 2, y + 2, TileID.Dirt);
                        SyntheticWorld.Wall(x, y + 4, WallID.Stone);
                        break;
                    case 5: kind = "drain"; Liquid(x, y, 5, 0); break;
                    case 6: kind = "pour"; Liquid(x, y, 4, (byte)rng.Next(1, 256)); break;
                    default:
                        kind = "beside"; // a few tiles off the pool, where only the margin reaches
                        x = px + (rng.Next(2) == 0 ? -1 : 1) * rng.Next(10, 24);
                        SyntheticWorld.Clear(x, y);
                        World3D.NotifyExternalTileEdit(x, y);
                        break;
                }
                Take(kind, px, py);
            }
        }
        Liquid3D.Reset();
        return steps;
    }

    private static void Liquid(int x0, int y0, int size, byte amount)
    {
        for (int x = x0; x < x0 + size; x++)
        for (int y = y0; y < y0 + 2; y++)
        {
            if (x < 0 || x >= SyntheticWorld.Width || y < 0 || y >= SyntheticWorld.Height) continue;
            Tile t = Main.tile[x, y];
            if (t.HasTile) continue;
            t.LiquidType = LiquidID.Water;
            t.LiquidAmount = amount;
        }
    }
}
