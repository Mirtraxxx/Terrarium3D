using System;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader.IO;

namespace Terrarium3D.Tests;

public static class DungeonEntranceChecks
{
    private const int X = 130, F = 150, Surface = 182;

    public static void Run()
    {
        SyntheticWorld.Build();
        RefWorld3D.Reset();
        int home = World3D.HomeZ;
        bool Solid(int x, int h, int z) => World3D.IsSolid(X + x, F - h, home + z);
        ushort[] bricks = { TileID.BlueDungeonBrick, TileID.GreenDungeonBrick, TileID.PinkDungeonBrick };
        ushort[] walls = { WallID.BlueDungeonUnsafe, WallID.BlueDungeonSlabUnsafe, WallID.BlueDungeonTileUnsafe,
            WallID.GreenDungeonUnsafe, WallID.GreenDungeonSlabUnsafe, WallID.GreenDungeonTileUnsafe,
            WallID.PinkDungeonUnsafe, WallID.PinkDungeonSlabUnsafe, WallID.PinkDungeonTileUnsafe };
        for (int i = 0; i < walls.Length; i++)
        foreach (int dir in new[] { 1, -1 })
        {
            Build(bricks[i / 3], walls[i], dir);
            bool Block(int x, int h, int z) => Solid(x * dir, h, z);
            foreach (int side in new[] { -1, 1 })
            {
                Checks.Assert(Block(-35, 6, side * 43) && !Block(-35, 6, side * 41), "keep shell");
                Checks.Assert(Block(-53, 33, side * 41) && Block(-23, 34, side * 41) &&
                    Block(-37, 31, side * 43) && !Block(-33, 31, side * 43), "battlements");
                Checks.Assert(Block(19, 16, side * 39) && !Block(10, 16, side * 39), "end turret");
                for (int x = -16; x <= 20; x += 9)
                    foreach (int row in new[] { 9, 23, 37 })
                        for (int h = 1; h <= 11; h++)
                            Checks.Assert(World3D.TryGetTileType(X + x * dir, F - h, home + side * row, out ushort type)
                                && type == bricks[i / 3], $"pillar {x} height {h}");
                // Sightlines across the promenade and both gaps between rows.
                for (int z = 0; z <= 39; z++)
                    if (z <= 6 || z is >= 12 and <= 20 or >= 26 and <= 34)
                        for (int x = -19; x <= 21; x++)
                            for (int h = 1; h <= 10; h++)
                                Checks.Assert(!Block(x, h, side * z), "blocked cross aisle");
                for (int z = 0; z <= 39; z++)
                {
                    Checks.Assert(Block(5, 11, side * z) && Block(5, 0, side * z), "terrace or roof");
                    for (int step = 1; step <= 6; step++)
                        Checks.Assert(Block(21 + step, -step, side * z) && !Block(21 + step, 1 - step, side * z), "stairs");
                }
            }
            for (int z = -3; z <= 3; z++)
            {
                for (int y = F; y <= Surface; y++) Checks.Assert(!Block(-35, F - y, z), "shaft bridge");
                Checks.Assert(World3D.IsPlatform(X - 35 * dir, F + 8, home + z), "shaft platform");
                Checks.Assert(!Block(-21, 3, z), "doorway");
            }
            for (int z = -home; z < World3D.Depth - home; z++)
            {
                for (int x = -17; x <= 21; x++)
                    Checks.Assert(!Block(x, 19, z), "floating terrain above porch");
                for (int x = -19; x <= 21; x++)
                    if (Main.tile[X + dir * x, F - 5].WallType == 0)
                        for (int h = 1; h <= 10; h++) Checks.Assert(!Block(x, h, z), "sky blocked");
                if (Math.Abs(z) <= 1)
                    for (int x = X - 60; x <= X + 60; x++)
                        for (int y = F - 36; y < Surface; y++)
                        {
                            Tile t = Main.tile[x, y];
                            bool expected = t.HasTile && Main.tileSolid[t.TileType] && !Main.tileSolidTop[t.TileType];
                            Checks.Assert(World3D.IsSolid(x, y, home + z) == expected &&
                                World3D.IsPlatform(x, y, home + z) == (t.HasTile && Main.tileSolidTop[t.TileType]), "HomeZ mismatch");
                        }
                if (z < 3 - home || z >= World3D.Depth - home - 3)
                    for (int x = -57; x <= 27; x++)
                        for (int h = -6; h <= 35; h++)
                            Checks.Assert(!World3D.TryGetTileType(X + dir * x, F - h, home + z, out ushort type)
                                || type != bricks[i / 3], "projected dungeon");
            }
            if (i == 0 && dir == 1) CheckEdits();
        }
        Checks.Assert(!DungeonEntrance3D.At(X, F, 59).Owned, "shallow world");
        Checks.Assert(!DungeonEntrance3D.At(X, Surface, World3D.Depth).Owned, "underground ownership");
        // The last fixture faces left.
        foreach (int depth in new[] { 60, 95, 96, 120 })
        {
            int keep = depth / 2 - 5, porch = keep - 4;
            bool At(int x, int h, int z) => DungeonEntrance3D.At(X - x, F - h, depth).Evaluate(z) > 0;
            Checks.Assert(At(-35, 6, keep) && !At(-35, 6, keep + 1) &&
                At(-53, 6, keep + 1) && !At(-53, 6, keep + 2), $"keep depth {depth}");
            Checks.Assert(At(5, 11, porch) && !At(5, 11, porch + 1) &&
                At(2, 5, porch - 2), $"porch depth {depth}");
            for (int z = 2; z <= porch; z++)
                Checks.Assert(!At(5, 5, z), $"blocked aisle at depth {depth}");
        }
        // Move one support independently of its neighbors. A regular grid
        // inferred from the porch length would miss this shifted strip.
        Build();
        for (int h = 1; h <= 10; h++)
            for (int dx = 1; dx <= 7; dx++)
                SyntheticWorld.Wall(X + dx, F - h, dx < 4 ? (ushort)0 : WallID.BlueDungeonUnsafe);
        Checks.Assert(!Solid(2, 5, 37) && Solid(6, 5, 37), "ignored shifted wall strip");

        CheckDoor();

        // From the user's screenshots: a tower much higher than the keep was hollow, with the keep's roof
        // as its floor; and stairs that go on under the land had all the land over them dug away.
        Build();
        for (int dx = -46; dx <= -32; dx++)
            for (int h = 31; h <= 55; h++)
            {
                SyntheticWorld.Wall(X + dx, F - h, WallID.BlueDungeonUnsafe);
                if (h >= 52 || dx is < -43 or > -35) SyntheticWorld.Set(X + dx, F - h, TileID.BlueDungeonBrick);
            }
        World3D.Reset();
        foreach (int z in new[] { -30, -15, 15, 30 })
            for (int h = 53; h <= 55; h++)
                Checks.Assert(Solid(-39, h, z), $"the high tower has no roof at height {h}, layer {z}");

        Build();
        for (int dx = 22; dx <= 60; dx++)
        {
            int stair = Math.Min(dx - 21, 30);
            for (int h = 0; h >= -40; h--)
                SyntheticWorld.Set(X + dx, F - h, h <= -stair && h > -stair - 5 ? TileID.BlueDungeonBrick : TileID.Dirt);
        }
        World3D.Reset();
        for (int dx = 24; dx <= 60; dx++)
            for (int z = -40; z <= 40; z++)
                Checks.Assert(Solid(dx, 0, z), $"the land over buried stairs is gone at {dx}, layer {z}");

        // One detached dungeon brick cannot claim the surrounding terrain.
        Main.dungeonX = X + 85;
        SyntheticWorld.Set(Main.dungeonX, F, TileID.BlueDungeonBrick);
        World3D.Reset();
        Checks.Assert(!DungeonEntrance3D.At(Main.dungeonX, F, 96).Owned, "isolated brick");
        Main.dungeonX = Main.dungeonY = 0;
        World3D.Reset();
    }

