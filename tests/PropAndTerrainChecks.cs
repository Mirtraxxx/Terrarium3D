using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Terraria;
using Terraria.ID;

namespace Terrarium3D.Tests;

// Passive prop scatter, rim hills over water, and the Living Tree profile.
// Fixtures are built on the synthetic world, then Reset both implementations.
// The off-middle layers show the world as first read, so terrain a fixture adds
// after a query needs World3D.Reset before the next one.
public static class PropAndTerrainChecks
{
    private static void Fresh()
    {
        SyntheticWorld.Build();
        RefWorld3D.Reset();
        World3D.Reset();
    }

    private static int ZOf(float z) => (int)Math.Round(z - 0.5f);

    // Flat grass ground at y=110 (Dirt below), air above, for x in [x0..x1].
    private static void FlatGround(int x0, int x1)
    {
        for (int x = x0; x <= x1; x++)
        {
            for (int y = 96; y <= 109; y++)
            {
                SyntheticWorld.Clear(x, y);
                SyntheticWorld.Wall(x, y, (ushort)0);
            }
            SyntheticWorld.Set(x, 110, TileID.Grass);
            for (int y = 111; y <= 115; y++)
                SyntheticWorld.Set(x, y, TileID.Dirt);
        }
    }

    private static void SameProp(int tx, int ty)
    {
        ushort type = Main.tile[tx, ty].TileType;
        float a = RefWorld3D.GetPropZ(tx, ty, type), b = World3D.GetPropZ(tx, ty, type);
        Checks.Assert(a == b, $"GetPropZ({tx},{ty},{type}): Ref {a}, World {b}");
    }

    // A multi-tile object with vanilla's frames: frameX/Y of its top-left tile,
    // 18 px per column and row.
    private static void Place(ushort type, int left, int top, int width, int height, int frameX = 0, int frameY = 0)
    {
        for (int col = 0; col < width; col++)
            for (int row = 0; row < height; row++)
                SyntheticWorld.Set(left + col, top + row, type, frameX + col * 18, frameY + row * 18);
    }

    // The z shared by every tile of an object.
    private static int OneZ(string what, int left, int top, int width, int height)
    {
        World3D.Reset();
        float z = World3D.GetPropZ(left, top, Main.tile[left, top].TileType);
        for (int col = 0; col < width; col++)
            for (int row = 0; row < height; row++)
            {
                SameProp(left + col, top + row);
                float other = World3D.GetPropZ(left + col, top + row, Main.tile[left, top].TileType);
                Checks.Assert(other == z, $"{what} at {left},{top}: tile {col},{row} is at {other}, the object at {z}");
            }
        return ZOf(z);
    }

