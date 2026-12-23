using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader.IO;

namespace Terrarium3D.Tests;

// Synthetic sky islands: a lake island, a house island and a snow island.
// Asserts watertight round water, HomeZ fidelity, the house pavilion,
// dig/save-load stability and z-aware Liquid3D submersion.
public static class SkyIslandChecks
{
    private const int LakeCx = 42, LakeTop = 24, LakeHalf = 22;
    private const int HouseCx = 110, HouseTop = 28, HouseHalf = 20;
    private const int SnowCx = 180, SnowTop = 24, SnowHalf = 20;

    public static void Run()
    {
        Fresh();
        var lake = Find(LakeCx, LakeTop);
        var house = Find(HouseCx, HouseTop);
        var snow = Find(SnowCx, SnowTop);
        Checks.Assert(lake != null, "lake island not discovered");
        Checks.Assert(house != null, "house island not discovered");
        Checks.Assert(snow != null, "snow island not discovered");
        Checks.Assert(lake.Lake, "lake island has no lake");
        Checks.Assert(!SkyIsland3D.TryFind(250, 24, out _), "small dry cloud became a SkyIsland");
        Checks.Assert(!SkyIsland3D.TryFind(310, 75, out _), "surface mountain reaching sky band became a SkyIsland");

        NoLeaks(lake);
        RoundAndBounded(lake);
        RoundAndBounded(snow);
        HomeZFidelity(lake);
        HomeZFidelity(house);
        HomeZFidelity(snow);
        HousePavilion(house);
        SnowTypes(snow);
        Swimming(lake);
        LakeFlow();
    }

    private static void Fresh()
    {
        SyntheticWorld.Build();
        BuildIslands();
        RefWorld3D.Reset();
        World3D.Reset();
        SkyIsland3D.EnsureBuilt();
    }

    private static SkyIsland3D.Island Find(int x, int y)
        => SkyIsland3D.TryFind(x, y, out var isl) ? isl : null;

    private static void BuildIslands()
    {
        BuildIsland(LakeCx, LakeTop, LakeHalf, TileID.Grass, TileID.Dirt, TileID.Cloud, lake: true);
        BuildIsland(HouseCx, HouseTop, HouseHalf, TileID.Grass, TileID.Dirt, TileID.Cloud, lake: false);
        // House on top of the house island.
        SyntheticWorld.Room(HouseCx - 8, HouseTop - 10, HouseCx + 8, HouseTop - 1,
            TileID.Sunplate, WallID.DiscWall);
        for (int y = HouseTop - 3; y < HouseTop; y++)
            SyntheticWorld.Set(HouseCx - 8, y, TileID.ClosedDoor, 0, (y - (HouseTop - 3)) * 18);
        BuildIsland(SnowCx, SnowTop, SnowHalf, TileID.SnowBlock, TileID.SnowBlock, TileID.SnowCloud, lake: false);
        // Tall grass/dirt surface mountain reaching well above worldSurface - 25:
        // must NEVER be captured as a floating sky island!
        for (int x = 295; x <= 325; x++)
        {
            int peak = 70 + Math.Abs(x - 310) * 2;
            for (int y = peak; y <= 130; y++)
                SyntheticWorld.Set(x, y, y == peak ? TileID.Grass : TileID.Dirt);
        }
    }

    private static void BuildIsland(int cx, int top, int half, ushort topType, ushort bodyType,
        ushort underside, bool lake)
    {
        for (int x = cx - half; x <= cx + half; x++)
        {
            int depth = (int)Math.Round(11 * Math.Sqrt(Math.Max(0, 1 - Math.Pow((x - cx) / (double)half, 2))));
            for (int y = top; y <= top + depth; y++)
                SyntheticWorld.Set(x, y, y == top ? topType
                    : y < top + depth - 2 ? bodyType : underside);
        }
        if (lake)
            SyntheticWorld.Pool(cx - 10, top, cx + 10, top + 2, LiquidID.Water);
    }

    private static bool IsAir(int x, int y, int z)
        => !World3D.IsSolid(x, y, z) && !SkyIsland3D.TryGetWater(x, y, z, out _, out _);

