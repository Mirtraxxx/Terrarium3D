using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace Terrarium3D;

// What a tool aims at besides solid blocks: furniture, books, torches, rails, platforms and
// everything else the crosshair's ray passes through, each at the depth it is drawn at.
internal static class PropTarget3D
{
    private const float Step = 0.05f, PlatformThickness = 0.25f;

    // Vanilla's rule for which tool works on a tile. Trees have their own aiming.
    private static bool Works(Item tool, ushort type)
        => type < Main.tileHammer.Length && Main.tileHammer[type] ? tool.hammer > 0
            : type < Main.tileAxe.Length && Main.tileAxe[type] ? tool.axe > 0 && !World3D.IsTree(type)
            : tool.pick > 0;

    private static bool IsBlock(ushort type) => type < Main.tileSolid.Length && Main.tileSolid[type] && !Main.tileSolidTop[type];

    private static bool IsPlatform(ushort type) => TileID.Sets.Platforms[type] && Main.tileSolidTop[type];

    // The 2D map's own object in this column. Pots, grass and webs break by swinging at them.
    internal static bool IsHomeProp(int tx, int ty)
    {
        Tile tile = Main.tile[tx, ty];
        return tile.HasTile && !IsBlock(tile.TileType) && !IsPlatform(tile.TileType) && !Main.tileCut[tile.TileType];
    }

    // The block, platform or object a hit is on.
    internal static bool TryGetType(in Raycast3D.HitResult hit, out ushort type)
    {
        if (World3D.TryGetTileType(hit.Tx, hit.Ty, hit.Z, out type) || World3D.TryGetPlatformType(hit.Tx, hit.Ty, hit.Z, out type)
            || World3D.TryGetOverride(hit.Tx, hit.Ty, hit.Z, out type))
            return true;
        type = Main.tile[hit.Tx, hit.Ty].TileType;
        return Main.tile[hit.Tx, hit.Ty].HasTile;
    }

    internal static int LayerOf(int tx, int ty) => (int)MathF.Floor(World3D.GetPropZ(tx, ty, Main.tile[tx, ty].TileType));

    internal static bool TryFind(Vector3 eye, Vector3 dir, float maxDist, Item tool, out Raycast3D.HitResult hit)
    {
        hit = default;
        if (tool == null || tool.pick <= 0 && tool.axe <= 0 && tool.hammer <= 0)
            return false;
        int tx = int.MinValue, ty = 0, z = 0, homeLayer = -1;
        bool platform = false;
        for (float d = 0.1f; d < maxDist; d += Step)
        {
            Vector3 at = eye + dir * d;
            int x = (int)MathF.Floor(at.X), y = (int)MathF.Floor(-at.Y), layer = (int)MathF.Floor(at.Z);
            bool moved = x != tx || y != ty;
            if (moved || layer != z)
            {
                (tx, ty, z) = (x, y, layer);
                platform = false;
                if (!World3D.InBounds(tx, ty, z))
                {
                    homeLayer = -1;
                    tx = int.MinValue;
                    continue;
                }
                if (moved)
                    homeLayer = IsHomeProp(tx, ty) && Works(tool, Main.tile[tx, ty].TileType) ? LayerOf(tx, ty) : -1;
                if (World3D.TryGetPlatformType(tx, ty, z, out ushort type) && IsPlatform(type))
                    platform = Works(tool, type);
                else if (homeLayer == z || World3D.TryGetOverride(tx, ty, z, out type) && !IsBlock(type) && Works(tool, type))
                {
                    hit = new Raycast3D.HitResult(tx, ty, z, 0, 1, 0, d);
                    return true;
                }
            }
            // Drawn as a thin board at the top of its cell.
            if (platform && at.Y > -ty - PlatformThickness)
            {
                hit = new Raycast3D.HitResult(tx, ty, z, 0, 1, 0, d);
                return true;
            }
        }
        return false;
    }
}
