using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Microsoft.Xna.Framework;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.ID;
using static Terrarium3D.HorizonGeometry3D;
using static Terrarium3D.Tests.Checks;
using Window = Terrarium3D.HorizonLod3D.Window;

namespace Terrarium3D.Tests;

internal static class HorizonChecks
{
    internal static void Wide()
    {
        Headless.Init();
        Main.maxTilesX = 3077;
        Main.maxTilesY = 300;
        Main.worldSurface = 130;
        Main.rockLayer = 185;
        Main.spawnTileY = 106;
        Main.worldID = 24680;
        Main.dungeonX = 0;
        Main.tile = Headless.NewTilemap(Main.maxTilesX,Main.maxTilesY);
        for (int x = 0; x < Main.maxTilesX; x++)
        {
            bool ocean = x < 330 || x > 2750;
            int top = ocean ? 108 : 110 + (int)(4*Math.Sin(x*.04));
            for (int y = top; y < Main.maxTilesY; y++)
            {
                Tile t = Main.tile[x,y];
                t.HasTile = true;
                t.TileType = ocean ? TileID.Sand : y == top ? TileID.Grass : TileID.Dirt;
            }
            if (ocean || x is >= 1180 and <= 1220)
            {
                Tile water = Main.tile[x,104];
                water.LiquidAmount = 128;
                water.LiquidType = LiquidID.Water;
            }
        }
        World3D.Reset();
        SkyIsland3D.EnsureBuilt();
    }

    private static Snapshot Page(int x, int step = 4, int depth = 96)
    {
        int a = HorizonLod3D.Align(x);
        var s = new Snapshot(a,Math.Min(a+Width,Main.maxTilesX),depth,step);
        while (s.Next <= s.Right) s.Sample();
        return s;
    }

    internal static void Bounds()
    {
        Wide();
        var sky = Main.ColorOfTheSkies;
        bool day = Main.dayTime;
        try
        {
            Main.dayTime = false;
            Main.ColorOfTheSkies = Color.Black;
            var night = Renderer3D.SurfaceDaylight();
            Main.dayTime = true;
            Main.ColorOfTheSkies = Color.White;
            var sun = Renderer3D.SurfaceDaylight();
            Assert(night.R > 0 && night.B < 90 && sun == Color.White, "horizon day/night tint");
        }
        finally { Main.dayTime = day; Main.ColorOfTheSkies = sky; }
        TerrainDaylight();
        Wide();
        foreach (int d in new[] {18,60,96,120})
        foreach (int x in new[] {0,Main.maxTilesX-1})
        foreach (int step in new[] {4,8})
        {
            using var s = Page(x,step,d);
            using var m = Build(s);
            Assert(s.Left % Width == 0 && m.I > 0, "alignment");
            for (int i = 0; i < m.V; i++)
            {
                var p = m.Vertices[i].Position;
                Assert(p.X >= s.Left && p.X <= s.Right && p.Z >= 0 && p.Z <= d, "mesh bounds");
            }
            for (int i = 0; i < m.I; i++) Assert((uint)m.Indices[i] < m.V,"index bounds");
        }
        using var renderer = RendererChecks.NewRenderer();
        foreach (int y in new[] {180,270})
            renderer.UpdateChunks(null, RendererChecks.View(1050,y,true));
        Assert(renderer.Horizon.Samples == 0 && renderer.Horizon.Counts == default,"underground scheduled horizon");
    }

