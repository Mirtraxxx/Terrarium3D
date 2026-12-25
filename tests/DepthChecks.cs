using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader.IO;

namespace Terrarium3D.Tests;

// Depth-varied caves: the rules against today's, the player's edits, and chests.
public static class DepthChecks
{
    private const int W = SyntheticWorld.Width, H = SyntheticWorld.Height;

    // Natural caves (not rooms) in three rocks, each with a chest on its floor.
    private static readonly (string Name, int X, int Y, ushort Rock, ushort Skin, ushort Wall)[] Caves =
    {
        ("jungle", 40, 200, TileID.Mud, TileID.JungleGrass, WallID.MudUnsafe),
        ("ice", 180, 200, TileID.IceBlock, TileID.IceBlock, WallID.IceUnsafe),
        ("stone", 340, 200, TileID.Stone, TileID.Stone, WallID.CaveUnsafe),
        ("stone2", 340, 240, TileID.Stone, TileID.Stone, WallID.CaveUnsafe),
        ("jungle2", 40, 250, TileID.Mud, TileID.JungleGrass, WallID.JungleUnsafe),
        ("stone3", 180, 250, TileID.Stone, TileID.Stone, WallID.CaveUnsafe),
    };

    // Each cave is 50 x 24 of rock with a hollow whose floor is at Y + 16.
    private static void Build()
    {
        SyntheticWorld.Build();
        foreach (var c in Caves)
        {
            for (int x = c.X; x < c.X + 50; x++)
                for (int y = c.Y; y < c.Y + 24; y++)
                {
                    SyntheticWorld.Set(x, y, c.Rock);
                    SyntheticWorld.Wall(x, y, c.Wall);
                }
            for (int x = c.X + 8; x < c.X + 42; x++)
            {
                int top = c.Y + 6 + Math.Abs(x - c.X - 25) / 5;
                for (int y = top; y < c.Y + 16; y++)
                    SyntheticWorld.Clear(x, y);
                SyntheticWorld.Set(x, top - 1, c.Skin);
                SyntheticWorld.Set(x, c.Y + 16, c.Skin);
            }
            Chest(c.X + 25, c.Y + 14);
        }
        World3D.Reset();
        RefWorld3D.Reset();
    }

    private static void Chest(int ax, int ay)
    {
        for (int col = 0; col < 2; col++)
            for (int row = 0; row < 2; row++)
                SyntheticWorld.Set(ax + col, ay + row, TileID.Containers, col * 18, row * 18);
    }

    private static ushort[] Fill()
    {
        var cells = new ushort[W * H * World3D.Depth];
        World3D.FillVoxels(0, 0, W, H, cells);
        return cells;
    }

    private static bool Solid(int cell) => cell != 0 && Main.tileSolid[cell - 1] && !Main.tileSolidTop[cell - 1];

    private static bool Ore(int cell) => cell != 0
        && (cell - 1 < TileID.Sets.Ore.Length && TileID.Sets.Ore[cell - 1] || cell - 1 is >= 63 and <= 68);

    // Solid voxels cut off from the biggest body of solid: all, and underground.
    private static (long All, long Underground) Floating(ushort[] c)
    {
        int d = World3D.Depth;
        var seen = new bool[c.Length];
        var queue = new int[c.Length];
        long all = 0, under = 0, biggest = 0, biggestUnder = 0;
        for (int start = 0; start < c.Length; start++)
        {
            if (seen[start] || !Solid(c[start])) continue;
            int head = 0, tail = 0, deep = 0;
            queue[tail++] = start;
            seen[start] = true;
            while (head < tail)
            {
                int i = queue[head++], z = i % d, x = i / d % W, y = i / d / W;
                if (y >= (int)Main.worldSurface + 12) deep++;
                void Visit(int j) { if (!seen[j] && Solid(c[j])) { seen[j] = true; queue[tail++] = j; } }
                if (z > 0) Visit(i - 1);
                if (z < d - 1) Visit(i + 1);
                if (x > 0) Visit(i - d);
                if (x < W - 1) Visit(i + d);
                if (y > 0) Visit(i - W * d);
                if (y < H - 1) Visit(i + W * d);
            }
            all += tail;
            under += deep;
            if (tail > biggest) (biggest, biggestUnder) = (tail, deep);
        }
        return (all - biggest, under - biggestUnder);
    }

