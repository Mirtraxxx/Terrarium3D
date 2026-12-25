using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using MonoMod.RuntimeDetour;
using ReLogic.Content;
using SDL2;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;
using Terrarium3D;
using Terrarium3D.Tests;

namespace RenderTool;

internal static partial class Tool
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private const int W = 1280, H = 720;
    private static GraphicsDevice gd;
    private static string outDir;
    private delegate void ChangeStyle(int type, ref int style);
    private delegate void ChangeStyleHook(ChangeStyle orig, int type, ref int style);
    private static readonly Dictionary<string, Texture2D> texCache = new();
    private static Func<int, int, Color> lightFunc = (_, _) => Color.White;
    private static Hook styles, lighting, prefBg;

    // tour gen <seed> <world.bin> | tour <outdir> <world.bin> [place | place@x,y,z,yaw,pitch ...]
    private static int Main(string[] args)
    {
        if (args.Length > 2 && args[0] == "gen") return Gen.Run(new[] { args[2], args[1], "1" });
        outDir = args[0];
        Directory.CreateDirectory(outDir);
        Device();
        Headless.Init();
        styles = new Hook(typeof(Terraria.ModLoader.TileLoader).GetMethod("ChangeWaterfallStyle", Any),
            new ChangeStyleHook((ChangeStyle _, int _, ref int _) => { }));
        lighting = new Hook(typeof(Lighting).GetMethod("GetColor", new[] { typeof(int), typeof(int) }),
            new Func<Func<int, int, Color>, int, int, Color>((_, x, y) => lightFunc(x, y)));
        prefBg = new Hook(typeof(Terraria.Main).GetMethod("GetPreferredBGStyleForPlayer", Any),
            new Func<Func<int>, int>(_ =>
            {
                var lp = Terraria.Main.LocalPlayer;
                if (lp.ZoneCrimson) return 8;
                if (lp.ZoneCorrupt) return 1;
                if (lp.ZoneSnow) return 7;
                if (lp.ZoneJungle) return 3;
                if (lp.ZoneHallow) return 6;
                if (lp.ZoneDesert) return 2;
                if (lp.ZoneBeach) return 4;
                if (lp.ZoneGlowshroom) return 9;
                return 0;
            }));
        Terraria.Main.SceneMetrics ??= new SceneMetrics();
        for (int i = 0; i < Terraria.Main.npc.Length; i++) Terraria.Main.npc[i] ??= new NPC();
        for (int i = 0; i < Terraria.Main.projectile.Length; i++) Terraria.Main.projectile[i] ??= new Projectile();
        Waterfall3D.ReadSheet = style => Xnb("Waterfall_" + style);

        var p = new Player { whoAmI = 0, active = true };
        Terraria.Main.player[0] = p;
        Terraria.Main.myPlayer = 0;
        Terraria.Main.gfxQuality = 1f;
        Terraria.Main.dayTime = true;
        Terraria.Main.time = 27000;
        Terraria.Main.ColorOfTheSkies = new Color(152, 206, 252);
        Terraria.Main.worldID = 777123;
        WorldGen.RandomizeBackgrounds(new Terraria.Utilities.UnifiedRandom(3));
        Terraria.Main.treeMntBGSet1 = new[] { 7, 90 };
        Terraria.Main.treeBGSet1 = new[] { 91, -1, 92 };
        Terraria.Main.snowMntBG = new[] { 98, 99 };
        Terraria.Main.snowBG = new[] { -1, -1, -1 };
        Terraria.Main.jungleBG = new[] { 59, 60, 61 };
        Terraria.Main.corruptBG = new[] { 12, 13, 14 };
        Terraria.Main.crimsonBG = new[] { 214, 215, 216 };
        Terraria.Main.hallowBG = new[] { 243, 244, 245 };
        Terraria.Main.desertBG = new[] { 108, 109, -1 };
        Terraria.Main.oceanBG = 28;
        Terraria.Main.undergroundBackground = 0;
        Terraria.Main.iceBackStyle = 0;
        Terraria.Main.jungleBackStyle = 0;

        PreloadAssets(); TorchID.Initialize();

        RenderTour(args);
        return 0;
    }

    private static void PreloadAssets()
    {
        int[] bgs = {
            2, 3, 7, 12, 13, 14, 23, 24, 28, 32, 33, 55, 59, 60, 61, 63, 65,
            90, 91, 92, 98, 99, 108, 109, 125, 147, 149,
            188, 189, 190, 191, 192, 193, 194, 195, 196, 197, 198, 199,
            214, 215, 216, 235, 243, 244, 245, 246, 258, 259, 260, 291
        };
        foreach (int id in bgs)
            InjectAsset(TextureAssets.Background, id, "Background_" + id);
        for (int i = 0; i < 12 && i < TextureAssets.Cloud.Length; i++)
            InjectAsset(TextureAssets.Cloud, i, "Cloud_" + i);
        TextureAssets.Sun = MakeAsset("Sun", "Sun");

        ushort[] tileIds = {
            TileID.Dirt, TileID.Stone, TileID.Grass, TileID.Mud, TileID.JungleGrass,
            TileID.SnowBlock, TileID.IceBlock, TileID.Crimstone, TileID.CrimsonGrass,
            TileID.Ebonstone, TileID.CorruptGrass, TileID.HallowedGrass, TileID.Pearlstone,
            TileID.MushroomGrass, TileID.Sand, TileID.Sandstone, TileID.HardenedSand,
            TileID.ClayBlock, TileID.Cloud, TileID.Sunplate, TileID.GrayBrick, TileID.Trees, TileID.Torches
        };
        foreach (ushort id in tileIds)
            InjectAsset(TextureAssets.Tile, id, "Tiles_" + id);

        ushort[] wallIds = {
            WallID.DirtUnsafe, WallID.Stone, WallID.JungleUnsafe, WallID.SnowWallUnsafe,
            WallID.IceUnsafe, WallID.CrimstoneUnsafe, WallID.EbonstoneUnsafe
        };
        foreach (ushort id in wallIds)
            InjectAsset(TextureAssets.Wall, id, "Wall_" + id);
    }

    private static void InjectAsset(Asset<Texture2D>[] arr, int idx, string xnbName)
    {
        if ((uint)idx >= arr.Length) return;
        try { arr[idx] = MakeAsset(xnbName, xnbName); } catch { }
    }

    private static Asset<Texture2D> MakeAsset(string name, string xnbName)
    {
        var tex = Load(xnbName);
        var asset = (Asset<Texture2D>)Activator.CreateInstance(typeof(Asset<Texture2D>), Any, null, new object[] { name }, null);
        typeof(Asset<Texture2D>).GetField("ownValue", Any).SetValue(asset, tex);
        typeof(Asset<Texture2D>).GetProperty("State").GetSetMethod(true).Invoke(asset, new object[] { AssetState.Loaded });
        return asset;
    }

    private static void SetWeather(string preset)
    {
        Terraria.Main.bloodMoon = false;
        Terraria.Main.raining = false;
        Terraria.Main.maxRaining = 0f;
        Terraria.Main.cloudAlpha = 0f;
        Terraria.Main.eclipse = false;
        Terraria.Main.eclipseLight = 0f;
        Terraria.Main.atmo = 0f;
        switch (preset)
        {
            case "night":
                Terraria.Main.dayTime = false;
                Terraria.Main.time = 16200;
                Terraria.Main.ColorOfTheSkies = new Color(26, 36, 72);
                lightFunc = (_, _) => new Color(92, 108, 152);
                break;
            case "bloodmoon":
                Terraria.Main.dayTime = false;
                Terraria.Main.bloodMoon = true;
                Terraria.Main.time = 16200;
                Terraria.Main.ColorOfTheSkies = new Color(118, 28, 34);
                lightFunc = (_, _) => new Color(148, 72, 72);
                break;
            case "rain":
                Terraria.Main.dayTime = true;
                Terraria.Main.raining = true;
                Terraria.Main.maxRaining = 0.85f;
                Terraria.Main.cloudAlpha = 0.85f;
                Terraria.Main.atmo = 0.8f;
                Terraria.Main.time = 27000;
                Terraria.Main.ColorOfTheSkies = new Color(102, 118, 134);
                lightFunc = (_, _) => new Color(175, 186, 198);
                break;
            case "sunset":
                Terraria.Main.dayTime = true;
                Terraria.Main.time = 51500;
                Terraria.Main.ColorOfTheSkies = new Color(235, 136, 86);
                lightFunc = (_, _) => new Color(235, 168, 128);
                break;
            default: // clear day
                Terraria.Main.dayTime = true;
                Terraria.Main.time = 27000;
                Terraria.Main.ColorOfTheSkies = new Color(152, 206, 252);
                lightFunc = (_, _) => new Color(255, 255, 255);
                break;
        }
    }

    private static Renderer3D CreateRenderer()
    {
        var r = new Renderer3D();
        r.Horizon.Colours.Sheet = type => TextureAssets.Tile[type]?.IsLoaded == true ? TextureAssets.Tile[type].Value : null;
        return r;
    }

    private static void SettleAll(Renderer3D renderer, Player3D player, bool underground, bool holdTorch = true)
    {
        int px = (int)MathF.Floor(player.Position.X);
        int py = (int)MathF.Floor(-player.Position.Y);
        var bg = TerrariumSystem.GetUndergroundBiomeTexture(Terraria.Main.LocalPlayer);
        var view = new Renderer3D.ChunkView(px, py, player.Position + Vector3.Up * Player3D.EyeHeight, holdTorch, underground, bg);
        for (int i = 0; i < 6000; i++)
        {
            renderer.UpdateChunks(gd, view);
            if (renderer.PendingChunks == 0 && (underground || renderer.Horizon.Idle))
                break;
            System.Threading.Thread.Sleep(1);
        }
    }

    private static Color[] CaptureFrame(Renderer3D renderer, RenderTarget2D target, Player3D player, Color clear)
    {
        gd.SetRenderTarget(target);
        gd.Clear(ClearOptions.Target | ClearOptions.DepthBuffer | ClearOptions.Stencil, clear, 1f, 0);
        renderer.Draw(gd, player, null);
        gd.SetRenderTarget(null);
        var pixels = new Color[W * H];
        target.GetData(pixels);
        return pixels;
    }

    private static void DrawBadge(Color[] buf, int bw, int bh, int x0, int y0, string text)
    {
        const int scale = 2;
        int pad = 5, cw = 6 * scale, ch = 7 * scale;
        int rw = text.Length * cw + pad * 2, rh = ch + pad * 2;
        for (int y = y0; y < Math.Min(bh, y0 + rh); y++)
            for (int x = x0; x < Math.Min(bw, x0 + rw); x++)
            {
                Color old = buf[y * bw + x];
                buf[y * bw + x] = new Color(old.R / 4, old.G / 4, old.B / 4);
            }
        for (int i = 0; i < text.Length; i++)
        {
            byte[] g = Glyph(text[i]);
            int gx = x0 + pad + i * cw, gy = y0 + pad;
            for (int r = 0; r < 7; r++)
                for (int c = 0; c < 5; c++)
                    if ((g[r] & (1 << (4 - c))) != 0)
                        for (int sy = 0; sy < scale; sy++)
                            for (int sx = 0; sx < scale; sx++)
                            {
                                int px = gx + c * scale + sx, py = gy + r * scale + sy;
                                if ((uint)px < bw && (uint)py < bh) buf[py * bw + px] = Color.White;
                            }
        }
    }

    private static byte[] Glyph(char ch) => ch switch
    {
        'A' => new byte[] { 14, 17, 17, 31, 17, 17, 17 },
        'B' => new byte[] { 30, 17, 17, 30, 17, 17, 30 },
        'C' => new byte[] { 14, 17, 16, 16, 16, 17, 14 },
        'D' => new byte[] { 30, 17, 17, 17, 17, 17, 30 },
        'E' => new byte[] { 31, 16, 16, 30, 16, 16, 31 },
        'F' => new byte[] { 31, 16, 16, 30, 16, 16, 16 },
        'G' => new byte[] { 14, 17, 16, 23, 17, 17, 15 },
        'H' => new byte[] { 17, 17, 17, 31, 17, 17, 17 },
        'I' => new byte[] { 14, 4, 4, 4, 4, 4, 14 },
        'J' => new byte[] { 7, 2, 2, 2, 18, 18, 12 },
        'K' => new byte[] { 17, 18, 20, 24, 20, 18, 17 },
        'L' => new byte[] { 16, 16, 16, 16, 16, 16, 31 },
        'M' => new byte[] { 17, 27, 21, 21, 17, 17, 17 },
        'N' => new byte[] { 17, 25, 21, 19, 17, 17, 17 },
        'O' => new byte[] { 14, 17, 17, 17, 17, 17, 14 },
        'P' => new byte[] { 30, 17, 17, 30, 16, 16, 16 },
        'R' => new byte[] { 30, 17, 17, 30, 20, 18, 17 },
        'S' => new byte[] { 15, 16, 16, 14, 1, 1, 30 },
        'T' => new byte[] { 31, 4, 4, 4, 4, 4, 4 },
        'U' => new byte[] { 17, 17, 17, 17, 17, 17, 14 },
        'W' => new byte[] { 17, 17, 17, 21, 21, 27, 17 },
        'Y' => new byte[] { 17, 17, 10, 4, 4, 4, 4 },
        'V' => new byte[] { 17, 17, 17, 17, 17, 10, 4 },
        '-' => new byte[] { 0, 0, 0, 31, 0, 0, 0 },
        '1' => new byte[] { 4, 12, 4, 4, 4, 4, 14 },
        '2' => new byte[] { 14, 17, 1, 2, 4, 8, 31 },
        '_' => new byte[] { 0, 0, 0, 0, 0, 0, 31 },
        _ => new byte[] { 0, 0, 0, 0, 0, 0, 0 }
    };

    private static void Device()
    {
        SDL.SDL_Init(SDL.SDL_INIT_VIDEO);
        var fna3d = typeof(GraphicsDevice).Assembly.GetType("Microsoft.Xna.Framework.Graphics.FNA3D", true);
        var flags = (SDL.SDL_WindowFlags)(uint)Convert.ToUInt32(fna3d.GetMethod("FNA3D_PrepareWindowAttributes", Any).Invoke(null, null));
        IntPtr window = SDL.SDL_CreateWindow("render", 0, 0, 64, 64, flags | SDL.SDL_WindowFlags.SDL_WINDOW_HIDDEN);
        gd = new GraphicsDevice(GraphicsAdapter.DefaultAdapter, GraphicsProfile.HiDef, new PresentationParameters
        {
            DeviceWindowHandle = window, BackBufferWidth = 64, BackBufferHeight = 64,
        });
    }

    private static Texture2D Load(string name)
    {
        if (texCache.TryGetValue(name, out var cached)) return cached;
        var (pixels, width) = Xnb(name);
        var texture = new Texture2D(gd, width, pixels.Length / width);
        texture.SetData(pixels);
        return texCache[name] = texture;
    }

    private static (Color[] Pixels, int Width) Xnb(string name)
        => ((Color[], int))typeof(GrassTopChecks).GetMethod("Xnb", Any).Invoke(null, new object[] { name });

    private static void Png(string path, Color[] pixels, int w, int h)
    {
        var raw = new MemoryStream(h * (w * 3 + 1));
        for (int y = 0; y < h; y++)
        {
            raw.WriteByte(0);
            for (int x = 0; x < w; x++)
            {
                Color c = pixels[y * w + x];
                raw.WriteByte(c.R); raw.WriteByte(c.G); raw.WriteByte(c.B);
            }
        }
        var f = new MemoryStream();
        f.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        void Chunk(string t, byte[] d)
        {
            var be = BitConverter.GetBytes(d.Length); Array.Reverse(be); f.Write(be);
            var td = System.Text.Encoding.ASCII.GetBytes(t).Concat(d).ToArray(); f.Write(td);
            uint c = 0xFFFFFFFF;
            foreach (var b in td) { c ^= b; for (int i = 0; i < 8; i++) c = (c & 1) != 0 ? (c >> 1) ^ 0xEDB88320 : c >> 1; }
            var cb = BitConverter.GetBytes(~c); Array.Reverse(cb); f.Write(cb);
        }
        var hdr = new byte[13];
        var a = BitConverter.GetBytes(w); Array.Reverse(a); a.CopyTo(hdr, 0);
        var bb = BitConverter.GetBytes(h); Array.Reverse(bb); bb.CopyTo(hdr, 4);
        hdr[8] = 8; hdr[9] = 2;
        Chunk("IHDR", hdr);
        var z = new MemoryStream();
        using (var zs = new ZLibStream(z, CompressionLevel.Fastest, true)) zs.Write(raw.ToArray());
        Chunk("IDAT", z.ToArray()); Chunk("IEND", Array.Empty<byte>());
        File.WriteAllBytes(path, f.ToArray());
    }
}
