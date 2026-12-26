// FROZEN copy of World3D.cs at commit 85c372c: the expected voxel rules. Do not optimise or "fix".
// Differences from the original: class name, and the Item3D drop-hint calls removed.
// Updated for depth-varied caves: rules read the remembered tiles (Natural3D) off
// the middle layer, CaveDepth3D changes the result, bare jungle mud grows grass,
// and edits no longer copy the other layers into overrides.
// Mother trees (LivingTree3D) stand in the air off the middle layer.
using System;
using System.Collections.Generic;
using Terraria;
using Terraria.Audio;
using Terraria.ID;
using Microsoft.Xna.Framework;

namespace Terrarium3D;

public static class RefWorld3D
{
    // Key packing: tx * (65536 * 256) + ty * 256 + z.
    // tx < 10000, ty < 4000, z <= 255, so fields never overlap (TyStride = 256).
    private const long TyStride = 256L;
    private const long TxStride = 65536L * 256L;

    private static readonly Dictionary<long, ushort> Overrides = new();

    public static int Depth
    {
        get
        {
            try
            {
                return Math.Clamp(TerrariumConfig.Instance?.Depth ?? 96, 18, 120);
            }
            catch
            {
                return 96;
            }
        }
    }

    public static int HomeZ => Depth / 2;

    // Configurable cozy-room interior depth (7..15), centered on HomeZ.
    public static int RoomDepth
    {
        get
        {
            try { return Math.Clamp(TerrariumConfig.Instance?.StructureRoomDepth ?? 9, 7, 15); }
            catch { return 9; }
        }
    }
    public static int RoomZMin => Math.Max(1, HomeZ - RoomDepth / 2);
    public static int RoomZMax => Math.Min(Depth - 2, RoomZMin + RoomDepth - 1);

    // Underground cavern envelope: cozy 32-block-wide caves centered on HomeZ.
    public const int UndergroundHalfSpan = 16;
    public static int UndergroundZMin => Math.Max(1, HomeZ - UndergroundHalfSpan);
    public static int UndergroundZMax => Math.Min(Depth - 2, HomeZ + UndergroundHalfSpan);
    // Safe Underworld threshold: Main.UnderworldLayer is only meaningful in
    // real worlds (maxTilesY >= 600); in the 300-tall synthetic test world it
    // would be 100, above the surface. Tests set UnderworldLayerOverride.
    internal static int? UnderworldLayerOverride;
    public static int UnderworldY => UnderworldLayerOverride ?? (Main.maxTilesY >= 600 ? Main.UnderworldLayer : int.MaxValue);

    // Volcanic cavern envelope in Hell: open across most of the depth, and
    // ruined towers stand as standalone 3D structures inside it.
    public const int HellHalfSpan = 44;
    public const int HellRoomHalfSpan = 10;
    public static int HellZMin => Math.Max(1, HomeZ - Math.Min(HellHalfSpan, Depth / 2 - 2));
    public static int HellZMax => Math.Min(Depth - 2, HomeZ + Math.Min(HellHalfSpan, Depth / 2 - 2));
    public static int HellRoomZMin => Math.Max(1, HomeZ - Math.Min(HellRoomHalfSpan, Depth / 2 - 2));
    public static int HellRoomZMax => Math.Min(Depth - 2, HomeZ + Math.Min(HellRoomHalfSpan, Depth / 2 - 2));
    public static int HellShellHalf => Math.Min(HellRoomHalfSpan, Depth / 2 - 2) + 1;
    // Ocean band: horizontal beach strip (vanilla WorldGen.beachDistance
    // 380, capped at a sixth of the world) and the altitude band from y=40
    // to the rock layer. Real oceans run 30-55 tiles below worldSurface.
    internal static bool IsOceanBand(int tx, int ty)
    {
        int beach = Math.Min(380, Main.maxTilesX / 6);
        if (tx >= beach && tx < Main.maxTilesX - beach)
            return false;
        int rock = (int)Main.rockLayer;
        int surface = (int)Main.worldSurface;
        if (rock <= surface)
            rock = surface + 40;
        return ty >= 40 && ty < rock;
    }

    // Ocean relief delta for (tx, z): two octaves of smooth noise over
    // (tx, z), scaled to [-3, +4], tapered smoothly over fromHome 2..6.
    private static int OceanDelta(int tx, int ty, int z)
    {
        if (Depth < 60 || !(TerrariumConfig.Instance?.OrganicDepth ?? true)
            || Math.Abs(z - HomeZ) < 2 || IsRoomWallTile(tx, ty) || IsSkyZone(tx, ty))
            return 0;
        float taper = Math.Clamp((Math.Abs(z - HomeZ) - 2f) / 4f, 0f, 1f);
        taper = taper * taper * (3f - 2f * taper);
        float broad = SmoothNoise(tx * 0.035f, 0f, z * 0.045f);
        float detail = SmoothNoise(tx * 0.11f, 0f, z * 0.10f);
        float n = Math.Clamp((0.62f * broad + 0.38f * detail - 0.5f) * 2f + 0.5f, 0f, 1f);
        return (int)MathF.Round((-3f + 7f * n) * taper);
    }

    // Ocean column: in the beach band, not a room wall or sky, with ocean
    // evidence (sand or water) within +/-4 rows or +/-1 x.
    private static bool IsOceanColumn(int tx, int ty)
    {
        if (!IsOceanBand(tx, ty) || IsRoomWallTile(tx, ty) || IsSkyZone(tx, ty))
            return false;
        for (int dx = -1; dx <= 1; dx++)
            for (int dy = -4; dy <= 4; dy++)
            {
                int cx = tx + dx, cy = ty + dy;
                if (cx < 0 || cx >= Main.maxTilesX || cy < 0 || cy >= Main.maxTilesY)
                    continue;
                NaturalTile n = Natural3D.At(cx, cy);
                if (n.HasTile && n.TileType is TileID.Sand or TileID.HardenedSand or TileID.ShellPile)
                    return true;
                if (n.LiquidAmount > 0 && n.LiquidType == LiquidID.Water)
                    return true;
            }
        return false;
    }

    // Topmost solid ocean sand within 4 rows below this column.
    private static bool OceanSandBelow(int tx, int ty, out int dy, out ushort sandType)
    {
        for (dy = 1; dy <= 4; dy++)
        {
            if (ty + dy >= Main.maxTilesY)
                break;
            NaturalTile below = Natural3D.At(tx, ty + dy);
            if (below.HasTile && below.TileType is TileID.Sand or TileID.HardenedSand or TileID.ShellPile)
            {
                sandType = below.TileType;
                return true;
            }
        }
        sandType = 0;
        return false;
    }

    // First row above (1..3) that is air or water, 0 if none.
    private static int OceanUpDist(int tx, int ty)
    {
        for (int dy = 1; dy <= 3; dy++)
        {
            if (ty - dy < 0)
                break;
            NaturalTile above = Natural3D.At(tx, ty - dy);
            if (!above.HasTile || (above.LiquidAmount > 0 && above.LiquidType == LiquidID.Water))
                return dy;
        }
        return 0;
    }

    private static bool IsHellRuinedWall(ushort w)
        => w is WallID.ObsidianBrick or WallID.ObsidianBrickUnsafe
            or WallID.HellstoneBrick or WallID.HellstoneBrickUnsafe;
    // Sky zone: well above the ground surface (floating islands / sky clouds).
    // Depth >= 60 + high altitude, or a sky-island material well above
    // the surface. Allocation-free, O(1).
    private static bool IsSkyMaterial(ushort type)
        => type is TileID.Cloud or TileID.RainCloud or TileID.SnowCloud or TileID.Sunplate;

    private static bool IsSkyZone(int tx, int ty)
    {
        if (Depth >= 60 && Natural3D.AboveGround(tx, ty))
            return true;
        if (tx >= 0 && tx < Main.maxTilesX && ty >= 0 && ty < Main.maxTilesY
            && ty < (int)Main.worldSurface - 25 && Natural3D.At(tx, ty).HasTile
            && IsSkyMaterial(Natural3D.At(tx, ty).TileType))
            return true;
        return false;
    }

    // One-slot (tx, ty) cache for the sky-island horizontal span. BuildChunk
    // iterates tx outer / z inner, so ~96 of 97 calls hit this cache.
    private static int lastSkyTx = int.MinValue;
    private static int lastSkyTy = int.MinValue;
    private static float lastSkyMidX;
    private static float lastSkyHalfW;
    private static bool lastSkyIsSmallCloud;
    private static bool lastSkyHasFeature;

    private static bool SkyColumnHasSolid(int x, int ty)
    {
        for (int y = ty - 10; y <= ty + 10; y++)
            if (IsSolidPlane(x, y))
                return true;
        return false;
    }

    // Horizontal extent of the island/cloud around (tx, ty): scan up to 45
    // tiles each way, allowing one empty column gap. Also records whether
    // the span contains a chest/door/water/grass (then it is a real island,
    // not a pure decorative puff).
    private static void ComputeSkySpan(int tx, int ty,
        out float midX, out float halfW, out bool isSmallCloud, out bool hasFeature)
    {
        if (tx == lastSkyTx && ty == lastSkyTy)
        {
            midX = lastSkyMidX;
            halfW = lastSkyHalfW;
            isSmallCloud = lastSkyIsSmallCloud;
            hasFeature = lastSkyHasFeature;
            return;
        }
        int xL = tx;
        int gap = 0;
        for (int dx = 1; dx <= 45; dx++)
        {
            int x = tx - dx;
            if (x < 0)
                break;
            if (SkyColumnHasSolid(x, ty))
            {
                xL = x;
                gap = 0;
            }
            else if (++gap > 1)
                break;
        }
        int xR = tx;
        gap = 0;
        for (int dx = 1; dx <= 45; dx++)
        {
            int x = tx + dx;
            if (x >= Main.maxTilesX)
                break;
            if (SkyColumnHasSolid(x, ty))
            {
                xR = x;
                gap = 0;
            }
            else if (++gap > 1)
                break;
        }
        midX = (xL + xR) * 0.5f;
        halfW = Math.Max(2f, (xR - xL) * 0.5f);
        isSmallCloud = halfW <= 8f;
        hasFeature = false;
        for (int x = xL; x <= xR && !hasFeature; x++)
        {
            for (int y = ty - 10; y <= ty + 10; y++)
            {
                if (x < 0 || x >= Main.maxTilesX || y < 0 || y >= Main.maxTilesY)
                    continue;
                NaturalTile t = Natural3D.At(x, y);
                if (!t.HasTile)
                    continue;
                if (t.TileType is TileID.Containers or TileID.Containers2
                    or TileID.ClosedDoor or TileID.OpenDoor
                    or TileID.Grass or TileID.JungleGrass or TileID.CorruptGrass
                    or TileID.CrimsonGrass or TileID.HallowedGrass or TileID.MushroomGrass
                    || t.LiquidAmount > 0)
                {
                    hasFeature = true;
                    break;
                }
            }
        }
        lastSkyTx = tx;
        lastSkyTy = ty;
        lastSkyMidX = midX;
        lastSkyHalfW = halfW;
        lastSkyIsSmallCloud = isSmallCloud;
        lastSkyHasFeature = hasFeature;
    }

    // Surface valley rim: smooth hill rising toward the z edges when Depth >= 60.
    // 0 at edgeDist >= 10, rising to ~5..9 blocks at edgeDist = 0.
    public static int GetValleyRimRaise(int tx, int z)
    {
        if (Depth < 60)
            return 0;
        int edgeDist = Math.Min(z, Depth - 1 - z);
        if (edgeDist >= 10)
            return 0;
        float t = (10f - edgeDist) / 10f;
        float hill = t * t * 6.5f + SmoothNoise(tx * 0.045f, 0f, z * 0.08f) * (3.5f * t);
        return (int)MathF.Floor(hill);
    }

    // Natural/generated room wall: player-built house walls above the surface
    // are left open (player decides enclosure); everything else with a wall
    // below the surface, or a non-house wall, gets the cozy envelope.
    public static bool IsConstructedRoomWall(ushort w)
    {
        if (IsLivingWall(w))
            return true;
        return w is WallID.Wood or WallID.Planked or WallID.BorealWood or WallID.RichMaogany
            or WallID.PalmWood or WallID.Ebonwood or WallID.Shadewood or WallID.Pearlwood
            or WallID.GrayBrick or WallID.RedBrick or WallID.GoldBrick or WallID.MudstoneBrick
            or WallID.IridescentBrick or WallID.SandstoneBrick or WallID.ObsidianBrick
            or WallID.ObsidianBrickUnsafe or WallID.HellstoneBrick or WallID.HellstoneBrickUnsafe
            or WallID.BlueDungeonUnsafe or WallID.BlueDungeonSlabUnsafe or WallID.BlueDungeonTileUnsafe
            or WallID.GreenDungeonUnsafe or WallID.GreenDungeonSlabUnsafe or WallID.GreenDungeonTileUnsafe
            or WallID.PinkDungeonUnsafe or WallID.PinkDungeonSlabUnsafe or WallID.PinkDungeonTileUnsafe
            or WallID.LihzahrdBrickUnsafe or WallID.DiscWall;
    }

