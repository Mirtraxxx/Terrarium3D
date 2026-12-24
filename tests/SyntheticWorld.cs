using System;
using Terraria;
using Terraria.ID;

namespace Terrarium3D.Tests;

// Deterministic test world. SyntheticWorld.Build() initialises Terraria headlessly
// and (re)creates Main.tile from scratch, so it is also how you undo edits.
public static class SyntheticWorld
{
    public const int Width = 480, Height = 300, Surface = 120;

    // Named 18x34 regions (a 16x32 render chunk plus a border), top-left tile.
    public static readonly (string Name, int Tx, int Ty)[] Areas =
    {
        ("surface-hills-trees", 20, 88),
        ("shallow-caves", 66, 96),
        ("crimson-chasm", 130, 105),
        ("deep-caves", 90, 200),
        ("wood-cabin", 191, 84),
        ("dungeon-room", 224, 140),
        ("water-pool", 266, 96),
        ("lava-pool", 270, 236),
        ("living-tree", 311, 80),
        ("floating-island", 350, 26),
        ("clouds", 410, 24),
        ("solid-stone", 440, 250),
        ("open-sky", 120, 50),
    };

    // Ground row per column; flat under the cabin and the water pool.
    public static int GroundY(int x)
    {
        if (x >= 186 && x <= 212) return 108;
        if (x >= 262 && x <= 296) return 108;
        return (int)Math.Round(108 + 5 * Math.Sin(x * 0.045) + 2 * Math.Sin(x * 0.13));
    }

    public static void Build()
    {
        Headless.Init();
        Main.maxTilesX = Width;
        Main.maxTilesY = Height;
        Main.worldSurface = Surface;
        Main.rockLayer = 170;
        Main.spawnTileX = 240;
        Main.spawnTileY = 100;
        Main.worldID = 424242;
        Main.tile = Headless.NewTilemap(Width + 1, 601); // boss fixtures move hell down to 600
        var rng = new Random(12345);

        Terrain();
        DeepCaves(rng);
        Ores(rng);
        ShallowCaves();
        TreesAndPlants(rng);
        CrimsonChasm();
        Cabin();
        DungeonRoom();
        Pools();
        LivingTree();
        FloatingIsland();
        Clouds();
        Platforms();
    }

    // ---- reusable helpers ----

    public static void Set(int x, int y, ushort type, int frameX = 0, int frameY = 0)
    {
        if (x < 0 || x >= Width || y < 0 || y >= Height) return;
        Tile t = Main.tile[x, y];
        t.HasTile = true;
        t.TileType = type;
        t.TileFrameX = (short)frameX;
        t.TileFrameY = (short)frameY;
    }

    public static void Clear(int x, int y)
    {
        if (x < 0 || x >= Width || y < 0 || y >= Height) return;
        Tile t = Main.tile[x, y];
        t.HasTile = false;
    }

    public static void Wall(int x, int y, ushort wall)
    {
        if (x < 0 || x >= Width || y < 0 || y >= Height) return;
        Tile t = Main.tile[x, y];
        t.WallType = wall;
    }

    public static void Fill(int x0, int y0, int x1, int y1, ushort type)
    {
        for (int x = x0; x <= x1; x++)
            for (int y = y0; y <= y1; y++)
                Set(x, y, type);
    }

    // Hollow box: `shell` border, air and `wall` inside.
    public static void Room(int x0, int y0, int x1, int y1, ushort shell, ushort wall)
    {
        for (int x = x0; x <= x1; x++)
            for (int y = y0; y <= y1; y++)
            {
                if (x == x0 || x == x1 || y == y0 || y == y1) Set(x, y, shell);
                else { Clear(x, y); Wall(x, y, wall); }
            }
    }

    public static void Pool(int x0, int y0, int x1, int y1, int liquidId)
    {
        for (int x = x0; x <= x1; x++)
            for (int y = y0; y <= y1; y++)
            {
                Clear(x, y);
                Tile t = Main.tile[x, y];
                t.LiquidType = liquidId;
                t.LiquidAmount = 255;
            }
    }

    private static void Ellipse(int cx, int cy, int rx, int ry, ushort wall)
    {
        for (int x = cx - rx; x <= cx + rx; x++)
            for (int y = cy - ry; y <= cy + ry; y++)
            {
                double u = (x - cx) / (double)rx, v = (y - cy) / (double)ry;
                if (u * u + v * v > 1) continue;
                Clear(x, y);
                if (wall != 0) Wall(x, y, wall);
            }
    }

