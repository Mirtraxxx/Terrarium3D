using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace Terrarium3D;

// How a picture becomes a body of blocks. A picture from in front gets a back, one from the side
// gets a left and a right half with limbs on both, and what is round is turned about its middle.
public static partial class Enemy3D
{
    internal delegate bool Of(int x, int y);
    internal delegate Cell Paint(int x, int y);

    private static readonly Of All = (_, _) => true;

    // What the side of a body shows `under` dots behind its front: the picture again from its edge inward,
    // back and forth, for a single dot would be a stripe.
    private static int Slide(int x, int from, int end, float under)
    {
        int size = end - from - 1, at = x - from + (x * 2 + 1 < from + end ? 1 : -1) * (int)MathF.Max(0f, under);
        if (size < 1)
            return x;
        at = ((at % (size * 2)) + size * 2) % (size * 2);
        return from + (at > size ? size * 2 - at : at);
    }

    // Where around a round thing one is, -1 to 1 across the picture: each quarter shows its middle.
    private static float Wrap(float dx, float dz)
    {
        float r = MathF.Max(0.5f, MathF.Sqrt(dx * dx + dz * dz));
        return (MathF.Abs(dz) >= MathF.Abs(dx) ? MathF.Sign(dz) * dx : MathF.Sign(dx) * dz) / r * 1.35f;
    }

    // Every row as deep as it is wide, up to `most`. A higher `power` makes it square, `groove` digs in
    // the dark lines, `at` moves it to the front and `back` colors what is seen from behind.
    private static void Round(Blocks b, Dots d, Of of, float most, float squash = 1f, float at = 0f, float power = 2f, float groove = 0f, Paint back = null)
    {
        float[] relief = groove > 0f ? Relief(d) : null;
        for (int y = 0; y < d.Height; y++)
            for (int x = 0, end; x < d.Width; x = end)
            {
                end = x + 1;
                if (!d.Full(x, y) || !of(x, y))
                    continue;
                while (d.Full(end, y) && of(end, y))
                    end++;
                float middle = (x + end) / 2f, half = (end - x) / 2f, deep = MathF.Max(0.6f, MathF.Min(half * squash, most));
                for (int i = x; i < end; i++)
                {
                    float across = MathF.Pow(MathF.Abs(i + 0.5f - middle) / half, power);
                    float dug = relief == null ? 0f : MathF.Max(0f, -relief[y * d.Width + i]) * groove;
                    float reach = deep * MathF.Pow(MathF.Max(0f, 1.1f - across), 1f / power) - MathF.Min(dug, deep * 0.4f);
                    for (int z = 0; z < b.Depth; z++)
                    {
                        float off = z + 0.5f - b.Depth / 2f - at;
                        if (MathF.Abs(off) > MathF.Max(reach, 0.51f))
                            continue;
                        int shown = Slide(i, x, end, reach - MathF.Abs(off) - 1f);
                        b[i, y, z] = off < 0f && back != null ? back(shown, y) : d.Inner(shown, y, middle);
                    }
                }
            }
    }

    private static Blocks Round(Dots d, float most, float squash = 1f, float power = 2f, float groove = 0f, Paint back = null)
    {
        var b = new Blocks(d.Width, d.Height, (int)MathF.Ceiling(most) * 2 + 2);
        Round(b, d, All, most, squash, 0f, power, groove, back);
        return b;
    }

    private static (int From, int End) Run(Dots d, int x, int y)
    {
        int from = x, end = x + 1;
        while (d.Full(from - 1, y))
            from--;
        while (d.Full(end, y))
            end++;
        return (from, end);
    }

    // Blown up: as deep as the largest ball within the picture there.
    private static Blocks Swollen(Dots d, float scale, Paint back = null)
    {
        float[] deep = Depths(d, All, out _);
        float most = 1f;
        foreach (float at in deep)
            most = MathF.Max(most, at * scale);
        var b = new Blocks(d.Width, d.Height, (int)MathF.Ceiling(most) * 2);
        for (int y = 0; y < d.Height; y++)
            for (int x = 0; x < d.Width; x++)
            {
                if (!d.Full(x, y))
                    continue;
                (int from, int end) = Run(d, x, y);
                float half = MathF.Max(0.51f, deep[y * d.Width + x] * scale);
                for (int z = 0; z < b.Depth; z++)
                {
                    float off = MathF.Abs(z + 0.5f - b.Depth / 2f);
                    if (off > half)
                        continue;
                    int shown = Slide(x, from, end, half - off - 1f);
                    b[x, y, z] = z < b.Depth / 2 && back != null ? back(shown, y) : d.Inner(shown, y, (from + end) / 2f);
                }
            }
        return b;
    }