    public static bool IsRoomWallTile(int tx, int ty)
    {
        if (tx < 0 || tx >= Main.maxTilesX || ty < 0 || ty >= Main.maxTilesY)
            return false;
        return RoomWallOf(tx, ty) != WallID.None;
    }

    // The wall of the room this tile is in, or None. Buried cabins are born with holes in
    // their wall: open air that sees the room's wall on two sides still belongs to it.
    private static ushort RoomWallOf(int tx, int ty)
    {
        NaturalTile t = Natural3D.At(tx, ty);
        if (t.WallType != WallID.None)
            return IsConstructedRoomWall(t.WallType) || (Main.wallHouse[t.WallType] && ty >= (int)Main.worldSurface)
                ? t.WallType : WallID.None;
        if (ty < (int)Main.worldSurface || ty >= UnderworldY || IsSolidPlane(tx, ty))
            return WallID.None;
        int sides = 0;
        for (int i = 0; i < 4; i++)
            for (int d = 1; d <= 8; d++)
            {
                int x = tx + (i == 0 ? d : i == 1 ? -d : 0), y = ty + (i == 2 ? d : i == 3 ? -d : 0);
                if (x < 0 || x >= Main.maxTilesX || y < 0 || y >= Main.maxTilesY || IsSolidPlane(x, y))
                    break;
                ushort wall = Natural3D.At(x, y).WallType;
                if (wall == WallID.None)
                    continue;
                if ((IsConstructedRoomWall(wall) || Main.wallHouse[wall]) && ++sides == 2)
                    return wall;
                break;
            }
        return WallID.None;
    }

    // The block a room's wall is made of.
    private static ushort RoomWallBlock(ushort wall) => wall switch
    {
        WallID.Wood or WallID.Planked => TileID.WoodBlock,
        WallID.BorealWood => TileID.BorealWood,
        WallID.RichMaogany => TileID.RichMahogany,
        WallID.PalmWood => TileID.PalmWood,
        WallID.Ebonwood => TileID.Ebonwood,
        WallID.Shadewood => TileID.Shadewood,
        WallID.Pearlwood => TileID.Pearlwood,
        WallID.GrayBrick => TileID.GrayBrick,
        WallID.RedBrick => TileID.RedBrick,
        WallID.SandstoneBrick => TileID.SandstoneBrick,
        WallID.ObsidianBrick or WallID.ObsidianBrickUnsafe => TileID.ObsidianBrick,
        WallID.HellstoneBrick or WallID.HellstoneBrickUnsafe => TileID.HellstoneBrick,
        WallID.BlueDungeonUnsafe or WallID.BlueDungeonSlabUnsafe or WallID.BlueDungeonTileUnsafe => TileID.BlueDungeonBrick,
        WallID.GreenDungeonUnsafe or WallID.GreenDungeonSlabUnsafe or WallID.GreenDungeonTileUnsafe => TileID.GreenDungeonBrick,
        WallID.PinkDungeonUnsafe or WallID.PinkDungeonSlabUnsafe or WallID.PinkDungeonTileUnsafe => TileID.PinkDungeonBrick,
        WallID.LihzahrdBrickUnsafe => TileID.LihzahrdBrick,
        _ => TileID.Stone,
    };

    public static bool IsLivingWall(ushort wallType)
        => wallType is WallID.LivingWood or WallID.LivingWoodUnsafe or WallID.LivingLeaf;

    // Structural / crafted tiles immune to organic carving and fill.
    public static bool IsStructuralTile(ushort type)
    {
        if (type < TileID.Sets.Ore.Length && TileID.Sets.Ore[type])
            return true;
        return type is TileID.WoodBlock or TileID.Glass
            or TileID.Sunplate or TileID.MarbleBlock or TileID.GraniteBlock
            or TileID.GrayBrick or TileID.RedBrick or TileID.BlueDungeonBrick
            or TileID.GreenDungeonBrick or TileID.PinkDungeonBrick or TileID.LihzahrdBrick
            or TileID.SandstoneBrick or TileID.ObsidianBrick or TileID.HellstoneBrick
            or TileID.LivingWood or TileID.LivingMahogany
            or TileID.Containers or TileID.Containers2 or TileID.Tables
            or TileID.WorkBenches or TileID.Furnaces or TileID.Anvils
            or TileID.Chairs or TileID.Beds or TileID.Pots or TileID.Heart
            or TileID.ClosedDoor or TileID.OpenDoor or TileID.DemonAltar
            or TileID.Loom or TileID.AlchemyTable or TileID.Bottles
            or TileID.Signs or TileID.ShadowOrbs or TileID.ManaCrystal
            or TileID.Cloud or TileID.RainCloud;
    }
    // Non-solid surface clutter (wild grass, flowers, plants) sitting one
    // block above the ground. Rim hills / mounds must fill through it
    // instead of skipping it, or a hollow air gap forms under every terrace.
    private static bool IsReplaceableSurfaceClutter(NaturalTile t)
    {
        if (!t.HasTile || t.TileType >= Main.tileSolid.Length)
            return false;
        if (Main.tileSolid[t.TileType] || IsStructuralTile(t.TileType))
            return false;
        return t.TileType is not (TileID.ClosedDoor or TileID.OpenDoor
            or TileID.Trees or TileID.Sunflower or TileID.Torches
            or TileID.Campfire or TileID.Rope or TileID.SilkRope
            or TileID.VineRope or TileID.WebRope or TileID.MinecartTrack);
    }

    // True for air / non-solid tiles that the rim hill should fill through,
    // including Sunflowers / Trees / Torches that sit in the rim hills.
    private static bool IsNonSolidForRimHill(NaturalTile t)
    {
        if (!t.HasTile)
            return true;
        if (t.TileType >= Main.tileSolid.Length || t.TileType >= Main.tileSolidTop.Length)
            return false;
        if (Main.tileSolid[t.TileType] && !Main.tileSolidTop[t.TileType])
            return false;
        return t.TileType is not (TileID.ClosedDoor or TileID.OpenDoor or TileID.MinecartTrack
            or TileID.Heart or TileID.Containers or TileID.Containers2);
    }

    private static bool TryBiomeCaveRock(int tx, int ty, out ushort rock)
    {
        rock = TileID.Stone;
        if (TryEdgeSolidNeighbor(tx, ty, out rock))
            return true;
        // ±4 cross scan for nearest non-structural solid natural terrain.
        for (int d = 1; d <= 4; d++)
        {
            (int nx, int ny)[] cross = { (tx + d, ty), (tx - d, ty), (tx, ty + d), (tx, ty - d) };
            foreach ((int nx, int ny) in cross)
            {
                if (nx < 0 || nx >= Main.maxTilesX || ny < 0 || ny >= Main.maxTilesY)
                    continue;
                NaturalTile n = Natural3D.At(nx, ny);
                if (!n.HasTile || n.TileType >= Main.tileSolid.Length || n.TileType >= Main.tileSolidTop.Length)
                    continue;
                if (!Main.tileSolid[n.TileType] || Main.tileSolidTop[n.TileType] || IsStructuralTile(n.TileType))
                    continue;
                if (n.TileType is TileID.Crimstone or TileID.Ebonstone or TileID.Mud
                    or TileID.SnowBlock or TileID.IceBlock or TileID.Sandstone or TileID.HardenedSand
                    or TileID.Dirt or TileID.Stone or TileID.Granite or TileID.Marble or TileID.Ash
                    or TileID.Obsidian or TileID.Hellstone)
                {
                    rock = n.TileType;
                    return true;
                }
            }
        }
        if (tx < 0 || tx >= Main.maxTilesX || ty < 0 || ty >= Main.maxTilesY)
            return false;
        switch (Natural3D.At(tx, ty).WallType)
        {
            case WallID.CrimstoneUnsafe: rock = TileID.Crimstone; return true;
            case WallID.EbonstoneUnsafe: rock = TileID.Ebonstone; return true;
            case WallID.SnowWallUnsafe: rock = TileID.SnowBlock; return true;
            case WallID.IceUnsafe: rock = TileID.IceBlock; return true;
            case WallID.MudUnsafe: rock = TileID.Mud; return true;
            case WallID.Sandstone: rock = TileID.Sandstone; return true;
            case WallID.Dirt: rock = TileID.Dirt; return true;
            case WallID.Jungle: rock = TileID.Mud; return true;
            case WallID.Granite: rock = TileID.Granite; return true;
            case WallID.Marble: rock = TileID.Marble; return true;
            case WallID.AshWood: rock = TileID.Ash; return true;
            case WallID.Stone: rock = TileID.Stone; return true;
            case WallID.ObsidianBrick: rock = TileID.Obsidian; return true;
            case WallID.ObsidianBrickUnsafe: rock = TileID.Obsidian; return true;
            case WallID.HellstoneBrick: rock = TileID.Hellstone; return true;
            case WallID.HellstoneBrickUnsafe: rock = TileID.Hellstone; return true;
        }
        rock = ty >= UnderworldY ? TileID.Ash : TileID.Stone;
        return true;
    }

    private static bool HasNaturalCaveWall(int tx, int ty)
        => tx >= 0 && tx < Main.maxTilesX && ty >= 0 && ty < Main.maxTilesY
            && Natural3D.At(tx, ty).WallType != WallID.None
            && !Main.wallHouse[Natural3D.At(tx, ty).WallType];

    // Natural cave air near the surface with a solid ceiling above it:
    // rim hills / mounds must not block the mouth.
    private static bool IsNearCaveOpening(int tx, int ty)
    {
        if (ty < (int)Main.worldSurface - 45 || ty > (int)Main.worldSurface + 16)
            return false;
        for (int dx = -3; dx <= 3; dx++)
        {
            for (int dy = -2; dy <= 4; dy++)
            {
                int cx = tx + dx;
                int cy = ty + dy;
                if (cx < 0 || cx >= Main.maxTilesX || cy < 0 || cy >= Main.maxTilesY)
                    continue;
                if (Natural3D.At(cx, cy).HasTile || !HasNaturalCaveWall(cx, cy))
                    continue;
                if (IsSolidPlane(cx, cy - 1) || IsSolidPlane(cx, cy - 2))
                    return true;
            }
        }
        return false;
    }


    // Watertight basin guard: self or any cardinal 2D neighbour holds liquid.
    public static bool HasLiquidNeighbor(int tx, int ty)
    {
        if (InLiquid(tx, ty)) return true;
        return InLiquid(tx + 1, ty) || InLiquid(tx - 1, ty)
            || InLiquid(tx, ty + 1) || InLiquid(tx, ty - 1);
    }
    private static bool InLiquid(int tx, int ty)
        => tx >= 0 && tx < Main.maxTilesX && ty >= 0 && ty < Main.maxTilesY
            && Natural3D.At(tx, ty).LiquidAmount > 0;

