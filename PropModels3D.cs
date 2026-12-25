using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria.ID;

namespace Terrarium3D
{
    /// <summary>
    /// Builds textured 3D prop meshes (pots, chests, doors/gates) from Terraria's own
    /// sprite sheets. Texture pixels are read once on the main thread and cached per
    /// sheet; analyzed frame descriptors are cached per style/variant so meshing does
    /// zero GPU readbacks and zero per-prop allocations after first sight.
    /// </summary>
    internal sealed class PropModels3D : IDisposable
    {
        internal Func<Texture2D, Color[]> ReadSheet = Read;

        private sealed class SheetData
        {
            public readonly int Width, Height;
            public readonly Color[] Pixels;
            public readonly Dictionary<int, PotFrame> Pots = new();

            public SheetData(int width, int height, Color[] pixels)
            {
                Width = width;
                Height = height;
                Pixels = pixels;
            }

            public Color At(int x, int y)
                => (uint)x < (uint)Width && (uint)y < (uint)Height ? Pixels[y * Width + x] : Color.Transparent;

            public bool Solid(int x, int y) => At(x, y).A > 128;
        }

        private readonly Dictionary<Texture2D, SheetData> _sheets = new();

        public void Dispose()
        {
            _sheets.Clear();
        }

        private SheetData GetSheet(Texture2D tex)
        {
            if (tex == null || tex.IsDisposed)
                return null;
            if (_sheets.TryGetValue(tex, out var cached))
                return cached;
            Color[] pixels = ReadSheet?.Invoke(tex);
            if (pixels == null || pixels.Length < tex.Width * tex.Height || tex.Width <= 0 || tex.Height <= 0)
            {
                _sheets[tex] = null;
                return null;
            }
            var data = new SheetData(tex.Width, tex.Height, pixels);
            _sheets[tex] = data;
            return data;
        }

        private static Color[] Read(Texture2D tex)
        {
            try
            {
                var pixels = new Color[tex.Width * tex.Height];
                tex.GetData(pixels);
                return pixels;
            }
            catch
            {
                return null;
            }
        }

        private readonly record struct Band(int RyTop, int RyBot, int X0, int X1, float RadiusTop, float RadiusBot);

        private sealed class PotFrame
        {
            public int Fx, Fy;
            public Band[] Bands;
            public float Height;
            public float TopRadius;
            public float InnerRadius;
            public float RimDepth;
            public Vector2 DarkUv;
            public Vector2 RimUv;
            public int TopRy;
        }

        // Convert logical sprite pixel coordinates inside a 32x32 (2x2 tile) frame
        // with Terraria's 2px padding between 16x16 sub-tiles to sheet pixel coordinates.
        private static (int Sx, int Sy) FramePx(int fx, int fy, int rx, int ry)
            => (fx + (rx >= 16 ? 2 : 0) + rx, fy + (ry >= 16 ? 2 : 0) + ry);