    // Unlit terrain, as far from the 2D viewport: the meshes show the outdoor
    // daylight, or the 0.35 floor (89) where none reaches.
    private static void TerrainDaylight()
    {
        static void Stone(int left, int top, int right, int bottom)
        {
            for (int x = left; x <= right; x++)
            for (int y = top; y <= bottom; y++)
            {
                Tile t = Main.tile[x,y];
                t.HasTile = true; t.TileType = TileID.Stone;
            }
        }
        static void Air(int left, int top, int right, int bottom, ushort wall = WallID.None)
        {
            for (int x = left; x <= right; x++)
            for (int y = top; y <= bottom; y++)
            {
                Tile t = Main.tile[x,y];
                t.HasTile = false; t.LiquidAmount = 0; t.WallType = wall;
            }
        }

        Wide();
        Air(1030,0,1125,107); Stone(1030,108,1125,129); // flat ground
        Stone(1038,30,1052,36);                         // sky island over it
        Stone(1096,60,1120,107);                        // cliff, west face at x 1096
        Stone(1062,101,1078,107); Air(1063,102,1077,107,WallID.Wood); // walled house
        Air(1055,160,1058,162);                         // cave below the surface
        // One-tile walled pockets, to see the light inside solid ground.
        Air(1034,111,1034,111,WallID.Stone);
        Air(1056,115,1056,115,WallID.Stone);
        Air(1101,90,1101,90,WallID.Stone);
        Air(1105,90,1105,90,WallID.Stone);
        World3D.Reset();

        var sky = Main.ColorOfTheSkies;
        bool day = Main.dayTime;
        var lighting = typeof(Lighting).GetMethod("GetColor", new[] { typeof(int), typeof(int) });
        using var unlit = new Hook(lighting, new Func<Func<int,int,Color>,int,int,Color>((_,_,_) => Color.Black));
        try
        {
            Main.dayTime = true; Main.ColorOfTheSkies = Color.White;
            using var renderer = RendererChecks.NewRenderer();
            var view = RendererChecks.View(1070,100,false);
            RendererChecks.Settle(renderer,view);

            // Brightest corner of the face of tile tx,ty towards dx,dy at HomeZ.
            int Face(int tx, int ty, int dx, int dy)
            {
                var centre = new Vector3(tx+.5f+dx*.5f, -ty-.5f-dy*.5f, World3D.HomeZ+.5f);
                foreach (var chunk in renderer.Chunks)
                foreach (var range in chunk.Ranges)
                {
                    if (range.Layer is not (Renderer3D.Layer.Opaque or Renderer3D.Layer.GrassTop)) continue;
                    for (int i = range.Start; i < range.Start+range.Count; i += 6)
                    {
                        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
                        int red = 0;
                        for (int k = i; k < i+6; k++)
                        {
                            var v = chunk.CpuVertices[k];
                            min = Vector3.Min(min,v.Position); max = Vector3.Max(max,v.Position);
                            red = Math.Max(red,v.Color.R);
                        }
                        if ((min+max)/2 == centre) return red;
                    }
                }
                throw new Exception($"no face on tile {tx},{ty} towards {dx},{dy}");
            }

            const int Sun = 200, Dark = 90;
            Assert(Face(1034,108,0,-1) > Sun, "flat ground is dark");
            Assert(Face(1045,108,0,-1) > Sun, "ground under a sky island is dark");
            Assert(Face(1096,95,-1,0) > Sun, "cliff face is dark");
            int shallow = Face(1034,110,0,1), deep = Face(1056,114,0,1);
            Assert(shallow > deep + 10 && shallow < Sun/2, $"no fade into the ground ({shallow}, {deep})");
            Assert(deep < 55, "daylight reached deep into the ground");
            Assert(Face(1070,108,0,-1) <= Dark, "walled house floor has daylight");
            Assert(Face(1056,163,0,-1) <= Dark, "cave below the surface has daylight");

            // Opening the pocket at x 1101 (chunk 68) lights the tile at 1104 (chunk 69).
            int buried = Face(1104,90,1,0);
            Assert(buried < 77, "buried rock has daylight"); // an unlit x side is 75 at most
            int Wall(ushort wall)
            {
                var t = Main.tile[1101,90];
                t.WallType = wall;
                World3D.NotifyExternalTileEdit(1101,90);
                renderer.UpdateChunks(null,view);
                typeof(Main).GetField("_gameUpdateCount", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
                    .SetValue(null, Main.GameUpdateCount + 13); // the deferred relight
                RendererChecks.Settle(renderer,view);
                return Face(1104,90,1,0);
            }
            Assert(Wall(WallID.None) > buried + 20, "opening did not light the next chunk");
            Assert(Wall(WallID.Stone) == buried, "closing left the next chunk lit");

            Main.dayTime = false;
            RendererChecks.Settle(renderer,view);
            Assert(Face(1070,108,0,-1) <= Dark && Face(1056,163,0,-1) <= Dark, "daylight indoors at night");
        }
        finally { Main.dayTime = day; Main.ColorOfTheSkies = sky; }
    }

    internal static void Seam()
    {
        Wide();
        using var renderer = RendererChecks.NewRenderer();
        RendererChecks.Settle(renderer,RendererChecks.View(1024,110,false));
        RendererChecks.Settle(renderer,RendererChecks.View(1040,110,false));
        var chunks = renderer.Chunks.Where(c => !c.Core.IsEmpty).ToArray();
        var near = renderer.CommittedWindow(1040,-1,6);
        Assert(near.Left == chunks.Min(c => c.Core.Left) && near.Right == chunks.Max(c => c.Core.Right),"retained chunk omitted");
        var deep = chunks.First(c => c.ChunkX == 65 && c.YBand == 6);
        deep.HasMesh = false;
        Assert(renderer.CommittedWindow(1040,-1,6) == near,"deep rebuild collapsed surface");
        deep.HasMesh = true;
        var missing = chunks.First(c => c.ChunkX == 73 && c.YBand == 3);
        missing.HasMesh = false;
        Assert(renderer.CommittedWindow(1040,-1,6).Right == 73*16,"crossed missing job");
        Assert(renderer.Horizon.Detailed.Contains(74*16),"pending strip hid a loaded neighbor");
        missing.HasMesh = true; missing.NeedsMesh = true;
        Assert(renderer.CommittedWindow(1040,-1,6) == near,"lost committed replacement");
        for (int offset = 0; offset < 16; offset++)
        for (int drift = 0; drift < 8; drift++)
        {
            int px = 1040+offset;
            Window land = new((px-180)/16*16,((px+180)/16+1)*16,0,224);
            Window water = new(px-drift-180,px-drift+181,0,224);
            foreach (var layer in new[] { Layer.Ground, Layer.Water })
            {
                var w = layer == Layer.Ground ? land : water;
                int stride = layer == Layer.Ground ? 16 : 1;
                for (int x = 768; x < 1344; x += stride)
                {
                    bool far = w.Outside(new(x,x+stride,100,101,layer,0,6));
                    for (int i = x; i < x+stride; i++)
                        Assert(far != (i >= w.Left && i < w.Right),"gap or overlap");
                }
            }
        }
        using var a = Page(960,4,120);
        using var b = Page(1024,8,120);
        using var ma = Build(a); using var mb = Build(b);
        static HashSet<Vector3> Edge(Mesh m) => m.Vertices.Take(m.V).Select(v => v.Position)
            .Where(v => v.X == 1024 && v.Y > -140).ToHashSet();
        Assert(Edge(ma).SetEquals(Edge(mb)),"tier edge mismatch");
    }

    internal static void Ocean()
    {
        Wide();
        int wet = 0, dry = 0;
        foreach (int x in new[] {200,1200})
        {
            using var s = Page(x,8);
            using var m = Build(s);
            float level = 105-128/255f;
            Assert(m.Vertices.Take(m.V).Any(v => v.Position.X == x && v.Color == Blue && v.Position.Y == -level),"fractional lake missing");
            for (int i = s.Left; i < s.Right; i++)
            for (int z = 0; z < s.Depth; z++)
            {
                if (s.Columns[i-s.Left].Water == 0) continue;
                bool expected = s.HeightAt(i,z) > level;
                bool found = false;
                foreach (var strip in m.Strips)
                    if (strip.Kind == Layer.Water && strip.Left == i)
                        for (int j = strip.Start; j < strip.Start+strip.Count; j += 6)
                            found |= m.Vertices[m.Indices[j]].Color == Blue &&
                                m.Vertices[m.Indices[j]].Position.Z <= z && m.Vertices[m.Indices[j+2]].Position.Z > z;
                Assert(found == expected,"water over dry sand or missing");
                if (expected) wet++; else dry++;
            }
        }
        Assert(wet > 0 && dry > 0,"fixture needs exposed sandbars");
    }

    internal static void Island()
    {
        Wide();
        int canopy = 960;
        foreach (ushort type in new ushort[] { TileID.LeafBlock, TileID.LivingMahoganyLeaves,
            TileID.LivingWood, TileID.LivingMahogany, TileID.Hive, TileID.Cobweb, TileID.LivingFire, TileID.SnowBlock })
        {
            var t = Main.tile[canopy,20]; t.HasTile = true; t.TileType = type;
            canopy += 4;
        }
        using (var tree = Page(960))
        {
            for (int x = 960; x < canopy; x += 4)
                Assert(tree.Columns[x-960] is { Ground: >= 106, Roof: 0 }, "tree became ground or roof");
            using var mesh = Build(tree);
            Assert(mesh.Vertices.Take(mesh.V).All(v => v.Position.Y <= -96), "sky-high tree ramp");
        }
        foreach (int center in new[] {1000,1100})
        {
            for (int x = center-22; x <= center+22; x++)
            for (int y = 24; y <= 35; y++)
            {
                var t = Main.tile[x,y];
                if (center == 1000 && Math.Abs(x-center) <= 10 && y <= 26)
                    t.LiquidAmount = 255;
                else { t.HasTile = true; t.TileType = y == 24 ? TileID.Grass : y < 33 ? TileID.Dirt : TileID.Cloud; }
            }
        }
        for (int x = 1092; x <= 1108; x++)
        for (int y = 14; y <= 23; y++)
        {
            var t = Main.tile[x,y]; t.WallType = WallID.DiscWall;
            if (y is 14 or 23 || x is 1092 or 1108) { t.HasTile = true; t.TileType = TileID.Sunplate; }
        }
        World3D.Reset(); SkyIsland3D.EnsureBuilt();
        foreach (int center in new[] {1000,1100})
        {
            using var s = Page(center,8);
            using var m = Build(s);
            Assert(s.Columns[center-s.Left].Ground > 90 && s.Islands.Count > 0,"air gap");
            var shell = m.Strips.First(v => v.Kind == Layer.Island && v.Left == center);
            Window near = new(900,1200,64,288);
            Assert(near.Outside(shell) && shell.Bottom > shell.Top,"sky outside Y coverage");
            Assert(m.Vertices.Take(m.V).Any(v => v.Color == new Color(163,177,205)),"underside");
            Assert(center == 1000 ? m.Strips.Any(v => v.Kind == Layer.Lake) :
                m.Vertices.Take(m.V).Any(v => v.Color == Palette(TileID.Sunplate)),"lake or house");
        }
    }

    // A water surface has one owner wherever the liquid window's edges fall: the coarse
    // strip, or Liquid3D, which draws the rows inside its window.
    internal static void Lake()
    {
        Wide();
        for (int x = 978; x <= 1022; x++)                 // sky island holding a lake
        for (int y = 24; y <= 35; y++)
        {
            var t = Main.tile[x,y];
            if (Math.Abs(x-1000) <= 10 && y <= 26) t.LiquidAmount = 255;
            else { t.HasTile = true; t.TileType = y == 24 ? TileID.Grass : y < 33 ? TileID.Dirt : TileID.Cloud; }
        }
        World3D.Reset(); SkyIsland3D.EnsureBuilt();
        using var lod = new HorizonLod3D();
        var failures = new List<string>();
        foreach (var (name, at, kind) in new[] { ("lake", 1000, Layer.Lake), ("ocean", 0, Layer.Water) })
        {
            using var s = Page(at,8);
            using var m = Build(s);
            var strips = m.Strips.Where(v => v.Kind == kind).ToArray();
            Assert(strips.Length > 0, name + ": no water");
            int lost = 0, twice = 0, tallest = 0;
            foreach (var strip in strips)
            {
                tallest = Math.Max(tallest, strip.Bottom - strip.Top);
                int surface = (int)-Enumerable.Range(strip.Start,strip.Count)
                    .Max(i => m.Vertices[m.Indices[i]].Position.Y);
                for (int edge = surface - 6; edge <= surface + 6; edge++)
                foreach (var window in new[] { new Window(0,Main.maxTilesX,edge,edge+225),
                    new Window(0,Main.maxTilesX,edge-225,edge) })
                {
                    bool liquid = surface >= window.Top && surface < window.Bottom;
                    bool coarse = lod.Shows(strip,window);
                    if (!liquid && !coarse) lost++;
                    if (liquid && coarse) twice++;
                }
            }
            Console.WriteLine($"  {name}: {strips.Length} strips up to {tallest} rows, surface lost {lost}, drawn twice {twice}");
            if (lost + twice > 0) failures.Add($"{name}: {lost} lost, {twice} twice");
        }
        Assert(failures.Count == 0, string.Join("; ",failures));
    }

    internal static void Dungeon()
    {
        Wide();
        DungeonEntranceChecks.Build();
        World3D.Reset(); SkyIsland3D.EnsureBuilt();
        foreach (int step in new[] {4,8})
        {
            using var s = Page(110,step);
            using var m = Build(s);
            var towers = s.Columns.Take(Width).Where(c => c.Lip == 6 && c.Roof < c.Deck).ToList();
            Assert(towers.Count > 0,"missing parapets");
            Assert(m.Vertices.Take(m.V).Any(v => v.Color == Palette(TileID.BlueDungeonBrick) &&
                v.Position.Y == -towers.Min(c => c.Roof)),"tower height or brick");
        }
    }

    // Coarse and detailed geometry never cover the same 16x32 chunk cell, and every
    // piece of coarse geometry left out is covered by a detailed chunk.
    internal static void Overlap()
    {
        int bad = 0;
        // The shaft runs below the chunk window, so its columns never probe a near ground.
        Dungeon();
        bad += Scenes(330,149,("dungeon from above",130,100),("dungeon from outside",142,149),
            ("dungeon doorway",110,149),("inside the dungeon",96,149));
        Heights();
        bad += Scenes(590,62,("standing on the island",800,62),("flying beside it",726,74),
            ("flying above it",800,16),("below it, looking up",800,215),("high above a deep pit",856,285), ("by a house",780,328),
            ("over a deep pit",842,328));
        Assert(bad == 0,"coarse horizon and detailed chunks disagree about who draws");

        static void Dungeon()
        {
            Wide();
            RendererChecks.Fresh();
            DungeonEntranceChecks.Build(TileID.GreenDungeonBrick,WallID.GreenDungeonUnsafe);
            Main.rockLayer = 295;
            for (int x = 91; x <= 99; x++)
            for (int y = 182; y < SyntheticWorld.Height; y++)
            {
                SyntheticWorld.Clear(x,y);
                SyntheticWorld.Wall(x,y,WallID.GreenDungeonUnsafe);
                if (x is 91 or 99) SyntheticWorld.Set(x,y,TileID.GreenDungeonBrick);
            }
            World3D.Reset(); SkyIsland3D.EnsureBuilt();
        }
    }

    // Each view once settled, then the first one again while its chunks arrive after
    // a sideways jump that keeps the horizon pages.
    private static int Scenes(int fromX, int fromY, params (string Name, int X, int Y)[] views)
    {
        int bad = 0;
        foreach (var (name, x, y) in views)
        {
            using var renderer = RendererChecks.NewRenderer();
            var view = RendererChecks.View(x,y,false);
            RendererChecks.Settle(renderer,view);
            Pages(renderer,view);
            var (overlap,gap) = Covered(renderer);
            Console.WriteLine($"  {name,-24} overlap {overlap,7}  gap {gap,7}");
            bad += overlap + gap;
        }
        foreach (var (name, x, y) in new[] { views[0], views[^1] })
        {
            using var renderer = RendererChecks.NewRenderer();
            var from = RendererChecks.View(fromX,fromY,false);
            RendererChecks.Settle(renderer,from);
            Pages(renderer,from);
            int overlap = 0, gap = 0, frames = 0;
            var clock = Stopwatch.StartNew();
            do
            {
                Assert(clock.Elapsed.TotalSeconds < 120,"streaming never finished");
                renderer.UpdateChunks(null,RendererChecks.View(x,y,false));
                var (o,g) = Covered(renderer);
                overlap = Math.Max(overlap,o); gap = Math.Max(gap,g); frames++;
                Thread.Sleep(1);
            }
            while (renderer.PendingChunks > 0);
            Console.WriteLine($"  {"streaming " + name,-34} overlap {overlap,7}  gap {gap,7}  (worst of {frames} frames)");
            bad += overlap + gap;
        }
        return bad;
    }

    internal static void Pages(Renderer3D renderer, Renderer3D.ChunkView view)
    {
        var clock = Stopwatch.StartNew();
        while (!renderer.Horizon.Idle)
        {
            Assert(clock.Elapsed.TotalSeconds < 30,"horizon never settled");
            renderer.UpdateChunks(null,view);
            Thread.Sleep(1);
        }
    }

    // Ground far enough below the sky that the chunk window cannot hold both.
    private static void Heights()
    {
        Headless.Init();
        Main.maxTilesX = 1600;
        Main.maxTilesY = 600;
        Main.worldSurface = 380;
        Main.rockLayer = 420;
        Main.spawnTileY = 330;
        Main.worldID = 13579;
        Main.dungeonX = 0;
        Main.tile = Headless.NewTilemap(Main.maxTilesX,Main.maxTilesY);
        static void Fill(int x0, int y0, int x1, int y1, ushort type)
        {
            for (int x = x0; x <= x1; x++)
            for (int y = y0; y <= y1; y++)
            {
                Tile t = Main.tile[x,y]; t.HasTile = true; t.TileType = type;
            }
        }
        for (int x = 0; x < Main.maxTilesX; x++)
        {
            int top = 330 + (int)(4*Math.Sin(x*.04));
            if (x is >= 840 and <= 844) continue; // chasm open to the bottom of the world
            Fill(x,top,x,top,TileID.Grass);
            Fill(x,top+1,x,Main.maxTilesY-1,TileID.Dirt);
        }
        Fill(770,310,790,333,TileID.GrayBrick);          // house across a band border
        Fill(755,230,759,333,TileID.LivingWood);         // living tree
        foreach (var (center,half,top) in new[] { (800,34,66), (884,9,44), (700,20,90) })
        {
            Fill(center-half,top,center+half,top,TileID.Grass);
            Fill(center-half+2,top+1,center+half-2,top+6,TileID.Dirt);
            Fill(center-half+4,top+7,center+half-4,top+11,TileID.Cloud);
        }
        for (int x = 790; x <= 810; x++)                  // lake
        for (int y = 66; y <= 69; y++)
        {
            Tile t = Main.tile[x,y]; t.HasTile = false; t.LiquidAmount = 255;
        }
        for (int x = 814; x <= 828; x++)                  // sky house
        for (int y = 56; y <= 65; y++)
        {
            var t = Main.tile[x,y]; t.WallType = WallID.DiscWall;
            if (y == 56 || x is 814 or 828) { t.HasTile = true; t.TileType = TileID.Sunplate; }
        }
        World3D.Reset();
        SkyIsland3D.EnsureBuilt();
        Assert(SkyIsland3D.HorizonIslands.Count == 3,$"fixture islands: {SkyIsland3D.HorizonIslands.Count}");
    }

    // Samples every solid coarse triangle against the chunk cells drawn in detail.
    private static (int Overlap, int Gap) Covered(Renderer3D renderer)
    {
        var cells = renderer.Chunks.Where(c => c.HasMesh).Select(c => (c.ChunkX,c.YBand)).ToHashSet();
        var samples = new Vector3[] { new(1/3f), new(.9f,.05f,.05f), new(.05f,.9f,.05f), new(.05f,.05f,.9f) };
        int overlap = 0, gap = 0;
        // A sample on a cell border touches both cells.
        static (int,int) Span(float at, int size)
        {
            float c = at / size;
            return MathF.Abs(c - MathF.Round(c)) * size < .001f
                ? ((int)MathF.Round(c)-1,(int)MathF.Round(c)) : ((int)MathF.Floor(c),(int)MathF.Floor(c));
        }
        void Triangle(Vector3 a, Vector3 b, Vector3 c, bool shown)
        {
            if (Vector3.Cross(b-a,c-a).LengthSquared() < .001f) return;
            foreach (var w in samples)
            {
                var p = a*w.X + b*w.Y + c*w.Z;
                var (x0,x1) = Span(p.X,16);
                var (y0,y1) = Span(-p.Y,32);
                bool all = true, any = false;
                for (int x = x0; x <= x1; x++)
                for (int y = y0; y <= y1; y++)
                {
                    bool drawn = cells.Contains((x,y));
                    all &= drawn; any |= drawn;
                }
                if (shown && all) overlap++;
                if (!shown && !any) gap++;
            }
        }
        var lod = renderer.Horizon;
        foreach (var mesh in lod.Meshes)
        foreach (var strip in mesh.Strips)
        {
            if (strip.Kind is Layer.Water or Layer.Lake) continue;
            bool shown = lod.Shows(strip,default);
            for (int i = strip.Start; i < strip.Start+strip.Count; i += 3)
                Triangle(mesh.Vertices[mesh.Indices[i]].Position,mesh.Vertices[mesh.Indices[i+1]].Position,
                    mesh.Vertices[mesh.Indices[i+2]].Position,shown);
        }
        var join = lod.JoinVertices.ToArray();
        for (int i = 0; i < join.Length; i += 3) Triangle(join[i],join[i+1],join[i+2],true);
        return (overlap,gap);
    }

    private static Window View(int px) => new((px-180)/16*16,((px+180)/16+1)*16,0,224);
    private static void Fill(HorizonLod3D lod,int px,List<double> times = null)
    {
        long start = Stopwatch.GetTimestamp();
        do
        {
            long t = Stopwatch.GetTimestamp();
            lod.Update(null,px,96,View(px));
            times?.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds);
            Assert(Stopwatch.GetElapsedTime(start).TotalSeconds < 10,"horizon never settled");
            if (!lod.Idle) Thread.Sleep(1);
        } while (!lod.Idle);
    }