    // Flank material sealing a room outside [RoomZMin, RoomZMax]: LivingWood
    // for Living Wood rooms, otherwise the nearest structural neighbour
    // (brick/wood), else Stone.
    public static bool TryRoomFlankType(int tx, int ty, out ushort flankType)
    {
        flankType = TileID.Stone;
        if (tx < 0 || tx >= Main.maxTilesX || ty < 0 || ty >= Main.maxTilesY)
            return false;
        NaturalTile t = Natural3D.At(tx, ty);
        // DiscWall (sky houses) always seals with Sunplate, never Stone:
        // the 1-tile neighbour scan below would otherwise fall back to Stone
        // on interior tiles far from any Sunplate block.
        if (t.WallType == WallID.DiscWall)
        {
            flankType = TileID.Sunplate;
            return true;
        }
        if (IsLivingWall(t.WallType))
        {
            flankType = TileID.LivingWood;
            return true;
        }
        for (int i = 0; i < 4; i++)
        {
            int nx = tx + (i == 0 ? 1 : i == 1 ? -1 : 0);
            int ny = ty + (i == 2 ? 1 : i == 3 ? -1 : 0);
            if (nx < 0 || nx >= Main.maxTilesX || ny < 0 || ny >= Main.maxTilesY)
                continue;
            NaturalTile n = Natural3D.At(nx, ny);
            if (!n.HasTile || n.TileType >= Main.tileSolid.Length || n.TileType >= Main.tileSolidTop.Length)
                continue;
            if (!Main.tileSolid[n.TileType] || Main.tileSolidTop[n.TileType])
                continue;
            if (n.TileType is TileID.GrayBrick or TileID.RedBrick or TileID.BlueDungeonBrick
                or TileID.GreenDungeonBrick or TileID.PinkDungeonBrick or TileID.LihzahrdBrick
                or TileID.SandstoneBrick or TileID.ObsidianBrick or TileID.HellstoneBrick
                or TileID.MarbleBlock or TileID.GraniteBlock or TileID.Sunplate)
            {
                flankType = n.TileType;
                return true;
            }
            if (n.TileType is TileID.WoodBlock)
            {
                flankType = TileID.WoodBlock;
                return true;
            }
        }
        flankType = RoomWallBlock(RoomWallOf(tx, ty));
        return true;
    }

    // Air under a solid ceiling inside a room, with room height >= 4:
    // used to vault the top inner corners (zMin/zMax) of cozy rooms.
    private static bool IsVaultCorner(int tx, int ty)
    {
        if (!IsSolidPlane(tx, ty - 1))
            return false;
        int height = 0;
        for (int y = ty; y >= 0 && height < 4; y--)
        {
            if (IsSolidPlane(tx, y))
                break;
            height++;
        }
        return height >= 4;
    }

    public static int Version { get; private set; }
    public static int LastEditTx { get; private set; } = -1;
    public static int LastEditTy { get; private set; } = -1;
    public static bool LastEditSingleTile { get; private set; }

    public static void NotifyExternalTileEdit(int tx, int ty) => RecordSingleEdit(tx, ty);

    // Inclusive tile rectangle touched by one edit, across all z layers.
    public readonly record struct EditRegion(int MinTx, int MinTy, int MaxTx, int MaxTy);

    private const int MaxEditLog = 4096;
    private static readonly List<(int Version, EditRegion Region)> EditLog = new();
    private static int _editLogStart; // edits after this version are all in EditLog

    // Appends every edit made after `version`. Returns false when the caller
    // must treat the whole world as changed (reset, import, or log overrun).
    public static bool TryGetEditsSince(int version, List<EditRegion> output)
    {
        if (version < _editLogStart)
            return false;
        foreach (var (editVersion, region) in EditLog)
            if (editVersion > version)
                output.Add(region);
        return true;
    }

    public static void NotifyExternalTileEdits(int minTx, int minTy, int maxTx, int maxTy)
    {
        RecordRegion(new EditRegion(minTx, minTy, maxTx, maxTy));
        LastEditSingleTile = false;
    }

    private static void RecordRegion(EditRegion region)
    {
        lastSkyTx = int.MinValue;
        Version++;
        if (EditLog.Count >= MaxEditLog)
        {
            _editLogStart = EditLog[MaxEditLog / 2 - 1].Version;
            EditLog.RemoveRange(0, MaxEditLog / 2);
        }
        EditLog.Add((Version, region));
    }

    private static void RecordWorldChange()
    {
        lastSkyTx = int.MinValue;
        LastEditSingleTile = false;
        Version++;
        EditLog.Clear();
        _editLogStart = Version;
    }

    private static void RecordSingleEdit(int tx, int ty)
    {
        LastEditTx = tx;
        LastEditTy = ty;
        LastEditSingleTile = true;
        RecordRegion(new EditRegion(tx, ty, tx, ty));
    }

    // Fills cells[((ty - minTy) * width + (tx - minTx)) * Depth + z] with
    // 0 for empty, else type + 1, where type is what TryGetTileType returns,
    // falling back to TryGetPlatformType. Out-of-world cells are 0.
    public static void FillVoxels(int minTx, int minTy, int width, int height, ushort[] cells)
    {
        int depth = Depth;
        int i = 0;
        for (int ty = minTy; ty < minTy + height; ty++)
            for (int tx = minTx; tx < minTx + width; tx++)
                for (int z = 0; z < depth; z++)
                    cells[i++] = TryGetTileType(tx, ty, z, out ushort type)
                        || TryGetPlatformType(tx, ty, z, out type) ? (ushort)(type + 1) : (ushort)0;
    }

    public static void Reset()
    {
        SkyIsland3D.Reset();
        Overrides.Clear();
        RecordWorldChange();
    }

    // Unpacks the Overrides dictionary into parallel arrays for TagCompound saving.
    public static void ExportOverrides(out int[] xs, out int[] ys, out int[] zs, out ushort[] vals)
    {
        xs = new int[Overrides.Count];
        ys = new int[Overrides.Count];
        zs = new int[Overrides.Count];
        vals = new ushort[Overrides.Count];
        int i = 0;
        foreach (var pair in Overrides)
        {
            long k = pair.Key;
            int tx = (int)(k / TxStride);
            long rem = k % TxStride;
            xs[i] = tx;
            ys[i] = (int)(rem / TyStride);
            zs[i] = (int)(rem % TyStride);
            vals[i] = pair.Value;
            i++;
        }
    }

    // Repopulates Overrides from saved arrays, skipping out-of-bounds entries.
    public static void ImportOverrides(int[] xs, int[] ys, int[] zs, ushort[] vals)
    {
        Overrides.Clear();
        int n = Math.Min(Math.Min(xs.Length, ys.Length), Math.Min(zs.Length, vals.Length));
        for (int i = 0; i < n; i++)
        {
            if (InBounds(xs[i], ys[i], zs[i]))
                Overrides[Key(xs[i], ys[i], zs[i])] = vals[i];
        }
        RecordWorldChange();
    }

    public static bool InBounds(int tx, int ty, int z)
        => tx >= 0 && tx < Main.maxTilesX && ty >= 0 && ty < Main.maxTilesY && z >= 0 && z < Depth;

    private static long Key(int tx, int ty, int z) => (long)tx * TxStride + (long)ty * TyStride + z;


    public static float GetPropZ(int tx, int ty, ushort tileType)
        => GetPropZ(tx, ty, tileType, out _);

    public static bool IsTree(ushort type) => type is TileID.PalmTree or TileID.Cactus
        || (type < TileID.Sets.IsATreeTrunk.Length && TileID.Sets.IsATreeTrunk[type]);

    // The trunk column a tree tile belongs to: branches and roots stand beside it,
    // and vanilla's frame says on which side.
    private static int TreeColumn(int tx, int ty)
    {
        int frameX = Main.tile[tx, ty].TileFrameX, frameY = Main.tile[tx, ty].TileFrameY;
        if ((frameX == 66 && frameY <= 45) || (frameX == 44 && frameY >= 132))
            return tx + 1;
        if ((frameX == 88 && frameY is >= 66 and <= 110) || (frameX == 66 && frameY >= 198)
            || (frameX == 22 && frameY is >= 132 and < 198))
            return tx - 1;
        return tx;
    }

    private static float GetTreeZ(int tx, int ty, ushort tileType)
    {
        bool Trunk(int x, int y) => InBounds(x, y, HomeZ) && Main.tile[x, y].HasTile && Main.tile[x, y].TileType == tileType;
        int rootTx = tx;
        if (tileType == TileID.Cactus)
        {
            int y = ty;
            while (Trunk(tx, y + 1)) y++;
            if (!IsSolidPlane(tx, y + 1))
                for (int up = y; Trunk(tx, up) && rootTx == tx; up--)
                    rootTx = Trunk(tx - 1, up) ? tx - 1 : Trunk(tx + 1, up) ? tx + 1 : tx;
        }
        else if (tileType != TileID.PalmTree)
            rootTx = TreeColumn(tx, ty);
        int groundY = ty;
        while (groundY < Main.maxTilesY && !IsSolidPlane(rootTx, groundY))
            groundY++;
        if (groundY >= Main.maxTilesY)
            return HomeZ + 0.5f;
        uint h = unchecked((uint)((rootTx * 73856093) ^ (Main.worldID * 19349663)));
        h ^= h >> 13;
        h *= 0x5bd1e995u;
        h ^= h >> 15;
        bool Valid(int z) => IsSolid(rootTx, groundY, z) && !IsSolid(rootTx, groundY - 1, z) && !IsSolid(rootTx, groundY - 4, z);
        int lo, hi;
        if (IsSkyZone(rootTx, groundY))
        {
            lo = Math.Max(0, HomeZ - 10);
            hi = Math.Min(Depth - 1, HomeZ + 10);
        }
        else
        {
            int margin = PropMargin();
            lo = margin;
            hi = Depth - 1 - margin;
        }
        if (hi < lo) return HomeZ + 0.5f;
        int first = PropCandidate(h, 0, lo, hi);
        for (int attempt = 0; attempt < 8; attempt++)
        {
            int z = PropCandidate(h, attempt, lo, hi);
            if (Valid(z)) return z + 0.5f;
        }
        for (int z = first; z != HomeZ; z += Math.Sign(HomeZ - z))
            if (Valid(z)) return z + 0.5f;
        return HomeZ + 0.5f;
    }

    private static int PropMargin() => Depth >= 60 ? 12 : 3;

    private static uint MixHash(uint h)
    {
        h ^= h >> 13;
        h *= 0x5bd1e995u;
        h ^= h >> 15;
        return h;
    }

    private static int PropCandidate(uint h, int attempt, int lo, int hi)
    {
        uint hh = h;
        for (int i = 0; i <= attempt; i++) hh = MixHash(hh);
        return lo + (int)(hh % (uint)(hi - lo + 1));
    }

    // Passive decorations: (tile frames) -> the object's rectangle and what it
    // is attached to. One object, one z.
    private static bool TryDecoration(int tx, int ty, ushort type, out int left, out int top,
        out int width, out int height, out string attach)
    {
        int l = tx, tp = ty, w = 1, h = 1;
        string at = "floor";
        left = top = width = height = 0;
        attach = at;
        Tile t = Main.tile[tx, ty];
        if (!t.HasTile || t.TileType != type)
            return false;
        int col = t.TileFrameX / 18, row = t.TileFrameY / 18;
        void Object(int ow, int oh, int c, int r) => (w, h, l, tp) = (ow, oh, tx - c, ty - r);
        bool Same(int y) => y >= 0 && y < Main.maxTilesY && Main.tile[tx, y].HasTile && Main.tile[tx, y].TileType == type;
        void Run()
        {
            while (Same(tp - 1)) tp--;
            int last = ty;
            while (Same(last + 1)) last++;
            h = last - tp + 1;
        }
        switch (type)
        {
            case TileID.Sunflower: Object(2, 4, col % 2, row % 4); break;
            case TileID.LargePiles or TileID.LargePiles2 or TileID.LargePilesEcho or TileID.LargePiles2Echo
                or TileID.OasisPlants or TileID.FallenLog or TileID.PlantDetritus3x2Echo:
                Object(3, 2, col % 3, row % 2); break;
            case TileID.PlantDetritus:
                if (row < 2) Object(3, 2, col % 3, row);
                else Object(2, 2, col % 2, row % 2);
                break;
            case TileID.Pumpkins or TileID.PlantDetritus2x2Echo: Object(2, 2, col % 2, row % 2); break;
            case TileID.SmallPiles:
                if (row > 0) Object(2, 1, col % 2, 0);
                break;
            case TileID.SmallPiles2x1Echo: Object(2, 1, col % 2, 0); break;
            case TileID.Saplings or TileID.GemSaplings or TileID.VanityTreeSakuraSaplings
                or TileID.VanityTreeWillowSaplings:
                Object(1, 2, 0, row % 2); break;
            case TileID.Stalactite:
                if (row is 2 or 3) Object(1, 2, 0, row - 2);
                else if (row < 2) Object(1, 2, 0, row);
                at = row is 0 or 1 or 4 ? "ceiling" : "floor";
                break;
            case TileID.Vines or TileID.CrimsonVines or TileID.HallowedVines or TileID.JungleVines
                or TileID.MushroomVines or TileID.AshVines or TileID.CorruptVines or TileID.VineFlowers:
                at = "ceiling"; Run(); break;
            case TileID.Cattail or TileID.Bamboo or TileID.Seaweed: Run(); break;
            case TileID.DyePlants:
                if (t.TileFrameX / 34 == 7) at = "ceiling";
                break;
            case TileID.LilyPad: at = "water"; break;
            case TileID.LongMoss: at = "any"; break;
            case TileID.Plants or TileID.Plants2 or TileID.JunglePlants or TileID.JunglePlants2
                or TileID.CorruptPlants or TileID.CrimsonPlants or TileID.HallowedPlants
                or TileID.HallowedPlants2 or TileID.MushroomPlants or TileID.AshPlants
                or TileID.ImmatureHerbs or TileID.MatureHerbs or TileID.BloomingHerbs
                or TileID.Coral or TileID.SeaOats or TileID.BeachPiles or TileID.GlowTulip
                or TileID.AbigailsFlower or TileID.SmallPiles1x1Echo:
                break;
            default:
                return false;
        }
        (left, top, width, height, attach) = (l, tp, w, h, at);
        return l >= 0 && tp >= 0 && l + w <= Main.maxTilesX && tp + h <= Main.maxTilesY;
    }

