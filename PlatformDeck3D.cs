using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Terrarium3D;

// The top and underside of a platform, drawn from the colours of its own 2D sprite: two boards a block that
// are four blocks long, with staggered joints and nails, and a trim along the open sides of the whole floor.
// Like the sprites it is drawn in 2x2 pixels. Mipmaps settle it into one tone far away.
internal sealed class PlatformDeck3D : IDisposable
{
    // The open sides of a block, in the direction its boards run.
    internal const int Start = 1, End = 2, Near = 4, Far = 8, Under = 16;

    private const int Dots = 8, Tile = Dots * 2, Lengths = 4, Pictures = 17; // 16 trims and the underside
    private const int StyleWidth = Lengths * Tile, StyleHeight = 32 * Tile, Columns = 16;
    private const int SpriteStep = 18;

    private readonly Dictionary<ushort, Texture2D> _textures = new();

    // Null when the sheet cannot be read: the caller then draws plain wood. Main thread only.
    internal Texture2D For(ushort type, Texture2D sheet)
    {
        if (_textures.TryGetValue(type, out Texture2D made) && made is { IsDisposed: false })
            return made;
        try
        {
            var pixels = new Color[sheet.Width * sheet.Height];
            sheet.GetData(pixels);
            var (levels, width, height) = Paint(pixels, sheet.Width, sheet.Height);
            made = new Texture2D(sheet.GraphicsDevice, width, height, true, SurfaceFormat.Color);
            for (int i = 0; i < levels.Count; i++)
                made.SetData(i, null, levels[i], 0, levels[i].Length);
        }
        catch
        {
            made = null;
        }
        return _textures[type] = made;
    }

    // `along` and `across`: the block's place in the direction of the boards and beside them.
    internal static Rectangle Part(int row, int along, int across, int picture)
    {
        int style = row / SpriteStep;
        return new Rectangle(style % Columns * StyleWidth + (along + (picture == Under ? 0 : across * 3) & Lengths - 1) * Tile,
            style / Columns * StyleHeight + picture * Tile, Tile, Tile);
    }

    internal static (List<Color[]> Levels, int Width, int Height) Paint(Color[] sheet, int sheetWidth, int sheetHeight)
    {
        int styles = Math.Max(1, sheetHeight / SpriteStep), bands = 1;
        while (bands * Columns < styles) bands *= 2;
        int width = Columns * StyleWidth, height = bands * StyleHeight;
        var deck = new Color[width * height];
        for (int style = 0; style < styles; style++)
        {
            Color[] own = Boards(sheet, sheetWidth, sheetHeight, style);
            int left = style % Columns * StyleWidth, top = style / Columns * StyleHeight;
            for (int y = 0; y < Pictures * Tile; y++)
                for (int x = 0; x < StyleWidth; x++)
                    deck[(top + y) * width + left + x] = own[y / 2 * (StyleWidth / 2) + x / 2];
        }

        var levels = new List<Color[]> { deck };
        for (int w = width, h = height; w > 1 || h > 1;)
        {
            Color[] from = levels[^1];
            int nw = Math.Max(1, w / 2), nh = Math.Max(1, h / 2);
            var to = new Color[nw * nh];
            for (int y = 0; y < nh; y++)
                for (int x = 0; x < nw; x++)
                {
                    int x0 = Math.Min(x * 2, w - 1), x1 = Math.Min(x * 2 + 1, w - 1), y0 = Math.Min(y * 2, h - 1), y1 = Math.Min(y * 2 + 1, h - 1);
                    Vector4 sum = from[y0 * w + x0].ToVector4() + from[y0 * w + x1].ToVector4() + from[y1 * w + x0].ToVector4() + from[y1 * w + x1].ToVector4();
                    to[y * nw + x] = new Color(sum / 4f);
                }
            levels.Add(to);
            (w, h) = (nw, nh);
        }
        return (levels, width, height);
    }