    // Every passive decoration scatters over the depth; interactive things stay.
    public static void PropSpread()
    {
        Fresh();
        Checks.Assert(World3D.Depth == 96 && World3D.HomeZ == 48, $"fixture needs Depth 96/HomeZ 48, got {World3D.Depth}/{World3D.HomeZ}");
        FlatGround(10, 200);

        var missing = new List<string>();
        void Spreads(string what, ushort type, int width, int height, int frameX = 0, int frameY = 0, bool hanging = false)
        {
            FlatGround(10, 200);
            var zs = new List<int>();
            for (int i = 0; i < 8; i++)
            {
                int left = 20 + i * 8, top = hanging ? 101 : 110 - height;
                if (hanging)
                    for (int x = left; x < left + width; x++) SyntheticWorld.Set(x, 100, TileID.Stone);
                Place(type, left, top, width, height, frameX, frameY);
                int z = OneZ(what, left, top, width, height);
                zs.Add(z);
                if (z == World3D.HomeZ) continue;
                Checks.Assert(z >= 12 && z <= 83, $"{what}: z={z} is in the 12-layer edge margin");
                Checks.Assert(World3D.IsSolid(left, hanging ? 100 : 110, z) && !World3D.IsSolid(left, top, z),
                    $"{what} at {left}, z={z}: not attached, or inside rock");
            }
            if (zs.Count(z => z != World3D.HomeZ) < 6)
                missing.Add($"{what} [{string.Join(",", zs)}]");
        }

        Spreads("Plants", TileID.Plants, 1, 1);
        Spreads("JunglePlants2", TileID.JunglePlants2, 1, 1);
        Spreads("PlantDetritus 3x2", TileID.PlantDetritus, 3, 2);
        Spreads("PlantDetritus 2x2", TileID.PlantDetritus, 2, 2, 0, 36);
        Spreads("PlantDetritus echo", TileID.PlantDetritus3x2Echo, 3, 2);
        Spreads("OasisPlants", TileID.OasisPlants, 3, 2);
        Spreads("FallenLog", TileID.FallenLog, 3, 2);
        Spreads("Pumpkins", TileID.Pumpkins, 2, 2);
        Spreads("Cattail", TileID.Cattail, 1, 3);
        Spreads("Bamboo", TileID.Bamboo, 1, 4);
        Spreads("Seaweed", TileID.Seaweed, 1, 3);
        Spreads("SeaOats", TileID.SeaOats, 1, 1);
        Spreads("Coral", TileID.Coral, 1, 1);
        Spreads("BeachPiles", TileID.BeachPiles, 1, 1);
        Spreads("AshPlants", TileID.AshPlants, 1, 1);
        Spreads("GlowTulip", TileID.GlowTulip, 1, 1);
        Spreads("GemSaplings", TileID.GemSaplings, 1, 2);
        Spreads("LongMoss", TileID.LongMoss, 1, 1);
        Spreads("CorruptVines", TileID.CorruptVines, 1, 3, hanging: true);
        Spreads("AshVines", TileID.AshVines, 1, 3, hanging: true);
        // Plants of the water stand or float in it on their own layer, and the
        // oasis plants stand on their sand.
        void InWater(string what, ushort type, ushort floor, int depth, int height, int frameX = 0, int width = 1)
        {
            FlatGround(10, 200);
            var zs = new List<int>();
            for (int x = 16; x <= 96; x++) SyntheticWorld.Set(x, 110, floor);
            if (depth > 0)
            {
                SyntheticWorld.Pool(16, 110 - depth, 96, 109, LiquidID.Water);
                for (int y = 110 - depth; y <= 109; y++)
                {
                    SyntheticWorld.Set(15, y, floor);
                    SyntheticWorld.Set(97, y, floor);
                }
            }
            bool floating = type == TileID.LilyPad;
            int top = floating ? 110 - depth : 110 - height;
            for (int i = 0; i < 8; i++)
            {
                int left = 20 + i * 8;
                Place(type, left, top, width, height, frameX);
                int z = OneZ(what, left, top, width, height);
                zs.Add(z);
                if (z == World3D.HomeZ) continue;
                Checks.Assert(z >= 12 && z <= 83, $"{what}: z={z} is in the 12-layer edge margin");
                Checks.Assert(floating || World3D.IsSolid(left, 110, z), $"{what} at {left}, z={z}: no floor");
                for (int y = Math.Min(top, 110 - depth); y <= (floating ? top + 1 : 109); y++)
                    Checks.Assert(!World3D.IsSolid(left, y, z), $"{what} at {left}, z={z}: rock at row {y}");
                Checks.Assert(depth == 0 || Main.tile[left, 110 - depth].LiquidAmount > 0, $"{what}: no water");
            }
            if (zs.Count(z => z != World3D.HomeZ) < 6)
                missing.Add($"{what} [{string.Join(",", zs)}]");
        }

        InWater("Cattail in a pool", TileID.Cattail, TileID.Grass, 3, 5);
        InWater("LilyPad", TileID.LilyPad, TileID.JungleGrass, 4, 1);
        InWater("Bamboo in the shallows", TileID.Bamboo, TileID.JungleGrass, 3, 6);
        InWater("Seaweed under water", TileID.Seaweed, TileID.Sand, 5, 3);
        InWater("JunglePlants under water", TileID.JunglePlants, TileID.JungleGrass, 3, 1);
        InWater("Coral under water", TileID.Coral, TileID.Sand, 4, 1);
        InWater("SeaOats on sand", TileID.SeaOats, TileID.Sand, 0, 1);
        foreach (int style in new[] { 0, 3, 8 })
        {
            FlatGround(10, 200);
            for (int x = 16; x <= 96; x++) SyntheticWorld.Set(x, 110, TileID.Sand);
            InWater($"OasisPlants style {style}", TileID.OasisPlants, TileID.Sand, 0, 2, style * 54, 3);
        }
        Checks.Assert(missing.Count == 0, "kept on HomeZ: " + string.Join("; ", missing));

        // Trees on the same flat ground (root at Grass 110).
        FlatGround(10, 200);
        var treeZs = new List<int>();
        for (int x = 20; x <= 92; x += 6)
        {
            for (int y = 103; y <= 109; y++) SyntheticWorld.Set(x, y, TileID.Trees);
            SameProp(x, 109);
            treeZs.Add(ZOf(World3D.GetPropZ(x, 109, TileID.Trees)));
        }
        Checks.Assert(treeZs.Count(z => z != World3D.HomeZ) >= 10, "Trees left on HomeZ");
        Checks.Assert(treeZs.All(z => z >= 12 && z <= 83), "a tree stands in the edge margin");

        // Things a player uses are where they were.
        FlatGround(10, 200);
        foreach (var (type, width, height) in new (ushort, int, int)[] {
            (TileID.Containers, 2, 2), (TileID.Tables, 3, 2), (TileID.DemonAltar, 3, 2), (TileID.Heart, 2, 2),
            (TileID.ManaCrystal, 2, 2), (TileID.Crystals, 1, 1), (TileID.ExposedGems, 1, 1), (TileID.Anvils, 2, 1),
            (TileID.Pots, 2, 2), (TileID.Cobweb, 1, 1), (TileID.JungleThorns, 1, 1), (TileID.LifeFruit, 2, 2) })
        {
            FlatGround(10, 200);
            Place(type, 30, 110 - height, width, height);
            Checks.Assert(OneZ($"tile {type}", 30, 110 - height, width, height) == World3D.HomeZ,
                $"interactive tile {type} left HomeZ");
        }
    }