    private static bool Fits(int left, int top, int width, int height, string attach, int z)
    {
        int bottom = top + height - 1, right = left + width - 1;
        if (attach is "floor" or "ceiling")
            for (int x = left; x <= right; x++)
                if (!IsSolid(x, attach == "floor" ? bottom + 1 : top - 1, z))
                    return false;
        for (int y = top; y <= bottom; y++)
        {
            if (height > 4 && y != top && y != bottom)
                continue;
            for (int x = left; x <= right; x++)
                if (IsSolid(x, y, z))
                    return false;
        }
        if (attach == "water")
            return !IsSolid(left, bottom + 1, z);
        if (attach == "any")
            return IsSolid(left, bottom + 1, z) || IsSolid(left, top - 1, z)
                || IsSolid(left - 1, top, z) || IsSolid(right + 1, top, z);
        return true;
    }

    private static bool ProbeProp(uint h, int lo, int hi, Func<int, bool> valid, out int found)
    {
        found = HomeZ;
        if (hi < lo) return false;
        int first = PropCandidate(h, 0, lo, hi);
        for (int attempt = 0; attempt < 8; attempt++)
        {
            int z = PropCandidate(h, attempt, lo, hi);
            if (valid(z)) { found = z; return true; }
        }
        for (int z = first; z != HomeZ; z += Math.Sign(HomeZ - z))
            if (valid(z)) { found = z; return true; }
        return false;
    }

    // Living Trees: a rounded shape worked out from the tiles within
    // InfluenceX / InfluenceUp / InfluenceDown of the column.
    private static bool IsLivingTrunk(ushort type) => type is TileID.LivingWood or TileID.LivingMahogany;
    private static bool IsLivingLeaves(ushort type) => type is TileID.LeafBlock or TileID.LivingMahoganyLeaves;

    private static bool IsTreeCell(int x, int y)
    {
        if (x < 0 || x >= Main.maxTilesX || y < 0 || y >= Main.maxTilesY)
            return true;
        NaturalTile t = Natural3D.At(x, y);
        if (t.HasTile && (IsLivingTrunk(t.TileType) || IsLivingLeaves(t.TileType)
            || t.TileType is TileID.ClosedDoor or TileID.OpenDoor))
            return true;
        return t.WallType == WallID.LivingWoodUnsafe && !IsSolidPlane(x, y);
    }

    private static bool IsOpenAir(int x, int y) => !IsTreeCell(x, y) && !IsSolidPlane(x, y);

    private static bool IsTreeHollow(int x, int y)
        => x >= 0 && x < Main.maxTilesX && y >= 0 && y < Main.maxTilesY
            && Natural3D.At(x, y).WallType == WallID.LivingWoodUnsafe && !IsSolidPlane(x, y) && IsTreeCell(x, y);

    private static float LivingShape(int tx, int ty)
    {
        float nearest = 5f;
        for (int dy = -4; dy <= 4; dy++)
            for (int dx = -4; dx <= 4; dx++)
                if (IsOpenAir(tx + dx, ty + dy))
                    nearest = Math.Min(nearest, MathF.Sqrt(dx * dx + dy * dy));
        return MathF.Sqrt(Math.Clamp(nearest - 1f, 0f, 4f) / 4f);
    }

    private static bool OutsideTrunk(int tx, int ty, int z)
    {
        int half = Math.Max(HomeZ - RoomZMin, RoomZMax - HomeZ);
        NaturalTile t = Natural3D.At(tx, ty);
        bool leaf = t.HasTile && IsLivingLeaves(t.TileType);
        int shell = leaf ? 0 : IsTreeHollow(tx, ty) ? half + 2
            : IsTreeHollow(tx - 1, ty) || IsTreeHollow(tx + 1, ty) ? half + 1 : 0;
        int radius = 7 + (int)MathF.Floor(SmoothNoise(tx * 0.12f, ty * 0.08f, z * 0.12f) * 2f);
        radius = Math.Max(shell, Math.Max(1, (int)MathF.Round(radius * LivingShape(tx, ty))));
        return Math.Abs(z - HomeZ) > radius;
    }

    // The ground a trunk or root room is buried in, or -1 above ground.
    private static int BuriedIn(int tx, int ty)
    {
        int ground = -1;
        for (int side = -1; side <= 1; side += 2)
            for (int d = 1; d <= World3D.InfluenceX; d++)
            {
                int x = tx + side * d;
                if (IsTreeCell(x, ty))
                    continue;
                if (IsOpenAir(x, ty))
                    return -1;
                ground = Natural3D.At(x, ty).TileType;
                break;
            }
        for (int step = 1; step >= -1 && ground < 0; step -= 2)
        {
            int reach = step > 0 ? World3D.InfluenceUp : World3D.InfluenceDown;
            for (int k = 1; k <= reach; k++)
            {
                int y = ty + step * k;
                if (IsTreeCell(tx, y))
                    continue;
                if (!IsOpenAir(tx, y))
                    ground = Natural3D.At(tx, y).TileType;
                break;
            }
        }
        return ground;
    }

    private static bool Buried(int tx, int ty, int z, out ushort tileType)
    {
        tileType = 0;
        int fill = BuriedIn(tx, ty);
        if (fill < 0)
            return false;
        tileType = (ushort)fill;
        if (tileType is TileID.Grass or TileID.JungleGrass && ty < (int)Main.worldSurface + 2
            && GetValleyRimRaise(tx, z) > 0)
            tileType = tileType == TileID.JungleGrass ? TileID.Mud : TileID.Dirt;
        return true;
    }

    private static bool BanksLiquid(int tx, int ty)
        => InLiquid(tx, ty) || InLiquid(tx - 1, ty) || InLiquid(tx + 1, ty) || InLiquid(tx, ty - 1);

    // Rows a rim hill may stand above the ground on row `ground`: two more for
    // every tile away from water or a cave mouth.
    private static int BankRise(int tx, int ground)
    {
        var caps = new System.Collections.Generic.List<int> { int.MaxValue };
        for (int d = 0; d <= World3D.InfluenceX; d++)
            foreach (int x in new[] { tx - d, tx + d })
            {
                if (ground >= (int)Main.worldSurface - 45 && ground <= (int)Main.worldSurface + 16)
                    for (int y = ground - 1; y >= ground - 3; y--)
                        if (HasNaturalCaveWall(x, y) && !Natural3D.At(x, y).HasTile
                            && (IsSolidPlane(x, y - 1) || IsSolidPlane(x, y - 2)))
                            caps.Add(2 * d - 2);
                if (d == 0)
                    continue;
                for (int y = Math.Max(1, ground - 4); y <= ground + 2; y++)
                    if (InLiquid(x, y) && !IsSolidPlane(x, y) && !IsSolidPlane(x, y - 1))
                    {
                        caps.Add(2 * d + ground - y);
                        break;
                    }
            }
        int rise = int.MaxValue;
        foreach (int cap in caps)
            rise = Math.Min(rise, cap);
        return Math.Max(0, rise);
    }

    // A rim hill stops at water; the two end layers close inland pools off with
    // their own water rows and one lip row.
    private static bool TryRimHill(int tx, int ty, int z, int raise, out ushort tileType)
    {
        tileType = 0;
        bool ocean = IsOceanColumn(tx, ty);
        if (ocean && HasLiquidNeighbor(tx, ty))
            return false;
        bool closes = !ocean && (z == 0 || z == Depth - 1);
        if (!closes && InLiquid(tx, ty))
            return false;

        int dy = 0, waterDy = 0;
        ushort ground = 0;
        for (int d = 1; d <= raise && ty + d < Main.maxTilesY; d++)
        {
            NaturalTile below = Natural3D.At(tx, ty + d);
            if (below.LiquidAmount > 0 && !IsSolidPlane(tx, ty + d))
            {
                waterDy = d;
                break;
            }
            if (!below.HasTile)
                continue;
            ushort type = below.TileType;
            if (type >= Main.tileSolid.Length || type >= Main.tileSolidTop.Length
                || !Main.tileSolid[type] || Main.tileSolidTop[type]
                || IsSkyMaterial(type) || IsStructuralTile(type)
                || IsLivingTrunk(type) || IsLivingLeaves(type))
                continue;
            dy = d;
            ground = type;
            break;
        }

        bool onWater = false;
        if (dy == 0)
        {
            bool self = InLiquid(tx, ty);
            dy = self ? 0 : waterDy;
            if (!closes || !self && dy != 1 || !TryPoolBed(tx, ty, out ground))
                return false;
            onWater = true;
        }

        if (!onWater && dy > BankRise(tx, ty + dy))
            return false;
        if (dy == (onWater ? 1 : raise))
            tileType = !onWater ? ground
                : ground == TileID.Mud ? TileID.JungleGrass
                : ground == TileID.Dirt ? TileID.Grass : ground;
        else if (ground == TileID.JungleGrass)
            tileType = TileID.Mud;
        else if (ground is TileID.Grass or TileID.CorruptGrass or TileID.CrimsonGrass or TileID.HallowedGrass)
            tileType = TileID.Dirt;
        else
            tileType = ground;
        return true;
    }

    private static bool TryPoolBed(int tx, int ty, out ushort bed)
    {
        bed = 0;
        bool water = false;
        for (int d = 0; d <= World3D.InfluenceUp && ty + d < Main.maxTilesY; d++)
        {
            if (IsSolidPlane(tx, ty + d))
            {
                bed = Natural3D.At(tx, ty + d).TileType;
                return true;
            }
            if (InLiquid(tx, ty + d))
                water = true;
            else if (water)
                return false;
        }
        if (!TryBiomeCaveRock(tx, ty, out bed))
            bed = TileID.Stone;
        return true;
    }

