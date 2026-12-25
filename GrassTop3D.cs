using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.ID;

namespace Terrarium3D
{
    /// <summary>
    /// The faces of grass blocks. One atlas holds, per grass type (and paint), a speckled
    /// swatch and the pictures of a face whose sides are grass or dirt, coloured from that
    /// type's own tile sheet, so every face of every grass block draws from one texture.
    /// </summary>
    internal sealed partial class GrassTop3D : IDisposable
    {
        // What the pictures in the atlas are drawn for. Dispose before changing it.
        internal GrassStyle Style;

        // What a neighbour is, beside the occluder bit (1) the mesher keeps per voxel.
        internal const byte Cover = 2, Grassy = 4; // solid and opaque; and grass

        // A slot is 16x16 cells: the 4x4 speckled swatch, then one cell per face picture, in
        // its first 8x8. Wild has a layout of its own that takes all of it.
        private const int Cell = 16, Block = 16 * Cell, Columns = 16, Rows = 8;
        private const int Width = Columns * Block, Height = Rows * Block;

        // The sides of a face that are marked: with grass (Rim) or with dirt (Skin).
        // Corners count only where neither side next to them is marked.
        private const int Left = 1, Right = 2, Top = 4, Bottom = 8,
            TopLeft = 16, TopRight = 32, BottomLeft = 64, BottomRight = 128;
        // How far in from a side the mark reaches, pixel by pixel along it. The two ends
        // are equal, so pictures join, mirrored or not.
        private static readonly byte[] RimReach = { 5, 5, 6, 7, 6, 4, 4, 5, 6, 5, 7, 6, 4, 4, 5, 5 };
        private static readonly byte[] SkinReach = { 3, 3, 1, 1, 2, 4, 5, 3, 1, 2, 4, 2, 1, 2, 3, 3 };
        private static readonly Color Soilless = new(151, 107, 75); // for a sheet without dirt

        // The 47 pictures a face can be, and which one each mask of marks is.
        private static readonly byte[] PictureOf = new byte[256];
        private static readonly int[] Pictures = BuildPictures();

        private static int[] BuildPictures()
        {
            var pictures = new List<int>();
            for (int mask = 0; mask < 256; mask++)
            {
                int whole = mask;
                if ((mask & (Left | Top)) != 0) whole &= ~TopLeft;
                if ((mask & (Right | Top)) != 0) whole &= ~TopRight;
                if ((mask & (Left | Bottom)) != 0) whole &= ~BottomLeft;
                if ((mask & (Right | Bottom)) != 0) whole &= ~BottomRight;
                if (whole == mask)
                {
                    PictureOf[mask] = (byte)pictures.Count;
                    pictures.Add(mask);
                }
                else
                    PictureOf[mask] = PictureOf[whole];
            }
            return pictures.ToArray();
        }

        // Forest grass keeps these five emeralds. Their steps in lightness are the
        // speckle of every other type, around the colour of its sheet.
        private static readonly Color[] Forest =
        {
            new(0x3a, 0x9d, 0x3a), new(0x48, 0xb3, 0x44), new(0x33, 0x8f, 0x34),
            new(0x56, 0xc4, 0x4e), new(0x2e, 0x7f, 0x30),
        };

        // Read a part of a tile sheet, and vanilla's painted copy of a sheet (null until
        // it has been rendered). Replaced where there is no GraphicsDevice.
        internal Func<Texture2D, Rectangle, Color[]> ReadSheet = Read;
        internal Func<ushort, byte, Texture2D> PaintedSheet = (type, paint)
            => Main.instance?.TilePaintSystem?.TryGetTileAndRequestIfNotReady(type, 0, paint);

        private readonly Dictionary<(ushort Type, byte Paint), int> _slots = new();
        private readonly List<int> _fresh = new(); // slots the texture does not have yet
        private Color[] _pixels;
        internal Texture2D Texture { get; private set; }
        internal (Color[] Pixels, int Width) Sheet => (_pixels, Width);

        // Grass by the game's own sets, so modded grass is included. Moss is not: its
        // sheet is stone with a thin fringe, and it keeps its own tile as the top.
        internal static bool IsGrass(ushort type) => !Main.tileMoss[type]
            && (TileID.Sets.Grass[type] || TileID.Sets.GrassSpecial[type] || TileID.Sets.NeedsGrassFraming[type]
                || TileID.Sets.Conversion.Grass[type] || TileID.Sets.Conversion.JungleGrass[type]
                || TileID.Sets.Conversion.MushroomGrass[type] || TileID.Sets.Conversion.GolfGrass[type]);