    // The change against the rules without depth variety, over a whole world.
    public static void Rules()
    {
        Build();
        int depth = World3D.Depth, home = World3D.HomeZ, surface = (int)Main.worldSurface;
        ushort[] now = Fill();
        var before = new ushort[now.Length];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
                for (int z = 0; z < depth; z++)
                    before[(y * W + x) * depth + z] = RefWorld3D.Today(x, y, z);

        long flat = 0, oreBefore = 0, oreNow = 0, bare = 0, grass = 0;
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                if (Main.tile[x, y].HasTile && Ore(Main.tile[x, y].TileType + 1)) flat++;
                bool wet = false;
                for (int dx = -1; dx <= 1; dx++)
                    for (int dy = -1; dy <= 1; dy++)
                        wet |= x + dx >= 0 && x + dx < W && y + dy >= 0 && y + dy < H
                            && Main.tile[x + dx, y + dy].LiquidAmount > 0;
                for (int z = 0; z < depth; z++)
                {
                    int i = (y * W + x) * depth + z;
                    int a = before[i], b = now[i];
                    if (Ore(a)) oreBefore++;
                    if (Ore(b)) oreNow++;
                    Checks.Assert(Math.Abs(z - home) > 1 || a == b || a == 0 && PropAndTerrainChecks.InTree(x, y, z), // the mother tree is round
                        $"HomeZ +/- 1 changed at {x},{y},{z}: {a} -> {b}");
                    Checks.Assert(!(wet && Solid(a) && !Solid(b)), $"opened next to liquid at {x},{y},{z}");
                    Checks.Assert(y < surface || z != 0 && z != depth - 1 || !Solid(a) || Solid(b),
                        $"hole in the glass at {x},{y},{z}");
                }
            }
        var (floatBefore, underBefore) = Floating(before);
        var (floatNow, underNow) = Floating(now);
        Console.WriteLine($"  ore: {flat} tiles in 2D, {oreBefore} voxels before, {oreNow} now ({(double)oreNow / flat:F1}x); "
            + $"floating: {floatBefore} before, {floatNow} now (underground {underBefore} / {underNow})");
        Checks.Assert(oreNow <= oreBefore && oreNow < flat * 16, $"too much ore: {oreNow}");
        Checks.Assert(floatNow <= floatBefore && underNow <= underBefore, "more floating blocks than before");

        // Jungle mud open to the air off the middle carries grass.
        foreach (var c in Caves.Where(c => c.Rock == TileID.Mud))
            for (int y = c.Y; y < c.Y + 24; y++)
                for (int x = c.X; x < c.X + 50; x++)
                    for (int z = 1; z < depth - 1; z++)
                    {
                        if (Math.Abs(z - home) < 2) continue;
                        int i = (y * W + x) * depth + z;
                        if (now[i] != TileID.Mud + 1 && now[i] != TileID.JungleGrass + 1) continue;
                        bool open = !Solid(now[i - 1]) || !Solid(now[i + 1]) || !Solid(now[i - depth])
                            || !Solid(now[i + depth]) || !Solid(now[i - W * depth]) || !Solid(now[i + W * depth]);
                        if (!open) continue;
                        if (now[i] == TileID.Mud + 1) bare++; else grass++;
                    }
        Checks.Assert(bare == 0 && grass > 1000, $"jungle faces: {bare} bare mud, {grass} grass");

