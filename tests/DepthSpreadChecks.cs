using System;
using System.Collections.Generic;
using System.Reflection;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader.IO;
using Terraria.Utilities;

namespace Terrarium3D.Tests;

// Corruption, Crimson and Hallow through the depth, driven by vanilla's own
// GERunner, random spread, grass spread and Convert.
public static class DepthSpreadChecks
{
    private const int W = SyntheticWorld.Width, H = SyntheticWorld.Height;
    private const int Ticks = 1800; // one layer of the front
    private static readonly TerrariumSystem System_ = new();
    private static int _depth, _home;

    private static bool hooked;
    private static readonly List<Hook> Hooks = new();

    // What tModLoader's loader does in a running game; framing needs one.
    private static void HookVanilla()
    {
        if (!hooked)
        {
            hooked = true;
            new Spread3DSystem().Load();
        }
        const BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        var mods = typeof(Main).Assembly;
        var tile = new Spread3DTile();
        var wall = new Spread3DWall();
        Type tiles = mods.GetType("Terraria.ModLoader.TileLoader"), walls = mods.GetType("Terraria.ModLoader.WallLoader");
        Hooks.Add(new Hook(tiles.GetMethod("OnTileConverted", any),
            new Action<Action<int, int, int, int, int>, int, int, int, int, int>(
                (_, i, j, from, to, type) => tile.OnTileConverted(i, j, from, to, type))));
        Hooks.Add(new Hook(walls.GetMethod("OnWallConverted", any),
            new Action<Action<int, int, int, int, int>, int, int, int, int, int>(
                (_, i, j, from, to, type) => wall.OnWallConverted(i, j, from, to, type))));
        foreach (var loader in new[] { tiles, walls })
            Hooks.Add(new Hook(loader.GetMethod("Convert", any),
                new Func<Func<int, int, int, bool>, int, int, int, bool>((_, _, _, _) => true)));
        foreach (string name in new[] { "SquareTileFrame", "SquareWallFrame" })
            Hooks.Add(new Hook(typeof(WorldGen).GetMethod(name, any),
                new Action<Action<int, int, bool>, int, int, bool>((_, _, _, _) => { })));
    }

    public static void Run()
    {
        Headless.Init();
        try
        {
            HookVanilla();
            Table();
            Stripes();
            RandomSpread();
            GrassSpread();
            OldSave();
        }
        finally
        {
            Main.hardMode = false;
            WorldGen.crimson = false;
            foreach (var hook in Hooks)
                hook.Dispose();
            Hooks.Clear();
            World3D.Reset();
        }
    }

    private static void Build()
    {
        SyntheticWorld.Build();
        // An evil vein the world already had, to spread from.
        SyntheticWorld.Set(60, 260, TileID.Ebonstone);
        World3D.Reset();
        _depth = World3D.Depth;
        _home = World3D.HomeZ;
        WorldGen._genRand = new UnifiedRandom(7);
        Main.rand = new UnifiedRandom(7);
        WorldGen.AllowedToSpreadInfections = true;
        Main.hardMode = true;
        Tick(1); // the world is remembered from here on
    }

    private static void Tick(int count)
    {
        for (int i = 0; i < count; i++)
            System_.PreUpdateEntities();
    }

    private static ushort[] Fill()
    {
        var cells = new ushort[W * H * _depth];
        World3D.FillVoxels(0, 0, W, H, cells);
        return cells;
    }

    private static int At(int x, int y, int z) => (y * W + x) * _depth + z;

    private static ushort[,] Live()
    {
        var live = new ushort[W, H];
        for (int x = 0; x < W; x++)
            for (int y = 0; y < H; y++)
                live[x, y] = Main.tile[x, y].HasTile ? (ushort)(Main.tile[x, y].TileType + 1) : (ushort)0;
        return live;
    }

    private static List<(int X, int Y)> Changed(ushort[,] before)
    {
        var now = Live();
        var cells = new List<(int, int)>();
        for (int x = 0; x < W; x++)
            for (int y = 0; y < H; y++)
                if (now[x, y] != before[x, y])
                    cells.Add((x, y));
        return cells;
    }

    private static bool Pure(int voxel) => voxel - 1 is TileID.Stone or TileID.Grass;
    private static bool Evil(int voxel) => voxel - 1 is TileID.Ebonstone or TileID.CorruptGrass
        or TileID.Crimstone or TileID.CrimsonGrass;
    private static bool Holy(int voxel) => voxel - 1 is TileID.Pearlstone or TileID.HallowedGrass;

