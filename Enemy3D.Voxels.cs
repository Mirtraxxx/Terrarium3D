using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;

namespace Terrarium3D;

// Bosses built of blocks: one block for each dot of vanilla's sprite. The front is the sprite,
// what it never shows is made up from its colors. A model is a few parts that move on joints.
public static partial class Enemy3D
{
    // One block's color: a dot of the sprite, so that its glow and its dyes stay on it. Without light it is air.
    internal readonly record struct Cell(short X, short Y, byte Light)
    {
        public bool Full => Light > 0;
        public Cell Dim(float by) => this with { Light = (byte)Math.Clamp(Light * by, 1f, 255f) };
    }

    // Blocks as in the sprite: x to the right, y down, z out of the picture.
    internal sealed class Blocks(int width, int height, int depth)
    {
        public readonly int Width = width, Height = height, Depth = depth;
        private readonly Cell[] _cells = new Cell[width * height * depth];

        public Cell this[int x, int y, int z]
        {
            get => Inside(x, y, z) ? _cells[(z * Height + y) * Width + x] : default;
            set { if (Inside(x, y, z)) _cells[(z * Height + y) * Width + x] = value; }
        }

        public bool Full(int x, int y, int z) => this[x, y, z].Full;
        private bool Inside(int x, int y, int z) => x >= 0 && y >= 0 && z >= 0 && x < Width && y < Height && z < Depth;
    }

    internal sealed class Part
    {
        public float Dot; // px
        public Vector3 Joint; // in the sprite's dots, y down
        public VertexPositionColorTexture[] Vertices; // in dots from the joint, y up
        public int[] Indices;
        public VertexBuffer VertexBuffer;
        public IndexBuffer IndexBuffer;
    }

    // One frame of a sprite in dots of `Step` px.
    internal sealed class Dots
    {
        public readonly int Width, Height, Step;
        private readonly Color[] _colors;
        private readonly Rectangle _frame;
        private readonly float _sheetWidth, _sheetHeight;

        public Dots(Color[] pixels, Rectangle frame, int sheetWidth, int sheetHeight, int step = Texel)
        {
            (Step, _frame, _sheetWidth, _sheetHeight) = (step, frame, sheetWidth, sheetHeight);
            Width = (frame.Width + step - 1) / step;
            Height = (frame.Height + step - 1) / step;
            _colors = new Color[Width * Height];
            for (int y = 0; y < Height; y++)
                for (int x = 0; x < Width; x++)
                    _colors[y * Width + x] = pixels[Spot(y, frame.Height) * frame.Width + Spot(x, frame.Width)];
        }

        // The px of a dot that stands for it.
        private int Spot(int at, int size) => Math.Min(at * Step + Step / 2, size - 1);

        // Where the frame is in its sheet, in dots: a cell may show one of another frame.
        public Point Corner => new(_frame.X / Step, _frame.Y / Step);

        public Vector2 Texture(Cell c) => new((_frame.X + (c.X < Width ? Math.Min(c.X * Step + Step / 2, _frame.Width - 1) : c.X * Step + Step / 2) + 0.5f) / _sheetWidth,
            (_frame.Y + c.Y * Step + Step / 2 + 0.5f) / _sheetHeight);

        public Color this[int x, int y] => x < 0 || y < 0 || x >= Width || y >= Height ? default : _colors[y * Width + x];
        public bool Full(int x, int y) => this[x, y].A > 0;
        public static int Light(Color c) => c.R + c.G + c.B;
        public static Cell At(int x, int y) => new((short)x, (short)y, 255);

        // The dark line round the picture: a line in 2D, but a stripe over a body's side.
        private bool Outline(int x, int y)
            => Light(this[x, y]) < 200 && !(Full(x - 1, y) && Full(x + 1, y) && Full(x, y - 1) && Full(x, y + 1)
                && Full(x - 1, y - 1) && Full(x + 1, y - 1) && Full(x - 1, y + 1) && Full(x + 1, y + 1));

