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
    private const float Seamless = 4f;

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

        var (fakes, sheets, painted) = Sheets();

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

    // Grass seen from afar against the same field up close: the coarse surface colour
    // x daylight, and the near top (texture x vertex colour), per grass type.
    public static void Distance()
    {
        SyntheticWorld.Build();
        if (typeof(Terraria.ObjectData.TileObjectData).GetField("_data", Any).GetValue(null) == null)
            Terraria.ObjectData.TileObjectData.Initialize();
        World3D.Reset();
        const int Wide = 12; // tiles per field; the coarse cells are 4 wide
        int count = Types.Length + 1;
        for (int x = Left - 4; x < Left + Wide * count + 4; x++)
            for (int y = Row - 30; y < Row + 30; y++)
            {
                SyntheticWorld.Clear(x, y);
                SyntheticWorld.Wall(x, y, 0);
            }
        for (int k = 0; k < count; k++)
            for (int i = 0; i < Wide; i++)
            {
                // The last field is painted crimson grass.
                SyntheticWorld.Set(Left + k * Wide + i, Row, k < Types.Length ? Types[k] : TileID.CrimsonGrass);
                if (k == Types.Length)
                {
                    Tile t = Main.tile[Left + k * Wide + i, Row];
                    t.TileColor = Paint;
                }
            }
        var (fakes, sheets, painted) = Sheets();

        Main.player[Main.myPlayer] ??= new Player { active = true };
        bool day = Main.dayTime;
        Color skies = Main.ColorOfTheSkies;
        Main.dayTime = true;
        Main.ColorOfTheSkies = Color.White;
        try
        {
            var renderer = Renderer(fakes, sheets, painted);
            // Vanilla has not rendered the painted sheet when the first pages are built.
            bool ready = false;
            renderer.Horizon.Colours.Sheet = type => fakes.GetValueOrDefault(type);
            renderer.Horizon.Colours.Grass.ReadSheet = renderer.GrassTops.ReadSheet;
            renderer.Horizon.Colours.Grass.PaintedSheet = (type, paint)
                => ready ? renderer.GrassTops.PaintedSheet(type, paint) : null;
            var view = RendererChecks.View(Left + 60, Row - 2, false);
            RendererChecks.Settle(renderer, view);
            HorizonChecks.Pages(renderer, view);
            ready = true;
            renderer.UpdateChunks(null, view);
            HorizonChecks.Pages(renderer, view);

            var near = Tops(renderer);
            var far = new Dictionary<int, List<Vector3>>();
            foreach (var mesh in renderer.Horizon.Meshes)
                for (int i = 0; i < mesh.I; i += 3)
                {
                    var a = mesh.Vertices[mesh.Indices[i]];
                    var b = mesh.Vertices[mesh.Indices[i + 1]].Position;
                    var c = mesh.Vertices[mesh.Indices[i + 2]].Position;
                    if (a.Position.Y != -Row || b.Y != -Row || c.Y != -Row) continue;
                    int x = (int)((a.Position.X + b.X + c.X) / 3);
                    if (!far.TryGetValue(x, out var list)) far[x] = list = new();
                    list.Add(a.Color.ToVector3() * Renderer3D.SurfaceDaylight().ToVector3() * 255f);
                }

            var failures = new List<string>();
            for (int k = 0; k < count; k++)
            {
                ushort type = k < Types.Length ? Types[k] : TileID.CrimsonGrass;
                string name = TileID.Search.GetName(type) + (k < Types.Length ? "" : " (painted)");
                var xs = Enumerable.Range(Left + k * Wide, Wide).ToArray();
                Vector3 close = Mean(xs.Select(x => near[x]));
                Vector3 distant = Mean(xs.Where(far.ContainsKey).SelectMany(x => far[x]));
                float step = Vector3.Distance(close, distant);
                Console.WriteLine($"  {name,-32} near {Text(close)}, far {Text(distant)}, step {step,5:F1}");
                if (step > Seamless) failures.Add($"{name}: {step:F0}");
            }
            Checks.Assert(failures.Count == 0, "colour step where near meets far: " + string.Join("; ", failures));
        }
        finally
        {
            Main.dayTime = day;
            Main.ColorOfTheSkies = skies;
        }
    }

    // Where two faces of grass blocks share an edge - on a wall, a stair and under an
    // overhang - both sides of it are grass or both dirt, texel for texel, and no face
    // has the sheet's near-black outline. One renderer goes through the styles, as when
    // the setting is changed in game, and Stripes brings the sheet's sides back.
    public static void Joins()
    {
        SyntheticWorld.Build();
        if (typeof(Terraria.ObjectData.TileObjectData).GetField("_data", Any).GetValue(null) == null)
            Terraria.ObjectData.TileObjectData.Initialize();
        World3D.Reset();
        const int Floor = 90;
        for (int x = 8; x < 92; x++)
            for (int y = 50; y < 115; y++)
            {
                SyntheticWorld.Clear(x, y);
                SyntheticWorld.Wall(x, y, 0);
            }
        SyntheticWorld.Fill(16, Floor, 84, Floor + 4, TileID.Dirt);
        SyntheticWorld.Fill(28, 80, 31, Floor - 1, TileID.Dirt);                // a wall
        SyntheticWorld.Fill(42, 78, 54, 81, TileID.Dirt);                       // an overhang
        SyntheticWorld.Fill(51, 82, 54, Floor - 1, TileID.Dirt);
        for (int i = 0; i < 12; i++)                                            // a stair
            SyntheticWorld.Fill(62 + i, Floor - 1 - i / 2, 62 + i, Floor - 1, TileID.Dirt);
        for (int x = 9; x < 91; x++)
            for (int y = 51; y < 114; y++)
            {
                if (!Main.tile[x, y].HasTile) continue;
                bool open = false;
                for (int k = 0; k < 9; k++)
                    open |= !Main.tile[x + k % 3 - 1, y + k / 3 - 1].HasTile;
                if (open) SyntheticWorld.Set(x, y, TileID.Grass);
            }
        var (fakes, sheets, painted) = Sheets();

        bool day = Main.dayTime;
        Color skies = Main.ColorOfTheSkies;
        Main.player[Main.myPlayer] ??= new Player { active = true };
        Main.dayTime = true;
        Main.ColorOfTheSkies = Color.White;
        try
        {
            var renderer = Renderer(fakes, sheets, painted);
            foreach (var look in new[] { GrassStyle.Rim, GrassStyle.Stripes, GrassStyle.Skin })
            {
                renderer.WantedGrass = () => look;
                RendererChecks.Settle(renderer, RendererChecks.View(50, 85, false));
                bool sheetSides = renderer.Chunks.Any(chunk => chunk.Ranges.Any(
                    range => range.Layer == Layer.Opaque && range.Type == TileID.Grass));
                Checks.Assert(sheetSides == (look == GrassStyle.Stripes), $"{look}: sides from the tile sheet: {sheetSides}");
                if (look == GrassStyle.Stripes) continue;
                Seams(renderer, sheets[fakes[TileID.Grass]], look.ToString());
            }
        }
        finally
        {
            Main.dayTime = day;
            Main.ColorOfTheSkies = skies;
        }
    }

    private static void Seams(Renderer3D renderer, (Color[] Pixels, int Width) sheet, string look)
    {
        // Edge (by its middle) -> the 16 texels just inside it, per face that has it.
        var edges = new Dictionary<(int X, int Y, int Z), List<Color[]>>();
        var atlas = renderer.GrassTops.Sheet;
        int faces = 0, dark = 0;
        foreach (var chunk in renderer.Chunks)
            foreach (var range in chunk.Ranges)
            {
                if (range.Layer != Layer.GrassTop && !(range.Layer == Layer.Opaque && range.Type == TileID.Grass))
                    continue;
                var (pixels, width) = range.Layer == Layer.GrassTop ? atlas : sheet;
                int height = pixels.Length / width;
                for (int i = range.Start; i < range.Start + range.Count; i += 6)
                {
                    var p0 = chunk.CpuVertices[i];
                    var p1 = chunk.CpuVertices[i + 1];
                    var p3 = chunk.CpuVertices[i + 5];
                    Vector3 a = p1.Position - p0.Position, b = p3.Position - p0.Position;
                    Vector3 middle = p0.Position + (a + b) / 2;
                    // The scene built above, at depths it is extruded straight through.
                    if (Math.Abs(middle.Z - World3D.HomeZ) > 8 || middle.X < 17 || middle.X > 83) continue;
                    faces++;
                    Color Texel(float s, float t)
                    {
                        Vector2 uv = p0.TextureCoordinate + (p1.TextureCoordinate - p0.TextureCoordinate) * s
                            + (p3.TextureCoordinate - p0.TextureCoordinate) * t;
                        return pixels[(int)(uv.Y * height) * width + (int)(uv.X * width)];
                    }
                    for (int k = 0; k < 256; k++)
                    {
                        Color c = Texel((k % 16 + 0.5f) / 16f, (k / 16 + 0.5f) / 16f);
                        if (Math.Max(c.R, Math.Max(c.G, c.B)) < 40) dark++;
                    }
                    for (int side = 0; side < 4; side++)
                    {
                        // Sides of the quad: along a (t = 0 or 1), then along b (s = 0 or 1).
                        bool along = side < 2;
                        float at = side % 2;
                        Vector3 centre = p0.Position + (along ? a / 2 + b * at : b / 2 + a * at);
                        Vector3 run = along ? a : b;
                        var line = new Color[16];
                        for (int k = 0; k < 16; k++)
                        {
                            // In world order, so both faces count the same way.
                            float r = (k + 0.5f) / 16f;
                            if (run.X + run.Y + run.Z < 0) r = 1 - r;
                            float inward = Math.Abs(at - 0.5f / 16f);
                            line[k] = along ? Texel(r, inward) : Texel(inward, r);
                        }
                        var key = ((int)MathF.Round(centre.X * 2), (int)MathF.Round(centre.Y * 2),
                            (int)MathF.Round(centre.Z * 2));
                        if (!edges.TryGetValue(key, out var list)) edges[key] = list = new();
                        list.Add(line);
                    }
                }
            }
        static bool Green(Color c) => c.G > c.R;
        int joins = 0, broken = 0;
        foreach (var pair in edges.Values.Where(list => list.Count == 2))
        {
            joins++;
            if (!pair[0].Select(Green).SequenceEqual(pair[1].Select(Green))) broken++;
        }
        Console.WriteLine($"  {look}: {faces} faces, {joins} joins, {broken} broken, {dark} near-black texels");
        Checks.Assert(joins > 1000, $"{look}: too little grass checked ({joins} joins)");
        Checks.Assert(broken == 0 && dark == 0, $"{look}: {broken} broken joins, {dark} near-black texels");
    }

    private static Dictionary<int, Vector3> Tops(Dictionary<ushort, Texture2D> fakes,
        Dictionary<Texture2D, (Color[] Pixels, int Width)> sheets, Texture2D painted)
    {
        var renderer = Renderer(fakes, sheets, painted);
        RendererChecks.Settle(renderer, RendererChecks.View(Left + 60, Row - 2, false));
        return Tops(renderer);
    }

    // The installed game's sheets on fake textures, and a blue copy of the crimson one
    // standing in for vanilla's painted sheet.
    private static (Dictionary<ushort, Texture2D> Fakes, Dictionary<Texture2D, (Color[] Pixels, int Width)> Sheets,
        Texture2D Painted) Sheets()
    {
        var sheets = new Dictionary<Texture2D, (Color[] Pixels, int Width)>();
        var fakes = new Dictionary<ushort, Texture2D>();
        foreach (ushort type in Types)
        {
            var sheet = Xnb("Tiles_" + type);
            var fake = RendererChecks.FakeTexture(sheet.Width, sheet.Pixels.Length / sheet.Width);
            fakes[type] = fake;
            sheets[fake] = sheet;
        }
        var crimson = sheets[fakes[TileID.CrimsonGrass]];
        var painted = RendererChecks.FakeTexture(crimson.Width, crimson.Pixels.Length / crimson.Width);
        sheets[painted] = (crimson.Pixels.Select(c => new Color(c.B, c.G, c.R, c.A)).ToArray(), crimson.Width);
        return (fakes, sheets, painted);
    }

    private static Renderer3D Renderer(Dictionary<ushort, Texture2D> fakes,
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
        return renderer;
    }

    private static Dictionary<int, Vector3> Tops(Renderer3D renderer)
    {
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
                    if (min.Y != -Row || max.Y != -Row || (int)min.Z != World3D.HomeZ) // tops only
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