    private static void SameShape(ushort[] before, ushort[] after, string when)
    {
        for (int i = 0; i < before.Length; i++)
            Checks.Assert((before[i] == 0) == (after[i] == 0),
                $"{when}: the terrain moved at {i / _depth % W},{i / _depth / W},{i % _depth}: {before[i]} -> {after[i]}");
    }

    // ---- Hardmode ----

    // The depth's materials are the ones vanilla gives the middle layer.
    private static void Table()
    {
        Build();
        var wrong = new List<string>();
        int converted = 0;
        foreach (int conversion in new[] { BiomeConversionID.Purity, BiomeConversionID.Corruption,
            BiomeConversionID.Hallow, BiomeConversionID.GlowingMushroom, BiomeConversionID.Crimson,
            BiomeConversionID.Sand, BiomeConversionID.Snow, BiomeConversionID.Dirt })
            for (ushort type = 0; type < TileID.Count; type++)
            {
                if (!Main.tileSolid[type] || Main.tileSolidTop[type] || TileID.Sets.Conversion.Thorn[type])
                    continue;
                // Buried, so no exposed or unsupported special case applies.
                SyntheticWorld.Fill(98, 248, 102, 252, TileID.WoodBlock);
                SyntheticWorld.Set(100, 250, type);
                WorldGen.Convert(100, 250, conversion, 0, true, false);
                ushort vanilla = Main.tile[100, 250].TileType, ours = Spread3D.Convert(type, conversion);
                if (vanilla != type) converted++;
                if (vanilla != ours)
                    wrong.Add($"{TileID.Search.GetName(type)} by {conversion}: {vanilla} not {ours}");
            }
        Checks.Assert(converted > 100 && wrong.Count == 0,
            $"{wrong.Count} of {converted} differ from vanilla: " + string.Join("; ", wrong.GetRange(0, Math.Min(12, wrong.Count))));
    }

    private static void Land()
    {
        WorldGen.GERunner(200, 0, 3, 5, good: false);
        WorldGen.GERunner(330, 0, -3, 5);
    }