        private static PotFrame AnalyzePot(SheetData sheet, int fx, int fy)
        {
            // A pot frame is 2x2 tiles = 36x36 px (two 16px tiles + 2px padding each axis).
            if (fx < 0 || fy < 0 || fx + 34 > sheet.Width || fy + 34 > sheet.Height)
                return null;

            Span<int> minX = stackalloc int[32];
            Span<int> maxX = stackalloc int[32];
            int firstRow = -1, lastRow = -1;
            int maxSpan = 0;

            Color darkest = Color.White;
            int darkestSum = int.MaxValue;
            int darkSx = fx, darkSy = fy;

            for (int ry = 0; ry < 32; ry++)
            {
                int x0 = 32, x1 = -1;
                for (int rx = 0; rx < 32; rx++)
                {
                    var (sx, sy) = FramePx(fx, fy, rx, ry);
                    Color c = sheet.At(sx, sy);
                    if (c.A > 128)
                    {
                        if (rx < x0) x0 = rx;
                        if (rx > x1) x1 = rx;
                        int sum = c.R + c.G + c.B;
                        if (sum < darkestSum)
                        {
                            darkestSum = sum;
                            darkest = c;
                            darkSx = sx;
                            darkSy = sy;
                        }
                    }
                }
                minX[ry] = x0;
                maxX[ry] = x1;
                if (x1 >= x0)
                {
                    if (firstRow < 0) firstRow = ry;
                    lastRow = ry;
                    int span = x1 - x0 + 1;
                    if (span > maxSpan) maxSpan = span;
                }
            }

            if (firstRow < 0 || lastRow < firstRow || maxSpan < 4)
                return null;

            // Keep pots strictly within today's footprint (max radius 0.74, max height 1.69).
            const float MaxRadius = 0.74f;
            const float MaxHeight = 1.69f;
            float rawScale = 1f / 16f;
            float rawMaxR = maxSpan * 0.5f * rawScale;
            float rScale = rawMaxR > MaxRadius ? MaxRadius / (maxSpan * 0.5f) : rawScale;
            int rawH = lastRow - firstRow + 1;
            float hScale = rawH * rawScale > MaxHeight ? MaxHeight / rawH : rawScale;

            // Group consecutive rows within the same 16px sub-tile that have identical bounds
            // so we never cross the 2px sprite padding seam and keep triangle count low.
            var bands = new List<Band>();
            int r = firstRow;
            while (r <= lastRow)
            {
                int subEnd = r < 16 ? Math.Min(15, lastRow) : lastRow;
                if (maxX[r] < minX[r])
                {
                    r++;
                    continue;
                }
                int x0 = minX[r], x1 = maxX[r];
                int start = r;
                while (r + 1 <= subEnd && minX[r + 1] == x0 && maxX[r + 1] == x1)
                    r++;
                float rad = (x1 - x0 + 1) * 0.5f * rScale;
                bands.Add(new Band(start, r, x0, x1, rad, rad));
                r++;
            }

            if (bands.Count == 0)
                return null;

            // Smooth tiny 1px steps between adjacent bands only where height is tall enough,
            // while keeping crisp pixel-art terraced profile.
            float totalH = (lastRow - firstRow + 1) * hScale;
            float topR = bands[0].RadiusTop;
            // Pick a reasonable lip width for the top opening.
            float rimThick = MathF.Min(topR * 0.28f, 0.11f);
            float innerR = MathF.Max(0.08f, topR - rimThick);
            float rimDepth = MathF.Min(0.22f, totalH * 0.22f);

            int rimRow = Math.Min(lastRow, firstRow + 1);
            int rimRx = (minX[rimRow] + maxX[rimRow]) / 2;
            var (rimSx, rimSy) = FramePx(fx, fy, rimRx, rimRow);
            int rimBestSum = -1;
            for (int rx = minX[rimRow]; rx <= maxX[rimRow]; rx++)
            {
                var (sx, sy) = FramePx(fx, fy, rx, rimRow);
                Color c = sheet.At(sx, sy);
                int sum = c.A > 128 ? c.R + c.G + c.B : -1;
                if (sum > rimBestSum) { rimBestSum = sum; rimSx = sx; rimSy = sy; }
            }

            return new PotFrame
            {
                Fx = fx,
                Fy = fy,
                Bands = bands.ToArray(),
                Height = totalH,
                TopRadius = topR,
                InnerRadius = innerR,
                RimDepth = rimDepth,
                DarkUv = new Vector2((darkSx + 0.5f) / sheet.Width, (darkSy + 0.5f) / sheet.Height),
                RimUv = new Vector2((rimSx + 0.5f) / sheet.Width, (rimSy + 0.5f) / sheet.Height),
                TopRy = firstRow
            };
        }

        private const int PotSides = 12;
        private static readonly float[] PotCos = BuildTrig(PotSides, cos: true);
        private static readonly float[] PotSin = BuildTrig(PotSides, cos: false);
        private static readonly float[] PotSideShade = BuildPotShades(PotSides);

        private static float[] BuildTrig(int sides, bool cos)
        {
            var arr = new float[sides + 1];
            for (int i = 0; i <= sides; i++)
            {
                float a = i * MathHelper.TwoPi / sides;
                arr[i] = cos ? MathF.Cos(a) : MathF.Sin(a);
            }
            return arr;
        }