    // The door vanilla puts in the way into the keep hangs in a wall, and opens on all its layers.
    private static void CheckDoor()
    {
        const int door = X - 21;
        Build();
        for (int row = 0; row < 3; row++) SyntheticWorld.Set(door, F - 3 + row, TileID.ClosedDoor, 0, row * 18);
        World3D.Reset();
        void Layers(bool open)
        {
            for (int h = 1; h <= 7; h++)
                for (int z = -5; z <= 5; z++)
                {
                    bool solid = !open || h > 3 || Math.Abs(z) > 1;
                    Checks.Assert(World3D.IsSolid(door, F - h, World3D.HomeZ + z) == solid, $"door open {open}: height {h}, layer {z}");
                    if (h <= 3) Checks.Assert(!World3D.IsSolid(door + 1, F - h, World3D.HomeZ + z), "blocked in front of the door");
                }
        }
        Layers(false);
        for (int row = 0; row < 3; row++)
        {
            SyntheticWorld.Set(door, F - 3 + row, TileID.OpenDoor, 0, row * 18);
            SyntheticWorld.Set(door + 1, F - 3 + row, TileID.OpenDoor, 18, row * 18);
        }
        Layers(true);
    }

    private static ushort[] Bulk()
    {
        int depth = World3D.Depth;
        var cells = new ushort[87 * 69 * depth];
        World3D.FillVoxels(X - 58, F - 36, 87, 69, cells);
        int i = 0;
        for (int y = F - 36; y <= Surface; y++)
            for (int x = X - 58; x <= X + 28; x++)
                for (int z = 0; z < depth; z++)
                {
                    int expected = World3D.TryGetTileType(x, y, z, out ushort type) ||
                        World3D.TryGetPlatformType(x, y, z, out type) ? type + 1 : 0;
                    Checks.Assert(cells[i++] == expected, "point/bulk mismatch");
                }
        return cells;
    }