    // Separate objects scatter separately; the tiles of one object stay together.
    public static void PropMulti()
    {
        Fresh();
        FlatGround(40, 160);

        for (int x = 50; x < 62; x++) SyntheticWorld.Set(x, 109, TileID.Plants, (x % 5) * 18);
        var grass = Enumerable.Range(50, 12).Select(x => OneZ("Plants", x, 109, 1, 1)).ToList();
        Checks.Assert(grass.Distinct().Count() >= 8, $"12 neighbouring plants share depths: [{string.Join(",", grass)}]");

        Place(TileID.LargePiles, 70, 108, 3, 2);
        Place(TileID.LargePiles, 73, 108, 3, 2, 54);
        Checks.Assert(OneZ("LargePiles", 70, 108, 3, 2) != OneZ("LargePiles", 73, 108, 3, 2),
            "two neighbouring large piles share a depth");

        Place(TileID.SmallPiles, 80, 109, 2, 1, 0, 18);
        Place(TileID.SmallPiles, 82, 109, 2, 1, 36, 18);
        Checks.Assert(OneZ("SmallPiles", 80, 109, 2, 1) != OneZ("SmallPiles", 82, 109, 2, 1),
            "two neighbouring 2x1 piles share a depth");

        for (int x = 90; x < 96; x++) SyntheticWorld.Set(x, 109, TileID.SmallPiles, (x - 90) * 18);
        var pebbles = Enumerable.Range(90, 6).Select(x => OneZ("pebble", x, 109, 1, 1)).ToList();
        Checks.Assert(pebbles.Distinct().Count() >= 4, $"neighbouring pebbles share depths: [{string.Join(",", pebbles)}]");

        Place(TileID.Sunflower, 100, 106, 2, 4);
        Place(TileID.Sunflower, 102, 106, 2, 4);
        Checks.Assert(OneZ("Sunflower", 100, 106, 2, 4) != OneZ("Sunflower", 102, 106, 2, 4),
            "two neighbouring sunflowers share a depth");

        for (int x = 110; x < 116; x++)
        {
            SyntheticWorld.Set(x, 100, TileID.Stone);
            Place(TileID.Vines, x, 101, 1, 4);
        }
        var vines = Enumerable.Range(110, 6).Select(x => OneZ("Vines", x, 101, 1, 4)).ToList();
        Checks.Assert(vines.Distinct().Count() >= 4, $"neighbouring vines share depths: [{string.Join(",", vines)}]");
    }

