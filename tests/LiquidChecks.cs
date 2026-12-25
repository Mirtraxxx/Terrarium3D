using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.ID;

namespace Terrarium3D.Tests;

// Liquid3D keeps column solidity between rebuilds. Every script step is rebuilt
// once incrementally and once from an empty cache; the vertices must be equal.
public static class LiquidChecks
{
    private const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public;

    private sealed record Step(string Kind, ulong Hash, int Count, double Ms, bool Skipped);

    public static void Incremental()
    {
        var cached = Run(fresh: false);
        var full = Run(fresh: true);
        Checks.Assert(cached.Count == full.Count, "script lengths differ");
        int liquid = 0, skipped = 0;
        for (int i = 0; i < full.Count; i++)
        {
            Checks.Assert(cached[i].Hash == full[i].Hash && cached[i].Count == full[i].Count,
                $"step {i} ({full[i].Kind}): cached {cached[i].Count} vertices, full {full[i].Count}");
            if (full[i].Count > 0) liquid++;
            // An edit the game would ignore must not have changed the picture.
            if (full[i].Skipped)
            {
                skipped++;
                Checks.Assert(full[i].Hash == full[i - 1].Hash, $"step {i} ({full[i].Kind}): skipped edit changed liquid");
            }
        }
        Checks.Assert(liquid > full.Count / 2, "the script barely saw any liquid");
        Console.WriteLine($"  {full.Count} steps equal, {liquid} with liquid, {skipped} edits skipped");
        LongRandomWalkWithEdits();
    }

    // Long random walk in both directions, far jumps, and digging/placing beside
    // ocean, waterfalls, jungle pools, sky water, and lava: incremental Prepare/Rebuild
    // must match a fresh full Rebuild bit-for-bit on every step.
    private static void LongRandomWalkWithEdits()
    {
        var cached = RunLongWalk(fresh: false);
        var full = RunLongWalk(fresh: true);
        Checks.Assert(cached.Count == full.Count, "long walk script lengths differ");
        int withLiquid = 0, withLava = 0;
        for (int i = 0; i < full.Count; i++)
        {
            Checks.Assert(cached[i].Hash == full[i].Hash && cached[i].Count == full[i].Count,
                $"long walk step {i} ({full[i].Kind}): cached {cached[i].Count} vertices, full {full[i].Count}");
            if (full[i].Count > 0) withLiquid++;
            if (full[i].Kind.Contains("lava")) withLava++;
        }
        Checks.Assert(withLiquid > full.Count * 3 / 4, $"long walk barely saw liquid ({withLiquid}/{full.Count})");
        Console.WriteLine($"  long walk: {full.Count} steps equal ({withLiquid} with liquid, {withLava} lava steps)");
    }