    // Deterministic 3D Z for a non-solid prop so furniture in natural
    // underground rooms hugs the room walls instead of lining up on HomeZ.
    // facingSign: -1 back wall, +1 front wall, 0 centred/scattered.
    public static float GetPropZ(int tx, int ty, ushort tileType, out int facingSign)
    {
        facingSign = 0;
        if (tileType is TileID.ClosedDoor or TileID.OpenDoor or TileID.MinecartTrack
            or TileID.Chandeliers or TileID.HangingLanterns
            or TileID.Torches or TileID.Campfire or TileID.Rope
            or TileID.SilkRope or TileID.VineRope or TileID.WebRope)
            return HomeZ + 0.5f;
        if (!InBounds(tx, ty, HomeZ))
            return HomeZ + 0.5f;
        if (IsTree(tileType))
            return GetTreeZ(tx, ty, tileType);

        if (TryDecoration(tx, ty, tileType, out int left, out int top, out int width, out int height,
            out string attach))
        {
            // A strange plant growing on a cactus stands with the cactus.
            if (tileType == TileID.DyePlants && Main.tile[tx, ty].TileFrameX / 34 == 6
                && ty + 1 < Main.maxTilesY && Main.tile[tx, ty + 1].HasTile
                && Main.tile[tx, ty + 1].TileType == TileID.Cactus)
                return GetTreeZ(tx, ty + 1, TileID.Cactus);
            int anchorY = attach == "ceiling" ? top : top + height - 1;
            int dlo = IsSkyZone(left, anchorY) ? Math.Max(0, HomeZ - 10) : PropMargin();
            int dhi = IsSkyZone(left, anchorY) ? Math.Min(Depth - 1, HomeZ + 10) : Depth - 1 - PropMargin();
            uint dh = unchecked((uint)(left * 73856093 ^ anchorY * 19349663 ^ Main.worldID * 83492791));
            return ProbeProp(dh, dlo, dhi, z => Fits(left, top, width, height, attach, z), out int dz)
                ? dz + 0.5f : HomeZ + 0.5f;
        }

        // Stable bottom-left anchor: every tile of a multi-tile prop
        // (2x2 chest, 3x2 table, ...) computes the same (ax, ay).
        int ax = tx;
        int ay = ty;
        for (int i = 0; i < 4 && ax > 0; i++)
        {
            Tile leftTile = Main.tile[ax - 1, ty];
            if (!leftTile.HasTile || leftTile.TileType != tileType)
                break;
            ax--;
        }
        for (int i = 0; i < 4 && ay < Main.maxTilesY - 1; i++)
        {
            Tile below = Main.tile[ax, ay + 1];
            if (!below.HasTile || below.TileType != tileType)
                break;
            ay++;
        }

        // Chairs sit beside their table: reuse the table's exact Z.
        if (tileType == TileID.Chairs)
        {
            int bestDist = int.MaxValue;
            int bestTx = 0;
            int bestTy = 0;
            ushort bestType = 0;
            bool found = false;
            for (int dx = -3; dx <= 3; dx++)
            {
                for (int row = 0; row < 2; row++)
                {
                    int sx = tx + dx;
                    int sy = ty + row;
                    if (sx < 0 || sx >= Main.maxTilesX || sy < 0 || sy >= Main.maxTilesY)
                        continue;
                    Tile t = Main.tile[sx, sy];
                    if (!t.HasTile || t.TileType is not (TileID.Tables or TileID.Tables2))
                        continue;
                    int dist = Math.Abs(dx);
                    if (dist < bestDist)
                    {
                        bestDist = dist;
                        bestTx = sx;
                        bestTy = sy;
                        bestType = t.TileType;
                        found = true;
                    }
                }
            }
            if (found)
                return GetPropZ(bestTx, bestTy, bestType, out facingSign);
        }

        bool inNaturalRoom = Main.tile[tx, ty].WallType != WallID.None
            && (!Main.wallHouse[Main.tile[tx, ty].WallType] || ty >= (int)Main.worldSurface);

        uint h = (uint)(ax * 73856093 ^ ay * 19349663 ^ Main.worldID * 83492791);

        // Cave pots outside walled rooms sit on real cave floor at a
        // deterministic offset, only when that layer is grounded.
        if (!inNaturalRoom && tileType == TileID.Pots)
        {
            int oz = Math.Clamp(HomeZ + (int)((h % 7) - 3), 1, Depth - 2);
            if (oz != HomeZ && IsSolid(ax, ay + 1, oz) && !IsSolid(ax, ay, oz))
                return oz + 0.5f;
            return HomeZ + 0.5f;
        }

        if (!inNaturalRoom)
            return HomeZ + 0.5f;

        int zMin = RoomZMin;
        int zMax = RoomZMax;

        bool flatWallDecor = tileType is TileID.Painting2X3 or TileID.Painting3X2
            or TileID.Painting3X3 or TileID.Painting6X4 or TileID.Banners;
        bool wallHugging = flatWallDecor
            || tileType is TileID.Containers or TileID.Containers2 or TileID.Dressers
            or TileID.Bookcases or TileID.WorkBenches or TileID.Furnaces or TileID.Anvils
            or TileID.MythrilAnvil or TileID.Loom or TileID.Extractinator or TileID.Pianos
            or TileID.GrandfatherClocks or TileID.Kegs or TileID.Statues
            or TileID.TinkerersWorkbench or TileID.HeavyWorkBench or TileID.Sawmill
            or TileID.CookingPots or TileID.AlchemyTable or TileID.Beds
            or TileID.Benches or TileID.Candelabras or TileID.Lamps;
        if (wallHugging)
        {
            if ((h % 10) < 7)
            {
                facingSign = -1;
                return flatWallDecor ? zMax + 0.80f : zMax - 0.15f;
            }
            facingSign = 1;
            return flatWallDecor ? zMin + 0.20f : zMin + 1.15f;
        }

        if (tileType is TileID.Tables or TileID.Tables2)
        {
            if ((h % 10) < 6)
            {
                facingSign = -1;
                return Math.Max(HomeZ + 1.5f, zMax - 1.35f);
            }
            facingSign = 1;
            return Math.Min(HomeZ - 0.5f, zMin + 2.35f);
        }

        if (tileType is TileID.Pots or TileID.Cobweb or TileID.PlanterBox
            or TileID.FishingCrate or TileID.PottedPlants1 or TileID.PottedPlants2)
        {
            float lo = zMin + 0.8f;
            float hi = zMax - 0.8f;
            if (hi <= lo)
                return HomeZ + 0.5f;
            // Push the fraction away from the centre so pots scatter
            // toward the edges/corners instead of the walkway.
            float t = ((h >> 8) & 0xFFFF) / 65535f;
            float biased = t < 0.5f ? t * 0.6f : 0.4f + (t - 0.5f) * 1.2f;
            return lo + biased * (hi - lo);
        }

        // Other non-solid props inside natural rooms: gentle off-centre
        // offset so nothing forms a rigid single-file line.
        return (h % 10) < 5 ? zMax - 0.6f : zMin + 1.6f;
    }

    // The voxel without depth variety or grass, as type + 1, else 0.
    internal static ushort Today(int tx, int ty, int z)
    {
        var entrance = DungeonEntrance3D.At(tx, ty, Depth);
        if (entrance.Owned)
            return entrance.Voxel(z - HomeZ);
        if (Shape(tx, ty, z, false, out ushort type))
            return (ushort)(type + 1);
        return TryGetPlatformType(tx, ty, z, out type) ? (ushort)(type + 1) : (ushort)0;
    }

    public static bool TryGetTileType(int tx, int ty, int z, out ushort tileType)
    {
        tileType = 0;
        if (!InBounds(tx, ty, z))
            return false;

        if (Overrides.TryGetValue(Key(tx, ty, z), out ushort stored))
        {
            if (stored == 0)
                return false;
            ushort ovType = (ushort)(stored - 1);
            if (ovType >= Main.tileSolid.Length || ovType >= Main.tileSolidTop.Length
                || !Main.tileSolid[ovType] || Main.tileSolidTop[ovType])
                return false;
            tileType = ovType;
            return true;
        }

        var entrance = DungeonEntrance3D.At(tx, ty, Depth);
        if (entrance.Owned)
        {
            int code = entrance.Evaluate(z - HomeZ);
            if (code <= 0) return false;
            tileType = (ushort)(code - 1);
            return true;
        }
        bool solid = Deepen(tx, ty, z, false, out tileType);
        if (solid && tileType == TileID.Mud)
            tileType = MudFace(tx, ty, z);
        return solid;
    }