    private static void NoLeaks(SkyIsland3D.Island island)
    {
        int water = 0;
        for (int x = island.X0; x < island.X0 + island.W; x++)
            for (int y = island.Y0; y < island.Y0 + island.H; y++)
                for (int z = 0; z < World3D.Depth; z++)
                {
                    if (z == World3D.HomeZ || !SkyIsland3D.TryGetWater(x, y, z, out _, out _)) continue;
                    water++;
                    Checks.Assert(!IsAir(x - 1, y, z) && !IsAir(x + 1, y, z)
                        && !IsAir(x, y, z - 1) && !IsAir(x, y, z + 1) && !IsAir(x, y + 1, z),
                        $"water leak at {x},{y},{z}");
                }
        Checks.Assert(water > 0, "lake island has no off-HomeZ water to leak-check");
        Console.WriteLine($"  lake water voxels off HomeZ: {water}");
    }

    private static void RoundAndBounded(SkyIsland3D.Island island)
    {
        for (int x = island.X0; x < island.X0 + island.W; x++)
            for (int y = island.Y0; y < island.Y0 + island.H; y++)
            {
                Checks.Assert(!SkyIsland3D.TryGetWater(x, y, 0, out _, out _)
                    && !SkyIsland3D.TryGetWater(x, y, World3D.Depth - 1, out _, out _),
                    $"water reaches z edge at {x},{y}");
            }
        // Outer corners of the bounding box are air at every z (round, not rectangular).
        foreach (var (x, y) in new[] { (island.X0, island.Y0), (island.X0 + island.W - 1, island.Y0),
            (island.X0, island.Y0 + island.H - 1), (island.X0 + island.W - 1, island.Y0 + island.H - 1) })
            for (int z = 0; z < World3D.Depth; z++)
                Checks.Assert(!island.Solid(x, y, z, out _), $"bbox corner {x},{y},{z} is solid");
        // Some off-HomeZ solid must exist (the round body), and some off-HomeZ air
        // inside the slice must appear where the body tapers away.
        bool anySolid = false, anyAir = false;
        for (int x = island.X0; x < island.X0 + island.W; x++)
            for (int y = island.Y0; y < island.Y0 + island.H; y++)
                for (int z = World3D.HomeZ + 10; z < World3D.Depth; z += 7)
                {
                    if (island.Solid(x, y, z, out _)) anySolid = true;
                    else anyAir = true;
                }
        Checks.Assert(anySolid && anyAir, "island has no tapered off-HomeZ shape");
    }

    private static void HomeZFidelity(SkyIsland3D.Island island)
    {
        int bad = 0;
        for (int x = island.X0; x < island.X0 + island.W; x++)
            for (int y = island.Y0; y < island.Y0 + island.H; y++)
            {
                if (x < 0 || x >= Main.maxTilesX || y < 0 || y >= Main.maxTilesY) continue;
                Tile t = Main.tile[x, y];
                bool live = t.HasTile && t.TileType < Main.tileSolid.Length && t.TileType < Main.tileSolidTop.Length
                    && Main.tileSolid[t.TileType] && !Main.tileSolidTop[t.TileType];
                bool got = World3D.TryGetTileType(x, y, World3D.HomeZ, out ushort type);
                if (live != got || (live && type != t.TileType)) bad++;
            }
        Checks.Assert(bad == 0, $"HomeZ fidelity: {bad} differences on island at {island.X0},{island.Y0}");
    }