    private static List<Step> RunLongWalk(bool fresh)
    {
        const int W = 1200, H = 360, Surf = 110, Rock = 170, Under = 280;
        Headless.Init();
        Main.maxTilesX = W;
        Main.maxTilesY = H;
        Main.worldSurface = Surf;
        Main.rockLayer = Rock;
        Main.spawnTileX = W / 2;
        Main.spawnTileY = Surf - 10;
        Main.worldID = 987654;
        Main.tile = Headless.NewTilemap(W + 1, H + 1);
        Main.myPlayer = 0;
        Main.player[0] = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
        var fUnder = typeof(World3D).GetField("UnderworldLayerOverride", Any);
        var fTick = typeof(Main).GetField("_gameUpdateCount", Any);
        var fCx = typeof(Liquid3D).GetField("centerX", Any);
        var fCy = typeof(Liquid3D).GetField("centerY", Any);
        var mRebuild = typeof(Liquid3D).GetMethod("Rebuild", Any);
        object prevUnder = fUnder.GetValue(null);
        fUnder.SetValue(null, (int?)Under);
        uint tick = 1000;
        fTick.SetValue(null, tick);

        static void Fill(int x0, int y0, int x1, int y1, ushort type, ushort wall = WallID.None)
        {
            for (int x = x0; x <= x1; x++)
            for (int y = y0; y <= y1; y++)
            {
                Tile t = Main.tile[x, y];
                t.HasTile = true; t.TileType = type; t.WallType = wall; t.LiquidAmount = 0; t.IsHalfBlock = false;
            }
        }
        static void Clear(int x0, int y0, int x1, int y1)
        {
            for (int x = x0; x <= x1; x++)
            for (int y = y0; y <= y1; y++)
            {
                Tile t = Main.tile[x, y];
                t.HasTile = false; t.LiquidAmount = 0; t.IsHalfBlock = false;
            }
        }
        static void Pool(int x0, int y0, int x1, int y1, int lid, byte amt = 255)
        {
            for (int x = x0; x <= x1; x++)
            for (int y = y0; y <= y1; y++)
            {
                Tile t = Main.tile[x, y];
                t.HasTile = false; t.LiquidType = lid; t.LiquidAmount = amt;
            }
        }

        Fill(0, Surf, W - 1, H - 1, TileID.Dirt);
        Fill(0, Rock, W - 1, H - 1, TileID.Stone);
        Fill(0, Under - 4, W - 1, H - 1, TileID.Ash);
        // 1. Ocean on left (beach band Min(380, 1200/6) = 200)
        Fill(0, Surf - 4, 215, 165, TileID.Sand);
        for (int x = 0; x <= 195; x++)
        {
            int bed = x < 140 ? 142 : Surf - 4 + (195 - x) * 36 / 55;
            Clear(x, 0, x, bed - 1);
            Pool(x, Surf - 2, x, bed - 1, LiquidID.Water);
        }
        // 2. Waterfalls with half-brick lips + basins
        for (int x = 250; x <= 440; x += 38)
        {
            Fill(x, 90, x + 12, 102, TileID.Stone);
            Pool(x + 1, 91, x + 9, 99, LiquidID.Water);
            Tile lip = Main.tile[x + 10, 92];
            lip.HasTile = true; lip.TileType = TileID.Stone; lip.IsHalfBlock = true;
            Clear(x + 11, 90, x + 18, 122);
            Pool(x + 11, 118, x + 18, 122, LiquidID.Water);
        }
        // 3. Jungle mud + surface/underground pools
        Fill(480, Surf, 760, 220, TileID.Mud, WallID.JungleUnsafe);
        for (int x = 480; x <= 760; x++) Main.tile[x, Surf].TileType = TileID.JungleGrass;
        for (int p = 500; p <= 710; p += 55)
        {
            Pool(p, Surf, p + 32, Surf + 12, LiquidID.Water);
            Clear(p - 2, 140, p + 34, 162);
            Pool(p, 150, p + 32, 162, LiquidID.Water);
        }
        // 4. Sky island pool
        for (int x = 820; x <= 864; x++)
            for (int y = 42; y <= 52; y++)
                Fill(x, y, x, y, y == 42 ? TileID.Grass : y < 50 ? TileID.Dirt : TileID.Cloud);
        Pool(832, 42, 852, 45, LiquidID.Water);
        // 5. Lava lake in underworld
        Clear(240, Under + 6, 980, Under + 48);
        Pool(260, Under + 24, 960, Under + 48, LiquidID.Lava);
        // 6. Right-side ocean / honey pocket
        Fill(1000, Surf - 4, W - 1, 165, TileID.Sand);
        Clear(1030, 0, W - 1, 138);
        Pool(1030, Surf - 2, W - 1, 138, LiquidID.Water);
        Pool(920, 145, 955, 160, LiquidID.Honey);

        try
        {
            Natural3D.Reset();
            World3D.Reset();
            SkyIsland3D.Reset();
            Liquid3D.Reset();
            LiquidFlow3D.Reset();
            World3D.ForgetSkySpan();

            var steps = new List<Step>();
            var rng = new Random(202604);
            var anchors = new (string Name, int X, int Y, bool Under, int EditX, int EditY)[]
            {
                ("ocean", 150, 108, false, 196, 114),
                ("waterfall", 320, 104, false, 326, 96),
                ("jungle", 580, 112, false, 560, 115),
                ("sky", 842, 48, false, 842, 46),
                ("lava", 540, Under + 18, true, 540, Under + 24),
                ("right-ocean", 1040, 108, false, 1028, 114),
            };

            int cur = 0;
            int px = anchors[0].X, py = anchors[0].Y;
            bool under = anchors[0].Under;
            var player = new Player3D();
            Color prevTileColor = Main.tileColor;
            int lightX = px, lightY = py;
            bool torchOn = false;
            int torchX = 0, torchY = 0;
            var getColor = typeof(Lighting).GetMethod("GetColor", new[] { typeof(int), typeof(int) });
            using var lightHook = new Hook(getColor, new Func<Func<int, int, Color>, int, int, Color>((_, tx, ty) =>
            {
                int dx = tx - lightX, dy = ty - lightY;
                Color c = dx * dx + dy * dy <= 70 * 70 ? Main.tileColor : Color.Black;
                if (torchOn)
                {
                    int tdx = tx - torchX, tdy = ty - torchY;
                    if (tdx * tdx + tdy * tdy <= 24 * 24)
                        c = new Color(Math.Max(c.R, (byte)255), Math.Max(c.G, (byte)210), Math.Max(c.B, (byte)120));
                }
                return c;
            }));
            Main.tileColor = Color.White;

            try
            {
            void StepNow(string kind, int x, int y, bool ug, bool forceScan)
            {
                World3D.ForgetSkySpan();
                lightX = x;
                lightY = y;
                tick += forceScan ? 95u : 4u;
                fTick.SetValue(null, tick);
                player.Position = new Vector3(x + 0.5f, -y - 0.5f, World3D.HomeZ + 0.5f);
                if (!fresh)
                {
                    Liquid3D.Prepare(player, ug);
                }
                else
                {
                    // Run Prepare's committed center via fresh Rebuild so both compare the exact same window.
                    // In fresh mode we mirror Prepare's 8-tile commit cadence explicitly below.
                    Liquid3D.Reset();
                    mRebuild.Invoke(null, new object[] { x, y, World3D.Depth, ug });
                }
                var snap = Meshed();
                steps.Add(new Step(kind, snap.Hash, snap.Count, 0, false));
            }

            // Track committed center so fresh mode rebuilds the exact same (cx, cy) Prepare commits to.
            int committedX = px, committedY = py;
            bool committedUg = under;
            bool hasCommit = false;
            void WalkOrEdit(string kind, int x, int y, bool ug, bool forceScan = false, bool forceRebuild = false)
            {
                if (!hasCommit || Math.Abs(x - committedX) >= 8 || Math.Abs(y - committedY) >= 8 || ug != committedUg || forceRebuild)
                {
                    committedX = x; committedY = y; committedUg = ug; hasCommit = true;
                }
                if (!fresh)
                {
                    StepNow(kind, x, y, ug, forceScan);
                    // Sync committed center with whatever Prepare actually committed (e.g. if an edit triggered Rebuild at x,y).
                    committedX = (int)fCx.GetValue(null);
                    committedY = (int)fCy.GetValue(null);
                }
                else
                {
                    // For fresh mode, we want the exact same (cx, cy) as Prepare committed; to stay identical
                    // even when an edit triggers Rebuild at a sub-8-tile offset, always walk in >=8-tile steps
                    // or edit at the committed center.
                    StepNow(kind, committedX, committedY, committedUg, forceScan);
                }
            }

            // Initial build
            WalkOrEdit("init-ocean", px, py, under, forceRebuild: true);

            for (int i = 0; i < 180; i++)
            {
                // Shift daylight periodically (dawn/dusk) and toggle a light source beside water. Water takes
                // new light only when it is rebuilt, as it always has, so these steps also walk 8 tiles.
                int lit = px < W / 2 ? 8 : -8;
                if (i % 9 == 0)
                {
                    byte lum = (byte)(140 + ((i / 9) * 23) % 116);
                    Main.tileColor = new Color(lum, (byte)(lum * 0.92f), (byte)(lum * 0.85f));
                    WalkOrEdit($"daylight-{anchors[cur].Name}", px += lit, py, under, forceRebuild: true);
                    continue;
                }
                int action = rng.Next(100);
                if (i % 18 == 6)
                {
                    // Place a vanilla torch beside water/lava/waterfall and light up its neighbourhood.
                    torchX = Math.Clamp(anchors[cur].EditX, 4, W - 5);
                    torchY = Math.Clamp(anchors[cur].EditY, 10, H - 10);
                    torchOn = true;
                    Tile tt = Main.tile[torchX, torchY];
                    tt.HasTile = true; tt.TileType = TileID.Torches; tt.LiquidAmount = 0;
                    World3D.NotifyExternalTileEdit(torchX, torchY);
                    WalkOrEdit($"torch-on-{anchors[cur].Name}", px += lit, py, under, forceRebuild: true);
                    continue;
                }
                if (i % 18 == 12 && torchOn)
                {
                    // Remove the torch so the light source disappears beside water.
                    torchOn = false;
                    Tile tt = Main.tile[torchX, torchY];
                    tt.HasTile = false;
                    World3D.NotifyExternalTileEdit(torchX, torchY);
                    WalkOrEdit($"torch-off-{anchors[cur].Name}", px += lit, py, under, forceRebuild: true);
                    continue;
                }
                if (action < 12)
                {
                    // Far jump to another biome / liquid feature
                    cur = (cur + 1 + rng.Next(anchors.Length - 1)) % anchors.Length;
                    px = anchors[cur].X + rng.Next(-40, 41);
                    py = anchors[cur].Y + rng.Next(-12, 13);
                    under = anchors[cur].Under;
                    WalkOrEdit($"jump-{anchors[cur].Name}", px, py, under, forceRebuild: true);
                }
                else if (action < 58)
                {
                    // Walk in both directions (left, right, up, down, diagonal) by 8 or 16 tiles
                    int dx = (rng.Next(3) - 1) * (rng.Next(2) == 0 ? 8 : 16);
                    int dy = (rng.Next(3) - 1) * 8;
                    if (dx == 0 && dy == 0) dx = rng.Next(2) == 0 ? 8 : -8;
                    px = Math.Clamp(px + dx, 40, W - 40);
                    py = Math.Clamp(py + dy, 36, H - 30);
                    under = py > Rock + 20;
                    WalkOrEdit($"walk-{anchors[cur].Name}", px, py, under, forceRebuild: true);
                }
                else
                {
                    // Dig, place, crater, pour, drain, or external/unlogged edit beside water/lava/waterfall
                    int ex = Math.Clamp(px + rng.Next(-28, 29), 4, W - 5);
                    int ey = Math.Clamp(py + rng.Next(-18, 19), 10, H - 10);
                    int ez = rng.Next(3) == 0 ? World3D.HomeZ : rng.Next(1, World3D.Depth - 1);
                    int kindRoll = rng.Next(7);
                    bool forceScan = false;
                    string tag;
                    switch (kindRoll)
                    {
                        case 0:
                            tag = $"mine-{anchors[cur].Name}";
                            World3D.MineBlock(ex, ey, ez);
                            break;
                        case 1:
                            tag = $"place-{anchors[cur].Name}";
                            World3D.PlaceBlock(ex, ey, ez, TileID.Stone);
                            break;
                        case 2:
                            tag = $"crater-{anchors[cur].Name}";
                            World3D.CarveSphereCrater(ex, ey, ez, 3.5f);
                            break;
                        case 3:
                            tag = $"ext-{anchors[cur].Name}";
                            if (rng.Next(2) == 0) Clear(ex, ey, ex + 1, ey + 1);
                            else Fill(ex, ey, ex + 1, ey + 1, TileID.Dirt);
                            World3D.NotifyExternalTileEdit(ex, ey);
                            World3D.NotifyExternalTileEdit(ex + 1, ey + 1);
                            break;
                        case 4:
                            tag = $"pour-{anchors[cur].Name}";
                            int lid = under ? LiquidID.Lava : LiquidID.Water;
                            byte amt = (byte)rng.Next(40, 256);
                            for (int ox = 0; ox < 3; ox++)
                            for (int oy = 0; oy < 2; oy++)
                            {
                                Tile t = Main.tile[ex + ox, ey + oy];
                                if (!t.HasTile) { t.LiquidType = lid; t.LiquidAmount = amt; }
                            }
                            forceScan = true;
                            break;
                        case 5:
                            tag = $"drain-{anchors[cur].Name}";
                            for (int ox = 0; ox < 4; ox++)
                            for (int oy = 0; oy < 2; oy++)
                                Main.tile[ex + ox, ey + oy].LiquidAmount = 0;
                            forceScan = true;
                            break;
                        default:
                            tag = $"flow-{anchors[cur].Name}";
                            int offZ = World3D.HomeZ + (rng.Next(2) == 0 ? 6 : -6);
                            World3D.MineBlock(ex, ey, offZ);
                            LiquidFlow3D.Step(32);
                            break;
                    }
                    WalkOrEdit(tag, px, py, under, forceScan: forceScan);
                }
            }
            return steps;
            }
            finally
            {
                Main.tileColor = prevTileColor;
            }
        }
        finally
        {
            fUnder.SetValue(null, prevUnder);
            Liquid3D.Reset();
            LiquidFlow3D.Reset();
            World3D.Reset();
            Natural3D.Reset();
            SkyIsland3D.Reset();
        }
    }

