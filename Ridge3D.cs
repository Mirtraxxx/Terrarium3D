using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.ID;
using BiomeKind = Terrarium3D.BiomeBackground3D.BiomeKind;

namespace Terrarium3D;

// The land beyond the glass: blocks of the world's own ground, going on from the very row
// the world ends at and rising into the biome's foothills. Scenery: nobody stands on it.
internal sealed class Ridge3D : IDisposable
{
    internal const int PageWidth = 32, Deep = 144, Fine = 48, Around = 72; // Fine: beyond it blocks come in twos
    private const int Span = 576, Wall = 24, Cliff = 280;
    private const ushort None = ushort.MaxValue; // no ground found: dirt is type 0

    // One tile column where the world ends, at the front glass (0) and the back one (1).
    internal struct Column
    {
        public float Ground, Water; // the smoothed 2D ground row; the water's surface, 0 without any
        public BiomeKind Main, Other;
        public float Mix;           // how much of Other
        public int Row0, Row1;
        public ushort Type0, Type1;
        public readonly int Row(int side) => side == 0 ? Row0 : Row1;
        public readonly ushort Type(int side) => side == 0 ? Type0 : Type1;
    }

    // Material: the tile type doubled, plus 1 for its upright faces.
    internal const int WaterMaterial = -1;
    internal readonly record struct Range(int Material, int Start, int Count);
    internal sealed record Mesh(VertexPositionColorTexture[] Vertices, List<Range> Ranges, float Low, float High);

    private sealed class Page
    {
        public int Step, Wanted, Generation = -1;
        public VertexBuffer Buffer;
        public Mesh Mesh;
        public Task<Mesh> Job;
        public int JobStep, JobGeneration;
    }

    private readonly Dictionary<int, Page> _pages = new();
    private readonly Dictionary<int, Column> _columns = new();
    private readonly Dictionary<int, Texture2D> _textures = new();
    private readonly List<int> _gone = new();
    private int _world = int.MinValue, _depth, _generation;
    private LandShape _land;
    private GroundShape _ground;
    private GrassStyle _grass;

    internal bool Idle { get; private set; }

    // ---- what the land is made of ----

    private static ushort TypeOf(BiomeKind kind) => kind switch
    {
        BiomeKind.Snow => TileID.SnowBlock,
        BiomeKind.Jungle => TileID.JungleGrass,
        BiomeKind.Crimson => TileID.CrimsonGrass,
        BiomeKind.Corrupt => TileID.CorruptGrass,
        BiomeKind.Hallow => TileID.HallowedGrass,
        BiomeKind.Desert or BiomeKind.Ocean => TileID.Sand,
        BiomeKind.Mushroom => TileID.MushroomGrass,
        _ => TileID.Grass
    };

    private static ushort Under(ushort type) => !GrassTop3D.IsGrass(type) ? type
        : type is TileID.JungleGrass or TileID.MushroomGrass or TileID.CorruptJungleGrass or TileID.CrimsonJungleGrass ? TileID.Mud : TileID.Dirt;

    internal Column Capture(int x, int depth, BiomeBackground3D biomes)
    {
        if (_columns.TryGetValue(x, out Column known))
            return known;
        int tx = Math.Clamp(x, 1, Main.maxTilesX - 2);
        var sample = biomes.SampleSurface(tx);
        var (ground, _, water, _, _) = HorizonGeometry3D.Snapshot.Probe(tx, depth);
        Column c = new() { Ground = sample.GroundY, Water = water, Main = sample.Primary, Other = sample.Secondary, Mix = sample.SecondaryWeight };
        bool ocean = water > 0 && World3D.IsOceanBand(tx, ground);
        // Water goes on out there only if it reaches the glass.
        if (water > 0 && Relief3D.Dry(tx, (int)water, 0, depth) && Relief3D.Dry(tx, (int)water, depth - 1, depth))
            c.Water = 0;
        for (int side = 0; side < 2; side++)
        {
            int z = side == 0 ? 0 : depth - 1, round = Relief3D.GroundRow(tx, z, depth);
            int row = round >= 0 ? round : ground - (ocean ? World3D.OceanDeltaValue(tx, z, depth / 2) : World3D.ValleyRimRaise(depth, tx, z));
            ushort type = None;
            // The rule above can be a row or two off what really stands there.
            for (int y = Math.Max(1, row - 6); y <= row + 10; y++)
                if (World3D.TryGetTileType(tx, y, z, out ushort found) && Ramps3D.IsGround(found))
                {
                    (row, type) = (y, found);
                    break;
                }
            if (side == 0) (c.Row0, c.Type0) = (row, type);
            else (c.Row1, c.Type1) = (row, type);
        }
        return _columns[x] = c;
    }