        // A single query agrees with the filled region, grass included.
        var rng = new Random(3);
        for (int n = 0; n < 100_000; n++)
        {
            int x = rng.Next(30, 100), y = rng.Next(195, 280), z = rng.Next(depth);
            int cell = now[(y * W + x) * depth + z];
            bool has = World3D.TryGetTileType(x, y, z, out ushort type)
                || World3D.TryGetPlatformType(x, y, z, out type);
            Checks.Assert((has ? type + 1 : 0) == cell, $"query at {x},{y},{z}: {(has ? type + 1 : 0)} != {cell}");
        }
    }

    // Dig from the middle into a deep cave, build a room off the middle, edit the
    // middle beside it, save and reload: nothing but the edited voxels changes.
    public static void Edits()
    {
        Build();
        int depth = World3D.Depth, home = World3D.HomeZ;
        ushort[] before = Fill();
        var mined = new HashSet<(int, int, int)>();
        var placed = new Dictionary<(int, int, int), ushort>();
        void Mine(int x, int y, int z)
        {
            if (World3D.MineBlock(x, y, z) || World3D.MinePlatform(x, y, z))
            {
                mined.Add((x, y, z));
                placed.Remove((x, y, z));
            }
        }
        void Place(int x, int y, int z, ushort type)
        {
            if (World3D.PlaceBlock(x, y, z, type))
                placed[(x, y, z)] = type;
        }

        var cave = Caves[0];
        int floor = cave.Y + 16, shaft = cave.X + 4;
        for (int y = cave.Y - 6; y < floor; y++)
            Mine(shaft, y, home);
        for (int x = shaft; x < cave.X + 14; x++)
            for (int y = floor - 3; y < floor; y++)
                for (int z = home; z <= home + 14; z++)
                    Mine(x, y, z);

        // A small room off the middle, with a torch and a chest.
        int x0 = cave.X + 9, x1 = x0 + 6, y0 = floor - 5, z0 = home + 8, z1 = home + 13;
        for (int x = x0; x <= x1; x++)
            for (int y = y0; y < floor; y++)
                for (int z = z0; z <= z1; z++)
                {
                    bool shell = x == x0 || x == x1 || y == y0 || z == z0 || z == z1;
                    if (shell) Place(x, y, z, TileID.WoodBlock);
                    else Mine(x, y, z);
                }
        Checks.Assert(World3D.PlaceProp(x0 + 2, floor - 2, z0 + 2, TileID.Torches), "torch not placed");
        Checks.Assert(World3D.PlaceProp(x0 + 3, floor - 1, z0 + 2, TileID.Containers), "chest not placed");

        // The middle layer beside it: mined and built in 3D, and by the game.
        for (int x = x0 - 2; x <= x1 + 2; x++)
        {
            Mine(x, floor, home);
            Mine(x, floor + 1, home);
            Place(x, floor - 1, home, TileID.Stone);
            SyntheticWorld.Clear(x, y0 - 3);
            World3D.NotifyExternalTileEdit(x, y0 - 3);
            SyntheticWorld.Set(x, y0 - 6, TileID.Dirt);
            SyntheticWorld.Wall(x, y0 - 6, WallID.Wood);
            SyntheticWorld.Wall(x, floor - 2, WallID.Stone);
        }
        SyntheticWorld.Pool(x0, y0 - 2, x1, y0 - 2, LiquidID.Water);
        Chest(x1 + 4, floor - 2);
        World3D.NotifyExternalTileEdits(x0 - 2, y0 - 6, x1 + 6, floor + 1);

        var system = new TerrariumSystem();
        ushort[] edited = Fill();
        var tag = new TagCompound();
        system.SaveWorldData(tag);
        World3D.Reset();
        system.LoadWorldData(tag);
        ushort[] loaded = Fill();
        int bytes = tag.GetCompound("natural").GetByteArray("cells").Length;
        Console.WriteLine($"  {mined.Count} voxels mined, {placed.Count} placed; original tiles saved: {bytes} bytes");

        int wrong = 0;
        string first = null;
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
                for (int z = 0; z < depth; z++)
                {
                    int i = (y * W + x) * depth + z;
                    Checks.Assert(edited[i] == loaded[i], $"reload changed {x},{y},{z}: {edited[i]} -> {loaded[i]}");
                    // What the game did to the middle layer shows exactly as it is.
                    Tile t = Main.tile[x, y];
                    int expected = placed.TryGetValue((x, y, z), out ushort type) ? type + 1
                        : mined.Contains((x, y, z)) ? 0
                        : z == home && !Natural3D.Unchanged(x, y) ? t.HasTile && Main.tileSolid[t.TileType] ? t.TileType + 1 : 0
                        : before[i];
                    bool prop = z == z0 + 2 && (x == x0 + 2 && y == floor - 2 || x == x0 + 3 && y == floor - 1);
                    if (loaded[i] == expected || prop) continue;
                    wrong++;
                    first ??= $"{x},{y},{z} (home {home}): expected {expected}, got {loaded[i]}";
                }
        Checks.Assert(wrong == 0, $"{wrong} voxels changed that nobody edited, first {first}");

        // Load order: single columns and reversed chunks see the same world.
        var cells = new ushort[18 * 34 * depth];
        foreach (var (tx, ty) in new[] { (cave.X + 20, cave.Y), (cave.X - 2, cave.Y - 8), (0, 0) })
        {
            World3D.Reset();
            system.LoadWorldData(tag);
            World3D.FillVoxels(tx, ty, 18, 34, cells);
            for (int i = 0; i < cells.Length; i++)
            {
                int x = tx + i / depth % 18, y = ty + i / depth / 18, z = i % depth;
                Checks.Assert(cells[i] == loaded[(y * W + x) * depth + z], $"order changed {x},{y},{z}");
            }
        }
    }

    // One tile of ore in a lawn, and a vein's tip under it, stay a small vein in depth.
    public static void SurfaceOre()
    {
        SyntheticWorld.Build();
        for (int x = 190; x <= 210; x++)
            for (int y = 60; y < 108; y++)
            {
                SyntheticWorld.Clear(x, y);
                SyntheticWorld.Wall(x, y, 0);
            }
        SyntheticWorld.Fill(190, 108, 210, 108, TileID.Grass);
        SyntheticWorld.Fill(190, 109, 210, 118, TileID.Dirt);
        SyntheticWorld.Set(200, 108, TileID.Iron);
        SyntheticWorld.Set(200, 109, TileID.Iron);
        World3D.Reset();
        int home = World3D.HomeZ, ore = 0, lawn = 0;
        for (int z = 0; z < World3D.Depth; z++)
        {
            Checks.Assert(World3D.TryGetTileType(200, 108, z, out ushort type) & World3D.TryGetTileType(201, 108, z, out ushort beside),
                $"hole in the lawn at depth {z}");
            if (type == TileID.Iron) ore++;
            else if (type == beside) lawn++;
            Checks.Assert(type == TileID.Iron || type == beside, $"depth {z}: tile {type} beside {beside}");
        }
        Console.WriteLine($"  {ore} layers of ore, {lawn} of lawn");
        Checks.Assert(World3D.TryGetTileType(200, 108, home, out ushort middle) && middle == TileID.Iron, "the middle lost its ore");
        Checks.Assert(ore <= 24, $"ore on {ore} of {World3D.Depth} layers");
    }

    // Ground that reaches as high as the sky islands is still ground.
    public static void HighHill()
    {
        SyntheticWorld.Build();
        const int middle = 120, peak = 18;
        for (int x = middle - 70; x <= middle + 70; x++)
        {
            int top = peak + Math.Abs(x - middle) * 5 / 4;
            for (int y = 0; y < 118; y++)
            {
                SyntheticWorld.Clear(x, y);
                SyntheticWorld.Wall(x, y, 0);
            }
            SyntheticWorld.Fill(x, top, x, 118, TileID.Mud);
            SyntheticWorld.Set(x, top, TileID.JungleGrass);
        }
        World3D.Reset();
        foreach (int y in new[] { peak, 24, 32, 40, 44, 50 })
            for (int z = 0; z < World3D.Depth; z++)
                Checks.Assert(World3D.IsSolid(middle, y, z), $"the hill has no ground at row {y}, layer {z}");
        Checks.Assert(!World3D.IsSolid(middle, 2, World3D.HomeZ + 20), "the sky above it is not open");
    }

    public static void CabinWalls()
    {
        SyntheticWorld.Build();
        SyntheticWorld.Fill(80, 175, 130, 215, TileID.Stone);
        SyntheticWorld.Room(90, 180, 110, 190, TileID.WoodBlock, WallID.Planked);
        for (int x = 91; x <= 101; x++)
            SyntheticWorld.Set(x, 185, TileID.Platforms);
        for (int i = 0; i < 4; i++)
            SyntheticWorld.Set(104 + i % 2, 188 + i / 2, TileID.Containers, i % 2 * 18, i / 2 * 18);
        for (int i = 0; i < 9; i++) // holes in the wall, one of them across the platforms
        {
            SyntheticWorld.Wall(97 + i % 3, 184 + i / 3, 0);
            SyntheticWorld.Wall(106 + i % 3, 181 + i / 3, 0);
        }
        // A cave with a platform across it.
        for (int x = 85; x <= 120; x++)
            for (int y = 198; y <= 210; y++)
                SyntheticWorld.Clear(x, y);
        for (int x = 85; x <= 120; x++)
            SyntheticWorld.Set(x, 204, TileID.Platforms);
        World3D.Reset();
        for (int z = 0; z < World3D.Depth; z++)
        {
            bool inside = z > World3D.RoomZMin && z < World3D.RoomZMax;
            for (int x = 91; x <= 109; x++)
                for (int y = 181; y <= 189; y++)
                {
                    bool solid = World3D.TryGetTileType(x, y, z, out ushort type);
                    if (z < World3D.RoomZMin || z > World3D.RoomZMax)
                        Checks.Assert(solid && type == TileID.WoodBlock && !World3D.IsPlatform(x, y, z), $"cabin open or patched at {x},{y},{z}: {(solid ? type : -1)}");
                    else if (inside)
                        Checks.Assert(!solid && World3D.IsPlatform(x, y, z) == (y == 185 && x <= 101), $"cabin room changed at {x},{y},{z}");
                }
        }
        int home = World3D.HomeZ, last = World3D.Depth - 1;
        Checks.Assert(World3D.IsPlatform(100, 204, home + 3) && !World3D.IsPlatform(100, 204, last) && !World3D.IsPlatform(100, 204, 0),
            "the cave's platform runs through the rock behind the cave");
    }

    public static void Chests()
    {
        // Opening a chest lists recipes, which needs loaders a headless run may lack.
        using var recipes = new Hook(typeof(Recipe).GetMethod("FindRecipes"), new Action<Action<bool>, bool>((_, _) => { }));
        Build();
        int home = World3D.HomeZ;
        float Z(int x, int y) => World3D.GetPropZ(x, y, TileID.Containers);
        Fill(); // the world is remembered from here on
        var moved = new List<(int X, int Y, float Z)>();
        foreach (var c in Caves)
        {
            int ax = c.X + 25, ay = c.Y + 14;
            float z = Z(ax, ay);
            Checks.Assert(z == Z(ax + 1, ay) && z == Z(ax, ay + 1) && z == Z(ax + 1, ay + 1),
                $"{c.Name}: the four chest tiles disagree");
            Checks.Assert(Math.Abs(z - home - 0.5f) >= 6, $"{c.Name}: chest not moved (z {z})");
            moved.Add((ax, ay, z));
        }
        foreach (var (ax, ay, z) in moved)
        {
            int iz = (int)z;
            for (int dx = 0; dx < 2; dx++)
            {
                for (int dy = 0; dy < 2; dy++)
                    Checks.Assert(!World3D.IsSolid(ax + dx, ay + dy, iz), $"chest at {ax},{ay}: buried");
                Checks.Assert(World3D.IsSolid(ax + dx, ay + 2, iz), $"chest at {ax},{ay}: no floor");
            }
            OpenFrom(ax, ay, z);
        }

        // Editing beside a moved chest leaves it and its niche alone.
        var (mx, my, mz) = moved[0];
        foreach (int x in new[] { mx - 2, mx - 1, mx + 2, mx + 3 }) // a chest's own floor cannot be mined
            World3D.MineBlock(x, my + 2, home);
        World3D.PlaceBlock(mx - 1, my + 1, home, TileID.Stone);
        Checks.Assert(Z(mx, my) == mz && !World3D.IsSolid(mx, my, (int)mz), "editing moved a chest");

        // A chest somebody puts down stays on the middle layer, in a cave or a room.
        var cave = Caves[2];
        foreach (var (ax, ay) in new[] { (cave.X + 14, cave.Y + 14), (193, SyntheticWorld.GroundY(195) - 2) })
        {
            Chest(ax, ay);
            Checks.Assert(Z(ax, ay) == home + 0.5f && Z(ax + 1, ay + 1) == home + 0.5f, $"placed chest moved: {Z(ax, ay)}");
        }

        // Also where the world's own chest was taken away.
        var (ox, oy, _) = moved[1];
        bool fail = false, effect = false, noItem = false;
        new Natural3DTile().KillTile(ox + 1, oy + 1, TileID.Containers, ref fail, ref effect, ref noItem);
        Chest(ox, oy);
        Checks.Assert(Z(ox, oy) == home + 0.5f, $"replacement chest moved: {Z(ox, oy)}");

        // All of it survives a reload.
        var tag = new TagCompound();
        Natural3D.Save(tag);
        World3D.Reset();
        Natural3D.Load(tag);
        Checks.Assert(Z(mx, my) == mz, "moved chest changed after reload");
        Checks.Assert(Z(cave.X + 14, cave.Y + 14) == home + 0.5f && Z(ox, oy) == home + 0.5f,
            "placed chest moved after reload");
    }

    // Walks from the cave's middle layer to a spot in reach, then right-clicks.
    private static void OpenFrom(int ax, int ay, float z)
    {
        var seen = new HashSet<(int X, int Y, int Z)>();
        var queue = new Queue<(int X, int Y, int Z)>();
        // Two tiles tall, as the player is, and walking: up or down one at a time.
        bool Fits((int X, int Y, int Z) p) => !World3D.IsSolid(p.X, p.Y, p.Z) && !World3D.IsSolid(p.X, p.Y - 1, p.Z);
        var start = (X: ax - 5, Y: ay + 1, Z: World3D.HomeZ);
        Checks.Assert(Fits(start), $"chest at {ax},{ay}: no room at the start");
        queue.Enqueue(start);
        seen.Add(start);
        var eye = Vector3.Zero;
        var target = new Vector3(ax + 0.5f, -(ay + 0.5f), z);
        bool found = false;
        while (queue.Count > 0 && !found)
        {
            var p = queue.Dequeue();
            eye = new Vector3(p.X + 0.5f, -(p.Y - 0.5f), p.Z + 0.5f);
            if (Vector3.Distance(eye, target) < 4f && World3D.IsSolid(p.X, p.Y + 1, p.Z))
            {
                found = true;
                break;
            }
            foreach (var (dx, dz) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                for (int dy = -1; dy <= 1; dy++)
                {
                    var n = (X: p.X + dx, Y: p.Y + dy, Z: p.Z + dz);
                    if (Math.Abs(n.X - ax) < 12 && Math.Abs(n.Y - ay) < 6 && Fits(n) && seen.Add(n))
                        queue.Enqueue(n);
                }
        }
        Checks.Assert(found, $"chest at {ax},{ay}, z {z}: cannot be walked to from the middle");

        var chest = new Chest { x = ax, y = ay };
        chest.item = new Item[40];
        for (int i = 0; i < chest.item.Length; i++)
            chest.item[i] = new Item();
        chest.item[0].type = ItemID.GoldBar;
        chest.item[0].stack = 7;
        Main.chest[0] = chest;
        var interact = typeof(TerrariumSystem).GetMethod("TryInteractNearbyChestOrDoor",
            BindingFlags.NonPublic | BindingFlags.Instance);
        // The real OpenChest also drives gamepad UI, which has no state here.
        using var open = new Hook(typeof(Player).GetMethod("OpenChest"),
            new Action<Action<Player, int, int, int>, Player, int, int, int>((_, p, _, _, chest) => p.chest = chest));
        // Whichever of the four tiles is aimed at.
        for (int part = 0; part < 4; part++)
        {
            var aim = target + new Vector3(part % 2, -(part / 2), 0f);
            var player = new Player { chest = -1 };
            bool opened = (bool)interact.Invoke(new TerrariumSystem(),
                new object[] { player, eye, Vector3.Normalize(aim - eye) });
            Checks.Assert(opened && player.chest == 0, $"chest at {ax},{ay}, tile {part}: right-click did not open it");
        }
        Checks.Assert(Main.chest[0].item[0].stack == 7, "chest lost its items");
        Main.chest[0] = null;
    }
}