    internal static void Cache()
    {
        Wide();
        using var lod = new HorizonLod3D();
        Fill(lod,1100);
        int count = lod.Installed, samples = lod.Samples;
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++) lod.Update(null,1100,96,View(1100));
        Assert(GC.GetAllocatedBytesForCurrentThread() == bytes && lod.Samples == samples,"stationary allocation or sampling");
        Assert(lod.FogEnd == 850,"full fog range");
        lod.Update(null,1101,96,View(1101));
        Assert(lod.FogEnd == 850,"walking snapped fog");
        World3D.NotifyExternalTileEdit(1501,105);
        Fill(lod,1100);
        Assert(lod.FogEnd == 850,"editing snapped fog");
        Assert(lod.Installed == count+1,"unrelated page rebuilt");
        World3D.NotifyExternalTileEdit(1501,105);
        lod.Update(null,1100,96,View(1100));
        lod.Update(null,2100,96,View(2100));
        Fill(lod,2100);
        Assert(lod.Rejected > 0,"teleport job accepted");
        int rejected = lod.Rejected;
        lod.Update(null,2100,60,View(2100));
        lod.Update(null,2100,120,View(2100));
        lod.Dispose();
        Assert(lod.Rejected > rejected && lod.Counts == default,"depth/dispose stale mesh");
    }

    internal static void Bench()
    {
        Wide();
        using (var warm = new HorizonLod3D()) Fill(warm,1200);
        using var lod = new HorizonLod3D();
        void Run(string name, int px, int iterations)
        {
            List<double> times = new();
            for (int i = 0; i < iterations; i++)
            {
                if (name == "edit") World3D.NotifyExternalTileEdit(px+501,108);
                Fill(lod,px,times);
                if (name == "entry") px += 64;
            }
            times.Sort();
            double P(double p) => times[(int)((times.Count-1)*p)];
            var (v,t) = lod.Counts;
            Console.WriteLine($"  {name} n={times.Count} ms median {P(.5):F4} p95 {P(.95):F4} p99 {P(.99):F4} worst {times[^1]:F4} vertices {v} triangles {t}");
            Assert(P(.99) <= .5 && (name != "entry" || times[^1] < 2),"slice budget");
        }
        Run("cold",1000,1); Run("entry",1064,12); Run("teleport",2100,1); Run("edit",2100,30);
    }
}
