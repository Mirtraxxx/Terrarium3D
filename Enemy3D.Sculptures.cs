using System;
using System.Linq;
using Microsoft.Xna.Framework;

namespace Terrarium3D;

// Which shape each boss's pictures get. One field for each: models are kept by it.
public static partial class Enemy3D
{
    private static Func<Dots, Part[]> Shape(Func<Dots, Blocks> build) => d =>
    {
        Blocks b = build(d);
        return Build(b, d, new Vector3(0f, 0f, b.Depth / 2f)) is { } part ? [part] : [];
    };

    internal static readonly Func<Dots, Part[]> Plain = Shape(d => Swollen(d, 1f)),
        Thin = Shape(d => Swollen(d, 0.4f)),
        Half = Shape(d => Swollen(d, 0.6f)),
        MoonHead = Shape(d => Swollen(d, 0.9f)),
        Eye = Shape(Eyeball),
        EyeLeft = Shape(d => Dots.Upright(Eyeball(d.Lying()))),
        Pupil = Shape(Ball),
        Jelly = Shape(BuildJelly),
        Crown = Shape(d => Ring(d, 3f)),
        Limb = Shape(d => Round(d, d.Width / 2f)),
        Segment = Shape(d => Round(d, d.Width / 2f, 0.95f, 2.2f, 0.8f)),
        Brain = Shape(d => BuildBrain(d, false)),
        BrainOpen = Shape(d => BuildBrain(d, true)),
        BeeSide = BuildBeeSide,
        BeeFront = Shape(BuildBeeFront),
        Deer = Shape(BuildDeer),
        Fish = Shape(BuildFish),
        Shark = Shape(d => Beast(d, 4f, 1f, 0.4f, (x, _) => x > d.Width * 3 / 4 ? 0 : 2)),
        Serpent = Shape(d => Beast(d, 5f, 1f, 0.15f)),
        Robed = Shape(d => Round(d, d.Width / 2f, 0.75f, 2f, 0.8f)),
        Bloom = Shape(d => Around(d, _ => 8)),
        Maw = Shape(d => Around(d, y => y < d.Height / 2 ? 4 : 8)),
        Hook = Shape(d => Around(d, _ => 6)),
        Stone = Shape(BuildGolem),
        StoneHead = Shape(BuildStoneHead),
        StoneFist = Shape(d => Round(d, 9f, 1f, 5f, 1f));

    // The same all around.
    private static Blocks BuildJelly(Dots d)
    {
        var b = new Blocks(d.Width, d.Height, d.Width);
        for (int y = 0; y < d.Height; y++)
        {
            int from = 0, end = d.Width;
            while (from < end && !d.Full(from, y))
                from++;
            while (end > from && !d.Full(end - 1, y))
                end--;
            float middle = (from + end) / 2f, half = (end - from) / 2f;
            for (int z = 0; z < b.Depth; z++)
                for (int x = from; x < end; x++)
                {
                    float dx = x + 0.5f - middle, dz = z + 0.5f - b.Depth / 2f;
                    if (dx * dx + dz * dz <= half * half)
                        b[x, y, z] = d.Inner((int)(middle + Wrap(dx, dz) * MathF.Sqrt(dx * dx + dz * dz) * 0.95f), y, middle);
                }
        }
        return b;
    }

    // Two halves with a cleft between them. Behind it is whole, also when it opens in front: the
    // pictures of that are four further down.
    private static Blocks BuildBrain(Dots d, bool open)
    {
        Paint back = open ? (x, y) => Dots.At(x, y - 4 * d.Height) : null;
        var b = new Blocks(d.Width, d.Height, 80);
        float middle = d.Width / 2f;
        int stem = d.Height * 2 / 3;
        Round(b, d, (x, y) => y < stem && x < middle, 36f, 1.4f, 0f, 2f, 1.6f, back);
        Round(b, d, (x, y) => y < stem && x >= middle, 36f, 1.4f, 0f, 2f, 1.6f, back);
        Round(b, d, (_, y) => y >= stem, 7f);
        return b;
    }

    private static bool Wing(Color c) => c.G > c.R + 8 && c.B > c.R + 24 && c.G > 90;

