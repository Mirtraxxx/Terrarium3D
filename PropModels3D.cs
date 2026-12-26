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
            public readonly Dictionary<int, ChestFrame> Chests = new();
            public readonly Dictionary<int, DoorFrame> Doors = new();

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

        private sealed class ChestFrame
        {
            public int Fx, Fy;
            public int FirstRow, LastRow, LidRow;
            public int BaseX0, BaseX1;
            public Band[] LidBands;
            public float Width, BaseH, TotalH, HalfDepth;
            public Vector2 DarkUv;
            public int LockY0, LockY1;
            public int BackSampleX1; // outer plank+strap sample [BaseX0..BackSampleX1] without center lock
            public bool HasLock;
        }

        private sealed class DoorFrame
        {
            public int Fx, Fy;
            public int MinX, MaxX, MinY, MaxY;
            public int TopX0, TopX1, BotX0, BotX1;
            public int HingeY0, HingeY1, LatchY0, LatchY1;
            public Vector2 EdgeUv;
            public Vector2 DarkUv;
            public Vector2 KnobUv;
            public Vector2 TrimUv;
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

        // ---- Chests (Containers / Containers2) ----

        private static ChestFrame AnalyzeChest(SheetData sheet, int fx, int fy)
        {
            // A closed chest frame is 2x2 tiles = 36x36 px (two 16px tiles + 2px padding).
            if (fx < 0 || fy < 0 || fx + 34 > sheet.Width || fy + 34 > sheet.Height)
                return null;

            Span<int> minX = stackalloc int[32];
            Span<int> maxX = stackalloc int[32];
            int firstRow = -1, lastRow = -1;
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
                }
            }

            if (firstRow < 0 || lastRow - firstRow < 12)
                return null;

            // Find base width from lower half (rows 20..lastRow).
            int baseX0 = 32, baseX1 = -1;
            for (int ry = Math.Max(firstRow, lastRow - 10); ry <= lastRow; ry++)
                if (maxX[ry] >= minX[ry])
                {
                    if (minX[ry] < baseX0) baseX0 = minX[ry];
                    if (maxX[ry] > baseX1) baseX1 = maxX[ry];
                }
            if (baseX1 - baseX0 < 12)
                return null;

            // Detect lid-body horizontal seam (darkest row across the interior in ry = 14..20),
            // ignoring the center 4 columns where the lock sits.
            int lidRow = Math.Clamp(18, firstRow + 4, lastRow - 6);
            int bestSeam = int.MaxValue;
            int seamLo = Math.Max(firstRow + 4, 14);
            int seamHi = Math.Min(lastRow - 6, 20);
            for (int ry = seamLo; ry <= seamHi; ry++)
            {
                if (maxX[ry] < minX[ry]) continue;
                int sum = 0, cnt = 0;
                for (int rx = baseX0 + 2; rx <= baseX1 - 2; rx++)
                {
                    if (rx >= 14 && rx <= 17) continue;
                    var (sx, sy) = FramePx(fx, fy, rx, ry);
                    Color c = sheet.At(sx, sy);
                    if (c.A > 128) { sum += c.R + c.G + c.B; cnt++; }
                }
                if (cnt > 0 && sum / cnt < bestSeam)
                {
                    bestSeam = sum / cnt;
                    lidRow = ry;
                }
            }

            // Build stepped lid bands from firstRow to lidRow-1 (never crossing ry=16 sub-tile seam).
            var lidBands = new List<Band>();
            int r = firstRow;
            while (r < lidRow)
            {
                int subEnd = r < 16 ? Math.Min(15, lidRow - 1) : lidRow - 1;
                if (maxX[r] < minX[r]) { r++; continue; }
                int x0 = minX[r], x1 = maxX[r];
                int start = r;
                while (r + 1 <= subEnd && minX[r + 1] == x0 && maxX[r + 1] == x1)
                    r++;
                lidBands.Add(new Band(start, r, x0, x1, 0f, 0f));
                r++;
            }
            if (lidBands.Count == 0)
                return null;

            // Keep chest strictly within today's footprint: w<=1.86, h<=1.30, halfD<=0.63 (+lock <=0.705).
            float rawSpan = baseX1 - baseX0 + 1;
            float width = MathF.Min(1.86f, rawSpan * (1.82f / 32f));
            int rawH = lastRow - firstRow + 1;
            float totalH = MathF.Min(1.30f, MathF.Max(1.05f, rawH * (1.30f / 26f)));
            float baseH = totalH * ((lastRow - lidRow + 1f) / rawH);
            // Keep hinge close to the classic ~0.60..0.92 range so locks line up nicely.
            baseH = Math.Clamp(baseH, totalH * 0.48f, totalH * 0.72f);
            float halfDepth = 0.60f;

            // Lock sits around the center 4 columns near lidRow.
            int lockY0 = Math.Max(firstRow + 1, lidRow - 3);
            int lockY1 = Math.Min(lastRow - 1, lidRow + 2);
            bool hasLock = lockY1 > lockY0;

            // Outer columns [baseX0..backSampleX1] contain trim, vertical strap, and planks without the center lock.
            int backSampleX1 = Math.Min(13, Math.Max(baseX0 + 6, Math.Min(15, baseX0 + 11)));

            return new ChestFrame
            {
                Fx = fx,
                Fy = fy,
                FirstRow = firstRow,
                LastRow = lastRow,
                LidRow = lidRow,
                BaseX0 = baseX0,
                BaseX1 = baseX1,
                LidBands = lidBands.ToArray(),
                Width = width,
                BaseH = baseH,
                TotalH = totalH,
                HalfDepth = halfDepth,
                DarkUv = new Vector2((darkSx + 0.5f) / sheet.Width, (darkSy + 0.5f) / sheet.Height),
                LockY0 = lockY0,
                LockY1 = lockY1,
                BackSampleX1 = backSampleX1,
                HasLock = hasLock
            };
        }

        public bool EmitChest(Renderer3D.ChunkMesh.BucketData bucket, Texture2D tex, int fx, int fy,
            Vector3 root, Vector3 light, uint cell, int facingSign,
            out int lidStart, out Vector3 pivot, out int front)
        {
            lidStart = bucket.Faces.Count;
            pivot = root;
            front = facingSign == 0 ? -1 : facingSign;

            SheetData sheet = GetSheet(tex);
            if (sheet == null)
                return false;

            int pfx = (fx / 36) * 36;
            int pfy = 0; // closed frame row
            int key = (pfx << 16) | pfy;
            if (!sheet.Chests.TryGetValue(key, out ChestFrame frame))
            {
                frame = AnalyzeChest(sheet, pfx, pfy);
                sheet.Chests[key] = frame;
            }
            if (frame == null)
                return false;

            float invW = 1f / sheet.Width;
            float invH = 1f / sheet.Height;
            float hw = frame.Width * 0.5f;
            float hd = frame.HalfDepth;
            float yBase = frame.BaseH;

            bool lockFront = facingSign >= 0; // +Z face
            bool lockBack = facingSign <= 0;  // -Z face

            // ---- Stationary base (0 .. yBase) ----
            // Front (+Z) face: sprite pixels or mirrored plank back (no keyhole).
            EmitChestZFace(bucket, sheet, frame, root, -hw, hw, 0f, yBase, hd, +1,
                frame.BaseX0, frame.BaseX1, frame.LidRow, frame.LastRow, lockFront, light, cell, invW, invH, 0.81f);
            // Back (-Z) face.
            EmitChestZFace(bucket, sheet, frame, root, -hw, hw, 0f, yBase, -hd, -1,
                frame.BaseX0, frame.BaseX1, frame.LidRow, frame.LastRow, lockBack, light, cell, invW, invH, 0.88f);
            // Left (-X) and Right (+X) side faces using chest's own corner trim & plank rows.
            EmitChestXFace(bucket, sheet, frame, root, -hw, 0f, yBase, -hd, hd, -1,
                frame.BaseX0, Math.Min(15, frame.BaseX0 + 10), frame.LidRow, frame.LastRow, light, cell, invW, invH, 0.68f);
            EmitChestXFace(bucket, sheet, frame, root, hw, 0f, yBase, -hd, hd, +1,
                Math.Max(16, frame.BaseX1 - 10), frame.BaseX1, frame.LidRow, frame.LastRow, light, cell, invW, invH, 0.74f);
            // Bottom (-Y) face.
            EmitSolidQuad(bucket,
                root + new Vector3(-hw, 0f, hd), root + new Vector3(hw, 0f, hd),
                root + new Vector3(hw, 0f, -hd), root + new Vector3(-hw, 0f, -hd),
                frame.DarkUv, light, cell, 0.48f);

            // Hollow interior rim and dark cavity floor (visible when lid opens).
            float rim = 0.12f;
            float cavY = MathF.Max(0.12f, yBase - 0.16f);
            float iW = MathF.Max(0.2f, hw - rim);
            float iD = MathF.Max(0.15f, hd - rim);
            // Top rim strips (+Y).
            EmitSolidQuad(bucket, root + new Vector3(-hw, yBase, -hd), root + new Vector3(hw, yBase, -hd),
                root + new Vector3(hw, yBase, -iD), root + new Vector3(-hw, yBase, -iD), frame.DarkUv, light, cell, 0.56f);
            EmitSolidQuad(bucket, root + new Vector3(-hw, yBase, iD), root + new Vector3(hw, yBase, iD),
                root + new Vector3(hw, yBase, hd), root + new Vector3(-hw, yBase, hd), frame.DarkUv, light, cell, 0.56f);
            EmitSolidQuad(bucket, root + new Vector3(-hw, yBase, -iD), root + new Vector3(-iW, yBase, -iD),
                root + new Vector3(-iW, yBase, iD), root + new Vector3(-hw, yBase, iD), frame.DarkUv, light, cell, 0.52f);
            EmitSolidQuad(bucket, root + new Vector3(iW, yBase, -iD), root + new Vector3(hw, yBase, -iD),
                root + new Vector3(hw, yBase, iD), root + new Vector3(iW, yBase, iD), frame.DarkUv, light, cell, 0.52f);
            // Dark recessed floor (+Y).
            EmitSolidQuad(bucket, root + new Vector3(-iW, cavY, -iD), root + new Vector3(iW, cavY, -iD),
                root + new Vector3(iW, cavY, iD), root + new Vector3(-iW, cavY, iD), frame.DarkUv, light, cell, 0.18f);
            // Inner cavity walls.
            EmitSolidQuad(bucket, root + new Vector3(-iW, cavY, -iD), root + new Vector3(-iW, yBase, -iD),
                root + new Vector3(iW, yBase, -iD), root + new Vector3(iW, cavY, -iD), frame.DarkUv, light, cell, 0.25f);
            EmitSolidQuad(bucket, root + new Vector3(-iW, cavY, iD), root + new Vector3(iW, cavY, iD),
                root + new Vector3(iW, yBase, iD), root + new Vector3(-iW, yBase, iD), frame.DarkUv, light, cell, 0.22f);
            EmitSolidQuad(bucket, root + new Vector3(-iW, cavY, -iD), root + new Vector3(-iW, cavY, iD),
                root + new Vector3(-iW, yBase, iD), root + new Vector3(-iW, yBase, -iD), frame.DarkUv, light, cell, 0.20f);
            EmitSolidQuad(bucket, root + new Vector3(iW, cavY, -iD), root + new Vector3(iW, yBase, -iD),
                root + new Vector3(iW, yBase, iD), root + new Vector3(iW, cavY, iD), frame.DarkUv, light, cell, 0.20f);

            // ---- Stepped/curved lid (animated via PartKind.Lid) ----
            lidStart = bucket.Faces.Count;
            pivot = root + new Vector3(0f, yBase, -front * hd);

            float lidH = frame.TotalH - yBase;
            int lidPxH = frame.LidRow - frame.FirstRow;
            float baseSpan = frame.BaseX1 - frame.BaseX0 + 1f;
            float xScale = frame.Width / baseSpan;

            for (int b = frame.LidBands.Length - 1; b >= 0; b--)
            {
                Band band = frame.LidBands[b];
                float yBot = yBase + (frame.LidRow - 1 - band.RyBot) * (lidH / lidPxH);
                float yTop = yBase + (frame.LidRow - band.RyTop) * (lidH / lidPxH);
                float bx0 = (band.X0 - frame.BaseX0) * xScale - hw;
                float bx1 = (band.X1 + 1 - frame.BaseX0) * xScale - hw;
                float wRatio = (band.X1 - band.X0 + 1f) / baseSpan;
                // Narrower upper steps curve inward in depth too so the chest has a real domed barrel lid.
                float bhd = hd * (0.60f + 0.40f * wRatio);

                EmitChestZFace(bucket, sheet, frame, root, bx0, bx1, yBot, yTop, bhd, +1,
                    band.X0, band.X1, band.RyTop, band.RyBot, lockFront, light, cell, invW, invH, 0.81f);
                EmitChestZFace(bucket, sheet, frame, root, bx0, bx1, yBot, yTop, -bhd, -1,
                    band.X0, band.X1, band.RyTop, band.RyBot, lockBack, light, cell, invW, invH, 0.88f);
                EmitChestXFace(bucket, sheet, frame, root, bx0, yBot, yTop, -bhd, bhd, -1,
                    band.X0, Math.Min(15, band.X0 + Math.Min(8, (band.X1 - band.X0) / 2)), band.RyTop, band.RyBot, light, cell, invW, invH, 0.68f);
                EmitChestXFace(bucket, sheet, frame, root, bx1, yBot, yTop, -bhd, bhd, +1,
                    Math.Max(16, band.X1 - Math.Min(8, (band.X1 - band.X0) / 2)), band.X1, band.RyTop, band.RyBot, light, cell, invW, invH, 0.74f);

                // Underside of the lowest lid band (visible when lid opens).
                if (b == frame.LidBands.Length - 1)
                {
                    EmitSolidQuad(bucket,
                        root + new Vector3(bx0, yBot, bhd), root + new Vector3(bx1, yBot, bhd),
                        root + new Vector3(bx1, yBot, -bhd), root + new Vector3(bx0, yBot, -bhd),
                        frame.DarkUv, light, cell, 0.30f);
                }

                // Top cap for this step — skip the top 1-2 black pixel-art outline rows so the roof shows real wood/metal/gem color.
                int topSampleRow = Math.Min(frame.LidRow - 2, band.RyTop + 2);
                if (b == 0)
                {
                    EmitChestTopFace(bucket, sheet, frame, root, bx0, bx1, yTop, -bhd, bhd,
                        band.X0, band.X1, topSampleRow, light, cell, invW, invH, 1.0f);
                }
                else
                {
                    Band upper = frame.LidBands[b - 1];
                    float uRatio = (upper.X1 - upper.X0 + 1f) / baseSpan;
                    float uhd = hd * (0.60f + 0.40f * uRatio);
                    float ux0 = (upper.X0 - frame.BaseX0) * xScale - hw;
                    float ux1 = (upper.X1 + 1 - frame.BaseX0) * xScale - hw;

                    if (bhd > uhd + 0.001f)
                    {
                        EmitChestTopFace(bucket, sheet, frame, root, bx0, bx1, yTop, uhd, bhd,
                            band.X0, band.X1, topSampleRow, light, cell, invW, invH, 0.96f);
                        EmitChestTopFace(bucket, sheet, frame, root, bx0, bx1, yTop, -bhd, -uhd,
                            band.X0, band.X1, topSampleRow, light, cell, invW, invH, 0.96f);
                    }
                    if (ux0 > bx0 + 0.001f)
                        EmitChestTopFace(bucket, sheet, frame, root, bx0, ux0, yTop, -uhd, uhd,
                            band.X0, Math.Min(band.X1, upper.X0), topSampleRow, light, cell, invW, invH, 0.92f);
                    if (bx1 > ux1 + 0.001f)
                        EmitChestTopFace(bucket, sheet, frame, root, ux1, bx1, yTop, -uhd, uhd,
                            Math.Max(band.X0, upper.X1), band.X1, topSampleRow, light, cell, invW, invH, 0.92f);
                }
            }

            // Protruding 3D lock/clasp on the front face (moves with the lid).
            if (frame.HasLock)
            {
                float lockW = 0.28f;
                float lockH = 0.36f;
                float lockOut = 0.09f;
                float ly0 = yBase - lockH * 0.62f;
                float ly1 = yBase + lockH * 0.38f;
                float lhw = lockW * 0.5f;
                int lx0 = 14, lx1 = 17;
                if (lockFront)
                    EmitChestLock(bucket, frame, root, -lhw, lhw, ly0, ly1, hd, hd + lockOut, +1,
                        lx0, lx1, frame.LockY0, frame.LockY1, light, cell, invW, invH);
                if (lockBack)
                    EmitChestLock(bucket, frame, root, -lhw, lhw, ly0, ly1, -hd - lockOut, -hd, -1,
                        lx0, lx1, frame.LockY0, frame.LockY1, light, cell, invW, invH);
            }

            return true;
        }

        // A furnace or forge cut out of its own sprite, 24x16 pixels of an eighth of a tile: the
        // mouth is sunk, the fire glows, and the bricks carry on round the sides.
        // mouth: its columns and rows, last ones included. front 0 has a mouth on both sides.
        public bool EmitForge(Renderer3D.ChunkMesh.BucketData bucket, Texture2D tex, int fx, int fy,
            Vector3 root, Vector3 light, uint cell, int front, Rectangle mouth)
        {
            SheetData sheet = GetSheet(tex);
            if (sheet == null)
                return false;
            const int W = 24, H = 16, D = 12;
            const float Px = 1f / 8f, Half = D * Px / 2f, Sunk = 0.5f;
            Color At(int c, int r) => c is < 0 or >= W || r is < 0 or >= H ? Color.Transparent
                : sheet.At(fx + c / 8 * 18 + c % 8 * 2, fy + r / 8 * 18 + r % 8 * 2);
            bool Full(int c, int r) => At(c, r).A > 128;
            bool Mouth(int c, int r) => mouth.Contains(c, r) && Full(c, r);
            // The brick shown d pixels in from an outline, where there is no mouth or fire to repeat.
            Color Brick(int c, int r, Color edge) => Full(c, r) && !Mouth(c, r) && !Hot(At(c, r)) ? At(c, r) : edge;
            static bool Hot(Color c) => c.R > 190 && c.G > 70 && c.G > c.B * 2;
            float X(int c) => (c - W / 2) * Px;
            float Y(int r) => (H - r) * Px;
            void Quad(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Color color, float shade, bool glow = false)
            {
                Vector3 material = color.ToVector3() * shade;
                Color lit = glow ? color : new Color(material * light), scale = glow ? Color.Transparent : new Color(material);
                foreach (Vector3 p in (ReadOnlySpan<Vector3>)[p0, p1, p2, p0, p2, p3])
                    bucket.Faces.Add(new(root + p, lit, Vector2.Zero));
                bucket.AddQuadMeta(scale, scale, scale, scale, cell);
            }

            for (int r = 0; r < H; r++)
            {
                float top = Y(r), low = Y(r + 1);
                for (int side = -1; side <= 1; side += 2)
                {
                    bool open = front == 0 || front == side;
                    (Color Color, bool Deep) Seen(int c) => !Mouth(c, r) ? (At(c, r), false)
                        : open ? (At(c, r), true) : (Brick(c, 11 + r % 4, At(c, 12)), false);
                    for (int c = 0, end; c < W; c = end)
                    {
                        end = c + 1;
                        if (!Full(c, r))
                            continue;
                        var seen = Seen(c);
                        while (end < W && Full(end, r) && Seen(end) == seen)
                            end++;
                        float z = side * (seen.Deep ? Half - Sunk : Half), x0 = X(c), x1 = X(end);
                        bool glow = Hot(seen.Color);
                        if (side < 0) Quad(new(x0, low, z), new(x1, low, z), new(x1, top, z), new(x0, top, z), seen.Color, 0.88f, glow);
                        else Quad(new(x0, low, z), new(x0, top, z), new(x1, top, z), new(x1, low, z), seen.Color, 0.81f, glow);
                    }
                    if (!open)
                        continue;
                    // The brick around the mouth, from its lip to the back.
                    float lip = side * Half, back = side * (Half - Sunk), za = Math.Min(lip, back), zb = Math.Max(lip, back);
                    for (int c = 0; c < W; c++)
                    {
                        if (!Mouth(c, r))
                            continue;
                        if (Full(c - 1, r) && !Mouth(c - 1, r)) East(c, za, zb, At(c - 1, r), 0.5f);
                        if (Full(c + 1, r) && !Mouth(c + 1, r)) West(c + 1, za, zb, At(c + 1, r), 0.46f);
                        if (Full(c, r - 1) && !Mouth(c, r - 1)) Under(c, r, za, zb, At(c, r - 1));
                        if (Full(c, r + 1) && !Mouth(c, r + 1)) Over(c, r + 1, za, zb, At(c, r + 1), 0.8f);
                    }
                }
                void West(int c, float za, float zb, Color color, float shade)
                    => Quad(new(X(c), low, za), new(X(c), top, za), new(X(c), top, zb), new(X(c), low, zb), color, shade);
                void East(int c, float za, float zb, Color color, float shade)
                    => Quad(new(X(c), low, za), new(X(c), low, zb), new(X(c), top, zb), new(X(c), top, za), color, shade);

                // Outlines: sides, tops and overhangs.
                for (int c = 0; c < W; c++)
                {
                    if (!Full(c, r))
                        continue;
                    if (!Full(c - 1, r)) Wrap(d => Brick(c + d, r, At(c, r)), (za, zb, color) => West(c, za, zb, color, 0.68f));
                    if (!Full(c + 1, r)) Wrap(d => Brick(c - d, r, At(c, r)), (za, zb, color) => East(c + 1, za, zb, color, 0.74f));
                    if (!Full(c, r - 1)) Wrap(d => Brick(c, r + Math.Min(d, 3), At(c, r)), (za, zb, color) => Over(c, r, za, zb, color, 1f));
                    if (r < H - 1 && !Full(c, r + 1)) Under(c, r + 1, -Half, Half, At(c, r));
                }
            }
            return true;

            void Over(int c, int r, float za, float zb, Color color, float shade)
                => Quad(new(X(c), Y(r), za), new(X(c + 1), Y(r), za), new(X(c + 1), Y(r), zb), new(X(c), Y(r), zb), color, shade);
            void Under(int c, int r, float za, float zb, Color color)
                => Quad(new(X(c), Y(r), zb), new(X(c + 1), Y(r), zb), new(X(c + 1), Y(r), za), new(X(c), Y(r), za), color, 0.48f);
            // From one face to the other, in as few pieces as its colours allow.
            void Wrap(Func<int, Color> colorAt, Action<float, float, Color> emit)
            {
                for (int d = 0, end; d < D; d = end)
                {
                    Color color = colorAt(Math.Min(d, D - 1 - d));
                    for (end = d + 1; end < D && colorAt(Math.Min(end, D - 1 - end)) == color; end++) { }
                    emit(d * Px - Half, end * Px - Half, color);
                }
            }
        }

        private static void EmitSolidQuad(Renderer3D.ChunkMesh.BucketData bucket,
            Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Vector2 uv, Vector3 light, uint cell, float shade)
        {
            Color vc = new(light * shade);
            Color sc = new(shade, shade, shade);
            var faces = bucket.Faces;
            faces.Add(new(p0, vc, uv));
            faces.Add(new(p1, vc, uv));
            faces.Add(new(p2, vc, uv));
            faces.Add(new(p0, vc, uv));
            faces.Add(new(p2, vc, uv));
            faces.Add(new(p3, vc, uv));
            bucket.AddQuadMeta(sc, sc, sc, sc, cell);
        }

        // Emits a textured quad on a +/-Z chest face, splitting across Terraria's 2px sub-tile padding.
        private static void EmitChestZFace(Renderer3D.ChunkMesh.BucketData bucket, SheetData sheet, ChestFrame frame,
            Vector3 root, float wx0, float wx1, float wy0, float wy1, float wz, int normalZ,
            int rx0, int rx1, int ry0, int ry1, bool isFront, Vector3 light, uint cell,
            float invW, float invH, float shade)
        {
            Color vc = new(light * shade);
            Color sc = new(shade, shade, shade);
            var faces = bucket.Faces;

            // Split Y at ry=16 so we never sample the padding rows.
            int ySplits = (ry0 < 16 && ry1 >= 16) ? 2 : 1;
            float rH = ry1 - ry0 + 1f;
            float rW = rx1 - rx0 + 1f;

            for (int yi = 0; yi < ySplits; yi++)
            {
                int sy0 = yi == 0 ? ry0 : 16;
                int sy1 = (ySplits == 2 && yi == 0) ? 15 : ry1;
                // Sprite row 0 is at top (wy1), last row at bottom (wy0).
                float pyTop = wy1 - ((sy0 - ry0) / rH) * (wy1 - wy0);
                float pyBot = wy1 - ((sy1 + 1 - ry0) / rH) * (wy1 - wy0);
                int yPad = sy0 >= 16 ? 2 : 0;
                float vTop = (frame.Fy + yPad + sy0 + 0.1f) * invH;
                float vBot = (frame.Fy + yPad + sy1 + 0.9f) * invH;

                if (!isFront)
                {
                    // Mirror outer plank+strap columns so the back shows no keyhole.
                    int bx0 = Math.Clamp(rx0, frame.BaseX0, frame.BackSampleX1);
                    int bx1 = Math.Clamp(frame.BackSampleX1, bx0, 15);
                    int xPad = bx0 >= 16 ? 2 : 0;
                    float uA = (frame.Fx + xPad + bx0 + 0.1f) * invW;
                    float uB = (frame.Fx + xPad + bx1 + 0.9f) * invW;
                    float wMid = (wx0 + wx1) * 0.5f;
                    AddZQuad(faces, bucket, root, wx0, wMid, pyBot, pyTop, wz, normalZ, uA, uB, vBot, vTop, vc, sc, cell);
                    AddZQuad(faces, bucket, root, wMid, wx1, pyBot, pyTop, wz, normalZ, uB, uA, vBot, vTop, vc, sc, cell);
                }
                else
                {
                    int xSplits = (rx0 < 16 && rx1 >= 16) ? 2 : 1;
                    for (int xi = 0; xi < xSplits; xi++)
                    {
                        int sx0 = xi == 0 ? rx0 : 16;
                        int sx1 = (xSplits == 2 && xi == 0) ? 15 : rx1;
                        float px0 = wx0 + ((sx0 - rx0) / rW) * (wx1 - wx0);
                        float px1 = wx0 + ((sx1 + 1 - rx0) / rW) * (wx1 - wx0);
                        int xPad = sx0 >= 16 ? 2 : 0;
                        float uLeft = (frame.Fx + xPad + sx0 + 0.1f) * invW;
                        float uRight = (frame.Fx + xPad + sx1 + 0.9f) * invW;
                        if (normalZ < 0)
                        {
                            // From -Z looking toward +Z, +X is left.
                            float pxM0 = wx1 - ((sx1 + 1 - rx0) / rW) * (wx1 - wx0);
                            float pxM1 = wx1 - ((sx0 - rx0) / rW) * (wx1 - wx0);
                            AddZQuad(faces, bucket, root, pxM0, pxM1, pyBot, pyTop, wz, normalZ, uRight, uLeft, vBot, vTop, vc, sc, cell);
                        }
                        else
                        {
                            AddZQuad(faces, bucket, root, px0, px1, pyBot, pyTop, wz, normalZ, uLeft, uRight, vBot, vTop, vc, sc, cell);
                        }
                    }
                }
            }
        }

        private static void AddZQuad(List<VertexPositionColorTexture> faces, Renderer3D.ChunkMesh.BucketData bucket,
            Vector3 root, float x0, float x1, float y0, float y1, float z, int normalZ,
            float u0, float u1, float vBot, float vTop, Color vc, Color sc, uint cell)
        {
            if (normalZ > 0)
            {
                // +Z face: d, d+up, c+up, c (clockwise from +Z)
                faces.Add(new(root + new Vector3(x0, y0, z), vc, new(u0, vBot)));
                faces.Add(new(root + new Vector3(x0, y1, z), vc, new(u0, vTop)));
                faces.Add(new(root + new Vector3(x1, y1, z), vc, new(u1, vTop)));
                faces.Add(new(root + new Vector3(x0, y0, z), vc, new(u0, vBot)));
                faces.Add(new(root + new Vector3(x1, y1, z), vc, new(u1, vTop)));
                faces.Add(new(root + new Vector3(x1, y0, z), vc, new(u1, vBot)));
            }
            else
            {
                // -Z face: a, b, b+up, a+up (clockwise from -Z)
                faces.Add(new(root + new Vector3(x0, y0, z), vc, new(u0, vBot)));
                faces.Add(new(root + new Vector3(x1, y0, z), vc, new(u1, vBot)));
                faces.Add(new(root + new Vector3(x1, y1, z), vc, new(u1, vTop)));
                faces.Add(new(root + new Vector3(x0, y0, z), vc, new(u0, vBot)));
                faces.Add(new(root + new Vector3(x1, y1, z), vc, new(u1, vTop)));
                faces.Add(new(root + new Vector3(x0, y1, z), vc, new(u0, vTop)));
            }
            bucket.AddQuadMeta(sc, sc, sc, sc, cell);
        }

        private static void EmitChestXFace(Renderer3D.ChunkMesh.BucketData bucket, SheetData sheet, ChestFrame frame,
            Vector3 root, float wx, float wy0, float wy1, float wz0, float wz1, int normalX,
            int rx0, int rx1, int ry0, int ry1, Vector3 light, uint cell,
            float invW, float invH, float shade)
        {
            // The sprite's outline would be a thick black bar here.
            const int Outline = 2;
            if (rx1 - rx0 > Outline)
            {
                if (normalX < 0) rx0 += Outline;
                else rx1 -= Outline;
            }
            if (rx1 < rx0) return;
            Color vc = new(light * shade);
            Color sc = new(shade, shade, shade);
            var faces = bucket.Faces;

            int ySplits = (ry0 < 16 && ry1 >= 16) ? 2 : 1;
            float rH = ry1 - ry0 + 1f;
            int xPad = rx0 >= 16 ? 2 : 0;
            float u0 = (frame.Fx + xPad + rx0 + 0.1f) * invW;
            float u1 = (frame.Fx + xPad + rx1 + 0.9f) * invW;

            for (int yi = 0; yi < ySplits; yi++)
            {
                int sy0 = yi == 0 ? ry0 : 16;
                int sy1 = (ySplits == 2 && yi == 0) ? 15 : ry1;
                float pyTop = wy1 - ((sy0 - ry0) / rH) * (wy1 - wy0);
                float pyBot = wy1 - ((sy1 + 1 - ry0) / rH) * (wy1 - wy0);
                int yPad = sy0 >= 16 ? 2 : 0;
                float vTop = (frame.Fy + yPad + sy0 + 0.1f) * invH;
                float vBot = (frame.Fy + yPad + sy1 + 0.9f) * invH;

                if (normalX < 0)
                {
                    // -X face: a, a+up, d+up, d
                    faces.Add(new(root + new Vector3(wx, pyBot, wz0), vc, new(u0, vBot)));
                    faces.Add(new(root + new Vector3(wx, pyTop, wz0), vc, new(u0, vTop)));
                    faces.Add(new(root + new Vector3(wx, pyTop, wz1), vc, new(u1, vTop)));
                    faces.Add(new(root + new Vector3(wx, pyBot, wz0), vc, new(u0, vBot)));
                    faces.Add(new(root + new Vector3(wx, pyTop, wz1), vc, new(u1, vTop)));
                    faces.Add(new(root + new Vector3(wx, pyBot, wz1), vc, new(u1, vBot)));
                }
                else
                {
                    // +X face: b, c, c+up, b+up
                    faces.Add(new(root + new Vector3(wx, pyBot, wz0), vc, new(u1, vBot)));
                    faces.Add(new(root + new Vector3(wx, pyBot, wz1), vc, new(u0, vBot)));
                    faces.Add(new(root + new Vector3(wx, pyTop, wz1), vc, new(u0, vTop)));
                    faces.Add(new(root + new Vector3(wx, pyBot, wz0), vc, new(u1, vBot)));
                    faces.Add(new(root + new Vector3(wx, pyTop, wz1), vc, new(u0, vTop)));
                    faces.Add(new(root + new Vector3(wx, pyTop, wz0), vc, new(u1, vTop)));
                }
                bucket.AddQuadMeta(sc, sc, sc, sc, cell);
            }
        }

        private static void EmitChestTopFace(Renderer3D.ChunkMesh.BucketData bucket, SheetData sheet, ChestFrame frame,
            Vector3 root, float wx0, float wx1, float wy, float wz0, float wz1,
            int rx0, int rx1, int ry, Vector3 light, uint cell, float invW, float invH, float shade)
        {
            if (rx1 < rx0 || wx1 <= wx0 || wz1 <= wz0) return;
            // Pick the first row below the dark outline at the middle of this band.
            int sampleRy = ry;
            int midRx = (rx0 + rx1) / 2;
            for (int tryR = ry; tryR <= Math.Min(frame.LidRow - 1, ry + 4); tryR++)
            {
                var (tsx, tsy) = FramePx(frame.Fx, frame.Fy, midRx, tryR);
                Color tc = sheet.At(tsx, tsy);
                if (tc.A > 128 && tc.R + tc.G + tc.B > 120) { sampleRy = tryR; break; }
            }
            Color vc = new(light * shade);
            Color sc = new(shade, shade, shade);
            var faces = bucket.Faces;
            int yPad = sampleRy >= 16 ? 2 : 0;
            float v0 = (frame.Fy + yPad + sampleRy + 0.1f) * invH;
            float v1 = (frame.Fy + yPad + sampleRy + 0.9f) * invH;

            int xSplits = (rx0 < 16 && rx1 >= 16) ? 2 : 1;
            float rW = rx1 - rx0 + 1f;
            for (int xi = 0; xi < xSplits; xi++)
            {
                int sx0 = xi == 0 ? rx0 : 16;
                int sx1 = (xSplits == 2 && xi == 0) ? 15 : rx1;
                float px0 = wx0 + ((sx0 - rx0) / rW) * (wx1 - wx0);
                float px1 = wx0 + ((sx1 + 1 - rx0) / rW) * (wx1 - wx0);
                int xPad = sx0 >= 16 ? 2 : 0;
                float u0 = (frame.Fx + xPad + sx0 + 0.1f) * invW;
                float u1 = (frame.Fx + xPad + sx1 + 0.9f) * invW;
                // +Y face: a+up, b+up, c+up, d+up
                faces.Add(new(root + new Vector3(px0, wy, wz0), vc, new(u0, v0)));
                faces.Add(new(root + new Vector3(px1, wy, wz0), vc, new(u1, v0)));
                faces.Add(new(root + new Vector3(px1, wy, wz1), vc, new(u1, v1)));
                faces.Add(new(root + new Vector3(px0, wy, wz0), vc, new(u0, v0)));
                faces.Add(new(root + new Vector3(px1, wy, wz1), vc, new(u1, v1)));
                faces.Add(new(root + new Vector3(px0, wy, wz1), vc, new(u0, v1)));
                bucket.AddQuadMeta(sc, sc, sc, sc, cell);
            }
        }

        private static void EmitChestLock(Renderer3D.ChunkMesh.BucketData bucket, ChestFrame frame,
            Vector3 root, float x0, float x1, float y0, float y1, float z0, float z1, int normalZ,
            int rx0, int rx1, int ry0, int ry1, Vector3 light, uint cell, float invW, float invH)
        {
            // Sample the sprite's central lock pixels directly (clamped inside left sub-tile for sides).
            int yPad0 = ry0 >= 16 ? 2 : 0;
            int yPad1 = ry1 >= 16 ? 2 : 0;
            float vTop = (frame.Fy + yPad0 + ry0 + 0.1f) * invH;
            float vBot = (frame.Fy + yPad1 + Math.Min(15, ry1) + 0.9f) * invH;
            if (ry0 < 16 && ry1 >= 16)
                vBot = (frame.Fy + 15 + 0.9f) * invH;
            Vector2 sideUv = new((frame.Fx + 15 + 0.5f) * invW, (vTop + vBot) * 0.5f);

            // Outer face (front of clasp) with exact lock pixel art split across rx=16 and ry=16.
            float outZ = normalZ > 0 ? z1 : z0;
            EmitChestZFace(bucket, null, frame, root, x0, x1, y0, y1, outZ, normalZ,
                rx0, rx1, ry0, ry1, true, light, cell, invW, invH, 0.95f);

            // Top, bottom, and sides of the protruding clasp.
            EmitSolidQuad(bucket, root + new Vector3(x0, y1, z0), root + new Vector3(x1, y1, z0),
                root + new Vector3(x1, y1, z1), root + new Vector3(x0, y1, z1), sideUv, light, cell, 1.0f);
            EmitSolidQuad(bucket, root + new Vector3(x0, y0, z1), root + new Vector3(x1, y0, z1),
                root + new Vector3(x1, y0, z0), root + new Vector3(x0, y0, z0), sideUv, light, cell, 0.50f);
            EmitSolidQuad(bucket, root + new Vector3(x0, y0, z0), root + new Vector3(x0, y1, z0),
                root + new Vector3(x0, y1, z1), root + new Vector3(x0, y0, z1), sideUv, light, cell, 0.70f);
            EmitSolidQuad(bucket, root + new Vector3(x1, y0, z0), root + new Vector3(x1, y0, z1),
                root + new Vector3(x1, y1, z1), root + new Vector3(x1, y1, z0), sideUv, light, cell, 0.74f);
        }

        // ---- Doors (ClosedDoor / OpenDoor rendered from Tiles_11 face-on art) ----

        // Logical coordinates inside a 2x3 tile OpenDoor frame (32x48 px, 2px padding at rx=16, ry=16, ry=32).
        private static (int Sx, int Sy) DoorPx(int fx, int fy, int rx, int ry)
            => (fx + (rx >= 16 ? 2 : 0) + rx, fy + (ry / 16) * 2 + ry);

        private static DoorFrame AnalyzeDoor(SheetData sheet, int fx, int fy)
        {
            if (fx < 0 || fy < 0 || fx + 34 > sheet.Width || fy + 52 > sheet.Height)
                return null;

            int minX = 32, maxX = -1, minY = 48, maxY = -1;
            int darkestSum = int.MaxValue;
            int darkSx = fx, darkSy = fy;

            for (int ry = 0; ry < 48; ry++)
            {
                for (int rx = 0; rx < 32; rx++)
                {
                    var (sx, sy) = DoorPx(fx, fy, rx, ry);
                    Color c = sheet.At(sx, sy);
                    if (c.A > 128)
                    {
                        if (rx < minX) minX = rx;
                        if (rx > maxX) maxX = rx;
                        if (ry < minY) minY = ry;
                        if (ry > maxY) maxY = ry;
                        int sum = c.R + c.G + c.B;
                        if (sum < darkestSum)
                        {
                            darkestSum = sum;
                            darkSx = sx;
                            darkSy = sy;
                        }
                    }
                }
            }

            if (maxX <= minX || maxY <= minY)
                return null;

            // In Tiles_11 facing-right columns (0..1), the hinge is on the left edge (minX) and the latch/knob on the right (maxX).
            // Sample edge color from an interior border pixel (skip 1px dark outline when possible).
            int edgeRx = Math.Min(maxX, minX + 1);
            int edgeSx = fx + (edgeRx >= 16 ? 2 : 0) + edgeRx;
            int edgeSy = fy + (20 / 16) * 2 + 20;
            int bestEdgeSum = -1;
            for (int ry = minY + 4; ry <= maxY - 4; ry += 2)
            {
                var (sx, sy) = DoorPx(fx, fy, edgeRx, ry);
                Color c = sheet.At(sx, sy);
                if (c.A > 128)
                {
                    int sum = c.R + c.G + c.B;
                    if (sum > bestEdgeSum && sum < 660) { bestEdgeSum = sum; edgeSx = sx; edgeSy = sy; }
                }
            }

            // Sample brightest pixel near the latch middle height for the 3D knob.
            int knobX0 = Math.Max(minX, maxX - 6);
            int knobX1 = maxX;
            int knobSx = edgeSx, knobSy = edgeSy;
            int bestKnobSum = -1;
            for (int ry = Math.Max(minY + 14, 18); ry <= Math.Min(maxY - 14, 30); ry++)
                for (int rx = knobX0; rx <= knobX1; rx++)
                {
                    var (sx, sy) = DoorPx(fx, fy, rx, ry);
                    Color c = sheet.At(sx, sy);
                    if (c.A > 128)
                    {
                        int sum = c.R + c.G + c.B;
                        if (sum > bestKnobSum) { bestKnobSum = sum; knobSx = sx; knobSy = sy; }
                    }
                }

            // Sample a trim/frame pixel from the vertical hinge stile away from top ornaments (like pumpkin stems).
            int trimSx = edgeSx, trimSy = edgeSy;
            int bestTrimSum = -1;
            int stileX0 = minX;
            int stileX1 = Math.Min(maxX, minX + 3);
            for (int ry = Math.Max(minY + 10, 12); ry <= Math.Min(maxY - 10, 36); ry += 2)
                for (int rx = stileX0; rx <= stileX1; rx++)
                {
                    var (sx, sy) = DoorPx(fx, fy, rx, ry);
                    Color c = sheet.At(sx, sy);
                    if (c.A > 128)
                    {
                        int sum = c.R + c.G + c.B;
                        if (sum > bestTrimSum && sum < 600) { bestTrimSum = sum; trimSx = sx; trimSy = sy; }
                    }
                }

            // Measure opaque spans along the outer edges so rounded doors (like Pumpkin) get no floating outline.
            int topX0 = 32, topX1 = -1, botX0 = 32, botX1 = -1;
            int leftY0 = 48, leftY1 = -1, rightY0 = 48, rightY1 = -1;
            for (int rx = minX; rx <= maxX; rx++)
            {
                var (tsx, tsy) = DoorPx(fx, fy, rx, minY);
                if (sheet.Solid(tsx, tsy)) { if (rx < topX0) topX0 = rx; if (rx > topX1) topX1 = rx; }
                var (bsx, bsy) = DoorPx(fx, fy, rx, maxY);
                if (sheet.Solid(bsx, bsy)) { if (rx < botX0) botX0 = rx; if (rx > botX1) botX1 = rx; }
            }
            for (int ry = minY; ry <= maxY; ry++)
            {
                var (lsx, lsy) = DoorPx(fx, fy, minX, ry);
                if (sheet.Solid(lsx, lsy)) { if (ry < leftY0) leftY0 = ry; if (ry > leftY1) leftY1 = ry; }
                var (rsx, rsy) = DoorPx(fx, fy, maxX, ry);
                if (sheet.Solid(rsx, rsy)) { if (ry < rightY0) rightY0 = ry; if (ry > rightY1) rightY1 = ry; }
            }
            if (topX1 < topX0) (topX0, topX1) = (minX, maxX);
            if (botX1 < botX0) (botX0, botX1) = (minX, maxX);
            if (leftY1 < leftY0) (leftY0, leftY1) = (minY, maxY);
            if (rightY1 < rightY0) (rightY0, rightY1) = (minY, maxY);

            float invW = 1f / sheet.Width, invH = 1f / sheet.Height;
            return new DoorFrame
            {
                Fx = fx,
                Fy = fy,
                MinX = minX,
                MaxX = maxX,
                MinY = minY,
                MaxY = maxY,
                TopX0 = topX0, TopX1 = topX1,
                BotX0 = botX0, BotX1 = botX1,
                HingeY0 = leftY0,
                HingeY1 = leftY1,
                LatchY0 = rightY0,
                LatchY1 = rightY1,
                EdgeUv = new Vector2((edgeSx + 0.5f) * invW, (edgeSy + 0.5f) * invH),
                DarkUv = new Vector2((darkSx + 0.5f) * invW, (darkSy + 0.5f) * invH),
                KnobUv = new Vector2((knobSx + 0.5f) * invW, (knobSy + 0.5f) * invH),
                TrimUv = new Vector2((trimSx + 0.5f) * invW, (trimSy + 0.5f) * invH)
            };
        }

        // Emits a closed or open door using Tiles_11 face-on sprite art on both faces.
        // Emitted to Layer.Prop so doors with transparent windows/bars cut out cleanly.
        public bool EmitDoor(Renderer3D.ChunkMesh.BucketData bucket, Texture2D openDoorTex,
            Vector3 root, bool open, int frameX, int style, Vector3 light,
            uint centerCell, uint leftCell, uint rightCell, float widthZ)
        {
            SheetData sheet = GetSheet(openDoorTex);
            if (sheet == null)
                return false;

            // Vanilla wraps styles >= 36 into columns +72 px on Tiles_11.
            int colGroup = style / 36;
            int rowStyle = style % 36;
            int fx = colGroup * 72;
            int fy = rowStyle * 54;
            int key = (fx << 16) | fy;
            if (!sheet.Doors.TryGetValue(key, out DoorFrame frame))
            {
                frame = AnalyzeDoor(sheet, fx, fy);
                sheet.Doors[key] = frame;
            }
            if (frame == null)
                return false;

            float invW = 1f / sheet.Width;
            float invH = 1f / sheet.Height;

            float jamb = widthZ > 1.5f ? 0.22f : 0.12f;
            float span = widthZ <= 1.5f ? (open ? 0.85f : 0.8f) : (open ? widthZ - 0.6f : widthZ - 0.4f);
            float thickness = open ? 0.22f : 0.24f;
            float swing = frameX >= 36 ? -1f : 1f;
            float doorH = 2.78f;

            // Transform local door coords (along hinge->latch, y up, normal perpendicular to face) to world.
            Vector3 ToWorld(float along, float y, float normal) => open
                ? root + new Vector3(swing * along, y, jamb + normal)
                : root + new Vector3(normal, y, jamb + along);

            void SolidBox(float alongC, float y0, float normalC, float wAlong, float h, float wNormal,
                Vector2 uv, float baseShade, uint cell)
            {
                float a0 = alongC - wAlong * 0.5f, a1 = alongC + wAlong * 0.5f;
                float n0 = normalC - wNormal * 0.5f, n1 = normalC + wNormal * 0.5f;
                float y1 = y0 + h;
                Vector3 p000 = ToWorld(a0, y0, n0), p100 = ToWorld(a1, y0, n0);
                Vector3 p010 = ToWorld(a0, y1, n0), p110 = ToWorld(a1, y1, n0);
                Vector3 p001 = ToWorld(a0, y0, n1), p101 = ToWorld(a1, y0, n1);
                Vector3 p011 = ToWorld(a0, y1, n1), p111 = ToWorld(a1, y1, n1);
                EmitSolidQuad(bucket, p010, p110, p111, p011, uv, light, cell, baseShade * 1.0f);
                EmitSolidQuad(bucket, p001, p101, p100, p000, uv, light, cell, baseShade * 0.50f);
                EmitSolidQuad(bucket, p000, p100, p110, p010, uv, light, cell, baseShade * 0.72f);
                EmitSolidQuad(bucket, p001, p011, p111, p101, uv, light, cell, baseShade * 0.84f);
                EmitSolidQuad(bucket, p000, p010, p011, p001, uv, light, cell, baseShade * 0.68f);
                EmitSolidQuad(bucket, p100, p101, p111, p110, uv, light, cell, baseShade * 0.76f);
            }

            void RawBox(float x, float y0, float dz, float w, float h, float d, Vector2 uv, float baseShade, uint cell)
            {
                float x0 = root.X + x - w * 0.5f, x1 = root.X + x + w * 0.5f;
                float z0 = root.Z + dz - d * 0.5f, z1 = root.Z + dz + d * 0.5f;
                float wy0 = root.Y + y0, wy1 = wy0 + h;
                Vector3 a = new(x0, wy0, z0), b = new(x1, wy0, z0), c = new(x1, wy0, z1), dd = new(x0, wy0, z1);
                Vector3 up = new(0f, h, 0f);
                EmitSolidQuad(bucket, a + up, b + up, c + up, dd + up, uv, light, cell, baseShade * 1.0f);
                EmitSolidQuad(bucket, dd, c, b, a, uv, light, cell, baseShade * 0.48f);
                EmitSolidQuad(bucket, a, b, b + up, a + up, uv, light, cell, baseShade * 0.88f);
                EmitSolidQuad(bucket, dd, dd + up, c + up, c, uv, light, cell, baseShade * 0.81f);
                EmitSolidQuad(bucket, a, a + up, dd + up, dd, uv, light, cell, baseShade * 0.68f);
                EmitSolidQuad(bucket, b, c, c + up, b + up, uv, light, cell, baseShade * 0.74f);
            }

            // Frame jamb posts and header lintel textured from the door's own darkened trim.
            RawBox(0f, 0f, jamb * 0.5f, 0.48f, doorH, jamb, frame.TrimUv, 0.64f, centerCell);
            RawBox(0f, 0f, widthZ - jamb * 0.5f, 0.48f, doorH, jamb, frame.TrimUv, 0.64f, centerCell);
            RawBox(0f, doorH, widthZ * 0.5f, 0.48f, 0.22f, widthZ, frame.TrimUv, 0.64f, centerCell);

            // Leaf front & back faces carrying the full Tiles_11 sprite art, split cleanly at 16px seams.
            float rW = frame.MaxX - frame.MinX + 1f;
            float rH = frame.MaxY - frame.MinY + 1f;
            float halfT = thickness * 0.5f;

            for (int side = -1; side <= 1; side += 2)
            {
                uint sideCell = side < 0 ? leftCell : rightCell;
                float shade = open
                    ? (side < 0 ? 0.88f : 0.81f)
                    : (side < 0 ? 0.70f : 0.76f);
                Color vc = new(light * shade);
                Color sc = new(shade, shade, shade);
                float normal = side * halfT;

                for (int sy0 = frame.MinY; sy0 <= frame.MaxY;)
                {
                    int rowEnd = (sy0 / 16) * 16 + 15;
                    int sy1 = Math.Min(frame.MaxY, rowEnd);
                    float yTop = doorH * (1f - (sy0 - frame.MinY) / rH);
                    float yBot = doorH * (1f - (sy1 + 1 - frame.MinY) / rH);
                    int yPad = (sy0 / 16) * 2;
                    float vTop = (frame.Fy + yPad + sy0 + 0.1f) * invH;
                    float vBot = (frame.Fy + yPad + sy1 + 0.9f) * invH;

                    for (int sx0 = frame.MinX; sx0 <= frame.MaxX;)
                    {
                        int colEnd = (sx0 / 16) * 16 + 15;
                        int sx1 = Math.Min(frame.MaxX, colEnd);
                        int xPad = sx0 >= 16 ? 2 : 0;
                        float uLeft = (frame.Fx + xPad + sx0 + 0.1f) * invW;
                        float uRight = (frame.Fx + xPad + sx1 + 0.9f) * invW;

                        // Keep hinge pixel edge pinned at along=0 and latch/knob edge at along=span.
                        float a0 = span * ((sx0 - frame.MinX) / rW);
                        float a1 = span * ((sx1 + 1 - frame.MinX) / rW);
                        float uA = uLeft, uB = uRight;

                        Vector3 p0 = ToWorld(a0, yBot, normal);
                        Vector3 p1 = ToWorld(a1, yBot, normal);
                        Vector3 p2 = ToWorld(a1, yTop, normal);
                        Vector3 p3 = ToWorld(a0, yTop, normal);
                        bucket.Faces.Add(new(p0, vc, new(uA, vBot)));
                        bucket.Faces.Add(new(p1, vc, new(uB, vBot)));
                        bucket.Faces.Add(new(p2, vc, new(uB, vTop)));
                        bucket.Faces.Add(new(p0, vc, new(uA, vBot)));
                        bucket.Faces.Add(new(p2, vc, new(uB, vTop)));
                        bucket.Faces.Add(new(p3, vc, new(uA, vTop)));
                        bucket.AddQuadMeta(sc, sc, sc, sc, sideCell);

                        sx0 = sx1 + 1;
                    }
                    sy0 = sy1 + 1;
                }

                // 3D metal hinges along hinge edge (along near 0).
                float hingeNormal = normal + side * 0.025f;
                for (int hi = 0; hi < 3; hi++)
                {
                    float hy = hi == 0 ? 0.38f : hi == 1 ? 1.28f : 2.18f;
                    SolidBox(0.10f, hy, hingeNormal, 0.16f, 0.18f, 0.05f, frame.DarkUv, 0.72f, sideCell);
                }

                // 3D knob near latch edge aligned with the sprite's painted knob.
                float knobAlong = MathF.Max(0.25f, span - 0.22f);
                SolidBox(knobAlong, 1.25f, normal + side * 0.04f, 0.12f, 0.12f, 0.08f, frame.DarkUv, 0.78f, sideCell);
                SolidBox(knobAlong, 1.22f, normal + side * 0.11f, 0.16f, 0.16f, 0.09f, frame.KnobUv, 1.0f, sideCell);
            }

            // Narrow leaf edges only along the opaque pixel spans so shaped doors have no floating box outline.
            float hY0 = doorH * (1f - (frame.HingeY1 + 1 - frame.MinY) / rH);
            float hY1 = doorH * (1f - (frame.HingeY0 - frame.MinY) / rH);
            float lY0 = doorH * (1f - (frame.LatchY1 + 1 - frame.MinY) / rH);
            float lY1 = doorH * (1f - (frame.LatchY0 - frame.MinY) / rH);
            float tA0 = span * ((frame.TopX0 - frame.MinX) / rW);
            float tA1 = span * ((frame.TopX1 + 1 - frame.MinX) / rW);
            float bA0 = span * ((frame.BotX0 - frame.MinX) / rW);
            float bA1 = span * ((frame.BotX1 + 1 - frame.MinX) / rW);
            EmitSolidQuad(bucket, ToWorld(0f, hY0, -halfT), ToWorld(0f, hY1, -halfT),
                ToWorld(0f, hY1, halfT), ToWorld(0f, hY0, halfT), frame.EdgeUv, light, centerCell, 0.66f);
            EmitSolidQuad(bucket, ToWorld(span, lY0, -halfT), ToWorld(span, lY0, halfT),
                ToWorld(span, lY1, halfT), ToWorld(span, lY1, -halfT), frame.EdgeUv, light, centerCell, 0.72f);
            EmitSolidQuad(bucket, ToWorld(tA0, doorH, -halfT), ToWorld(tA1, doorH, -halfT),
                ToWorld(tA1, doorH, halfT), ToWorld(tA0, doorH, halfT), frame.EdgeUv, light, centerCell, 0.94f);
            EmitSolidQuad(bucket, ToWorld(bA0, 0f, halfT), ToWorld(bA1, 0f, halfT),
                ToWorld(bA1, 0f, -halfT), ToWorld(bA0, 0f, -halfT), frame.EdgeUv, light, centerCell, 0.48f);

            return true;
        }

        // Tall gates (1x5 tiles, Tiles_388 closed / Tiles_389 open).
        public bool EmitTallGate(Renderer3D.ChunkMesh.BucketData bucket, Texture2D gateTex,
            Vector3 root, bool open, Vector3 light, uint centerCell, float widthZ)
        {
            SheetData sheet = GetSheet(gateTex);
            if (sheet == null || sheet.Width < 16 || sheet.Height < 88)
                return false;

            float invW = 1f / sheet.Width;
            float invH = 1f / sheet.Height;
            float jamb = widthZ > 1.5f ? 0.22f : 0.12f;
            float span = widthZ - jamb * 2f;
            float gateH = 5.0f;
            float halfT = 0.10f;
            Vector2 trimUv = new(3.5f * invW, 6.5f * invH);

            // Side rails spanning the 5-tile doorway height.
            for (int end = 0; end < 2; end++)
            {
                float z0 = end == 0 ? 0f : widthZ - jamb;
                float z1 = z0 + jamb;
                EmitSolidQuad(bucket, root + new Vector3(-0.20f, 0f, z0), root + new Vector3(0.20f, 0f, z0),
                    root + new Vector3(0.20f, gateH, z0), root + new Vector3(-0.20f, gateH, z0), trimUv, light, centerCell, 0.72f);
                EmitSolidQuad(bucket, root + new Vector3(-0.20f, 0f, z1), root + new Vector3(-0.20f, gateH, z1),
                    root + new Vector3(0.20f, gateH, z1), root + new Vector3(0.20f, 0f, z1), trimUv, light, centerCell, 0.72f);
                EmitSolidQuad(bucket, root + new Vector3(-0.20f, 0f, z0), root + new Vector3(-0.20f, 0f, z1),
                    root + new Vector3(-0.20f, gateH, z1), root + new Vector3(-0.20f, gateH, z0), trimUv, light, centerCell, 0.64f);
                EmitSolidQuad(bucket, root + new Vector3(0.20f, 0f, z0), root + new Vector3(0.20f, gateH, z0),
                    root + new Vector3(0.20f, gateH, z1), root + new Vector3(0.20f, 0f, z1), trimUv, light, centerCell, 0.68f);
            }

            // Open tall gate retracts to the top tile; closed spans the full doorway.
            float yLow = open ? gateH - 1.1f : 0f;
            float yHigh = gateH;
            int rows = open ? 1 : 5;
            float rowH = (yHigh - yLow) / rows;
            float u0 = 2.1f * invW, u1 = 13.9f * invW;
            if (open) { u0 = 0.1f * invW; u1 = 15.9f * invW; }

            for (int r = 0; r < rows; r++)
            {
                int sy0 = r * 18;
                int sy1 = sy0 + 15;
                if (sy1 >= sheet.Height) break;
                float ryTop = yHigh - r * rowH;
                float ryBot = ryTop - rowH;
                float vTop = (sy0 + 0.1f) * invH;
                float vBot = (sy1 + 0.9f) * invH;

                for (int side = -1; side <= 1; side += 2)
                {
                    float nx = side * halfT;
                    float shade = side < 0 ? 0.70f : 0.78f;
                    Color vc = new(light * shade);
                    Color sc = new(shade, shade, shade);
                    bucket.Faces.Add(new(root + new Vector3(nx, ryBot, jamb), vc, new(u0, vBot)));
                    bucket.Faces.Add(new(root + new Vector3(nx, ryBot, jamb + span), vc, new(u1, vBot)));
                    bucket.Faces.Add(new(root + new Vector3(nx, ryTop, jamb + span), vc, new(u1, vTop)));
                    bucket.Faces.Add(new(root + new Vector3(nx, ryBot, jamb), vc, new(u0, vBot)));
                    bucket.Faces.Add(new(root + new Vector3(nx, ryTop, jamb + span), vc, new(u1, vTop)));
                    bucket.Faces.Add(new(root + new Vector3(nx, ryTop, jamb), vc, new(u0, vTop)));
                    bucket.AddQuadMeta(sc, sc, sc, sc, centerCell);
                }
            }

            return true;
        }
    }
}