        // The dot, or the nearest one toward the middle where the outline is.
        public Cell Inner(int x, int y, float middle)
        {
            int way = x + 0.5f < middle ? 1 : -1, down = y * 2 < Height ? 1 : -1;
            for (int i = 0; i < 4; i++)
                if (Full(x + i * way, y) && !Outline(x + i * way, y))
                    return At(x + i * way, y);
            for (int i = 1; i < 4; i++)
                if (Full(x, y + i * down) && !Outline(x, y + i * down))
                    return At(x, y + i * down);
            return At(Full(x, y) ? x : (int)middle, y);
        }

        // Its dots from dark to light, to color what it does not show.
        public Cell[] Tones(int darkest, bool gray = false)
        {
            var found = new List<Cell>();
            for (int y = 0; y < Height; y++)
                for (int x = 0; x < Width; x++)
                    if (Full(x, y) && Light(this[x, y]) >= darkest && !(gray && this[x, y].R > this[x, y].G * 1.3f))
                        found.Add(At(x, y));
            return found.Count == 0 ? [At(0, 0)] : found.OrderBy(c => Light(this[c.X, c.Y])).ToArray();
        }

        // Lying on its side, its left end down. `Upright` undoes it.
        public Dots Lying()
        {
            var turned = new Color[_colors.Length];
            for (int y = 0; y < Height; y++)
                for (int x = 0; x < Width; x++)
                    turned[(Width - 1 - x) * Height + y] = this[x, y];
            return new Dots(turned, new Rectangle(0, 0, Height, Width), 1, 1, 1);
        }

        public static Blocks Upright(Blocks b)
        {
            var up = new Blocks(b.Height, b.Width, b.Depth);
            for (int z = 0; z < b.Depth; z++)
                for (int y = 0; y < b.Height; y++)
                    for (int x = 0; x < b.Width; x++)
                        if (b[x, y, z] is { Full: true } c)
                            up[b.Height - 1 - y, x, z] = new Cell((short)(b.Height - 1 - c.Y), c.X, c.Light);
            return up;
        }
    }

    private static Cell Tone(Cell[] tones, float light)
        => tones[(int)(Math.Clamp(light, 0f, 0.999f) * tones.Length)];

    // -1 to 1, the same for blocks that are close together.
    private static float Grain(int x, int y, int z)
    {
        uint h = (uint)(x * 73856093 ^ y * 19349663 ^ z * 83492791);
        h = (h ^ h >> 13) * 1274126177;
        return (h >> 16 & 255) / 127.5f - 1f;
    }

    private static readonly (int X, int Y, int Z, float Light)[] Faces =
    {
        (0, -1, 0, 1f), (0, 1, 0, 0.62f), (0, 0, 1, 0.96f), (0, 0, -1, 0.84f), (1, 0, 0, 0.86f), (-1, 0, 0, 0.86f),
    };