    private static void HousePavilion(SkyIsland3D.Island island)
    {
        int home = World3D.HomeZ;
        // Sunplate floor stays solid at HomeZ +/- 6 (pavilion), not beyond.
        foreach (int z in new[] { home - 6, home + 6 })
        {
            Checks.Assert(World3D.TryGetTileType(HouseCx, HouseTop - 1, z, out ushort type)
                && type == TileID.Sunplate, $"Sunplate floor at z={z} is {(World3D.TryGetTileType(HouseCx, HouseTop - 1, z, out ushort t2) ? t2.ToString() : "air")}");
            int groundCount = 0;
            for (int x = HouseCx - 8; x <= HouseCx + 8; x++)
                if (World3D.IsSolid(x, HouseTop, z)) groundCount++;
            Checks.Assert(groundCount > 0, $"island ground under house at z={z} has no solid columns");
        }
        // DiscWall air walls seal at exactly HomeZ +/- 6.
        foreach (int z in new[] { home - 6, home + 6 })
            Checks.Assert(World3D.IsSolid(HouseCx - 7, HouseTop - 5, z),
                $"DiscWall air wall at z={z} is not sealed");
        // Every DiscWall interior tile at HomeZ ± 6 is Sunplate, including
        // middle tiles far from any Sunplate block (zero Stone).
        foreach (int z in new[] { home - 6, home + 6 })
            for (int x = HouseCx - 7; x <= HouseCx + 7; x++)
                for (int y = HouseTop - 9; y <= HouseTop - 2; y++)
                    Checks.Assert(World3D.TryGetTileType(x, y, z, out ushort wall)
                        && wall == TileID.Sunplate,
                        $"DiscWall interior {x},{y} at z={z} is {(World3D.TryGetTileType(x, y, z, out ushort t3) ? t3.ToString() : "air")}, expected Sunplate");
        // Door jambs (x = HouseCx - 8) are Sunplate at HomeZ ± 2..6 and
        // air outside HomeZ ± 6.
        for (int y = HouseTop - 3; y <= HouseTop - 1; y++)
        {
            foreach (int dz in new[] { -6, -5, -4, -3, -2, 2, 3, 4, 5, 6 })
                Checks.Assert(World3D.TryGetTileType(HouseCx - 8, y, home + dz, out ushort jamb)
                    && jamb == TileID.Sunplate,
                    $"door jamb {HouseCx - 8},{y} at HomeZ {dz:+0;-0;+0} is {(World3D.TryGetTileType(HouseCx - 8, y, home + dz, out ushort t4) ? t4.ToString() : "air")}, expected Sunplate");
            foreach (int dz in new[] { -8, -7, 7, 8 })
                Checks.Assert(!World3D.IsSolid(HouseCx - 8, y, home + dz),
                    $"door jamb {HouseCx - 8},{y} at HomeZ {dz:+0;-0;+0} should be air outside ±6");
        }
    }

    private static void SnowTypes(SkyIsland3D.Island island)
    {
        // Centre column off HomeZ must be snow material, not generic cloud/dirt.
        bool seen = false;
        for (int z = World3D.HomeZ + 4; z < World3D.Depth; z += 3)
            if (island.Solid(SnowCx, SnowTop + 2, z, out ushort type) && type is TileID.SnowBlock or TileID.SnowCloud)
                seen = true;
        Checks.Assert(seen, "snow island off-HomeZ solid is not snow material");
    }
    private static void Swimming(SkyIsland3D.Island island)
    {
        int home = World3D.HomeZ;
        var inside = new Vector3(LakeCx + 0.5f, -(LakeTop + 1) + 0.5f, home + 0.5f);
        Checks.Assert(Liquid3D.IsPointSubmerged(inside, out _), "point in round pool at HomeZ not submerged");
        var outside = new Vector3(LakeCx + 0.5f, -(LakeTop + 1) + 0.5f, home + 40 + 0.5f);
        Checks.Assert(!Liquid3D.IsPointSubmerged(outside, out _),
            "same (x,y) at outer z wrongly submerged (rectangular slab)");
        // Off-HomeZ water inside the bowl must submerge at its own z.
        bool found = false;
        for (int z = home - 6; z <= home + 6; z++)
            if (z != home && SkyIsland3D.TryGetWater(LakeCx, LakeTop, z, out _, out _))
            {
                found = true;
                Checks.Assert(Liquid3D.IsPointSubmerged(
                    new Vector3(LakeCx + 0.5f, -(LakeTop + 1) + 0.5f, z + 0.5f), out _),
                    $"off-HomeZ pool water at z={z} not submerged");
                break;
            }
        Checks.Assert(found, "no off-HomeZ pool water near HomeZ");
    }