    // ---- shape ----

    // Height of the land `dz` blocks beyond the glass: the real edge at 0, foothills farther out.
    // `columns` starts Around columns left of `left`.
    internal static int Height(ReadOnlySpan<Column> columns, int left, int side, int depth, int x, int dz)
    {
        int at = x - left + Around;
        ref readonly Column c = ref columns[Math.Clamp(at, 0, columns.Length - 1)];
        int rim = -c.Row(side);
        if (dz <= 0)
            return rim;
        // Farther out the land is like that of columns to one side, and smoother: no cliff goes on in a straight line.
        float z = side == 0 ? -dz : depth + dz, away = Math.Min(1f, dz / 30f);
        int like = at + (int)MathF.Round(64f * away * (BiomeBackground3D.SmoothNoise(x * 0.022f, z * 0.045f, 421) - 0.5f));
        int half = 4 + (int)(26f * away), step = 1 + half / 8, count = 0;
        float mean = 0f, ground = 0f;
        for (int k = like - half; k <= like + half; k += step, count++)
        {
            ref readonly Column near = ref columns[Math.Clamp(k, 0, columns.Length - 1)];
            (mean, ground) = (mean - near.Row(side), ground - near.Ground);
        }
        float land = MathHelper.Lerp(rim, mean / count, Math.Min(1f, dz / 10f));
        land = MathHelper.Lerp(land, ground / count, MathHelper.SmoothStep(0f, 1f, Math.Min(1f, dz / 44f)));
        float t = MathF.Pow(Math.Min(1f, dz / 142f), 0.82f);
        float rise = BiomeBackground3D.RidgeProfile(c.Main, x, z, t);
        if (c.Mix > 0.02f)
            rise = MathHelper.Lerp(rise, BiomeBackground3D.RidgeProfile(c.Other, x, z, t), c.Mix);
        float bumps = (BiomeBackground3D.SmoothNoise(x * 0.085f, z * 0.085f, 433) - 0.5f) * 3.4f * Math.Min(1f, dz / 14f);
        return (int)MathF.Floor(land + rise + bumps + 0.5f);
    }

    private const float OutsideHaze = 0.22f;
    private static readonly Vector3 OutsideTint = new(0.8f, 0.86f, 0.98f);

    private static ushort TypeAt(in Column c, int side, int x, int dz)
    {
        float patch = BiomeBackground3D.SmoothNoise(x * 0.11f, dz * 0.11f + side * 500f, 439);
        ushort rim = c.Type(side);
        if (rim != None && dz < 2f + 22f * patch)
            return rim; // what the world ends in goes on a little
        float speck = ((x * 73856093 ^ dz * 19349663) >> 7 & 15) / 15f;
        return TypeOf(c.Mix > 0.02f && patch * 0.75f + speck * 0.25f < c.Mix ? c.Other : c.Main);
    }

