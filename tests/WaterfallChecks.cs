using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.ID;

namespace Terrarium3D.Tests;

internal static class WaterfallChecks
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    // An open box of sky the scenes are built in; the synthetic ground is far below.
    private const int Left = 100, Right = 200, Top = 20, Bottom = 90;

    private delegate void DrawSprite(WaterfallManager self, int type, int x, int y, float opacity,
        Vector2 position, Rectangle source, Color color, SpriteEffects effects);
    private delegate void DrawSpriteHook(DrawSprite orig, WaterfallManager self, int type, int x, int y, float opacity,
        Vector2 position, Rectangle source, Color color, SpriteEffects effects);

    // No mods are loaded, so the mod hook for a tile's waterfall style has nothing to run.
    private static Hook _styles;
    private delegate void ChangeStyle(int type, ref int style);
    private delegate void ChangeStyleHook(ChangeStyle orig, int type, ref int style);

    private static void Scene()
    {
        SyntheticWorld.Build();
        _styles ??= new Hook(typeof(Terraria.ModLoader.TileLoader).GetMethod("ChangeWaterfallStyle", Any),
            new ChangeStyleHook((ChangeStyle _, int _, ref int _) => { }));
        Main.gfxQuality = 1f;
        Main.player[Main.myPlayer] ??= new Player();
        Main.waterStyle = 0;
        for (int x = Left; x <= Right; x++)
        for (int y = Top; y <= Bottom; y++)
            Erase(x, y);
        for (int x = 380; x < 470; x++) // the synthetic clouds: vanilla would draw their rain
        for (int y = 20; y < 80; y++)
            Erase(x, y);
        World3D.Reset();
        Waterfall3D.Reset();
    }

    private static void Erase(int x, int y)
    {
        Tile t = Main.tile[x, y];
        t.ClearEverything();
    }

    private static void Half(int x, int y)
    {
        SyntheticWorld.Set(x, y, TileID.Stone);
        Tile t = Main.tile[x, y];
        t.IsHalfBlock = true;
    }

    private static void Water(int x, int y, byte amount = 255, int liquid = LiquidID.Water)
    {
        Tile t = Main.tile[x, y];
        t.LiquidType = liquid;
        t.LiquidAmount = amount;
    }

    // A water tank on a shelf in the sky whose right end is a half brick: the spill falls to the floor.
    private const int Lip = 150, Shelf = 40, Floor = 70;

    private static void Ledge()
    {
        for (int x = Lip - 5; x < Lip; x++) SyntheticWorld.Set(x, Shelf + 1, TileID.Stone);
        SyntheticWorld.Set(Lip - 5, Shelf, TileID.Stone);
        for (int x = Lip - 4; x < Lip; x++) Water(x, Shelf);
        Half(Lip, Shelf);
        for (int x = Lip - 8; x <= Lip + 8; x++) SyntheticWorld.Set(x, Floor, TileID.Stone);
        SyntheticWorld.Set(Lip - 8, Floor - 1, TileID.Stone); // a basin: the runoff stays on this floor
        SyntheticWorld.Set(Lip + 8, Floor - 1, TileID.Stone);
    }

    private static void Tick()
        => typeof(Main).GetField("_gameUpdateCount", Any).SetValue(null, Main.GameUpdateCount + 1);

    private static void Frames(int count)
    {
        for (int i = 0; i < count; i++)
        {
            Tick();
            Waterfall3D.Update(Lip, 50, false);
        }
    }

    // Long enough for the one-strip-a-frame sweep to come round the whole window.
    private static void Sweep() => Frames(2 * (2 * Waterfall3D.RadiusX / Waterfall3D.StripWidth + 2));

    private static List<Waterfall3D.Quad> Falls(float x0 = Left, float x1 = Right)
        => Waterfall3D.Quads.Where(q => q.Material >= 0 && q.A.X >= x0 && q.A.X <= x1).ToList();

    private static IEnumerable<Vector3> Corners(IEnumerable<Waterfall3D.Quad> quads)
        => quads.SelectMany(q => new[] { q.A, q.B, q.C, q.D });

    // ---- the middle layer is vanilla's, draw for draw ----

    private static List<(int Type, float X, float Y, Rectangle Source, bool Flip, float Alpha)> Vanilla()
    {
        var drawn = new List<(int, float, float, Rectangle, bool, float)>();
        Main.screenPosition = Vector2.Zero;
        Main.screenWidth = SyntheticWorld.Width * 16;
        Main.screenHeight = SyntheticWorld.Height * 16;
        Array.Clear(Main.liquidAlpha);
        Main.liquidAlpha[0] = 1f;
        using var sprite = new Hook(typeof(WaterfallManager).GetMethods(Any).Single(m => m.Name == "DrawWaterfall" && m.GetParameters().Length == 8),
            new DrawSpriteHook((_, _, type, _, _, opacity, position, source, _, effects)
                => drawn.Add((type, position.X, position.Y, source, effects == SpriteEffects.FlipHorizontally, opacity))));
        using var light = new Hook(typeof(Lighting).GetMethod("GetColor", new[] { typeof(int), typeof(int) }),
            new Func<Func<int, int, Color>, int, int, Color>((_, _, _) => new Color(10, 10, 10)));
        using var glow = new Hook(typeof(Lighting).GetMethod("AddLight", new[] { typeof(int), typeof(int), typeof(float), typeof(float), typeof(float) }),
            new Action<Action<int, int, float, float, float>, int, int, float, float, float>((_, _, _, _, _, _) => { }));
        var manager = new WaterfallManager();
        manager.FindWaterfalls(forced: true);
        manager.Draw(null);
        // Vanilla also asks for a few sprites of negative height (a short drop minus the liquid in the tile).
        drawn.RemoveAll(d => d.Item4.Height <= 0);
        return drawn;
    }

    private static List<(int Type, float X, float Y, Rectangle Source, bool Flip, float Alpha)> Ours()
    {
        var drawn = new List<(int, float, float, Rectangle, bool, float)>();
        var path = new Waterfall3D.Path();
        for (int x = 0; x < SyntheticWorld.Width; x++)
        for (int y = 0; y < SyntheticWorld.Height; y++)
        {
            if (!Waterfall3D.IsSource(x, y, out int type))
                continue;
            Waterfall3D.Walk(x, y, type, path);
            foreach (var s in path.Sprites)
                drawn.Add((s.Style, s.X, s.Y, s.Source, s.Flip, s.Alpha));
        }
        return drawn;
    }

    // Random ledges, slopes, half bricks, platforms, clouds, coloured bricks and liquids.
    private static void Rubble(int seed)
    {
        var random = new Random(seed);
        for (int x = Left; x <= Right; x++)
        for (int y = Top; y <= Bottom; y++)
        {
            Erase(x, y);
            int roll = random.Next(100);
            if (roll < 30)
            {
                ushort type = roll switch { 0 => TileID.Platforms, 1 => TileID.Cloud, 2 => TileID.RainbowBrick, 3 => 264, _ => TileID.Stone };
                SyntheticWorld.Set(x, y, type);
                Tile t = Main.tile[x, y];
                int shape = random.Next(12);
                if (shape < 3) t.IsHalfBlock = true;
                else if (shape < 7) t.Slope = (SlopeType)(shape - 2);
                if (random.Next(20) == 0) t.IsActuated = true;
            }
            else if (roll < 48)
                Water(x, y, (byte)(random.Next(3) == 0 ? random.Next(1, 255) : 255),
                    seed % 4 == 1 ? LiquidID.Lava : seed % 4 == 2 ? LiquidID.Honey : seed % 4 == 3 && x % 2 == 0 ? LiquidID.Shimmer : LiquidID.Water);
            if (random.Next(6) == 0)
            {
                Tile t = Main.tile[x, y];
                t.WallType = WallID.Stone;
            }
        }
    }

    private static void SameAsVanilla(string name)
    {
        var expected = Vanilla();
        var actual = Ours();
        Checks.Assert(expected.Count > 0, $"{name}: vanilla drew nothing, the layout proves nothing");
        for (int i = 0; i < Math.Max(expected.Count, actual.Count); i++)
            Checks.Assert(i < expected.Count && i < actual.Count && expected[i].Equals(actual[i]),
                $"{name}: draw {i} of {expected.Count}/{actual.Count} differs: vanilla "
                + $"{(i < expected.Count ? expected[i].ToString() : "none")}, mod {(i < actual.Count ? actual[i].ToString() : "none")}");
    }

    public static void Waterfalls()
    {
        Scene();
        Ledge();
        SameAsVanilla("ledge");
        // Falls have the colour of what falls: honey was teal, and the Crimson's blood lilac.
        Player viewer = Main.LocalPlayer;
        bool crimson = viewer.ZoneCrimson, beach = viewer.ZoneBeach, snow = viewer.ZoneSnow, jungle = viewer.ZoneJungle, corrupt = viewer.ZoneCorrupt;
        viewer.ZoneBeach = viewer.ZoneSnow = viewer.ZoneJungle = viewer.ZoneCorrupt = false;
        viewer.ZoneCrimson = true;
        foreach (var (style, what, green) in new[] { (14, "honey", 0.6f), (13, "blood", 0.2f) })
        {
            Vector3 tint = Waterfall3D.Stylize(Color.White, style, 1f).ToVector3(), sum = Vector3.Zero;
            foreach (Color pixel in Waterfall3D.BuildFlow(0, 32, style))
                sum += pixel.ToVector3() * tint;
            Checks.Assert(sum.Z < sum.X * 0.5f && sum.Y > sum.X * green && sum.Y < sum.X * (green + 0.25f), $"falling {what} has the colour {sum / sum.X}");
        }
        (viewer.ZoneCrimson, viewer.ZoneBeach, viewer.ZoneSnow, viewer.ZoneJungle, viewer.ZoneCorrupt) = (crimson, beach, snow, jungle, corrupt);
        for (int seed = 0; seed < 60; seed++)
        {
            Rubble(seed);
            SameAsVanilla($"rubble {seed}");
        }

        // In depth: a body of water over the three layers round the middle one, down to the floor.
        Scene();
        Ledge();
        ulong before = TileState();
        Sweep();
        int home = World3D.HomeZ;
        var falls = Falls();
        Checks.Assert(falls.Count > 0, "the ledge has no waterfall");
        float zMin = Corners(falls).Min(v => v.Z), zMax = Corners(falls).Max(v => v.Z);
        Checks.Assert(zMin < home - 0.5f && zMax > home + 1.5f && zMin >= home - 1 && zMax <= home + 2,
            $"the fall spans z {zMin}..{zMax}, not the layers round {home}");
        // Seen from the side as well as from the front.
        Checks.Assert(falls.Any(q => q.A.X == q.B.X && q.A.Z != q.B.Z), "no face looks sideways");
        float width = Corners(falls).Where(v => v.Y < -Shelf - 3 && v.Y > -Floor + 3).Max(v => v.X)
            - Corners(falls).Where(v => v.Y < -Shelf - 3 && v.Y > -Floor + 3).Min(v => v.X);
        Checks.Assert(width > 0.55f && width < 0.7f, $"the falling stream is {width} tiles wide, vanilla's is 10 px");
        foreach (int z in new[] { home - 1, home, home + 1 })
        {
            float lowest = Lowest(falls, z);
            // down to the floor, where the runoff is a half tile deep
            Checks.Assert(lowest >= -Floor - 0.01f && lowest <= -Floor + 0.51f, $"layer {z - home} ends at {lowest}, the floor is {-Floor}");
        }
        Checks.Assert(Math.Abs(Corners(falls).Min(v => v.Y) + Floor) < 0.01f, "the water sinks into the floor or stops short of it");
        Checks.Assert(TileState() == before, "drawing the waterfall changed tiles or liquid");

        // A settled world costs one strip's hash a frame: nothing rebuilt, nothing allocated.
        Frames(10);
        int rebuilt = 0;
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 40; i++)
        {
            Waterfall3D.Update(Lip, 50, false);
            rebuilt += Waterfall3D.Rebuilt;
        }
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Checks.Assert(rebuilt == 0, $"{rebuilt} strips rebuilt with nothing changed");
        Checks.Assert(allocated == 0, $"{allocated} bytes allocated in 40 settled frames");

        // Into a pool it stops at the surface.
        for (int x = Lip - 3; x <= Lip + 5; x++)
        for (int y = 60; y < Floor; y++)
            Water(x, y);
        Sweep();
        falls = Falls();
        foreach (int z in new[] { home - 1, home, home + 1 })
            Checks.Assert(Math.Abs(Lowest(falls, z) + 60) < 0.01f, $"layer {z - home} ends at {Lowest(falls, z)}, the pool's surface is -60");
        for (int x = Lip - 3; x <= Lip + 5; x++)
        for (int y = 60; y < Floor; y++)
            Water(x, y, 0);

        // A block built under the lip stops it at once, on the layer it was built on.
        Sweep();
        Checks.Assert(World3D.PlaceBlock(Lip + 1, 55, home + 1, TileID.Stone), "could not place a block off the middle");
        Frames(1);
        falls = Falls();
        Checks.Assert(Math.Abs(Lowest(falls, home + 1) + 55) < 0.01f, $"the block on the near layer: it ends at {Lowest(falls, home + 1)}");
        Checks.Assert(Lowest(falls, home - 1) <= -Floor + 0.51f, $"the block on the near layer cut the far one: it ends at {Lowest(falls, home - 1)}");
        // On the middle layer the path turns at the block, as vanilla's does; the layers beside it, with
        // no ground there, fall past.
        SyntheticWorld.Set(Lip + 1, 50, TileID.Stone);
        World3D.NotifyExternalTileEdit(Lip + 1, 50);
        Frames(1);
        falls = Falls(Lip + 0.7f, Lip + 1.3f); // the column that was falling there
        float Column(int layer) => Lowest(falls, layer);
        float held = Lowest(falls.Where(q => q.C.Y > -Floor + 2).ToList(), home); // the runoff on the floor aside
        Checks.Assert(held >= -50.01f, $"the block on the middle layer did not stop the stream: {held}");
        Checks.Assert(Column(home - 1) <= -Floor + 0.51f, $"the layer beside it ends at {Column(home - 1)}");
        // Changes nobody reports (the tank drains) are found by the sweep.
        for (int x = Lip - 4; x < Lip; x++) Water(x, Shelf, 0);
        Sweep();
        Checks.Assert(Falls().Count == 0, $"{Falls().Count} faces left after the tank drained");

        // No lip on a layer, no water on it.
        Scene();
        Ledge();
        Sweep();
        World3D.MineBlock(Lip, Shelf, home - 1);
        Frames(1);
        Checks.Assert(!Corners(Falls()).Any(v => v.Z < home - 0.01f), "water poured from a lip that was mined away");

        // The faces that run through depth (sides and tops) lie inside their layer.
        static float Lowest(List<Waterfall3D.Quad> quads, int z)
            => Corners(quads.Where(q => (q.A.Z != q.B.Z || q.A.Z != q.D.Z)
                && (int)MathF.Floor((q.A.Z + q.B.Z + q.C.Z + q.D.Z) / 4f) == z)).Min(v => v.Y);
    }

    private static ulong TileState()
    {
        ulong hash = 0;
        for (int x = Left; x <= Right; x++)
        for (int y = Top; y <= Bottom; y++)
        {
            Tile t = Main.tile[x, y];
            hash = unchecked(hash * 1099511628211UL + (ulong)t.LiquidAmount + (t.HasTile ? 1000UL + t.TileType : 0));
        }
        return hash;
    }

    // ---- rain and snow under their clouds ----

    // A rain cloud wide enough to become a round island, and a small snow cloud.
    private const int CloudY = 40, RainX0 = 120, RainX1 = 150, SnowX0 = 170, SnowX1 = 176;

    private static void Clouds()
    {
        for (int x = RainX0; x <= RainX1; x++)
        {
            SyntheticWorld.Set(x, CloudY - 1, TileID.Cloud);
            SyntheticWorld.Set(x, CloudY, x % 10 < 8 ? TileID.RainCloud : TileID.Cloud);
        }
        for (int x = SnowX0; x <= SnowX1; x++)
            SyntheticWorld.Set(x, CloudY, TileID.SnowCloud);
    }

    private static IEnumerable<Waterfall3D.Quad> Curtains(int material)
        => Waterfall3D.Quads.Where(q => q.Material == material);

    // The (x, y, z) cloud voxels that rain, by looking at every voxel.
    private static HashSet<(int X, int Y, int Z)> Raining(ushort cloud, int x0, int x1)
    {
        var voxels = new HashSet<(int, int, int)>();
        for (int x = x0; x <= x1; x++)
        for (int y = Top; y <= Bottom - 1; y++)
        for (int z = 0; z < World3D.Depth; z++)
            if (World3D.TryGetTileType(x, y, z, out ushort type) && type == cloud && !World3D.IsSolid(x, y + 1, z)
                && (x % Waterfall3D.SliceSpacing == 1 || (z - World3D.HomeZ) % Waterfall3D.SliceSpacing == 0))
                voxels.Add((x, y, z));
        return voxels;
    }

    // The same voxels, read back from the curtains.
    private static Dictionary<(int X, int Y, int Z), (float End, float EndAlpha)> Columns(int material)
    {
        var columns = new Dictionary<(int, int, int), (float End, float EndAlpha)>();
        foreach (var q in Curtains(material))
        {
            var key = ((int)MathF.Floor(q.A.X), q.Ly, (int)MathF.Floor(q.A.Z));
            if (!columns.TryGetValue(key, out var known) || q.C.Y < known.End)
                columns[key] = (q.C.Y, q.BottomAlpha);
        }
        return columns;
    }

    public static void RainCurtain()
    {
        Scene();
        Clouds();
        World3D.Reset();
        ulong before = TileState();
        Sweep();

        foreach (var (cloud, material, x0, x1, length) in new[]
            { (TileID.RainCloud, Waterfall3D.Rain, RainX0, RainX1, 25), (TileID.SnowCloud, Waterfall3D.Snow, SnowX0, SnowX1, 50) })
        {
            string name = material == Waterfall3D.Rain ? "rain" : "snow";
            var expected = Raining(cloud, x0 - 20, x1 + 20);
            var columns = Columns(material);
            Checks.Assert(expected.Count > 0 && expected.Any(v => v.Z != World3D.HomeZ), $"{name}: the cloud has no depth to test");
            var missing = expected.Where(v => !columns.ContainsKey(v)).ToList();
            var extra = columns.Keys.Where(v => !expected.Contains(v)).ToList();
            Checks.Assert(missing.Count == 0 && extra.Count == 0,
                $"{name}: {missing.Count} of {expected.Count} cloud voxels have no curtain ({string.Join(" ", missing.Take(4))}), {extra.Count} curtains hang from nothing ({string.Join(" ", extra.Take(4))})");
            // vanilla's length, faded out over the last eight tiles.
            var longest = columns.MinBy(c => c.Value.End + c.Key.Y + 1);
            Checks.Assert(Math.Abs(longest.Value.End + longest.Key.Y + 1 + length) < 0.01f && longest.Value.EndAlpha == 0f,
                $"{name}: from row {longest.Key.Y} it ends at {longest.Value.End} with alpha {longest.Value.EndAlpha}");
        }
        Checks.Assert(TileState() == before, "the rain changed tiles or liquid");

        // Stops on a block and at a liquid's surface, and follows edits.
        int zHome = World3D.HomeZ, column = RainX0 + 4; // 124: on an x slice and on the middle layer
        float End() => Columns(Waterfall3D.Rain)[(column, CloudY, zHome)].End;
        SyntheticWorld.Set(column, 50, TileID.Stone);
        World3D.NotifyExternalTileEdit(column, 50);
        Frames(1);
        Checks.Assert(Math.Abs(End() + 50) < 0.01f, $"with a block in row 50 the rain ends at {End()}");
        SyntheticWorld.Clear(column, 50);
        World3D.NotifyExternalTileEdit(column, 50);
        Frames(1);
        Checks.Assert(Math.Abs(End() + CloudY + 26) < 0.01f, $"after mining the block it ends at {End()}");
        Water(column, 55, 128); // nobody reports liquid: the sweep has to see it
        Sweep();
        Checks.Assert(Math.Abs(End() - (-56 + 128 / 255f)) < 0.01f, $"with water in row 55 the rain ends at {End()}");
        for (int x = RainX0; x <= RainX1; x++)
        {
            SyntheticWorld.Clear(x, CloudY);
            World3D.NotifyExternalTileEdit(x, CloudY);
        }
        Frames(1);
        Checks.Assert(!Columns(Waterfall3D.Rain).Keys.Any(k => k.Z == zHome), "rain still falls on the middle layer from a mined cloud");

        // Vanilla's own frames: front over back, both see-through.
        var front = (Enumerable.Repeat(new Color(0, 0, 255, 255), 144 * 16).ToArray(), 144);
        var back = (Enumerable.Repeat(new Color(255, 0, 0, 255), 142 * 16).ToArray(), 142);
        Color texel = Waterfall3D.BuildRainFrame(front, back, 0)[0];
        Checks.Assert(Math.Abs(texel.B - 153) <= 1 && Math.Abs(texel.R - 31) <= 1 && Math.Abs(texel.A - 184) <= 1,
            $"rain composite {texel}: not vanilla's 0.6 over 0.3");
    }

    // ---- cost ----

    public static void Bench()
    {
        static (double Median, double Worst, double Mean) Time(int frames)
        {
            var times = new double[frames];
            var clock = new Stopwatch();
            for (int i = 0; i < frames; i++)
            {
                Tick();
                clock.Restart();
                Waterfall3D.Update(Lip, 50, false);
                times[i] = clock.Elapsed.TotalMilliseconds;
            }
            Array.Sort(times);
            return (times[frames / 2], times[frames - 1], times.Average());
        }
        foreach (bool busy in new[] { false, true })
        {
            Scene();
            if (busy)
            {
                Ledge();
                Clouds();
                for (int i = 0; i < 3; i++)
                {
                    int x = 105 + 25 * i;
                    for (int dx = 1; dx <= 4; dx++) { SyntheticWorld.Set(x - dx, 61, TileID.Stone); Water(x - dx, 60); }
                    SyntheticWorld.Set(x - 5, 60, TileID.Stone);
                    Half(x, 60);
                }
                World3D.Reset();
            }
            var clock = Stopwatch.StartNew();
            Waterfall3D.Update(Lip, 50, false);
            double first = clock.Elapsed.TotalMilliseconds;
            Time(100);
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            var settled = Time(600);
            allocated = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 600; i++) // without the clock: setting it boxes
                Waterfall3D.Update(Lip, 50, false);
            allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
            clock.Restart();
            World3D.NotifyExternalTileEdit(Lip, Floor);
            Waterfall3D.Update(Lip, 50, false);
            double edit = clock.Elapsed.TotalMilliseconds;
            int quads = Waterfall3D.Quads.Count();
            Console.WriteLine($"  {(busy ? "2 clouds, 4 waterfalls" : "nothing to draw")}: {quads} quads, first build {first:F2} ms, "
                + $"frame median {settled.Median:F3} mean {settled.Mean:F3} worst {settled.Worst:F3} ms, "
                + $"edit {edit:F2} ms, {allocated / 600} B/frame");
        }
    }
}
