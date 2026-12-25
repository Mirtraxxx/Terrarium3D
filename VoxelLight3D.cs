using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Terrarium3D;

// Fast 3D voxel light propagation (Dial's bucketed multi-source BFS) over cached per-chunk
// 1-bit solidity maps. Stops 3D placed and held light at solid voxels in all three axes
// while keeping smooth, near-spherical falloff in open halls.
internal static class VoxelLight3D
{
    public const int ChunkWidth = 16;
    public const int ChunkHeight = 32;
    public const int SolidWordsPerColumn = 2; // supports World3D.Depth up to 128
    public const int SolidWordsPerChunk = ChunkWidth * ChunkHeight * SolidWordsPerColumn;

    // Immutable reference snapshot of cached chunk SolidBits covering [MinCx..MaxCx] x [MinBy..MaxBy].
    internal sealed class SolidWindow
    {
        public readonly int MinCx, MinBy, CountX, CountY, Depth;
        public readonly ulong[][] Chunks;

        public SolidWindow(int minCx, int minBy, int countX, int countY, int depth, ulong[][] chunks)
        {
            MinCx = minCx;
            MinBy = minBy;
            CountX = countX;
            CountY = countY;
            Depth = depth;
            Chunks = chunks;
        }

        public bool IsSolid(int tx, int ty, int z)
        {
            if ((uint)z >= (uint)Depth)
                return true;
            int cx = FloorDiv(tx, ChunkWidth) - MinCx;
            int by = FloorDiv(ty, ChunkHeight) - MinBy;
            if ((uint)cx >= (uint)CountX || (uint)by >= (uint)CountY)
                return true;
            ulong[] bits = Chunks[by * CountX + cx];
            if (bits == null)
                return true;
            int lx = tx - (cx + MinCx) * ChunkWidth;
            int ly = ty - (by + MinBy) * ChunkHeight;
            int word = (((ly << 4) | lx) << 1) | (z >> 6);
            return (bits[word] & (1UL << (z & 63))) != 0;
        }
    }

    // Immutable 3D distance field produced by a multi-source BFS.
    // Distance is stored in tenths of a tile (0..MaxD); ushort.MaxValue means unreached.
    internal sealed class LightField
    {
        public readonly int X0, Y0, Z0, SizeX, SizeY, SizeZ;
        public readonly ushort MaxD;
        public readonly ushort[] Dist;
        public readonly CaveLight3D.WarmParams Params;
        public readonly bool IsHeld;
        public readonly bool HasAnyLight;
        public readonly int MinLitX, MaxLitX, MinLitY, MaxLitY, MinLitZ, MaxLitZ;

        public LightField(int x0, int y0, int z0, int sx, int sy, int sz, ushort maxD, ushort[] dist,
            in CaveLight3D.WarmParams p, bool isHeld, bool hasAny,
            int minX, int maxX, int minY, int maxY, int minZ, int maxZ)
        {
            X0 = x0; Y0 = y0; Z0 = z0;
            SizeX = sx; SizeY = sy; SizeZ = sz;
            MaxD = maxD;
            Dist = dist;
            Params = p;
            IsHeld = isHeld;
            HasAnyLight = hasAny;
            MinLitX = minX; MaxLitX = maxX;
            MinLitY = minY; MaxLitY = maxY;
            MinLitZ = minZ; MaxLitZ = maxZ;
        }

        public bool Overlaps(Rectangle core)
            => HasAnyLight
                && core.Left - 1 <= MaxLitX && core.Right >= MinLitX
                && core.Top - 1 <= MaxLitY && core.Bottom >= MinLitY;

        public float SampleWeight(int tx, int ty, int z)
        {
            if (!HasAnyLight)
                return 0f;
            int lx = tx - X0, ly = ty - Y0, lz = z - Z0;
            if ((uint)lx >= (uint)SizeX || (uint)ly >= (uint)SizeY || (uint)lz >= (uint)SizeZ)
                return 0f;
            ushort d = Dist[(lx * SizeY + ly) * SizeZ + lz];
            if (d >= MaxD)
                return 0f;
            float u = 1f - d * (0.1f * Params.InvRadius);
            return Params.LegacyAdditive ? u * u : u * u * (1f + Params.CurveBoost * (1f - u));
        }