    // Reads only its arguments: runs on a worker.
    internal static Mesh Build(Column[] columns, int left, int right, int depth, int step, float drop, bool wild)
    {
        var faces = new Dictionary<int, List<VertexPositionColorTexture>>();
        float low = float.MaxValue, high = float.MinValue;
        List<VertexPositionColorTexture> Of(int material)
            => CollectionsMarshal.GetValueRefOrAddDefault(faces, material, out _) ??= new();

        void Quad(int material, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector2 ua, Vector2 ub, Vector2 uc, Vector2 ud, float shade, bool tinted)
        {
            var to = Of(material);
            VertexPositionColorTexture V(Vector3 p, Vector2 u)
            {
                low = Math.Min(low, p.Y); high = Math.Max(high, p.Y);
                Color colour = tinted ? GrassTop3D.Tint(Color.White, (int)p.X, 0, (int)p.Z) : Color.White;
                return new(p, new Color(colour.ToVector3() * shade), u);
            }
            var (va, vb, vc, vd) = (V(a, ua), V(b, ub), V(c, uc), V(d, ud));
            to.Add(va); to.Add(vb); to.Add(vc); to.Add(va); to.Add(vc); to.Add(vd);
        }

        // An upright face under the edge a-b, down to `bottom`: the ground's own side on the first row, soil below.
        void Upright(ushort type, Vector3 a, Vector3 b, int top, float bottom, bool alongX, float shade)
        {
            void Part(int material, Vector3 p, Vector3 q, float to, int size)
            {
                if (Math.Max(p.Y, q.Y) - to < 0.001f)
                    return;
                Vector2 U(float x, float y, float z) => new((alongX ? x : z) / size, -y / size);
                Quad(material, p, q, new(q.X, to, q.Z), new(p.X, to, p.Z), U(p.X, p.Y, p.Z), U(q.X, q.Y, q.Z), U(q.X, to, q.Z), U(p.X, to, p.Z), shade, false);
            }
            ushort soil = Under(type);
            bool grass = soil != type;
            float first = Math.Max(bottom, top - 1);
            Part(type * 2 + 1, a, b, first, grass && wild ? 8 : 4);
            if (bottom < first)
                Part(soil * 2 + 1, new(a.X, first, a.Z), new(b.X, first, b.Z), bottom, 4);
        }

        for (int side = 0; side < 2; side++)
        for (int band = 0; band < 2; band++)
        {
            int s = band == 0 ? step : Math.Max(step, 2), from = band == 0 ? 0 : Fine, to = band == 0 ? Fine : Deep;
            int nx = (right - left + s - 1) / s, nz = (to - from) / s;
            var heights = new int[(nx + 2) * (nz + 2)];
            var types = new ushort[nx * nz];
            for (int i = -1; i <= nx; i++)
                for (int k = -1; k <= nz; k++)
                    heights[(i + 1) * (nz + 2) + k + 1] = Height(columns, left, side, depth, left + i * s, from + k * s);
            for (int i = 0; i < nx; i++)
                for (int k = 0; k < nz; k++)
                    types[i * nz + k] = TypeAt(columns[i * s + Around], side, left + i * s, from + k * s);
            int H(int i, int k) => heights[(i + 1) * (nz + 2) + k + 1];
            float X(int i) => Math.Min(left + i * s, right);
            float Z(int k) => side == 0 ? -(from + k * s) : depth + from + k * s;
            float Water(int i) => columns[Math.Clamp(i, 0, nx - 1) * s + Around].Water;
            bool Wet(int i, int h) => Water(i) > 0 && h < -Water(i);
            // The Ground Shape setting, as the blocks nearby have it: an edge drops where the land is lower.
            // Coarse blocks far off drop all the way to it, or their walls would stripe the hills.
            bool smooth = s > 1 && drop > 0f;
            float Corner(int i, int k, int di, int dk)
            {
                int h = H(i, k), a = H(i + di, k), b = H(i, k + dk), c = H(i + di, k + dk);
                if (smooth)
                    return Math.Min(h, Math.Min(a, Math.Min(b, c)));
                return drop == 0f || Math.Max(a, Math.Max(b, c)) > h || Math.Min(a, Math.Min(b, c)) == h
                    || Wet(i, h) || Wet(i, Math.Min(a, Math.Min(b, c))) ? h : h - drop;
            }

            for (int k = 0; k < nz; k++)
            {
                float z0 = Z(k), z1 = Z(k + 1);
                for (int i = 0; i < nx;)
                {
                    int h = H(i, k);
                    ushort type = types[i * nz + k];
                    bool grass = Under(type) != type;
                    float y00 = Corner(i, k, -1, -1), y10 = Corner(i, k, 1, -1), y11 = Corner(i, k, 1, 1), y01 = Corner(i, k, -1, 1);
                    bool flat = y00 == h && y10 == h && y11 == h && y01 == h;
                    int end = i + 1, near = H(i, k - 1), far = H(i, k + 1);
                    while (flat && end < nx && H(end, k) == h && types[end * nz + k] == type && H(end, k - 1) == near && H(end, k + 1) == far
                        && (drop == 0f || Corner(end, k, -1, -1) == h && Corner(end, k, 1, -1) == h
                            && Corner(end, k, 1, 1) == h && Corner(end, k, -1, 1) == h))
                        end++;
                    float x0 = X(i), x1 = X(end);
                    Vector3 p00 = new(x0, y00, z0), p10 = new(x1, y10, z0), p11 = new(x1, y11, z1), p01 = new(x0, y01, z1);
                    Vector2 T(Vector3 p) => new(p.X / 4f, p.Z / 4f);
                    float light = flat ? 1f : 0.9f;
                    // The odd corner gets its own triangle, like on the real ramps.
                    if (y00 == h - drop == (y11 == h - drop))
                        Quad(type * 2, p00, p10, p11, p01, T(p00), T(p10), T(p11), T(p01), light, grass && wild);
                    else
                        Quad(type * 2, p10, p11, p01, p00, T(p10), T(p11), T(p01), T(p00), light, grass && wild);
                    if (near < h && !smooth || k == 0 && band == 1)
                        Upright(type, p00, p10, h, Math.Min(near, h) - (k == 0 ? 3 : 0), true, 0.66f);
                    if (k == 0 && band == 0) // seen where the world's last blocks are dug away
                        Upright(type, p00, p10, h, h - Wall, true, 0.66f);
                    if (k == nz - 1 && band == 1)
                        Upright(type, p01, p11, h, h - Cliff, true, 0.5f);
                    else if (far < h && !smooth || k == nz - 1)
                        Upright(type, p01, p11, h, Math.Min(far, h) - (k == nz - 1 ? 3 : 0), true, 0.66f);
                    int west = H(i - 1, k), east = H(end, k);
                    if (west < h && !smooth || i == 0)
                        Upright(type, p00, p01, h, Math.Min(west, h) - (i == 0 ? 3 : 0), false, 0.85f);
                    if (east < h && !smooth || end == nx)
                        Upright(type, p10, p11, h, Math.Min(east, h) - (end == nx ? 3 : 0), false, 0.85f);
                    for (int w = i; w < end;)
                    {
                        int stop = w + 1;
                        while (stop < end && Water(stop) == Water(w)) stop++;
                        if (Wet(w, h))
                        {
                            float y = -Water(w), a = X(w), b = X(stop);
                            Quad(WaterMaterial, new(a, y, z0), new(b, y, z0), new(b, y, z1), new(a, y, z1),
                                default, default, default, default, 1f, false);
                        }
                        w = stop;
                    }
                    i = end;
                }
            }
        }

        var ranges = new List<Range>(faces.Count);
        int total = 0;
        foreach (var list in faces.Values) total += list.Count;
        var vertices = new VertexPositionColorTexture[total];
        int start = 0;
        foreach (var (material, list) in faces)
        {
            list.CopyTo(vertices, start);
            ranges.Add(new(material, start, list.Count));
            start += list.Count;
        }
        return new(vertices, ranges, low, high);
    }

