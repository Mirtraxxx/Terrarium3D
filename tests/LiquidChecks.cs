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
