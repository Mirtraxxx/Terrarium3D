using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReLogic.Content;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;

namespace Terrarium3D;

// Bosses as solid bodies. A sprite's picture is blown up into a round shape: as deep as it is
// wide at every point, so a skull is a ball and an antler a rod. It is made from the texture
// in use (resource packs too), once for each frame.
public static partial class Enemy3D
{
    private const int Texel = 2; // vanilla's sprites are drawn in dots of 2 x 2 px
    private const float MaxTurn = 0.6f; // a sprite shows one side only: never seen from its edge

    // How a picture becomes a body: blown up, or spun about its middle with the end it looks to closed.
    private enum Spin { None, Down, Left }

    internal sealed class Solid
    {
        public VertexPositionColorTexture[] Vertices; // x, y in px from the frame's top left, z out of the picture
        public short[] Indices; // the side at +z, then the one at -z
        public VertexBuffer VertexBuffer;
        public IndexBuffer IndexBuffer;
    }

    private static readonly Dictionary<(Texture2D, Rectangle, Spin), Solid> Solids = new();

    internal static void DisposeSolids()
    {
        foreach (Solid solid in Solids.Values)
        {
            solid?.VertexBuffer?.Dispose();
            solid?.IndexBuffer?.Dispose();
        }
        Solids.Clear();
        DisposeModels();
    }

    private static Solid SolidOf(GraphicsDevice gd, Texture2D texture, Rectangle frame, Spin spin)
    {
        if (Solids.TryGetValue((texture, frame, spin), out Solid solid))
            return solid;
        if (Solids.Count > 200) // textures were reloaded over and over
            DisposeSolids();
        try
        {
            var pixels = new Color[frame.Width * frame.Height];
            texture.GetData(0, frame, pixels, 0, pixels.Length);
            solid = spin switch
            {
                Spin.Down => BuildRound(pixels, frame, texture.Width, texture.Height),
                Spin.Left => BuildRoundLeft(pixels, frame, texture.Width, texture.Height),
                _ => BuildSolid(pixels, frame, texture.Width, texture.Height),
            };
            if (solid != null)
            {
                solid.VertexBuffer = new VertexBuffer(gd, VertexPositionColorTexture.VertexDeclaration, solid.Vertices.Length, BufferUsage.WriteOnly);
                solid.VertexBuffer.SetData(solid.Vertices);
                solid.IndexBuffer = new IndexBuffer(gd, IndexElementSize.SixteenBits, solid.Indices.Length, BufferUsage.WriteOnly);
                solid.IndexBuffer.SetData(solid.Indices);
                solid.Vertices = null;
            }
        }
        catch { solid = null; } // drawn flat
        return Solids[(texture, frame, spin)] = solid;
    }

    // Null when there is nothing to blow up.
    internal static Solid BuildSolid(Color[] pixels, Rectangle frame, int width, int height)
    {
        int step = Texel, w, h;
        while (((w = (frame.Width + step - 1) / step) + 1) * ((h = (frame.Height + step - 1) / step) + 1) * 2 > short.MaxValue)
            step += Texel; // too much for one mesh in single dots
        var full = new bool[w * h];
        var bright = new float[w * h];
        int count = 0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                bool any = false;
                float light = 0f;
                for (int j = y * step; j < Math.Min((y + 1) * step, frame.Height); j += Texel)
                    for (int i = x * step; i < Math.Min((x + 1) * step, frame.Width); i += Texel)
                    {
                        Color c = pixels[j * frame.Width + i];
                        any |= c.A > 0;
                        light = Math.Max(light, (c.R + c.G + c.B) / 765f);
                    }
                full[y * w + x] = any;
                bright[y * w + x] = light;
                count += any ? 1 : 0;
            }
        if (count == 0)
            return null;
        float[] deep = Depths(full, bright, w, h);