    // ---- content ----

    private static void Terrain()
    {
        for (int x = 0; x < Width; x++)
        {
            int g = GroundY(x);
            Set(x, g, TileID.Grass);
            for (int y = g + 1; y < Height; y++)
            {
                Set(x, y, y <= g + 12 ? TileID.Dirt : TileID.Stone);
                if (y > g + 2 && y <= g + 12) Wall(x, y, WallID.DirtUnsafe);
            }
        }
    }

    private static void DeepCaves(Random rng)
    {
        for (int i = 0; i < 90; i++)
        {
            int cx = rng.Next(8, Width - 8), cy = rng.Next(150, Height - 12);
            ushort wall = i % 3 == 0 ? WallID.Stone : i % 3 == 1 ? (ushort)0 : WallID.MudUnsafe;
            Ellipse(cx, cy, rng.Next(3, 11), rng.Next(2, 6), wall);
        }
        Ellipse(100, 215, 9, 5, WallID.Stone);
    }

    private static void Ores(Random rng)
    {
        ushort[] ores = { TileID.Copper, TileID.Iron, TileID.Gold, TileID.Demonite, TileID.Silver };
        for (int i = 0; i < 260; i++)
        {
            int cx = rng.Next(4, Width - 4), cy = rng.Next(135, Height - 4);
            for (int n = 0; n < 8; n++)
            {
                int x = cx + rng.Next(-2, 3), y = cy + rng.Next(-2, 3);
                if (Main.tile[x, y].HasTile) Set(x, y, ores[i % ores.Length]);
            }
        }
    }

    // Mouths open straight from the grass and worm downwards.
    private static void ShallowCaves()
    {
        foreach (int start in new[] { 72, 455 })
        {
            int x = start, y = GroundY(start);
            for (int i = 0; i < 34; i++)
            {
                Ellipse(x, y, 2, 2, i < 2 ? (ushort)0 : WallID.DirtUnsafe);
                x += i % 10 < 6 ? 1 : 0;
                y += i % 3 == 0 ? 0 : 1;
            }
            Ellipse(x, y, 7, 4, WallID.DirtUnsafe);
        }
    }

    private static void TreesAndPlants(Random rng)
    {
        for (int x = 6; x < Width - 6; x++)
        {
            if (x >= 125 && x <= 215 || x >= 260 && x <= 340) continue;
            int g = GroundY(x);
            if (!Main.tile[x, g].HasTile) continue;
            int roll = rng.Next(12);
            if (x % 11 == 3)
            {
                int h = rng.Next(7, 13);
                for (int y = g - h; y < g; y++) Set(x, y, TileID.Trees);
                if (x % 22 == 3)
                {
                    Set(x + 1, g - 1, TileID.Trees, 22, 132);
                    Set(x + 1, g - 2, TileID.Trees, 22, 132);
                }
            }
            else if (roll < 4 && !Main.tile[x, g - 1].HasTile)
                Set(x, g - 1, roll == 0 ? TileID.Plants2 : TileID.Plants, roll * 18);
            else if (roll == 4 && !Main.tile[x, g - 1].HasTile && GroundY(x + 1) == g)
                for (int col = 0; col < 2; col++)
                    for (int row = 0; row < 4; row++)
                        Set(x + col, g - 4 + row, TileID.Sunflower, col * 18, row * 18);
        }
    }

    private static void CrimsonChasm()
    {
        for (int y = 96; y < 225; y++)
        {
            int mid = 141 + (int)Math.Round(4 * Math.Sin(y * 0.07));
            int half = y < 130 ? 4 : 3;
            for (int x = mid - 12; x <= mid + 12; x++)
            {
                if (y < GroundY(x)) continue;
                int d = Math.Abs(x - mid);
                Set(x, y, y == GroundY(x) ? TileID.CrimsonGrass : TileID.Crimstone);
                if (d <= half + 3) Wall(x, y, WallID.CrimstoneUnsafe);
                if (d <= half) Clear(x, y);
            }
        }
        Set(141, 224, TileID.ShadowOrbs);
    }