    private static void Stripes()
    {
        // Where the evil stripe crosses the shaft's rows, found by a dry run.
        Build();
        var dry = Live();
        WorldGen.GERunner(200, 0, 3, 5, good: false);
        var across = Changed(dry).FindAll(c => c.Y == 202);
        int shaft = across[across.Count / 2].X;
        Build();
        // Before Hardmode: a shaft mined on the middle layer where the stripe
        // will pass, a block of the player's own in the depth there, and evil
        // blocks the player put into clean ground.
        for (int y = 190; y < 215; y++)
            SyntheticWorld.Clear(shaft, y);
        var placed = (X: shaft - 3, Y: 200, Z: _home + 10);
        World3D.MineBlock(placed.X, placed.Y, placed.Z);
        Checks.Assert(World3D.PlaceBlock(placed.X, placed.Y, placed.Z, TileID.Stone), "could not place in depth");
        ushort[] clean = Fill();
        SyntheticWorld.Set(60, 200, TileID.Ebonstone); // where stone was
        SyntheticWorld.Set(60, 115, TileID.Ebonstone); // where dirt was
        Tick(5);
        ushort[] mine = Fill();
        for (int i = 0; i < clean.Length; i++)
            Checks.Assert(clean[i] == mine[i] || i % _depth == _home, "a placed evil block leaked into the depth");

        var before = Live();
        WorldGen._genRand = new UnifiedRandom(7);
        Land();
        Tick(600);
        ushort[] after = Fill();
        var changed = Changed(before);
        Checks.Assert(changed.Count > 500, $"the stripes converted only {changed.Count} tiles");
        SameShape(clean, after, "stripes");

        var live = Live();
        var near = new HashSet<(int, int)>();
        int far = 0, holy = 0;
        foreach (var (x, y) in changed)
        {
            for (int dx = -14; dx <= 14; dx++)
                for (int dy = -14; dy <= 14; dy++)
                    near.Add((x + dx, y + dy));
            bool evil = Evil(live[x, y]);
            if (!evil && !Holy(live[x, y]))
                continue;
            for (int z = 0; z < _depth; z++)
            {
                if (z == _home || (x, y, z) == placed || !Pure(clean[At(x, y, z)]))
                    continue;
                ushort got = after[At(x, y, z)];
                // Where the two stripes cross, the later one wins.
                Checks.Assert(Evil(got) || Holy(got), $"clean rock left in the stripe at {x},{y},{z}: {got - 1}");
                if (Math.Abs(z - _home) >= 30)
                {
                    far++;
                    if (Holy(got)) holy++;
                }
            }
        }
        Checks.Assert(far > 1000 && holy > 100, $"the stripes did not go through the depth ({far}, {holy} hallowed)");
        for (int i = 0; i < clean.Length; i++)
        {
            int x = i / _depth % W, y = i / _depth / W;
            if (!near.Contains((x, y)) && i % _depth != _home)
                Checks.Assert(clean[i] == after[i], $"converted far from the stripes at {x},{y},{i % _depth}");
        }
        Checks.Assert(after[At(placed.X, placed.Y, placed.Z)] == TileID.Stone + 1, "the player's block was converted");

        // The mined shaft leaves no clean strip behind it.
        int column = 0;
        for (int y = 190; y < 215; y++)
            for (int z = 0; z < _depth; z++)
                if (z != _home && Pure(clean[At(shaft, y, z)]))
                {
                    Checks.Assert(!Pure(after[At(shaft, y, z)]), $"clean strip behind the mined shaft at {y},{z}");
                    column++;
                }
        Checks.Assert(column > 100, "the shaft is not in rock");

        // One voxel at a time says the same, so mining one drops the converted block.
        int checkedVoxels = 0;
        foreach (var (x, y) in changed)
            for (int z = 0; z < _depth && checkedVoxels < 3000; z += 7, checkedVoxels++)
                if (z != _home && World3D.TryGetTileType(x, y, z, out ushort type))
                    Checks.Assert(after[At(x, y, z)] == type + 1, $"single query disagrees at {x},{y},{z}");
        // Mining the middle changes no other layer.
        var (mx, my) = changed[changed.Count / 2];
        World3D.MineBlock(mx, my, _home);
        SyntheticWorld.Clear(mx + 1, my);
        Tick(5);
        ushort[] mined = Fill();
        for (int i = 0; i < mined.Length; i++)
            Checks.Assert(after[i] == mined[i] || i % _depth == _home, "mining the middle changed the depth");

        // Purifying the middle cleans the depth, at once.
        var (px, py) = changed[changed.Count / 3];
        for (int x = px - 6; x <= px + 6; x++)
            for (int y = py - 6; y <= py + 6; y++)
                WorldGen.Convert(x, y, BiomeConversionID.Purity, 0, true, true);
        Tick(5);
        ushort[] purified = Fill();
        SameShape(mined, purified, "purification");
        int cleaned = 0;
        for (int x = px - 4; x <= px + 4; x++)
            for (int y = py - 4; y <= py + 4; y++)
                for (int z = 0; z < _depth; z++)
                {
                    int i = At(x, y, z);
                    if (z == _home || !Pure(clean[i]))
                        continue;
                    Checks.Assert(Pure(purified[i]), $"not purified at {x},{y},{z}: {purified[i] - 1}");
                    if (!Pure(mined[i])) cleaned++;
                }
        Checks.Assert(cleaned > 100, $"purification reached only {cleaned} voxels");

        Reload(purified);
    }

    private static TagCompound Reload(ushort[] expected)
    {
        var tag = new TagCompound();
        System_.SaveWorldData(tag);
        World3D.Reset();
        System_.LoadWorldData(tag);
        Tick(1);
        ushort[] loaded = Fill();
        for (int i = 0; i < loaded.Length; i++)
            Checks.Assert(expected[i] == loaded[i],
                $"reload changed {i / _depth % W},{i / _depth / W},{i % _depth}: {expected[i]} -> {loaded[i]}");
        return tag;
    }

    // ---- spread afterwards ----