    // ---- streaming ----

    private static int StepFor(int away, int current)
    {
        // A page changes only once it is well past the line, so walking to and fro rebuilds nothing.
        int near = current == 1 ? 144 : 112, middle = current is 1 or 2 ? 304 : 272;
        return away <= near ? 1 : away <= middle ? 2 : 4;
    }

    internal void Update(GraphicsDevice gd, int px, int depth, BiomeBackground3D biomes, GrassStyle grass)
    {
        if (_world != Main.worldID || _depth != depth)
        {
            Clear();
            (_world, _depth) = (Main.worldID, depth);
        }
        LandShape land = Relief3D.Shape;
        GroundShape ground = Ramps3D.Wanted();
        if (land != _land || ground != _ground || grass != _grass)
        {
            (_land, _ground, _grass) = (land, ground, grass);
            _columns.Clear();
            _generation++;
        }

        int first = Math.Max(0, px - Span) / PageWidth, last = Math.Min(Main.maxTilesX - 1, px + Span) / PageWidth;
        _gone.Clear();
        foreach (var (key, page) in _pages)
            if (key < first - 1 || key > last + 1)
                _gone.Add(key);
        foreach (int key in _gone)
        {
            _pages[key].Buffer?.Dispose();
            _pages.Remove(key);
        }

        int running = 0, uploads = 0;
        foreach (var page in _pages.Values)
            if (page.Job is { IsCompleted: false })
                running++;
        Idle = running == 0;
        int center = px / PageWidth;
        for (int away = 0; away <= Math.Max(last - center, center - first); away++)
            for (int turn = 0; turn < (away == 0 ? 1 : 2); turn++)
            {
                int key = turn == 0 ? center + away : center - away;
                if (key < first || key > last)
                    continue;
                ref Page page = ref CollectionsMarshal.GetValueRefOrAddDefault(_pages, key, out _);
                page ??= new Page();
                if (page.Job is { IsCompleted: true } && uploads < 2)
                {
                    uploads++;
                    Mesh mesh = page.Job.GetAwaiter().GetResult();
                    page.Job = null;
                    (page.Step, page.Generation) = (page.JobStep, page.JobGeneration);
                    page.Buffer?.Dispose();
                    page.Buffer = null;
                    page.Mesh = mesh with { Vertices = null };
                    if (mesh.Vertices.Length > 0)
                    {
                        page.Buffer = new VertexBuffer(gd, VertexPositionColorTexture.VertexDeclaration, mesh.Vertices.Length, BufferUsage.WriteOnly);
                        page.Buffer.SetData(mesh.Vertices);
                    }
                }
                int left = key * PageWidth, step = StepFor(Math.Abs(left + PageWidth / 2 - px), page.Step);
                if (page.Job != null || page.Generation == _generation && page.Step == step)
                {
                    Idle &= page.Job == null;
                    continue;
                }
                Idle = false;
                if (running >= 2)
                    continue;
                running++;
                int right = Math.Min(left + PageWidth, Main.maxTilesX);
                var columns = new Column[right - left + 2 * Around];
                for (int i = 0; i < columns.Length; i++)
                    columns[i] = Capture(left - Around + i, depth, biomes);
                float drop = Ramps3D.DropOf(ground);
                bool wild = grass == GrassStyle.Wild;
                (page.JobStep, page.JobGeneration) = (step, _generation);
                page.Job = Task.Run(() => Build(columns, left, right, depth, step, drop, wild));
            }
    }