    private static void Cabin()
    {
        int floor = GroundY(195);
        Room(190, floor - 14, 208, floor, TileID.WoodBlock, WallID.Wood);
        foreach (int x in new[] { 190, 208 })
            for (int y = floor - 3; y < floor; y++)
                Set(x, y, TileID.ClosedDoor, 0, (y - floor + 3) * 18);
        for (int x = 191; x <= 207; x++) Set(x, floor - 7, TileID.Platforms);
        for (int col = 0; col < 3; col++)
            for (int row = 0; row < 2; row++)
                Set(196 + col, floor - 2 + row, TileID.Tables, col * 18, row * 18);
        Set(195, floor - 1, TileID.Chairs);
        Set(199, floor - 1, TileID.Chairs);
        for (int col = 0; col < 2; col++)
            for (int row = 0; row < 2; row++)
                Set(202 + col, floor - 2 + row, TileID.Containers, col * 18, row * 18);
        Set(193, floor - 9, TileID.Torches);
        Set(205, floor - 1, TileID.Pots);
        Set(204, floor - 8, TileID.WorkBenches);
    }

    private static void DungeonRoom()
    {
        Room(220, 145, 250, 165, TileID.BlueDungeonBrick, WallID.BlueDungeonUnsafe);
        for (int y = 162; y < 165; y++) Set(220, y, TileID.ClosedDoor, 0, (y - 162) * 18);
        for (int x = 225; x <= 236; x++) Set(x, 156, TileID.Platforms);
        Set(230, 146, TileID.Banners);
        Set(240, 164, TileID.Pots);
        Set(243, 164, TileID.Containers);
        Set(246, 146, TileID.Chandeliers);
        Set(228, 164, TileID.Bookcases);
    }

    private static void Pools()
    {
        Pool(270, 108, 288, 113, LiquidID.Water);
        Ellipse(280, 248, 14, 8, WallID.Stone);
        Pool(268, 252, 292, 256, LiquidID.Lava);
        for (int x = 267; x <= 293; x++) Set(x, 257, TileID.Obsidian);
    }

    private static void LivingTree()
    {
        int g = GroundY(320);
        for (int y = g - 30; y <= g + 14; y++)
        {
            for (int x = 315; x <= 325; x++) Set(x, y, TileID.LivingWood);
            for (int x = 318; x <= 322; x++)
                if (y > g - 24 && y < g + 12) { Clear(x, y); Wall(x, y, WallID.LivingWoodUnsafe); }
        }
        for (int x = 303; x <= 337; x++)
            for (int y = g - 46; y <= g - 26; y++)
            {
                double u = (x - 320) / 17.0, v = (y - (g - 36)) / 10.0;
                if (u * u + v * v <= 1 && !Main.tile[x, y].HasTile) Set(x, y, TileID.LeafBlock);
            }
        Set(320, g + 11, TileID.Containers);
    }

    // Grass-topped island with cloud underside, a Sunplate house and a sky lake.
    private static void FloatingIsland()
    {
        for (int x = 340; x <= 384; x++)
        {
            int depth = (int)Math.Round(11 * Math.Sqrt(Math.Max(0, 1 - Math.Pow((x - 362) / 22.0, 2))));
            for (int y = 46; y <= 46 + depth; y++)
                Set(x, y, y == 46 ? TileID.Grass : y < 46 + depth - 3 ? TileID.Dirt : TileID.Cloud);
        }
        Room(350, 36, 366, 45, TileID.Sunplate, WallID.DiscWall);
        for (int y = 42; y < 45; y++) { Clear(350, y); Wall(350, y, WallID.DiscWall); }
        Pool(372, 46, 378, 48, LiquidID.Water);
        Set(358, 44, TileID.Containers);
        Set(343, 45, TileID.Plants);
        for (int y = 40; y < 46; y++) Set(381, y, TileID.Trees);
    }

    private static void Clouds()
    {
        foreach (var (cx, cy, rx) in new[] { (415, 36, 6), (430, 30, 4), (447, 52, 7), (405, 70, 5) })
            for (int x = cx - rx; x <= cx + rx; x++)
                for (int y = cy - 2; y <= cy + 2; y++)
                {
                    double u = (x - cx) / (double)rx, v = (y - cy) / 2.5;
                    if (u * u + v * v <= 1) Set(x, y, cx == 447 ? TileID.RainCloud : TileID.Cloud);
                }
    }

    private static void Platforms()
    {
        for (int x = 40; x <= 55; x++) if (!Main.tile[x, 94].HasTile) Set(x, 94, TileID.Platforms);
        for (int x = 92; x <= 108; x++) Set(x, 215, TileID.Platforms);
        for (int x = 96; x <= 104; x++) Set(x, 100, TileID.Rope);
    }
}