    // Water must reach terrain view distance (dx 120 / dy 80, beyond the old
    // 56 / 30 cutoff), survive 8-tile walks cached == full, and not alias
    // pools 128 tiles apart in the column cache.
    public static void Range()
    {
        int radiusX = Const("LiquidRadiusX"), radiusY = Const("LiquidRadiusY");
        int viewX = (int)typeof(Renderer3D).GetField("ViewRadiusX", Any).GetValue(null);
        int viewY = (int)typeof(Renderer3D).GetField("ViewRadiusY", Any).GetValue(null);
        Checks.Assert(radiusX == viewX && radiusY == viewY, $"liquid {radiusX}/{radiusY} != terrain {viewX}/{viewY}");
        int columnsWide = Const("ColumnsWide"), columnsHigh = Const("ColumnsHigh");
        int seenWide = Const("SeenWide"), seenHigh = Const("SeenHigh");
        int skyReach = Const("SkyReach"), editMargin = Const("EditMargin");
        Checks.Assert(columnsWide > 2 * radiusX + 2 && columnsHigh > 2 * radiusY + 2,
            $"column cache {columnsWide}x{columnsHigh} too small for {radiusX}/{radiusY}");
        Checks.Assert(seenWide > 2 * (radiusX + 1 + skyReach) && seenHigh > 2 * (radiusY + 1 + editMargin),
            $"seen cache {seenWide}x{seenHigh} too small for span {radiusX + 1 + skyReach}/{radiusY + 1 + editMargin}");
        foreach (int v in new[] { columnsWide, columnsHigh, seenWide, seenHigh })
            Checks.Assert(v > 0 && (v & (v - 1)) == 0, $"cache size {v} is not a power of two");

        FreshWorld();
        SyntheticWorld.Pool(360, 150, 364, 151, LiquidID.Water); // dx = 120
        SyntheticWorld.Pool(240, 230, 244, 231, LiquidID.Water); // dy = 80
        Snapshot(232, 142, fresh: false); // warm the cache one 8-tile step away
        var distantCached = Snapshot(240, 150, fresh: false);
        var distantFull = Snapshot(240, 150, fresh: true);
        Checks.Assert(distantCached.Hash == distantFull.Hash && distantCached.Count == distantFull.Count,
            $"distant pools: cached {distantCached.Count} != full {distantFull.Count}");
        Checks.Assert(distantCached.Count > 0, "distant pools produced no vertices");
        Checks.Assert(HasVertex(distantCached.Vertices, 360, 364, 150, 151), "dx=120 pool not meshed (cached)");
        Checks.Assert(HasVertex(distantFull.Vertices, 360, 364, 150, 151), "dx=120 pool not meshed (full)");
        Checks.Assert(HasVertex(distantCached.Vertices, 240, 244, 230, 231), "dy=80 pool not meshed (cached)");
        Checks.Assert(HasVertex(distantFull.Vertices, 240, 244, 230, 231), "dy=80 pool not meshed (full)");

        for (int cx = 224, cy = 134; cx <= 256; cx += 8, cy += 8)
        {
            var walked = Snapshot(cx, cy, fresh: false);
            var full = Snapshot(cx, cy, fresh: true);
            Checks.Assert(walked.Hash == full.Hash && walked.Count == full.Count,
                $"walk {cx},{cy}: cached {walked.Count} != full {full.Count}");
        }

        FreshWorld();
        SyntheticWorld.Pool(176, 150, 180, 151, LiquidID.Water);
        SyntheticWorld.Pool(304, 150, 308, 151, LiquidID.Water); // 128 apart in X
        Snapshot(232, 142, fresh: false);
        var aliasCached = Snapshot(240, 150, fresh: false);
        var aliasFull = Snapshot(240, 150, fresh: true);
        Checks.Assert(aliasCached.Hash == aliasFull.Hash && aliasCached.Count == aliasFull.Count,
            $"alias pools: cached {aliasCached.Count} != full {aliasFull.Count}");
        Checks.Assert(HasVertex(aliasCached.Vertices, 176, 180, 150, 151), "left alias pool not meshed");
        Checks.Assert(HasVertex(aliasCached.Vertices, 304, 308, 150, 151), "right alias pool not meshed");
        Checks.Assert(HasVertex(aliasFull.Vertices, 176, 180, 150, 151), "left alias pool not meshed (full)");
        Checks.Assert(HasVertex(aliasFull.Vertices, 304, 308, 150, 151), "right alias pool not meshed (full)");
        Console.WriteLine("  distant, walk and alias pools: cached == full, all pools meshed");
    }

