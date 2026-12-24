using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.ID;
using Layer = Terrarium3D.Renderer3D.Layer;

namespace Terrarium3D.Tests;

// The colour a grass block's top is drawn with (top texture x vertex colour), per tile
// type, against vanilla's own sheet for that type.
public static class GrassTopChecks
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic
        | BindingFlags.Static | BindingFlags.Instance;
    private const float Close = 55f; // RGB distance

    private static readonly ushort[] Types =
    {
        TileID.Grass, TileID.JungleGrass, TileID.CorruptGrass, TileID.CrimsonGrass, TileID.HallowedGrass,
        TileID.MushroomGrass, TileID.AshGrass, TileID.CorruptJungleGrass, TileID.CrimsonJungleGrass,
        TileID.GolfGrass, TileID.GolfGrassHallowed,
    };

    private const int Row = 80, Length = 6, Left = 20, Step = 10;
    private const byte Paint = 13;

    public static void Colours()
    {
        SyntheticWorld.Build();
        if (typeof(Terraria.ObjectData.TileObjectData).GetField("_data", Any).GetValue(null) == null)
            Terraria.ObjectData.TileObjectData.Initialize();
        World3D.Reset();
        for (int x = Left - 4; x < Left + Step * (Types.Length + 1); x++)
            for (int y = Row - 30; y < Row + 30; y++)
            {
                SyntheticWorld.Clear(x, y);
                SyntheticWorld.Wall(x, y, 0);
            }
        for (int k = 0; k <= Types.Length; k++)
            for (int i = 0; i < Length; i++)
            {
                // The last strip is painted crimson grass.
                SyntheticWorld.Set(Left + k * Step + i, Row, k < Types.Length ? Types[k] : TileID.CrimsonGrass);
                if (k == Types.Length)
                {
                    Tile t = Main.tile[Left + k * Step + i, Row];
                    t.TileColor = Paint;
                }
            }

        var sheets = new Dictionary<Texture2D, (Color[] Pixels, int Width)>();
        var fakes = new Dictionary<ushort, Texture2D>();
        foreach (ushort type in Types)
        {
            var sheet = Xnb("Tiles_" + type);
            var fake = RendererChecks.FakeTexture(sheet.Width, sheet.Pixels.Length / sheet.Width);
            fakes[type] = fake;
            sheets[fake] = sheet;
        }
        // Stands in for vanilla's painted copy of the crimson sheet: the same pixels, blue.
        var crimson = sheets[fakes[TileID.CrimsonGrass]];
        var painted = RendererChecks.FakeTexture(crimson.Width, crimson.Pixels.Length / crimson.Width);
        sheets[painted] = (crimson.Pixels.Select(c => new Color(c.B, c.G, c.R, c.A)).ToArray(), crimson.Width);

        Main.player[Main.myPlayer] ??= new Player { active = true };
        Player player = Main.LocalPlayer;
        bool day = Main.dayTime;
        Color skies = Main.ColorOfTheSkies;
        Main.dayTime = true;
        Main.ColorOfTheSkies = Color.White;
        try
        {
            // Tile x -> top colour, with the player in the forest and in the crimson jungle.
            var forest = Tops(fakes, sheets, painted);
            player.ZoneCrimson = player.ZoneJungle = true;
            var elsewhere = Tops(fakes, sheets, painted);

            var failures = new List<string>();
            for (int k = 0; k <= Types.Length; k++)
            {
                bool isPainted = k == Types.Length;
                ushort type = isPainted ? TileID.CrimsonGrass : Types[k];
                string name = TileID.Search.GetName(type) + (isPainted ? " (painted)" : "");
                var xs = Enumerable.Range(Left + k * Step, Length).ToArray();
                if (!xs.All(forest.ContainsKey) || !xs.All(elsewhere.ContainsKey))
                {
                    Console.WriteLine($"  {name,-32} no grass top");
                    failures.Add(name + ": no grass top");
                    continue;
                }
                Vector3 drawn = Mean(xs.Select(x => forest[x])), moved = Mean(xs.Select(x => elsewhere[x]));
                Vector3 vanilla = Blades(sheets[isPainted ? painted : fakes[type]]);
                float off = Vector3.Distance(drawn, vanilla);
                bool follows = xs.Any(x => Vector3.Distance(forest[x], elsewhere[x]) > 0.5f);
                Console.WriteLine($"  {name,-32} top {Text(drawn)}, sheet {Text(vanilla)}, off {off,5:F1}"
                    + (follows ? $", {Text(moved)} from the crimson jungle" : ""));
                if (off > Close) failures.Add($"{name}: {off:F0} from its sheet");
                if (follows) failures.Add($"{name}: changes with the player's zone");
            }
            Checks.Assert(failures.Count == 0, string.Join("; ", failures));
        }
        finally
        {
            player.ZoneCrimson = player.ZoneJungle = false;
            Main.dayTime = day;
            Main.ColorOfTheSkies = skies;
        }
    }

    private static Dictionary<int, Vector3> Tops(Dictionary<ushort, Texture2D> fakes,
        Dictionary<Texture2D, (Color[] Pixels, int Width)> sheets, Texture2D painted)
    {
        var renderer = RendererChecks.NewRenderer();
        var textures = (Dictionary<ushort, Texture2D>)typeof(Renderer3D).GetField("_tileTextures", Any).GetValue(renderer);
        foreach (var (type, fake) in fakes)
            textures[type] = fake;
        renderer.GrassTops.ReadSheet = (texture, area) => sheets.TryGetValue(texture, out var sheet)
            ? Enumerable.Range(0, area.Width * area.Height).Select(i =>
                sheet.Pixels[(area.Y + i / area.Width) * sheet.Width + area.X + i % area.Width]).ToArray()
            : null;
        renderer.GrassTops.PaintedSheet = (type, paint) => type == TileID.CrimsonGrass && paint == Paint ? painted : null;
        RendererChecks.Settle(renderer, RendererChecks.View(Left + 60, Row - 2, false));

        var (pixels, width) = renderer.GrassTops.Sheet;
        int height = pixels.Length / width;
        var tops = new Dictionary<int, Vector3>();
        foreach (var chunk in renderer.Chunks)
            foreach (var range in chunk.Ranges)
                for (int i = range.Start; range.Layer == Layer.GrassTop && i < range.Start + range.Count; i += 6)
                {
                    Vector3 min = new(float.MaxValue), max = new(float.MinValue);
                    Vector2 first = new(float.MaxValue), last = new(float.MinValue);
                    for (int k = i; k < i + 6; k++)
                    {
                        var v = chunk.CpuVertices[k];
                        min = Vector3.Min(min, v.Position);
                        max = Vector3.Max(max, v.Position);
                        first = Vector2.Min(first, v.TextureCoordinate);
                        last = Vector2.Max(last, v.TextureCoordinate);
                    }
                    if (max.Y != -Row || (int)min.Z != World3D.HomeZ)
                        continue;
                    var texels = new List<Vector3>();
                    for (int y = (int)(first.Y * height); y <= (int)(last.Y * height); y++)
                        for (int x = (int)(first.X * width); x <= (int)(last.X * width); x++)
                            texels.Add(pixels[y * width + x].ToVector3() * 255f);
                    tops[(int)min.X] = Mean(texels) * chunk.CpuVertices[i].Color.ToVector3();
                }
        return tops;
    }

    private static Vector3 Mean(IEnumerable<Vector3> colours)
        => colours.Aggregate(Vector3.Zero, (a, b) => a + b) / colours.Count();

    private static string Text(Vector3 c) => $"({c.X,3:F0},{c.Y,3:F0},{c.Z,3:F0})";

    // Vanilla's grass colour: the blades along the top of the three open-topped frames,
    // without the near-black outline.
    private static Vector3 Blades((Color[] Pixels, int Width) sheet)
    {
        var band = new List<Color>();
        for (int y = 0; y < 10; y++)
            for (int x = 18; x < 70; x++)
                if (x % 18 < 16 && sheet.Pixels[y * sheet.Width + x] is { A: 255 } c)
                    band.Add(c);
        int brightest = band.Max(c => Math.Max(c.R, Math.Max(c.G, c.B)));
        return Mean(band.Where(c => Math.Max(c.R, Math.Max(c.G, c.B)) >= 0.4f * brightest)
            .Select(c => c.ToVector3() * 255f));
    }

    // A texture of the installed game (read only), without a GraphicsDevice.
    private static (Color[] Pixels, int Width) Xnb(string name)
    {
        string tml = typeof(GrassTopChecks).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == "tML").Value;
        byte[] data = File.ReadAllBytes(Path.Combine(tml, "..", "Terraria", "Content", "Images", name + ".xnb"));
        var body = new MemoryStream(data, 10, data.Length - 10);
        if ((data[5] & 0x80) != 0) // LZX, in FNA's own frame layout
        {
            int size = new BinaryReader(body).ReadInt32();
            var output = new MemoryStream();
            var type = typeof(Vector2).Assembly.GetType("Microsoft.Xna.Framework.Content.LzxDecoder", true);
            var decoder = Activator.CreateInstance(type, Any, null, new object[] { 16 }, null);
            var decompress = type.GetMethod("Decompress", Any);
            while (body.Position < body.Length && output.Length < size)
            {
                int high = body.ReadByte(), low = body.ReadByte();
                int block = high << 8 | low, frame = 0x8000;
                if (high == 0xFF)
                {
                    frame = low << 8 | body.ReadByte();
                    block = body.ReadByte() << 8 | body.ReadByte();
                }
                if (block == 0 || frame == 0) break;
                long at = body.Position;
                decompress.Invoke(decoder, new object[] { body, block, output, frame });
                body.Position = at + block;
            }
            output.Position = 0;
            body = output;
        }
        var reader = new BinaryReader(body);
        for (int i = reader.Read7BitEncodedInt(); i > 0; i--)
        {
            reader.ReadString();
            reader.ReadInt32();
        }
        reader.Read7BitEncodedInt();
        reader.Read7BitEncodedInt();
        int format = reader.ReadInt32(), width = reader.ReadInt32(), height = reader.ReadInt32();
        reader.ReadInt32();
        reader.ReadInt32();
        Checks.Assert(format == 0, $"{name}: surface format {format}");
        var pixels = new Color[width * height];
        for (int i = 0; i < pixels.Length; i++)
            pixels[i] = new Color { PackedValue = reader.ReadUInt32() };
        return (pixels, width);
    }
}