    // An animal from its side. What is thinner than `trunk` is a limb and grows out of both sides of it,
    // `spread` dots further out for each dot from it, except where `one` says which side it is on: -1, 1,
    // or 0 for a tail. 2 is both. `limb` picks what is one though it is thick.
    private static Blocks Beast(Dots d, float trunk, float squash, float spread, Func<int, int, int> one = null, Of limb = null)
    {
        int w = d.Width, h = d.Height;
        Depths(d, All, out float[] girth);
        // The trunk is the largest thing that is thick enough.
        var piece = new int[w * h];
        var queue = new Queue<int>();
        int pieces = 0, largest = 0, most = 0;
        bool Thick(int i) => girth[i] >= trunk && limb?.Invoke(i % w, i / w) != true;
        for (int i = 0; i < piece.Length; i++)
        {
            if (piece[i] != 0 || !Thick(i))
                continue;
            int size = 0;
            piece[i] = ++pieces;
            queue.Enqueue(i);
            while (queue.TryDequeue(out int at))
            {
                size++;
                foreach (int next in Beside(at, w, h))
                    if (piece[next] == 0 && Thick(next))
                    {
                        piece[next] = pieces;
                        queue.Enqueue(next);
                    }
            }
            if (size > most)
                (most, largest) = (size, pieces);
        }
        float[] deep = Depths(d, (x, y) => piece[y * w + x] == largest, out _), root = new float[w * h];
        int[] away = new int[w * h], from = new int[w * h], origin = new int[w * h];
        float widest = 1f;
        for (int i = 0; i < away.Length; i++)
            if (piece[i] == largest && most > 0)
            {
                deep[i] *= squash;
                widest = MathF.Max(widest, root[i] = deep[i]);
                away[i] = 1;
                origin[i] = i;
                queue.Enqueue(i);
            }
        while (queue.TryDequeue(out int at))
            foreach (int next in Beside(at, w, h))
                if (away[next] == 0 && d.Full(next % w, next / w))
                {
                    away[next] = away[at] + 1;
                    from[next] = at;
                    origin[next] = origin[at];
                    // It starts inside the trunk, whose edge is thin.
                    root[next] = piece[at] == largest ? MathF.Max(root[at], 0.45f * squash * girth[at]) : root[at];
                    queue.Enqueue(next);
                }
        var b = new Blocks(w, h, (int)MathF.Ceiling(widest + 2f + spread * (w + h) / 3f) * 2);
        // A wing drawn over the trunk hides some of it: there is trunk above and below.
        bool Covers(int x, int y)
        {
            bool above = false, below = false;
            for (int j = 0; j < h; j++)
                if (piece[j * w + x] == largest)
                    (above, below) = (above || j < y, below || j > y);
            return above && below;
        }
        // How far out each dot is, and half as deep as it is there.
        (int Side, float At, float Half, bool Body) Place(int i)
        {
            int x = i % w, y = i / w;
            bool rim = piece[i] != largest && away[i] <= 3 && limb?.Invoke(x, y) != true; // the trunk's thin edge
            bool body = piece[i] == largest || away[i] == 0 || rim;
            float half = rim ? 1.5f : body ? MathF.Max(0.51f, deep[i]) : Math.Clamp(girth[i] * 0.6f, 0.51f, 2f);
            int side = body ? 0 : one?.Invoke(x, y) ?? 2;
            // What the picture grows out of the thin edge spreads from there.
            float at = side == 0 ? 0f : (limb?.Invoke(x, y) == true ? root[i] : MathF.Min(root[i], 1.2f * (away[i] - 3))) + spread * (away[i] - 1);
            return (side, at, half, body);
        }
        for (int i = 0; i < away.Length; i++)
        {
            int x = i % w, y = i / w;
            if (!d.Full(x, y) || away[i] == 0 && most > 0) // specks beside it would hang in the air
                continue;
            (int side, float at, float half, bool body) = Place(i);
            float low = at - half, high = at + half, inner = low, filled = 0f;
            if (side != 0) // as far in as what it grows from, or a steep limb would fall apart
            {
                (_, float root0, float half0, _) = Place(from[i]);
                low = MathF.Min(low, root0 + half0 - 1f);
                high = MathF.Max(high, root0 - half0 + 1f);
                if (limb?.Invoke(x, y) == true && Covers(x, y))
                    filled = MathF.Max(0.45f * squash * girth[origin[i]], deep[origin[i]]);
            }
            (int left, int right) = Run(d, x, y);
            for (int z = 0; z < b.Depth; z++)
            {
                float off = z + 0.5f - b.Depth / 2f;
                if (side is 0 or 2)
                    off = MathF.Abs(off);
                else if (side == -1)
                    off = -off;
                if (side != 0 && (off < inner && off >= low && from[i] == origin[i] || MathF.Abs(off) <= MathF.Min(filled, inner)))
                    b[x, y, z] = Dots.At(origin[i] % w, origin[i] / w); // the trunk's own
                else if (off >= low && off <= high)
                    b[x, y, z] = body ? d.Inner(Slide(x, left, right, half - off - 1f), y, (left + right) / 2f) : Dots.At(x, y);
            }
        }
        return b;
    }