    private static bool Shape(int tx, int ty, int z, bool natural, out ushort tileType)
    {
        tileType = 0;
        bool found = SkyIsland3D.TryFind(tx, ty, out var island) && Depth >= 60;
        int house = found ? Landmark3D.Pavilion(island, tx, ty, z - HomeZ) : Landmark3D.Defer;
        if (house != Landmark3D.Defer)
        {
            tileType = (ushort)house;
            return house != 0;
        }
        if (found && !island.IsHouseCell(tx, ty, z))
        {
            if (z != HomeZ)
                return island.Solid(tx, ty, z, out tileType);
            Tile lt = Main.tile[tx, ty];
            if (lt.HasTile && lt.TileType < Main.tileSolid.Length && lt.TileType < Main.tileSolidTop.Length
                && Main.tileSolid[lt.TileType] && !Main.tileSolidTop[lt.TileType])
            {
                tileType = lt.TileType;
                return true;
            }
            return false;
        }
        // Organic relief only touches outer layers; HomeZ +/- 1 stays 100%
        // faithful to the vanilla 2D slice so the floor near home never breaks.
        bool organic = (TerrariumConfig.Instance?.OrganicDepth ?? true)
            && Math.Abs(z - HomeZ) >= 2;

        NaturalTile t = Natural3D.At(tx, ty);
        if (!natural && z == HomeZ && !Natural3D.Unchanged(tx, ty))
        {
            Tile now = Main.tile[tx, ty];
            if (!now.HasTile || !Main.tileSolid[now.TileType] || Main.tileSolidTop[now.TileType])
                return false;
            tileType = now.TileType;
            return true;
        }
        if (!natural && Math.Abs(z - HomeZ) == 1)
        {
            Tile now = Main.tile[tx, ty];
            bool isDoor = now.HasTile && now.TileType is TileID.ClosedDoor or TileID.OpenDoor;
            if (isDoor || t.HasTile && t.TileType is TileID.ClosedDoor or TileID.OpenDoor)
            {
                if (!isDoor || now.TileType == TileID.OpenDoor)
                    return false;
                tileType = now.TileType;
                return true;
            }
        }
        // Replaceable surface clutter (wild grass etc. at groundTy - 1) must
        // run through the air fill below, or rim hills / mounds leave a
        // hollow air gap under every terrace. Non-solid clutter that fills
        // nothing still returns false below, as before.
        bool inRimHill = ty < (int)Main.worldSurface + 2 && !IsSkyZone(tx, ty) && GetValleyRimRaise(tx, z) > 0;
        bool asAir = !t.HasTile || (inRimHill && IsNonSolidForRimHill(t)) || (Math.Abs(z - HomeZ) >= 2 && IsReplaceableSurfaceClutter(t));
        bool furnished = !asAir && t.TileType != TileID.OpenDoor && !IsSolidPlane(tx, ty) && !IsOceanColumn(tx, ty);
        if (asAir || furnished)
        {
            // Sky zone: no valley rim / mounds / cavern envelope / organic
            // fill. Skyware (DiscWall) air seals only the house's own
            // front/back walls at HomeZ ± 6, leaving |z - HomeZ| > 6 open
            // sky so the pavilion can be walked all around.
            if (IsSkyZone(tx, ty))
            {
                if (t.WallType == WallID.DiscWall && Math.Abs(z - HomeZ) == 6)
                {
                    // Always Sunplate (never Stone): TryRoomFlankType would
                    // fall back to Stone on interior tiles far from Sunplate.
                    tileType = TileID.Sunplate;
                    return true;
                }
                return false;
            }
            // Ocean relief: raise sandbars / shoreline into air and water
            // above the seabed (delta > 0), and keep deep ocean water
            // open across z = 1..Depth-2 instead of the +/-16 cavern
            // squeeze (sealed only at the z edges).
            if (IsOceanColumn(tx, ty))
            {
                int delta = OceanDelta(tx, ty, z);
                if (delta > 0 && z >= 1 && z <= Depth - 2
                    && OceanSandBelow(tx, ty, out int dy, out ushort sand) && dy <= delta)
                {
                    tileType = sand;
                    return true;
                }
                if (Depth > 40 && ty >= (int)Main.worldSurface + 2 && ty < UnderworldY
                    && HasLiquidNeighbor(tx, ty))
                {
                    if (z == 0 || z == Depth - 1)
                    {
                        tileType = TileID.Sand;
                        return true;
                    }
                    return false;
                }
            }
            // Cozy room envelope: air tiles with a natural/underground wall
            // are sealed solid outside [RoomZMin, RoomZMax]; the interior
            // stays open. Vault the top inner corners under a ceiling.
            // Hell ruined towers: interior [HellRoomZMin, HellRoomZMax] open,
            // shell at HellRoomZMin - 1 / HellRoomZMax + 1 sealed, and
            // outside the shell the volcanic cavern envelope decides.
            if (IsRoomWallTile(tx, ty))
            {
                if (ty >= UnderworldY && IsHellRuinedWall(t.WallType))
                {
                    if (z >= HellRoomZMin && z <= HellRoomZMax)
                    {
                        if ((z == HellRoomZMin || z == HellRoomZMax) && IsVaultCorner(tx, ty)
                            && TryRoomFlankType(tx, ty, out ushort vault))
                        {
                            tileType = vault;
                            return true;
                        }
                        return false;
                    }
                    if (z == HellRoomZMin - 1 || z == HellRoomZMax + 1)
                    {
                        if (TryRoomFlankType(tx, ty, out ushort shell))
                        {
                            tileType = shell;
                            return true;
                        }
                    }
                    // Outside the shell: fall through to the cavern envelope.
                }
                else
                {
                    if ((z < RoomZMin || z > RoomZMax) && Depth >= 60 && ty < (int)Main.worldSurface
                        && t.WallType == WallID.LivingWoodUnsafe && !HasLiquidNeighbor(tx, ty)
                        && OutsideTrunk(tx, ty, z))
                        return Buried(tx, ty, z, out tileType);
                    if (z < RoomZMin || z > RoomZMax)
                    {
                        if (TryRoomFlankType(tx, ty, out ushort flank))
                        {
                            tileType = flank;
                            return true;
                        }
                    }
                    if ((z == RoomZMin || z == RoomZMax) && IsVaultCorner(tx, ty)
                        && TryRoomFlankType(tx, ty, out ushort vault))
                    {
                        tileType = vault;
                        return true;
                    }
                }
            }
            // Grow rocky ledges and overhangs into air voxels touching terrain.
            // Underground cavern envelope: seal air outside the cozy 32-block
            // cavern zone (Depth > 40, below the surface) with solid rock.
            // Hell: a vast volcanic cavern (no funnel) sealed only at the
            // z edges; Wet lava/water stays open across z = 1..Depth - 2.
            if (Depth > 40 && ty >= (int)Main.worldSurface + 2)
            {
                if (ty >= UnderworldY)
                {
                    if (HasLiquidNeighbor(tx, ty))
                    {
                        if (z == 0 || z == Depth - 1)
                        {
                            if (TryBiomeCaveRock(tx, ty, out ushort rock))
                            {
                                tileType = rock;
                                return true;
                            }
                            tileType = TileID.Obsidian;
                            return true;
                        }
                    }
                    else
                    {
                        int wobble = (int)MathF.Round((SmoothNoise(tx * 0.08f, ty * 0.08f, z * 0.08f) - 0.5f) * 6f);
                        if (z == 0 || z == Depth - 1
                            || z < HellZMin + wobble || z > HellZMax + wobble)
                        {
                            if (TryBiomeCaveRock(tx, ty, out ushort rock))
                            {
                                tileType = rock;
                                return true;
                            }
                            tileType = TileID.Ash;
                            return true;
                        }
                    }
                }
                else
                {
                    int wobble = (int)MathF.Round((SmoothNoise(tx * 0.08f, ty * 0.08f, z * 0.08f) - 0.5f) * 6f);
                    int funnel = Math.Max(0, ((int)Main.worldSurface + 20 - ty) / 3);
                    if (z < UndergroundZMin - funnel + wobble || z > UndergroundZMax + funnel + wobble)
                    {
                        if (IsRoomWallTile(tx, ty))
                        {
                            if (TryRoomFlankType(tx, ty, out ushort flank))
                            {
                                tileType = flank;
                                return true;
                            }
                        }
                        else if (TryBiomeCaveRock(tx, ty, out ushort rock))
                        {
                            tileType = rock;
                            return true;
                        }
                        else
                        {
                            tileType = TileID.Stone;
                            return true;
                        }
                    }
                }
            }
            if (furnished)
                return false;
            // Surface natural valley rim hills (Depth >= 60): raise the surface
            // smoothly toward the z edges instead of a floating plank cut-off.
            if (ty < (int)Main.worldSurface + 2 && !IsSkyZone(tx, ty))
            {
                int raise = GetValleyRimRaise(tx, z);
                if (raise > 0 && !IsRoomWallTile(tx, ty)
                    && TryRimHill(tx, ty, z, raise, out tileType))
                    return true;
            }
            if (t.HasTile && inRimHill)
                return false; // rim hill only: don't trigger mounds / organic fill over Sunflowers/Trees
            // Gentle valley floor undulation (Depth >= 60, surface air only):
            // broad +1 block meadow mounds, never noisy 1-block spikes.
            if (organic && Math.Abs(z - HomeZ) >= 6 && GetValleyRimRaise(tx, z) == 0
                && !IsSkyZone(tx, ty) && !HasLiquidNeighbor(tx, ty) && !IsRoomWallTile(tx, ty) && !IsNearCaveOpening(tx, ty)
                && ty + 1 < Main.maxTilesY)
            {
                NaturalTile below = Natural3D.At(tx, ty + 1);
                if (below.HasTile && below.TileType < Main.tileSolid.Length
                    && below.TileType < Main.tileSolidTop.Length
                    && Main.tileSolid[below.TileType] && !Main.tileSolidTop[below.TileType]
                    && !IsSkyMaterial(below.TileType) && !IsStructuralTile(below.TileType)
                        && !IsLivingLeaves(below.TileType) && !IsLivingTrunk(below.TileType))
                {
                    float mound = SmoothNoise(tx * 0.05f, 0f, z * 0.05f);
                    if (mound > 0.70f)
                    {
                        tileType = below.TileType;
                        return true;
                    }
                }
            }
            if (organic && TryOrganicFill(tx, ty, z, out tileType))
                return true;
            return false;
        }

        ushort type = t.TileType;
        // Ocean dips: carve ocean sand within 3 rows of water/air above
        // when delta < 0, never punching through (two solid below).
        if (type is TileID.Sand or TileID.HardenedSand or TileID.ShellPile
            && IsOceanColumn(tx, ty) && z >= 1 && z <= Depth - 2)
        {
            int delta = OceanDelta(tx, ty, z);
            int upDist = OceanUpDist(tx, ty);
            if (delta < 0 && upDist != 0 && upDist <= -delta
                && IsSolidPlane(tx, ty + 1) && IsSolidPlane(tx, ty + 2))
                return false;
        }

        // ClosedDoor: solid only at the doorway (HomeZ +/- 1). Flanks get
        // solid jambs inside rooms; on the surface they stay open so the
        // visible door model lines up with the collision.
        if (type == TileID.ClosedDoor || type == TileID.OpenDoor)
        {
            if (Math.Abs(z - HomeZ) <= 1)
            {
                if (type == TileID.OpenDoor)
                    return false;
                tileType = type;
                return true;
            }
            if (ty >= UnderworldY && Math.Abs(z - HomeZ) > HellShellHalf)
                return false;
            // Sky houses (DiscWall / sky zone): Sunplate jambs only within
            // HomeZ ± 6, matching the Sunplate pavilion shell; air beyond.
            if (t.WallType == WallID.DiscWall || IsSkyZone(tx, ty))
            {
                if (Math.Abs(z - HomeZ) <= 6)
                {
                    tileType = TileID.Sunplate;
                    return true;
                }
                return false;
            }
            if (ty >= (int)Main.worldSurface || (t.WallType != WallID.None && !Main.wallHouse[t.WallType]))
            {
                if (TryRoomFlankType(tx, ty, out ushort jamb))
                {
                    tileType = jamb;
                    return true;
                }
            }
            return false;
        }

        // Ruined tower bricks stand only within the shell (HomeZ ± 11);
        // beyond it the volcanic cavern is open, not a 96-deep slab.
        if (ty >= UnderworldY && type is (TileID.ObsidianBrick or TileID.HellstoneBrick)
            && Math.Abs(z - HomeZ) > HellShellHalf)
            return false;

        bool isTrunk = type == TileID.LivingWood || type == TileID.LivingMahogany;
        bool isCanopy = type == TileID.LeafBlock || type == TileID.LivingMahoganyLeaves;
        if (isTrunk && Depth >= 60 && ty < (int)Main.worldSurface && Math.Abs(z - HomeZ) > 1
            && !BanksLiquid(tx, ty) && OutsideTrunk(tx, ty, z))
            return Buried(tx, ty, z, out tileType);
        if (Depth >= 60 && ty < (int)Main.worldSurface && type < TileID.Sets.Platforms.Length
            && TileID.Sets.Platforms[type] && IsTreeHollow(tx, ty) && OutsideTrunk(tx, ty, z))
            return Buried(tx, ty, z, out tileType);
        if (isCanopy && Math.Abs(z - HomeZ) > 0 && !BanksLiquid(tx, ty))
        {
            int baseAllowance = Depth >= 60
                ? 12 - (int)MathF.Floor(SmoothNoise(tx * 0.08f, ty * 0.08f, z * 0.08f) * 4f)
                : 6 - (int)MathF.Floor(SmoothNoise(tx * 0.09f, ty * 0.09f, z * 0.09f) * 3f);
            if (Math.Abs(z - HomeZ) > (int)MathF.Round(baseAllowance * LivingShape(tx, ty)))
                return false;
            if (Math.Abs(z - HomeZ) >= 4 && ReliefNoise(tx, ty, z) > 0.72f)
                return false;
        }

        if (type >= Main.tileSolid.Length || type >= Main.tileSolidTop.Length)
            return false;

        // Only solid, non-top tiles become 3D cubes on any layer, including
        // HomeZ; decorations (trees, grass, flowers, furniture) stay 2D.
        if (!Main.tileSolid[type] || Main.tileSolidTop[type])
            return false;
        // Sky shapes (cached span, ~1 scan per (tx, ty), not per z):
        // Shape B: Sunplate only within HomeZ ± 6 (13 deep pavilion).
        // Shape A: pure small clouds scattered off HomeZ, fluffy ellipse.
        // Shape C: island body as an oval centred on HomeZ.
        if (IsSkyZone(tx, ty))
        {
            if (type == TileID.Sunplate)
            {
                if (Math.Abs(z - HomeZ) > 6)
                    return false;
            }
            else
            {
                ComputeSkySpan(tx, ty, out float midX, out float halfW,
                    out bool isSmallCloud, out bool hasFeature);
                if (isSmallCloud && type is TileID.Cloud or TileID.RainCloud or TileID.SnowCloud)
                {
                    float cloudCenterZ;
                    if (hasFeature || Depth <= 32)
                    {
                        cloudCenterZ = HomeZ;
                    }
                    else
                    {
                        int cloudMargin = 16;
                        uint ch = unchecked((uint)(int)midX * 73856093u
                            ^ (uint)(ty / 12) * 19349663u ^ (uint)Main.worldID);
                        cloudCenterZ = cloudMargin
                            + (ch % (uint)Math.Max(1, Depth - 2 * cloudMargin));
                    }
                    float u = Math.Clamp((tx - midX) / Math.Max(2f, halfW), -1f, 1f);
                    float zRad = MathF.Sqrt(Math.Max(0f, 1f - u * u))
                        * Math.Clamp(halfW * 0.85f, 2.5f, 7f)
                        + (SmoothNoise(tx * 0.2f, ty * 0.2f, z * 0.2f) - 0.5f) * 2.2f;
                    if (MathF.Abs(z - cloudCenterZ) > zRad)
                        return false;
                }
                else
                {
                    float u = Math.Clamp((tx - midX) / Math.Max(6f, halfW), -1f, 1f);
                    float baseRad = Math.Clamp(halfW * 0.68f, 9f, 20f);
                    float zRad = MathF.Sqrt(Math.Max(0f, 1f - u * u)) * baseRad
                        + (SmoothNoise(tx * 0.12f, ty * 0.12f, z * 0.12f) - 0.45f) * 3.0f;
                    // Keep at least 8 deep directly under a Sunplate house.
                    for (int dy = 1; dy <= 2 && ty - dy >= 0; dy++)
                    {
                        if (Natural3D.At(tx, ty - dy).HasTile
                            && Natural3D.At(tx, ty - dy).TileType == TileID.Sunplate)
                        {
                            zRad = Math.Max(zRad, 8f);
                            break;
                        }
                    }
                    bool hasLiquid = HasLiquidNeighbor(tx, ty);
                    float limit = hasLiquid ? zRad + 1.5f : zRad;
                    if (MathF.Abs(z - HomeZ) > limit)
                        return false;
                    // Watertight Sky Lakes: rim band stays solid (skip
                    // later organic/rim handling, which is below-surface anyway).
                    if (hasLiquid && MathF.Abs(z - HomeZ) > zRad - 1.5f)
                    {
                        tileType = type;
                        return true;
                    }
                }
            }
        }
        // Surface cave archway: a natural dirt/stone ceiling over a cave
        // mouth is carved open (+1 across HomeZ +/- 8, +2 crown at
        // HomeZ +/- 5) so entrances are a tall rounded arch, not a slit.
        // Two solid blocks above are required, never punching thin roofs.
        if (ty >= (int)Main.worldSurface - 40 && ty <= (int)Main.worldSurface + 18
            && (type is TileID.Dirt or TileID.Stone or TileID.Mud
            or TileID.Sandstone or TileID.SnowBlock or TileID.IceBlock
            or TileID.Crimstone or TileID.Ebonstone or TileID.CrimsonGrass
            or TileID.CorruptGrass or TileID.HardenedSand)
            && !IsStructuralTile(type) && !HasLiquidNeighbor(tx, ty)
            && !IsLivingWall(t.WallType))
        {
            int wobble = (int)MathF.Round((SmoothNoise(tx * 0.08f, ty * 0.08f, z * 0.08f) - 0.5f) * 4f);
            bool below1 = ty + 1 < Main.maxTilesY
                && !Natural3D.At(tx, ty + 1).HasTile && HasNaturalCaveWall(tx, ty + 1);
            if (below1 && Math.Abs(z - HomeZ) <= 11 + wobble)
                return false;
            bool below2 = ty + 2 < Main.maxTilesY
                && !Natural3D.At(tx, ty + 2).HasTile && HasNaturalCaveWall(tx, ty + 2);
            if (below2 && IsSolidPlane(tx, ty + 1) && Math.Abs(z - HomeZ) <= 7 + wobble)
                return false;
            bool below3 = ty + 3 < Main.maxTilesY
                && !Natural3D.At(tx, ty + 3).HasTile && HasNaturalCaveWall(tx, ty + 3);
            if (below3 && IsSolidPlane(tx, ty + 1) && IsSolidPlane(tx, ty + 2)
                && IsSolidPlane(tx, ty - 1) && IsSolidPlane(tx, ty - 2)
                && Math.Abs(z - HomeZ) <= 4 + wobble)
                return false;
        }
        // A rim hill sitting on a surface grass tile buries it: return
        // subsurface instead of a green stripe inside the hillside.
        ushort turf = Math.Abs(z - HomeZ) >= 2 && CaveDepth3D.OreLawn(tx, ty, (int)Main.worldSurface, type, out ushort lawn) ? lawn : type;
        if ((turf is TileID.Grass or TileID.JungleGrass or TileID.CorruptGrass
            or TileID.CrimsonGrass or TileID.HallowedGrass)
            && !IsSkyZone(tx, ty) && ty < (int)Main.worldSurface + 2 && GetValleyRimRaise(tx, z) > 0
            && ty > 0 && !IsRoomWallTile(tx, ty - 1) && !InLiquid(tx, ty - 1) && BankRise(tx, ty) >= 1)
        {
            tileType = turf == TileID.JungleGrass ? TileID.Mud : TileID.Dirt;
            return true;
        }

        // Organic relief: carve cave walls, arches and surface edges on outer
        // layers. Structural tiles, living trees/canopies, ores and liquid
        // basins are exempt (watertight pools).
        if (organic && ty > (int)Main.worldSurface + 4 && !isTrunk && !isCanopy && !IsStructuralTile(type)
            && !HasLiquidNeighbor(tx, ty) && HasAirNeighborInPlane(tx, ty)
            && !HasNonHouseWallAround(tx, ty))
        {
            float strength = Math.Clamp((Math.Abs(z - HomeZ) - 2f) / 6f, 0f, 1f);
            if (ReliefNoise(tx, ty, z) > 0.65f - 0.20f * strength)
                return false;
        }

        tileType = type;
        return true;
    }