    // Stalactite is also the stalagmite tile: the frame says which way it grows.
    public static void Stalagmite()
    {
        Fresh();
        FlatGround(40, 130);
        var zs = new List<int>();
        for (int x = 44; x <= 116; x += 8)
        {
            Place(TileID.Stalactite, x, 108, 1, 2, 0, 36); // 2 tall, standing
            SyntheticWorld.Set(x + 2, 109, TileID.Stalactite, 0, 90); // small, standing
            foreach (var (left, top, height) in new[] { (x, 108, 2), (x + 2, 109, 1) })
            {
                int z = OneZ("stalagmite", left, top, 1, height);
                zs.Add(z);
                if (z != World3D.HomeZ)
                    Checks.Assert(World3D.IsSolid(left, 110, z) && !World3D.IsSolid(left, top, z),
                        $"stalagmite at {left} z={z} floats or is inside rock");
            }
            SyntheticWorld.Set(x + 4, 100, TileID.Stone);
            Place(TileID.Stalactite, x + 4, 101, 1, 2); // 2 tall, hanging
            int hang = OneZ("stalactite", x + 4, 101, 1, 2);
            if (hang != World3D.HomeZ)
                Checks.Assert(World3D.IsSolid(x + 4, 100, hang) && !World3D.IsSolid(x + 4, 101, hang),
                    $"stalactite at z={hang} hangs from nothing");
        }
        Checks.Assert(zs.Count(z => z != World3D.HomeZ) >= zs.Count * 3 / 4,
            $"standing stalagmites stay on HomeZ: [{string.Join(",", zs)}]");
    }

    // A rim hill never rests on water, the two end layers close the pool, and a
    // living root that banks a pool stays watertight.
    public static void JungleWater()
    {
        Fresh();
        // JungleGrass ground at y=110 over Mud, x 90..140; pool x 112..120,
        // y 110..113, its right bank a Living Mahogany root.
        for (int x = 90; x <= 140; x++)
        {
            for (int y = 96; y <= 109; y++) { SyntheticWorld.Clear(x, y); SyntheticWorld.Wall(x, y, (ushort)0); }
            SyntheticWorld.Set(x, 110, TileID.JungleGrass);
            for (int y = 111; y <= 119; y++) SyntheticWorld.Set(x, y, TileID.Mud);
        }
        SyntheticWorld.Pool(112, 110, 120, 113, LiquidID.Water);
        for (int y = 110; y <= 114; y++) SyntheticWorld.Set(121, y, TileID.LivingMahogany);

        bool Water(int x, int y) => Main.tile[x, y].LiquidAmount > 0;
        for (int z = 0; z < World3D.Depth; z++)
            for (int x = 100; x <= 132; x++)
                for (int y = 97; y <= 113; y++)
                {
                    // Generated ground over an open run that ends in water.
                    if (Main.tile[x, y].HasTile || !World3D.IsSolid(x, y, z)) continue;
                    int below = y + 1;
                    while (!World3D.IsSolid(x, below, z) && !Water(x, below)) below++;
                    Checks.Assert(World3D.IsSolid(x, below, z), $"rim hill hangs over the pool at {x},{y},{z}");
                }

        for (int x = 112; x <= 120; x++)
            for (int y = 110; y <= 113; y++)
            {
                foreach (int z in new[] { 0, World3D.Depth - 1 })
                    Checks.Assert(World3D.IsSolid(x, y, z), $"pool runs open to the world edge at {x},{y},{z}");
                for (int z = 1; z <= World3D.Depth - 2; z++)
                {
                    Checks.Assert(!World3D.IsSolid(x, y, z), $"pool filled in at {x},{y},{z}");
                    foreach (var (nx, ny) in new[] { (x - 1, y), (x + 1, y), (x, y + 1) })
                        Checks.Assert(Water(nx, ny) || World3D.IsSolid(nx, ny, z),
                            $"pool bank open at {nx},{ny},{z}");
                }
            }

        for (int x = 95; x <= 130; x++)
            for (int y = 96; y <= 118; y++)
                for (int z = 0; z < World3D.Depth; z++)
                {
                    bool a = RefWorld3D.TryGetTileType(x, y, z, out ushort at);
                    bool b = World3D.TryGetTileType(x, y, z, out ushort bt);
                    Checks.Assert(a == b && at == bt,
                        $"JungleWater TryGetTileType({x},{y},{z}): Ref {a}/{at}, World {b}/{bt}");
                }

        // Stepped bank: a pool, and natural jungle walls under a ledge (a cave
        // mouth). Hills step down to both, and grass shows where no hill stands.
        Fresh();
        const int g = 106;
        for (int x = 200; x <= 270; x++)
        {
            for (int y = 60; y < g; y++) { SyntheticWorld.Clear(x, y); SyntheticWorld.Wall(x, y, (ushort)0); }
            SyntheticWorld.Set(x, g, TileID.JungleGrass);
            for (int y = g + 1; y <= g + 12; y++) SyntheticWorld.Set(x, y, TileID.Mud);
        }
        SyntheticWorld.Pool(220, g, 228, g + 3, LiquidID.Water);
        for (int x = 248; x <= 252; x++)
        {
            for (int y = g - 3; y < g; y++) SyntheticWorld.Wall(x, y, WallID.JungleUnsafe);
            SyntheticWorld.Set(x, g - 4, TileID.JungleGrass);
        }
        var wrong = new List<string>();
        int tallest = 0;
        foreach (int z in new[] { 0, 1, 3, 6, 89, 92, 95 })
            for (int x = 206; x <= 266; x++)
            {
                if (x >= 220 && x <= 228) continue;
                int top = g;
                while (top > g - 12 && World3D.IsSolid(x, top - 1, z)
                    && !(x >= 248 && x <= 252 && top - 1 <= g - 4)) top--;
                int rise = g - top;
                tallest = Math.Max(tallest, rise);
                int toWater = x < 220 ? 220 - x : x - 228;
                int toMouth = x < 248 ? 248 - x : Math.Max(0, x - 252);
                if (toWater > 0 && toWater <= 5 && rise > 2 * toWater)
                    wrong.Add($"wall of {rise} rows {toWater} from the water at {x},z={z}");
                // One block is organic relief, which carves and sprouts on its own.
                if (toMouth <= 5 && rise > Math.Max(1, 2 * (toMouth - 1)))
                    wrong.Add($"wall of {rise} rows {toMouth} from the cave mouth at {x},z={z}");
                if (World3D.TryGetTileType(x, g, z, out ushort ground) && ground == TileID.Mud && rise == 0)
                    wrong.Add($"bare mud at {x},z={z}");
                if (toMouth is 3 or 4 && rise == 0 && World3D.GetValleyRimRaise(x, z) > 3)
                    wrong.Add($"no hill beside the cave mouth at {x},z={z}");
            }
        Checks.Assert(tallest >= 6, $"the fixture grew no rim hills (tallest {tallest})");
        Checks.Assert(wrong.Count == 0, $"{wrong.Count} broken edges: {string.Join("; ", wrong.Take(4))}");
    }