    // Breath follows 3D position, not the hidden HomeZ slice: water on HomeZ
    // must not drain breath at HomeZ + 20, and off-HomeZ bowl water must.
    public static void Breath3D()
    {
        const int cx = 42, top = 24, half = 22;
        SyntheticWorld.Build();
        for (int x = cx - half; x <= cx + half; x++)
        {
            int depth = (int)Math.Round(11 * Math.Sqrt(Math.Max(0, 1 - Math.Pow((x - cx) / (double)half, 2))));
            for (int y = top; y <= top + depth; y++)
                SyntheticWorld.Set(x, y, y == top ? TileID.Grass : y < top + depth - 2 ? TileID.Dirt : TileID.Cloud);
        }
        SyntheticWorld.Pool(cx - 10, top, cx + 10, top + 2, LiquidID.Water);
        SkyIsland3D.Reset();
        World3D.Reset();
        Liquid3D.Reset();
        SkyIsland3D.EnsureBuilt();
        SandboxHooks.GodMode = false;
        int home = World3D.HomeZ;
        Player local = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
        local.breathMax = 300;
        local.gills = false;
        local.accMerman = false;

        // 1. Same (x, y) as the HomeZ pool, 20 layers off HomeZ: dry 3D air.
        local.breath = local.breathMax;
        local.breathCD = 0;
        local.wet = true; // vanilla would keep this from the HomeZ water
        var dry = new Player3D { Position = new Vector3(cx + 0.5f, -(top + 1) + 0.5f, home + 20 + 0.5f) };
        for (int i = 0; i < 60; i++)
            Liquid3D.UpdatePlayerBreath(local, dry);
        Checks.Assert(!local.wet, "breath-3d: wet at HomeZ + 20 over HomeZ water");
        Checks.Assert(local.breath == local.breathMax,
            $"breath-3d: breath drained in mid-air ({local.breath} != {local.breathMax})");

        // 2. Head submerged in off-HomeZ bowl water (HomeZ may be dry there).
        int waterZ = -1;
        for (int z = home - 6; z <= home + 6; z++)
            if (z != home && SkyIsland3D.TryGetWater(cx, top, z, out _, out _))
            {
                waterZ = z;
                break;
            }
        Checks.Assert(waterZ >= 0, "breath-3d: no off-HomeZ bowl water near HomeZ");
        local.breath = local.breathMax;
        local.breathCD = 0;
        local.wet = false;
        var submerged = new Player3D { Position = new Vector3(cx + 0.5f, -(top + 3) + 0.5f, waterZ + 0.5f) };
        Checks.Assert(Liquid3D.IsHeadSubmerged(submerged, out _), "breath-3d: head not submerged in bowl water");
        for (int i = 0; i < 60; i++)
            Liquid3D.UpdatePlayerBreath(local, submerged);
        Checks.Assert(local.wet, "breath-3d: not wet in off-HomeZ bowl water");
        Checks.Assert(local.breath < local.breathMax,
            $"breath-3d: breath did not drain in 3D water ({local.breath})");
    }

