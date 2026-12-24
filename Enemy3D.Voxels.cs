using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;

namespace Terrarium3D;

// Bosses built of blocks: one block for each dot of vanilla's sprite. The front is the sprite,
// what it never shows is made up from its colors. A model is a few parts that move on joints.
public static partial class Enemy3D
{
    // Blocks as in the sprite: x to the right, y down, z out of the picture. Clear ones are air.
    internal sealed class Blocks(int width, int height, int depth)
    {
        public readonly int Width = width, Height = height, Depth = depth;
        private readonly Color[] _cells = new Color[width * height * depth];

        public Color this[int x, int y, int z]
        {
            get => Inside(x, y, z) ? _cells[(z * Height + y) * Width + x] : default;
            set { if (Inside(x, y, z)) _cells[(z * Height + y) * Width + x] = value; }
        }

        public bool Full(int x, int y, int z) => this[x, y, z].A > 0;
        private bool Inside(int x, int y, int z) => x >= 0 && y >= 0 && z >= 0 && x < Width && y < Height && z < Depth;
    }

    internal sealed class Part
    {
        public Vector3 Joint; // in the sprite's dots, y down
        public VertexPositionColorTexture[] Vertices; // in dots from the joint, y up
        public int[] Indices;
        public VertexBuffer VertexBuffer;
        public IndexBuffer IndexBuffer;
    }

    // One frame of a sprite, a color for each dot.
    internal sealed class Dots
    {
        public readonly int Width, Height;
        private readonly Color[] _colors;

        public Dots(Color[] pixels, int width, int height)
        {
            Width = width / Texel;
            Height = height / Texel;
            _colors = new Color[Width * Height];
            for (int y = 0; y < Height; y++)
                for (int x = 0; x < Width; x++)
                    _colors[y * Width + x] = pixels[y * Texel * width + x * Texel];
        }

        public Color this[int x, int y] => x < 0 || y < 0 || x >= Width || y >= Height ? default : _colors[y * Width + x];
        public bool Full(int x, int y) => this[x, y].A > 127;
        public static int Light(Color c) => c.R + c.G + c.B;

        // The dark line round the picture: a line in 2D, but a stripe over a body's side.
        private bool Outline(int x, int y)
            => Light(this[x, y]) < 144 && !(Full(x - 1, y) && Full(x + 1, y) && Full(x, y - 1) && Full(x, y + 1)
                && Full(x - 1, y - 1) && Full(x + 1, y - 1) && Full(x - 1, y + 1) && Full(x + 1, y + 1));

        // The color at a dot, or beside it toward `middle` where the outline is.
        public Color Inner(int x, int y, float middle)
        {
            int way = x + 0.5f < middle ? 1 : -1;
            for (int i = 0; i < 4; i++)
                if (Full(x + i * way, y) && !Outline(x + i * way, y))
                    return this[x + i * way, y];
            return Full(x, y) ? this[x, y] : this[(int)middle, y];
        }

        // Its colors from dark to light, for what it does not show.
        public Color[] Tones(int fromY, int darkest)
        {
            var found = new List<Color>();
            for (int y = fromY; y < Height; y++)
                for (int x = 0; x < Width; x++)
                    if (Full(x, y) && Light(this[x, y]) >= darkest)
                        found.Add(this[x, y]);
            return found.Count == 0 ? [Color.Gray] : found.OrderBy(Light).ToArray();
        }
    }

    private static Color Tone(Color[] tones, float light)
        => tones[(int)(Math.Clamp(light, 0f, 0.999f) * tones.Length)];

    // -1 to 1, the same for blocks that are close together.
    private static float Grain(int x, int y, int z)
    {
        uint h = (uint)(x * 73856093 ^ y * 19349663 ^ z * 83492791);
        h = (h ^ h >> 13) * 1274126177;
        return (h >> 16 & 255) / 127.5f - 1f;
    }

    private static Color Dim(Color c, float light) => new((int)(c.R * light), (int)(c.G * light), (int)(c.B * light), 255);

    // The picture's dots that `of` picks, each row as deep as it is wide.
    internal static Blocks Turned(Dots dots, Func<int, int, bool> of, float deepest)
    {
        int depth = (int)MathF.Ceiling(deepest) * 2;
        var blocks = new Blocks(dots.Width, dots.Height, depth);
        for (int y = 0; y < dots.Height; y++)
            for (int x = 0, end; x < dots.Width; x = end)
            {
                end = x + 1;
                if (!dots.Full(x, y) || !of(x, y))
                    continue;
                while (dots.Full(end, y) && of(end, y))
                    end++;
                float middle = (x + end) / 2f, half = (end - x) / 2f, deep = MathF.Min(half, deepest);
                for (int i = x; i < end; i++)
                    for (int z = 0; z < depth; z++)
                    {
                        float across = (i + 0.5f - middle) / half, along = (z + 0.5f - depth / 2f) / deep;
                        if (across * across + along * along <= 1.1f)
                            blocks[i, y, z] = dots.Inner(i, y, middle);
                    }
            }
        return blocks;
    }