    // Depth variety, then grass on jungle and mushroom mud left open to the air.
    private static bool Deepen(int tx, int ty, int z, bool natural, out ushort tileType)
    {
        bool solid = Shape(tx, ty, z, natural, out tileType);
        var profile = new CaveDepth3D.Profile();
        return CaveDepth3D.Apply(ref profile, tx, ty, z, Depth, (int)Main.worldSurface, UnderworldY,
            TerrariumConfig.Instance?.OrganicDepth ?? true, solid, ref tileType)
            || Depth >= 60 && z != HomeZ && LivingTree(tx, ty, z, ref tileType);
    }

    private static bool LivingTree(int tx, int ty, int z, ref ushort tileType)
    {
        LivingTree3D.Column(tx, ty, out UInt128 wood, out UInt128 leaves, out ushort woodType, out ushort leafType);
        if (((wood | leaves) >> z & 1) == 0)
            return false;
        tileType = (wood >> z & 1) != 0 ? woodType : leafType;
        return true;
    }

    private static ushort MudFace(int tx, int ty, int z)
    {
        if (ty < (int)Main.worldSurface || Math.Abs(z - HomeZ) < 2)
            return TileID.Mud;
        bool Air(int x, int y, int layer) => layer >= 0 && layer < Depth && x >= 0 && x < Main.maxTilesX
            && y >= 0 && y < Main.maxTilesY && !Deepen(x, y, layer, true, out _);
        if (!(Air(tx, ty, z - 1) || Air(tx, ty, z + 1) || Air(tx - 1, ty, z) || Air(tx + 1, ty, z)
            || Air(tx, ty - 1, z) || Air(tx, ty + 1, z)))
            return TileID.Mud;
        ushort wall = Natural3D.At(tx, ty).WallType;
        if (wall == WallID.MushroomUnsafe)
            return TileID.MushroomGrass;
        for (int d = 0; d <= 8; d++)
            foreach (var (x, y) in new[] { (tx + d, ty), (tx - d, ty), (tx, ty + d), (tx, ty - d) })
                if (x >= 0 && x < Main.maxTilesX && y >= 0 && y < Main.maxTilesY && Natural3D.At(x, y) is var n
                    && n.HasTile && n.TileType is TileID.JungleGrass or TileID.MushroomGrass)
                    return n.TileType;
        return wall is WallID.JungleUnsafe or WallID.MudUnsafe ? TileID.JungleGrass : TileID.Mud;
    }

    // True when any (x, y) neighbor in the 2D plane is air: cave walls,
    // ceilings and surface edges - exactly what organic relief carves.
    private static bool HasAirNeighborInPlane(int tx, int ty)
    {
        return !IsSolidPlane(tx + 1, ty) || !IsSolidPlane(tx - 1, ty)
            || !IsSolidPlane(tx, ty + 1) || !IsSolidPlane(tx, ty - 1);
    }

    private static bool IsSolidPlane(int tx, int ty)
    {
        if (tx < 0 || tx >= Main.maxTilesX || ty < 0 || ty >= Main.maxTilesY)
            return false;
        NaturalTile t = Natural3D.At(tx, ty);
        if (!t.HasTile)
            return false;
        ushort type = t.TileType;
        return type < Main.tileSolid.Length && type < Main.tileSolidTop.Length
            && Main.tileSolid[type] && !Main.tileSolidTop[type];
    }

    // True when (tx, ty) or a cardinal neighbour carries a non-house wall:
    // organic relief must not sprout snow/ice/dirt lumps inside cabins.
    private static bool HasNonHouseWallAround(int tx, int ty)
    {
        for (int i = 0; i < 5; i++)
        {
            int nx = tx + (i == 1 ? 1 : i == 2 ? -1 : 0);
            int ny = ty + (i == 3 ? 1 : i == 4 ? -1 : 0);
            if (nx < 0 || nx >= Main.maxTilesX || ny < 0 || ny >= Main.maxTilesY)
                continue;
            ushort wall = Natural3D.At(nx, ny).WallType;
            if (IsConstructedRoomWall(wall))
                return true;
        }
        return false;
    }

    // Organic fill: an air voxel on an outer layer touching a solid edge tile
    // occasionally grows a 1-block grass/dirt/stone ledge or mound, so caves
    // narrow and widen organically and the meadow gains gentle 3D undulation.
    private static bool TryOrganicFill(int tx, int ty, int z, out ushort tileType)
    {
        tileType = 0;
        if (HasLiquidNeighbor(tx, ty))
            return false;
        // Never fill inside a cozy room interior (flanks seal the outside).
        if (IsRoomWallTile(tx, ty) && z >= RoomZMin && z <= RoomZMax)
            return false;
        if (ty >= UnderworldY && tx >= 0 && tx < Main.maxTilesX && ty >= 0 && ty < Main.maxTilesY
            && IsHellRuinedWall(Natural3D.At(tx, ty).WallType)
            && z >= HellRoomZMin && z <= HellRoomZMax)
            return false;
        if (HasNonHouseWallAround(tx, ty))
            return false;
        if (!TryEdgeSolidNeighbor(tx, ty, out ushort neighborType) || IsLivingLeaves(neighborType) || IsLivingTrunk(neighborType))
            return false;
        float strength = Math.Clamp((Math.Abs(z - HomeZ) - 2f) / 6f, 0f, 1f);
        if (ReliefNoise(tx, ty, z) > 0.12f + 0.10f * strength)
            return false;
        float mat = SmoothNoise(tx * 0.11f + 91.7f, ty * 0.11f + 47.3f, z * 0.17f + 13.1f);
        // Biome-matched: mirror the adjacent solid neighbour's material.
        // Grass only on exposed surface; below the surface use Dirt/Stone.
        if (neighborType is TileID.Grass or TileID.JungleGrass or TileID.HallowedGrass
            or TileID.CorruptGrass or TileID.CrimsonGrass or TileID.MushroomGrass)
            tileType = ty >= (int)Main.worldSurface ? neighborType
                : (mat < 0.5f ? TileID.Dirt : TileID.Stone);
        else if (neighborType is TileID.Dirt or TileID.Stone or TileID.SnowBlock
            or TileID.IceBlock or TileID.Sand or TileID.HardenedSand or TileID.Sandstone
            or TileID.Mud or TileID.Ebonstone or TileID.Crimstone or TileID.Pearlstone
            or TileID.Granite or TileID.Marble or TileID.Ash or TileID.Cloud
            or TileID.RainCloud)
            tileType = neighborType;
        else
            tileType = mat < 0.5f ? TileID.Dirt : TileID.Stone;
        return true;
    }

    private static bool TryEdgeSolidNeighbor(int tx, int ty, out ushort tileType)
    {
        tileType = 0;
        for (int i = 0; i < 4; i++)
        {
            int nx = tx + (i == 0 ? 1 : i == 1 ? -1 : 0);
            int ny = ty + (i == 2 ? 1 : i == 3 ? -1 : 0);
            if (nx < 0 || nx >= Main.maxTilesX || ny < 0 || ny >= Main.maxTilesY)
                continue;
            NaturalTile t = Natural3D.At(nx, ny);
            if (!t.HasTile)
                continue;
            ushort type = t.TileType;
            if (type >= Main.tileSolid.Length || type >= Main.tileSolidTop.Length)
                continue;
            if (!Main.tileSolid[type] || Main.tileSolidTop[type])
                continue;
            // Living trees and doors stay natural - never extruded into outer layers.
            if (type == TileID.LivingWood || type == TileID.LeafBlock
                || type == TileID.LivingMahogany || type == TileID.LivingMahoganyLeaves
                || type == TileID.ClosedDoor)
                continue;
            tileType = type;
            return true;
        }
        return false;
    }

    // Deterministic smooth value noise in [0,1], stable per world seed.
    private static float HashNoise(int x, int y, int z)
    {
        uint h = (uint)(x * 7349 + y * 9173 + z * 11717 + Main.worldID * 331);
        h ^= h >> 13;
        h *= 0x5bd1e995;
        h ^= h >> 15;
        return (h & 0xFFFF) / 65535f;
    }

    private static float SmoothNoise(float fx, float fy, float fz)
    {
        int x0 = (int)MathF.Floor(fx);
        int y0 = (int)MathF.Floor(fy);
        int z0 = (int)MathF.Floor(fz);
        float tx = fx - x0;
        float ty = fy - y0;
        float tz = fz - z0;
        tx = tx * tx * (3f - 2f * tx);
        ty = ty * ty * (3f - 2f * ty);
        tz = tz * tz * (3f - 2f * tz);
        float a = HashNoise(x0, y0, z0);
        float b = HashNoise(x0 + 1, y0, z0);
        float c = HashNoise(x0, y0 + 1, z0);
        float d = HashNoise(x0 + 1, y0 + 1, z0);
        float e = HashNoise(x0, y0, z0 + 1);
        float f = HashNoise(x0 + 1, y0, z0 + 1);
        float g = HashNoise(x0, y0 + 1, z0 + 1);
        float h = HashNoise(x0 + 1, y0 + 1, z0 + 1);
        float ab = a + (b - a) * tx;
        float cd = c + (d - c) * tx;
        float ef = e + (f - e) * tx;
        float gh = g + (h - g) * tx;
        float abc = ab + (cd - ab) * ty;
        float defgh = ef + (gh - ef) * ty;
        return abc + (defgh - abc) * tz;
    }

    // Two octaves of smooth value noise over (tx, ty, z): a broad shape plus a
    // finer detail whose z frequency is high enough that relief curves into
    // arches, terraced shelves and stalactites instead of straight Z lines.
    private static float ReliefNoise(int tx, int ty, int z)
    {
        float broad = SmoothNoise(tx * 0.17f, ty * 0.17f, z * 0.23f);
        float detail = SmoothNoise(tx * 0.43f + 37.3f, ty * 0.43f + 11.7f, z * 0.55f + 5.1f);
        return 0.62f * broad + 0.38f * detail;
    }

