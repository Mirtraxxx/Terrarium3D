using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.ID;

namespace Terrarium3D
{
    /// <summary>
    /// The tops of grass blocks. One atlas holds a speckled swatch per grass type (and
    /// paint), coloured from that type's own tile sheet, so every top still draws from
    /// one texture. A block picks its part of the swatch from where it is.
    /// </summary>
    internal sealed class GrassTop3D : IDisposable
    {
        private const int Cell = 16, Swatch = 4 * Cell, Columns = 16, Size = Columns * Swatch;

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
        internal (Color[] Pixels, int Width) Sheet => (_pixels, Size);

        // Grass by the game's own sets, so modded grass is included. Moss is not: its
        // sheet is stone with a thin fringe, and it keeps its own tile as the top.
        internal static bool IsGrass(ushort type) => !Main.tileMoss[type]
            && (TileID.Sets.Grass[type] || TileID.Sets.GrassSpecial[type] || TileID.Sets.NeedsGrassFraming[type]
                || TileID.Sets.Conversion.Grass[type] || TileID.Sets.Conversion.JungleGrass[type]
                || TileID.Sets.Conversion.MushroomGrass[type] || TileID.Sets.Conversion.GolfGrass[type]);

        // The swatch of a grass type, made on first use. Main thread only.
        internal int Slot(ushort type, Texture2D sheet, byte paint = 0, Texture2D painted = null)
        {
            if (_slots.TryGetValue((type, paint), out int slot))
                return slot;
            if (_slots.Count == Columns * Columns)
                return _slots.GetValueOrDefault((type, (byte)0));
            slot = _slots.Count;
            _slots[(type, paint)] = slot;
            Fill(slot, type, paint == 0, BladeColour(sheet, painted));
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

        private void Fill(int slot, ushort type, bool unpainted, Vector3? sheetColour)
        {
            _pixels ??= new Color[Size * Size];
            Vector3[] shades = Shades(type, unpainted, sheetColour);
            for (int y = 0; y < Swatch; y++)
                for (int x = 0; x < Swatch; x++)
                {
                    int hash = Hash((x * 73856093) ^ (y * 19349663));
                    _pixels[(slot / Columns * Swatch + y) * Size + slot % Columns * Swatch + x]
                        = Texel(shades[(hash & 0x7fffffff) % shades.Length], (hash >> 4) & 0xF);
                }
        }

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
            int x = slot % Columns * Swatch + (hash & 3) * Cell, y = slot / Columns * Swatch + (hash >> 2 & 3) * Cell;
            // Half-pixel inset: PointClamp never samples the neighbouring cell.
            float u0 = (x + 0.5f) / Size, u1 = (x + Cell - 0.5f) / Size;
            float v0 = (y + 0.5f) / Size, v1 = (y + Cell - 0.5f) / Size;
            if ((hash & 16) != 0) (u0, u1) = (u1, u0);
            if ((hash & 32) != 0) (v0, v1) = (v1, v0);
            return new Renderer3D.UVRect(u0, v0, u1, v1);
        }

        // Copies new swatches to the GPU. Call before drawing.
        internal void Upload(GraphicsDevice gd)
        {
            if (_pixels == null)
                return;
            if (Texture == null)
            {
                Texture = new Texture2D(gd, Size, Size);
                Texture.SetData(_pixels);
            }
            else
                foreach (int slot in _fresh)
                {
                    var part = new Color[Swatch * Swatch];
                    Rectangle area = new(slot % Columns * Swatch, slot / Columns * Swatch, Swatch, Swatch);
                    for (int y = 0; y < Swatch; y++)
                        Array.Copy(_pixels, (area.Y + y) * Size + area.X, part, y * Swatch, Swatch);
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
