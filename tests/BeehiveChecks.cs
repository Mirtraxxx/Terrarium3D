using System;
using Terraria;
using Terraria.ID;

namespace Terrarium3D.Tests;

// Synthetic underground jungle hives (one standalone with an inner ledge and
// a water pool above it, plus two touching hives side by side). Asserts:
//   - Home layer stays identical to the 2D map (blocks and liquid);
//   - hive body is narrower at its ends than at its middle, and never touches both glasses;
//   - honey is supported below and on all four horizontal sides everywhere off HomeZ;
//   - drawn voxels (FillVoxels) agree with walked-on tiles (TryGetTileType / IsSolid).
public static class BeehiveChecks
{
    public static void Run()
    {
        SyntheticWorld.Build();
        Main.maxTilesX = 320;
        Main.maxTilesY = 300;
        Main.worldSurface = 100;
        Main.rockLayer = 130;
        Main.tile = Headless.NewTilemap(Main.maxTilesX + 1, Main.maxTilesY + 1);
        World3D.UnderworldLayerOverride = 280;
        try
        {
            // Solid jungle mud background underground.
            for (int x = 0; x < Main.maxTilesX; x++)
                for (int y = 100; y < 280; y++)
                {
                    Tile t = Main.tile[x, y];
                    t.HasTile = true;
                    t.TileType = TileID.Mud;
                    t.WallType = WallID.JungleUnsafe;
                }

            // Carve a jungle water pool sitting right above Hive A.
            for (int x = 58; x <= 82; x++)
                for (int y = 132; y <= 140; y++)
                {
                    Tile t = Main.tile[x, y];
                    t.HasTile = false;
                    t.LiquidType = LiquidID.Water;
                    t.LiquidAmount = 255;
                }

            // Hive A: standalone rounded hive with inner divider ridge, honey pool, and larva.
            PlaceHive(cx: 70, cy: 165, rx: 22, ry: 20, honeyRow: 173, larvaX: 60, larvaY: 168, addRidge: true);

            // Hives B & C: two hives touching side by side sharing a hive wall.
            PlaceHive(cx: 185, cy: 170, rx: 19, ry: 18, honeyRow: 177, larvaX: 182, larvaY: 174, addRidge: false);
            PlaceHive(cx: 221, cy: 174, rx: 18, ry: 17, honeyRow: 181, larvaX: 220, larvaY: 178, addRidge: false);

            World3D.Reset();
            int depth = World3D.Depth;
            Checks.Assert(depth >= 60, $"expected depth >= 60, got {depth}");

            var hives = Beehive3D.AllBuilt();
            Checks.Assert(hives.Count == 2, $"expected 2 components (standalone + touching pair), got {hives.Count}");

            int totalHoney = 0;
            foreach (var h in hives)
            {
                var box = h.Box;

                // 1) Home layer unchanged (blocks and liquid).
                for (int y = box.Top; y < box.Bottom; y++)
                    for (int x = box.Left; x < box.Right; x++)
                    {
                        int home = World3D.Home(x, y);
                        Tile t = Main.tile[x, y];
                        bool expectSolid = t.HasTile && Main.tileSolid[t.TileType] && !Main.tileSolidTop[t.TileType];
                        bool gotSolid = World3D.TryGetTileType(x, y, home, out ushort gotType);
                        Checks.Assert(gotSolid == expectSolid && (!expectSolid || gotType == t.TileType),
                            $"Home tile changed at ({x},{y},{home}): expect ({expectSolid},{t.TileType}) got ({gotSolid},{gotType})");

                        bool expectLiq = t.LiquidAmount > 0;
                        bool gotLiq = Liquid3D.TryGetFill(x, y, home, out int lt, out float fill) && fill > 0f;
                        if (expectLiq && !expectSolid)
                        {
                            Checks.Assert(gotLiq && lt == t.LiquidType,
                                $"Home liquid changed at ({x},{y},{home}): expect type {t.LiquidType} got ({gotLiq},{lt})");
                        }
                    }

                // 2) Narrower at ends than at middle, and never touching both glasses.
                bool touchFront = false, touchBack = false;
                int[] rowSpan = new int[box.Height];
                int[] colSpan = new int[box.Width];
                int minY = int.MaxValue, maxY = -1, minX = int.MaxValue, maxX = -1;
                for (int y = box.Top; y < box.Bottom; y++)
                    for (int x = box.Left; x < box.Right; x++)
                    {
                        int z0 = int.MaxValue, z1 = -1;
                        for (int z = 0; z < depth; z++)
                        {
                            if (z == World3D.Home(x, y)) continue;
                            if (World3D.TryGetTileType(x, y, z, out ushort ty) && ty == TileID.Hive)
                            {
                                if (z < z0) z0 = z;
                                if (z > z1) z1 = z;
                                if (z == 0) touchFront = true;
                                if (z == depth - 1) touchBack = true;
                            }
                        }
                        if (z1 >= z0)
                        {
                            if (y < minY) minY = y;
                            if (y > maxY) maxY = y;
                            if (x < minX) minX = x;
                            if (x > maxX) maxX = x;
                            int span = z1 - z0 + 1;
                            if (span > rowSpan[y - box.Y]) rowSpan[y - box.Y] = span;
                            if (span > colSpan[x - box.X]) colSpan[x - box.X] = span;
                        }
                    }
                Checks.Assert(!(touchFront && touchBack), "hive body touches both glasses");
                int midY = (minY + maxY) / 2, midX = (minX + maxX) / 2;
                int midRowSpan = rowSpan[midY - box.Y];
                int topSpan = rowSpan[minY - box.Y];
                int botSpan = rowSpan[maxY - box.Y];
                int midColSpan = colSpan[midX - box.X];
                int leftSpan = colSpan[minX - box.X];
                int rightSpan = colSpan[maxX - box.X];
                Checks.Assert(topSpan < midRowSpan && botSpan < midRowSpan,
                    $"hive not narrower at top/bottom: top={topSpan} mid={midRowSpan} bot={botSpan}");
                Checks.Assert(leftSpan < midColSpan && rightSpan < midColSpan,
                    $"hive not narrower at left/right: left={leftSpan} mid={midColSpan} right={rightSpan}");

                // 3) Honey supported everywhere (below and on all four horizontal sides).
                bool Supported(int x, int y, int z)
                    => World3D.IsSolid(x, y, z)
                       || (Liquid3D.TryGetFill(x, y, z, out int l2, out float f2) && l2 == LiquidID.Honey && f2 > 0f);
                int hiveHoney = 0;
                for (int y = box.Top; y < box.Bottom; y++)
                    for (int x = box.Left; x < box.Right; x++)
                        for (int z = 0; z < depth; z++)
                        {
                            if (z == World3D.Home(x, y)) continue;
                            if (!Liquid3D.TryGetFill(x, y, z, out int lt, out float fill) || lt != LiquidID.Honey || fill <= 0f)
                                continue;
                            hiveHoney++;
                            Checks.Assert(
                                Supported(x, y + 1, z)
                                && Supported(x - 1, y, z) && Supported(x + 1, y, z)
                                && Supported(x, y, z - 1) && Supported(x, y, z + 1),
                                $"unsupported honey at ({x},{y},{z})");
                        }
                Checks.Assert(hiveHoney > 50, $"expected substantial 3D honey in hive, got {hiveHoney}");
                totalHoney += hiveHoney;

                // 4) Drawn (FillVoxels) == walked on (TryGetTileType / IsSolid).
                var cells = new ushort[box.Width * box.Height * depth];
                World3D.FillVoxels(box.X, box.Y, box.Width, box.Height, cells);
                for (int y = box.Top; y < box.Bottom; y++)
                    for (int x = box.Left; x < box.Right; x++)
                    {
                        int baseIdx = ((y - box.Y) * box.Width + (x - box.X)) * depth;
                        for (int z = 0; z < depth; z++)
                        {
                            bool solid = World3D.TryGetTileType(x, y, z, out ushort tType);
                            bool isSolid = World3D.IsSolid(x, y, z);
                            ushort drawn = cells[baseIdx + z];
                            Checks.Assert(solid == isSolid,
                                $"TryGetTileType vs IsSolid mismatch at ({x},{y},{z})");
                            if (solid)
                                Checks.Assert(drawn == (ushort)(tType + 1),
                                    $"FillVoxels mismatch at ({x},{y},{z}): drawn={drawn} walked={tType + 1}");
                            else if (drawn != 0)
                            {
                                ushort dt = (ushort)(drawn - 1);
                                Checks.Assert(dt < Main.tileSolidTop.Length && Main.tileSolidTop[dt],
                                    $"FillVoxels drew non-platform solid {dt} at open cell ({x},{y},{z})");
                            }
                        }
                    }
            }
            Console.WriteLine($"  hives={hives.Count} honeyVoxels={totalHoney}");
        }
        finally
        {
            World3D.UnderworldLayerOverride = null;
            World3D.Reset();
        }
    }