    private static readonly (int X, int Y, int Z, float Light)[] Faces =
    {
        (0, -1, 0, 1f), (0, 1, 0, 0.62f), (0, 0, 1, 0.96f), (0, 0, -1, 0.84f), (1, 0, 0, 0.86f), (-1, 0, 0, 0.86f),
    };

    // The faces that touch air, darker in corners. Null when all is air.
    internal static Part Build(Blocks b, Vector3 joint)
    {
        var vertices = new List<VertexPositionColorTexture>();
        var indices = new List<int>();
        Span<Vector3> corner = stackalloc Vector3[4];
        Span<float> open = stackalloc float[4];
        for (int z = 0; z < b.Depth; z++)
            for (int y = 0; y < b.Height; y++)
                for (int x = 0; x < b.Width; x++)
                {
                    Color color = b[x, y, z];
                    if (color.A == 0)
                        continue;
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
                            vertices.Add(new(corner[i], Dim(color, light * open[i]), new Vector2(0.5f, 0.5f)));
                        int turn = open[0] + open[2] < open[1] + open[3] ? 1 : 0; // split along the lighter corners
                        foreach (int i in (ReadOnlySpan<int>)[0, 1, 2, 0, 2, 3])
                            indices.Add(first + (i + turn) % 4);
                    }
                }
        return vertices.Count == 0 ? null : new Part { Joint = joint, Vertices = vertices.ToArray(), Indices = indices.ToArray() };
    }

    private static readonly Dictionary<(Texture2D, Rectangle), Part[]> Models = new();

    private static void DisposeModels()
    {
        foreach (Part[] model in Models.Values)
            foreach (Part part in model ?? [])
            {
                part.VertexBuffer?.Dispose();
                part.IndexBuffer?.Dispose();
            }
        Models.Clear();
    }

    // Null when the texture is not laid out as `build` expects: then it is drawn as a blown up sprite.
    private static Part[] ModelOf(GraphicsDevice gd, Texture2D texture, Rectangle frame, Func<Func<Rectangle, Dots>, Part[]> build)
    {
        if (Models.TryGetValue((texture, frame), out Part[] model))
            return model;
        if (Models.Count > 100) // textures were reloaded over and over
            DisposeModels();
        try
        {
            model = build(from =>
            {
                var pixels = new Color[from.Width * from.Height];
                texture.GetData(0, from, pixels, 0, pixels.Length);
                return new Dots(pixels, from.Width, from.Height);
            });
            foreach (Part part in model ?? [])
            {
                part.VertexBuffer = new VertexBuffer(gd, VertexPositionColorTexture.VertexDeclaration, part.Vertices.Length, BufferUsage.WriteOnly);
                part.VertexBuffer.SetData(part.Vertices);
                part.IndexBuffer = new IndexBuffer(gd, IndexElementSize.ThirtyTwoBits, part.Indices.Length, BufferUsage.WriteOnly);
                part.IndexBuffer.SetData(part.Indices);
                part.Vertices = null;
            }
        }
        catch { model = null; }
        return Models[(texture, frame)] = model;
    }

    private static readonly BlendState Unseen = new() { ColorWriteChannels = ColorWriteChannels.None };

    // The parts at `at`, from dots to the world.
    private static void DrawModel(GraphicsDevice gd, AlphaTestEffect effect, Part[] model, ReadOnlySpan<Matrix> at, Vector3 middle, float radius, Color shade)
    {
        Vector3 eye = Matrix.Invert(effect.View).Translation;
        shade *= Clearness(eye, TerrariumSystem.Player.Position, MathF.Max(0f, Vector3.Distance(eye, middle) - radius));
        if (shade.A == 0)
            return;
        Matrix outer = effect.World;
        effect.Texture = TextureAssets.MagicPixel.Value;
        effect.DiffuseColor = new Vector3(shade.R, shade.G, shade.B) / shade.A; // colors carry their alpha
        effect.Alpha = shade.A / 255f;
        void Show(ReadOnlySpan<Matrix> at)
        {
            for (int i = 0; i < model.Length; i++)
            {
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
        if (shade.A < 255) // seen through: its nearest faces only, or all of them would add up
        {
            BlendState before = gd.BlendState;
            gd.BlendState = Unseen;
            Show(at);
            gd.BlendState = before;
        }
        Show(at);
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