        private static float[] BuildPotShades(int sides)
        {
            var arr = new float[sides];
            // Light from front-right-up so each facet reads as curved next to flat blocks.
            Vector3 sun = Vector3.Normalize(new Vector3(0.35f, 0.45f, 0.82f));
            for (int i = 0; i < sides; i++)
            {
                float a = (i + 0.5f) * MathHelper.TwoPi / sides;
                Vector3 n = new(MathF.Cos(a), 0f, MathF.Sin(a));
                float ndotl = Vector3.Dot(n, sun) * 0.5f + 0.5f;
                arr[i] = 0.68f + 0.30f * ndotl;
            }
            return arr;
        }

        // Maps 12 angular segments cleanly across the two 16px sub-tiles of a pot row
        // without ever sampling the transparent 2px padding seam at rx = 16.
        // Segments 0..5 wrap the +Z hemisphere (facing default camera); 6..11 wrap the -Z back.
        public bool EmitPot(Renderer3D.ChunkMesh.BucketData bucket, Texture2D tex, int fx, int fy,
            Vector3 root, Vector3 light, uint cell)
        {
            SheetData sheet = GetSheet(tex);
            if (sheet == null)
                return false;

            // Normalize to the top-left of the 2x2 pot cell.
            int pfx = (fx / 36) * 36;
            int pfy = (fy / 36) * 36;
            int key = (pfx << 16) | pfy;
            if (!sheet.Pots.TryGetValue(key, out PotFrame frame))
            {
                frame = AnalyzePot(sheet, pfx, pfy);
                sheet.Pots[key] = frame;
            }
            if (frame == null)
                return false;

            float invW = 1f / sheet.Width;
            float invH = 1f / sheet.Height;
            var faces = bucket.Faces;

            int firstRow = frame.Bands[0].RyTop;
            int lastRow = frame.Bands[^1].RyBot;
            float hScale = frame.Height / (lastRow - firstRow + 1);

            for (int b = 0; b < frame.Bands.Length; b++)
            {
                Band band = frame.Bands[b];
                float yTop = (lastRow - band.RyTop + 1) * hScale;
                float yBot = (lastRow - band.RyBot) * hScale;
                float r = band.RadiusTop;

                // Pixel Y range inside a single 16px sub-tile (no 2px seam crossed).
                int syTop = frame.Fy + (band.RyTop >= 16 ? 2 : 0) + band.RyTop;
                int syBot = frame.Fy + (band.RyBot >= 16 ? 2 : 0) + band.RyBot;
                float vTop = (syTop + 0.1f) * invH;
                float vBot = (syBot + 0.9f) * invH;

                int x0 = band.X0;
                int x1 = band.X1;
                int midL = Math.Clamp(15, x0, x1);
                int midR = Math.Clamp(16, x0, x1);

                for (int s = 0; s < PotSides; s++)
                {
                    // Quadrant index 0..3 (3 sides each). Front (+Z): s=0..5 (0..pi). Back (-Z): s=6..11 (pi..2pi).
                    // Within each hemisphere map left half [x0..midL] and right half [midR..x1] inside their own sub-tile.
                    int local = s % 6; // 0..5 across one hemisphere
                    bool front = s < 6;
                    bool leftHalf = front ? local >= 3 : local < 3; // front: 0..2 right, 3..5 left; back mirrored for seamless sides
                    int sub = local % 3;
                    int segX0, segX1;
                    if (!leftHalf)
                    {
                        // Right half of sprite (x >= 16)
                        int start = x1 < 16 ? (x0 + x1) / 2 : midR;
                        int span = Math.Max(0, x1 - start);
                        if (front)
                        {
                            // +X (x1) -> center (start)
                            segX1 = x1 - (span * sub) / 3;
                            segX0 = x1 - (span * (sub + 1)) / 3;
                        }
                        else
                        {
                            // center (start) -> +X (x1)
                            segX0 = start + (span * sub) / 3;
                            segX1 = start + (span * (sub + 1)) / 3;
                        }
                    }
                    else
                    {
                        // Left half of sprite (x <= 15)
                        int end = x0 >= 16 ? (x0 + x1) / 2 : midL;
                        int span = Math.Max(0, end - x0);
                        if (front)
                        {
                            // center (end) -> -X (x0)
                            segX1 = end - (span * sub) / 3;
                            segX0 = end - (span * (sub + 1)) / 3;
                        }
                        else
                        {
                            // -X (x0) -> center (end)
                            segX0 = x0 + (span * sub) / 3;
                            segX1 = x0 + (span * (sub + 1)) / 3;
                        }
                    }

                    // Convert segX0/segX1 inside one 16px sub-tile to UVs (never crossing the 2px gap).
                    int loX = Math.Min(segX0, segX1);
                    int hiX = Math.Max(segX0, segX1);
                    int subPad = loX >= 16 ? 2 : 0;
                    int sx0 = frame.Fx + subPad + loX;
                    int sx1 = frame.Fx + subPad + hiX;
                    float u0 = front ? (sx1 + 0.9f) * invW : (sx0 + 0.1f) * invW;
                    float u1 = front ? (sx0 + 0.1f) * invW : (sx1 + 0.9f) * invW;

                    float c0 = PotCos[s], s0 = PotSin[s];
                    float c1 = PotCos[s + 1], s1 = PotSin[s + 1];
                    Vector3 p0 = root + new Vector3(r * c0, yBot, r * s0);
                    Vector3 p1 = root + new Vector3(r * c1, yBot, r * s1);
                    Vector3 p2 = root + new Vector3(r * c1, yTop, r * s1);
                    Vector3 p3 = root + new Vector3(r * c0, yTop, r * s0);

                    float shade = PotSideShade[s];
                    Color vc = new(light * shade);
                    Color sc = new(shade, shade, shade);
                    // Clockwise from outside so cross(p1-p0, p2-p0) points inward.
                    faces.Add(new(p0, vc, new(u0, vBot)));
                    faces.Add(new(p1, vc, new(u1, vBot)));
                    faces.Add(new(p2, vc, new(u1, vTop)));
                    faces.Add(new(p0, vc, new(u0, vBot)));
                    faces.Add(new(p2, vc, new(u1, vTop)));
                    faces.Add(new(p3, vc, new(u0, vTop)));
                    bucket.AddQuadMeta(sc, sc, sc, sc, cell);
                }

                // Horizontal step caps between adjacent bands so tapered silhouettes are completely closed.
                float yTopStep = yTop;
                if (b == 0)
                {
                    EmitPotOpening(bucket, root, frame, light, cell);
                }
                else
                {
                    float prevR = frame.Bands[b - 1].RadiusBot;
                    if (prevR < r - 0.001f)
                        EmitRingCap(bucket, root, yTopStep, prevR, r, up: true, frame.RimUv, light, cell, 0.96f);
                    else if (prevR > r + 0.001f)
                        EmitRingCap(bucket, root, yTopStep, r, prevR, up: false, frame.DarkUv, light, cell, 0.56f);
                }

                if (b == frame.Bands.Length - 1)
                {
                    // Closed bottom cap.
                    Color vc = new(light * 0.48f);
                    Color sc = new(0.48f, 0.48f, 0.48f);
                    Vector3 center = root + new Vector3(0f, yBot, 0f);
                    for (int s = 0; s < PotSides; s++)
                    {
                        Vector3 p0 = root + new Vector3(r * PotCos[s], yBot, r * PotSin[s]);
                        Vector3 p1 = root + new Vector3(r * PotCos[s + 1], yBot, r * PotSin[s + 1]);
                        // Facing -Y (downward): cross(p1-center, p0-center) points +Y (inward).
                        faces.Add(new(center, vc, frame.DarkUv));
                        faces.Add(new(p1, vc, frame.DarkUv));
                        faces.Add(new(p0, vc, frame.DarkUv));
                        bucket.AddTriMeta(sc, sc, sc, cell);
                    }
                }
            }

            return true;
        }