    // Living Wood that is in the ground is solid on every layer: under the
    // surface line, as roots above it, and around a root room.
    public static void LivingBuried()
    {
        Fresh();
        var open = new List<string>();
        void Solid(string what, int x0, int x1, int y0, int y1)
        {
            World3D.Reset();
            int bad = 0;
            for (int x = x0; x <= x1; x++)
                for (int y = y0; y <= y1; y++)
                    for (int z = 0; z < World3D.Depth; z++)
                    {
                        bool interior = Main.tile[x, y].WallType != 0 && !Main.tile[x, y].HasTile
                            && z >= World3D.RoomZMin && z <= World3D.RoomZMax;
                        if (!interior && !World3D.IsSolid(x, y, z)) bad++;
                    }
            if (bad > 0) open.Add($"{what}: {bad} voids");
        }

        // Below worldSurface (120): a trunk through stone.
        SyntheticWorld.Fill(50, 135, 80, 165, TileID.Stone);
        SyntheticWorld.Fill(60, 140, 64, 160, TileID.LivingWood);
        Solid("underground trunk", 60, 64, 141, 159);

        // Above worldSurface, ground at y=106: roots and a root room (vanilla
        // only digs that room fully inside the ground).
        for (int x = 90; x <= 220; x++)
        {
            for (int y = 90; y <= 105; y++) { SyntheticWorld.Clear(x, y); SyntheticWorld.Wall(x, y, (ushort)0); }
            SyntheticWorld.Set(x, 106, TileID.Grass);
            for (int y = 107; y <= 119; y++) { SyntheticWorld.Set(x, y, TileID.Dirt); SyntheticWorld.Wall(x, y, (ushort)0); }
        }
        SyntheticWorld.Fill(100, 107, 104, 115, TileID.LivingWood);
        Solid("roots", 97, 107, 107, 115);
        SyntheticWorld.Room(149, 110, 171, 114, TileID.LivingWood, WallID.LivingWoodUnsafe);
        SyntheticWorld.Fill(149, 109, 171, 109, TileID.LivingWood);
        SyntheticWorld.Fill(149, 115, 171, 115, TileID.LivingWood);
        // Row 108 and up is the ceiling arch every natural-walled room gets.
        Solid("root room", 146, 174, 109, 116);
        // Vanilla's root shaft: 9 wide, so its middle sees only wood within reach.
        SyntheticWorld.Fill(200, 107, 208, 145, TileID.LivingWood);
        for (int x = 203; x <= 205; x++)
            for (int y = 108; y <= 140; y++) { SyntheticWorld.Clear(x, y); SyntheticWorld.Wall(x, y, WallID.LivingWoodUnsafe); }
        Solid("root shaft", 197, 211, 112, 116);
        Checks.Assert(open.Count == 0, string.Join("; ", open));
    }

