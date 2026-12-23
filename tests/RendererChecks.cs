using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReLogic.Content;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;
using Layer = Terrarium3D.Renderer3D.Layer;

namespace Terrarium3D.Tests;

// Renderer3D's chunk cache without a GraphicsDevice: UpdateChunks(null, view)
// keeps every vertex in Chunk.CpuVertices.
public static class RendererChecks
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic
        | BindingFlags.Static | BindingFlags.Instance;

    // Only the size of a texture reaches the mesh.
    internal static Texture2D FakeTexture(int width, int height)
    {
        var texture = (Texture2D)RuntimeHelpers.GetUninitializedObject(typeof(Texture2D));
        GC.SuppressFinalize(texture);
        typeof(Texture2D).GetProperty("Width").GetSetMethod(true).Invoke(texture, new object[] { width });
        typeof(Texture2D).GetProperty("Height").GetSetMethod(true).Invoke(texture, new object[] { height });
        return texture;
    }

    internal static void FakeTextures(object renderer)
    {
        var tiles = (Dictionary<ushort, Texture2D>)renderer.GetType().GetField("_tileTextures", Any).GetValue(renderer);
        var tile = FakeTexture(288, 270);
        for (int type = 0; type < Main.tileSolid.Length; type++)
            tiles[(ushort)type] = tile;
        for (int type = 0; type < TextureAssets.Wall.Length; type++)
        {
            if (TextureAssets.Wall[type]?.IsLoaded == true)
                continue;
            var asset = (Asset<Texture2D>)Activator.CreateInstance(typeof(Asset<Texture2D>), Any, null,
                new object[] { "wall" + type }, null);
            typeof(Asset<Texture2D>).GetField("ownValue", Any).SetValue(asset, FakeTexture(468, 180));
            typeof(Asset<Texture2D>).GetProperty("State").GetSetMethod(true).Invoke(asset, new object[] { AssetState.Loaded });
            TextureAssets.Wall[type] = asset;
        }
    }

    internal static Renderer3D.ChunkView View(float x, int y, bool underground)
        => new((int)x, y, new Vector3(x, -y, World3D.HomeZ), false, underground, null, null);

    internal static Renderer3D NewRenderer()
    {
        var renderer = new Renderer3D();
        FakeTextures(renderer);
        return renderer;
    }

    private static void Fresh()
    {
        SyntheticWorld.Build();
        if (typeof(Terraria.ObjectData.TileObjectData).GetField("_data", Any).GetValue(null) == null)
            Terraria.ObjectData.TileObjectData.Initialize();
        World3D.Reset();
    }

    internal static void Settle(Renderer3D renderer, Renderer3D.ChunkView view)
    {
        var clock = Stopwatch.StartNew();
        do
        {
            renderer.UpdateChunks(null, view);
            Checks.Assert(clock.Elapsed.TotalSeconds < 120, $"{renderer.PendingChunks} chunks never finished");
            Thread.Sleep(1);
        }
        while (renderer.PendingChunks > 0);
    }

    // Every block face between a block and open space is in the mesh, once, at every
    // depth, and nothing else is. Fails when cave walls are cut off (sky-coloured holes).
    public static void MeshFaces()
    {
        Fresh();
        var renderer = NewRenderer();
        var isFurniture = typeof(Renderer3D).GetMethod("IsFurniture", Any).CreateDelegate<Func<ushort, bool>>();
        bool Blocks(int tx, int ty, int z) => World3D.InBounds(tx, ty, z)
            && World3D.TryGetTileType(tx, ty, z, out ushort type) && !Main.tileSolidTop[type] && !isFurniture(type);
        Settle(renderer, View(140, 130, true));
        int depth = World3D.Depth, total = 0, beyond = 0;
        foreach (var chunk in renderer.Chunks)
        {
            // Key: block and side, from the quad's centre.
            var drawn = new Dictionary<(int X2, int Y2, int Z2), int>();
            foreach (var range in chunk.Ranges)
            {
                bool cutout = range.Layer == Layer.Prop && range.Type is TileID.Cobweb or TileID.Grate or TileID.GrateClosed;
                if (range.Layer is not (Layer.Opaque or Layer.GrassTop) && !cutout)
                    continue;
                for (int i = range.Start; i < range.Start + range.Count; i += 6)
                {
                    Vector3 min = new(float.MaxValue), max = new(float.MinValue);
                    for (int k = i; k < i + 6; k++)
                    {
                        min = Vector3.Min(min, chunk.CpuVertices[k].Position);
                        max = Vector3.Max(max, chunk.CpuVertices[k].Position);
                    }
                    Vector3 twice = min + max;
                    var key = ((int)twice.X, (int)twice.Y, (int)twice.Z);
                    drawn[key] = drawn.GetValueOrDefault(key) + 1;
                }
            }
            for (int ty = chunk.Core.Top; ty < chunk.Core.Bottom; ty++)
                for (int tx = chunk.Core.Left; tx < chunk.Core.Right; tx++)
                    for (int z = 0; z < depth; z++)
                    {
                        if (!Blocks(tx, ty, z))
                            continue;
                        bool sealedRock = depth > 40 && ty >= (int)Main.worldSurface + 4;
                        foreach (var (dx, dy, dz) in new[] { (1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1) })
                        {
                            if (Blocks(tx + dx, ty + dy, z + dz)
                                || (sealedRock && dz != 0 && (z + dz < 0 || z + dz >= depth)))
                                continue;
                            var key = (2 * tx + 1 + dx, -(2 * ty + 1 + dy), 2 * z + 1 + dz);
                            Checks.Assert(drawn.Remove(key, out int count),
                                $"hole: tile {tx},{ty} z {z} has no face towards ({dx},{dy},{dz})");
                            Checks.Assert(count == 1, $"tile {tx},{ty} z {z} draws a face {count} times");
                            total++;
                            if (sealedRock && Math.Abs(z - World3D.HomeZ) > 18)
                                beyond++;
                        }
                    }
            Checks.Assert(drawn.Count == 0, $"chunk {chunk.Core}: {drawn.Count} faces that no open block has");
        }
        Checks.Assert(total > 100_000 && beyond > 1000, $"too little geometry checked ({total}, {beyond} deep cave faces)");
    }

    private static HashSet<Renderer3D.Chunk> Rebuilt(Renderer3D renderer, Dictionary<Renderer3D.Chunk, int> before)
        => renderer.Chunks.Where(c => before.TryGetValue(c, out int serial) && c.MeshSerial != serial).ToHashSet();

    // An explosion replaces only the meshes around it, in the same frame, and the
    // cache ends up equal to one built from scratch.
    public static void MeshBomb()
    {
        Fresh();
        int home = World3D.HomeZ;
        foreach (var (name, x, y, z, underground) in new[] {
            ("cave", 100, 240, home, true), ("chasm", 141, 130, home, true), ("corner", 288, 256, home + 12, true),
            ("surface", 30, SyntheticWorld.GroundY(30), home, false), ("island", 362, 48, home, false) })
        {
            var renderer = NewRenderer();
            var view = View(x, y, underground);
            Settle(renderer, view);
            var before = renderer.Chunks.ToDictionary(c => c, c => c.MeshSerial);
            Checks.Assert(World3D.CarveSphereCrater(x, y, z, 5.6f) > 0, $"{name}: nothing carved");
            renderer.UpdateChunks(null, view);
            var now = Rebuilt(renderer, before);
            Checks.Assert(now.Any(c => c.Core.Contains(x, y)), $"{name}: the crater is not visible in the same frame");
            Checks.Assert(renderer.Chunks.All(c => c.Core.IsEmpty || c.HasMesh), $"{name}: a chunk disappeared");
            Settle(renderer, view);
            var all = Rebuilt(renderer, before);
            Checks.Assert(all.Count <= 6, $"{name}: {all.Count} of {before.Count} chunks rebuilt");
            var far = all.FirstOrDefault(c => !c.Padded.Intersects(new Rectangle(x - 16, y - 20, 33, 41)));
            Checks.Assert(far == null || name == "island", $"{name}: rebuilt a chunk far from the crater");

            var scratch = NewRenderer();
            Settle(scratch, view);
            var expected = scratch.Chunks.ToDictionary(c => (c.ChunkX, c.YBand));
            foreach (var chunk in renderer.Chunks)
                Checks.Assert(chunk.Core.IsEmpty || chunk.CpuVertices.AsSpan().SequenceEqual(
                    expected[(chunk.ChunkX, chunk.YBand)].CpuVertices), $"{name}: chunk {chunk.Core} differs from a fresh build");
            Console.WriteLine($"  {name}: {now.Count} chunks at once, {all.Count} of {before.Count} in all");
        }
    }

    // Main-thread time per frame of the chunk cache. 30 tiles per second at 60 fps.
    public static void BenchWalk()
    {
        foreach (var (name, y, underground) in new[] { ("surface", 100, false), ("caves", 200, true) })
        {
            Fresh();
            var renderer = NewRenderer();
            Settle(renderer, View(170, y, underground));
            GC.Collect();
            var ms = new List<double>();
            for (float x = 170; x < 310; x += 0.5f)
            {
                var clock = Stopwatch.StartNew();
                renderer.UpdateChunks(null, View(x, y, underground));
                ms.Add(clock.Elapsed.TotalMilliseconds);
                Thread.Sleep(Math.Max(0, 16 - (int)clock.Elapsed.TotalMilliseconds));
            }
            Report($"walk {name}", ms);
            ms.Clear();
            for (int i = 0; i < 20; i++)
            {
                World3D.CarveSphereCrater(230 + i * 4, y + 10, World3D.HomeZ, 5.6f);
                var clock = Stopwatch.StartNew();
                renderer.UpdateChunks(null, View(250, y, underground));
                ms.Add(clock.Elapsed.TotalMilliseconds);
                Settle(renderer, View(250, y, underground));
            }
            Report($"bomb {name}", ms);
        }
    }

    private static void Report(string name, List<double> ms)
    {
        ms.Sort();
        Console.WriteLine($"  {name,-14} ms per frame: median {ms[ms.Count / 2],6:F2}, "
            + $"99% {ms[(int)((ms.Count - 1) * 0.99)],6:F2}, worst {ms[^1],6:F2} ({ms.Count} frames)");
    }
}