    // ---- drawing ----

    // The block's picture as the world draws it, on a texture that repeats every 4 (or 8) blocks.
    private Texture2D TextureFor(GraphicsDevice gd, int material, GrassTop3D grass, Func<ushort, Texture2D> sheetOf)
    {
        if (_textures.TryGetValue(material, out Texture2D known))
            return known;
        ushort type = (ushort)(material >> 1);
        bool side = (material & 1) != 0;
        Texture2D sheet = sheetOf(type);
        if (sheet == null)
            return null;
        int size = 64;
        Color[] pixels = GrassTop3D.IsGrass(type) ? grass.Swatch(type, sheet, side, out size) : null;
        if (pixels == null)
        {
            if (GrassTop3D.IsGrass(type) && (sheet = sheetOf(Under(type))) == null)
                return null;
            size = 64;
            Color[] cell = sheet.Width >= 34 && sheet.Height >= 34 ? grass.ReadSheet(sheet, new Rectangle(18, 18, 16, 16)) : null;
            if (cell == null)
                return null;
            pixels = new Color[size * size];
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = cell[i / size % 16 * 16 + i % size % 16];
        }
        var texture = new Texture2D(gd, size, size);
        texture.SetData(pixels);
        return _textures[material] = texture;
    }

    private GrassStyle _drawnGrass;
    private readonly List<(int Material, Page Page, int Start, int Count)> _draws = new();