    // The faces that touch air, darker in corners. Null when all is air.
    internal static Part Build(Blocks b, Dots dots, Vector3 joint)
    {
        var vertices = new List<VertexPositionColorTexture>();
        var indices = new List<int>();
        Span<Vector3> corner = stackalloc Vector3[4];
        Span<float> open = stackalloc float[4];
        for (int z = 0; z < b.Depth; z++)
            for (int y = 0; y < b.Height; y++)
                for (int x = 0; x < b.Width; x++)
                {
                    Cell cell = b[x, y, z];
                    if (!cell.Full)
                        continue;
                    Vector2 texture = dots.Texture(cell);
                    foreach ((int nx, int ny, int nz, float light) in Faces)
                    {
                        int ax = x + nx, ay = y + ny, az = z + nz;
                        if (b.Full(ax, ay, az))
                            continue;
                        // u and v run along the face
                        (int ux, int uy, int uz) = nx != 0 ? (0, 1, 0) : (1, 0, 0);
                        (int vx, int vy, int vz) = nz != 0 ? (0, 1, 0) : (0, 0, 1);
                        for (int i = 0; i < 4; i++)
                        {
                            int u = i is 1 or 2 ? 1 : -1, v = i >= 2 ? 1 : -1;
                            bool one = b.Full(ax + ux * u, ay + uy * u, az + uz * u), two = b.Full(ax + vx * v, ay + vy * v, az + vz * v);
                            bool both = b.Full(ax + ux * u + vx * v, ay + uy * u + vy * v, az + uz * u + vz * v);
                            open[i] = 1f - 0.13f * (one && two ? 3 : (one ? 1 : 0) + (two ? 1 : 0) + (both ? 1 : 0));
                            Vector3 at = new Vector3(x + 0.5f, y + 0.5f, z + 0.5f)
                                + new Vector3(nx + ux * u + vx * v, ny + uy * u + vy * v, nz + uz * u + vz * v) / 2f - joint;
                            corner[i] = new Vector3(at.X, -at.Y, at.Z);
                        }
                        int first = vertices.Count;
                        for (int i = 0; i < 4; i++)
                        {
                            float shade = cell.Light / 255f * light * open[i];
                            vertices.Add(new(corner[i], new Color(shade, shade, shade, 1f), texture));
                        }
                        int turn = open[0] + open[2] < open[1] + open[3] ? 1 : 0; // split along the lighter corners
                        foreach (int i in (ReadOnlySpan<int>)[0, 1, 2, 0, 2, 3])
                            indices.Add(first + (i + turn) % 4);
                    }
                }
        return vertices.Count == 0 ? null : new Part { Dot = dots.Step, Joint = joint, Vertices = vertices.ToArray(), Indices = indices.ToArray() };
    }

    private static readonly Dictionary<(Texture2D, Rectangle, Delegate), Part[]> Models = new();
    private static readonly Dictionary<(Texture2D, Rectangle, Delegate), Task<Part[]>> Making = new();
    private static readonly Dictionary<(Texture2D, Delegate), Part[]> Latest = new();
    private static ulong _modelTick;

    internal static void DisposeModels()
    {
        foreach (Part[] model in Models.Values)
            foreach (Part part in model ?? [])
            {
                part?.VertexBuffer?.Dispose();
                part?.IndexBuffer?.Dispose();
            }
        Models.Clear();
        Making.Clear();
        Latest.Clear();
    }

    // Made once for each frame, from the texture in use (resource packs too). That takes longer than the
    // game has for a frame, so it is done beside it: until then the last pose stands in, or null, as when
    // it is not laid out as `build` expects or is not there.
    private static Part[] ModelOf(GraphicsDevice gd, Texture2D texture, Rectangle frame, Func<Dots, Part[]> build, int step = Texel)
    {
        var key = (texture, frame, (Delegate)build);
        if (Models.TryGetValue(key, out Part[] model))
        {
            if (model != null)
                Latest[(texture, build)] = model;
            return model;
        }
        if (Models.Count > 300) // textures were reloaded over and over
            DisposeModels();
        // One a tick is read or sent to the graphics card: a boss of many parts would stop the game.
        bool begun = Making.TryGetValue(key, out Task<Part[]> making);
        if (_modelTick == Main.GameUpdateCount || begun && !making.IsCompleted)
            return Latest.GetValueOrDefault((texture, build));
        _modelTick = Main.GameUpdateCount;
        if (!begun)
        {
            Color[] pixels;
            try
            {
                pixels = new Color[frame.Width * frame.Height];
                texture.GetData(0, frame, pixels, 0, pixels.Length);
            }
            catch { return Models[key] = null; }
            while (frame.Width / step * (frame.Height / step) > 26000) // the largest are built of larger blocks
                step += Texel;
            var dots = new Dots(pixels, frame, texture.Width, texture.Height, step);
            Making[key] = Task.Run(() => build(dots));
            return Latest.GetValueOrDefault((texture, build));
        }
        Making.Remove(key);
        model = making.IsCompletedSuccessfully ? making.Result : null;
        _ = making.Exception; // looked at
        foreach (Part part in model ?? [])
        {
            if (part == null)
                continue;
            part.VertexBuffer = new VertexBuffer(gd, VertexPositionColorTexture.VertexDeclaration, part.Vertices.Length, BufferUsage.WriteOnly);
            part.VertexBuffer.SetData(part.Vertices);
            part.IndexBuffer = new IndexBuffer(gd, IndexElementSize.ThirtyTwoBits, part.Indices.Length, BufferUsage.WriteOnly);
            part.IndexBuffer.SetData(part.Indices);
            part.Vertices = null;
        }
        if (model != null)
            Latest[(texture, build)] = model;
        return Models[key] = model;
    }