    // A dragon's wings and a pig's face. Of his far eye the picture shows the white, at the front, where
    // it would be a bar across his brow.
    private static Blocks BuildFish(Dots d)
    {
        Blocks b = Beast(d, 5f, 1.5f, 1.1f, (x, y) => x < d.Width / 4 && y > d.Height / 4 ? 0 : 2,
            (x, y) => d[x, y].B > Math.Max(d[x, y].R, d[x, y].G) + 20);
        bool White(int x, int y) => d[x, y] is { R: > 150, B: > 150 };
        for (int z = b.Depth / 2 - 7; z < b.Depth / 2 + 7; z++)
            for (int y = 0; y < d.Height; y++)
                for (int x = d.Width / 2; x < d.Width; x++)
                {
                    Cell cell = b[x, y, z];
                    if (!cell.Full || !White(cell.X, cell.Y))
                        continue;
                    int brow = cell.Y;
                    while (brow < d.Height && (d[cell.X, brow].G < 120 || White(cell.X, brow)))
                        brow++; // the skin below it
                    if (brow < d.Height)
                        b[x, y, z] = Dots.At(cell.X, brow);
                }
        return b;
    }

    // The shine in her eyes has the color of the wings, but the wings are all of it.
    private static bool InWing(Dots d, int x, int y)
    {
        int wing = 0, full = 0;
        for (int j = y - 5; j <= y + 5; j++)
            for (int i = x - 5; i <= x + 5; i++)
                if (d.Full(i, j))
                {
                    full++;
                    wing += Wing(d[i, j]) ? 1 : 0;
                }
        return wing * 5 > full * 3;
    }

    // Her body, and the wings of each side on joints of their own. Without wings she is one part.
    private static Part[] BuildBeeSide(Dots d)
    {
        Blocks b = Beast(d, 4f, 1.4f, 0.1f, null, (x, y) => InWing(d, x, y));
        var middle = new Vector3(0f, 0f, b.Depth / 2f);
        Blocks[] sides = [new(b.Width, b.Height, b.Depth), new(b.Width, b.Height, b.Depth)];
        var root = new Vector3[2]; // the lowest of a wing
        for (int y = 0; y < b.Height; y++)
            for (int x = 0; x < b.Width; x++)
                for (int z = 0; z < b.Depth; z++)
                {
                    Cell cell = b[x, y, z];
                    if (!cell.Full || !InWing(d, cell.X, cell.Y))
                        continue;
                    int side = z * 2 >= b.Depth ? 1 : 0;
                    sides[side][x, y, z] = cell;
                    b[x, y, z] = default;
                    root[side] = new Vector3(x + 0.5f, y, z + 0.5f);
                }
        Part body = Build(b, d, middle), left = Build(sides[0], d, root[0]), right = Build(sides[1], d, root[1]);
        if (body == null)
            return [];
        if (left == null || right == null)
            return [body];
        // From the frame's corner, as the body is.
        left.Joint -= middle;
        right.Joint -= middle;
        return [body, left, right];
    }

    // Hovering she is drawn from the front: no eyes on the back of her head.
    private static Blocks BuildBeeFront(Dots d)
    {
        Cell[] yellow = d.Tones(300).Where(c => d[c.X, c.Y].R > d[c.X, c.Y].B + 60).DefaultIfEmpty(Dots.At(0, 0)).ToArray();
        bool Eyes(int x, int y) => y < d.Height / 2 && d[x, y].B > Math.Min(d[x, y].R, d[x, y].G) && Run(d, x, y) is var (from, end) && end - from > 10 && !InWing(d, x, y);
        return Swollen(d, 1.25f, (x, y) => Eyes(x, y)
            ? Tone(yellow, 0.35f + 0.15f * Grain(x, y, 0)) : d.Inner(x, y, x + 0.5f));
    }