    private static void PlaceHive(int cx, int cy, int rx, int ry, int honeyRow, int larvaX, int larvaY, bool addRidge)
    {
        for (int y = cy - ry; y <= cy + ry; y++)
            for (int x = cx - rx; x <= cx + rx; x++)
            {
                float dx = (x - cx) / (float)rx;
                float dy = (y - cy) / (float)ry;
                float r2 = dx * dx + dy * dy;
                if (r2 > 1f) continue;

                Tile t = Main.tile[x, y];
                t.WallType = WallID.HiveUnsafe;
                bool shell = r2 > 0.56f;
                if (shell)
                {
                    t.HasTile = true;
                    t.TileType = TileID.Hive;
                    t.LiquidAmount = 0;
                }
                else
                {
                    t.HasTile = false;
                    if (y >= honeyRow)
                    {
                        t.LiquidType = LiquidID.Honey;
                        t.LiquidAmount = 255;
                    }
                    else
                    {
                        t.LiquidAmount = 0;
                    }
                }
            }

        if (addRidge)
        {
            for (int y = cy + 2; y <= cy + 16; y++)
                for (int x = cx; x <= cx + 2; x++)
                {
                    Tile t = Main.tile[x, y];
                    t.HasTile = true;
                    t.TileType = TileID.Hive;
                    t.LiquidAmount = 0;
                }
        }

        // 3-wide Hive pedestal + 3x3 Larva.
        for (int x = larvaX; x < larvaX + 3; x++)
        {
            Tile ped = Main.tile[x, larvaY + 3];
            ped.HasTile = true;
            ped.TileType = TileID.Hive;
            ped.LiquidAmount = 0;
            for (int y = larvaY; y < larvaY + 3; y++)
            {
                Tile l = Main.tile[x, y];
                l.HasTile = true;
                l.TileType = TileID.Larva;
                l.WallType = WallID.HiveUnsafe;
                l.LiquidAmount = 0;
            }
        }
    }
}