    private static int FlowAmount(int x, int y, int z)
        => LiquidFlow3D.TryGet(x, y, z, out _, out float fill) ? (int)MathF.Round(fill * 255f) : 0;

    private static int FlowType(int x, int y, int z)
        => LiquidFlow3D.TryGet(x, y, z, out int type, out _) ? type : -1;

    private static void Settle()
    {
        for (int i = 0; i < 500 && LiquidFlow3D.FrontierCount > 0; i++)
            LiquidFlow3D.Step(64);
        Checks.Assert(LiquidFlow3D.FrontierCount == 0, "flow did not settle");
    }

    private static void BuildEnclosedPool(int x0, int x1, int y, int z, int liquidId)
    {
        SyntheticWorld.Pool(x0, y, x1, y, liquidId);
        // Basin at z-1, z and z+1 (pool liquid is Main.tile, so all layers
        // are wet): side walls at y, y+1 and y+2, catch floor at y+3, so
        // fallen water settles in a few cells instead of flooding the ground.
        // are wet): side walls at y, y+1 and y+2, catch floor at y+3, so
        // fallen water settles in a few cells instead of flooding the ground.
        foreach (int zz in new[] { z - 1, z, z + 1 })
        {
            for (int x = x0; x <= x1; x++)
                Checks.Assert(World3D.PlaceBlock(x, y + 1, zz, TileID.Stone), $"floor at {x},{y + 1},{zz} not placed");
            foreach (int yy in new[] { y, y + 1, y + 2 })
            {
                Checks.Assert(World3D.PlaceBlock(x0 - 1, yy, zz, TileID.Stone), $"left wall at {x0 - 1},{yy},{zz} not placed");
                Checks.Assert(World3D.PlaceBlock(x1 + 1, yy, zz, TileID.Stone), $"right wall at {x1 + 1},{yy},{zz} not placed");
            }
            for (int x = x0 - 1; x <= x1 + 1; x++)
                Checks.Assert(World3D.PlaceBlock(x, y + 3, zz, TileID.Stone), $"catch floor at {x},{y + 3},{zz} not placed");
        }
        // Placements queued the pool; clear it so only the break triggers flow.
        LiquidFlow3D.Reset();
    }

    private static void BottomBreak(int x0, int x1, int liquidId, string what)
    {
        int z = World3D.HomeZ + 10, y = 50, x = (x0 + x1) / 2;
        FreshWorld();
        BuildEnclosedPool(x0, x1, y, z, liquidId);
        Checks.Assert(FlowAmount(x, y, z) == 255, $"{what}: pool not wet before break");
        Checks.Assert(World3D.MineBlock(x, y + 1, z), $"{what}: floor at {x},{y + 1},{z} not mined");
        LiquidFlow3D.Step(1);
        Checks.Assert(FlowAmount(x, y, z) == 0, $"{what}: source did not drain to 0 (got {FlowAmount(x, y, z)})");
        Checks.Assert(FlowAmount(x, y + 1, z) > 0, $"{what}: water did not fall into floor cell");
        Checks.Assert(FlowType(x, y + 1, z) == liquidId, $"{what}: fallen liquid type {FlowType(x, y + 1, z)} != {liquidId}");
        // Newly-wet dry column below must be meshed by Liquid3D.Rebuild.
        var snap = Snapshot(x, y, fresh: false);
        Checks.Assert(HasVertex(snap.Vertices, x, x, y + 1, y + 1), $"{what}: Rebuild emitted no vertex for newly-wet column {x},{y + 1}");
        Settle();
        Checks.Assert(FlowAmount(x, y, z) == 0, $"{what}: source regenerated from baseline after settle");
        bool below = false;
        for (int yy = y + 2; yy <= y + 65; yy++)
            if (FlowAmount(x, yy, z) > 0) { below = true; break; }
        Checks.Assert(below, $"{what}: water never fell below floor cell");
    }