        private static void EmitPotOpening(Renderer3D.ChunkMesh.BucketData bucket, Vector3 root,
            PotFrame frame, Vector3 light, uint cell)
        {
            float yRim = frame.Height;
            float yPit = MathF.Max(0.05f, yRim - frame.RimDepth);
            float rOut = frame.TopRadius;
            float rIn = frame.InnerRadius;
            var faces = bucket.Faces;

            // Flat lip around the top opening.
            EmitRingCap(bucket, root, yRim, rIn, rOut, up: true, frame.RimUv, light, cell, 1f);

            // Inner vertical wall of the neck (normals point inward).
            for (int s = 0; s < PotSides; s++)
            {
                float c0 = PotCos[s], s0 = PotSin[s];
                float c1 = PotCos[s + 1], s1 = PotSin[s + 1];
                Vector3 p0 = root + new Vector3(rIn * c0, yPit, rIn * s0);
                Vector3 p1 = root + new Vector3(rIn * c0, yRim, rIn * s0);
                Vector3 p2 = root + new Vector3(rIn * c1, yRim, rIn * s1);
                Vector3 p3 = root + new Vector3(rIn * c1, yPit, rIn * s1);
                float shade = 0.24f + 0.14f * (1f - PotSideShade[s]);
                Color vc = new(light * shade);
                Color sc = new(shade, shade, shade);
                faces.Add(new(p0, vc, frame.DarkUv));
                faces.Add(new(p1, vc, frame.DarkUv));
                faces.Add(new(p2, vc, frame.DarkUv));
                faces.Add(new(p0, vc, frame.DarkUv));
                faces.Add(new(p2, vc, frame.DarkUv));
                faces.Add(new(p3, vc, frame.DarkUv));
                bucket.AddQuadMeta(sc, sc, sc, sc, cell);
            }

            // Dark recessed floor of the opening (facing +Y).
            Color pitC = new(light * 0.16f);
            Color pitS = new(0.16f, 0.16f, 0.16f);
            Vector3 center = root + new Vector3(0f, yPit, 0f);
            for (int s = 0; s < PotSides; s++)
            {
                Vector3 p0 = root + new Vector3(rIn * PotCos[s], yPit, rIn * PotSin[s]);
                Vector3 p1 = root + new Vector3(rIn * PotCos[s + 1], yPit, rIn * PotSin[s + 1]);
                // Facing +Y (upward): cross(p0-center, p1-center) points -Y (inward).
                faces.Add(new(center, pitC, frame.DarkUv));
                faces.Add(new(p0, pitC, frame.DarkUv));
                faces.Add(new(p1, pitC, frame.DarkUv));
                bucket.AddTriMeta(pitS, pitS, pitS, cell);
            }
        }

