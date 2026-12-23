using System;
using Microsoft.Xna.Framework;

namespace Terrarium3D;

public static class Raycast3D
{
    public readonly struct HitResult
    {
        public readonly int Tx;
        public readonly int Ty;
        public readonly int Z;
        public readonly int NormalX;
        public readonly int NormalY;
        public readonly int NormalZ;
        public readonly int PlaceTx;
        public readonly int PlaceTy;
        public readonly int PlaceZ;
        public readonly float Distance;

        public HitResult(int tx, int ty, int z, int normalX, int normalY, int normalZ, float distance)
        {
            Tx = tx;
            Ty = ty;
            Z = z;
            NormalX = normalX;
            NormalY = normalY;
            NormalZ = normalZ;
            PlaceTx = tx + normalX;
            PlaceTy = ty - normalY;
            PlaceZ = z + normalZ;
            Distance = distance;
        }
    }

    public static bool Cast(Vector3 origin, Vector3 dir, float maxDist, out HitResult hit)
    {
        hit = default;
        if (maxDist <= 0f || dir.LengthSquared() <= 1e-12f)
            return false;

        dir = Vector3.Normalize(dir);

        // 3D voxel (tx, ty, z) occupies [tx, tx+1] x [-(ty+1), -ty] x [z, z+1].
        // So ix = tx, iy = -ty - 1, iz = z, and ty = -iy - 1.
        int ix = (int)MathF.Floor(origin.X);
        int iy = (int)MathF.Floor(origin.Y);
        int iz = (int)MathF.Floor(origin.Z);

        int stepX = dir.X > 0f ? 1 : -1;
        int stepY = dir.Y > 0f ? 1 : -1;
        int stepZ = dir.Z > 0f ? 1 : -1;

        float tDeltaX = dir.X != 0f ? MathF.Abs(1f / dir.X) : float.PositiveInfinity;
        float tDeltaY = dir.Y != 0f ? MathF.Abs(1f / dir.Y) : float.PositiveInfinity;
        float tDeltaZ = dir.Z != 0f ? MathF.Abs(1f / dir.Z) : float.PositiveInfinity;

        float tMaxX = dir.X > 0f ? (ix + 1f - origin.X) * tDeltaX
                                 : dir.X < 0f ? (origin.X - ix) * tDeltaX : float.PositiveInfinity;
        float tMaxY = dir.Y > 0f ? (iy + 1f - origin.Y) * tDeltaY
                                 : dir.Y < 0f ? (origin.Y - iy) * tDeltaY : float.PositiveInfinity;
        float tMaxZ = dir.Z > 0f ? (iz + 1f - origin.Z) * tDeltaZ
                                 : dir.Z < 0f ? (origin.Z - iz) * tDeltaZ : float.PositiveInfinity;

        int normalX = 0;
        int normalY = 0;
        int normalZ = 0;
        float t = 0f;

        for (int iter = 0; iter < 10000; iter++)
        {
            int tx = ix;
            int ty = -iy - 1;
            int z = iz;

            if (World3D.TryGetTileType(tx, ty, z, out _))
            {
                hit = new HitResult(tx, ty, z, normalX, normalY, normalZ, t);
                return true;
            }

            if (tMaxX <= tMaxY && tMaxX <= tMaxZ)
            {
                if (float.IsPositiveInfinity(tMaxX) || tMaxX > maxDist)
                    return false;
                t = tMaxX;
                tMaxX += tDeltaX;
                ix += stepX;
                normalX = -stepX;
                normalY = 0;
                normalZ = 0;
            }
            else if (tMaxY <= tMaxZ)
            {
                if (float.IsPositiveInfinity(tMaxY) || tMaxY > maxDist)
                    return false;
                t = tMaxY;
                tMaxY += tDeltaY;
                iy += stepY;
                normalX = 0;
                normalY = -stepY;
                normalZ = 0;
            }
            else
            {
                if (float.IsPositiveInfinity(tMaxZ) || tMaxZ > maxDist)
                    return false;
                t = tMaxZ;
                tMaxZ += tDeltaZ;
                iz += stepZ;
                normalX = 0;
                normalY = 0;
                normalZ = -stepZ;
            }
        }

        return false;
    }
}