    public static void Flow()
    {
        BottomBreak(120, 122, LiquidID.Water, "water bottom break");
        BottomBreak(130, 132, LiquidID.Lava, "lava bottom break");

        // Platforms are not floors: water falls right through them.
        int z = World3D.HomeZ + 10;
        FreshWorld();
        SyntheticWorld.Pool(140, 50, 140, 50, LiquidID.Water);
        Checks.Assert(World3D.PlaceBlock(140, 51, z, TileID.Platforms), "platform not placed");
        foreach (int zz in new[] { z - 1, z, z + 1 })
        {
            Checks.Assert(World3D.PlaceBlock(140, 53, zz, TileID.Stone), $"platform catch floor at {zz} not placed");
            Checks.Assert(World3D.PlaceBlock(139, 52, zz, TileID.Stone), $"platform left wall at {zz} not placed");
            Checks.Assert(World3D.PlaceBlock(141, 52, zz, TileID.Stone), $"platform right wall at {zz} not placed");
        }
        Checks.Assert(!World3D.IsSolid(140, 51, z), "platform counted as solid");
        LiquidFlow3D.Reset();
        LiquidFlow3D.NotifyEdit(140, 50, z);
        LiquidFlow3D.Step(1);
        Checks.Assert(FlowAmount(140, 50, z) == 0, "water did not drain through platform");
        Checks.Assert(FlowAmount(140, 51, z) > 0, "water did not enter platform cell");
        Settle();
        bool through = false;
        for (int yy = 52; yy <= 115; yy++)
            if (FlowAmount(140, yy, z) > 0) { through = true; break; }
        Checks.Assert(through, "water never fell through platform to below");

        // Side wall break: spills sideways, then falls.
        FreshWorld();
        BuildEnclosedPool(150, 152, 50, z, LiquidID.Water);
        Checks.Assert(World3D.MineBlock(149, 50, z), "side wall not mined");
        Settle();
        Checks.Assert(FlowAmount(150, 50, z) < 255, "pool did not spill sideways");
        bool spilled = FlowAmount(149, 50, z) > 0;
        for (int yy = 51; yy <= 115 && !spilled; yy++)
            if (FlowAmount(149, yy, z) > 0) spilled = true;
        Checks.Assert(spilled, "no water in the opened side column or below it");

        // Settled = 0 work.
        int version = LiquidFlow3D.Version, overrides = LiquidFlow3D.OverrideCount;
        var clock = Stopwatch.StartNew();
        for (int i = 0; i < 100; i++) LiquidFlow3D.Step();
        double settledMs = clock.Elapsed.TotalMilliseconds;
        Checks.Assert(settledMs < 1.0, $"100 settled Step() calls took {settledMs:F3} ms");
        Checks.Assert(LiquidFlow3D.Version == version && LiquidFlow3D.OverrideCount == overrides,
            "settled Step() mutated state");

        // Active queue: >=64 cells, one Step(64) median < 0.5 ms.
        FreshWorld();
        BuildEnclosedPool(160, 223, 50, z, LiquidID.Water);
        var times = new List<double>();
        for (int run = 0; run < 5; run++)
        {
            for (int x = 160; x <= 223; x++) LiquidFlow3D.NotifyEdit(x, 50, z);
            Checks.Assert(LiquidFlow3D.FrontierCount >= 64, $"active queue only {LiquidFlow3D.FrontierCount} cells");
            var c = Stopwatch.StartNew();
            LiquidFlow3D.Step(64);
            times.Add(c.Elapsed.TotalMilliseconds);
        }
        times.Sort();
        Checks.Assert(times[times.Count / 2] < 0.5, $"Step(64) median {times[times.Count / 2]:F3} ms");

        // Save/load round-trip restores drained and fallen cells identically.
        FreshWorld();
        BuildEnclosedPool(120, 122, 50, z, LiquidID.Water);
        Checks.Assert(World3D.MineBlock(121, 51, z), "save/load floor not mined");
        Settle();
        var before = new Dictionary<(int, int, int), (int, int)>();
        for (int zz = z - 1; zz <= z + 1; zz++)
            for (int x = 119; x <= 124; x++)
                for (int yy = 50; yy <= 115; yy++)
                    before[(x, yy, zz)] = (FlowType(x, yy, zz), FlowAmount(x, yy, zz));
        var tag = new Terraria.ModLoader.IO.TagCompound();
        LiquidFlow3D.SaveWorldData(tag);
        World3D.Reset();
        LiquidFlow3D.LoadWorldData(tag);
        Checks.Assert(FlowAmount(121, 50, z) == 0, "save/load: drained source regenerated");
        foreach (var (cell, expect) in before)
        {
            var got = (FlowType(cell.Item1, cell.Item2, cell.Item3), FlowAmount(cell.Item1, cell.Item2, cell.Item3));
            Checks.Assert(got == expect, $"save/load changed {cell}: {expect} -> {got}");
        }
        Checks.Assert(LiquidFlow3D.FrontierCount == 0, "save/load left a frontier");
        Console.WriteLine($"  bottom/side/platform, settled {settledMs:F3} ms, Step(64) median {times[times.Count / 2]:F3} ms");
    }