    private static IEnumerable<int> Beside(int i, int w, int h)
    {
        int x = i % w, y = i / w;
        for (int j = Math.Max(0, y - 1); j <= Math.Min(h - 1, y + 1); j++)
            for (int k = Math.Max(0, x - 1); k <= Math.Min(w - 1, x + 1); k++)
                if (j != y || k != x)
                    yield return j * w + k;
    }

    // A thing seen into its eye: a ball, with what is round the pupil on its back too.
    private static Blocks Ball(Dots d)
    {
        float mx = d.Width / 2f, my = d.Height / 2f, r = MathF.Min(mx, my);
        var b = new Blocks(d.Width, d.Height, (int)MathF.Ceiling(r) * 2);
        for (int z = 0; z < b.Depth; z++)
            for (int y = 0; y < d.Height; y++)
                for (int x = 0; x < d.Width; x++)
                {
                    float dx = x + 0.5f - mx, dy = y + 0.5f - my, dz = z + 0.5f - b.Depth / 2f, flat = MathF.Sqrt(dx * dx + dy * dy);
                    if (dx * dx + dy * dy + dz * dz > r * r)
                        continue;
                    if (dz > 0f)
                    {
                        b[x, y, z] = d.Full(x, y) ? d.Inner(x, y, mx) : Dots.At((int)mx, (int)my);
                        continue;
                    }
                    // From the rim, further round the nearer the middle.
                    float turn = MathF.Atan2(dy, dx) + (1f - flat / r) * 2f, rim = r * (0.72f + 0.12f * Grain(x / 2, y / 2, z / 2));
                    int px = (int)(mx + MathF.Cos(turn) * rim), py = (int)(my + MathF.Sin(turn) * rim);
                    b[x, y, z] = d.Full(px, py) ? d.Inner(px, py, mx) : Dots.At((int)(mx + dx * 0.7f), (int)(my + dy * 0.7f));
                }
        return b;
    }

    // Open at the top, the picture's points all the way around: a crown.
    private static Blocks Ring(Dots d, float thick)
    {
        float middle = d.Width / 2f;
        var b = new Blocks(d.Width, d.Height, d.Width);
        for (int y = 0; y < d.Height; y++)
        {
            float half = 0f;
            for (int x = 0; x < d.Width; x++)
                if (d.Full(x, y))
                    half = MathF.Max(half, MathF.Abs(x + 0.5f - middle) + 0.5f);
            for (int z = 0; z < b.Depth; z++)
                for (int x = 0; x < d.Width; x++)
                {
                    float dx = x + 0.5f - middle, dz = z + 0.5f - b.Depth / 2f, r = MathF.Sqrt(dx * dx + dz * dz);
                    int shown = (int)(middle + dx / MathF.Max(r, 0.5f) * (half - 0.5f));
                    if (r <= half && r > half - thick && d.Full(shown, y))
                        b[x, y, z] = d.Inner(shown, y, middle);
                }
        }
        return b;
    }