        // The slot of a grass type, made on first use. Main thread only.
        internal int Slot(ushort type, Texture2D sheet, byte paint = 0, Texture2D painted = null)
        {
            if (_slots.TryGetValue((type, paint), out int slot))
                return slot;
            if (_slots.Count == Columns * Rows)
                return _slots.GetValueOrDefault((type, (byte)0));
            slot = _slots.Count;
            _slots[(type, paint)] = slot;
            Fill(slot, type, paint == 0, BladeColour(sheet, painted), Soil(sheet, painted));
            _fresh.Add(slot);
            return slot;
        }

        // The average of the blades along the top of the sheet's three open-topped
        // frames. Where they are is read from the unpainted sheet: the near-black
        // outline is left out, and paint can make it the brightest thing there.
        private Vector3? BladeColour(Texture2D sheet, Texture2D painted)
        {
            Rectangle area = new(18, 2, Math.Min(52, sheet.Width - 18), 8);
            if (area.Width < 16 || area.Bottom > sheet.Height)
                return null;
            Color[] shape = ReadSheet(sheet, area);
            Color[] colours = painted == null ? shape : ReadSheet(painted, area);
            if (shape == null || colours == null)
                return null;
            static int Brightness(Color c) => c.A < 255 ? 0 : Math.Max(c.R, Math.Max(c.G, c.B));
            int brightest = 0;
            foreach (Color c in shape)
                brightest = Math.Max(brightest, Brightness(c));
            Vector3 total = Vector3.Zero;
            int count = 0;
            for (int i = 0; i < shape.Length; i++)
                if (i % area.Width % 18 < 16 && Brightness(shape[i]) > 0 && Brightness(shape[i]) >= 0.4f * brightest)
                {
                    total += colours[i].ToVector3();
                    count++;
                }
            return count == 0 ? null : total / count;
        }

        // The sheet's own dirt, in the three colours its middle frame has beside the stray
        // leaves: a plain one, with light and dark pebbles.
        private Color[] Soil(Texture2D sheet, Texture2D painted)
        {
            if (sheet.Width < 34 || sheet.Height < 34)
                return null;
            Rectangle middle = new(18, 18, Cell, Cell);
            Color[] top = ReadSheet(sheet, new Rectangle(18, 0, Cell, Cell)), shape = ReadSheet(sheet, middle);
            Color[] colours = painted == null ? shape : ReadSheet(painted, middle);
            if (top == null || shape == null || colours == null)
                return null;
            // Leaves have the colours of the blades above the last two rows, which are dirt.
            var leaves = new HashSet<Color>(top.AsSpan(0, 12 * Cell).ToArray());
            leaves.ExceptWith(top.AsSpan(14 * Cell).ToArray());
            bool Leaf(int i) => shape[i].A < 255 || leaves.Contains(shape[i]);
            var counts = new Dictionary<Color, int>();
            int plain = -1, most = 0;
            for (int i = 0; i < shape.Length; i++)
                if (!Leaf(i))
                {
                    int count = counts[shape[i]] = counts.GetValueOrDefault(shape[i]) + 1;
                    if (count > most) (plain, most) = (i, count);
                }
            if (plain < 0)
                return null;
            static int Sum(Color c) => c.R + c.G + c.B;
            bool Shade(int i) => !Leaf(i) && Math.Abs(shape[i].R - shape[plain].R) + Math.Abs(shape[i].G - shape[plain].G)
                + Math.Abs(shape[i].B - shape[plain].B) < 100; // a sheet can have other things there
            bool Light(int i) => Shade(i) && Sum(shape[i]) > Sum(shape[plain]);
            int dark = plain;
            for (int i = 0; i < shape.Length; i++)
                if (Shade(i) && Sum(shape[i]) < Sum(shape[dark]))
                    dark = i;
            // A leaf's shadow is dark dirt: keep only the dark pixels well away from leaves.
            bool Pebble(int i)
            {
                if (shape[i] != shape[dark])
                    return false;
                for (int y = Math.Max(0, i / Cell - 2); y <= Math.Min(Cell - 1, i / Cell + 2); y++)
                    for (int x = Math.Max(0, i % Cell - 2); x <= Math.Min(Cell - 1, i % Cell + 2); x++)
                        if (Leaf(y * Cell + x))
                            return false;
                return true;
            }
            var soil = new Color[shape.Length];
            for (int i = 0; i < soil.Length; i++)
            {
                // What the leaves hid is borrowed from half a tile away, and each light
                // pebble gets a dark one by it.
                int across = (i / Cell + Cell / 2) % Cell * Cell + (i + Cell / 2) % Cell;
                int beside = (i / Cell + 9) % Cell * Cell + (i + 5) % Cell;
                soil[i] = colours[Light(i) ? i : Light(across) ? across
                    : Pebble(i) || Pebble(across) || Light(beside) ? dark : plain];
            }
            return soil;
        }