    private static void CheckEdits()
    {
        Bulk();
        int z = World3D.HomeZ;
        Checks.Assert(World3D.MineBlock(X, F - 11, z - 4) &&
            World3D.MineBlock(X + 2, F - 3, z - 37) &&
            World3D.PlaceBlock(X + 5, F - 2, z - 9, TileID.Stone) &&
            World3D.MineBlock(X, F, z), "entrance edits");
        var before = Bulk();
        var tag = new TagCompound();
        DungeonEntrance3D.Save(tag);
        Checks.Assert(tag.ContainsKey("dungeonEntrance4"), "missing snapshot");
        World3D.ExportOverrides(out var xs, out var ys, out var zs, out var vals);
        World3D.Reset();
        DungeonEntrance3D.Load(tag);
        World3D.ImportOverrides(xs, ys, zs, vals);
        Checks.Assert(before.AsSpan().SequenceEqual(Bulk()), "entrance changed on reload");
    }

    // Coordinates relative to the Old Man. Mirror the entire profile,
    // including the off-center stair, doorway and descending shaft.
    internal static void Build(ushort brick = TileID.BlueDungeonBrick, ushort wall = WallID.BlueDungeonUnsafe,
        int sign = 1, bool flat = false)
    {
        Main.worldSurface = Surface;
        Main.dungeonX = X;
        Main.dungeonY = F - 3;
        for (int dx = -97; dx <= 97; dx++)
        {
            int x = X + dx * sign, ground = flat ? F : F + 7;
            for (int y = F - 96; y <= Surface + 5; y++)
            {
                int h = F - y;
                SyntheticWorld.Clear(x, y);
                SyntheticWorld.Wall(x, y, 0);
                if (y >= ground) SyntheticWorld.Set(x, y, y == ground ? TileID.Grass : TileID.Dirt);
                if (dx < -57 || dx > 27) continue;
                if (dx is >= -39 and <= -31 && h <= 0)
                {
                    SyntheticWorld.Clear(x, y);
                    SyntheticWorld.Wall(x, y, wall);
                    if (dx is -39 or -31) SyntheticWorld.Set(x, y, brick);
                    else if (h == -8) SyntheticWorld.Set(x, y, TileID.Platforms);
                    continue;
                }
                if (h <= 0)
                {
                    if (h >= -7 && h <= Math.Min(0, 21 - dx)) SyntheticWorld.Set(x, y, brick);
                    continue;
                }
                if (dx <= -20)
                {
                    int roof = dx <= -51 ? 34 : dx >= -26 ? 35 :
                        dx is >= -47 and <= -44 or >= -38 and <= -35 ? 32 : 30;
                    if (h > roof) continue;
                    SyntheticWorld.Wall(x, y, wall);
                    if (h >= 24 || dx <= -54 || dx >= -23 && h > 3) SyntheticWorld.Set(x, y, brick);
                }
                else if (dx <= 21)
                {
                    int roof = dx >= 17 ? 17 : (dx + 19) % 6 < 3 ? 14 : 13;
                    if (h >= 11 && h <= roof) SyntheticWorld.Set(x, y, brick);
                    if (h <= 10 && dx >= -17 && (dx + 17) % 9 < 4) SyntheticWorld.Wall(x, y, wall);
                }
            }
        }
        World3D.Reset();
    }
}
