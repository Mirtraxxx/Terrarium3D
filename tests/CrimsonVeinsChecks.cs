using System;
using System.Collections.Generic;
using Terraria;
using Terraria.ID;

namespace Terrarium3D.Tests;

// Underground Crimson veins in LandShape.Round: Home unchanged, tunnels stay
// clear of both glasses, every heart is reachable from the central chamber
// through open cells, and FillVoxels matches TryGetTileType / IsSolid.
internal static class CrimsonVeinsChecks
{
    private const int Width = 420, Height = 360, Surface = 110, Rock = 165;
    private const int MidX = 210, MidY = 210, MidR = 22;

    private static readonly (int X, int Y)[] Hearts =
    {
        (132, 232),
        (170, 272),
        (248, 272),
        (288, 228),
    };

    private static void Build()
    {
        SyntheticWorld.Build();
        Main.maxTilesX = Width;
        Main.maxTilesY = Height;
        Main.worldSurface = Surface;
        Main.rockLayer = Rock;
        Main.spawnTileX = 80;
        Main.spawnTileY = 85;
        Main.worldID = 551133;
        Main.tile = Headless.NewTilemap(Width + 1, Height + 1);

        for (int x = 0; x < Width; x++)
        {
            for (int y = 96; y < Height; y++)
            {
                Tile t = Main.tile[x, y];
                t.HasTile = true;
                t.TileType = y >= Rock ? TileID.Stone : TileID.Dirt;
                t.WallType = y >= Rock ? WallID.CaveUnsafe : WallID.DirtUnsafe;
            }
        }

        // Entrance tunnel from mouth down to the central chamber.
        CarveTunnel(180, 95, 198, 130, 6);
        CarveTunnel(198, 130, 226, 165, 6);
        CarveTunnel(226, 165, MidX, MidY, 7);

        // Big round central chamber.
        CarveBall(MidX, MidY, MidR);

        // Three finger tunnels radiating out, each ending in a small chamber with a Crimson Heart.
        foreach (var (hx, hy) in Hearts)
        {
            CarveTunnel(MidX, MidY, hx, hy, 5);
            CarveBall(hx, hy, 7);
            for (int dy = 0; dy < 2; dy++)
                for (int dx = 0; dx < 2; dx++)
                {
                    Tile ht = Main.tile[hx - 1 + dx, hy - 1 + dy];
                    ht.HasTile = true;
                    ht.TileType = TileID.ShadowOrbs;
                    ht.TileFrameX = (short)(36 + dx * 18);
                    ht.TileFrameY = (short)(dy * 18);
                    ht.WallType = WallID.CrimstoneUnsafe;
                }
        }
    }

    private static void CarveBall(int cx, int cy, int r)
    {
        int rim = r + 6;
        for (int y = cy - rim; y <= cy + rim; y++)
            for (int x = cx - rim; x <= cx + rim; x++)
            {
                if (x < 1 || x >= Width - 1 || y < 1 || y >= Height - 1) continue;
                int d2 = (x - cx) * (x - cx) + (y - cy) * (y - cy);
                Tile t = Main.tile[x, y];
                if (d2 <= r * r)
                {
                    t.HasTile = false;
                    t.WallType = WallID.CrimstoneUnsafe;
                }
                else if (d2 <= rim * rim && (t.HasTile || t.WallType != WallID.CrimstoneUnsafe))
                {
                    if (t.WallType != WallID.CrimstoneUnsafe)
                    {
                        t.HasTile = true;
                        t.TileType = TileID.Crimstone;
                    }
                }
            }
    }