    // One style in dots, all lengths side by side and all pictures below each other.
    private static Color[] Boards(Color[] sheet, int sheetWidth, int sheetHeight, int style)
    {
        const int Wide = Lengths * Dots;
        // The sprite is an outline round a lit and a shaded row.
        Vector3? Dot(int x, int y)
        {
            int at = (style * SpriteStep + y * 2) * sheetWidth + x * 2;
            return x * 2 < sheetWidth && at < sheet.Length && sheet[at].A > 200 ? sheet[at].ToVector3() : null;
        }
        Vector3 total = Vector3.Zero, dark = Vector3.One;
        int count = 0;
        for (int y = 0; y < 4; y++)
            for (int x = 0; x < Dots; x++)
                if (Dot(x, y) is { } c)
                {
                    if (y is 1 or 2) { total += c; count++; }
                    if (c.X + c.Y + c.Z < dark.X + dark.Y + dark.Z) dark = c;
                }
        Vector3 mean = count == 0 ? new Vector3(0.5f) : total / count;
        Vector3 lit = Vector3.Zero, shade = Vector3.Zero;
        for (int x = 0; x < Dots; x++)
        {
            lit += (Dot(x, 1) ?? mean) / Dots;
            shade += (Dot(x, 2) ?? mean) / Dots;
        }
        if (shade.X + shade.Y + shade.Z > lit.X + lit.Y + lit.Z)
            (lit, shade) = (shade, lit);
        Vector3 wood = Vector3.Lerp(lit, shade, 0.3f);

        var dots = new Color[Wide * Pictures * Dots];
        for (int picture = 0; picture < Pictures; picture++)
            for (int y = 0; y < Dots; y++)
                for (int x = 0; x < Wide; x++)
                {
                    int board = y / 4, line = y % 4, joint = board == 0 ? 10 : 26;
                    int fromJoint = (x - joint + Wide) % Wide;           // 0: the gap, then along the board
                    // Boards differ a little, and keep some of the sprite's own colours along them.
                    int h = Hash(style * 7 + board * 31 + fromJoint / 3 * 131 + line * 17);
                    Vector3 own = Dot((fromJoint + board * 3) % Dots, 1 + (h & 1)) ?? mean;
                    Vector3 c = Vector3.Lerp(wood, own, 0.22f) * (board == 0 ? 1f : 0.95f);
                    if ((h >> 3 & 7) == 0) c = Vector3.Lerp(c, shade, 0.35f);     // grain
                    if (line == 0) c = Vector3.Lerp(c, lit, 0.5f);
                    if (line == 3) c = Vector3.Lerp(c, Vector3.Lerp(shade, dark, 0.2f), 0.75f); // the gap between boards
                    else if (picture == Under) { }                                // its beams hide the joints
                    else if (fromJoint == 0) c = Vector3.Lerp(shade, dark, 0.25f);
                    else if (fromJoint is 2 or Wide - 2 && line == 1) c = Vector3.Lerp(shade, dark, 0.35f); // nails

                    int across = x % Dots;
                    if (picture == Under)
                    {
                        // A beam under the boards every second block.
                        if (x / Dots % 2 == 0 && across is >= 2 and <= 5)
                            c = across is 2 or 5 ? Vector3.Lerp(shade, dark, 0.45f) : across == 3 ? lit : wood;
                    }
                    else
                    {
                        int rim = Dots;
                        if ((picture & Start) != 0) rim = Math.Min(rim, across);
                        if ((picture & End) != 0) rim = Math.Min(rim, Dots - 1 - across);
                        if ((picture & Near) != 0) rim = Math.Min(rim, y);
                        if ((picture & Far) != 0) rim = Math.Min(rim, Dots - 1 - y);
                        if (rim == 0) c = Vector3.Lerp(shade, dark, 0.75f);
                        else if (rim == 1) c = Vector3.Lerp(lit, Vector3.One, 0.06f);
                    }
                    dots[(picture * Dots + y) * Wide + x] = new Color(c);
                }
        return dots;
    }

    private static int Hash(int n)
    {
        unchecked
        {
            uint h = (uint)n * 2654435761u;
            h ^= h >> 15;
            h *= 2246822519u;
            return (int)((h ^ h >> 13) & 0x7fffffff);
        }
    }

    public void Dispose()
    {
        foreach (Texture2D texture in _textures.Values)
            texture?.Dispose();
        _textures.Clear();
    }
}