    private static void RandomSpread()
    {
        Build();
        ushort[] clean = Fill();
        var before = Live();
        for (int i = 0; i < 4000 && Changed(before).Count < 40; i++)
            WorldGen.SpreadInfectionToNearbyTile(60, 260, BiomeConversionID.Corruption, 6);
        var columns = Changed(before);
        Checks.Assert(columns.Count >= 20, $"vanilla spread converted only {columns.Count} tiles");
        Tick(30);
        ushort[] start = Fill();
        for (int i = 0; i < clean.Length; i++)
            Checks.Assert(clean[i] == start[i] || i % _depth == _home,
                "the column flipped the instant the middle converted");

        int version = World3D.Version;
        Tick(20 * Ticks);
        ushort[] growing = Fill();
        SameShape(clean, growing, "spread");
        var regions = new List<World3D.EditRegion>();
        Checks.Assert(World3D.TryGetEditsSince(version, regions) && regions.Count > 0, "nothing told to remesh");
        var fronts = new HashSet<int>();
        int reached = 0;
        foreach (var (x, y) in columns)
        {
            Checks.Assert(regions.Exists(r => x >= r.MinTx && x <= r.MaxTx && y >= r.MinTy && y <= r.MaxTy),
                $"no remesh for {x},{y}");
            for (int side = -1; side <= 1; side += 2)
            {
                int front = 0;
                for (int d = 1; d < _home; d++)
                {
                    int i = At(x, y, _home + side * d);
                    if (Pure(clean[i]) && Evil(growing[i]))
                    {
                        front = d;
                        reached++;
                    }
                }
                Checks.Assert(front <= 21, $"spread ran ahead at {x},{y}: {front} layers");
                if (front > 0)
                    fronts.Add(front);
            }
        }
        Checks.Assert(reached > 100, $"spread did not grow outwards ({reached} voxels)");
        Checks.Assert(fronts.Count >= 4, $"the front is a flat wall ({fronts.Count} depths)");

        // Half way through a save and a load.
        Reload(growing);
        Tick(60 * Ticks);
        ushort[] full = Fill();
        SameShape(clean, full, "full spread");
        foreach (var (x, y) in columns)
            for (int z = 0; z < _depth; z++)
                if (z != _home && Pure(clean[At(x, y, z)]))
                    Checks.Assert(Evil(full[At(x, y, z)]), $"spread never arrived at {x},{y},{z}");
    }

    // Grass spread reports through no loader hook. Its plants stand on their own
    // kind of ground while the front travels.
    private static void GrassSpread()
    {
        Build();
        const int x = 60;
        int g = SyntheticWorld.GroundY(x);
        SyntheticWorld.Clear(x, g - 1);
        ushort[] clean = Fill();
        WorldGen.SpreadGrass(x, g, TileID.Grass, TileID.CorruptGrass, repeat: false);
        Checks.Assert(Main.tile[x, g].TileType == TileID.CorruptGrass, "grass did not spread");
        SyntheticWorld.Set(x, g - 1, TileID.CorruptPlants); // as framing turns the plant
        Tick(8 * Ticks);
        int z = (int)World3D.GetPropZ(x, g - 1, TileID.CorruptPlants);
        Checks.Assert(World3D.TryGetTileType(x, g, z, out ushort ground) && ground == TileID.CorruptGrass,
            $"a corrupt plant stands on clean ground at layer {z}");
        Tick(70 * Ticks);
        ushort[] full = Fill();
        int turned = 0;
        for (int l = 0; l < _depth; l++)
            if (l != _home && clean[At(x, g, l)] == TileID.Grass + 1)
            {
                Checks.Assert(full[At(x, g, l)] == TileID.CorruptGrass + 1, $"grass not corrupt at layer {l}");
                turned++;
            }
        Checks.Assert(turned > 20, $"only {turned} grass voxels on the column");
    }

    // A world saved in Hardmode before the depth followed.
    private static void OldSave()
    {
        Build();
        ushort[] clean = Fill();
        WorldGen.crimson = true;
        WorldGen.GERunner(200, 0, 3, 5, good: false);
        Tick(600);
        ushort[] expected = Fill();
        var tag = new TagCompound();
        System_.SaveWorldData(tag);
        tag.Remove("spread");
        World3D.Reset();
        System_.LoadWorldData(tag);
        ushort[] loaded = Fill();
        SameShape(clean, loaded, "old save");
        int missing = 0, turned = 0;
        for (int i = 0; i < loaded.Length; i++)
        {
            if (i % _depth == _home || !Evil(expected[i]) || !Pure(clean[i]))
                continue;
            turned++;
            if (!Evil(loaded[i])) missing++;
        }
        Checks.Assert(turned > 1000 && missing == 0, $"old save: {missing} of {turned} voxels stayed clean");
    }
}