    private static void CarveTunnel(int x0, int y0, int x1, int y1, int r)
    {
        int steps = Math.Max(1, (int)MathF.Ceiling(MathF.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0))));
        for (int i = 0; i <= steps; i++)
        {
            float f = i / (float)steps;
            CarveBall((int)MathF.Round(x0 + (x1 - x0) * f), (int)MathF.Round(y0 + (y1 - y0) * f), r);
        }
    }

    public static void Run()
    {
        LandShape was = Relief3D.Shape;
        try
        {
            Build();
            Relief3D.SetShape(LandShape.Stretched);
            World3D.Reset();

            int depth = World3D.Depth;
            const int x0 = 110, x1 = 315, y0 = Surface + 4, y1 = 295;

            // Snapshot Home layer under Stretched (plain 2D reference).
            var refHome = new int[(x1 - x0) * (y1 - y0)];
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    int hz = World3D.Home(x, y);
                    refHome[(y - y0) * (x1 - x0) + (x - x0)] =
                        World3D.TryGetTileType(x, y, hz, out ushort t) ? t + 1 : 0;
                }

            // Switch to Round so CrimsonVeins3D shapes the underground Crimson.
            Relief3D.SetShape(LandShape.Round);
            World3D.Reset();

            Checks.Assert(CrimsonVeins3D.RegionCount >= 1,
                "expected CrimsonVeins3D to detect the synthetic underground Crimson");

            // 1. Home layer unchanged across the entire Crimson box.
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    int hz = World3D.Home(x, y);
                    int got = World3D.TryGetTileType(x, y, hz, out ushort t) ? t + 1 : 0;
                    int want = refHome[(y - y0) * (x1 - x0) + (x - x0)];
                    Checks.Assert(got == want,
                        $"Home layer changed at ({x},{y},{hz}): got {got}, want {want}");
                }

            // 1b. Home changes by at most 1 between neighbouring tiles in x and in y across the
            //     underground region owned by CrimsonVeins3D (including the seam at Surface - Widen).
            int driftStart = Math.Max(0, Surface - Relief3D.Widen);
            for (int y = driftStart; y < Height; y++)
                for (int x = 0; x < Width; x++)
                {
                    int h = World3D.Home(x, y);
                    if (x + 1 < Width)
                        Checks.Assert(Math.Abs(World3D.Home(x + 1, y) - h) <= 1,
                            $"Home jumps by >1 between ({x},{y})={h} and ({x + 1},{y})={World3D.Home(x + 1, y)}");
                    if (y + 1 < Height)
                        Checks.Assert(Math.Abs(World3D.Home(x, y + 1) - h) <= 1,
                            $"Home jumps by >1 between ({x},{y})={h} and ({x},{y + 1})={World3D.Home(x, y + 1)}");
                }

            // 1c. Each heart's 4 tiles share one Home layer, and neighbouring fingers >= 45 tiles long
            //     end with hearts at least 40 layers apart.
            var ordered = new List<(int X, int Y, int Z, float Len, float Ang)>();
            foreach (var (hx, hy) in Hearts)
            {
                int z0 = World3D.Home(hx - 1, hy - 1);
                for (int dy = -1; dy <= 0; dy++)
                    for (int dx = -1; dx <= 0; dx++)
                    {
                        int zt = World3D.Home(hx + dx, hy + dy);
                        Checks.Assert(zt == z0,
                            $"Heart ({hx},{hy}) tile ({hx + dx},{hy + dy}) has Home {zt} != {z0}");
                    }
                float len = MathF.Sqrt((hx - MidX) * (hx - MidX) + (hy - MidY) * (hy - MidY));
                float ang = MathF.Atan2(hy - MidY, hx - MidX);
                ordered.Add((hx, hy, z0, len, ang));
            }
            ordered.Sort((a, b) => a.Ang.CompareTo(b.Ang));
            for (int k = 0; k < ordered.Count; k++)
            {
                var a = ordered[k];
                var b = ordered[(k + 1) % ordered.Count];
                if (a.Len >= 45f && b.Len >= 45f)
                    Checks.Assert(Math.Abs(a.Z - b.Z) >= 40,
                        $"Neighbouring hearts ({a.X},{a.Y}) z={a.Z} and ({b.X},{b.Y}) z={b.Z} are only {Math.Abs(a.Z - b.Z)} layers apart (expected >= 40)");
            }

            // 2. Drawn (FillVoxels) == walked on (TryGetTileType / IsSolid) and tunnels clear of both glasses.
            int bw = x1 - x0, bh = y1 - y0;
            var cells = new ushort[bw * bh * depth];
            World3D.FillVoxels(x0, y0, bw, bh, cells);
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    int row = ((y - y0) * bw + (x - x0)) * depth;
                    bool frontOpen = false, backOpen = false;
                    for (int z = 0; z < depth; z++)
                    {
                        int cell = cells[row + z];
                        bool solidApi = World3D.TryGetTileType(x, y, z, out ushort apiType);
                        bool isSolidApi = World3D.IsSolid(x, y, z);
                        Checks.Assert(solidApi == isSolidApi,
                            $"TryGetTileType != IsSolid at ({x},{y},{z})");
                        if (solidApi)
                            Checks.Assert(cell == apiType + 1,
                                $"FillVoxels != TryGetTileType at ({x},{y},{z}): {cell} vs {apiType + 1}");
                        else
                        {
                            int expected = cell == 0 ? 0 : cell - 1;
                            Checks.Assert(cell == 0 || Main.tileSolidTop[expected],
                                $"FillVoxels solid where TryGetTileType is open at ({x},{y},{z}): {cell}");
                        }
                        if (Natural3D.At(x, y).WallType == WallID.CrimstoneUnsafe && !solidApi)
                        {
                            if (z == 0) frontOpen = true;
                            if (z == depth - 1) backOpen = true;
                        }
                    }
                    Checks.Assert(!(frontOpen && backOpen),
                        $"Crimson tunnel touches both glasses at ({x},{y})");
                    Checks.Assert(!frontOpen && !backOpen,
                        $"Crimson tunnel air touches a glass wall at ({x},{y})");
                }

            // 3. From the big chamber every heart can be reached through open 3D cells.
            int startZ = World3D.Home(MidX, MidY);
            Checks.Assert(!World3D.IsSolid(MidX, MidY, startZ), "big chamber center is solid");
            var seen = new bool[bw * bh * depth];
            var q = new Queue<int>();
            int Pack(int x, int y, int z) => ((y - y0) * bw + (x - x0)) * depth + z;
            int start = Pack(MidX, MidY, startZ);
            seen[start] = true;
            q.Enqueue(start);
            while (q.Count > 0)
            {
                int i = q.Dequeue();
                int z = i % depth, x = x0 + (i / depth) % bw, y = y0 + i / depth / bw;
                void Visit(int nx, int ny, int nz)
                {
                    if (nx < x0 || nx >= x1 || ny < y0 || ny >= y1 || nz < 0 || nz >= depth) return;
                    int j = Pack(nx, ny, nz);
                    if (seen[j]) return;
                    int c = cells[j];
                    if (c != 0 && Main.tileSolid[c - 1] && !Main.tileSolidTop[c - 1]) return;
                    seen[j] = true;
                    q.Enqueue(j);
                }
                Visit(x - 1, y, z); Visit(x + 1, y, z);
                Visit(x, y - 1, z); Visit(x, y + 1, z);
                Visit(x, y, z - 1); Visit(x, y, z + 1);
            }
            foreach (var (hx, hy) in Hearts)
            {
                int hz = World3D.Home(hx, hy);
                Checks.Assert(seen[Pack(hx, hy, hz)],
                    $"heart at ({hx},{hy},{hz}) is not reachable from the big chamber through open cells");
            }
        }
        finally
        {
            Relief3D.SetShape(was);
            World3D.Reset();
        }
    }
}