        // A lawn (or the side of a block under it) that repeats without a seam, for land drawn
        // from few faces. Null where this look has no such picture: its sides are plain soil.
        internal Color[] Swatch(ushort type, Texture2D sheet, bool side, out int size)
        {
            bool wild = Style == GrassStyle.Wild;
            size = side && wild ? 8 * Cell : 4 * Cell;
            if (side && !wild && Style != GrassStyle.Skin)
                return null;
            int slot = Slot(type, sheet), left = slot % Columns * Block, top = slot / Columns * Block + (side && wild ? 8 * Cell : 0);
            var pixels = new Color[size * size];
            for (int y = 0; y < size; y++)
                Array.Copy(_pixels, (top + y) * Width + left, pixels, y * size, size);
            return pixels;
        }

        // The mean colour of a type's swatch, for what sees it from too far for the
        // speckle. Without a sheet it is forest grass, like the swatch. Main thread only.
        internal Color Mean(ushort type, Texture2D sheet, byte paint = 0, Texture2D painted = null)
        {
            Vector3 mean = Vector3.Zero;
            foreach (Vector3 shade in Shades(type, paint == 0, sheet == null ? null : BladeColour(sheet, painted)))
                for (int step = 0; step < 16; step++) // each texel clips like the swatch's
                    mean += Texel(shade, step).ToVector3() / (Forest.Length * 16);
            return new Color(mean);
        }

        // A shade with one of the swatch's 16 steps of jitter, around 1.
        private static Color Texel(Vector3 shade, int step) => new(shade * (0.92f + step * (0.16f / 15f)));

        private static Vector3[] Shades(ushort type, bool unpainted, Vector3? sheetColour)
        {
            bool forest = sheetColour == null || (unpainted && type is TileID.Grass or TileID.GolfGrass);
            static float Lightness(Color c) => Vector3.Dot(c.ToVector3(), new Vector3(0.3f, 0.59f, 0.11f));
            float middle = 0f;
            foreach (Color c in Forest)
                middle += Lightness(c) / Forest.Length;
            var shades = new Vector3[Forest.Length];
            Vector3 average = Vector3.Zero;
            for (int i = 0; i < shades.Length; i++)
            {
                shades[i] = forest ? Forest[i].ToVector3() : sheetColour.Value * (Lightness(Forest[i]) / middle);
                average += shades[i] / shades.Length;
            }
            if (TileID.Sets.Conversion.GolfGrass[type])
                for (int i = 0; i < shades.Length; i++)
                    shades[i] = Vector3.Lerp(average, shades[i], 0.4f); // mowed: an even lawn
            return shades;
        }