    // A lake runs out through a hole in its side: every tick is a fraction of a frame, the water
    // looks as if meshed from nothing, and once it stands still nothing is meshed again.
    public static void Flood()
    {
        FreshWorld();
        SyntheticWorld.Fill(150, 40, 330, 90, TileID.Stone);
        SyntheticWorld.Pool(200, 60, 260, 66, LiquidID.Water);
        for (int x = 262; x <= 300; x++)
            for (int y = 60; y <= 80; y++)
                SyntheticWorld.Clear(x, y);
        World3D.Reset();
        Liquid3D.Reset();
        var tick = typeof(Main).GetField("_gameUpdateCount", Any);
        var scan = typeof(Liquid3D).GetField("lastScan", Any);
        var body = new Player3D { Position = new Vector3(240.5f, -60f, World3D.HomeZ + 0.5f) };
        Liquid3D.Prepare(body, false);
        int z = World3D.HomeZ + 10;
        for (int y = 63; y <= 65; y++)
            for (int dz = 0; dz < 3; dz++)
                World3D.MineBlock(261, y, z + dz);
        var times = new List<double>();
        int flowing = 0, compared = 0;
        for (int i = 0; i < 900; i++)
        {
            tick.SetValue(null, (uint)tick.GetValue(null) + 1);
            var clock = Stopwatch.StartNew();
            LiquidFlow3D.Step();
            Liquid3D.Prepare(body, false);
            times.Add(clock.Elapsed.TotalMilliseconds);
            if (LiquidFlow3D.FrontierCount > 0) flowing++;
            if (i % 150 != 149)
                continue;
            for (int k = 0; k < 3; k++) // the redraw waits up to three ticks
            {
                tick.SetValue(null, (uint)tick.GetValue(null) + 1);
                Liquid3D.Prepare(body, false);
            }
            var shown = Meshed();
            var full = Snapshot(240, 60, fresh: true);
            Checks.Assert(shown.Hash == full.Hash && shown.Count == full.Count, $"tick {i}: flowed water has {shown.Count} vertices, meshed anew {full.Count}");
            compared++;
        }
        times.Sort();
        double median = times[times.Count / 2], p99 = times[times.Count * 99 / 100];
        Console.WriteLine($"  flowed {flowing} of 900 ticks, {LiquidFlow3D.OverrideCount} cells, {compared} compared; tick median {median:F2} ms, 99% {p99:F2} ms, worst {times[^1]:F2} ms");
        Checks.Assert(flowing > 600, "the lake hardly ran");
        Checks.Assert(median < 2.0, $"flowing water costs {median:F2} ms a tick");

        while (LiquidFlow3D.FrontierCount > 0)
            LiquidFlow3D.Step(4096);
        Checks.Assert(LiquidFlow3D.OverrideCount > 0, "nothing flowed");
        Snapshot(240, 60, fresh: true);
        object before = scan.GetValue(null), pass = typeof(Liquid3D).GetField("_pass", Any).GetValue(null);
        for (int i = 0; i < 200; i++)
        {
            tick.SetValue(null, (uint)tick.GetValue(null) + 1);
            Liquid3D.Prepare(body, false);
        }
        Checks.Assert(!scan.GetValue(null).Equals(before), "still water is never looked at again");
        Checks.Assert(typeof(Liquid3D).GetField("_pass", Any).GetValue(null).Equals(pass), "still water is meshed again and again");
    }

    private static int Const(string name) => (int)typeof(Liquid3D).GetField(name, Any).GetValue(null);

    private static void FreshWorld()
    {
        SyntheticWorld.Build();
        World3D.Reset();
        Liquid3D.Reset();
        Main.myPlayer = 0;
        Main.player[0] = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
    }

    private static (ulong Hash, int Count, VertexPositionColorTexture[] Vertices) Snapshot(int cx, int cy, bool fresh)
    {
        World3D.ForgetSkySpan();
        if (fresh) Liquid3D.Reset();
        typeof(Liquid3D).GetMethod("Rebuild", Any).Invoke(null, new object[] { cx, cy, World3D.Depth, cy > 165 });
        return Meshed();
    }

