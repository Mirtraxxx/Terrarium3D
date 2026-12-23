using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Microsoft.Xna.Framework;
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
            int floor = Renderer3D.SkyFloorAt(1080,150);
            Assert(floor is >= 106 and <= 114, "sky floor");
            Color Light(int y) => Renderer3D.SurfaceLight(Color.Black,sun,1080,y,floor);
            Assert(Light(floor) == sun && Light(floor+1).R is > 0 and < 255, "unlit distant surface");
            var room = Main.tile[1080,floor];
            room.WallType = WallID.Wood;
            Assert(Light(floor) == Color.Black && Light(150) == Color.Black, "indoor daylight leak");
            room.WallType = WallID.None;
            var ceiling = Main.tile[1080,70];
            ceiling.HasTile = true; ceiling.TileType = TileID.Stone;
            floor = Renderer3D.SkyFloorAt(1080,150);
            Assert(floor == 70 && Light(71) == Color.Black && Light(108) == Color.Black, "roof leaked daylight");
            ceiling.HasTile = false;
        }
        finally { Main.dayTime = day; Main.ColorOfTheSkies = sky; }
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
                    bool far = land.Draw(new(x,x+stride,100,101,layer,0,6),water);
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
            Assert(near.Draw(shell,near) && shell.Bottom > shell.Top,"sky outside Y coverage");
            Assert(m.Vertices.Take(m.V).Any(v => v.Color == new Color(163,177,205)),"underside");
            Assert(center == 1000 ? m.Strips.Any(v => v.Kind == Layer.Lake) :
                m.Vertices.Take(m.V).Any(v => v.Color == Palette(TileID.Sunplate)),"lake or house");
        }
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