    // The profile is worked out once per column from a few tiles around it, so
    // a chunk in the middle of a wide crown costs the same as in a narrow one.
    public static void LivingCost()
    {
        double Fill(int width)
        {
            Fresh();
            for (int x = 0; x < SyntheticWorld.Width; x++)
                for (int y = 50; y <= 90; y++) SyntheticWorld.Clear(x, y);
            SyntheticWorld.Fill(240 - width / 2, 62, 240 + width / 2, 71, TileID.LeafBlock);
            SyntheticWorld.Fill(240 - width / 2, 72, 240 + width / 2, 75, TileID.LivingWood);
            var cells = new ushort[18 * 20 * World3D.Depth];
            double best = double.MaxValue;
            for (int i = 0; i < 40; i++)
            {
                var clock = Stopwatch.StartNew();
                World3D.FillVoxels(231, 58, 18, 20, cells);
                if (i >= 10) best = Math.Min(best, clock.Elapsed.TotalMilliseconds);
            }
            return best;
        }

        double narrow = Fill(40), wide = Fill(440);
        Console.WriteLine($"  crown 40 wide {narrow:F3} ms, 440 wide {wide:F3} ms");
        Checks.Assert(wide < narrow * 1.6, $"FillVoxels grows with the crown's width: {narrow:F3} -> {wide:F3} ms");
    }

    // An edit only changes living voxels within World3D's influence constants,
    // so cached meshes stay equal to a full rebuild.
    public static void LivingEdits()
    {
        Fresh();
        int g = SyntheticWorld.GroundY(320);
        var failures = new List<string>();
        foreach (var (what, x, y) in new[] { ("leaf at the crown's side", 334, g - 36),
            ("leaf at the crown's top", 320, g - 46), ("trunk under the crown", 315, g - 28) })
            Checks.CheckEdit(what, x, y, () => Checks.External(x, y, () => SyntheticWorld.Clear(x, y)), failures);
        Checks.Assert(failures.Count == 0, string.Join("; ", failures));
    }

