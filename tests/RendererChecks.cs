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
        => new((int)x, y, new Vector3(x, -y, World3D.HomeZ), false, underground, null);

    internal static Renderer3D NewRenderer()
    {
        var renderer = new Renderer3D();
        FakeTextures(renderer);
        return renderer;
    }

    internal static void Fresh()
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

    // A torch in depth lights its chunk the same whether the player stood beside it or far
    // away when the chunk was built: nothing relights it on the way back.
    public static void MeshTorches()
    {
        Fresh();
        int x = -1, y = 0, z = World3D.HomeZ + 6;
        for (int ty = 180; ty < 240 && x < 0; ty++)
            for (int tx = 60; tx < 180; tx++)
                if (!World3D.IsSolid(tx, ty, z) && World3D.IsSolid(tx, ty + 1, z))
                {
                    (x, y) = (tx, ty);
                    break;
                }
        Checks.Assert(x > 0 && World3D.PlaceProp(x, y, z, TileID.Torches), "no place for a torch");
        // Vanilla's own light is out of the picture.
        using var unlit = new MonoMod.RuntimeDetour.Hook(typeof(Lighting).GetMethod("GetColor", new[] { typeof(int), typeof(int) }),
            new Func<Func<int, int, Color>, int, int, Color>((_, _, _) => Color.Black));
        VertexPositionColorTexture[] Built(int playerX)
        {
            var renderer = NewRenderer();
            Settle(renderer, View(playerX, y, true));
            var chunk = renderer.Chunks.Single(c => c.Core.Contains(x, y));
            return chunk.Ranges.Where(r => r.Layer == Layer.Opaque)
                .SelectMany(r => chunk.CpuVertices.Skip(r.Start).Take(r.Count)).ToArray();
        }
        var beside = Built(x);
        var away = Built(x + 60);
        Checks.Assert(beside.Any(v => v.Color.R > v.Color.B + 60), "the torch does not light its blocks");
        Checks.Assert(beside.SequenceEqual(away), "the torch is out when the chunk is built from afar");
    }

    // The walls inside a sky island's cloud are not hung on the glass, away from the round
    // island; a cloud wall somebody put up is drawn.
    public static void CloudWalls()
    {
        Fresh();
        for (int x = 224; x < 232; x++)
            for (int y = 64; y < 70; y++)
                SyntheticWorld.Wall(x, y, WallID.Cloud);
        World3D.Reset();
        Natural3D.Ensure();
        SyntheticWorld.Wall(240, 66, WallID.Cloud);
        var renderer = NewRenderer();
        Settle(renderer, View(232, 66, false));
        int Walls(int x0, int x1) => renderer.Chunks.SelectMany(c => c.Ranges
                .Where(r => r.Layer is Renderer3D.Layer.WallBack or Renderer3D.Layer.WallFront)
                .SelectMany(r => c.CpuVertices.Skip(r.Start).Take(r.Count)))
            .Count(v => v.Position.X >= x0 && v.Position.X <= x1 && v.Position.Y < -60 && v.Position.Y > -74);
        Checks.Assert(Walls(224, 232) == 0, $"{Walls(224, 232)} wall vertices hang behind the island");
        Checks.Assert(Walls(240, 241) > 0, "a cloud wall put up by hand is not drawn");
    }

    // A block hit by a pickaxe swells for 10 ticks as in vanilla: closed all round, with the
    // pictures its chunk draws, buried or not.
    public static void MiningSwell()
    {
        Fresh();
        bool wobble = Main.SettingsEnabled_MinersWobble;
        Main.SettingsEnabled_MinersWobble = true;
        var steps = Enumerable.Range(0, 12).Select(t => Renderer3D.MiningSwell((uint)t, 0.5f)).ToArray();
        Checks.Assert(steps[0] == 1f && steps[5] == 1.2f && steps[1] < steps[3] && steps[9] < steps[7] && steps[10] == 1f, "wrong curve");
        Checks.Assert(Renderer3D.MiningSwell(5, 0.1f) == 1f, "swells on a scratch");
        Main.SettingsEnabled_MinersWobble = false;
        Checks.Assert(Renderer3D.MiningSwell(5, 0.5f) == 1f, "ignores the game's setting");
        Main.SettingsEnabled_MinersWobble = wobble;

        var renderer = NewRenderer();
        const int x = 60;
        int y = SyntheticWorld.GroundY(x), z = World3D.HomeZ;
        Settle(renderer, View(x, y - 2, false));
        var chunk = renderer.Chunks.Single(c => c.Core.Contains(x, y));
        var plain = new List<VertexPositionColorTexture>();
        var grass = new List<VertexPositionColorTexture>();
        foreach (int ty in new[] { y, y + 6 })
        {
            Checks.Assert(renderer.SwollenBlock(x, ty, z, 1.2f, plain, grass) != null, $"no block at row {ty}");
            var all = plain.Concat(grass).ToList();
            Vector3 middle = new(x + 0.5f, -ty - 0.5f, z + 0.5f);
            Checks.Assert(all.Count == 36, $"{all.Count} vertices at row {ty}, not six faces");
            Checks.Assert(all.All(v => Math.Abs(Vector3.Distance(v.Position, middle) - 0.6f * MathF.Sqrt(3f)) < 0.001f), "not a cube of 1.2");
            Checks.Assert(all.Chunk(6).Select(f => f.Aggregate(Vector3.Zero, (sum, v) => sum + v.Position)).Distinct().Count() == 6, "a side twice");
        }
        renderer.SwollenBlock(x, y, z, 1f, plain, grass);
        var drawn = chunk.CpuVertices.Select(v => (v.Position, v.TextureCoordinate)).ToHashSet();
        Checks.Assert(plain.Concat(grass).Count(v => drawn.Contains((v.Position, v.TextureCoordinate))) >= 6, "its top is not the one the chunk draws");
    }

    // The cave background picture never hangs in the middle of a cave, hiding what is behind it.
    public static void MeshBackdrop()
    {
        Fresh();
        var renderer = NewRenderer();
        Settle(renderer, View(140, 130, true) with { BiomeBg = FakeTexture(160, 96) });
        foreach (var chunk in renderer.Chunks)
            foreach (var range in chunk.Ranges)
                for (int i = range.Start; range.Layer is Layer.BiomeBack or Layer.BiomeFront && i < range.Start + range.Count; i += 6)
                {
                    Vector3 at = chunk.CpuVertices[i].Position;
                    Checks.Assert(at.Z <= 0f || at.Z >= World3D.Depth, $"a background picture hangs in the cave at {at}");
                }
    }

    // Spatial biome background prototypes: defaults stay on today's look, surface and
    // underground biome fields blend smoothly across space (including open cavern air),
    // and ReliefRock produces non-flat sculpted walls that never intrude near HomeZ.
    public static void BiomeBackground()
    {
        var cfg = new TerrariumConfig();
        Checks.Assert(cfg.BackgroundMode == BackgroundStyle.TerracedBiomeRidges, $"surface default was {cfg.BackgroundMode}, expected TerracedBiomeRidges");
        Checks.Assert(cfg.UndergroundBackgroundMode == UndergroundBackgroundStyle.ReliefRock, $"underground default was {cfg.UndergroundBackgroundMode}, expected ReliefRock");

        Fresh();
        Main.worldID = 881122;
        // Build a Forest [20..220) -> Snow [220..420) surface and Jungle [20..220) -> Crimson [220..420) open cavern.
        for (int x = 20; x < 420; x++)
        {
            for (int y = 90; y < 260; y++)
            {
                SyntheticWorld.Clear(x, y);
                SyntheticWorld.Wall(x, y, WallID.None);
            }
            ushort top = x < 220 ? TileID.Grass : TileID.SnowBlock;
            ushort sub = x < 220 ? TileID.Dirt : TileID.SnowBlock;
            for (int y = 105; y < 145; y++)
                SyntheticWorld.Set(x, y, y == 105 ? top : sub);

            ushort caveRock = x < 220 ? TileID.Mud : TileID.Crimstone;
            for (int y = 170; y < 230; y++)
            {
                if (y <= 185 || y >= 210)
                    SyntheticWorld.Set(x, y, caveRock);
            }
        }
        World3D.Reset();

        var bg = new BiomeBackground3D();
        bg.UpdateSurface(220, World3D.Depth);
        var surfForest = bg.SampleSurface(140f);
        var surfBorder = bg.SampleSurface(220f);
        var surfSnow = bg.SampleSurface(300f);
        Checks.Assert(surfForest.Primary == BiomeBackground3D.BiomeKind.Forest && surfForest.SecondaryWeight == 0f,
            $"expected pure Forest, got {surfForest.Primary} ({surfForest.SecondaryWeight:F2})");
        Checks.Assert(surfSnow.Primary == BiomeBackground3D.BiomeKind.Snow && surfSnow.SecondaryWeight == 0f,
            $"expected pure Snow, got {surfSnow.Primary} ({surfSnow.SecondaryWeight:F2})");
        Checks.Assert(surfBorder.SecondaryWeight > 0.25f
            && (surfBorder.Primary == BiomeBackground3D.BiomeKind.Forest && surfBorder.Secondary == BiomeBackground3D.BiomeKind.Snow
                || surfBorder.Primary == BiomeBackground3D.BiomeKind.Snow && surfBorder.Secondary == BiomeBackground3D.BiomeKind.Forest),
            $"surface border did not blend smoothly: {surfBorder.Primary}/{surfBorder.Secondary} w={surfBorder.SecondaryWeight:F2}");
        Checks.Assert(MathF.Abs(surfForest.GroundY - 105f) < 2f, $"surface ground anchor off: {surfForest.GroundY}");

        bg.UpdateUnderground(220, 198);
        // Open cavern air at y=198 must inherit Jungle/Crimson from the cave floor/ceiling, not generic Cavern.
        var ugJungle = bg.SampleUnderground(150f, 198f);
        var ugRamp = bg.SampleUnderground(220f, 198f);
        var ugBorder = bg.SampleUnderground(224f, 198f);
        var ugCrimson = bg.SampleUnderground(290f, 198f);
        Checks.Assert(ugJungle.Primary == BiomeBackground3D.BiomeKind.Jungle, $"open jungle cave misclassified as {ugJungle.Primary}");
        Checks.Assert(ugCrimson.Primary == BiomeBackground3D.BiomeKind.Crimson, $"open crimson cave misclassified as {ugCrimson.Primary}");
        Checks.Assert(ugRamp.SecondaryWeight > 0.1f && ugBorder.SecondaryWeight > 0.35f,
            $"underground border did not blend smoothly: ramp={ugRamp.SecondaryWeight:F2}, mid={ugBorder.SecondaryWeight:F2}");

        // Fog: CaveLight3D.UndergroundFog decides distance and brightness; biome only tints.
        // Old settings (torch 1, brightness 0) with Today stay exact.
        try
        {
            CaveLight3D.SetOverride(CaveLight3D.OldTorchStrength, CaveLight3D.OldCaveBrightness);
            CaveLight3D.UndergroundFog(out float fsOld, out float feOld, out Vector3 fcOld);
            float fs = fsOld, fe = feOld;
            Vector3 fc = fcOld;
            bg.GetUndergroundFog(UndergroundBackgroundStyle.Today, new(150, -198, 48), Vector3.UnitX, false, ref fs, ref fe, ref fc);
            Checks.Assert(fs == 38f && fe == 74f && fc == Vector3.Zero, $"Today+old fog altered: {fs}..{fe} {fc}");
            bg.GetUndergroundFog(UndergroundBackgroundStyle.ReliefRock, new(150, -198, 48), Vector3.UnitX, false, ref fs, ref fe, ref fc);
            Checks.Assert(fs == fsOld && fe == feOld && fc.Length() <= 0.001f,
                $"old cave brightness fog must stay black at CaveLight3D distance: {fs}..{fe} {fc}");

            CaveLight3D.SetOverride(CaveLight3D.DefaultTorchStrength, CaveLight3D.DefaultCaveBrightness);
            CaveLight3D.UndergroundFog(out float fsDef, out float feDef, out Vector3 fcDef);
            float baseLum = MathF.Max(fcDef.X, MathF.Max(fcDef.Y, fcDef.Z));
            fs = fsDef; fe = feDef; fc = fcDef;
            bg.GetUndergroundFog(UndergroundBackgroundStyle.ReliefRock, new(150, -198, 48), Vector3.UnitX, false, ref fs, ref fe, ref fc);
            float tintedLum = MathF.Max(fc.X, MathF.Max(fc.Y, fc.Z));
            Checks.Assert(fs == fsDef && fe == feDef, $"biome fog changed CaveLight3D distance: {fs}..{fe} vs {fsDef}..{feDef}");
            Checks.Assert(MathF.Abs(tintedLum - baseLum) <= baseLum * 0.25f + 0.005f,
                $"biome fog changed brightness: {tintedLum:F4} vs base {baseLum:F4}");
            Checks.Assert(fc.Y > fc.X && fc.Y > fc.Z, $"Jungle fog not green-tinted: {fc}");
        }
        finally { CaveLight3D.ClearOverride(); }

        // ReliefRock checks (1: real cave & 3D torch lighting, no artificial glow;
        // 2: sculpted strictly outside [0, Depth] so nothing reachable can enter or be hidden).
        var fakeTex = FakeTexture(160, 96);
        var renderer = NewRenderer();
        renderer.WantedUndergroundBackground = () => UndergroundBackgroundStyle.ReliefRock;
        int jungleId = BiomeBackground3D.UndergroundTextureId(BiomeBackground3D.BiomeKind.Jungle);
        var prevAsset = Terraria.GameContent.TextureAssets.Background[jungleId];
        var asset = (ReLogic.Content.Asset<Texture2D>)Activator.CreateInstance(
            typeof(ReLogic.Content.Asset<Texture2D>), BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
            null, new object[] { "bg_test" }, null);
        typeof(ReLogic.Content.Asset<Texture2D>).GetField("ownValue", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(asset, fakeTex);
        typeof(ReLogic.Content.Asset<Texture2D>).GetProperty("State").GetSetMethod(true).Invoke(asset, new object[] { ReLogic.Content.AssetState.Loaded });
        Terraria.GameContent.TextureAssets.Background[jungleId] = asset;
        using var depthHook = new MonoMod.RuntimeDetour.Hook(
            typeof(World3D).GetProperty("Depth", BindingFlags.Public | BindingFlags.Static).GetGetMethod(),
            new Func<Func<int>, int>(_ => 40));
        using var lightHook = new MonoMod.RuntimeDetour.Hook(
            typeof(Lighting).GetMethod("GetColor", new[] { typeof(int), typeof(int) }),
            new Func<Func<int, int, Color>, int, int, Color>((_, _, _) => Color.Black));
        World3D.Reset();
        try
        {
            // (a) Unlit cave at old brightness (0): relief must stay dark like adjacent blocks, never glow.
            CaveLight3D.SetOverride(CaveLight3D.OldTorchStrength, CaveLight3D.OldCaveBrightness);
            Settle(renderer, View(140, 198, true) with { BiomeBg = fakeTex, HoldingLight = false });
            int count = 0;
            float minZ = float.MaxValue, maxZ = float.MinValue;
            byte maxDarkChannel = 0;
            foreach (var chunk in renderer.Chunks)
                foreach (var range in chunk.Ranges)
                {
                    if (range.Layer is not (Layer.BiomeBack or Layer.BiomeBlendBack or Layer.BiomeFront or Layer.BiomeBlendFront)) continue;
                    bool isBack = range.Layer is Layer.BiomeBack or Layer.BiomeBlendBack;
                    for (int i = range.Start; i < range.Start + range.Count; i++)
                    {
                        var v = chunk.CpuVertices[i];
                        // Check 2: strictly outside playable [0, Depth] so nobody walks into it or gets hidden.
                        if (isBack)
                            Checks.Assert(v.Position.Z >= World3D.Depth,
                                $"back relief vertex protrudes into playable volume: z={v.Position.Z:F2} < Depth={World3D.Depth}");
                        else
                            Checks.Assert(v.Position.Z <= 0f,
                                $"front relief vertex protrudes into playable volume: z={v.Position.Z:F2} > 0");
                        if (range.Layer == Layer.BiomeBack)
                        {
                            minZ = MathF.Min(minZ, v.Position.Z);
                            maxZ = MathF.Max(maxZ, v.Position.Z);
                            maxDarkChannel = Math.Max(maxDarkChannel, Math.Max(v.Color.R, Math.Max(v.Color.G, v.Color.B)));
                            count++;
                        }
                    }
                }
            Checks.Assert(count > 0 && maxZ - minZ > 1.5f, $"relief rock was empty or flat (count={count}, span={maxZ - minZ:F2})");
            Checks.Assert(maxDarkChannel <= 28, $"ReliefRock glows in pitch-black unlit cave (max channel {maxDarkChannel}/255)");

            // (b) Default cave ambient (0.5): brighter than old dark, and a nearby 3D torch warms & brightens nearby relief.
            CaveLight3D.SetOverride(CaveLight3D.DefaultTorchStrength, CaveLight3D.DefaultCaveBrightness);
            Settle(renderer, View(140, 198, true) with { BiomeBg = fakeTex, HoldingLight = false });
            int sumAmbient = 0, nAmbient = 0;
            foreach (var chunk in renderer.Chunks)
                foreach (var range in chunk.Ranges)
                {
                    if (range.Layer != Layer.BiomeBack) continue;
                    for (int i = range.Start; i < range.Start + range.Count; i++)
                    {
                        Color c = chunk.CpuVertices[i].Color;
                        sumAmbient += Math.Max(c.R, Math.Max(c.G, c.B));
                        nAmbient++;
                    }
                }
            float avgAmbient = sumAmbient / (float)Math.Max(1, nAmbient);
            Checks.Assert(avgAmbient > maxDarkChannel + 15f && avgAmbient < 110f,
                $"ReliefRock cave ambient out of range: {avgAmbient:F1}/255 (dark was {maxDarkChannel})");

            // Hold a 3D torch right beside the back relief rock at (140.5, -198.5, Depth - 2).
            Vector3 torchPos = new(140.5f, -198.5f, World3D.Depth - 2f);
            Settle(renderer, View(140, 198, true) with { BiomeBg = fakeTex, HoldingLight = true, LightOrigin = torchPos });
            byte nearTorchR = 0, nearTorchB = 0;
            foreach (var chunk in renderer.Chunks)
                foreach (var range in chunk.Ranges)
                {
                    if (range.Layer != Layer.BiomeBack) continue;
                    for (int i = range.Start; i < range.Start + range.Count; i++)
                    {
                        var v = chunk.CpuVertices[i];
                        if (Vector3.Distance(v.Position, torchPos) < 10f && v.Color.R > nearTorchR)
                        {
                            nearTorchR = v.Color.R;
                            nearTorchB = v.Color.B;
                        }
                    }
                }
            Checks.Assert(nearTorchR > avgAmbient + 45f && nearTorchR > nearTorchB + 15,
                $"ReliefRock did not take warm 3D torch light: near R={nearTorchR}, B={nearTorchB}, ambient={avgAmbient:F1}");
        }
        finally
        {
            CaveLight3D.ClearOverride();
            Terraria.GameContent.TextureAssets.Background[jungleId] = prevAsset;
            renderer.Dispose();
        }
    }

    // Moving 80 blocks across a Forest -> Snow boundary must leave every painted vertex in a fixed
    // stretch of world unchanged (position, UVs, color, biome), blend smoothly without a vertical
    // cliff cutoff, and close the horizon skirt around the full 360-degree loop with zero gaps.
    public static void BiomeBackgroundFixed()
    {
        Fresh();
        Main.worldID = 991144;
        Main.maxTilesX = 1200;
        Main.maxTilesY = 400;
        Main.worldSurface = 140;
        Main.rockLayer = 220;
        Main.tile = Headless.NewTilemap(1201, 401);
        for (int x = 1; x < 1199; x++)
        {
            int gy = x < 600 ? 120 : 128; // height step across the Forest -> Snow boundary at x=600
            ushort top = x < 600 ? TileID.Grass : TileID.SnowBlock;
            ushort sub = x < 600 ? TileID.Dirt : TileID.SnowBlock;
            for (int y = gy; y < 260; y++)
            {
                Tile t = Main.tile[x, y];
                t.HasTile = true;
                t.TileType = y == gy ? top : sub;
            }
        }
        World3D.Reset();

        int depth = World3D.Depth;
        var bg = new BiomeBackground3D();
        static (int Width, int Height) Size(int _) => (512, 256);

        var (zOut, xSpan, height, _, sinkBase, ridgeLift) = BiomeBackground3D.SurfaceLayerSpec(0);
        Color tint = Color.White, haze = new(185, 224, 252);

        List<Microsoft.Xna.Framework.Graphics.VertexPositionColorTexture> Slice(BiomeBackground3D.BiomeKind kind, float minX, float maxX)
        {
            var result = new List<Microsoft.Xna.Framework.Graphics.VertexPositionColorTexture>();
            var span = bg.LastBiomeBatch(kind);
            for (int i = 0; i < span.Length; i++)
            {
                var v = span[i];
                if (v.Position.X >= minX && v.Position.X <= maxX)
                    result.Add(v);
            }
            return result;
        }

        // Compare a fixed world stretch [480, 720] crossing the x=600 boundary from eyeX=560 and eyeX=640 (80 blocks apart).
        const float minCheckX = 480f, maxCheckX = 720f;
        bg.UpdateSurface(560, depth);
        bg.BuildSurfaceLayer(560f, depth, 0, zOut, xSpan, height, sinkBase, ridgeLift, tint, haze, true, Size);
        var forestA = Slice(BiomeBackground3D.BiomeKind.Forest, minCheckX, maxCheckX);
        var snowA = Slice(BiomeBackground3D.BiomeKind.Snow, minCheckX, maxCheckX);
        var loop = bg.LastLoopPositions.ToArray();
        var skirt = bg.LastSkirt.ToArray();

        bg.UpdateSurface(640, depth);
        bg.BuildSurfaceLayer(640f, depth, 0, zOut, xSpan, height, sinkBase, ridgeLift, tint, haze, true, Size);
        var forestB = Slice(BiomeBackground3D.BiomeKind.Forest, minCheckX, maxCheckX);
        var snowB = Slice(BiomeBackground3D.BiomeKind.Snow, minCheckX, maxCheckX);

        Checks.Assert(forestA.Count > 0 && snowA.Count > 0, $"missing Forest/Snow vertices in fixed slice: F={forestA.Count}, S={snowA.Count}");
        void AssertSame(string name, List<Microsoft.Xna.Framework.Graphics.VertexPositionColorTexture> a, List<Microsoft.Xna.Framework.Graphics.VertexPositionColorTexture> b)
        {
            Checks.Assert(a.Count == b.Count, $"{name}: vertex count changed across 80-block walk ({a.Count} -> {b.Count})");
            for (int i = 0; i < a.Count; i++)
            {
                Checks.Assert(Vector3.Distance(a[i].Position, b[i].Position) < 0.001f,
                    $"{name}[{i}]: position shifted {a[i].Position} -> {b[i].Position}");
                Checks.Assert(Vector2.Distance(a[i].TextureCoordinate, b[i].TextureCoordinate) < 0.0005f,
                    $"{name}[{i}]: UV shifted {a[i].TextureCoordinate} -> {b[i].TextureCoordinate}");
                Checks.Assert(a[i].Color == b[i].Color,
                    $"{name}[{i}]: color/alpha shifted {a[i].Color} -> {b[i].Color}");
            }
        }
        AssertSame("Forest", forestA, forestB);
        AssertSame("Snow", snowA, snowB);

        // Verify the Forest -> Snow alpha transition ramps smoothly without a hard vertical cliff cutoff.
        var northSnow = snowA.Where(v => v.Position.Z < 0f && v.Position.Y < -100f).GroupBy(v => v.Position.X)
            .OrderBy(g => g.Key).Select(g => (X: g.Key, A: g.Average(v => v.Color.A / 255f))).ToList();
        Checks.Assert(northSnow.Count >= 4 && northSnow.First().A < 0.25f && northSnow.Last().A > 0.75f,
            $"Snow boundary ramp missing or abrupt (n={northSnow.Count}, first={northSnow.FirstOrDefault().A:F2}, last={northSnow.LastOrDefault().A:F2})");
        for (int i = 1; i < northSnow.Count; i++)
        {
            float dx = northSnow[i].X - northSnow[i - 1].X;
            if (dx < 1f) continue;
            float da = MathF.Abs(northSnow[i].A - northSnow[i - 1].A);
            Checks.Assert(da < 0.45f, $"Snow vertical cut between x={northSnow[i - 1].X} ({northSnow[i - 1].A:F2}) and x={northSnow[i].X} ({northSnow[i].A:F2})");
        }

        // Verify full 360-degree closure with zero angular gaps around (eyeX=560, z=depth/2).
        Checks.Assert(loop.Length >= 32 && skirt.Length == loop.Length * 6,
            $"skirt does not match closed loop: loop={loop.Length}, skirt={skirt.Length}");
        float zMid = depth * 0.5f;
        var angles = loop.Select(p => MathF.Atan2(p.Z - zMid, p.X - 560f)).OrderBy(a => a).ToList();
        float maxGap = (angles[0] + MathF.Tau) - angles[^1];
        for (int i = 1; i < angles.Count; i++)
            maxGap = MathF.Max(maxGap, angles[i] - angles[i - 1]);
        Checks.Assert(maxGap < MathHelper.ToRadians(25f), $"horizon loop has an angular gap of {MathHelper.ToDegrees(maxGap):F1} deg");
        for (int i = 0; i < loop.Length; i++)
        {
            Vector3 a = loop[i], b = loop[(i + 1) % loop.Length];
            Vector3 s0 = skirt[i * 6].Position, s1 = skirt[i * 6 + 1].Position;
            Checks.Assert(MathF.Abs(s0.X - a.X) < 0.01f && MathF.Abs(s0.Z - a.Z) < 0.01f
                && MathF.Abs(s1.X - b.X) < 0.01f && MathF.Abs(s1.Z - b.Z) < 0.01f,
                $"skirt segment {i} detached from horizon loop");
        }
    }

    // Ocean horizon must continue as Ocean past dry world-edge filler tiles, anchor flat at sea
    // level instead of the sloping seabed, stay low at the horizon rather than rising into the sky
    // like blue mountains, and blend smoothly into neighbouring Forest across all surface layers.
    public static void BiomeBackgroundOcean()
    {
        Fresh();
        Main.worldID = 991155;
        Main.maxTilesX = 1200;
        Main.maxTilesY = 400;
        Main.worldSurface = 220;
        Main.rockLayer = 300;
        Main.tile = Headless.NewTilemap(1201, 401);
        const int seaY = 160;
        for (int x = 1; x < 1199; x++)
        {
            int gy;
            if (x == 1)
            {
                // World-edge dry clay pillar next to ocean water, just like Terraria worldgen.
                for (int y = 158; y < 340; y++)
                {
                    Tile t = Main.tile[x, y];
                    t.HasTile = true;
                    t.TileType = TileID.ClayBlock;
                }
                continue;
            }
            if (x < 160)
            {
                // Sloping sandy ocean seabed from y=250 up to beach at y=158.
                gy = (int)Math.Round(250 - (x - 2) * 92.0 / 158.0);
                for (int y = seaY; y < gy; y++)
                {
                    Tile t = Main.tile[x, y];
                    t.LiquidType = LiquidID.Water;
                    t.LiquidAmount = 255;
                }
                for (int y = gy; y < 340; y++)
                {
                    Tile t = Main.tile[x, y];
                    t.HasTile = true;
                    t.TileType = TileID.Sand;
                }
            }
            else if (x < 200)
            {
                gy = 158;
                for (int y = gy; y < 340; y++)
                {
                    Tile t = Main.tile[x, y];
                    t.HasTile = true;
                    t.TileType = TileID.Sand;
                }
            }
            else
            {
                gy = 160;
                for (int y = gy; y < 340; y++)
                {
                    Tile t = Main.tile[x, y];
                    t.HasTile = true;
                    t.TileType = y == gy ? TileID.Grass : TileID.Dirt;
                }
            }
        }
        World3D.Reset();

        int depth = World3D.Depth;
        var bg = new BiomeBackground3D();
        static (int Width, int Height) Size(int id) => id == 28 ? (1024, 600) : (1024, 435);

        bg.UpdateSurface(200, depth);

        // 1. Out-of-bounds west edge and sloping seabed stay Ocean anchored flat near sea level.
        var beyond = bg.SampleSurface(-40f);
        var edge = bg.SampleSurface(0f);
        var deepSea = bg.SampleSurface(80f);
        Checks.Assert(beyond.Primary == BiomeBackground3D.BiomeKind.Ocean && beyond.SecondaryWeight < 0.05f,
            $"beyond west edge should stay Ocean, got {beyond.Primary}/{beyond.Secondary} ({beyond.SecondaryWeight:F2})");
        Checks.Assert(edge.Primary == BiomeBackground3D.BiomeKind.Ocean && edge.SecondaryWeight < 0.05f,
            $"world-edge column next to ocean should stay Ocean, got {edge.Primary}/{edge.Secondary} ({edge.SecondaryWeight:F2})");
        Checks.Assert(MathF.Abs(deepSea.GroundY - seaY) < 4f,
            $"ocean ground anchor followed sloping seabed ({deepSea.GroundY:F1}) instead of sea level ({seaY})");
        Checks.Assert(MathF.Abs(beyond.GroundY - seaY) < 4f,
            $"beyond-edge ocean anchor drifted to {beyond.GroundY:F1} instead of sea level ({seaY})");

        // 2. Layer 0 Ocean backdrop stays low at the sea horizon instead of towering into the sky.
        Color tint = Color.White, haze = new(185, 224, 252);
        var spec0 = BiomeBackground3D.SurfaceLayerSpec(0);
        bg.BuildSurfaceLayer(200f, depth, 0, spec0.ZOut, spec0.XSpan, spec0.Height, spec0.SinkBase, spec0.RidgeLift, tint, haze, true, Size);
        var oceanVerts = bg.LastBiomeBatch(BiomeBackground3D.BiomeKind.Ocean).ToArray();
        Checks.Assert(oceanVerts.Length > 0, "Ocean layer 0 emitted no vertices");
        float maxOceanY = oceanVerts.Max(v => v.Position.Y);
        float seaWorldY = -seaY;
        Checks.Assert(maxOceanY <= seaWorldY + 40f,
            $"Ocean backdrop towers {maxOceanY - seaWorldY:F1} tiles above sea level (maxY={maxOceanY:F1}, sea={seaWorldY:F1})");

        // 3. Mid layer (where Ocean has no mountain art) fades Forest smoothly over the beach border.
        var spec1 = BiomeBackground3D.SurfaceLayerSpec(1);
        bg.BuildSurfaceLayer(200f, depth, 1, spec1.ZOut, spec1.XSpan, spec1.Height, spec1.SinkBase, spec1.RidgeLift, tint, haze, false, Size);
        var forestMid = bg.LastBiomeBatch(BiomeBackground3D.BiomeKind.Forest).ToArray()
            .Where(v => v.Position.Z < 0f && v.Position.Y > -seaY + 10f && v.Position.X >= 130f && v.Position.X <= 300f)
            .GroupBy(v => v.Position.X).OrderBy(g => g.Key)
            .Select(g => (X: g.Key, A: g.Average(v => v.Color.A / 255f))).ToList();
        Checks.Assert(forestMid.Count >= 4 && forestMid.First().A < 0.3f && forestMid.Last().A > 0.7f,
            $"Forest mid-layer ramp next to Ocean missing or abrupt (n={forestMid.Count}, first={forestMid.FirstOrDefault().A:F2}, last={forestMid.LastOrDefault().A:F2})");
        for (int i = 1; i < forestMid.Count; i++)
        {
            float da = MathF.Abs(forestMid[i].A - forestMid[i - 1].A);
            Checks.Assert(da < 0.32f,
                $"Forest mid-layer cut near Ocean between x={forestMid[i - 1].X} ({forestMid[i - 1].A:F2}) and x={forestMid[i].X} ({forestMid[i].A:F2})");
        }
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

    // Hell's towers are far deeper than houses: their painted wall stands at the shell, not
    // across the middle of the room, the shell is their brick all over, and the forge is a model.
    public static void HellRooms()
    {
        Fresh();
        World3D.UnderworldLayerOverride = 240;
        try
        {
            SyntheticWorld.Fill(80, 236, 130, 275, TileID.Ash);
            SyntheticWorld.Room(96, 246, 114, 258, TileID.ObsidianBrick, WallID.ObsidianBrickUnsafe);
            for (int i = 0; i < 6; i++)
                SyntheticWorld.Set(104 + i % 3, 256 + i / 3, TileID.Hellforge, i % 3 * 18, i / 3 * 18);
            World3D.Reset();
            foreach (int z in new[] { World3D.HellRoomZMin - 1, World3D.HellRoomZMax + 1 })
                for (int x = 98; x <= 112; x++)
                    Checks.Assert(World3D.TryGetTileType(x, 252, z, out ushort shell) && shell == TileID.ObsidianBrick, $"shell at {x},252,{z} is {shell}");
            var renderer = NewRenderer();
            Settle(renderer, View(105, 254, true));
            var walls = new HashSet<float>();
            int forge = 0, flat = 0;
            foreach (var chunk in renderer.Chunks)
                foreach (var range in chunk.Ranges)
                    for (int i = range.Start; i < range.Start + range.Count; i++)
                    {
                        Vector3 p = chunk.CpuVertices[i].Position;
                        if (range.Layer is Layer.WallBack or Layer.WallFront && p.X > 98 && p.X < 112 && p.Y < -248 && p.Y > -255)
                            walls.Add(MathF.Round(p.Z));
                        if (range.Layer == Layer.Models && p.X >= 104 && p.X <= 107 && p.Y <= -256 && p.Y >= -258) forge++;
                        if (range.Type == TileID.Hellforge) flat++;
                    }
            Checks.Assert(walls.All(z => z <= World3D.HellRoomZMin || z >= World3D.HellRoomZMax + 1), $"painted walls at depths {string.Join(", ", walls)}");
            Checks.Assert(forge > 100 && flat == 0, $"the forge is {forge} model corners and {flat} flat ones");
        }
        finally { World3D.UnderworldLayerOverride = null; }
    }

    // Palms keep vanilla's frames: TileFrameY is the lean in pixels, the sheet row is the
    // sand below, and the tile at the top is the crown. They stand scattered over the depth
    // and fall to an axe where they are drawn.
    public static void MeshPalms()
    {
        Fresh();
        const int ground = 100, tall = 14;
        ushort[] sands = { TileID.Sand, TileID.Crimsand, TileID.Pearlsand, TileID.Ebonsand };
        for (int x = 10; x <= 120; x++)
            for (int y = 60; y < ground; y++)
                SyntheticWorld.Clear(x, y);
        var palms = new List<(int X, int Style, int Lean)>();
        for (int i = 0; i < 16; i++)
        {
            int x = 18 + 6 * i, lean = i % 5 * 8 - 16;
            SyntheticWorld.Fill(x - 3, ground, x + 2, ground + 30, sands[i % 4]);
            for (int up = 0; up < tall; up++)
                SyntheticWorld.Set(x, ground - 1 - up, TileID.PalmTree,
                    up == 0 ? 66 : up == tall - 1 ? 88 + 22 * (i % 3) : 22 * (up % 3),
                    Math.Sign(lean) * Math.Min(Math.Abs(lean), Math.Max(0, up - 3) * 2));
            palms.Add((x, i % 4, lean));
        }
        var asset = (Asset<Texture2D>)Activator.CreateInstance(typeof(Asset<Texture2D>), Any, null, new object[] { "palms" }, null);
        typeof(Asset<Texture2D>).GetField("ownValue", Any).SetValue(asset, FakeTexture(246, 328));
        typeof(Asset<Texture2D>).GetProperty("State").GetSetMethod(true).Invoke(asset, new object[] { AssetState.Loaded });
        TextureAssets.TreeTop[15] = asset;

        var renderer = NewRenderer();
        Settle(renderer, View(65, 95, false));
        // Quads by layer, middle and bottom; the value is the texture corner in pixels.
        var quads = new Dictionary<(Layer Layer, float X, float Bottom, float Z), Vector2>();
        foreach (var chunk in renderer.Chunks)
            foreach (var range in chunk.Ranges)
                for (int i = range.Start; range.Type == TileID.PalmTree && i < range.Start + range.Count; i += 6)
                {
                    Vector3 min = new(float.MaxValue), max = new(float.MinValue);
                    Vector2 uv = Vector2.One;
                    for (int k = i; k < i + 6; k++)
                    {
                        min = Vector3.Min(min, chunk.CpuVertices[k].Position);
                        max = Vector3.Max(max, chunk.CpuVertices[k].Position);
                        uv = Vector2.Min(uv, chunk.CpuVertices[k].TextureCoordinate);
                    }
                    Vector3 middle = (min + max) / 2;
                    uv *= range.Layer == Layer.TreeTop ? new Vector2(246, 328) : new Vector2(288, 270);
                    quads[(range.Layer, MathF.Round(middle.X, 2), MathF.Round(min.Y, 2), MathF.Round(middle.Z, 2))] = uv;
                }

        var chop = typeof(TerrariumSystem).GetMethod("TryChopTree", Any);
        object system = RuntimeHelpers.GetUninitializedObject(typeof(TerrariumSystem));
        var layers = new HashSet<float>();
        foreach (var (x, style, _) in palms)
        {
            float z = World3D.GetPropZ(x, ground - 1, TileID.PalmTree);
            layers.Add(z);
            for (int y = ground - 1; y >= ground - tall; y--)
            {
                Tile t = Main.tile[x, y];
                bool top = y == ground - tall;
                float middle = MathF.Round(x + 0.5f + t.TileFrameY / 16f, 2);
                Checks.Assert(World3D.GetPropZ(x, y, TileID.PalmTree) == z, $"palm {x} is torn apart at row {y}");
                Checks.Assert(quads.ContainsKey((Layer.Trunk, middle, -y - 1, z)) == !top, $"palm {x} row {y}: trunk missing or on the crown");
                Checks.Assert(quads.ContainsKey((Layer.TreeTop, middle, -y - 1, z)) == top, $"palm {x} row {y}: crown missing or misplaced");
                Vector2 uv = quads[(top ? Layer.TreeTop : Layer.Trunk, middle, -y - 1, z)];
                Vector2 frame = top ? new((t.TileFrameX - 88) / 22 * 82, style * 82) : new(t.TileFrameX, style * 22);
                Checks.Assert(Vector2.Distance(uv, frame + new Vector2(0.5f)) < 0.1f, $"palm {x} row {y}: texture {uv}, vanilla {frame}");
            }
            int cut = ground - 4;
            var eye = new Vector3(x + 0.5f + Main.tile[x, cut].TileFrameY / 16f, -cut - 0.5f, z + 2.5f);
            for (int hit = 0; hit < 3; hit++)
                chop.Invoke(system, new object[] { eye, -Vector3.UnitZ });
            Checks.Assert(!Main.tile[x, cut].HasTile, $"palm {x} cannot be chopped where it is drawn");
        }
        Checks.Assert(layers.Count > palms.Count / 2, $"{palms.Count} palms share {layers.Count} layers");
    }

    // Every tile of a tree or tall plant stands on one layer, above the sky row or
    // below it, and an edit at its footing redraws all of it, across chunk rows.
    public static void TreeDepth()
    {
        Fresh();
        for (int x = 20; x <= 150; x++)
            for (int y = 20; y <= 100; y++)
            {
                SyntheticWorld.Clear(x, y);
                SyntheticWorld.Wall(x, y, (ushort)0);
            }
        // Rows 45 (the sky zone's edge: spawn 100) and 64 (a chunk border) are
        // crossed by these.
        var things = new List<(string Name, List<(int X, int Y)> Tiles, int FootX, int FootY)>();
        List<(int, int)> Column(ushort type, int x, int top, int bottom)
        {
            var tiles = new List<(int, int)>();
            for (int y = top; y <= bottom; y++)
            {
                SyntheticWorld.Set(x, y, type, type == TileID.PalmTree ? 22 : 0);
                tiles.Add((x, y));
            }
            return tiles;
        }
        void Rooted(string name, ushort type, ushort soil, int x, int ground, int tall)
        {
            SyntheticWorld.Fill(x - 2, ground, x + 2, ground + 3, soil);
            things.Add((name, Column(type, x, ground - tall, ground - 1), x, ground - 1));
        }
        Rooted("palm over the chunk border", TileID.PalmTree, TileID.Sand, 30, 75, 22);
        Rooted("palm into the sky rows", TileID.PalmTree, TileID.Sand, 44, 55, 22);
        foreach (var (name, x, ground) in new[] { ("tree over the chunk border", 60, 72), ("tree into the sky rows", 76, 56) })
        {
            Rooted(name, TileID.Trees, TileID.Grass, x, ground, 18);
            SyntheticWorld.Set(x - 1, ground, TileID.Grass);

            SyntheticWorld.Clear(x + 1, ground); // a slope under the roots
            // Two branches one above the other are not a trunk.
            foreach (var (dx, up) in new[] { (-1, 1), (-1, 6), (-1, 7), (1, 9), (1, 10), (-1, 13) })
            {
                SyntheticWorld.Set(x + dx, ground - up, TileID.Trees, dx < 0 ? 44 : 66, 198);
                things[^1].Tiles.Add((x + dx, ground - up));
            }
        }
        Rooted("cactus", TileID.Cactus, TileID.Sand, 92, 52, 12);
        foreach (var (x, y) in new[] { (93, 45), (93, 44), (93, 43), (93, 42) })
        {
            SyntheticWorld.Set(x, y, TileID.Cactus);
            things[^1].Tiles.Add((x, y));
        }
        Rooted("bamboo", TileID.Bamboo, TileID.JungleGrass, 104, 72, 16);
        Rooted("cattail", TileID.Cattail, TileID.Grass, 112, 70, 10);
        SyntheticWorld.Fill(118, 49, 122, 50, TileID.Grass);
        things.Add(("vine", Column(TileID.Vines, 120, 51, 70), 120, 51));

        float Depth(string name, List<(int X, int Y)> tiles)
        {
            float z = World3D.GetPropZ(tiles[0].X, tiles[0].Y, Main.tile[tiles[0].X, tiles[0].Y].TileType);
            foreach (var (x, y) in tiles)
            {
                float other = World3D.GetPropZ(x, y, Main.tile[x, y].TileType);
                Checks.Assert(other == z, $"{name} is torn apart: row {tiles[0].Y} at {z}, {x},{y} at {other}");
            }
            return z;
        }

        var torn = new List<string>();
        foreach (var (name, tiles, _, _) in things)
            try { Depth(name, tiles); }
            catch (Exception e) { torn.Add(e.Message); }
        Checks.Assert(torn.Count == 0, string.Join("; ", torn));

        var renderer = NewRenderer();
        var view = View(85, 64, false);
        Settle(renderer, view);
        foreach (var (name, tiles, footX, footY) in things)
        {
            float z = Depth(name, tiles);
            int support = name == "vine" ? footY - 1 : footY + 1;
            Checks.Assert(World3D.MineBlock(footX, support, (int)z), $"{name}: nothing to mine at its foot, {footX},{support},{(int)z}");
            Checks.Assert(Depth(name, tiles) != z, $"{name}: mining its footing did not move it");
            Settle(renderer, view);
            var scratch = NewRenderer();
            Settle(scratch, view);
            var expected = scratch.Chunks.ToDictionary(c => (c.ChunkX, c.YBand));
            foreach (var chunk in renderer.Chunks)
                Checks.Assert(chunk.Core.IsEmpty || chunk.CpuVertices.AsSpan().SequenceEqual(
                    expected[(chunk.ChunkX, chunk.YBand)].CpuVertices), $"{name}: chunk {chunk.Core} is stale after the edit");
        }
    }

    // Every tree type, with its sheets loaded, is built from vanilla's pixels: no flat
    // colour geometry, a crown on the top tile and a branch sheet on every branch tile.
    public static void MeshTrees()
    {
        Fresh();
        const int ground = 100, tall = 8, top = ground - tall;
        var trees = new List<(int X, ushort Tree, ushort Soil)>();
        foreach (ushort soil in new[] { TileID.Grass, TileID.JungleGrass, TileID.SnowBlock, TileID.CorruptGrass,
            TileID.CrimsonGrass, TileID.HallowedGrass, TileID.MushroomGrass })
            trees.Add((0, TileID.Trees, soil));
        for (ushort gem = TileID.TreeTopaz; gem <= TileID.TreeAmber; gem++)
            trees.Add((0, gem, TileID.Stone));
        trees.AddRange(new[] { (0, TileID.VanityTreeSakura, TileID.Grass), (0, TileID.VanityTreeYellowWillow, TileID.Grass),
            (0, TileID.TreeAsh, TileID.AshGrass), (0, TileID.PalmTree, TileID.Sand),
            (0, TileID.MushroomTrees, TileID.MushroomGrass), (0, TileID.Cactus, TileID.Sand) });
        bool Branched(ushort tree) => tree is not (TileID.PalmTree or TileID.MushroomTrees or TileID.Cactus);

        for (int x = 10; x <= 20 + 8 * trees.Count; x++)
        {
            for (int y = 60; y < ground; y++)
                SyntheticWorld.Clear(x, y);
            SyntheticWorld.Fill(x, ground, x, ground + 10, TileID.Stone);
        }
        for (int i = 0; i < trees.Count; i++)
        {
            var (_, tree, soil) = trees[i];
            int x = 16 + 8 * i;
            trees[i] = (x, tree, soil);
            SyntheticWorld.Fill(x - 3, ground, x + 3, ground + 2, soil);
            for (int y = top; y < ground; y++)
                SyntheticWorld.Set(x, y, tree);
            if (tree == TileID.PalmTree)
                SyntheticWorld.Set(x, top, tree, 88);
            else if (tree == TileID.MushroomTrees)
                SyntheticWorld.Set(x, top, tree, 36);
            else if (Branched(tree))
            {
                SyntheticWorld.Set(x, top, tree, 22, 198);
                SyntheticWorld.Set(x - 1, top + 3, tree, 44, 220);
                SyntheticWorld.Set(x + 1, top + 4, tree, 66, 242);
            }
        }

        // One fake sheet per style, large enough for the widest and tallest frame.
        var previousTops = (Asset<Texture2D>[])TextureAssets.TreeTop.Clone();
        var previousBranches = (Asset<Texture2D>[])TextureAssets.TreeBranch.Clone();
        var previousCap = TextureAssets.ShroomCap;
        Asset<Texture2D> Sheet(int width, int height)
        {
            var asset = (Asset<Texture2D>)Activator.CreateInstance(typeof(Asset<Texture2D>), Any, null, new object[] { "tree" }, null);
            typeof(Asset<Texture2D>).GetField("ownValue", Any).SetValue(asset, FakeTexture(width, height));
            typeof(Asset<Texture2D>).GetProperty("State").GetSetMethod(true).Invoke(asset, new object[] { AssetState.Loaded });
            return asset;
        }
        try
        {
            for (int i = 0; i < TextureAssets.TreeTop.Length; i++)
                TextureAssets.TreeTop[i] = Sheet(2400, 700);
            for (int i = 0; i < TextureAssets.TreeBranch.Length; i++)
                TextureAssets.TreeBranch[i] = Sheet(84, 800);
            TextureAssets.ShroomCap = Sheet(186, 130);
            var renderer = NewRenderer();
            var tiles = (Dictionary<ushort, Texture2D>)typeof(Renderer3D).GetField("_tileTextures", Any).GetValue(renderer);
            tiles[TileID.Trees] = FakeTexture(1408, 1064);
            Settle(renderer, View(70, 95, false));
            Settle(renderer, View(150, 95, false));

            var topSheets = TextureAssets.TreeTop.Append(TextureAssets.ShroomCap).Select(a => a.Value).ToHashSet();
            var branchSheets = TextureAssets.TreeBranch.Select(a => a.Value).ToHashSet();
            foreach (var (x, tree, soil) in trees)
            {
                string name = $"{TileID.Search.GetName(tree)} on {TileID.Search.GetName(soil)}";
                int flat = 0, crown = 0, branches = 0;
                foreach (var chunk in renderer.Chunks)
                    foreach (var range in chunk.Ranges)
                        for (int i = range.Start; i < range.Start + range.Count; i++)
                        {
                            Vector3 p = chunk.CpuVertices[i].Position;
                            if (Math.Abs(p.X - x - 0.5f) > 3.9f || p.Y < -ground + 0.01f || p.Y > -top + 8)
                                continue;
                            if (range.Layer == Layer.Models) flat++;
                            else if (range.Layer == Layer.TreeTop && range.Texture != null && topSheets.Contains(range.Texture)) crown++;
                            else if (range.Layer == Layer.TreeTop && range.Texture != null && branchSheets.Contains(range.Texture)) branches++;
                        }
                Checks.Assert(flat == 0, $"{name}: {flat} untextured vertices");
                Checks.Assert(tree == TileID.Cactus || crown > 0, $"{name}: no crown from its sheet");
                Checks.Assert(!Branched(tree) || branches > 0, $"{name}: no branch from its sheet");
            }
        }
        finally
        {
            previousTops.CopyTo(TextureAssets.TreeTop, 0);
            previousBranches.CopyTo(TextureAssets.TreeBranch, 0);
            TextureAssets.ShroomCap = previousCap;
        }
    }

    // A station off HomeZ is one override plus a Crafting3D record. It is drawn as the
    // whole object, cell for cell with the frames vanilla writes for the same station at HomeZ.
    public static void MeshStations()
    {
        Fresh();
        Crafting3D.Reset();
        const int floor = 70;
        int home = World3D.HomeZ, z = home + 20;
        var (xs, ys, zs, vals) = (new List<int>(), new List<int>(), new List<int>(), new List<ushort>());
        for (int x = 100; x <= 160; x++)
        {
            for (int y = 40; y <= floor; y++)
                if (y < floor) SyntheticWorld.Clear(x, y);
                else SyntheticWorld.Set(x, y, TileID.Stone);
            for (int layer = 0; layer < World3D.Depth; layer++)
                for (int y = floor - 6; y <= floor; y++)
                    if (layer != home)
                    {
                        xs.Add(x); ys.Add(y); zs.Add(layer);
                        vals.Add((ushort)(y == floor ? TileID.Stone + 1 : 0));
                    }
        }
        // An old save: a loom without a record stays one cell.
        xs.Add(150); ys.Add(floor - 1); zs.Add(z); vals.Add(TileID.Loom + 1);
        World3D.ImportOverrides(xs.ToArray(), ys.ToArray(), zs.ToArray(), vals.ToArray());

        var renderer = NewRenderer();
        var view = View(130, floor - 2, false);
        Settle(renderer, view);

        // Lower left corner and texture corner of every quad of a tile type on layer z.
        List<(Vector3 Corner, Vector2 Uv)> Quads(int type)
        {
            var quads = new List<(Vector3, Vector2)>();
            foreach (var chunk in renderer.Chunks)
                foreach (var range in chunk.Ranges)
                    for (int i = range.Start; range.Layer == Layer.Prop && range.Type == type && i < range.Start + range.Count; i += 6)
                    {
                        Vector3 corner = new(float.MaxValue);
                        Vector2 uv = new(float.MaxValue);
                        for (int k = i; k < i + 6; k++)
                        {
                            corner = Vector3.Min(corner, chunk.CpuVertices[k].Position);
                            uv = Vector2.Min(uv, chunk.CpuVertices[k].TextureCoordinate);
                        }
                        if (corner.Z == z + 0.5f)
                            quads.Add((corner, uv));
                    }
            return quads;
        }

        Checks.Assert(Quads(TileID.Loom).Count == 1, $"loom without a record: {Quads(TileID.Loom).Count} cells, not 1");

        // 125 crosses a chunk border.
        foreach (var (left, type, style) in new[] {
            (102, TileID.TinkerersWorkbench, 0), (107, TileID.Sawmill, 0), (112, TileID.Loom, 0),
            (117, TileID.MythrilAnvil, 1), (125, TileID.AlchemyTable, 0), (130, TileID.Bookcases, 4) })
        {
            string name = $"{TileID.Search.GetName(type)} style {style}";
            int already = Quads(type).Count;
            var data = Terraria.ObjectData.TileObjectData.GetTileData(type, style);
            int top = floor - data.Height;
            foreach (int layer in new[] { home, z })
                Checks.Assert(Crafting3D.Place(left + data.Origin.X, top + data.Origin.Y, layer, type, style), $"{name}: not placed at {layer}");
            Settle(renderer, view);
            var quads = Quads(type);
            Checks.Assert(quads.Count - already == data.Width * data.Height,
                $"{name}: {quads.Count - already} cells drawn, not {data.Width}x{data.Height}");
            for (int x = left; x < left + data.Width; x++)
                for (int y = top; y < floor; y++)
                {
                    Tile vanilla = Main.tile[x, y];
                    Checks.Assert(vanilla.TileType == type, $"{name}: vanilla did not place {x},{y}");
                    var uv = new Vector2((vanilla.TileFrameX + 0.5f) / 288, (vanilla.TileFrameY + 0.5f) / 270);
                    Checks.Assert(quads.Any(q => q.Corner == new Vector3(x, -y - 1, z + 0.5f) && Vector2.Distance(q.Uv, uv) < 1e-5f),
                        $"{name}: cell {x},{y} is not drawn with vanilla's frame {vanilla.TileFrameX},{vanilla.TileFrameY}");
                }
            Checks.Assert(Crafting3D.TryFindAt(left, top, z, out var station), $"{name}: station lost");
            Crafting3D.Break(station);
            Settle(renderer, view);
            Checks.Assert(Quads(type).Count == already, $"{name}: still drawn after it was broken");
        }
        Crafting3D.Reset();
    }

    // Main-thread time per frame of the chunk cache. 30 tiles per second at 60 fps.
    public static void BenchWalk()
    {
        Fresh();
        HorizonChecks.Wide();
        foreach (bool enabled in new[] { false, true })
        {
            using var wide = NewRenderer();
            wide.HorizonEnabled = enabled;
            Settle(wide, View(1000, 110, false));
            var timeout = Stopwatch.StartNew();
            while (enabled && !wide.Horizon.Idle)
            {
                Checks.Assert(timeout.Elapsed.TotalSeconds < 30, "wide horizon never settled");
                wide.UpdateChunks(null, View(1000, 110, false));
                Thread.Sleep(1);
            }
            GC.Collect();
            int installed = wide.Horizon.Installed;
            var frames = new List<double>();
            for (int i = 0; i < 280; i++)
            {
                long start = Stopwatch.GetTimestamp();
                wide.UpdateChunks(null, View(1000+i*.5f, 110, false));
                frames.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                Thread.Sleep(Math.Max(0,16-(int)frames[^1]));
            }
            Checks.Assert(enabled ? wide.Horizon.Installed > installed : installed == 0, "wide horizon scheduler");
            Report(enabled ? "wide horizon" : "wide baseline", frames);
        }
        foreach (var (name, y, underground) in new[] { ("surface", 100, false), ("caves", 200, true) })
        {
            Fresh();
            using var renderer = NewRenderer();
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

    // Carrying a held torch while walking and flying through caves, bare and with 30 placed torches around.
    // Reports main-thread median, p95, p99, worst ms per frame and relight settle time (frames and ms).
    public static void BenchTorch()
    {
        void RunSuite(string label, float torchStrength, float caveBrightness)
        {
            CaveLight3D.SetOverride(torchStrength, caveBrightness);
            try
            {
                Console.WriteLine($"  --- {label} (torch {torchStrength:F1}, cave {caveBrightness:F1}) ---");
                foreach (var (placedCount, tag) in new[] { (0, "0 torches"), (30, "30 torches") })
                {
                    Fresh();
                    if (placedCount > 0)
                    {
                        int placed = 0;
                        for (int tx = 160; tx <= 330 && placed < placedCount; tx += 5)
                            for (int ty = 185; ty <= 220 && placed < placedCount; ty += 4)
                            {
                                int z = World3D.Home(tx, ty) + (placed % 5 - 2) * 3;
                                if (World3D.InBounds(tx, ty, z) && !World3D.IsSolid(tx, ty, z)
                                    && World3D.PlaceProp(tx, ty, z, TileID.Torches))
                                    placed++;
                            }
                        Checks.Assert(placed >= placedCount, $"only placed {placed} torches");
                    }
                    foreach (var (mode, step, frames) in new[] { ("walk", 0.2f, 240), ("fly", 0.5f, 240) })
                    {
                        using var renderer = NewRenderer();
                        int y = 200;
                        Renderer3D.ChunkView HeldView(float x)
                            => new((int)x, y, new Vector3(x + 0.5f, -y - 0.5f, World3D.Home((int)x, y) + 0.5f), true, true, null);
                        Settle(renderer, HeldView(170));
                        GC.Collect();
                        var ms = new List<double>(frames);
                        float x = 170;
                        for (int i = 0; i < frames; i++, x += step)
                        {
                            var clock = Stopwatch.StartNew();
                            renderer.UpdateChunks(null, HeldView(x));
                            ms.Add(clock.Elapsed.TotalMilliseconds);
                            Thread.Sleep(Math.Max(0, 16 - (int)clock.Elapsed.TotalMilliseconds));
                        }
                        // Measure how many frames and ms until relight settles after stopping.
                        var settleClock = Stopwatch.StartNew();
                        int settleFrames = 0;
                        while (renderer.PendingChunks > 0)
                        {
                            renderer.UpdateChunks(null, HeldView(x));
                            settleFrames++;
                            Thread.Sleep(16);
                            Checks.Assert(settleClock.Elapsed.TotalSeconds < 30, "torch relight never settled");
                        }
                        Report($"{mode} {tag}", ms, $"settle {settleFrames}f ({settleClock.Elapsed.TotalMilliseconds:F0} ms)");
                    }
                }
            }
            finally
            {
                CaveLight3D.ClearOverride();
            }
        }

        RunSuite("old (perf-like)", CaveLight3D.OldTorchStrength, CaveLight3D.OldCaveBrightness);
        RunSuite("default", CaveLight3D.DefaultTorchStrength, CaveLight3D.DefaultCaveBrightness);
        RunSuite("strongest", CaveLight3D.MaxTorchStrength, CaveLight3D.MaxCaveBrightness);
    }

    private static void Report(string name, List<double> ms, string extra = null)
    {
        ms.Sort();
        string tail = extra == null ? "" : $", {extra}";
        Console.WriteLine($"  {name,-16} ms per frame: median {ms[ms.Count / 2],6:F2}, "
            + $"95% {ms[(int)((ms.Count - 1) * 0.95)],6:F2}, 99% {ms[(int)((ms.Count - 1) * 0.99)],6:F2}, worst {ms[^1],6:F2} ({ms.Count} frames{tail})");
    }

    // A crater blasted in deep beach sand beside the ocean must not stall ticks while sand falls.
    // Every tick runs falling sand, chunk updates, liquid prepare, and waterfall updates until settled.
    public static void SandBlast()
    {
        Fresh();
        for (int x = 1; x <= 130; x++)
        {
            for (int y = 40; y < 165; y++)
                SyntheticWorld.Clear(x, y);
            SyntheticWorld.Fill(x, 165, x, 175, TileID.Stone);
            if (x < 60)
            {
                SyntheticWorld.Pool(x, 104, x, 145, LiquidID.Water);
                SyntheticWorld.Fill(x, 146, x, 164, TileID.Sand);
            }
            else
            {
                SyntheticWorld.Fill(x, 100, x, 164, TileID.Sand);
            }
        }
        World3D.Reset();
        Liquid3D.Reset();
        LiquidFlow3D.Reset();
        FallingBlocks3D.Reset();
        Waterfall3D.Reset();

        int cx = 76, cy = 118, cz = World3D.HomeZ + 12;
        float radius = 6f;
        var view = View(74, 108, false);
        var body = new Player3D { Position = new Vector3(74.5f, -108f, cz + 0.5f) };
        var tickField = typeof(Main).GetField("_gameUpdateCount", Any);

        var renderer = NewRenderer();
        Settle(renderer, view);
        Liquid3D.Prepare(body, false);
        Waterfall3D.Update(74, 108, false);

        int x0 = cx - 10, x1 = cx + 10, y0 = 96, y1 = 165;
        int z0 = Math.Max(0, cz - 10), z1 = Math.Min(World3D.Depth - 1, cz + 10);
        int CountSand()
        {
            int count = 0;
            for (int z = z0; z <= z1; z++)
                for (int x = x0; x <= x1; x++)
                    for (int y = y0; y <= y1; y++)
                        if (World3D.TryGetTileType(x, y, z, out ushort t) && t == TileID.Sand)
                            count++;
            return count;
        }

        int sandBefore = CountSand();
        int carved = World3D.CarveSphereCrater(cx, cy, cz, radius);
        Checks.Assert(carved > 0, "sand-blast: nothing carved");
        int sandAfterCarve = CountSand();
        Checks.Assert(sandAfterCarve < sandBefore, "sand-blast: no sand carved");

        var tFall = new List<double>();
        var tChunks = new List<double>();
        var tLiquid = new List<double>();
        var tWaterfall = new List<double>();
        var tTotal = new List<double>();
        var sw = new Stopwatch();

        int ticks = 0;
        const int maxTicks = 600;
        while (ticks < maxTicks)
        {
            tickField.SetValue(null, (uint)tickField.GetValue(null) + 1);
            double total = 0;

            sw.Restart();
            FallingBlocks3D.Step(null, null);
            sw.Stop();
            double d = sw.Elapsed.TotalMilliseconds;
            tFall.Add(d); total += d;

            sw.Restart();
            renderer.UpdateChunks(null, view);
            sw.Stop();
            d = sw.Elapsed.TotalMilliseconds;
            tChunks.Add(d); total += d;

            sw.Restart();
            Liquid3D.Prepare(body, false);
            sw.Stop();
            d = sw.Elapsed.TotalMilliseconds;
            tLiquid.Add(d); total += d;

            sw.Restart();
            Waterfall3D.Update(74, 108, false);
            sw.Stop();
            d = sw.Elapsed.TotalMilliseconds;
            tWaterfall.Add(d); total += d;

            tTotal.Add(total);
            ticks++;
            if (FallingBlocks3D.ActiveCount == 0 && FallingBlocks3D.PendingCount == 0)
                break;
        }

        void PrintPart(string label, List<double> ms)
        {
            ms.Sort();
            double med = ms[ms.Count / 2];
            double p95 = ms[(int)((ms.Count - 1) * 0.95)];
            double max = ms[^1];
            Console.WriteLine($"  {label,-12} median {med,6:F2} ms, p95 {p95,6:F2} ms, max {max,6:F2} ms ({ms.Count} ticks)");
        }

        Console.WriteLine($"  carved {carved}, ticks {ticks}, sand {sandBefore} -> {sandAfterCarve}");
        PrintPart("falling", tFall);
        PrintPart("chunks", tChunks);
        PrintPart("liquid", tLiquid);
        PrintPart("waterfall", tWaterfall);
        PrintPart("total", tTotal);

        Checks.Assert(FallingBlocks3D.ActiveCount == 0 && FallingBlocks3D.PendingCount == 0,
            $"sand-blast: sand did not settle in {maxTicks} ticks (active={FallingBlocks3D.ActiveCount}, pending={FallingBlocks3D.PendingCount})");
        int sandSettled = CountSand();
        Checks.Assert(sandSettled == sandAfterCarve,
            $"sand-blast: sand count changed while falling ({sandAfterCarve} -> {sandSettled})");

        Settle(renderer, view);
        var scratch = NewRenderer();
        Settle(scratch, view);
        var expected = scratch.Chunks.ToDictionary(c => (c.ChunkX, c.YBand));
        foreach (var chunk in renderer.Chunks)
            Checks.Assert(chunk.Core.IsEmpty || chunk.CpuVertices.AsSpan().SequenceEqual(
                expected[(chunk.ChunkX, chunk.YBand)].CpuVertices),
                $"sand-blast: chunk {chunk.Core} differs from a fresh build");

        var sortedTotal = new List<double>(tTotal);
        sortedTotal.Sort();
        double totalMedian = sortedTotal[sortedTotal.Count / 2];
        Checks.Assert(totalMedian < 5.0, $"sand-blast: median tick {totalMedian:F2} ms >= 5.0 ms");
    }
}