        // Samples the cell itself; if it is unlit (e.g. a solid closed door or ceiling-grazing eye),
        // optionally checks its 6 cardinal neighbors for adjacent open-air light.
        public float SampleWeightOrAdjacent(int tx, int ty, int z)
        {
            float w = SampleWeight(tx, ty, z);
            if (w > 0f || !HasAnyLight)
                return w;
            float best = SampleWeight(tx - 1, ty, z);
            best = MathF.Max(best, SampleWeight(tx + 1, ty, z));
            best = MathF.Max(best, SampleWeight(tx, ty - 1, z));
            best = MathF.Max(best, SampleWeight(tx, ty + 1, z));
            best = MathF.Max(best, SampleWeight(tx, ty, z - 1));
            return MathF.Max(best, SampleWeight(tx, ty, z + 1));
        }

        public Vector3 WarmRgb(float weight)
        {
            Vector3 tint = IsHeld ? Params.HeldTint : Params.PlacedTint;
            Vector3 warm = tint * weight;
            if (Params.LegacyAdditive)
                return warm;
            float warmLum = MathF.Max(warm.X, MathF.Max(warm.Y, warm.Z));
            return warm + Params.Ambient * MathF.Max(0f, 1f - warmLum);
        }

        public Color ApplyTo(Color shade, float weight)
        {
            if (weight <= 0f)
                return shade;
            Vector3 total = shade.ToVector3();
            Vector3 tint = IsHeld ? Params.HeldTint : Params.PlacedTint;
            if (Params.LegacyAdditive)
                total += tint * weight;
            else
            {
                Vector3 warm = tint * weight;
                float warmLum = MathF.Max(warm.X, MathF.Max(warm.Y, warm.Z));
                Vector3 lifted = warm + Params.Ambient * MathF.Max(0f, 1f - warmLum);
                total = Vector3.Max(total, lifted);
            }
            return new Color(total.X, total.Y, total.Z, shade.A * (1f / 255f));
        }
    }

    // Per-thread reusable scratch buffers so BFS runs allocate nothing beyond the compact output array.
    private sealed class Scratch
    {
        public byte[] Solid = Array.Empty<byte>();
        public ushort[] Dist = Array.Empty<ushort>();
        public int[] Head = new int[512];
        public int[] Next = Array.Empty<int>();
    }

    [ThreadStatic]
    private static Scratch _scratch;

    private static int FloorDiv(int value, int divisor)
    {
        int q = value / divisor;
        if (value % divisor != 0 && ((value < 0) != (divisor < 0)))
            q--;
        return q;
    }