        // Corners of the dots, each as deep as the dots around it on average: the edge stays sharp.
        int row = w + 1, side = row * (h + 1);
        var corner = new float[side];
        for (int y = 0; y <= h; y++)
            for (int x = 0; x <= w; x++)
            {
                float sum = 0f;
                for (int k = 0; k < 4; k++)
                {
                    int i = x - (k & 1), j = y - (k >> 1);
                    if (i >= 0 && j >= 0 && i < w && j < h)
                        sum += deep[j * w + i];
                }
                corner[y * row + x] = sum / 4f;
            }
        var vertices = new VertexPositionColorTexture[side * 2];
        for (int y = 0; y <= h; y++)
            for (int x = 0; x <= w; x++)
            {
                int at = y * row + x;
                float dx = corner[y * row + Math.Min(x + 1, w)] - corner[y * row + Math.Max(x - 1, 0)];
                float dy = corner[Math.Min(y + 1, h) * row + x] - corner[Math.Max(y - 1, 0) * row + x];
                // Lit from above and a little from the front.
                Vector3 normal = Vector3.Normalize(new Vector3(-dx, -dy, 2f));
                float light = Math.Clamp(0.74f - 0.34f * normal.Y + 0.2f * normal.Z, 0.45f, 1f);
                var shade = new Color(light, light, light, 1f);
                float px = Math.Min(x * step, frame.Width), py = Math.Min(y * step, frame.Height);
                var uv = new Vector2((frame.X + px) / width, (frame.Y + py) / height);
                vertices[at] = new(new Vector3(px, py, corner[at] * step), shade, uv);
                vertices[at + side] = new(new Vector3(px, py, -corner[at] * step), shade, uv);
            }
        var indices = new short[count * 12];
        int n = 0;
        for (int back = 0; back <= side; back += side)
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    if (!full[y * w + x])
                        continue;
                    int a = back + y * row + x, b = a + 1, c = a + row, d = c + 1;
                    indices[n++] = (short)a; indices[n++] = (short)b; indices[n++] = (short)c;
                    indices[n++] = (short)b; indices[n++] = (short)d; indices[n++] = (short)c;
                }
        return new Solid { Vertices = vertices, Indices = indices };
    }

    internal const int RoundSides = 24;
    private const int Teeth = 12, ToothRows = 3;

    // A picture that is the same all around its upright, as an eyeball is, spun about it: its
    // lower end closes into rings, so the iris is whole when it looks at you. Where a mouth is
    // cut out of that end it is hollow up to the arch, with teeth all around.
    internal static Solid BuildRound(Color[] pixels, Rectangle frame, int width, int height)
    {
        int h = (frame.Height + Texel - 1) / Texel, first = h, last = -1;
        float middle = frame.Width / 2f;
        var half = new float[h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < frame.Width; x++)
                if (pixels[y * Texel * frame.Width + x].A > 0)
                {
                    half[y] = MathF.Max(half[y], MathF.Abs(x + 0.5f - middle) + 0.5f);
                    first = Math.Min(first, y);
                    last = y;
                }
        if (last < 0)
            return null;
        Color Dot(int x, int y) => pixels[y * Texel * frame.Width + x];
        // The ball without the veins that trail from it: what hangs together across the middle.
        var solid = new float[h];
        int widest = first;
        for (int y = first; y <= last; y++)
        {
            int left = (int)middle, right = left;
            while (left > 0 && Dot(left - 1, y).A > 0)
                left--;
            while (right < frame.Width && Dot(right, y).A > 0)
                right++;
            solid[y] = MathF.Max(middle - left, right - middle);
            widest = solid[y] > solid[widest] ? y : widest;
        }
        int trail = first;
        for (first = widest; first > trail && solid[first - 1] > solid[widest] / 5f; first--)
            half[first - 1] = solid[first - 1];
        int arch = widest; // looked for from the ball: teeth may reach across the mouth
        while (arch <= last && Dot((int)middle, arch).A > 0)
            arch++;
        float bottom = Math.Min((last + 1) * Texel, frame.Height), most = half[first..(last + 1)].Max(), lip = half[last] - 3 * Texel;
        bool mouth = last + 1 - arch > 6 && lip > 4 * Texel;
        // Jaws are not drawn alike: the longer one is shown all around.
        float jaw = mouth && Dot((int)(middle - half[last] * 0.9f), last).A > 0 ? -1f : 1f;
        float Hollow(float y) // the mouth's radius
            => mouth && y > arch * Texel ? lip * MathF.Sqrt(MathF.Max(0f, 1f - MathF.Pow((bottom - y) / (bottom - arch * Texel), 2f))) : 0f;

        // The outline that is spun, from the top: its radius and height, the columns and the row
        // of the picture it shows, and its light from the side and from +z.
        var rings = new List<(float R, float Y, float In, float Out, float Row, float Light, float Side)>();
        for (int y = first; y <= last + 1; y++)
        {
            float r = y == first || (y > last && !mouth) ? 0f : y > last ? half[last] : (half[y - 1] + half[y]) / 2f;
            float at = Math.Min(y * Texel, bottom), end = (bottom - at) / most, row = at;
            float slope = (half[Math.Min(y, last)] - half[Math.Max(y - 2, first)]) / (2f * Texel);
            // Short of the dark outline, or it would be a stripe down the side. Toward the lower
            // end mostly the middle column: the picture's oval iris becomes a ring, drawn in
            // toward the tip, or from there one sees little but the pupil.
            float from = Hollow(at), to = r * 0.88f;
            if (from > 0f)
            {
                from = MathF.Min(to, MathHelper.Lerp(from, r, 0.65f)); // past the gums
                int shown = Math.Min(y, last);
                while (to > from && Dot((int)(middle + jaw * to), shown).A == 0)
                    to--;
                for (float x = to; x > from; x--)
                    if (Dot((int)(middle + jaw * x), shown).A == 0)
                        from = MathF.Min(to, x + 1f);
            }
            if (!mouth)
            {
                to = r * MathHelper.Lerp(0.12f, 0.88f, Math.Clamp(end * 1.6f - 0.6f, 0f, 1f));
                from = -to;
                row = end < 1f ? bottom - MathF.Pow(end, 0.6f) * most : at;
            }
            rings.Add((r, at, from, to, row, 0.8f, 0.2f / MathF.Sqrt(1f + slope * slope)));
        }
        // Back up inside the mouth, all in the colour of its arch.
        for (int k = 0; mouth && k <= 8; k++)
        {
            float at = bottom - (bottom - arch * Texel) * MathF.Sin(k * MathHelper.PiOver2 / 8f);
            rings.Add((k == 8 ? 0f : Hollow(at), at, 0f, 0f, (arch - 1.5f) * Texel, 0.95f - 0.07f * k, 0f));
        }

        int turn = RoundSides + 1, teeth = mouth ? Teeth * ToothRows : 0;
        var vertices = new VertexPositionColorTexture[rings.Count * turn + teeth * 9 + 16];
        var indices = new short[(rings.Count - 1) * RoundSides * 6 + teeth * 9 + 24];
        VertexPositionColorTexture At(Vector3 place, float light, float x, float y)
            => new(place, new Color(light, light, light, 1f), new Vector2(
                (frame.X + Math.Clamp(x, 0.5f, frame.Width - 0.5f)) / width,
                (frame.Y + Math.Clamp(y, trail * Texel + 0.5f, bottom - 0.5f)) / height));
        for (int i = 0; i < rings.Count; i++)
            for (int k = 0; k < turn; k++)
            {
                var ring = rings[i];
                (float sin, float cos) = MathF.SinCos(k * MathHelper.TwoPi / RoundSides);
                // Both sides of a mouth show the same one of the picture: between them there is nothing.
                float x = middle + (mouth ? jaw * MathHelper.Lerp(ring.In, ring.Out, MathF.Abs(cos)) : ring.Out * cos);
                vertices[i * turn + k] = At(new Vector3(middle + ring.R * cos, ring.Y, ring.R * sin), ring.Light + ring.Side * sin, x, ring.Row);
            }

        // A tooth's colour: the brightest dot between the lips.
        int bone = (int)middle, boneRow = last;
        for (int y = arch; mouth && y <= last; y++)
            for (int x = (int)(middle - Hollow(y * Texel) * 0.8f); x < middle + Hollow(y * Texel) * 0.8f; x++)
                if (Dot(x, y).A > 0 && (Dot(bone, boneRow).A == 0 || Dot(x, y).G > Dot(bone, boneRow).G))
                    (bone, boneRow) = (x, y);
        int n = 0, v = rings.Count * turn;
        for (int side = 0; side < 2; side++) // the half at +z comes first
        {
            for (int k = side * RoundSides / 2; k < (side + 1) * RoundSides / 2; k++)
                for (int i = 0; i < rings.Count - 1; i++)
                {
                    int a = i * turn + k, b = a + 1, c = a + turn, d = c + 1;
                    indices[n++] = (short)a; indices[n++] = (short)b; indices[n++] = (short)c;
                    indices[n++] = (short)b; indices[n++] = (short)d; indices[n++] = (short)c;
                }
            // The veins: the picture itself, across and in depth, down to where the ball hides it.
            foreach (Vector3 way in new[] { side == 0 ? Vector3.UnitX : -Vector3.UnitX, side == 0 ? Vector3.UnitZ : -Vector3.UnitZ })
            {
                for (int k = 0; k < 4; k++)
                {
                    float reach = (k & 1) * middle, y = (k < 2 ? trail : Math.Min(widest, arch)) * Texel;
                    vertices[v + k] = At(new Vector3(middle, y, 0f) + way * reach, 0.9f, middle + (way.X + way.Z) * reach, y);
                }
                foreach (int k in new[] { 0, 1, 2, 1, 3, 2 })
                    indices[n++] = (short)(v + k);
                v += 4;
            }
            for (int t = 0; t < teeth / 2; t++)
            {
                int row = t / (Teeth / 2);
                float angle = (t % (Teeth / 2) + (row & 1) * 0.5f + side * Teeth / 2) * MathHelper.TwoPi / Teeth;
                float y = bottom - (bottom - arch * Texel) * (0.08f + 0.27f * row), r = Hollow(y);
                Vector3 On(float turned, float radius, float down)
                    => new(middle + radius * MathF.Cos(angle + turned), y + down, radius * MathF.Sin(angle + turned));
                Vector3 left = On(-0.14f, r, 0f), right = On(0.14f, r, 0f), root = On(0f, r, -3f * Texel), tip = On(0f, r * 0.5f, Texel);
                foreach ((Vector3 p, Vector3 q, float light) in new[] { (left, right, 1f), (left, root, 0.8f), (right, root, 0.7f) })
                    foreach (Vector3 place in new[] { p, q, tip })
                    {
                        vertices[v] = At(place, place == tip ? light : light * 0.75f, bone + 0.5f, boneRow * Texel + 0.5f);
                        indices[n++] = (short)v++;
                    }
            }
        }
        return new Solid { Vertices = vertices, Indices = indices };
    }

    // The same for one that looks to its left: turned to look down, built, and turned back.
    internal static Solid BuildRoundLeft(Color[] pixels, Rectangle frame, int width, int height)
    {
        var turned = new Color[pixels.Length];
        for (int y = 0; y < frame.Height; y++)
            for (int x = 0; x < frame.Width; x++)
                turned[(frame.Width - 1 - x) * frame.Height + y] = pixels[y * frame.Width + x];
        Solid solid = BuildRound(turned, new Rectangle(0, 0, frame.Height, frame.Width), 1, 1);
        for (int i = 0; i < solid?.Vertices.Length; i++)
        {
            ref VertexPositionColorTexture v = ref solid.Vertices[i];
            v.Position = new Vector3(frame.Width - v.Position.Y, v.Position.X, v.Position.Z);
            v.TextureCoordinate = new Vector2((frame.X + frame.Width - v.TextureCoordinate.Y) / width, (frame.Y + v.TextureCoordinate.X) / height);
        }
        return solid;
    }

    // Half the depth of every dot, in dots: the ball that fills the picture there.
    private static float[] Depths(bool[] full, float[] bright, int w, int h)
    {
        // How far each dot is from the outside: along its column, then across the columns.
        var column = new int[w * h];
        for (int x = 0; x < w; x++)
        {
            for (int y = 0, run = 0; y < h; y++)
                column[y * w + x] = run = full[y * w + x] ? run + 1 : 0;
            for (int y = h - 1, run = 0; y >= 0; y--)
                column[y * w + x] = Math.Min(column[y * w + x], run = full[y * w + x] ? run + 1 : 0);
        }
        var inside = new float[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                if (!full[y * w + x])
                    continue;
                int best = Math.Min(x + 1, w - x);
                best *= best;
                for (int i = 0; i < w; i++)
                    best = Math.Min(best, (i - x) * (i - x) + column[y * w + i] * column[y * w + i]);
                // The outline stays flat: raised, it would show as a dark band from the side.
                inside[y * w + x] = MathF.Max(0f, MathF.Sqrt(best) - 1f);
            }
        // The largest ball within the picture that covers each dot.
        var ball = new float[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float r = inside[y * w + x];
                if (r <= 0f)
                    continue;
                bool peak = true;
                for (int j = Math.Max(0, y - 1); j <= Math.Min(h - 1, y + 1) && peak; j++)
                    for (int i = Math.Max(0, x - 1); i <= Math.Min(w - 1, x + 1) && peak; i++)
                        peak = inside[j * w + i] <= r + 0.5f;
                if (!peak)
                    continue;
                int reach = (int)r;
                for (int j = Math.Max(0, y - reach); j <= Math.Min(h - 1, y + reach); j++)
                    for (int i = Math.Max(0, x - reach); i <= Math.Min(w - 1, x + reach); i++)
                        if ((i - x) * (i - x) + (j - y) * (j - y) <= r * r)
                            ball[j * w + i] = MathF.Max(ball[j * w + i], r);
            }
        var deep = new float[w * h];
        for (int i = 0; i < deep.Length; i++)
        {
            float r = MathF.Max(ball[i], inside[i]), d = inside[i];
            deep[i] = 0.8f * MathF.Sqrt(MathF.Max(0f, 2f * r * d - d * d));
        }
        // Smooth, then dig in what is darker than what surrounds it: eye sockets, mouths, folds.
        deep = Blur(Blur(deep, full, w, h, 1), full, w, h, 1);
        float[] tone = Blur(bright, full, w, h, 1), around = Blur(bright, full, w, h, 5);
        for (int i = 0; i < deep.Length; i++)
            if (full[i])
                deep[i] = MathF.Max(0.35f, deep[i] + Math.Clamp((tone[i] - around[i]) * 14f, -2.5f, 1.5f) * Math.Min(1f, inside[i] / 4f));
        return deep;
    }

    private static float[] Blur(float[] from, bool[] full, int w, int h, int reach)
    {
        var to = new float[from.Length];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                if (!full[y * w + x])
                    continue;
                float sum = 0f;
                int count = 0;
                for (int j = Math.Max(0, y - reach); j <= Math.Min(h - 1, y + reach); j++)
                    for (int i = Math.Max(0, x - reach); i <= Math.Min(w - 1, x + reach); i++)
                        if (full[j * w + i])
                        {
                            sum += from[j * w + i];
                            count++;
                        }
                to[y * w + x] = sum / count;
            }
        return to;
    }

    // Where a frame's px are in the world, read off the quad it would be drawn flat on.
    internal static Matrix SolidWorld(ReadOnlySpan<VertexPositionColorTexture> quad, int width, int height, out Rectangle frame)
    {
        Vector2 a = quad[0].TextureCoordinate, b = quad[1].TextureCoordinate, c = quad[2].TextureCoordinate;
        // Quads keep half a px off the frame's edges.
        int x0 = (int)MathF.Floor(MathF.Min(a.X, b.X) * width + 0.01f), x1 = (int)MathF.Ceiling(MathF.Max(a.X, b.X) * width - 0.01f);
        int y0 = (int)MathF.Floor(MathF.Min(b.Y, c.Y) * height + 0.01f), y1 = (int)MathF.Ceiling(MathF.Max(b.Y, c.Y) * height - 0.01f);
        frame = new Rectangle(x0, y0, Math.Max(1, x1 - x0), Math.Max(1, y1 - y0));
        Vector3 x = (quad[1].Position - quad[0].Position) / (b.X < a.X ? -frame.Width : frame.Width);
        Vector3 y = (quad[2].Position - quad[1].Position) / (c.Y < b.Y ? -frame.Height : frame.Height);
        Vector3 corner = quad[0].Position - x * (b.X < a.X ? frame.Width : 0) - y * (c.Y < b.Y ? frame.Height : 0);
        Vector3 z = Vector3.Normalize(Vector3.Cross(x, y)) * x.Length();
        return new Matrix(x.X, x.Y, x.Z, 0f, y.X, y.Y, y.Z, 0f, z.X, z.Y, z.Z, 0f, corner.X, corner.Y, corner.Z, 1f);
    }

    // How much shows of a body this close to the camera: one that comes between the camera and
    // the player, or runs into the camera, must not fill the screen.
    internal static float Clearness(Vector3 eye, Vector3 player, float distance)
    {
        float reach = Vector3.DistanceSquared(eye, player) > 9f ? 3f : 1f; // seen from behind, or through their eyes
        return Math.Clamp(distance / reach, 0.3f, 1f);
    }

    internal static float DistanceTo(ReadOnlySpan<VertexPositionColorTexture> quad, Vector3 eye)
    {
        Vector3 middle = (quad[0].Position + quad[2].Position) / 2f;
        Vector3 x = (quad[1].Position - quad[0].Position) / 2f, y = (quad[2].Position - quad[1].Position) / 2f, to = eye - middle;
        return Vector3.Distance(to, x * Math.Clamp(Vector3.Dot(to, x) / x.LengthSquared(), -1f, 1f)
            + y * Math.Clamp(Vector3.Dot(to, y) / y.LengthSquared(), -1f, 1f));
    }

    // Draws the quads in Quads as solid bodies. `glow` is what shines on them, by day as by night and
    // through a body that has faded out, `lights` the same made here; `skin` is what they show instead
    // of `tex`. All are sheets laid out as `tex` is.
    private static void DrawSolid(GraphicsDevice gd, AlphaTestEffect effect, Texture2D tex, int count, Spin spin = Spin.None, float depth = 1f,
        Asset<Texture2D> glow = null, Color? shine = null, Texture2D skin = null, Texture2D lights = null)
    {
        lights ??= glow is { IsLoaded: true } ? glow.Value : null;
        bool glows = lights != null && lights.Width == tex.Width && lights.Height == tex.Height;
        Vector3 eye = Matrix.Invert(effect.View).Translation;
        DepthStencilState before = gd.DepthStencilState;
        for (int first = 0; first + 6 <= count; first += 6)
        {
            float clear = Clearness(eye, TerrariumSystem.Player.Position, DistanceTo(Quads.AsSpan(first, 6), eye));
            Color shade = Quads[first].Color * clear;
            Matrix world = SolidWorld(Quads.AsSpan(first, 6), tex.Width, tex.Height, out Rectangle frame);
            Solid solid = shade.A == 0 && !glows ? null : SolidOf(gd, tex, frame, spin);
            effect.Texture = skin ?? tex;
            if (solid == null)
            {
                foreach (EffectPass pass in effect.CurrentTechnique.Passes)
                {
                    pass.Apply();
                    gd.DrawUserPrimitives(PrimitiveType.TriangleList, Quads, first, 2);
                }
                continue;
            }
            int triangles = solid.Indices.Length / 3, from = 0;
            if (shade.A < 255) // seen through: only the side toward the eye, or both would add up
            {
                gd.DepthStencilState = DepthStencilState.DepthRead; // nor hide what is drawn later behind it
                triangles /= 2;
                from = Vector3.Dot(world.Backward, eye - world.Translation) > 0f ? 0 : triangles * 3;
            }
            world.Backward *= depth;
            Matrix outer = effect.World;
            effect.World = world * outer;
            gd.SetVertexBuffer(solid.VertexBuffer);
            gd.Indices = solid.IndexBuffer;
            void Show(Color color)
            {
                effect.DiffuseColor = new Vector3(color.R, color.G, color.B) / color.A; // colors carry their alpha
                effect.Alpha = color.A / 255f;
                foreach (EffectPass pass in effect.CurrentTechnique.Passes)
                {
                    pass.Apply();
                    gd.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, solid.VertexBuffer.VertexCount, from, triangles);
                }
            }
            if (shade.A > 0)
                Show(shade);
            if (glows && (shine ?? Color.White) * clear is { A: > 0 } bright)
            {
                effect.Texture = lights;
                Show(bright);
            }
            gd.DepthStencilState = before;
            effect.World = outer;
            effect.DiffuseColor = Vector3.One;
            effect.Alpha = 1f;
        }
    }

    // Turns the quads about their upright through `pivot`, from the way the picture shows to the
    // way the body faces, as far as a picture of one side allows.
    internal static void TurnQuads(VertexPositionColorTexture[] quads, int count, Vector3 pivot, Vector3 shown, Vector3 faces)
    {
        Vector3 axis = Vector3.Normalize(quads[2].Position - quads[1].Position);
        shown -= axis * Vector3.Dot(shown, axis);
        faces -= axis * Vector3.Dot(faces, axis);
        if (shown.LengthSquared() < 1e-4f || faces.LengthSquared() < 1e-4f)
            return;
        float angle = MathF.Atan2(Vector3.Dot(Vector3.Cross(shown, faces), axis), Vector3.Dot(shown, faces));
        Matrix turn = Matrix.CreateFromAxisAngle(axis, Math.Clamp(angle, -MaxTurn, MaxTurn));
        for (int i = 0; i < count; i++)
            quads[i].Position = pivot + Vector3.TransformNormal(quads[i].Position - pivot, turn);
    }

    // The way the picture's own front, out of it, points at the eye.
    private static Vector3 Outward(VertexPositionColorTexture[] quads, Vector3 eye)
    {
        Vector3 way = Vector3.Cross(quads[1].Position - quads[0].Position, quads[2].Position - quads[1].Position);
        return Vector3.Dot(way, eye - quads[0].Position) < 0f ? -way : way;
    }

    private static Vector3 Ahead(NPC npc)
    {
        float yaw = States[npc.whoAmI].Yaw;
        return new Vector3(-MathF.Sin(yaw), 0f, -MathF.Cos(yaw));
    }

    // Vanilla draws over the ground what hangs into it; here the ground would hide it. How far up
    // to draw it instead: nothing for one that is really inside, as a worm or a mob in a wall is.
    internal static float GroundLift(VertexPositionColorTexture[] quads)
    {
        Vector3 low = quads[0].Position, middle = Vector3.Zero;
        for (int i = 0; i < 6; i++)
        {
            low = quads[i].Position.Y < low.Y ? quads[i].Position : low;
            middle += quads[i].Position / 6f;
        }
        int x = (int)MathF.Floor(middle.X), z = (int)MathF.Floor(middle.Z), y = (int)MathF.Floor(-low.Y);
        int top = y;
        while (top > y - 7 && World3D.IsSolid(x, top, z))
            top--;
        float lift = MathF.Max(0f, -(top + 1) - low.Y);
        return top == y ? 0f : lift <= 3f ? lift : MathF.Max(0f, 6f - lift);
    }

    private static float Lift(int count)
    {
        float lift = GroundLift(Quads);
        for (int i = 0; i < count; i++)
            Quads[i].Position.Y += lift;
        return lift;
    }

    // ---- King Slime and the Eye, which have no file of their own ----

    // The ninja and the crown as vanilla has them (Main.DrawNPCDirect_Inner), around the jelly.
    public static void DrawKingSlime(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, Texture2D tex,
        Rectangle frame, Vector3 right, Color light)
    {
        Vector3 eye = Matrix.Invert(effect.View).Translation, feet = GetWorldBottom(npc), center = GetWorldCenter(npc);
        int pose = frame.Height > 0 ? frame.Y / frame.Height : 0;
        Vector3 speed = States[npc.whoAmI].Vel / PxTick / 16f; // tiles per tick
        void Put(Texture2D sheet, Rectangle part, Vector3 middle, float scale, float tilt, Color shade)
        {
            Upright(middle, right, eye, part, sheet.Width, sheet.Height, scale / 32f, tilt, shade, Quads);
            DrawSolid(gd, effect, sheet, 6);
        }
        if (TextureAssets.Ninja is { IsLoaded: true } ninja)
        {
            float sink = pose switch { 1 => 2f, 3 => -2f, 4 => -6f, _ => 0f };
            Put(ninja.Value, ninja.Value.Bounds, center - new Vector3(speed.X * 2f, speed.Y + sink / 16f, speed.Z * 2f), 1f,
                Vector3.Dot(speed, right) * 0.8f, light);
        }
        Put(tex, frame, feet + Vector3.Up * (frame.Height * npc.scale / 32f), npc.scale, 0f, npc.GetAlpha(light));
        if (npc.color != default)
            Put(tex, frame, feet + Vector3.Up * (frame.Height * npc.scale / 32f), npc.scale, 0f, npc.GetColor(light));
        if (TextureAssets.Extra[39] is { IsLoaded: true } crown)
        {
            float down = pose switch { 1 => -6f, 3 => 10f, 5 => 0f, _ => 2f };
            Put(crown.Value, crown.Value.Bounds, center + Vector3.Up * ((70f - down) * npc.scale / 16f), 1f, 0f, light);
        }
    }

    // A picture facing the eye, `scale` in half tiles per px, tilted clockwise on screen.
    private static void Upright(Vector3 middle, Vector3 right, Vector3 eye, Rectangle frame, int width, int height, float scale,
        float tilt, Color shade, VertexPositionColorTexture[] into)
    {
        (float sin, float cos) = MathF.SinCos(tilt);
        Vector3 lean = Lean(middle, right, eye);
        Picture(middle, (right * cos - lean * sin) * (frame.Width * scale), (right * sin + lean * cos) * (frame.Height * scale),
            frame, width, height, shade, into);
    }

    private static void Picture(Vector3 middle, Vector3 across, Vector3 up, Rectangle frame, int width, int height, Color shade,
        VertexPositionColorTexture[] into)
    {
        float u0 = (frame.X + 0.5f) / width, u1 = (frame.Right - 0.5f) / width;
        float v0 = (frame.Y + 0.5f) / height, v1 = (frame.Bottom - 0.5f) / height;
        into[0] = into[3] = new(middle - across - up, shade, new Vector2(u0, v1));
        into[1] = new(middle + across - up, shade, new Vector2(u1, v1));
        into[2] = into[4] = new(middle + across + up, shade, new Vector2(u1, v0));
        into[5] = new(middle - across + up, shade, new Vector2(u0, v0));
    }

    private static readonly Vector3[] Gaze = new Vector3[Main.maxNPCs + 1];

    // The Eye and its servants look down in their sprites, so that end points where they look: at
    // the player, or along the charge. A ball can be seen from any side, so nothing holds it back.
    internal static int EyeQuad(NPC npc, Vector3 right, Rectangle frame, int width, int height, Color shade,
        VertexPositionColorTexture[] into)
    {
        ref MobState s = ref States[npc.whoAmI];
        Vector3 center = GetWorldCenter(npc);
        Vector3 look = TerrariumSystem.Player.Position + Vector3.Up * (Player3D.Height / 2f) - center;
        if (npc.type == NPCID.EyeofCthulhu ? s.BossPhase == 2 : (npc.type == NPCID.ServantofCthulhu || Coasts(npc)) && s.Vel.LengthSquared() > 1f)
            look = npc.type == NPCID.EyeofCthulhu ? s.DashDir : s.Vel;
        look = look.LengthSquared() > 1e-4f ? Vector3.Normalize(look) : Vector3.Down;
        bool spins = IsTwin(npc) && npc.ai[0] is 1f or 2f; // vanilla's change of phase
        if (spins)
            look = Vector3.TransformNormal(look, Matrix.CreateRotationY(npc.rotation));
        Vector3 turned = spins ? look : Vector3.Lerp(Gaze[npc.whoAmI], look, 0.2f); // it swings around, it does not snap
        look = Gaze[npc.whoAmI] = turned.LengthSquared() > 0.01f ? Vector3.Normalize(turned) : look;
        // Its light side, out of the picture, stays on top.
        Vector3 across = Vector3.Cross(look, Vector3.Up);
        across = across.LengthSquared() > 1e-4f ? Vector3.Normalize(across) : right;
        float scale = npc.scale / 32f;
        // The ball, not the veins behind it, sits on the hitbox.
        center -= look * ((frame.Height - frame.Width) * scale);
        Picture(center, across * (frame.Width * scale), -look * (frame.Height * scale), frame, width, height, shade, into);
        return 6;
    }

    public static void DrawEye(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, Texture2D tex, Rectangle frame, Vector3 right, Color shade)
        => DrawSolid(gd, effect, tex, EyeQuad(npc, right, frame, tex.Width, tex.Height, shade, Quads), Spin.Down);

    // What belongs to a boss is drawn as brightly as it is: night must not hide what kills.
    internal static bool IsBossPart(NPC npc)
        => npc.boss || npc.type is NPCID.ServantofCthulhu || IsSkeletron(npc) || IsBrain(npc) || IsBossWorm(npc) || IsSwungBoss(npc) || IsWallPart(npc);
}