    private static (ulong Hash, int Count, VertexPositionColorTexture[] Vertices) Meshed()
    {
        var meshes = new[] { typeof(Liquid3D).GetField("Clear", Any).GetValue(null), typeof(Liquid3D).GetField("Molten", Any).GetValue(null) };
        var verticesField = meshes[0].GetType().GetField("Vertices", Any);
        var countField = meshes[0].GetType().GetField("Count", Any);
        ulong hash = 14695981039346656037;
        int total = 0;
        var all = new List<VertexPositionColorTexture>();
        void Mix(float f) => hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(f)) * 1099511628211;
        foreach (var mesh in meshes)
        {
            var v = (VertexPositionColorTexture[])verticesField.GetValue(mesh);
            int n = (int)countField.GetValue(mesh);
            total += n;
            for (int i = 0; i < n; i++)
            {
                Mix(v[i].Position.X); Mix(v[i].Position.Y); Mix(v[i].Position.Z);
                hash = (hash ^ v[i].Color.PackedValue) * 1099511628211;
                Mix(v[i].TextureCoordinate.X); Mix(v[i].TextureCoordinate.Y);
                all.Add(v[i]);
            }
        }
        return (hash, total, all.ToArray());
    }

    private static bool HasVertex(VertexPositionColorTexture[] vertices, int x0, int x1, int y0, int y1)
    {
        foreach (var v in vertices)
            if (v.Position.X >= x0 && v.Position.X <= x1 + 1 && v.Position.Y >= -(y1 + 1) && v.Position.Y <= -y0)
                return true;
        return false;
    }

    public static void Bench()
    {
        foreach (var (name, steps) in new[] { ("cached", Run(false)), ("empty cache", Run(true)) })
        {
            var times = new SortedDictionary<string, List<double>>();
            foreach (var s in steps)
            {
                if (!times.TryGetValue(s.Kind, out var list)) times[s.Kind] = list = new();
                list.Add(s.Ms);
            }
            Console.WriteLine($"  Liquid3D.Rebuild, {name}, ms (median / worst)");
            foreach (var (kind, list) in times)
            {
                list.Sort();
                Console.WriteLine($"    {kind,-10} {list[list.Count / 2],8:F2} / {list[^1],8:F2}");
            }
        }
    }

    private static List<Step> Run(bool fresh)
    {
        SyntheticWorld.Build();
        World3D.Reset();
        Liquid3D.Reset();
        Main.myPlayer = 0;
        Main.player[0] = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));

        var rebuild = typeof(Liquid3D).GetMethod("Rebuild", Any);
        var touches = typeof(Liquid3D).GetMethod("EditsTouchLiquid", Any);
        var meshes = new[] { typeof(Liquid3D).GetField("Clear", Any).GetValue(null), typeof(Liquid3D).GetField("Molten", Any).GetValue(null) };
        var vertices = meshes[0].GetType().GetField("Vertices", Any);
        var count = meshes[0].GetType().GetField("Count", Any);
        var steps = new List<Step>();
        var rng = new Random(777);
        int version = World3D.Version, lastX = int.MinValue, lastY = 0;

        void Take(string kind, int cx, int cy)
        {
            // Unlogged tile writes leave World3D's one-slot sky span stale.
            World3D.ForgetSkySpan();
            bool samePlace = cx == lastX && cy == lastY;
            bool skipped = samePlace && World3D.Version != version
                && !(bool)touches.Invoke(null, new object[] { version });
            version = World3D.Version;
            (lastX, lastY) = (cx, cy);
            if (fresh) Liquid3D.Reset();
            var clock = Stopwatch.StartNew();
            rebuild.Invoke(null, new object[] { cx, cy, World3D.Depth, cy > 165 });
            double ms = clock.Elapsed.TotalMilliseconds;
            ulong hash = 14695981039346656037;
            int total = 0;
            void Mix(float f) => hash = (hash ^ (uint)BitConverter.SingleToInt32Bits(f)) * 1099511628211;
            foreach (var mesh in meshes)
            {
                var v = (VertexPositionColorTexture[])vertices.GetValue(mesh);
                int n = (int)count.GetValue(mesh);
                total += n;
                for (int i = 0; i < n; i++)
                {
                    Mix(v[i].Position.X); Mix(v[i].Position.Y); Mix(v[i].Position.Z);
                    hash = (hash ^ v[i].Color.PackedValue) * 1099511628211;
                    Mix(v[i].TextureCoordinate.X); Mix(v[i].TextureCoordinate.Y);
                }
            }
            steps.Add(new Step(kind, hash, total, ms, skipped));
        }

        // Water pool, lava pool, sky lake.
        foreach (var (px, py) in new[] { (279, 108), (280, 250), (372, 46) })
        {
            for (int x = px - 96; x <= px + 96; x += 8) Take("walk", x, py);
            for (int y = py - 24; y <= py + 24; y += 8) Take("walk", px, y);
            Take("walk", px, py);
            for (int i = 0; i < 160; i++)
            {
                int x = px + rng.Next(-40, 41), y = py + rng.Next(-24, 25), z = rng.Next(World3D.Depth);
                if (i % 2 == 0) z = World3D.HomeZ;
                string kind;
                switch (i % 8)
                {
                    case 0: kind = "mine"; World3D.MineBlock(x, y, z); break;
                    case 1 when i % 16 == 9: // sand leaves one cell and lands in another, away from the 2D map's slice
                        kind = "fall";
                        if (z == World3D.HomeZ) z++;
                        World3D.DetachFallingVoxel(x, y, z);
                        World3D.LandFallingVoxel(x, y + rng.Next(1, 6), z, TileID.Sand);
                        break;
                    case 1: kind = "place"; World3D.PlaceBlock(x, y, z, TileID.Stone); break;
                    case 2: kind = "crater"; World3D.CarveSphereCrater(x, y, z, 4.5f); break;
                    case 3:
                        kind = "external";
                        if (rng.Next(2) == 0) SyntheticWorld.Clear(x, y);
                        else SyntheticWorld.Set(x, y, TileID.Stone);
                        World3D.NotifyExternalTileEdit(x, y);
                        break;
                    case 4:
                        kind = "unlogged";
                        SyntheticWorld.Fill(x, y, x + 2, y + 2, TileID.Dirt);
                        SyntheticWorld.Wall(x, y + 4, WallID.Stone);
                        break;
                    case 5: kind = "drain"; Liquid(x, y, 5, 0); break;
                    case 6: kind = "pour"; Liquid(x, y, 4, (byte)rng.Next(1, 256)); break;
                    default:
                        kind = "beside"; // a few tiles off the pool, where only the margin reaches
                        x = px + (rng.Next(2) == 0 ? -1 : 1) * rng.Next(10, 24);
                        SyntheticWorld.Clear(x, y);
                        World3D.NotifyExternalTileEdit(x, y);
                        break;
                }
                Take(kind, px, py);
            }
        }
        Liquid3D.Reset();
        return steps;
    }

    private static void Liquid(int x0, int y0, int size, byte amount)
    {
        for (int x = x0; x < x0 + size; x++)
        for (int y = y0; y < y0 + 2; y++)
        {
            if (x < 0 || x >= SyntheticWorld.Width || y < 0 || y >= SyntheticWorld.Height) continue;
            Tile t = Main.tile[x, y];
            if (t.HasTile) continue;
            t.LiquidType = LiquidID.Water;
            t.LiquidAmount = amount;
        }
    }
}