    // Seen along the stalk it is the same from everywhere: the middle is round, and what stands out at
    // its sides does so `many` times around, by the row.
    private static Blocks Around(Dots d, Func<int, int> many)
    {
        Depths(d, All, out float[] girth);
        float middle = d.Width / 2f;
        var b = new Blocks(d.Width, d.Height, d.Width);
        for (int y = 0; y < d.Height; y++)
        {
            int spokes = many(y);
            float core = 0f; // how far the row goes without a gap
            while (core < middle && d.Full((int)(middle + core), y) && d.Full((int)(middle - core - 0.5f), y))
                core++;
            for (int z = 0; z < b.Depth; z++)
                for (int x = 0; x < d.Width; x++)
                {
                    float dx = x + 0.5f - middle, dz = z + 0.5f - b.Depth / 2f, r = MathF.Sqrt(dx * dx + dz * dz);
                    float part = MathF.Atan2(dz, dx) / MathHelper.TwoPi * spokes, near = MathF.Round(part);
                    int side = ((int)near % 2 + 2) % 2 == 0 ? 1 : -1; // the picture's right half, then its left one
                    float aside = MathF.Abs(MathF.Sin((part - near) * MathHelper.TwoPi / spokes)) * r;
                    int shown = (int)(middle + side * r - (side < 0 ? 0.5f : 0f));
                    if (!d.Full(shown, y) || (r > core * 0.92f && aside > MathF.Max(0.8f, girth[y * d.Width + shown] + 0.5f)))
                        continue;
                    // Round the middle it shows its front.
                    int flat = (int)(middle + side * MathF.Abs(MathF.Cos((part - near) * MathF.PI)) * r - (side < 0 ? 0.5f : 0f));
                    b[x, y, z] = d.Inner(r <= core && d.Full(flat, y) ? flat : shown, y, middle);
                }
        }
        return b;
    }

    // An eyeball that looks down in its picture. That end shows its iris whole; where a mouth is cut
    // out of it, it is hollow up to the arch, with teeth all around. Its veins trail on four sides.
    internal static Blocks Eyeball(Dots d)
    {
        int first = d.Height, last = -1;
        float middle = d.Width / 2f;
        var half = new float[d.Height];
        for (int y = 0; y < d.Height; y++)
            for (int x = 0; x < d.Width; x++)
                if (d.Full(x, y))
                {
                    half[y] = MathF.Max(half[y], MathF.Abs(x + 0.5f - middle) + 0.5f);
                    first = Math.Min(first, y);
                    last = y;
                }
        if (last < 0)
            return new Blocks(1, 1, 1);
        // The ball without the veins: what hangs together across the middle.
        var solid = new float[d.Height];
        int widest = first, trail = first;
        for (int y = first; y <= last; y++)
        {
            int left = (int)middle, right = left;
            while (d.Full(left - 1, y))
                left--;
            while (d.Full(right, y))
                right++;
            solid[y] = MathF.Max(middle - left, right - middle);
            widest = solid[y] > solid[widest] ? y : widest;
        }
        for (first = widest; first > trail && solid[first - 1] > solid[widest] / 5f; first--)
            half[first - 1] = solid[first - 1];
        int arch = widest; // looked for from the ball: teeth may reach across the mouth
        while (arch <= last && d.Full((int)middle, arch))
            arch++;
        float bottom = last + 1, most = half[widest], lip = half[last] - 3f;
        bool mouth = last + 1 - arch > 6 && lip > 4f;
        // Jaws are not drawn alike: the longer one is shown all around.
        float jaw = mouth && d.Full((int)(middle - half[last] * 0.9f), last) ? -1f : 1f;
        float Hollow(float y) => mouth && y > arch ? lip * MathF.Sqrt(MathF.Max(0f, 1f - MathF.Pow((bottom - y) / (bottom - arch), 2f))) : 0f;

        int depth = (int)MathF.Ceiling(MathF.Max(most, middle)) * 2;
        var b = new Blocks(d.Width, d.Height, depth);
        for (int y = first; y <= last; y++)
        {
            float hollow = Hollow(y + 0.5f), end = (bottom - y - 0.5f) / most;
            // Toward the lower end mostly the middle column, drawn in toward the tip: the oval iris becomes a ring.
            float drawn = 0.88f * MathHelper.Lerp(0.12f, 1f, Math.Clamp(end * 1.6f - 0.6f, 0f, 1f));
            int row = mouth || end >= 1f ? y : Math.Clamp((int)(bottom - MathF.Pow(end, 0.6f) * most), first, last);
            for (int z = 0; z < depth; z++)
                for (int x = 0; x < d.Width; x++)
                {
                    float dx = x + 0.5f - middle, dz = z + 0.5f - depth / 2f, r = MathF.Sqrt(dx * dx + dz * dz);
                    if (r > half[y] || r < hollow)
                        continue;
                    Cell cell;
                    if (hollow > 0f && r < hollow + 1.5f || mouth && y == arch - 1 && r < lip * 0.3f)
                        cell = d.Inner((int)middle, arch - 2, middle).Dim(0.8f);
                    else if (mouth)
                    {
                        float from = MathHelper.Lerp(hollow, half[y], 0.5f);
                        int shown = (int)(middle + jaw * MathHelper.Lerp(from, half[y] * 0.9f, MathF.Abs(dx) / MathF.Max(r, 0.5f)));
                        if (hollow == 0f)
                            shown = (int)(middle + Wrap(dx, dz) * half[y] * 0.8f);
                        cell = d.Inner(d.Full(shown, y) ? shown : (int)(middle + jaw * half[y] * 0.9f), y, middle);
                    }
                    else
                    {
                        int shown = (int)(middle + Wrap(dx, dz) * half[y] * drawn);
                        cell = d.Inner(shown, row, middle);
                    }
                    if (d.Full(cell.X, cell.Y))
                        b[x, y, z] = cell;
                }
        }
        // The veins: the picture across and in depth.
        for (int y = trail; y < Math.Min(widest, arch); y++)
            for (int x = 0; x < d.Width; x++)
                if (d.Full(x, y) && MathF.Abs(x + 0.5f - middle) > (y >= first ? half[y] : 0f))
                    for (int k = -1; k <= 0; k++)
                    {
                        b[x, y, depth / 2 + k] = Dots.At(x, y);
                        int z = (int)(x + 0.5f - middle + depth / 2f);
                        b[(int)middle + k, y, z] = Dots.At(x, y);
                    }
        if (!mouth)
            return b;
        // Teeth, as light as the lightest dot between the lips.
        Cell bone = Dots.At((int)middle, last);
        for (int y = arch; y <= last; y++)
            for (int x = (int)(middle - Hollow(y) * 0.8f); x < middle + Hollow(y) * 0.8f; x++)
                if (d.Full(x, y) && (!d.Full(bone.X, bone.Y) || d[x, y].G > d[bone.X, bone.Y].G))
                    bone = Dots.At(x, y);
        for (int t = 0; d.Full(bone.X, bone.Y) && t < 24; t++)
        {
            int ring = t / 8;
            (float sin, float cos) = MathF.SinCos((t + (ring & 1) * 0.5f) * MathHelper.TwoPi / 8f);
            float y = bottom - (bottom - arch) * (0.2f + 0.3f * ring), wall = Hollow(y);
            for (float along = 0f; along < 1f; along += 0.06f)
            {
                float r = wall * (1.02f - 0.5f * along), thick = 1.1f * (1f - along);
                Vector3 at = new(middle + r * cos, y + 4f * along - 2f, depth / 2f + r * sin);
                for (float i = -thick; i <= thick; i += 0.7f)
                    b[(int)(at.X - sin * i), (int)at.Y, (int)(at.Z + cos * i)] = bone.Dim(1f - 0.3f * (1f - along));
            }
        }
        return b;
    }