    // The mother tree is an obstacle, not a wall: a player gets past it without
    // mining, and the way into the room stays, with the room closed in depth.
    public static void LivingPass()
    {
        Fresh();
        int g = SyntheticWorld.GroundY(320), floor = SyntheticWorld.GroundY(315), home = World3D.HomeZ;
        for (int x = 315; x <= 317; x++)
            for (int y = floor - 4; y < floor; y++)
            {
                SyntheticWorld.Clear(x, y);
                SyntheticWorld.Wall(x, y, WallID.LivingWoodUnsafe);
            }
        World3D.Reset();

        // A 2x3 player: walks, jumps 5 tiles, falls.
        const int X0 = 250, Y0 = 40, W = 140, H = 100;
        var air = new bool[W, H, World3D.Depth];
        for (int x = 0; x < W; x++)
            for (int y = 0; y < H; y++)
                for (int z = 0; z < World3D.Depth; z++)
                    air[x, y, z] = !World3D.IsSolid(X0 + x, Y0 + y, z);
        bool Free(int x, int y, int z) // y: the feet
        {
            if (x < 0 || x + 1 >= W || y < 2 || y >= H || z < 0 || z >= World3D.Depth) return false;
            for (int dy = 0; dy < 3; dy++)
                if (!air[x, y - dy, z] || !air[x + 1, y - dy, z]) return false;
            return true;
        }
        var seen = new HashSet<(int X, int Y, int Z, int Rise)>();
        var queue = new Queue<(int X, int Y, int Z, int Rise)>();
        void Visit(int x, int y, int z, int rise)
        {
            if (!Free(x, y, z)) return;
            if (y + 1 < H && (!air[x, y + 1, z] || !air[x + 1, y + 1, z])) rise = 0;
            if (seen.Add((x, y, z, rise))) queue.Enqueue((x, y, z, rise));
        }
        Visit(270 - X0, SyntheticWorld.GroundY(270) - 1 - Y0, home, 0);
        bool past = false, chest = false;
        while (queue.Count > 0)
        {
            var (x, y, z, rise) = queue.Dequeue();
            past |= x + X0 >= 370;
            chest |= x + X0 is 319 or 320 && y + Y0 == g + 10 && z == home;
            if (rise < 5) Visit(x, y - 1, z, rise + 1);
            Visit(x, y + 1, z, 5);
            Visit(x - 1, y, z, rise);
            Visit(x + 1, y, z, rise);
            Visit(x, y, z - 1, rise);
            Visit(x, y, z + 1, rise);
        }
        Checks.Assert(past, "the tree is a wall: no way past it without mining");
        Checks.Assert(chest, "the room's chest cannot be reached from outside");

        for (int x = 303; x <= 337; x++)
            for (int y = g - 46; y <= g + 14; y++)
            {
                Tile tile = Main.tile[x, y];
                if (tile.HasTile && Main.tileSolid[tile.TileType] && !Main.tileSolidTop[tile.TileType])
                    Checks.Assert(World3D.TryGetTileType(x, y, home, out ushort type) && type == tile.TileType,
                        $"middle layer changed at {x},{y}");
                else
                    Checks.Assert(!World3D.IsSolid(x, y, home), $"middle layer filled at {x},{y}");
                if (x is >= 318 and <= 322 && y > g - 23 && y < g + 11)
                    Checks.Assert(World3D.IsSolid(x, y, World3D.RoomZMin - 1) && World3D.IsSolid(x, y, World3D.RoomZMax + 1),
                        $"the room is open in depth at {x},{y}");
            }
    }

    internal static bool InTree(int x, int y, int z)
    {
        LivingTree3D.Column(x, y, out UInt128 wood, out UInt128 leaves, out _, out _);
        return ((wood | leaves) >> z & 1) != 0;
    }

    private static int SolidCount(int x, int y)
    {
        int n = 0;
        for (int z = 0; z < World3D.Depth; z++)
            if (World3D.IsSolid(x, y, z)) n++;
        return n;
    }

