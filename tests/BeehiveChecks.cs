using System;
using Terraria;
using Terraria.ID;

namespace Terrarium3D.Tests;

// Synthetic underground jungle hives (standalone with water above + inner dam,
// plus two touching hives side by side). Verifies:
//   - LandShape.Stretched leaves old hives untouched;
//   - Home layer stays identical to the 2D map (blocks, liquid, larva);
//   - hive body is narrower at its ends than at its middle, and never touches both glasses;
//   - honey is supported below and on all four horizontal sides everywhere off HomeZ;
//   - drawn voxels (FillVoxels) agree with walked-on tiles (TryGetTileType / IsSolid);
//   - entrance archway admits a 1x3 player walking in and back out (max step <= 5);
//   - mining a block holding back honey opens it and LiquidFlow3D flows honey through.
public static class BeehiveChecks
{
    public static void Run()
    {
        LandShape prevShape = Relief3D.Shape;
        SyntheticWorld.Build();
        // Digging a hive block can let a bee out.
        for (int i = 0; i < Main.npc.Length; i++)
            Main.npc[i] ??= new NPC { whoAmI = i };
        Main.maxTilesX = 320;
        Main.maxTilesY = 300;
        Main.worldSurface = 100;
        Main.rockLayer = 130;
        Main.tile = Headless.NewTilemap(Main.maxTilesX + 1, Main.maxTilesY + 1);
        World3D.UnderworldLayerOverride = 280;
        try
        {
            for (int x = 0; x < Main.maxTilesX; x++)
                for (int y = 100; y < 280; y++)
                {
                    Tile t = Main.tile[x, y];
                    t.HasTile = true;
                    t.TileType = TileID.Mud;
                    t.WallType = WallID.JungleUnsafe;
                }

            // Water pool right above Hive A.
            for (int x = 58; x <= 82; x++)
                for (int y = 132; y <= 140; y++)
                {
                    Tile t = Main.tile[x, y];
                    t.HasTile = false;
                    t.LiquidType = LiquidID.Water;
                    t.LiquidAmount = 255;
                }

            // Hive A: standalone with an inner ridge/dam separating two honey heights + larva.
            PlaceHive(cx: 70, cy: 165, rx: 22, ry: 20, honeyRow: 173, larvaX: 60, larvaY: 168, addRidge: true);
            // Raise the right side honey slightly so the ridge acts as a real dam.
            for (int x = 73; x <= 86; x++)
                for (int y = 171; y <= 173; y++)
                {
                    Tile t = Main.tile[x, y];
                    if (!t.HasTile)
                    {
                        t.LiquidType = LiquidID.Honey;
                        t.LiquidAmount = 255;
                    }
                }

            // Hives B & C: two hives touching side by side sharing a hive wall.
            PlaceHive(cx: 185, cy: 170, rx: 19, ry: 18, honeyRow: 177, larvaX: 182, larvaY: 174, addRidge: false);
            PlaceHive(cx: 221, cy: 174, rx: 18, ry: 17, honeyRow: 181, larvaX: 220, larvaY: 178, addRidge: false);

            // Stretched mode keeps the old hive untouched.
            Relief3D.SetShape(LandShape.Stretched);
            World3D.Reset();
            Checks.Assert(Beehive3D.AllBuilt().Count == 0, "Stretched mode must leave hives untouched");
            Checks.Assert(World3D.TryGetTileType(70, 145, 2, out ushort oldType) && oldType == TileID.Hive,
                "Stretched mode should still extrude 2D hive blocks");

            // Round mode builds the 3D hanging hives.
            Relief3D.SetShape(LandShape.Round);
            World3D.Reset();
            int depth = World3D.Depth;
            Checks.Assert(depth >= 60, $"expected depth >= 60, got {depth}");

            var hives = Beehive3D.AllBuilt();
            Checks.Assert(hives.Count == 2, $"expected 2 components (standalone + touching pair), got {hives.Count}");

            int totalHoney = 0;
            foreach (var h in hives)
            {
                var box = h.Box;

                // 1) Home layer unchanged (blocks, liquid, larva).
                for (int y = box.Top; y < box.Bottom; y++)
                    for (int x = box.Left; x < box.Right; x++)
                    {
                        int home = World3D.Home(x, y);
                        Tile t = Main.tile[x, y];
                        bool expectSolid = t.HasTile && Main.tileSolid[t.TileType] && !Main.tileSolidTop[t.TileType];
                        bool gotSolid = World3D.TryGetTileType(x, y, home, out ushort gotType);
                        Checks.Assert(gotSolid == expectSolid && (!expectSolid || gotType == t.TileType),
                            $"Home tile changed at ({x},{y},{home})");
                        if (t.LiquidAmount > 0 && !expectSolid)
                        {
                            bool gotLiq = Liquid3D.TryGetFill(x, y, home, out int lt, out float fill) && fill > 0f;
                            Checks.Assert(gotLiq && lt == t.LiquidType, $"Home liquid changed at ({x},{y},{home})");
                        }
                    }
                foreach (var (lx, ly) in h.Larvas)
                    Checks.Assert(Main.tile[lx, ly].HasTile && Main.tile[lx, ly].TileType == TileID.Larva,
                        $"Larva missing at ({lx},{ly})");

                // 2) Narrower at ends than at middle, and never touching both glasses.
                bool touchFront = false, touchBack = false;
                int[] rowSpan = new int[box.Height], colSpan = new int[box.Width];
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
                            if (y < minY) minY = y; if (y > maxY) maxY = y;
                            if (x < minX) minX = x; if (x > maxX) maxX = x;
                            int span = z1 - z0 + 1;
                            if (span > rowSpan[y - box.Y]) rowSpan[y - box.Y] = span;
                            if (span > colSpan[x - box.X]) colSpan[x - box.X] = span;
                        }
                    }
                Checks.Assert(!(touchFront && touchBack), "hive body touches both glasses");
                int midRowSpan = rowSpan[(minY + maxY) / 2 - box.Y];
                int midColSpan = colSpan[(minX + maxX) / 2 - box.X];
                Checks.Assert(rowSpan[minY - box.Y] < midRowSpan && rowSpan[maxY - box.Y] < midRowSpan,
                    "hive not narrower at top/bottom");
                Checks.Assert(colSpan[minX - box.X] < midColSpan && colSpan[maxX - box.X] < midColSpan,
                    "hive not narrower at left/right");

                // 3) Honey supported everywhere off HomeZ.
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
                Checks.Assert(hiveHoney > 50, $"expected substantial 3D honey, got {hiveHoney}");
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
                            Checks.Assert(solid == isSolid, $"TryGetTileType vs IsSolid mismatch at ({x},{y},{z})");
                            if (solid)
                                Checks.Assert(drawn == (ushort)(tType + 1), $"FillVoxels mismatch at ({x},{y},{z})");
                            else if (drawn != 0)
                            {
                                ushort dt = (ushort)(drawn - 1);
                                Checks.Assert(dt < Main.tileSolidTop.Length && Main.tileSolidTop[dt],
                                    $"FillVoxels drew non-platform solid {dt} at open cell ({x},{y},{z})");
                            }
                        }
                    }

                // 5) Entrance walkability: a 1x3 player fits all the way through the archway (in and out).
                VerifyEntranceWalk(h);
            }

            // 6) Dig-the-dam: mine a Hive block holding back honey on Hive A and confirm LiquidFlow3D flows it.
            VerifyDigDamAndFlow(hives[0]);

            Console.WriteLine($"  hives={hives.Count} honeyVoxels={totalHoney}");
        }
        finally
        {
            World3D.UnderworldLayerOverride = null;
            Relief3D.SetShape(prevShape);
            World3D.Reset();
        }
    }

    private static void VerifyEntranceWalk(Beehive3D.Hive h)
    {
        int outX = h.EntryX + h.EntrySide * 5;
        int inX = h.EntryX - h.EntrySide * 9;
        int z = h.EntryZ;
        bool Fits(int x, int feetY) => !World3D.IsSolid(x, feetY, z) && !World3D.IsSolid(x, feetY - 1, z) && !World3D.IsSolid(x, feetY - 2, z);
        int[] order = { 0, 1, -1, 2, -2, 3, -3, 4, -4 };

        void Walk(int fromX, int toX, string dir)
        {
            int step = fromX <= toX ? 1 : -1;
            int prevY = h.EntryY + 1;
            for (int x = fromX; ; x += step)
            {
                int foundY = -1;
                foreach (int dy in order)
                    if (Fits(x, prevY + dy)) { foundY = prevY + dy; break; }
                Checks.Assert(foundY >= 0 && Math.Abs(foundY - prevY) <= 5,
                    $"entrance blocked walking {dir} for 1x3 player at x={x}, prevY={prevY}, z={z}");
                prevY = foundY;
                if (x == toX) break;
            }
        }
        Walk(outX, inX, "in");
        Walk(inX, outX, "out");
    }

    private static void VerifyDigDamAndFlow(Beehive3D.Hive h)
    {
        var box = h.Box;
        int mineX = -1, mineY = -1, mineZ = -1;
        for (int y = box.Top; y < box.Bottom && mineX < 0; y++)
            for (int x = box.Left + 1; x < box.Right - 1 && mineX < 0; x++)
                for (int z = 2; z < h.Depth - 2; z++)
                {
                    if (z == World3D.Home(x, y)) continue;
                    if (!World3D.TryGetTileType(x, y, z, out ushort ty) || ty != TileID.Hive) continue;
                    bool honeyBeside = (Liquid3D.TryGetFill(x - 1, y, z, out int l1, out float f1) && l1 == LiquidID.Honey && f1 > 0.5f)
                        || (Liquid3D.TryGetFill(x + 1, y, z, out int l2, out float f2) && l2 == LiquidID.Honey && f2 > 0.5f);
                    if (honeyBeside) { mineX = x; mineY = y; mineZ = z; break; }
                }
        Checks.Assert(mineX >= 0, "could not find a Hive block bordering honey to mine");
        Checks.Assert(World3D.MineBlock(mineX, mineY, mineZ), $"failed to mine hive dam block at ({mineX},{mineY},{mineZ})");
        Checks.Assert(!World3D.IsSolid(mineX, mineY, mineZ), "mined hive dam block is still solid");
        for (int i = 0; i < 8; i++)
            LiquidFlow3D.Step();
        Checks.Assert(Liquid3D.TryGetFill(mineX, mineY, mineZ, out int lt, out float fill) && lt == LiquidID.Honey && fill > 0f,
            $"honey did not flow into mined dam cell ({mineX},{mineY},{mineZ})");
    }

    private static void PlaceHive(int cx, int cy, int rx, int ry, int honeyRow, int larvaX, int larvaY, bool addRidge)
    {
        for (int y = cy - ry; y <= cy + ry; y++)
            for (int x = cx - rx; x <= cx + rx; x++)
            {
                float dx = (x - cx) / (float)rx, dy = (y - cy) / (float)ry, r2 = dx * dx + dy * dy;
                if (r2 > 1f) continue;
                Tile t = Main.tile[x, y];
                t.WallType = WallID.HiveUnsafe;
                if (r2 > 0.56f) { t.HasTile = true; t.TileType = TileID.Hive; t.LiquidAmount = 0; }
                else { t.HasTile = false; t.LiquidType = LiquidID.Honey; t.LiquidAmount = y >= honeyRow ? (byte)255 : (byte)0; }
            }
        if (addRidge)
            for (int y = cy + 2; y <= cy + 16; y++)
                for (int x = cx; x <= cx + 2; x++)
                { Tile t = Main.tile[x, y]; t.HasTile = true; t.TileType = TileID.Hive; t.LiquidAmount = 0; }
        for (int x = larvaX; x < larvaX + 3; x++)
        {
            Tile ped = Main.tile[x, larvaY + 3];
            ped.HasTile = true; ped.TileType = TileID.Hive; ped.LiquidAmount = 0;
            for (int y = larvaY; y < larvaY + 3; y++)
            { Tile l = Main.tile[x, y]; l.HasTile = true; l.TileType = TileID.Larva; l.WallType = WallID.HiveUnsafe; l.LiquidAmount = 0; }
        }
    }
}
