using System;
using Terraria;
using Terraria.ID;

namespace Terrarium3D;

// Stateless masonry from the original slice. Defer to the terrain for anything
// outside the architecture, including all doors and objects at home.
internal static class Landmark3D
{
    internal const int Defer = -1;
    private const int Air = 0, Blue = TileID.Sunplate, White = TileID.Cloud, Gold = TileID.GoldBrick;

    internal static int Pavilion(SkyIsland3D.Island a, int x, int y, int dz)
    {
        int d = Math.Abs(dz);
        if (d == 0 || d > 8) return Defer;
        // The empty padding under a higher cloud can overlap the ridge.
        if (y >= a.Y0 + a.H)
        {
            var islands = SkyIsland3D.HorizonIslands;
            for (int i = 0; i < islands.Count; i++)
            {
                var below = islands[i];
                if (below.HouseX1 >= 0 && x >= below.HouseX0 - 2 && x <= below.HouseX1 + 2
                    && y >= below.HouseY0 - 6 && y <= below.HouseY1)
                {
                    a = below;
                    break;
                }
            }
        }
        if (a.HouseX1 < 0 || y > a.HouseY1 || y < a.HouseY0 - 6)
            return Defer;
        int edge = Math.Min(x - a.HouseX0, a.HouseX1 - x);
        if (edge < -2) return Defer;
        int u = Math.Abs(x - (a.HouseX0 + a.HouseX1) / 2);
        int h = a.HouseY1 - y, rise = a.HouseY0 + 1 - y;
        // Hipped eaves with a projecting sun gable on the long faces.
        int hip = Math.Min(8 - d, edge + 2);
        int gable = (dz < 0 ? 6 : 5) - u;
        int roof = Math.Max((hip + 1) / 2, gable);
        if (rise >= 0 && rise <= roof)
        {
            if (d == 8 && dz > 0 && rise < gable)
                return u + Math.Abs(rise - 2) <= 1 ? Gold : Blue;
            if (d == 8 && rise < gable)
                return (u + Math.Abs(rise - 3)) switch
                {
                    0 => White,
                    1 or 2 => Gold,
                    _ => Blue
                };
            if (rise == roof && hip <= 1)
                return White;
            if (rise == 0)
            {
                if (edge >= 0 && d < 6 && !Sunplate(x, y)) return Defer;
                if (d >= 7 || edge < 0) return Gold;
                if (u + d <= 3) return u + d == 3 ? Gold : White;
                if (u == 5 && d >= 3 || d == 4 && u >= 5) return White;
            }
            return Blue;
        }
        if (rise >= 0) return Defer;
        // Cloud columns, wide sills and stepped window heads.
        if (edge is >= -1 and <= 1 && d is 6 or 7)
            return h <= 2 || rise == -1 ? Gold : White;
        if (edge < 0 || d > 7) return Defer;
        if (d == 7)
        {
            if (h <= 1) return Blue;
            if (h == 2) return White;
            if ((dz < 0 ? u == 0 : u == 2) || u == 6 && edge >= 4) return rise == -1 ? Gold : White;
            if (u <= 1 && rise == -1) return Gold;
            if (rise == -1 && (edge == 2 || u == 2)) return Blue;
            return Defer;
        }
        if (d == 6)
        {
            if (dz > 0 && u <= 2 && h >= 3 && rise <= -2)
                return u == 2 || rise == -2 && u == 1 ? Blue : Air;
            if (u == 6 && edge >= 4) return Blue;
            if (h >= 3 && rise <= -2 && u >= 2 && edge >= 2)
                return rise == -2 && (u == 2 || edge == 2) ? Blue : Air;
            return h == 2 || u == 0 && rise < -1 ? Gold : Blue;
        }
        if (edge <= 1 && d == 2 && h >= 2 && Natural3D.At(x, y) is
            { HasTile: true, TileType: Blue or TileID.ClosedDoor or TileID.OpenDoor })
            return h == 2 || rise == -1 ? Gold : White;
        if (edge <= 1 && d is 3 or 4 && h >= 3 && rise <= -2)
            return Air;
        if (h <= 1 && Sunplate(x, y))
            return u + d <= 3 ? Gold : d == 4 || edge == 1 ? White : Blue;
        return Defer;
    }

    private static bool Sunplate(int x, int y) => Natural3D.At(x, y) is { HasTile: true, TileType: Blue };
}