    // ---- what the shapes measure ----

    // Lighter or darker than what is around it, in dots.
    private static float[] Relief(Dots d)
    {
        int w = d.Width, h = d.Height;
        var bright = new float[w * h];
        var full = new bool[w * h];
        for (int i = 0; i < full.Length; i++)
        {
            full[i] = d.Full(i % w, i / w);
            bright[i] = Dots.Light(d[i % w, i / w]) / 765f;
        }
        float[] tone = Blur(bright, full, w, h, 1), around = Blur(bright, full, w, h, 5);
        for (int i = 0; i < tone.Length; i++)
            tone[i] = Math.Clamp((tone[i] - around[i]) * 14f, -2.5f, 1.5f);
        return tone;
    }

    // Half the depth of every dot, in dots: the ball that fills the picture there, whose radius is its `girth`.
    private static float[] Depths(Dots d, Of of, out float[] girth)
    {
        int w = d.Width, h = d.Height;
        var full = new bool[w * h];
        for (int i = 0; i < full.Length; i++)
            full[i] = d.Full(i % w, i / w) && of(i % w, i / w);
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
        float[] ball = girth = new float[w * h];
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
            float r = ball[i] = MathF.Max(ball[i], inside[i]), edge = inside[i];
            deep[i] = 0.8f * MathF.Sqrt(MathF.Max(0f, 2f * r * edge - edge * edge));
        }
        // Smooth, then dig in what is darker than what surrounds it: eye sockets, mouths, folds.
        deep = Blur(Blur(deep, full, w, h, 1), full, w, h, 1);
        float[] relief = Relief(d);
        for (int i = 0; i < deep.Length; i++)
            if (full[i])
                deep[i] = MathF.Max(0.35f, deep[i] + relief[i] * Math.Min(1f, inside[i] / 4f));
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
}