    // Runs a multi-source 3D bucketed BFS over [x0..x1] x [y0..y1] x [z0..z1] (inclusive).
    // Uses cardinal (10), face-diagonal (14, gated by both cardinals open) and body-diagonal (17,
    // gated by all three cardinals open) steps so open halls get a smooth ~Euclidean sphere while
    // solid 1-tile and 2-tile walls block light completely with zero diagonal corner leak.
    // When copyOutput is false, returns a LightField backed by the thread-local Dist buffer
    // (safe for immediate consumption on the same worker thread, e.g. BuildVoxels).
    internal static LightField Propagate(SolidWindow solids, int x0, int y0, int z0, int x1, int y1, int z1,
        ReadOnlySpan<Vector3> sources, in CaveLight3D.WarmParams p, bool isHeld, bool copyOutput)
    {
        z0 = Math.Max(0, z0);
        z1 = Math.Min(solids.Depth - 1, z1);
        int sx = x1 - x0 + 1, sy = y1 - y0 + 1, sz = z1 - z0 + 1;
        ushort maxD = (ushort)Math.Clamp((int)MathF.Round(p.Radius * 10f), 10, 500);
        if (sx <= 0 || sy <= 0 || sz <= 0 || sources.Length == 0)
            return new LightField(x0, y0, z0, 0, 0, 0, maxD, Array.Empty<ushort>(), in p, isHeld, false, 0, -1, 0, -1, 0, -1);

        int total = sx * sy * sz;
        Scratch s = _scratch ??= new Scratch();
        if (s.Solid.Length < total) s.Solid = new byte[total + total / 4];
        if (s.Dist.Length < total) s.Dist = new ushort[total + total / 4];
        if (s.Next.Length < total) s.Next = new int[total + total / 4];
        if (s.Head.Length <= maxD) s.Head = new int[maxD + 16];

        byte[] solid = s.Solid;
        ushort[] dist = s.Dist;
        int[] head = s.Head;
        int[] next = s.Next;

        Array.Fill(dist, ushort.MaxValue, 0, total);
        Array.Fill(head, -1, 0, maxD + 1);

        // Unpack 1-bit chunk solidity into a flat local byte grid for fast neighbor checks.
        int strideY = sz;
        int strideX = sy * sz;
        for (int lx = 0; lx < sx; lx++)
        {
            int tx = x0 + lx;
            int cx = FloorDiv(tx, ChunkWidth) - solids.MinCx;
            int inChunkX = tx - (cx + solids.MinCx) * ChunkWidth;
            bool xOk = (uint)cx < (uint)solids.CountX;
            int baseX = lx * strideX;
            for (int ly = 0; ly < sy; ly++)
            {
                int ty = y0 + ly;
                int by = FloorDiv(ty, ChunkHeight) - solids.MinBy;
                ulong[] bits = xOk && (uint)by < (uint)solids.CountY ? solids.Chunks[by * solids.CountX + cx] : null;
                int idx = baseX + ly * strideY;
                if (bits == null)
                {
                    Array.Fill(solid, (byte)1, idx, sz);
                    continue;
                }
                int inChunkY = ty - (by + solids.MinBy) * ChunkHeight;
                int colWord = ((inChunkY << 4) | inChunkX) << 1;
                ulong lo = bits[colWord];
                ulong hi = bits[colWord + 1];
                for (int lz = 0; lz < sz; lz++)
                {
                    int z = z0 + lz;
                    ulong w = z < 64 ? lo : hi;
                    solid[idx + lz] = (byte)((w >> (z & 63)) & 1UL);
                }
            }
        }

        void Seed(int lx, int ly, int lz, ushort d)
        {
            if ((uint)lx >= (uint)sx || (uint)ly >= (uint)sy || (uint)lz >= (uint)sz)
                return;
            int idx = lx * strideX + ly * strideY + lz;
            if (solid[idx] != 0 || d >= dist[idx] || d >= maxD)
                return;
            dist[idx] = d;
            next[idx] = head[d];
            head[d] = idx;
        }

        bool seeded = false;
        for (int i = 0; i < sources.Length; i++)
        {
            Vector3 src = sources[i];
            int lx = (int)MathF.Floor(src.X) - x0;
            int ly = (int)MathF.Floor(-src.Y) - y0;
            int lz = (int)MathF.Floor(src.Z) - z0;
            if ((uint)lx >= (uint)sx || (uint)ly >= (uint)sy || (uint)lz >= (uint)sz)
                continue;
            int idx = lx * strideX + ly * strideY + lz;
            if (solid[idx] == 0)
            {
                Seed(lx, ly, lz, 0);
                seeded = true;
            }
            else
            {
                // Eye or torch slightly grazing a block: seed any open cardinal neighbor.
                Seed(lx, ly + 1, lz, 5);
                Seed(lx, ly - 1, lz, 5);
                Seed(lx - 1, ly, lz, 5);
                Seed(lx + 1, ly, lz, 5);
                Seed(lx, ly, lz - 1, 5);
                Seed(lx, ly, lz + 1, 5);
                seeded = true;
            }
        }

        if (!seeded)
            return new LightField(x0, y0, z0, 0, 0, 0, maxD, Array.Empty<ushort>(), in p, isHeld, false, 0, -1, 0, -1, 0, -1);

        int minLitX = int.MaxValue, maxLitX = int.MinValue;
        int minLitY = int.MaxValue, maxLitY = int.MinValue;
        int minLitZ = int.MaxValue, maxLitZ = int.MinValue;
        bool hasAny = false;

        int sxM1 = sx - 1, syM1 = sy - 1, szM1 = sz - 1;
        for (int d = 0; d < maxD; d++)
        {
            int cur = head[d];
            while (cur >= 0)
            {
                int nxt = next[cur];
                if (dist[cur] != d)
                {
                    cur = nxt;
                    continue;
                }
                int lx = cur / strideX;
                int rem = cur - lx * strideX;
                int ly = rem / strideY;
                int lz = rem - ly * strideY;

                hasAny = true;
                int wx = x0 + lx, wy = y0 + ly, wz = z0 + lz;
                if (wx < minLitX) minLitX = wx;
                if (wx > maxLitX) maxLitX = wx;
                if (wy < minLitY) minLitY = wy;
                if (wy > maxLitY) maxLitY = wy;
                if (wz < minLitZ) minLitZ = wz;
                if (wz > maxLitZ) maxLitZ = wz;

                int d10 = d + 10;
                if (d10 >= maxD)
                {
                    cur = nxt;
                    continue;
                }

                bool oxm = lx > 0 && solid[cur - strideX] == 0;
                bool oxp = lx < sxM1 && solid[cur + strideX] == 0;
                bool oym = ly > 0 && solid[cur - strideY] == 0;
                bool oyp = ly < syM1 && solid[cur + strideY] == 0;
                bool ozm = lz > 0 && solid[cur - 1] == 0;
                bool ozp = lz < szM1 && solid[cur + 1] == 0;

                // 6 cardinal neighbors (cost 10)
                if (oxm) Relax(cur - strideX, (ushort)d10);
                if (oxp) Relax(cur + strideX, (ushort)d10);
                if (oym) Relax(cur - strideY, (ushort)d10);
                if (oyp) Relax(cur + strideY, (ushort)d10);
                if (ozm) Relax(cur - 1, (ushort)d10);
                if (ozp) Relax(cur + 1, (ushort)d10);

                // 12 face-diagonals (cost 14), gated so both shared cardinals must be open air
                int d14 = d + 14;
                if (d14 < maxD)
                {
                    if (oxm)
                    {
                        int xm = cur - strideX;
                        if (oym && solid[xm - strideY] == 0) Relax(xm - strideY, (ushort)d14);
                        if (oyp && solid[xm + strideY] == 0) Relax(xm + strideY, (ushort)d14);
                        if (ozm && solid[xm - 1] == 0) Relax(xm - 1, (ushort)d14);
                        if (ozp && solid[xm + 1] == 0) Relax(xm + 1, (ushort)d14);
                    }
                    if (oxp)
                    {
                        int xp = cur + strideX;
                        if (oym && solid[xp - strideY] == 0) Relax(xp - strideY, (ushort)d14);
                        if (oyp && solid[xp + strideY] == 0) Relax(xp + strideY, (ushort)d14);
                        if (ozm && solid[xp - 1] == 0) Relax(xp - 1, (ushort)d14);
                        if (ozp && solid[xp + 1] == 0) Relax(xp + 1, (ushort)d14);
                    }
                    if (oym)
                    {
                        int ym = cur - strideY;
                        if (ozm && solid[ym - 1] == 0) Relax(ym - 1, (ushort)d14);
                        if (ozp && solid[ym + 1] == 0) Relax(ym + 1, (ushort)d14);
                    }
                    if (oyp)
                    {
                        int yp = cur + strideY;
                        if (ozm && solid[yp - 1] == 0) Relax(yp - 1, (ushort)d14);
                        if (ozp && solid[yp + 1] == 0) Relax(yp + 1, (ushort)d14);
                    }

                    // 8 body-diagonals (cost 17), gated so all three shared cardinals are open air
                    int d17 = d + 17;
                    if (d17 < maxD)
                    {
                        if (oxm)
                        {
                            int xm = cur - strideX;
                            if (oym)
                            {
                                int xym = xm - strideY;
                                if (ozm && solid[xym - 1] == 0) Relax(xym - 1, (ushort)d17);
                                if (ozp && solid[xym + 1] == 0) Relax(xym + 1, (ushort)d17);
                            }
                            if (oyp)
                            {
                                int xyp = xm + strideY;
                                if (ozm && solid[xyp - 1] == 0) Relax(xyp - 1, (ushort)d17);
                                if (ozp && solid[xyp + 1] == 0) Relax(xyp + 1, (ushort)d17);
                            }
                        }
                        if (oxp)
                        {
                            int xp = cur + strideX;
                            if (oym)
                            {
                                int xym = xp - strideY;
                                if (ozm && solid[xym - 1] == 0) Relax(xym - 1, (ushort)d17);
                                if (ozp && solid[xym + 1] == 0) Relax(xym + 1, (ushort)d17);
                            }
                            if (oyp)
                            {
                                int xyp = xp + strideY;
                                if (ozm && solid[xyp - 1] == 0) Relax(xyp - 1, (ushort)d17);
                                if (ozp && solid[xyp + 1] == 0) Relax(xyp + 1, (ushort)d17);
                            }
                        }
                    }
                }
                cur = nxt;
            }
        }

        if (!hasAny)
            return new LightField(x0, y0, z0, 0, 0, 0, maxD, Array.Empty<ushort>(), in p, isHeld, false, 0, -1, 0, -1, 0, -1);

        if (!copyOutput)
            return new LightField(x0, y0, z0, sx, sy, sz, maxD, dist, in p, isHeld, true,
                minLitX, maxLitX, minLitY, maxLitY, minLitZ, maxLitZ);

        // Trim copied output strictly to the reached bounding box so retained held/live fields are tiny.
        int csx = maxLitX - minLitX + 1, csy = maxLitY - minLitY + 1, csz = maxLitZ - minLitZ + 1;
        ushort[] compact = new ushort[csx * csy * csz];
        int dstStrideY = csz, dstStrideX = csy * csz;
        for (int x = 0; x < csx; x++)
        {
            int srcX = (minLitX - x0 + x) * strideX;
            int dstX = x * dstStrideX;
            for (int y = 0; y < csy; y++)
            {
                int srcOff = srcX + (minLitY - y0 + y) * strideY + (minLitZ - z0);
                Array.Copy(dist, srcOff, compact, dstX + y * dstStrideY, csz);
            }
        }
        return new LightField(minLitX, minLitY, minLitZ, csx, csy, csz, maxD, compact, in p, isHeld, true,
            minLitX, maxLitX, minLitY, maxLitY, minLitZ, maxLitZ);

        void Relax(int nIdx, ushort nd)
        {
            if (nd < dist[nIdx])
            {
                dist[nIdx] = nd;
                next[nIdx] = head[nd];
                head[nd] = nIdx;
            }
        }
    }

