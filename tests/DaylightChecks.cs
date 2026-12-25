using System;
using System.Reflection;
using Microsoft.Xna.Framework;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.ID;
using static Terrarium3D.Tests.Checks;
using static Terrarium3D.Tests.HorizonChecks;
using Layer = Terrarium3D.Renderer3D.Layer;

namespace Terrarium3D.Tests;

// What is drawn far from the 2D viewport, where Terraria computes no light: outdoor
// daylight, or the 0.35 floor (89) where none reaches.
internal static class DaylightChecks
{
    // Plants, trees, furniture, sprites and walls in open air get the ground's daylight.
    internal static void Props()
    {
        Flat();
        foreach (int x in new[] { 1020, 1074 })
            Stone(x, 107, x, 107, TileID.Plants);
        Stone(1023, 100, 1023, 107, TileID.Trees);
        Air(1040, 98, 1055, 107, WallID.Wood);                          // wall standing outdoors
        Stone(1062, 101, 1078, 106); Stone(1062, 107, 1062, 107); Stone(1078, 107, 1078, 107);
        Air(1063, 102, 1077, 106, WallID.Wood);                         // walled house
        Air(1063, 107, 1073, 107, WallID.Wood);
        Air(1075, 107, 1077, 107, WallID.Wood);
        Main.tile[1074, 107].WallType = WallID.Wood;
        Table(1030, 106); Table(1066, 106);                             // yard and house
        Air(1030, 114, 1040, 117, WallID.DirtUnsafe);                   // sealed cave
        Stone(1035, 117, 1035, 117, TileID.Plants);
        World3D.Reset();

        Far((renderer, view) =>
        {
            Color Plant(int x, int y) => Brightest(renderer, x, y, 1, 1, Layer.Prop);
            Color trunk = Brightest(renderer, 1023, 104, 1, 1, Layer.Trunk);
            // Far off, a background wall shows as the blocks World3D puts behind it, or as quads.
            Color Wall(int x, int y) => Brightest(renderer, x, y, 1, 1, Layer.Opaque, Layer.WallBack, Layer.WallFront);
            Assert(Plant(1020, 107).R > 200, $"outdoor plant is dark ({Plant(1020, 107).R})");
            Assert(trunk.R > 200, $"outdoor tree trunk is dark ({trunk.R})");
            Color yard = Brightest(renderer, 1030, 106, 3, 2, Layer.Models);
            Color inside = Brightest(renderer, 1066, 106, 3, 2, Layer.Models);
            Assert(yard.R > 150, $"outdoor table is dark ({yard.R})");
            Assert(Wall(1040, 102).R > 150, $"edge of an outdoor wall is dark ({Wall(1040, 102).R})");
            Assert(Wall(1047, 102).R < 100, $"no fade into a wide wall ({Wall(1047, 102).R})");
            Assert(Plant(1074, 107).R <= 90, "plant indoors has daylight");
            Assert(inside.R <= 80, $"table indoors has daylight ({inside.R})");
            Assert(Wall(1070, 104).R <= 90, $"house wall has daylight ({Wall(1070, 104).R})");
            Assert(Plant(1035, 117).R <= 90, "plant in a sealed cave has daylight");

            var sprite = typeof(Renderer3D).GetMethod("EntityLight", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert(sprite != null, "sprites get no daylight");
            Color Sprite(int x, int y) => (Color)sprite.Invoke(renderer, new object[] { x, y, 0.35f, 48f });
            Assert(Sprite(1020, 107).R > 200, "outdoor sprite is dark");
            Assert(Sprite(1074, 107).R <= 90 && Sprite(1035, 117).R <= 90, "sprite indoors has daylight");

            Main.dayTime = false; Main.bloodMoon = true; Main.ColorOfTheSkies = Color.Black;
            RendererChecks.Settle(renderer, view);
            Color red = Plant(1020, 107), shut = Plant(1074, 107);
            Assert(red.R > red.G * 3 / 2, $"outdoor plant ignores the Blood Moon ({red})");
            Assert(Sprite(1020, 107) == red, $"sprite and plant differ under the Blood Moon ({Sprite(1020, 107)}, {red})");
            Assert(shut.R == shut.G && shut.R <= 90, $"Blood Moon reaches indoors ({shut})");
        });
    }

    // Daylight fades and turns blue with the depth of water above, like vanilla's.
    internal static void Water()
    {
        Flat();
        Main.worldSurface = 140;
        Stone(1030, 108, 1080, 135, TileID.Sand);
        Pool(1032, 108, 1045, 127);                                     // 20 deep
        Pool(1050, 108, 1057, 113);                                     // 6 deep
        Pool(1062, 108, 1069, 109);                                     // 2 deep
        foreach (var (x, y) in new[] { (1022, 107), (1038, 127) })
            Stone(x, y, x, y, TileID.Coral);
        World3D.Reset();

        Far((renderer, view) =>
        {
            // The half-tile offset picks the top face of the block and no side face.
            Color Top(int x, int y) => Brightest(renderer, x, y - 0.5f, 1, 1, Layer.Opaque, Layer.GrassTop);
            Color beach = Top(1020, 108), shelf = Top(1065, 110), middle = Top(1053, 114), bed = Top(1041, 128);
            Console.WriteLine($"  top face: beach {beach}, 2 deep {shelf}, 6 deep {middle}, 20 deep {bed}");
            Assert(beach.R > 200, "beach is dark");
            Assert(shelf.R > 130 && shelf.R < 190, $"2 deep: {shelf.R}");
            Assert(middle.B > middle.R + 40 && middle.G > middle.R, $"6 deep is not dim blue: {middle}");
            Assert(bed.R <= 100 && bed.B <= 100, $"20 deep has full daylight: {bed}");
            Color Coral(int x, int y) => Brightest(renderer, x, y, 1, 1, Layer.Prop);
            Assert(Coral(1022, 107).R > 200 && Coral(1038, 127).R <= 100, "coral ignores the water above");

            var sprite = typeof(Renderer3D).GetMethod("EntityLight", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert(sprite != null, "sprites get no daylight");
            Color Sprite(int x, int y) => (Color)sprite.Invoke(renderer, new object[] { x, y, 0.35f, 48f });
            Assert(Sprite(1038, 126).R <= 100 && Sprite(1038, 108).R > 170, "sprite ignores the water above");
        });
    }

    private static void Flat()
    {
        Wide();
        if (typeof(Terraria.ObjectData.TileObjectData).GetField("_data", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null) == null)
            Terraria.ObjectData.TileObjectData.Initialize();
        Air(990, 0, 1100, 107);
        Stone(990, 108, 1100, 135);
    }

    private static void Table(int left, int top)
    {
        for (int column = 0; column < 3; column++)
            for (int row = 0; row < 2; row++)
            {
                Stone(left + column, top + row, left + column, top + row, TileID.Tables);
                Tile t = Main.tile[left + column, top + row];
                t.TileFrameX = (short)(column * 18); t.TileFrameY = (short)(row * 18);
                t.WallType = Main.tile[left - 1, top].WallType;
            }
    }

    private static void Pool(int left, int top, int right, int bottom)
    {
        Air(left, top, right, bottom);
        for (int x = left; x <= right; x++)
            for (int y = top; y <= bottom; y++)
            {
                Tile t = Main.tile[x, y];
                t.LiquidType = LiquidID.Water;
                t.LiquidAmount = 255;
            }
    }

    // Day, white sky, and no vanilla light anywhere.
    internal static void Far(Action<Renderer3D, Renderer3D.ChunkView> body, int x = 1040, int y = 100)
    {
        var sky = Main.ColorOfTheSkies;
        bool day = Main.dayTime, blood = Main.bloodMoon;
        var lighting = typeof(Lighting).GetMethod("GetColor", new[] { typeof(int), typeof(int) });
        using var unlit = new Hook(lighting, new Func<Func<int, int, Color>, int, int, Color>((_, _, _) => Color.Black));
        try
        {
            Main.dayTime = true; Main.bloodMoon = false; Main.ColorOfTheSkies = Color.White;
            using var renderer = RendererChecks.NewRenderer();
            var view = RendererChecks.View(x, y, false);
            RendererChecks.Settle(renderer, view);
            body(renderer, view);
        }
        finally { Main.dayTime = day; Main.bloodMoon = blood; Main.ColorOfTheSkies = sky; }
    }

    // Brightest vertex of the quads centred in the w x h tiles from tx,ty, at any depth.
    internal static Color Brightest(Renderer3D renderer, int tx, float ty, int w, int h, params Layer[] layers)
    {
        Color best = default;
        int found = 0;
        foreach (var chunk in renderer.Chunks)
            foreach (var range in chunk.Ranges)
            {
                if (Array.IndexOf(layers, range.Layer) < 0)
                    continue;
                for (int i = range.Start; i < range.Start + range.Count; i += 6)
                {
                    Vector3 min = new(float.MaxValue), max = new(float.MinValue);
                    for (int k = i; k < i + 6; k++)
                    {
                        min = Vector3.Min(min, chunk.CpuVertices[k].Position);
                        max = Vector3.Max(max, chunk.CpuVertices[k].Position);
                    }
                    Vector3 centre = (min + max) / 2f;
                    if (centre.X <= tx || centre.X >= tx + w || centre.Y <= -ty - h || centre.Y >= -ty)
                        continue;
                    for (int k = i; k < i + 6; k++)
                    {
                        Color c = chunk.CpuVertices[k].Color;
                        found++;
                        if (c.R + c.G + c.B > best.R + best.G + best.B)
                            best = c;
                    }
                }
            }
        Assert(found > 0, $"nothing drawn at {tx},{ty} in {layers[0]}");
        return best;
    }
}