    internal void Draw(GraphicsDevice gd, BasicEffect effect, Texture2D white, BoundingFrustum frustum,
        GrassTop3D grass, Func<ushort, Texture2D> sheetOf, Color daylight)
    {
        if (_drawnGrass != grass.Style)
        {
            _drawnGrass = grass.Style;
            DropTextures();
        }
        _draws.Clear();
        foreach (var (key, page) in _pages)
        {
            if (page.Buffer == null)
                continue;
            int left = key * PageWidth;
            if (!frustum.Intersects(new BoundingBox(new(left, page.Mesh.Low, -Deep), new(left + PageWidth, page.Mesh.High, _depth + Deep))))
                continue;
            foreach (var range in page.Mesh.Ranges)
                _draws.Add((range.Material, page, range.Start, range.Count));
        }
        if (_draws.Count == 0)
            return;
        _draws.Sort(static (a, b) => a.Material.CompareTo(b.Material));

        var rasterizer = gd.RasterizerState;
        var sampler = gd.SamplerStates[0];
        var texture = effect.Texture;
        var diffuse = effect.DiffuseColor;
        float fogStart = effect.FogStart;
        try
        {
            // Land nobody can reach stands in a light haze from the glass on, so the edge of the
            // playable ground shows. It is the sky's own haze and still ends where the fog ends:
            // right at night, and no rim against the far hills.
            effect.FogStart = MathF.Min(fogStart, -effect.FogEnd * OutsideHaze / (1f - OutsideHaze));
            gd.RasterizerState = RasterizerState.CullNone;
            int bound = int.MinValue;
            foreach (var (material, page, start, count) in _draws)
            {
                if (material != bound)
                {
                    bound = material;
                    Texture2D picture = material == WaterMaterial ? null : TextureFor(gd, material, grass, sheetOf);
                    Vector3 plain = material == WaterMaterial ? HorizonGeometry3D.Blue.ToVector3()
                        : picture == null ? HorizonGeometry3D.Palette((ushort)(material >> 1)).ToVector3() : Vector3.One;
                    effect.Texture = picture ?? white;
                    effect.DiffuseColor = daylight.ToVector3() * plain * OutsideTint;
                    effect.CurrentTechnique.Passes[0].Apply();
                    gd.SamplerStates[0] = SamplerState.PointWrap;
                }
                gd.SetVertexBuffer(page.Buffer);
                gd.DrawPrimitives(PrimitiveType.TriangleList, start, count / 3);
            }
        }
        finally
        {
            gd.SetVertexBuffer(null);
            gd.RasterizerState = rasterizer;
            gd.SamplerStates[0] = sampler;
            effect.Texture = texture;
            effect.DiffuseColor = diffuse;
            effect.FogStart = fogStart;
        }
    }

    private void DropTextures()
    {
        foreach (var texture in _textures.Values)
            texture.Dispose();
        _textures.Clear();
    }

    private void Clear()
    {
        foreach (var page in _pages.Values)
            page.Buffer?.Dispose();
        _pages.Clear();
        _columns.Clear();
    }

    public void Dispose()
    {
        Clear();
        DropTextures();
        _world = int.MinValue;
    }
}