    // Packs a sample air cell coordinate relative to chunk.Core into one uint (19 bits).
    // Valid for lx in [-1..16], ly in [-1..32], z in [-1..128]; returns NoCell if out of range.
    public const uint NoCell = 0xFFFFFFFFu;

    public static uint PackCell(int lx, int ly, int z)
    {
        int ex = lx + 1, ey = ly + 1, ez = z + 1;
        if ((uint)ex > 31u || (uint)ey > 63u || (uint)ez > 255u)
            return NoCell;
        return (uint)(ex | (ey << 5) | (ez << 11));
    }

    public static void UnpackCell(uint packed, int coreLeft, int coreTop, out int tx, out int ty, out int z)
    {
        tx = coreLeft + (int)(packed & 31u) - 1;
        ty = coreTop + (int)((packed >> 5) & 63u) - 1;
        z = (int)((packed >> 11) & 255u) - 1;
    }

    // Applies a LightField over a packed vertex array using precomputed StaticColors, LightScales,
    // and per-triangle sample cells. Returns true if any vertex received non-zero light.
    internal static bool RecolorVertices(
        VertexPositionColorTexture[] srcVerts,
        Color[] staticColors,
        Color[] lightScales,
        uint[] triCells,
        int vertexCount,
        Rectangle core,
        LightField field,
        VertexPositionColorTexture[] dstVerts)
    {
        bool anyHit = false;
        int triCount = vertexCount / 3;
        bool active = field != null && field.Overlaps(core);
        bool legacy = active && field.Params.LegacyAdditive;
        for (int tri = 0; tri < triCount; tri++)
        {
            int v0 = tri * 3;
            uint packed = triCells[tri];
            float w = 0f;
            if (active && packed != NoCell)
            {
                UnpackCell(packed, core.Left, core.Top, out int tx, out int ty, out int z);
                w = field.SampleWeight(tx, ty, z);
            }
            if (w <= 0f)
            {
                dstVerts[v0] = new VertexPositionColorTexture(srcVerts[v0].Position, staticColors[v0], srcVerts[v0].TextureCoordinate);
                dstVerts[v0 + 1] = new VertexPositionColorTexture(srcVerts[v0 + 1].Position, staticColors[v0 + 1], srcVerts[v0 + 1].TextureCoordinate);
                dstVerts[v0 + 2] = new VertexPositionColorTexture(srcVerts[v0 + 2].Position, staticColors[v0 + 2], srcVerts[v0 + 2].TextureCoordinate);
                continue;
            }
            anyHit = true;
            Vector3 warmRgb = field.WarmRgb(w);
            for (int k = 0; k < 3; k++)
            {
                int vi = v0 + k;
                Color baseCol = staticColors[vi];
                Color scale = lightScales[vi];
                if (scale.R == 0 && scale.G == 0 && scale.B == 0)
                {
                    dstVerts[vi] = new VertexPositionColorTexture(srcVerts[vi].Position, baseCol, srcVerts[vi].TextureCoordinate);
                    continue;
                }
                Vector3 sv = scale.ToVector3();
                Vector3 bv = baseCol.ToVector3();
                Vector3 finalRgb = legacy ? bv + warmRgb * sv : Vector3.Max(bv, warmRgb * sv);
                dstVerts[vi] = new VertexPositionColorTexture(srcVerts[vi].Position,
                    new Color(finalRgb.X, finalRgb.Y, finalRgb.Z, baseCol.A * (1f / 255f)),
                    srcVerts[vi].TextureCoordinate);
            }
        }
        return anyHit;
    }
}