    private static readonly BlendState Unseen = new() { ColorWriteChannels = ColorWriteChannels.None };

    // The parts at `at`, from dots to the world. `lights` is a sheet laid out as `tex` that shines on
    // them by day as by night, and through a body that has faded out; `skin` is shown instead of `tex`.
    private static void DrawModel(GraphicsDevice gd, AlphaTestEffect effect, Texture2D tex, Part[] model, ReadOnlySpan<Matrix> at, float distance,
        Color shade, Texture2D lights = null, Color? shine = null, Texture2D skin = null)
    {
        float clear = Clearness(Matrix.Invert(effect.View).Translation, TerrariumSystem.Player.Position, MathF.Max(0f, distance));
        shade *= clear;
        Matrix outer = effect.World;
        void Show(ReadOnlySpan<Matrix> at, Texture2D sheet, Color color)
        {
            effect.Texture = sheet;
            effect.DiffuseColor = new Vector3(color.R, color.G, color.B) / Math.Max((byte)1, color.A); // colors carry their alpha
            effect.Alpha = color.A / 255f;
            for (int i = 0; i < model.Length; i++)
            {
                if (model[i] == null)
                    continue;
                effect.World = at[i] * outer;
                gd.SetVertexBuffer(model[i].VertexBuffer);
                gd.Indices = model[i].IndexBuffer;
                foreach (EffectPass pass in effect.CurrentTechnique.Passes)
                {
                    pass.Apply();
                    gd.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, model[i].VertexBuffer.VertexCount, 0, model[i].IndexBuffer.IndexCount / 3);
                }
            }
        }
        if (shade.A is > 0 and < 255) // seen through: its nearest faces only, or all of them would add up
        {
            BlendState blend = gd.BlendState;
            DepthStencilState depth = gd.DepthStencilState;
            gd.BlendState = Unseen;
            gd.DepthStencilState = DepthStencilState.Default;
            Show(at, skin ?? tex, shade);
            gd.BlendState = blend;
            gd.DepthStencilState = depth;
        }
        if (shade.A > 0)
            Show(at, skin ?? tex, shade);
        if (lights != null && lights.Width == tex.Width && lights.Height == tex.Height && (shine ?? Color.White) * clear is { A: > 0 } bright)
            Show(at, lights, bright);
        effect.World = outer;
        effect.DiffuseColor = Vector3.One;
        effect.Alpha = 1f;
    }

    // Stands `up` along a way, its front turned to `ahead` as far as that allows. As seen by whoever
    // `ahead` points at it first turns in the picture, as vanilla's sprite, then leans toward them.
    internal static Matrix Stand(Vector3 up, Vector3 ahead)
    {
        Vector3 flat = up - ahead * Vector3.Dot(up, ahead);
        flat = flat.LengthSquared() > 1e-6f ? Vector3.Normalize(flat) : Vector3.Up; // straight at them: the back of a hand on top
        Vector3 x = Vector3.Cross(flat, ahead), z = Vector3.Cross(x, up);
        return new Matrix(x.X, x.Y, x.Z, 0f, up.X, up.Y, up.Z, 0f, z.X, z.Y, z.Z, 0f, 0f, 0f, 0f, 1f);
    }
}