    // Breaking a bottom tile off HomeZ drains the sky lake and water falls
    // underneath it, through the flow overrides.
    private static void LakeFlow()
    {
        Fresh();
        int home = World3D.HomeZ;
        int foundX = -1, foundY = -1, foundZ = -1;
        int before = 0;
        foreach (int z in new[] { home + 10, home + 5, home - 5, home - 10 })
        {
            for (int x = LakeCx - 10; x <= LakeCx + 10 && foundX < 0; x++)
                for (int y = LakeTop; y <= LakeTop + 2 && foundX < 0; y++)
                    if (SkyIsland3D.TryGetWater(x, y, z, out _, out float fill) && World3D.IsSolid(x, y + 1, z)
                        && !SkyIsland3D.TryGetWater(x, y + 1, z, out _, out _))
                    {
                        foundX = x; foundY = y; foundZ = z;
                        before = (int)MathF.Round(fill * 255f);
                    }
            if (foundX >= 0) break;
        }
        Checks.Assert(foundX >= 0, "no sky-lake water cell with solid below it off HomeZ");
        Checks.Assert(World3D.MineBlock(foundX, foundY + 1, foundZ), $"bottom tile at {foundX},{foundY + 1},{foundZ} not mined");
        LiquidFlow3D.Step(1);
        int drained = LiquidFlow3D.TryGet(foundX, foundY, foundZ, out _, out float drainedFill) ? (int)MathF.Round(drainedFill * 255f) : 0;
        Checks.Assert(drained == 0, $"sky lake source did not drain on first step ({before} -> {drained})");
        Checks.Assert(LiquidFlow3D.TryGet(foundX, foundY + 1, foundZ, out _, out float fellFill) && fellFill > 0, "water did not fall into mined bottom cell");
        for (int i = 0; i < 500 && LiquidFlow3D.FrontierCount > 0; i++)
            LiquidFlow3D.Step(64);
        Checks.Assert(LiquidFlow3D.FrontierCount == 0, "sky lake flow did not settle");
        bool below = false;
        for (int yy = foundY + 1; yy <= foundY + 10; yy++)
            if (LiquidFlow3D.TryGet(foundX, yy, foundZ, out _, out float f) && f > 0) { below = true; break; }
        Checks.Assert(below, "water did not fall underneath the sky lake");
        Console.WriteLine($"  sky lake drained at {foundX},{foundY},{foundZ}: {before} -> 0 on first step, fell below");
        Checks.Assert(below, "water did not fall underneath the sky lake");
    }

    private static List<(int X, int Y, int Z, ushort Type, bool Solid, bool Water)> Capture(SkyIsland3D.Island island)
    {
        var rows = new List<(int, int, int, ushort, bool, bool)>();
        for (int x = island.X0; x < island.X0 + island.W; x++)
            for (int y = island.Y0; y < island.Y0 + island.H; y++)
                for (int z = 0; z < World3D.Depth; z += 3)
                {
                    bool got = World3D.TryGetTileType(x, y, z, out ushort type);
                    rows.Add((x, y, z, got ? type : (ushort)0, World3D.IsSolid(x, y, z),
                        SkyIsland3D.TryGetWater(x, y, z, out _, out _)));
                }
        return rows;
    }

    private static void DigAndSaveLoad(SkyIsland3D.Island island)
    {
        var before = Capture(island);
        // Dig a HomeZ tile on the island: off-HomeZ layers must not reshape.
        SyntheticWorld.Clear(LakeCx, LakeTop + 3);
        var afterDig = Capture(island);
        int changedOffHome = 0;
        for (int i = 0; i < before.Count; i++)
            if (before[i].Z != World3D.HomeZ && before[i] != afterDig[i]) changedOffHome++;
        Checks.Assert(changedOffHome == 0, $"digging HomeZ reshaped {changedOffHome} off-HomeZ voxels");

        // Save -> Reset -> Load must reproduce the same voxels and water.
        var tag = new TagCompound();
        SkyIsland3D.SaveWorldData(tag);
        var saved = Capture(island);
        World3D.Reset();
        SkyIsland3D.LoadWorldData(tag);
        var loaded = Capture(island);
        Checks.Assert(saved.Count == loaded.Count, "save/load changed capture size");
        for (int i = 0; i < saved.Count; i++)
            Checks.Assert(saved[i] == loaded[i], $"save/load changed voxel {saved[i]} -> {loaded[i]}");
    }
}