        private void Fill(int slot, ushort type, bool unpainted, Vector3? sheetColour, Color[] soil)
        {
            _pixels ??= new Color[Width * Height];
            if (Style == GrassStyle.Wild)
            {
                FillWild(slot, type, unpainted, sheetColour, soil);
                return;
            }
            Vector3[] shades = Shades(type, unpainted, sheetColour);
            int left = slot % Columns * Block, top = slot / Columns * Block;
            Color Speckle(int x, int y)
            {
                int hash = Hash((x * 73856093) ^ (y * 19349663));
                return Texel(shades[(hash & 0x7fffffff) % shades.Length], (hash >> 4) & 0xF);
            }
            for (int y = 0; y < 4 * Cell; y++)
                for (int x = 0; x < 4 * Cell; x++)
                    _pixels[(top + y) * Width + left + x] = Speckle(x, y);

            bool rim = Style == GrassStyle.Rim;
            byte[] reach = rim ? RimReach : SkinReach;
            var grass = new bool[Cell * Cell];
            for (int picture = 0; picture < Pictures.Length; picture++)
            {
                int mask = Pictures[picture];
                for (int y = 0; y < Cell; y++)
                    for (int x = 0; x < Cell; x++)
                    {
                        bool l = x < reach[y], r = Cell - 1 - x < reach[y], t = y < reach[x], b = Cell - 1 - y < reach[x];
                        bool marked = (mask & Left) != 0 && l || (mask & Right) != 0 && r
                            || (mask & Top) != 0 && t || (mask & Bottom) != 0 && b
                            || (mask & TopLeft) != 0 && l && t || (mask & TopRight) != 0 && r && t
                            || (mask & BottomLeft) != 0 && l && b || (mask & BottomRight) != 0 && r && b;
                        grass[y * Cell + x] = marked == rim;
                    }
                Point at = PictureCell(picture);
                for (int y = 0; y < Cell; y++)
                    for (int x = 0; x < Cell; x++)
                    {
                        int i = y * Cell + x;
                        bool green = grass[i];
                        bool border = x > 0 && grass[i - 1] != green || x < Cell - 1 && grass[i + 1] != green
                            || y > 0 && grass[i - Cell] != green || y < Cell - 1 && grass[i + Cell] != green;
                        Color colour = green ? Speckle(at.X * Cell + x, at.Y * Cell + y) : soil?[i] ?? Soilless;
                        // Where they meet, the blade is in shade and so is the dirt under it.
                        if (border)
                            colour = new Color(colour.ToVector3() * (green ? 0.66f : 0.82f));
                        _pixels[(top + at.Y * Cell + y) * Width + left + at.X * Cell + x] = colour;
                    }
            }
        }

        // The cells beside and below the speckled swatch.
        private static Point PictureCell(int picture)
            => picture < 16 ? new(4 + picture % 4, picture / 4) : new((picture - 16) % 8, 4 + (picture - 16) / 8);

        private static int Hash(int hash)
        {
            hash ^= hash >> 13;
            hash *= 0x5bd1e995;
            return hash ^ hash >> 15;
        }

        // One of the swatch's 16 cells, mirrored or not, so fields show no repeat.
        internal static Renderer3D.UVRect Uv(int slot, int tx, int ty, int z)
        {
            int hash = Hash((tx * 73856093) ^ (ty * 19349663) ^ (z * 83492791));
            int x = slot % Columns * Block + (hash & 3) * Cell, y = slot / Columns * Block + (hash >> 2 & 3) * Cell;
            // Half-pixel inset: PointClamp never samples the neighbouring cell.
            return Part(x, y, 0.5f, (hash & 16) != 0, (hash & 32) != 0);
        }

        private static Renderer3D.UVRect Part(int x, int y, float inset, bool flipU, bool flipV)
        {
            float u0 = (x + inset) / Width, u1 = (x + Cell - inset) / Width;
            float v0 = (y + inset) / Height, v1 = (y + Cell - inset) / Height;
            if (flipU) (u0, u1) = (u1, u0);
            if (flipV) (v0, v1) = (v1, v0);
            return new Renderer3D.UVRect(u0, v0, u1, v1);
        }

        // Whether grass runs along a side, from Cover and Grassy of the block beside the
        // face and of the one out in front of that. Rim: open air there, or grass round the
        // corner. Skin: the grass ends there against a block that is not grass.
        private static readonly int RimMarks = Marks(GrassStyle.Rim), SkinMarks = Marks(GrassStyle.Skin);

        private static int Marks(GrassStyle look)
        {
            int marks = 0;
            for (int key = 0; key < 16; key++)
            {
                int beside = (key & 3) << 1, ahead = key >> 2 << 1;
                bool marked = look == GrassStyle.Rim ? (beside & Cover) == 0 || (ahead & Grassy) != 0
                    : (ahead & Cover) != 0 ? (ahead & Grassy) == 0 : (beside & (Cover | Grassy)) == Cover;
                if (marked) marks |= 1 << key;
            }
            return marks;
        }

        // 1 if that side is marked. A table in an int: this runs for every face of grass.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int Marked(int marks, byte[] occ, int at, int side, int n)
            => marks >> ((occ[at + side] & (Cover | Grassy)) >> 1 | (occ[at + side + n] & (Cover | Grassy)) << 1) & 1;

