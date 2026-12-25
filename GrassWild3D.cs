using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Terrarium3D
{
    /// <summary>
    /// The Wild look: three lawns that take turns over the land, worn patches, dirt sides whose
    /// picture goes on from block to block, and grass hanging over their top.
    /// </summary>
    internal sealed partial class GrassTop3D
    {
        // Cells of a slot: lawns at (0,0), (8,0) and (12,0), 4x4 each; a worn patch by which of
        // its sides have grass at (4,0), 4x4; dirt at (8,4) and dirt under grass at (0,8), 8x8.
        private const int Lawns = 3, Side = 4 * Cell, Wall = 8 * Cell;
        private static int LawnX(int lawn) => lawn == 0 ? 0 : 4 + 4 * lawn;

        private void FillWild(int slot, ushort type, bool unpainted, Vector3? sheetColour, Color[] soil)
        {
            int left = slot % Columns * Block, top = slot / Columns * Block;
            void Put(int x, int y, Vector3 c) => _pixels[(top + y) * Width + left + x] = new Color(c);
            Vector3 mid = Vector3.Zero, earth = Vector3.Zero;
            Vector3[] shades = Shades(type, unpainted, sheetColour);
            foreach (Vector3 shade in shades) mid += shade / shades.Length;
            if (soil == null) earth = Soilless.ToVector3();
            else foreach (Color c in soil) earth += c.ToVector3() / soil.Length;
            // Warm leans to dry yellow.
            Vector3 Green(float light, float warm = 0f) => mid * light + new Vector3(0.16f, 0.05f, -0.02f) * warm;

            var random = new Random(9);
            bool flowers = !(Terraria.ID.TileID.Sets.Corrupt[type] || Terraria.ID.TileID.Sets.Crimson[type]
                || type is Terraria.ID.TileID.AshGrass or Terraria.ID.TileID.MushroomGrass);
            var lawns = new Vector3[Lawns][];
            for (int lawn = 0; lawn < Lawns; lawn++)
            {
                Vector3[] pixels = lawns[lawn] = Lawn(lawn, random, Green, flowers);
                // As bright on average as every other look, so the far land has its colour.
                Vector3 mean = Vector3.Zero;
                foreach (Vector3 c in pixels) mean += c / pixels.Length;
                Vector3 scale = mid / Vector3.Max(mean * MeanTint, new Vector3(0.01f));
                for (int i = 0; i < pixels.Length; i++)
                    Put(LawnX(lawn) * Cell + i % Side, i / Side, pixels[i] *= scale);
            }

            Vector3[] dirt = Dirt(random, earth);
            for (int i = 0; i < dirt.Length; i++)
            {
                int x = i % Wall, y = i / Wall, row = y / Cell, down = y % Cell;
                Put(Wall + x, Side + y, dirt[i]);
                // Grass hangs down it, of another length everywhere.
                float blade = Value(x / 2, row, 64, 8, 13) * Value(x / 2, row, 64, 8, 51);
                float reach = 2.5f + 3.5f * Smooth(x + 7, row * Cell, 9, 8, 41) + 4.5f * blade
                    + ((Hash(x / Cell * 7349 ^ row * 9173) & 7) == 0 ? 2f : 0f);
                Put(x, Wall + y, down < reach
                    ? Green((down > reach - 1.2f ? 0.7f : 1.12f - 0.028f * down) * (0.92f + 0.16f * Value(x / 2, row, 64, 8, 99)),
                        down < 2 ? 0.25f : 0f)
                    : dirt[i] * (down < reach + 1.5f ? 0.7f : down < reach + 3f ? 0.88f : 1f));
            }

            for (int sides = 0; sides < 16; sides++)
            {
                bool Grass(int x, int y) => (sides & Left) != 0 && x < WornReach[y] || (sides & Right) != 0 && Cell - 1 - x < WornReach[y]
                    || (sides & Top) != 0 && y < WornReach[x] || (sides & Bottom) != 0 && Cell - 1 - y < WornReach[x];
                for (int y = 0; y < Cell; y++)
                    for (int x = 0; x < Cell; x++)
                    {
                        bool green = Grass(x, y);
                        bool border = x > 0 && Grass(x - 1, y) != green || x < Cell - 1 && Grass(x + 1, y) != green
                            || y > 0 && Grass(x, y - 1) != green || y < Cell - 1 && Grass(x, y + 1) != green;
                        Vector3 c = green ? lawns[0][y * Side + x] : dirt[(40 + y) * Wall + 40 + x];
                        Put((4 + sides % 4) * Cell + x, sides / 4 * Cell + y, c * (!border ? 1f : green ? 0.66f : 0.82f));
                    }
            }
        }

        private static readonly byte[] WornReach = { 6, 7, 5, 4, 8, 10, 7, 5, 6, 9, 11, 7, 4, 5, 8, 6 };

        // 4x4 cells of short grass, of tall grass with flowers, or of clover. Nothing
        // crosses a cell's edge, so any cell goes beside any other.
        private static Vector3[] Lawn(int lawn, Random random, Func<float, float, Vector3> green, bool flowers)
        {
            var pixels = new Vector3[Side * Side];
            for (int i = 0; i < pixels.Length; i++)
            {
                int speck = Hash(i % Side * 7349 ^ i / Side * 9173 ^ lawn * 331) & 255;
                pixels[i] = green(speck < 26 ? 0.91f : speck > 232 ? 1.06f : 1f, 0f);
            }
            for (int cell = 0; cell < 16; cell++)
            {
                void Dot(int x, int y, Vector3 c)
                {
                    if (x is >= 0 and < Cell && y is >= 0 and < Cell)
                        pixels[(cell / 4 * Cell + y) * Side + cell % 4 * Cell + x] = c;
                }
                int count = lawn == 0 ? random.Next(2, 6) : lawn == 1 ? random.Next(7, 11) : random.Next(3, 6);
                for (int i = 0; i < count; i++)
                {
                    int x = random.Next(1, 15), y = random.Next(3, 16);
                    if (lawn == 2)
                    {
                        Vector3 leaf = green(0.98f + 0.18f * random.NextSingle(), 0f), shade = green(0.62f, 0f);
                        Dot(x, y, shade); Dot(x + 1, y + 1, shade); Dot(x - 1, y + 1, shade); Dot(x, y + 2, shade);
                        Dot(x, y - 1, leaf); Dot(x + 1, y - 1, leaf); Dot(x - 1, y, leaf); Dot(x - 2, y, leaf);
                        Dot(x + 1, y, green(1.22f, 0f)); Dot(x + 2, y, leaf);
                        continue;
                    }
                    int tall = lawn == 1 ? random.Next(3, 7) : random.Next(2, 4), lean = random.Next(-1, 2);
                    float warm = lawn == 1 ? random.NextSingle() * 0.9f : 0.2f;
                    Dot(x, y, green(0.66f, 0f)); Dot(x + 1, y, green(0.72f, 0f));
                    for (int k = 1; k <= tall; k++)
                        Dot(x + (k > tall / 2 ? lean : 0), y - k, green(0.88f + 0.4f * k / tall, warm * k / tall));
                    if (random.Next(2) == 0) { Dot(x + 2, y - 1, green(1.08f, warm)); Dot(x + 3, y - 2, green(1.2f, warm)); }
                }
                if (flowers && lawn == 1 && random.Next(3) == 0)
                {
                    int x = random.Next(3, 13), y = random.Next(3, 13);
                    Vector3 petal = random.Next(2) == 0 ? new(0.93f, 0.91f, 0.84f) : new(0.94f, 0.80f, 0.33f);
                    Dot(x - 1, y, petal); Dot(x + 1, y, petal); Dot(x, y - 1, petal); Dot(x, y + 1, petal);
                    Dot(x, y, new(0.81f, 0.55f, 0.19f));
                }
            }
            return pixels;
        }

        // 8x8 cells of dirt that join with themselves: blots, stones and roots.
        private static Vector3[] Dirt(Random random, Vector3 earth)
        {
            var dirt = new Vector3[Wall * Wall];
            for (int i = 0; i < dirt.Length; i++)
            {
                int x = i % Wall, y = i / Wall, speck = Hash(x * 7349 ^ y * 9173) & 255;
                float bend = 26f * Smooth(x, y, 5, 3, 5) + 6f * Smooth(x, y, 16, 8, 6);
                float layer = 0.6f * Smooth(0, y + bend, 1, 8, 77) + 0.4f * Smooth(x, y, 7, 9, 21), blot = Smooth(x, y, 9, 11, 3);
                float light = (layer < 0.36f ? 0.9f : layer > 0.66f ? 1.06f : 0.98f)
                    + (blot < 0.3f ? -0.07f : blot > 0.74f ? 0.06f : 0f) + (speck < 14 ? -0.12f : speck > 244 ? 0.09f : 0f);
                dirt[i] = earth * light * (layer > 0.66f ? new Vector3(1.04f, 0.99f, 0.92f) : Vector3.One);
            }
            void Dot(int x, int y, Vector3 c) => dirt[(y & Wall - 1) * Wall + (x & Wall - 1)] = c;
            for (int i = 0; i < 70; i++) // stones, lit from above
            {
                int x = random.Next(Wall), y = random.Next(Wall), w = random.Next(2, i % 9 == 0 ? 8 : 5), h = Math.Max(2, w * 2 / 3);
                Vector3 stone = Vector3.Lerp(earth * 1.12f, new Vector3(0.52f, 0.51f, 0.5f), i % 3 == 0 ? 0.85f : 0.3f);
                for (int b = 0; b < h; b++)
                    for (int a = 0; a < w; a++)
                        if (w < 4 || a > 0 && a < w - 1 || b > 0 && b < h - 1)
                            Dot(x + a, y + b, stone * (b == 0 ? 1.2f : b == h - 1 ? 0.8f : 1f));
                for (int a = 0; a < w; a++)
                    Dot(x + a, y + h, earth * 0.66f);
            }
            for (int i = 0; i < 9; i++) // roots
            {
                float x = random.Next(Wall), way = random.NextSingle() - 0.5f;
                int y = random.Next(Wall), length = random.Next(9, 24);
                for (int k = 0; k < length; k++, x += way + random.NextSingle() - 0.5f)
                {
                    Dot((int)x, y + k, earth * new Vector3(0.62f, 0.56f, 0.5f));
                    if (k < length / 2) Dot((int)x + 1, y + k, earth * 0.8f);
                }
            }
            return dirt;
        }

        // Noise over a wall's texels that joins with itself: nx by ny lattice points.
        private static float Value(int x, int y, int nx, int ny, int seed)
            => (Hash(((x % nx + nx) % nx * 7349) ^ ((y % ny + ny) % ny * 9173) ^ seed) & 1023) / 1023f;

        private static float Smooth(float x, float y, int nx, int ny, int seed)
        {
            x *= (float)nx / Wall;
            y *= (float)ny / Wall;
            int ix = (int)MathF.Floor(x), iy = (int)MathF.Floor(y);
            return MathHelper.Lerp(MathHelper.SmoothStep(Value(ix, iy, nx, ny, seed), Value(ix + 1, iy, nx, ny, seed), x - ix),
                MathHelper.SmoothStep(Value(ix, iy + 1, nx, ny, seed), Value(ix + 1, iy + 1, nx, ny, seed), x - ix),
                MathHelper.SmoothStep(0f, 1f, y - iy));
        }

        // Where the lawn is worn down to the dirt.
        private static bool Worn(int tx, int z) => World3D.SmoothNoise(tx * 0.17f, 4.1f, z * 0.17f) * 0.7f
            + World3D.SmoothNoise(tx * 0.5f, 8.1f, z * 0.5f) * 0.3f > 0.70f;

        // Lusher and drier land.
        internal static Color Tint(Color light, int tx, int ty, int z) => new(light.ToVector3() * TintAt(tx, ty, z));

        private static readonly Vector3 MeanTint = AverageTint();

        private static Vector3 TintAt(int tx, int ty, int z)
        {
            float dry = (World3D.SmoothNoise(tx * 0.05f, ty * 0.05f, z * 0.05f) - 0.5f) * 1.9f + 0.5f
                + (World3D.SmoothNoise(tx * 0.3f, ty * 0.3f, z * 0.3f) - 0.5f) * 0.35f;
            return Vector3.Min(Vector3.One, Vector3.Lerp(new(0.80f, 0.86f, 0.95f), new(1.28f, 1.06f, 0.85f), Math.Clamp(dry, 0f, 1f)));
        }

        private static Vector3 AverageTint()
        {
            Vector3 total = Vector3.Zero;
            for (int i = 0; i < 4096; i++)
                total += TintAt(i % 64 * 13, 300, i / 64 * 13) / 4096;
            return total;
        }

        // The darker and lighter stretches of a dirt wall.
        internal static Color Soil(Color light, int tx, int ty, int z)
            => new(light.ToVector3() * (0.84f + 0.32f * World3D.SmoothNoise(tx * 0.11f, ty * 0.16f, z * 0.11f)));

        // How many blades stand on a block: they grow in clumps.
        internal static int Blades(int tx, int z)
        {
            int count = (int)(18f * (World3D.SmoothNoise(tx * 0.13f, 6.6f, z * 0.13f) - 0.22f));
            return count > 0 && !Worn(tx, z) ? count : 0;
        }

        // The top of a block. Mowed grass is one short lawn, without worn patches.
        internal static Renderer3D.UVRect WildTop(int slot, int tx, int ty, int z, bool mowed)
        {
            if (!mowed && Worn(tx, z))
            {
                int sides = (Worn(tx - 1, z) ? 0 : Left) | (Worn(tx + 1, z) ? 0 : Right)
                    | (Worn(tx, z - 1) ? 0 : Top) | (Worn(tx, z + 1) ? 0 : Bottom);
                return CellAt(slot, 4 + sides % 4, sides / 4, false);
            }
            int hash = Hash((tx * 73856093) ^ (ty * 19349663) ^ (z * 83492791));
            float n = mowed ? 0.5f : World3D.SmoothNoise(tx * 0.09f, 2.2f, z * 0.09f) + ((hash >> 8 & 63) / 63f - 0.5f) * 0.12f;
            return CellAt(slot, LawnX(n > 0.6f ? 1 : n < 0.36f ? 2 : 0) + (hash & 3), hash >> 2 & 3, (hash & 16) != 0);
        }

        // A side: its cell follows the position, so stones and roots go on over the wall.
        private static Renderer3D.UVRect WildSide(int slot, int tx, int ty, int z, int n, bool hanging)
        {
            int across = (Math.Abs(n) == 1 ? tx : z + 3) & 7;
            return CellAt(slot, hanging ? across : 8 + across, (hanging ? 8 : 4) + (ty & 7), n < 0);
        }

        private static Renderer3D.UVRect CellAt(int slot, int x, int y, bool flipU)
            => Part(slot % Columns * Block + x * Cell, slot / Columns * Block + y * Cell, 0.02f, flipU, false);
    }
}