        private static void EmitRingCap(Renderer3D.ChunkMesh.BucketData bucket, Vector3 root,
            float y, float rIn, float rOut, bool up, Vector2 uv, Vector3 light, uint cell, float shade)
        {
            var faces = bucket.Faces;
            Color vc = new(light * shade);
            Color sc = new(shade, shade, shade);
            for (int s = 0; s < PotSides; s++)
            {
                float c0 = PotCos[s], s0 = PotSin[s];
                float c1 = PotCos[s + 1], s1 = PotSin[s + 1];
                Vector3 o0 = root + new Vector3(rOut * c0, y, rOut * s0);
                Vector3 o1 = root + new Vector3(rOut * c1, y, rOut * s1);
                Vector3 i1 = root + new Vector3(rIn * c1, y, rIn * s1);
                Vector3 i0 = root + new Vector3(rIn * c0, y, rIn * s0);
                if (up)
                {
                    faces.Add(new(o0, vc, uv));
                    faces.Add(new(o1, vc, uv));
                    faces.Add(new(i1, vc, uv));
                    faces.Add(new(o0, vc, uv));
                    faces.Add(new(i1, vc, uv));
                    faces.Add(new(i0, vc, uv));
                }
                else
                {
                    faces.Add(new(o0, vc, uv));
                    faces.Add(new(i0, vc, uv));
                    faces.Add(new(i1, vc, uv));
                    faces.Add(new(o0, vc, uv));
                    faces.Add(new(i1, vc, uv));
                    faces.Add(new(o1, vc, uv));
                }
                bucket.AddQuadMeta(sc, sc, sc, sc, cell);
            }
        }
    }
}