    // One antler and one leg to each side: the picture has both. The sheet's last column shows him from
    // the front, and its first frame lends the others that face.
    private static Blocks BuildDeer(Dots d)
    {
        const int across = 109, lent = 4 * across, middle = 55, brow = 44; // dots
        if (d.Corner.X >= lent)
        {
            Cell[] fur = d.Tones(560);
            return Swollen(d, 1f, (x, y) => Math.Abs(x - middle) < 15 && y > brow - 10 && y < brow + 36
                ? Tone(fur, 0.4f + 0.3f * Grain(x / 2, y / 3, 0)) : d.Inner(x, y, x + 0.5f));
        }
        int top = 0;
        while (top < d.Height - 1 && Enumerable.Range(0, d.Width).All(x => !d.Full(x, top)))
            top++;
        int Half(int from, int to) // the middle of what is in those rows
        {
            float sum = 0f, count = 1e-3f;
            for (int y = from; y < Math.Min(to, d.Height); y++)
                for (int x = 0; x < d.Width; x++)
                    if (d.Full(x, y))
                        (sum, count) = (sum + x, count + 1f);
            return (int)(sum / count);
        }
        int horns = Half(top, top + 16), legs = Half(d.Height - 12, d.Height);
        Blocks b = Beast(d, 5f, 1f, 0.35f, (x, y) => y < top + 24 ? x < horns ? -1 : 1 : y > d.Height - 16 ? x < legs ? -1 : 1 : 2);
        // The white of his eye is as high in both.
        int eye = top;
        while (eye < d.Height && Enumerable.Range(0, d.Width).Count(x => Math.Min(d[x, eye].R, d[x, eye].B) >= 215) < 3)
            eye++;
        if (eye == d.Height)
            return b;
        int Front(int y, int z)
        {
            int x = d.Width - 1;
            while (x > d.Width / 2 && !b.Full(x, y, z))
                x--;
            return x;
        }
        int nose = Front(eye + 8, b.Depth / 2);
        for (int y = Math.Max(0, eye - 5); y < Math.Min(d.Height, eye + 26); y++)
            for (int z = -10; z < 10; z++)
            {
                int at = b.Depth / 2 + z, x = Front(y, at);
                if (x == d.Width / 2)
                    continue;
                float round = 40f - (y - eye - 3.5f) * (y - eye - 3.5f) - (z + 0.5f) * (z + 0.5f); // the eye bulges
                int end = round > 0f ? Math.Max(x, (int)(nose - 3f + MathF.Sqrt(round))) : x;
                for (; x <= end; x++)
                    b[x, y, at] = Dots.At(lent + middle + z - d.Corner.X, brow + y - eye - d.Corner.Y);
            }
        return b;
    }

    // Slabs of stone: the trunk is the deepest, its feet stand out in front.
    private static Blocks BuildGolem(Dots d)
    {
        int feet = d.Height * 9 / 10, hips = d.Height * 2 / 3;
        float middle = d.Width / 2f;
        bool Trunk(int x, int y) => y < hips && MathF.Abs(x + 0.5f - middle) < 16f;
        var b = new Blocks(d.Width, d.Height, 40);
        Cell[] tones = d.Tones(200);
        // Its light shines in front only.
        Round(b, d, Trunk, 16f, 1f, 0f, 5f, 1f, (x, y) => d[x, y].G > 140 ? tones[tones.Length / 3] : Dots.At(x, y));
        Round(b, d, (x, y) => y < feet && !Trunk(x, y), 11f, 1f, 0f, 5f, 1f);
        Round(b, d, (_, y) => y >= feet, 14f, 1f, 4f, 5f, 1f);
        return b;
    }

    // Its face in front, plain bricks behind, and thin plates at its sides.
    private static Blocks BuildStoneHead(Dots d)
    {
        Cell[] tones = d.Tones(200);
        float middle = d.Width / 2f;
        bool Skull(int x, int y) => MathF.Abs(x + 0.5f - middle) < 18f;
        var b = new Blocks(d.Width, d.Height, 40);
        Round(b, d, Skull, 17f, 1f, 0f, 4f, 2f, (x, y) => Dots.Light(d[x, y]) < 60 ? tones[tones.Length / 3] : Dots.At(x, y));
        Round(b, d, (x, y) => !Skull(x, y), 5f, 1f, 0f, 3f);
        return b;
    }
}