        // The picture for one face of the grass voxel at `at`: n is the index step out of
        // the face, du and dv those along its texture's u and v. Reads only `occ`.
        internal static Renderer3D.UVRect Face(GrassStyle look, byte[] occ, int at, int n, int du, int dv,
            int slot, int tx, int ty, int z)
        {
            if (look == GrassStyle.Wild) // its underside is lawn
                return Math.Abs(dv) < Math.Abs(n) ? WildTop(slot, tx, ty, z, true)
                    : WildSide(slot, tx, ty, z, n, Marked(RimMarks, occ, at, -dv, n) != 0);
            bool rim = look == GrassStyle.Rim;
            int marks = rim ? RimMarks : SkinMarks;
            int mask = Marked(marks, occ, at, -du, n) * Left | Marked(marks, occ, at, du, n) * Right
                | Marked(marks, occ, at, -dv, n) * Top | Marked(marks, occ, at, dv, n) * Bottom;
            // A step between two lawns is all grass, not a band of dirt on every stair.
            bool Inner(int side) => (occ[at + side] & Cover) != 0 && (occ[at + side + n] & Grassy) != 0;
            if (rim && ((mask & (Top | Bottom)) == (Top | Bottom) && (Inner(-dv) || Inner(dv))
                || (mask & (Left | Right)) == (Left | Right) && (Inner(-du) || Inner(du))))
                return Uv(slot, tx, ty, z);
            if ((mask & (Left | Top)) == 0) mask |= Marked(marks, occ, at, -du - dv, n) * TopLeft;
            if ((mask & (Right | Top)) == 0) mask |= Marked(marks, occ, at, du - dv, n) * TopRight;
            if ((mask & (Left | Bottom)) == 0) mask |= Marked(marks, occ, at, dv - du, n) * BottomLeft;
            if ((mask & (Right | Bottom)) == 0) mask |= Marked(marks, occ, at, du + dv, n) * BottomRight;
            if (mask == 0 && !rim)
                return Uv(slot, tx, ty, z);

            // Mirrored or not by position: the picture of the mirrored mask, drawn mirrored.
            int hash = Hash((tx * 73856093) ^ (ty * 19349663) ^ (z * 83492791) ^ (n * 50331653));
            bool flipU = (hash & 16) != 0, flipV = (hash & 32) != 0;
            if (flipU) mask = Swap(Swap(Swap(mask, Left, Right), TopLeft, TopRight), BottomLeft, BottomRight);
            if (flipV) mask = Swap(Swap(Swap(mask, Top, Bottom), TopLeft, BottomLeft), TopRight, BottomRight);
            Point cell = PictureCell(PictureOf[mask]);
            // Whole texels, so an outline lines up from face to face.
            return Part(slot % Columns * Block + cell.X * Cell, slot / Columns * Block + cell.Y * Cell,
                0.02f, flipU, flipV);
        }

        private static int Swap(int mask, int a, int b)
            => mask & ~(a | b) | ((mask & a) != 0 ? b : 0) | ((mask & b) != 0 ? a : 0);

        // Copies new slots to the GPU. Call before drawing.
        internal void Upload(GraphicsDevice gd)
        {
            if (_pixels == null)
                return;
            if (Texture == null)
            {
                Texture = new Texture2D(gd, Width, Height);
                Texture.SetData(_pixels);
            }
            else
                foreach (int slot in _fresh)
                {
                    var part = new Color[Block * Block];
                    Rectangle area = new(slot % Columns * Block, slot / Columns * Block, Block, Block);
                    for (int y = 0; y < Block; y++)
                        Array.Copy(_pixels, (area.Y + y) * Width + area.X, part, y * Block, Block);
                    Texture.SetData(0, area, part, 0, part.Length);
                }
            _fresh.Clear();
        }

        public void Dispose()
        {
            Texture?.Dispose();
            Texture = null;
            _pixels = null;
            _slots.Clear();
            _fresh.Clear();
        }

        private static Color[] Read(Texture2D sheet, Rectangle area)
        {
            try
            {
                var pixels = new Color[area.Width * area.Height];
                sheet.GetData(0, area, pixels, 0, pixels.Length);
                return pixels;
            }
            catch
            {
                return null; // the top falls back to forest grass
            }
        }
    }
}