    public static bool IsSolid(int tx, int ty, int z)
    {
        if (z < 0 || z >= Depth || tx < 0 || tx >= Main.maxTilesX || ty < 0 || ty >= Main.maxTilesY)
            return true;

        if (TryGetTileType(tx, ty, z, out ushort type))
        {
            if (type < Main.tileSolid.Length && type < Main.tileSolidTop.Length)
                return Main.tileSolid[type] && !Main.tileSolidTop[type];
        }

        return false;
    }

    // Raw tile reader: override-aware, no solid/solidTop filtering.
    private static bool TryGetTileTypeRaw(int tx, int ty, int z, out ushort tileType)
    {
        tileType = 0;
        if (!InBounds(tx, ty, z))
            return false;

        if (Overrides.TryGetValue(Key(tx, ty, z), out ushort stored))
        {
            if (stored == 0)
                return false; // air override hides the tile
            tileType = (ushort)(stored - 1);
            return true;
        }

        var entrance = DungeonEntrance3D.At(tx, ty, Depth);
        if (entrance.Owned)
        {
            int code = entrance.Evaluate(z - HomeZ);
            if (code >= 0) return false;
            tileType = (ushort)(-code - 1);
            return true;
        }
        NaturalTile t = z == HomeZ ? NaturalTile.From(Main.tile[tx, ty]) : Natural3D.At(tx, ty);
        if (!t.HasTile)
            return false;

        tileType = t.TileType;
        return true;
    }

    // True when the voxel is a one-way platform (solidTop tile) on any layer.
    public static bool IsPlatform(int tx, int ty, int z)
        => TryGetPlatformType(tx, ty, z, out _);

    // Returns the platform tile type for a voxel; false for air, solids, non-top tiles.
    public static bool TryGetPlatformType(int tx, int ty, int z, out ushort tileType)
    {
        tileType = 0;
        if (!TryGetTileTypeRaw(tx, ty, z, out ushort type))
            return false;
        if (ty >= UnderworldY && tx >= 0 && tx < Main.maxTilesX && ty >= 0 && ty < Main.maxTilesY
            && IsHellRuinedWall(Natural3D.At(tx, ty).WallType)
            && (z < HellRoomZMin || z > HellRoomZMax))
            return false;
        if (!Overrides.ContainsKey(Key(tx, ty, z)) && Depth >= 60 && ty < (int)Main.worldSurface
            && type < TileID.Sets.Platforms.Length && TileID.Sets.Platforms[type]
            && IsTreeHollow(tx, ty) && OutsideTrunk(tx, ty, z))
            return false;
        if (type < Main.tileSolidTop.Length && Main.tileSolidTop[type]
            && !TryGetTileType(tx, ty, z, out _)) // sealed: rock or a room's wall, past the platform's end
        {
            tileType = type;
            return true;
        }
        return false;
    }
    // Mines a platform voxel (MineBlock skips solidTop tiles).
    public static bool MinePlatform(int tx, int ty, int z)
    {
        if (!TryGetPlatformType(tx, ty, z, out _))
            return false;

        Overrides[Key(tx, ty, z)] = 0;

        if (z == HomeZ && Main.tile[tx, ty].HasTile)
            WorldGen.KillTile(tx, ty, noItem: false);

        try
        {
            SoundEngine.PlaySound(SoundID.Dig);
        }
        catch
        {
            // Sound is best-effort; never break the edit.
        }

        RecordSingleEdit(tx, ty);
        return true;
    }

    // Real Terraria lighting for a tile column, floored so caves stay readable.
    public static Color GetTileLight(int tx, int ty, float minBrightness = 0.28f)
    {
        try
        {
            Color c = Lighting.GetColor(tx, ty);
            byte floor = (byte)Math.Clamp(minBrightness * 255f, 0f, 255f);
            return new Color(
                (byte)Math.Max(c.R, floor),
                (byte)Math.Max(c.G, floor),
                (byte)Math.Max(c.B, floor),
                c.A);
        }
        catch
        {
            return Color.White;
        }
    }

    // Minimal home-layer tile probe for future door/chest interaction.
    public static bool TryInteractHomeTile(int tx, int ty)
    {
        if (!InBounds(tx, ty, HomeZ))
            return false;
        return Main.tile[tx, ty].HasTile;
    }

    public static bool MineBlock(int tx, int ty, int z)
    {
        if (!InBounds(tx, ty, z))
            return false;
        if (!TryGetTileType(tx, ty, z, out _))
            return false;

        Overrides[Key(tx, ty, z)] = 0;

        if (z == HomeZ && Main.tile[tx, ty].HasTile)
            WorldGen.KillTile(tx, ty, noItem: false);

        try
        {
            SoundEngine.PlaySound(SoundID.Dig);
        }
        catch
        {
            // Sound is best-effort; never break the edit.
        }
        // Breaking into / beside a pool drains smoothly: re-trigger liquid
        // flow at HomeZ or whenever a liquid-bearing neighbour exists.
        try
        {
            if (z == HomeZ || HasLiquidNeighbor(tx, ty))
            {
                Liquid.AddWater(tx, ty);
                foreach (var (nx, ny) in new[] { (tx + 1, ty), (tx - 1, ty), (tx, ty + 1), (tx, ty - 1) })
                    if (InLiquid(nx, ny))
                        Liquid.AddWater(nx, ny);
            }
        }
        catch
        {
            // Liquid flow is best-effort; never break the edit.
        }

        RecordSingleEdit(tx, ty);
        return true;
    }

    // Raw override lookup only: true when a 3D edit (block, platform or prop)
    // was stored at this exact (tx, ty, z), regardless of solidity.
    public static bool TryGetOverride(int tx, int ty, int z, out ushort tileType)
    {
        tileType = 0;
        if (!InBounds(tx, ty, z))
            return false;
        if (!Overrides.TryGetValue(Key(tx, ty, z), out ushort stored) || stored == 0)
            return false;
        tileType = (ushort)(stored - 1);
        return true;
    }

    // Places a non-solid prop (torch, campfire, furniture) at an exact Z layer.
    // The override persists via ExportOverrides/ImportOverrides; at HomeZ it
    // also writes the vanilla 2D tile when the cell is empty.
    public static bool PlaceProp(int tx, int ty, int z, int tileType)
    {
        if (!InBounds(tx, ty, z) || tileType < 0 || tileType > ushort.MaxValue - 1)
            return false;
        if (IsSolid(tx, ty, z) || TryGetOverride(tx, ty, z, out _))
            return false;

        Overrides[Key(tx, ty, z)] = (ushort)(tileType + 1);

        if (z == HomeZ && !Main.tile[tx, ty].HasTile)
            WorldGen.PlaceTile(tx, ty, tileType, forced: true);

        try
        {
            SoundEngine.PlaySound(SoundID.Dig);
        }
        catch
        {
            // Sound is best-effort; never break the edit.
        }

        RecordSingleEdit(tx, ty);
        return true;
    }

    // Removes a non-solid prop placed by PlaceProp at an exact Z layer.
    public static bool MineOverrideProp(int tx, int ty, int z)
    {
        if (!TryGetOverride(tx, ty, z, out ushort type))
            return false;
        if (type >= Main.tileSolid.Length || type >= Main.tileSolidTop.Length)
            return false;
        if (Main.tileSolid[type] && !Main.tileSolidTop[type])
            return false;

        Overrides[Key(tx, ty, z)] = 0;

        if (z == HomeZ && Main.tile[tx, ty].HasTile)
            WorldGen.KillTile(tx, ty, noItem: false);

        try
        {
            SoundEngine.PlaySound(SoundID.Dig);
        }
        catch
        {
            // Sound is best-effort; never break the edit.
        }

        RecordSingleEdit(tx, ty);
        return true;
    }

    // Collects world positions of torch/campfire overrides within `range`
    // tiles (in the tx/ty plane) of the centre, and refreshes their vanilla
    // 2D light so caves brighten even when the prop sits on an outer Z layer.
    public static void CollectNearbyLightProps(int centerTx, int centerTy, int range, List<Vector3> outPositions)
    {
        if (outPositions == null)
            return;
        foreach (var pair in Overrides)
        {
            ushort stored = pair.Value;
            if (stored == 0)
                continue;
            ushort type = (ushort)(stored - 1);
            if (type != TileID.Torches && type != TileID.Campfire)
                continue;
            int tx = (int)(pair.Key / TxStride);
            long rem = pair.Key % TxStride;
            int ty = (int)(rem / TyStride);
            int z = (int)(rem % TyStride);
            int dx = tx - centerTx;
            int dy = ty - centerTy;
            if (dx * dx + dy * dy > range * range)
                continue;
            outPositions.Add(new Vector3(tx + 0.5f, -(ty + 0.5f), z + 0.5f));
            try
            {
                Lighting.AddLight(tx, ty, 0.95f, 0.78f, 0.52f);
            }
            catch
            {
                // Lighting is best-effort; the position list still feeds Warm().
            }
        }
    }

    // Carves a spherical crater of radius `radius` centred on (cx, cy, cz),
    // returning the number of voxels carved. Unbreakable tiles and tiles
    // directly supporting a chest are protected; HomeZ voxels go through
    // WorldGen.KillTile after snapshotting the other layers.
    public static int CarveSphereCrater(int cx, int cy, int cz, float radius)
    {
        if (radius <= 0f)
            return 0;
        int r = (int)Math.Ceiling(radius);
        float r2 = radius * radius;
        int carved = 0;
        for (int tx = cx - r; tx <= cx + r; tx++)
        {
            for (int ty = cy - r; ty <= cy + r; ty++)
            {
                for (int z = cz - r; z <= cz + r; z++)
                {
                    int dx = tx - cx;
                    int dy = ty - cy;
                    int dz = z - cz;
                    if (dx * dx + dy * dy + dz * dz > r2)
                        continue;
                    if (!InBounds(tx, ty, z))
                        continue;
                    if (!TryGetTileType(tx, ty, z, out ushort type) && !TryGetPlatformType(tx, ty, z, out type))
                        continue;
                    // Vanilla's rule for bombs (Projectile.CanExplodeTile), asked of the block at this depth.
                    if (Main.tileDungeon[type] || TileID.Sets.BasicChest[type] || TileID.Sets.BasicDresser[type]
                        || type is TileID.DemonAltar or TileID.LihzahrdBrick or TileID.LihzahrdAltar or TileID.ShadowOrbs
                            or TileID.Cobalt or TileID.Mythril or TileID.Adamantite or TileID.Palladium or TileID.Orichalcum
                            or TileID.Titanium or TileID.Chlorophyte or TileID.DisplayDoll or TileID.HatRack
                        || !Main.hardMode && type is TileID.Meteorite or TileID.Hellstone)
                        continue;
                    if (z == HomeZ && Main.tile[tx, ty].HasTile && Main.tile[tx, ty - 1].HasTile
                        && Main.tile[tx, ty - 1].TileType is TileID.Containers or TileID.Containers2)
                        continue;
                    if (z == HomeZ && Main.tile[tx, ty].HasTile)
                    {
                        Overrides[Key(tx, ty, z)] = 0;
                        WorldGen.KillTile(tx, ty, noItem: false);
                    }
                    else if (TryGetTileType(tx, ty, z, out _) || TryGetPlatformType(tx, ty, z, out _))
                    {
                        Overrides[Key(tx, ty, z)] = 0;
                    }
                    try
                    {
                        if (HasLiquidNeighbor(tx, ty))
                            Liquid.AddWater(tx, ty);
                    }
                    catch
                    {
                        // Liquid flow is best-effort; never break the carve.
                    }
                    carved++;
                }
            }
        }
        if (carved > 0)
        {
            NotifyExternalTileEdits(cx - r, cy - r, cx + r, cy + r);
        }
        return carved;
    }

    public static bool PlaceBlock(int tx, int ty, int z, int tileType)
    {
        if (!InBounds(tx, ty, z) || tileType < 0 || tileType > ushort.MaxValue - 1)
            return false;
        if (TryGetTileType(tx, ty, z, out _))
            return false;

        Overrides[Key(tx, ty, z)] = (ushort)(tileType + 1);

        if (z == HomeZ && !Main.tile[tx, ty].HasTile)
        {
            WorldGen.PlaceTile(tx, ty, tileType, forced: true);
            WorldGen.SquareTileFrame(tx, ty);
        }

        try
        {
            SoundEngine.PlaySound(SoundID.Dig);
        }
        catch
        {
            // Sound is best-effort; never break the edit.
        }

        RecordSingleEdit(tx, ty);
        return true;
    }
}