    public static void LivingTree()
    {
        Fresh();
        int g = SyntheticWorld.GroundY(320);
        Checks.Assert(World3D.Depth == 96, $"fixture needs Depth 96, got {World3D.Depth}");

        // Forest Living Tree (SyntheticWorld.LivingTree): finite round
        // trunk and canopy, not a 96-deep slab.
        int centreTrunk = SolidCount(317, g - 20);
        int edgeTrunk = SolidCount(315, g - 20);
        Checks.Assert(centreTrunk >= 10 && centreTrunk <= 48,
            $"centre trunk solid at {centreTrunk} z layers (want at most half the depth)");
        Checks.Assert(edgeTrunk <= 48, $"edge trunk solid at {edgeTrunk} z layers (want finite)");
        Checks.Assert(!World3D.IsSolid(317, g - 20, 0) && !World3D.IsSolid(317, g - 20, World3D.Depth - 1),
            "trunk must not reach z edges");
        Checks.Assert(World3D.IsSolid(317, g - 20, World3D.HomeZ), "trunk must be solid at HomeZ");
        int centreLeaf = SolidCount(320, g - 36);
        int edgeLeaf = SolidCount(337, g - 36);
        int topLeaf = SolidCount(320, g - 46);
        Checks.Assert(centreLeaf >= 24 && centreLeaf <= 40,
            $"centre canopy solid at {centreLeaf} z layers (want as deep as it is wide)");
        Checks.Assert(edgeLeaf <= 2, $"edge canopy solid at {edgeLeaf} z layers");
        Checks.Assert(topLeaf <= 24, $"top canopy solid at {topLeaf} z layers");
        Checks.Assert(World3D.IsSolid(320, g - 36, World3D.HomeZ), "canopy centre must be solid at HomeZ");

        // Hollow interior shaft stays playable around HomeZ.
        for (int dz = -4; dz <= 4; dz++)
            Checks.Assert(!World3D.IsSolid(320, g - 10, World3D.HomeZ + dz),
                $"hollow shaft blocked at HomeZ{dz:+0;-0;+0}");
        Checks.Assert(World3D.IsSolid(320, g - 10, World3D.HomeZ - 5)
            && World3D.IsSolid(320, g - 10, World3D.HomeZ + 5),
            "hollow shaft flanks must seal at HomeZ±5");
        foreach (int dz in new[] { -30, -22, 22, 30 })
            Checks.Assert(!World3D.IsSolid(320, g - 22, World3D.HomeZ + dz), // over its roots
                $"the hollow trunk is a full-depth slab: solid at HomeZ{dz:+0;-0;+0}");

        // The entrance platform closes the hollow; it does not cross the forest.
        for (int x = 318; x <= 322; x++) SyntheticWorld.Set(x, g - 5, TileID.Platforms);
        World3D.Reset();
        Checks.Assert(World3D.IsPlatform(320, g - 5, World3D.HomeZ) && World3D.IsPlatform(320, g - 5, World3D.HomeZ + 4),
            "the hollow has lost its platform");
        foreach (int dz in new[] { -30, -15, 15, 30 })
            Checks.Assert(!World3D.IsPlatform(320, g - 5, World3D.HomeZ + dz),
                $"the entrance platform stretches out to HomeZ{dz:+0;-0;+0}");

        // Jungle LivingMahogany fixture: same profile rules.
        for (int y = 80; y <= 100; y++)
        {
            for (int x = 400; x <= 409; x++) SyntheticWorld.Set(x, y, TileID.LivingMahogany);
            for (int x = 403; x <= 406; x++)
            {
                SyntheticWorld.Clear(x, y);
                SyntheticWorld.Wall(x, y, WallID.LivingWoodUnsafe);
            }
        }
        for (int x = 387; x <= 421; x++)
            for (int y = 55; y <= 75; y++)
            {
                double u = (x - 404) / 17.0, v = (y - 65) / 10.0;
                if (u * u + v * v <= 1 && !Main.tile[x, y].HasTile)
                    SyntheticWorld.Set(x, y, TileID.LivingMahoganyLeaves);
            }
        World3D.Reset();
        int mahoganyCentre = SolidCount(402, 90);
        int mahoganyEdge = SolidCount(400, 90);
        Checks.Assert(mahoganyCentre >= 10 && mahoganyCentre <= 40,
            $"LivingMahogany centre solid at {mahoganyCentre} z layers");
        Checks.Assert(mahoganyEdge <= 3, $"LivingMahogany edge solid at {mahoganyEdge} z layers");
        int mahoganyLeaf = SolidCount(404, 65);
        Checks.Assert(mahoganyLeaf >= 5 && mahoganyLeaf <= 30,
            $"LivingMahoganyLeaves centre solid at {mahoganyLeaf} z layers");
        for (int dz = -4; dz <= 4; dz++)
            Checks.Assert(!World3D.IsSolid(404, 90, World3D.HomeZ + dz),
                $"LivingMahogany hollow shaft blocked at HomeZ{dz:+0;-0;+0}");

        // Nothing but the mother tree sprouts: open air of the 2D map is open on every
        // layer, both on the fixture's tree and on a broad flat leaf clump.
        for (int x = 430; x <= 475; x++)
            for (int y = 70; y <= 72; y++)
                SyntheticWorld.Set(x, y, TileID.LeafBlock);
        World3D.Reset();
        var sprouted = new List<string>();
        foreach (var (x0, x1, y0, y1) in new[] { (290, 350, g - 52, g - 12), (430, 475, 66, 69) })
            for (int x = x0; x <= x1; x++)
                for (int y = y0; y <= y1; y++)
                    if (!Main.tile[x, y].HasTile && Main.tile[x, y].WallType == 0 // rim hills keep the outer 12 layers
                        && Enumerable.Range(12, 72).Any(z => World3D.IsSolid(x, y, z) && !InTree(x, y, z)))
                        sprouted.Add($"{x},{y}");
        Checks.Assert(sprouted.Count == 0, $"{sprouted.Count} open cells have blocks off HomeZ, first {sprouted.FirstOrDefault()}");
    }
}
