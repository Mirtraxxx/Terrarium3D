using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Terraria;
using Terraria.Audio;
using Terraria.ID;
using Terraria.ObjectData;
using Microsoft.Xna.Framework;

namespace Terrarium3D;

public static class World3D
{
    // Key packing: tx * (65536 * 256) + ty * 256 + z.
    // tx < 10000, ty < 4000, z <= 255, so fields never overlap (TyStride = 256).
    private const long TyStride = 256L;
    private const long TxStride = 65536L * 256L;

    // Every write goes through SetOverride, which keeps the two indexes current.
    private static readonly Dictionary<long, ushort> Overrides = new();
    private static readonly HashSet<long> OverrideColumns = new(); // key >> 8
    private static readonly HashSet<long> LightProps = new();      // torch/campfire keys
    internal static bool HasLightProps => LightProps.Count > 0;

    private static bool IsLightPropTile(ushort type) => type is TileID.Torches or TileID.Campfire
        or TileID.Candles or TileID.WaterCandle or TileID.PeaceCandle or TileID.ShadowCandle
        or TileID.HangingLanterns or TileID.Chandeliers or TileID.Candelabras or TileID.Lamps;

    private static void SetOverride(long key, ushort stored)
    {
        Overrides[key] = stored;
        OverrideColumns.Add(key >> 8);
        if (stored > 0 && IsLightPropTile((ushort)(stored - 1)))
            LightProps.Add(key);
        else if (LightProps.Count > 0)
            LightProps.Remove(key);
    }

    private static void ClearOverrides()
    {
        Overrides.Clear();
        OverrideColumns.Clear();
        LightProps.Clear();
    }

    // How far one changed Main.tile cell (tile, wall or liquid) can change what
    // TryGetTileType / FillVoxels return, in tiles, on every z layer. An
    // EditRegion lists only the edited tiles: consumers widen it by these.
    // "Up" = affected voxels with a smaller ty than the changed cell,
    // "Down" = larger ty. Overrides only ever affect their own voxel.
    //   X 5:    the ground beside the middle of a Living Tree's 9-wide root
    //   Up 12:  a valley rim hill takes the ground up to 10 rows below it, and
    //           banks against water up to 2 rows under that ground
    //   Down 4: IsNearCaveOpening / TryBiomeCaveRock read 4 rows up
    public const int InfluenceX = 5;
    public const int InfluenceUp = 12;
    public const int InfluenceDown = 4;
    // Voxels in the sky zone (IsSkyZone) scan the whole island/cloud span, so
    // use these whenever the widened region reaches a row
    // ty < max(40, spawnTileY - 55, worldSurface - 25).
    public const int SkyInfluenceX = 45;    // ComputeSkySpan
    public const int SkyInfluenceUp = 10;   // SkyColumnHasSolid reads ty +/- 10
    public const int SkyInfluenceDown = 10;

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

    // The layer that is the 2D map at this tile: HomeZ, or off it where round land winds.
    // What the vanilla map does at a tile happens there. An object of several tiles is on
    // the layer of its top-left one: see HomeOf.
    public static int Home(int tx, int ty) => Home(tx, ty, Depth, (int)Main.worldSurface);
    private static int Home(int tx, int ty, int depth, int surface) => depth / 2 + Relief3D.Drift(tx, ty, depth, surface);

    // The middle of that layer at a vanilla position in pixels.
    public static float HomeZAt(Vector2 position)
        => Home((int)MathF.Floor(position.X / 16f), (int)MathF.Floor(position.Y / 16f)) + 0.5f;

    // The layer of the whole object standing at a tile; an open door is on its hinge's.
    public static int HomeOf(int tx, int ty)
    {
        if (HomesAreLevel(tx, ty) || tx < 0 || tx >= Main.maxTilesX || ty < 0 || ty >= Main.maxTilesY)
            return Home(tx, ty);
        Tile t = Main.tile[tx, ty];
        if (t.HasTile && t.TileType < Main.tileFrameImportant.Length && Main.tileFrameImportant[t.TileType]
            && TileObjectData.GetTileData(t) is { } data)
        {
            tx -= t.TileFrameX % data.CoordinateFullWidth / 18;
            ty -= t.TileFrameY % data.CoordinateFullHeight / 18;
            if (t.TileType == TileID.OpenDoor && t.TileFrameX % 72 >= 36)
                tx++;
        }
        return Home(tx, ty);
    }

    private static bool HomesAreLevel(int tx, int ty)
    {
        int home = Home(tx, ty);
        return home == Home(tx - 5, ty - 5) && home == Home(tx + 5, ty + 5) && home == Home(tx - 5, ty + 5) && home == Home(tx + 5, ty - 5);
    }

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
    // to the rock layer. Real oceans run 30-55 tiles below worldSurface,
    // so this must not stop near the surface.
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
    // (tx, z), scaled to [-3, +4], tapered smoothly over fromHome 2..6 so
    // HomeZ +/- 1 is strictly 0 and there is no cliff next to HomeZ.
    // Positive raises sandbars / shoreline, negative carves dips.
    internal static int OceanDeltaValue(int tx, int z, int homeZ)
    {
        int fromHome = Math.Abs(z - homeZ);
        if (fromHome < 2)
            return 0;
        float taper = Math.Clamp((fromHome - 2f) / 4f, 0f, 1f);
        taper = taper * taper * (3f - 2f * taper);
        float broad = SmoothNoise(tx * 0.035f, 0f, z * 0.045f);
        float detail = SmoothNoise(tx * 0.11f, 0f, z * 0.10f);
        // Contrast-expand: at fy=0 the noise only samples a few lattice
        // hashes, so unexpanded values cluster near 0.5.
        float n = Math.Clamp((0.62f * broad + 0.38f * detail - 0.5f) * 2f + 0.5f, 0f, 1f);
        float raw = -3f + 7f * n;
        return (int)MathF.Round(raw * taper);
    }

    private static bool IsHellRuinedWall(ushort w)
        => w is WallID.ObsidianBrick or WallID.ObsidianBrickUnsafe
            or WallID.HellstoneBrick or WallID.HellstoneBrickUnsafe;
    // Sky zone: well above the ground surface (floating islands / sky clouds).
    // Depth >= 60 + high altitude over open air, or a sky-island material well
    // above the surface. Allocation-free, O(1).
    internal static bool IsSkyMaterial(ushort type)
        => type is TileID.Cloud or TileID.RainCloud or TileID.SnowCloud or TileID.Sunplate;

    private static bool IsSkyZone(int depth, int tx, int ty)
    {
        if (depth >= 60 && Natural3D.AboveGround(tx, ty))
            return true;
        if (tx >= 0 && tx < Main.maxTilesX && ty >= 0 && ty < Main.maxTilesY
            && ty < (int)Main.worldSurface - 25 && Natural3D.At(tx, ty).HasTile
            && IsSkyMaterial(Natural3D.At(tx, ty).TileType))
            return true;
        return false;
    }

    // One-slot per-thread (tx, ty) cache for the sky-island horizontal span.
    private static int _skySpanEpoch = 1;
    internal static void ForgetSkySpan() => Interlocked.Increment(ref _skySpanEpoch);
    [ThreadStatic] private static (int Epoch, int Tx, int Ty, float MidX, float HalfW, bool SmallCloud, bool HasFeature) _skySpan;

    // While FillVoxels runs, neighbouring columns share these answers:
    // 0 unknown, 1 no, 2 yes, for x in [_skyMemoX, _skyMemoX + _skyMemoW).
    private static byte[] _skyMemo = Array.Empty<byte>();
    private static int _skyMemoX, _skyMemoY, _skyMemoW, _skyMemoH;

    private static bool SkyColumnHasSolid(int x, int ty)
    {
        int mx = x - _skyMemoX, my = ty - _skyMemoY;
        if ((uint)mx >= (uint)_skyMemoW || (uint)my >= (uint)_skyMemoH)
            return ScanSkyColumn(x, ty);
        int idx = my * _skyMemoW + mx;
        byte memo = Volatile.Read(ref _skyMemo[idx]);
        if (memo == 0)
        {
            memo = ScanSkyColumn(x, ty) ? (byte)2 : (byte)1;
            Volatile.Write(ref _skyMemo[idx], memo);
        }
        return memo == 2;
    }

    private static bool ScanSkyColumn(int x, int ty)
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
        int epoch = Volatile.Read(ref _skySpanEpoch);
        if (_skySpan.Epoch == epoch && _skySpan.Tx == tx && _skySpan.Ty == ty)
        {
            midX = _skySpan.MidX;
            halfW = _skySpan.HalfW;
            isSmallCloud = _skySpan.SmallCloud;
            hasFeature = _skySpan.HasFeature;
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
        _skySpan = (epoch, tx, ty, midX, halfW, isSmallCloud, hasFeature);
    }

    // Surface valley rim: smooth hill rising toward the z edges when Depth >= 60.
    // 0 at edgeDist >= 10, rising to ~5..9 blocks at edgeDist = 0.
    public static int GetValleyRimRaise(int tx, int z)
        => ValleyRimRaise(Depth, tx, z);

    internal static int ValleyRimRaise(int depth, int tx, int z)
    {
        // The round land goes on beyond the glass instead of closing the world off.
        if (depth < 60 || Relief3D.Shape != LandShape.Stretched)
            return 0;
        int edgeDist = Math.Min(z, depth - 1 - z);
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

    // The open layers of the room this walled tile is in: Hell's towers are far deeper than houses.
    internal static (int Min, int Max) RoomSpan(int tx, int ty)
    {
        if (ty >= UnderworldY && IsHellRuinedWall(Natural3D.At(tx, ty).WallType))
            return (HellRoomZMin, HellRoomZMax);
        int off = Home(tx, ty) - HomeZ;
        return (Math.Max(1, RoomZMin + off), Math.Min(Depth - 2, RoomZMax + off));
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
            for (int dir = 0; dir < 4; dir++)
            {
                int nx = tx + (dir == 0 ? d : dir == 1 ? -d : 0);
                int ny = ty + (dir == 2 ? d : dir == 3 ? -d : 0);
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

    // Whether a rim hill may stand `rise` rows above the ground on row `ground`.
    // It steps down two rows a tile to water and to a cave mouth, so land meets a
    // bank or an opening instead of ending in a wall. Only obstacles that near
    // can forbid it: at most InfluenceX tiles to each side.
    private static bool BankAllows(int tx, int ground, int rise)
    {
        int reach = Math.Min(InfluenceX, (rise + 1) / 2);
        for (int dx = -reach; dx <= reach; dx++)
        {
            int x = tx + dx, away = Math.Abs(dx);
            if (2 * (away - 1) < rise && IsCaveMouth(x, ground))
                return false;
            if (away > 0 && TryWaterLine(x, ground, out int water) && 2 * away + ground - water < rise)
                return false;
        }
        return true;
    }

    // Natural-walled air just above the ground with rock over it, near the surface.
    private static bool IsCaveMouth(int x, int ground)
    {
        if (ground < (int)Main.worldSurface - 45 || ground > (int)Main.worldSurface + 16)
            return false;
        for (int y = ground - 3; y < ground; y++)
            if (y >= 0 && HasNaturalCaveWall(x, y) && !Natural3D.At(x, y).HasTile
                && (IsSolidPlane(x, y - 1) || IsSolidPlane(x, y - 2)))
                return true;
        return false;
    }

    // The row where open-topped water starts, at about the level of this ground.
    private static bool TryWaterLine(int x, int ground, out int water)
    {
        for (water = Math.Max(1, ground - 4); water <= ground + 2; water++)
            if (NaturalLiquid(x, water) && !IsSolidPlane(x, water) && !IsSolidPlane(x, water - 1))
                return true;
        return false;
    }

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
    // As the voxel rules see it: the liquid the world had, wherever it is now.
    private static bool NaturalWet(int tx, int ty)
        => NaturalLiquid(tx, ty) || NaturalLiquid(tx + 1, ty) || NaturalLiquid(tx - 1, ty)
            || NaturalLiquid(tx, ty + 1) || NaturalLiquid(tx, ty - 1);

    private static bool NaturalLiquid(int tx, int ty)
        => tx >= 0 && tx < Main.maxTilesX && ty >= 0 && ty < Main.maxTilesY && Natural3D.At(tx, ty).LiquidAmount > 0;

    public static bool HasLiquidNeighbor(int tx, int ty)
    {
        if (InLiquid(tx, ty)) return true;
        return InLiquid(tx + 1, ty) || InLiquid(tx - 1, ty)
            || InLiquid(tx, ty + 1) || InLiquid(tx, ty - 1);
    }
    private static bool InLiquid(int tx, int ty)
        => tx >= 0 && tx < Main.maxTilesX && ty >= 0 && ty < Main.maxTilesY
            && Main.tile[tx, ty].LiquidAmount > 0;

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

    // Inclusive rectangle of the tiles one edit changed (any z layer). Voxels
    // around it can change too: widen it by the Influence constants above.
    // Background: only materials changed, so it can wait for the frame budget.
    public readonly record struct EditRegion(int MinTx, int MinTy, int MaxTx, int MaxTy, bool Background = false, bool OverrideOnly = false, int OverrideZ = -1, ushort OverrideValue = 0);

    // Version without the background edits.
    public static int UrgentVersion { get; private set; }

    public static void NotifyBackgroundEdits(int minTx, int minTy, int maxTx, int maxTy)
    {
        RecordRegion(new EditRegion(minTx, minTy, maxTx, maxTy, true));
        LastEditSingleTile = false;
    }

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
        if (!region.OverrideOnly)
            ForgetSkySpan();
        Version++;
        if (!region.Background && !region.OverrideOnly)
            UrgentVersion++;
        if (EditLog.Count >= MaxEditLog)
        {
            _editLogStart = EditLog[MaxEditLog / 2 - 1].Version;
            EditLog.RemoveRange(0, MaxEditLog / 2);
        }
        EditLog.Add((Version, region));
    }

    internal static void NotifyReshaped() => RecordWorldChange();

    private static void RecordWorldChange()
    {
        ForgetSkySpan();
        LastEditSingleTile = false;
        Version++;
        UrgentVersion++;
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

    // Off-HomeZ override change: only that single voxel changed (Main.tile,
    // props, sky spans, and 2D light are untouched).
    private static void RecordOverrideEdit(int tx, int ty, int z, ushort value)
    {
        RecordRegion(new EditRegion(tx, ty, tx, ty, OverrideOnly: true, OverrideZ: z, OverrideValue: value));
    }

    private static readonly int EnvFillThreads = int.TryParse(
        Environment.GetEnvironmentVariable("TERRARIUM3D_FILL_THREADS"), out int n) && n > 0 ? n : 0;
    private static readonly ParallelOptions FillParallelOptions = new() { MaxDegreeOfParallelism = EnvFillThreads > 0 ? EnvFillThreads : Math.Clamp(Environment.ProcessorCount, 1, 9) };

    private readonly record struct BoxContext(
        bool HasRimRaise, bool HasSkyIsland, bool HasHive, bool HasCrimson,
        bool HasLivingTree, bool HasRelief, bool HasDrift, Relief3D.Plan ReliefPlan);

    // Fills cells[((ty - minTy) * width + (tx - minTx)) * Depth + z] with
    // 0 for empty, else type + 1, where type is what TryGetTileType returns,
    // falling back to TryGetPlatformType. Out-of-world cells are 0.
    public static void FillVoxels(int minTx, int minTy, int width, int height, ushort[] cells)
        => FillVoxelsCore(minTx, minTy, width, height, cells, paintGrass: true);

    // Solidity-only fill for callers like Liquid3D that do not care whether mud wears grass.
    internal static void FillSolidityVoxels(int minTx, int minTy, int width, int height, ushort[] cells)
        => FillVoxelsCore(minTx, minTy, width, height, cells, paintGrass: false);

    private static void FillVoxelsCore(int minTx, int minTy, int width, int height, ushort[] cells, bool paintGrass)
    {
        if (width <= 0 || height <= 0)
            return;
        Env e = ReadEnv();
        int depth = e.Depth;
        Array.Clear(cells, 0, width * height * depth);
        int x0 = Math.Max(minTx, 0), x1 = Math.Min(minTx + width, Main.maxTilesX);
        int y0 = Math.Max(minTy, 0), y1 = Math.Min(minTy + height, Main.maxTilesY);
        if (x0 >= x1 || y0 >= y1)
            return;

        Natural3D.Ensure();

        // Values that depend only on (tx, z), shared by every row, computed only when reachable.
        int slots = width * depth;
        bool hasRimRaise = depth >= 60 && Relief3D.Shape == LandShape.Stretched;
        if (_mound.Length < slots)
            _mound = new float[slots];
        if (_moundReady.Length < width)
            _moundReady = new bool[width];
        Array.Clear(_moundReady, 0, width);

        if (hasRimRaise)
        {
            if (_raise.Length < slots)
                _raise = new int[slots];
            int rimLo = Math.Min(10, depth), rimHi = Math.Max(rimLo, depth - 10);
            for (int tx = x0; tx < x1; tx++)
            {
                int rowBase = (tx - minTx) * depth;
                for (int z = 0; z < rimLo; z++) _raise[rowBase + z] = ValleyRimRaise(depth, tx, z);
                for (int z = rimHi; z < depth; z++) _raise[rowBase + z] = ValleyRimRaise(depth, tx, z);
            }
        }

        int beach = Math.Min(380, Main.maxTilesX / 6);
        bool hasOceanBand = depth >= 60 && e.Organic && y0 < e.RockLayer && y1 > 40
            && (x0 < beach || x1 > Main.maxTilesX - beach);
        if (hasOceanBand)
        {
            if (_oceanDelta.Length < slots)
                _oceanDelta = new int[slots];
            for (int tx = x0; tx < x1; tx++)
            {
                if (tx >= beach && tx < Main.maxTilesX - beach)
                    continue;
                int rowBase = (tx - minTx) * depth;
                for (int z = 0; z < depth; z++)
                    _oceanDelta[rowBase + z] = OceanDeltaValue(tx, z, depth / 2);
            }
        }

        // Pre-build every lazy index on the main thread before filling columns.
        bool hasEntrance = DungeonEntrance3D.OverlapsBox(x0, y0, x1, y1, depth);
        bool hasSkyIsland = depth >= 60 && SkyIsland3D.OverlapsBox(x0, y0, x1, y1);
        bool hasHive = depth >= 60 && Beehive3D.OverlapsBox(x0, y0, x1, y1, depth);
        bool hasCrimson = depth >= 60 && e.Organic && CrimsonVeins3D.OverlapsBox(x0, y0, x1, y1, depth, e.Surface, e.Underworld);
        bool hasLivingTree = depth >= 60 && LivingTree3D.OverlapsBox(x0, y0, x1, y1, depth);
        Relief3D.Plan reliefPlan = Relief3D.GetPlan(depth, e.Surface);
        bool hasRelief = reliefPlan != null && e.Organic && y0 < e.Surface + 2;
        bool hasDrift = Relief3D.Shape == LandShape.Round && depth >= 60
            && (y0 < e.Surface - Relief3D.Widen || CrimsonVeins3D.OverlapsDriftBox(x0, y0, x1, y1, depth, e.Surface, e.Underworld));
        bool hasOverrides = OverrideColumns.Count > 0;
        var box = new BoxContext(hasRimRaise, hasSkyIsland, hasHive, hasCrimson, hasLivingTree, hasRelief, hasDrift, reliefPlan);

        bool hasSkyBand = y0 < Math.Max(Math.Max(40, Main.spawnTileY - 55), e.Surface - 25);
        if (hasSkyBand || hasSkyIsland)
            Natural3D.EnsureGroundTop();
        if (hasSkyBand)
        {
            int memoW = x1 - x0 + 2 * SkyInfluenceX, memoH = y1 - y0;
            if (_skyMemo.Length < memoW * memoH)
                _skyMemo = new byte[memoW * memoH];
            Array.Clear(_skyMemo, 0, memoW * memoH);
            _skyMemoX = x0 - SkyInfluenceX;
            _skyMemoY = y0;
            _skyMemoW = memoW;
            _skyMemoH = memoH;
        }
        else
            _skyMemoW = 0;
        // A span cached before this call may predate an unreported tile change.
        ForgetSkySpan();
        try
        {
            int workers = FillParallelOptions.MaxDegreeOfParallelism;
            if (workers <= 1 || x1 - x0 <= 1 || (x1 - x0) * (y1 - y0) < 32)
                FillColumnsRange(in e, in box, minTx, minTy, width, cells, x0, x1, y0, y1, hasEntrance, hasOverrides);
            else
                Parallel.For(x0, x1, FillParallelOptions, tx =>
                    FillColumnsRange(in e, in box, minTx, minTy, width, cells, tx, tx + 1, y0, y1, hasEntrance, hasOverrides));
        }
        finally
        {
            _skyMemoW = 0; // tiles may change before the next call
        }
        if (paintGrass)
            GrassCells(e, minTx, minTy, width, height, cells, x0, x1, y0, y1);
        ConvertCells(e, minTx, minTy, width, cells, x0, x1, y0, y1);
    }

    private static void FillColumnsRange(in Env e, in BoxContext box, int minTx, int minTy, int width, ushort[] cells,
        int xStart, int xEnd, int y0, int y1, bool hasEntrance, bool hasOverrides)
    {
        int depth = e.Depth;
        for (int tx = xStart; tx < xEnd; tx++)
        {
            int colIdx = tx - minTx;
            LivingTree3D.Tree[] treeStrip = box.HasLivingTree ? LivingTree3D.StripBuilt(tx) : null;
            if (treeStrip != null && treeStrip.Length == 0)
                treeStrip = null;
            for (int ty = y0; ty < y1; ty++)
            {
                int i = ((ty - minTy) * width + colIdx) * depth;
                bool edited = hasOverrides && OverrideColumns.Contains(Key(tx, ty, 0) >> 8);
                if (hasEntrance)
                {
                    var entrance = DungeonEntrance3D.At(tx, ty, depth);
                    if (entrance.Owned)
                    {
                        for (int z = 0; z < depth; z++)
                            cells[i + z] = edited && Overrides.TryGetValue(Key(tx, ty, z), out ushort edit)
                                ? OverrideVoxel(edit) : entrance.Voxel(z - e.HomeZ);
                        continue;
                    }
                }
                var column = new Column(tx, ty, in e, in box, colIdx, treeStrip);
                if (!column.TryFillUniform(e, cells.AsSpan(i, depth)))
                    for (int z = 0; z < depth; z++)
                        cells[i + z] = column.Voxel(e, z);
                if (edited)
                {
                    long baseKey = Key(tx, ty, 0);
                    for (int z = 0; z < depth; z++)
                        if (Overrides.TryGetValue(baseKey + z, out ushort stored))
                            cells[i + z] = OverrideVoxel(stored);
                }
            }
        }
    }

    // Spread3D's materials over a filled region. Platforms are in no conversion.
    private static void ConvertCells(in Env e, int minTx, int minTy, int width, ushort[] cells,
        int x0, int x1, int y0, int y1)
    {
        if (!Spread3D.HasMarks)
            return;
        bool hasOverrides = OverrideColumns.Count > 0;
        for (int ty = y0; ty < y1; ty++)
            for (int tx = x0; tx < x1; tx++)
            {
                if (!Spread3D.Marked(tx, ty, out ushort[] table))
                    continue;
                int i = ((ty - minTy) * width + (tx - minTx)) * e.Depth;
                bool edited = hasOverrides && OverrideColumns.Contains(Key(tx, ty, 0) >> 8);
                int home = Home(tx, ty);
                for (int z = 0; z < e.Depth; z++)
                {
                    int voxel = cells[i + z] - 1;
                    if (voxel < 0 || z == home || edited && Overrides.ContainsKey(Key(tx, ty, z)))
                        continue;
                    cells[i + z] = (ushort)((table != null ? table[voxel]
                        : Spread3D.Apply(tx, ty, z, (ushort)voxel)) + 1);
                }
            }
    }

    private static int[] _raise = Array.Empty<int>();
    private static float[] _mound = Array.Empty<float>();
    private static bool[] _moundReady = Array.Empty<bool>();
    private static int[] _oceanDelta = Array.Empty<int>();

    // What a stored override looks like as a voxel: a solid or a platform
    // (type + 1); air and non-solid props are 0.
    private static ushort OverrideVoxel(ushort stored)
    {
        if (stored == 0)
            return 0;
        int type = stored - 1;
        if (type >= Main.tileSolidTop.Length)
            return 0;
        return Main.tileSolidTop[type] || (type < Main.tileSolid.Length && Main.tileSolid[type])
            ? stored : (ushort)0;
    }

    // Config- and world-derived values, read once per public call so a config
    // change takes effect on the next call.
    private readonly struct Env
    {
        public readonly int Depth, HomeZ, RoomZMin, RoomZMax, Surface, Underworld, RockLayer;
        public readonly bool Organic;

        // The same rules around another layer.
        public Env(in Env e, int home)
        {
            this = e;
            HomeZ = home;
            RoomZMin = Math.Max(1, home + e.RoomZMin - e.HomeZ);
            RoomZMax = Math.Min(Depth - 2, home + e.RoomZMax - e.HomeZ);
        }

        public Env(int depth, int roomDepth, bool organic)
        {
            Depth = depth;
            HomeZ = depth / 2;
            RoomZMin = Math.Max(1, HomeZ - roomDepth / 2);
            RoomZMax = Math.Min(depth - 2, RoomZMin + roomDepth - 1);
            Surface = (int)Main.worldSurface;
            Underworld = UnderworldY;
            int rock = (int)Main.rockLayer;
            RockLayer = rock > Surface ? rock : Surface + 40;
            Organic = organic;
        }

        public int UndergroundZMin => Math.Max(1, HomeZ - UndergroundHalfSpan);
        public int UndergroundZMax => Math.Min(Depth - 2, HomeZ + UndergroundHalfSpan);
        public int HellZMin => Math.Max(1, HomeZ - Math.Min(HellHalfSpan, Depth / 2 - 2));
        public int HellZMax => Math.Min(Depth - 2, HomeZ + Math.Min(HellHalfSpan, Depth / 2 - 2));
        public int HellRoomZMin => Math.Max(1, HomeZ - Math.Min(HellRoomHalfSpan, Depth / 2 - 2));
        public int HellRoomZMax => Math.Min(Depth - 2, HomeZ + Math.Min(HellRoomHalfSpan, Depth / 2 - 2));
        public int HellShellHalf => Math.Min(HellRoomHalfSpan, Depth / 2 - 2) + 1;
    }

    private static Env ReadEnv()
        => new(Depth, RoomDepth, TerrariumConfig.Instance?.OrganicDepth ?? true);

    public static void Reset()
    {
        DungeonEntrance3D.Reset();
        SkyIsland3D.Reset();
        Beehive3D.Reset();
        CrimsonVeins3D.Reset();
        ClearOverrides();
        ActuatedVoxels.Clear();
        Natural3D.Reset();
        Spread3D.Reset();
        LiquidFlow3D.Reset();
        FallingBlocks3D.Reset();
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
        ClearOverrides();
        int n = Math.Min(Math.Min(xs.Length, ys.Length), Math.Min(zs.Length, vals.Length));
        for (int i = 0; i < n; i++)
        {
            if (InBounds(xs[i], ys[i], zs[i]))
                SetOverride(Key(xs[i], ys[i], zs[i]), vals[i]);
        }
        RecordWorldChange();
    }

    public static bool InBounds(int tx, int ty, int z)
        => tx >= 0 && tx < Main.maxTilesX && ty >= 0 && ty < Main.maxTilesY && z >= 0 && z < Depth;

    private static long Key(int tx, int ty, int z) => (long)tx * TxStride + (long)ty * TyStride + z;


    public static float GetPropZ(int tx, int ty, ushort tileType)
        => GetPropZ(tx, ty, tileType, out _);

    // Everything vanilla fells with an axe and grows from one root tile.
    public static bool IsTree(ushort type) => type is TileID.PalmTree or TileID.Cactus
        || (type < TileID.Sets.IsATreeTrunk.Length && TileID.Sets.IsATreeTrunk[type]);

    // Palm tiles keep their sideways lean, in pixels, in TileFrameY.
    public static float TreeLean(int tx, int ty)
        => Main.tile[tx, ty].TileType == TileID.PalmTree ? Main.tile[tx, ty].TileFrameY / 16f : 0f;

    // One z for the whole tree: the scattered layer, or the nearest one towards
    // HomeZ where the root has ground and the trunk is not inside rock.
    // The trunk column a tree tile belongs to: branches and roots stand beside it,
    // and vanilla's frame says on which side.
    internal static int TreeColumn(int tx, int ty)
    {
        int frameX = Main.tile[tx, ty].TileFrameX, frameY = Main.tile[tx, ty].TileFrameY;
        if ((frameX == 66 && frameY <= 45) || (frameX == 44 && frameY >= 132))
            return tx + 1;
        if ((frameX == 88 && frameY is >= 66 and <= 110) || (frameX == 66 && frameY >= 198)
            || (frameX == 22 && frameY is >= 132 and < 198))
            return tx - 1;
        return tx;
    }

    // The stem a branch, root or cactus arm hangs off, else the tile's own column.
    internal static int StemColumn(int tx, int ty)
    {
        Tile tile = Main.tile[tx, ty];
        if (tile.TileType == TileID.Cactus)
            return (tile.TileFrameX, tile.TileFrameY) switch
            {
                (54, _) or (108, 36) => tx + 1,
                (36, _) or (108, 18) => tx - 1,
                _ => tx
            };
        return TileID.Sets.IsATreeTrunk[tile.TileType] ? TreeColumn(tx, ty) : tx;
    }

    private static float GetTreeZ(int tx, int ty, ushort tileType)
    {
        bool Trunk(int x, int y) => InBounds(x, y, HomeZ) && Main.tile[x, y].HasTile && Main.tile[x, y].TileType == tileType;
        int rootTx = tx;
        if (tileType == TileID.Cactus)
        {
            // Arms hang off the stem, which is the only column reaching the ground.
            int y = ty;
            while (Trunk(tx, y + 1)) y++;
            if (!IsLivePlane(tx, y + 1))
                for (int up = y; Trunk(tx, up) && rootTx == tx; up--)
                    rootTx = Trunk(tx - 1, up) ? tx - 1 : Trunk(tx + 1, up) ? tx + 1 : tx;
        }
        else if (tileType != TileID.PalmTree)
            rootTx = TreeColumn(tx, ty);
        int groundY = ty;
        while (groundY < Main.maxTilesY && !IsLivePlane(rootTx, groundY))
            groundY++;
        int home = Home(rootTx, ty);
        if (groundY >= Main.maxTilesY)
            return home + 0.5f;

        uint h = unchecked((uint)((rootTx * 73856093) ^ (Main.worldID * 19349663)));
        h ^= h >> 13;
        h *= 0x5bd1e995u;
        h ^= h >> 15;
        bool Valid(int z) => IsSolid(rootTx, groundY, z) && !IsSolid(rootTx, groundY - 1, z) && !IsSolid(rootTx, groundY - 4, z);
        PropSpan(rootTx, groundY, out int lo, out int hi);
        return ProbeProp(h, lo, hi, home, Valid, out int found) ? found + 0.5f : home + 0.5f;
    }

    // The layers a tree or decoration may stand on: all but 12 at each edge, or
    // the island's own depth in the sky.
    private static void PropSpan(int tx, int ty, out int lo, out int hi)
    {
        if (IsSkyZone(Depth, tx, ty))
        {
            lo = Math.Max(0, HomeZ - 10);
            hi = Math.Min(Depth - 1, HomeZ + 10);
            return;
        }
        lo = Depth >= 60 ? 12 : 3;
        hi = Depth - 1 - lo;
    }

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

    // Passive decorations scatter over the depth. Each object, read from its
    // tile frames, gets one z: its tiles stay together and its neighbours of the
    // same type do not. Anything a player uses is not listed.
    private enum Attach : byte { Floor, Ceiling, Water, AnySide }

    private readonly record struct Decoration(int Left, int Top, int Width, int Height, Attach Attach);

    private static bool TryDecoration(int tx, int ty, ushort type, out Decoration decoration)
    {
        decoration = default;
        Tile t = Main.tile[tx, ty];
        if (!t.HasTile || t.TileType != type)
            return false;
        int col = t.TileFrameX / 18, row = t.TileFrameY / 18;
        int width = 1, height = 1, left = tx, top = ty;
        Attach attach = Attach.Floor;
        void Object(int w, int h, int c, int r) => (width, height, left, top) = (w, h, tx - c, ty - r);
        switch (type)
        {
            case TileID.Sunflower:
                Object(2, 4, col % 2, row % 4);
                break;
            case TileID.LargePiles or TileID.LargePiles2 or TileID.LargePilesEcho or TileID.LargePiles2Echo
                or TileID.OasisPlants or TileID.FallenLog or TileID.PlantDetritus3x2Echo:
                Object(3, 2, col % 3, row % 2);
                break;
            case TileID.PlantDetritus: // rows 0-1 are 3x2, rows 2-3 are 2x2
                if (row < 2) Object(3, 2, col % 3, row);
                else Object(2, 2, col % 2, row % 2);
                break;
            case TileID.Pumpkins or TileID.PlantDetritus2x2Echo:
                Object(2, 2, col % 2, row % 2);
                break;
            case TileID.SmallPiles: // row 0: single pebbles, row 1: 2x1
                if (row > 0) Object(2, 1, col % 2, 0);
                break;
            case TileID.SmallPiles2x1Echo:
                Object(2, 1, col % 2, 0);
                break;
            case TileID.Saplings or TileID.GemSaplings or TileID.VanityTreeSakuraSaplings
                or TileID.VanityTreeWillowSaplings:
                Object(1, 2, 0, row % 2);
                break;
            case TileID.Stalactite: // the frame says hanging or standing, 2 tall or small
                if (row is 2 or 3) Object(1, 2, 0, row - 2);
                else if (row < 2) Object(1, 2, 0, row);
                attach = row is 0 or 1 or 4 ? Attach.Ceiling : Attach.Floor;
                break;
            case TileID.Vines or TileID.CrimsonVines or TileID.HallowedVines or TileID.JungleVines
                or TileID.MushroomVines or TileID.AshVines or TileID.CorruptVines or TileID.VineFlowers:
                attach = Attach.Ceiling;
                Chain(tx, ty, type, out top, out height);
                break;
            case TileID.Cattail or TileID.Bamboo or TileID.Seaweed:
                Chain(tx, ty, type, out top, out height);
                break;
            case TileID.DyePlants: // strange plants: one style hangs
                if (t.TileFrameX / 34 == 7) attach = Attach.Ceiling;
                break;
            case TileID.LilyPad:
                attach = Attach.Water;
                break;
            case TileID.LongMoss:
                attach = Attach.AnySide;
                break;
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
        decoration = new(left, top, width, height, attach);
        return left >= 0 && top >= 0 && left + width <= Main.maxTilesX && top + height <= Main.maxTilesY;
    }

    // The vertical run of one hanging or climbing plant.
    private static void Chain(int tx, int ty, ushort type, out int top, out int height)
    {
        bool Same(int y) => y >= 0 && y < Main.maxTilesY && Main.tile[tx, y].HasTile && Main.tile[tx, y].TileType == type;
        int first = ty, last = ty;
        while (Same(first - 1)) first--;
        while (Same(last + 1)) last++;
        top = first;
        height = last - first + 1;
    }

    private static bool SolidAt(in Env e, int tx, int ty, int z)
        => tx < 0 || tx >= Main.maxTilesX || ty < 0 || ty >= Main.maxTilesY
            || TryGetTileType(e, tx, ty, z, out ushort type) && IsSolidType(type);

    private static bool IsSolidType(ushort type)
        => type < Main.tileSolid.Length && type < Main.tileSolidTop.Length
            && Main.tileSolid[type] && !Main.tileSolidTop[type];

    // Attached on layer z, and not inside rock there.
    private static bool Fits(in Env e, in Decoration d, int z)
    {
        int bottom = d.Top + d.Height - 1, right = d.Left + d.Width - 1;
        if (d.Attach is Attach.Floor or Attach.Ceiling)
        {
            int ground = d.Attach == Attach.Floor ? bottom + 1 : d.Top - 1;
            for (int x = d.Left; x <= right; x++)
                // A converted plant waits for its ground to convert there too.
                if (!SolidAt(e, x, ground, z) || !Spread3D.Arrived(x, ground, z))
                    return false;
        }
        // Long vines test only their ends: every tile of a vine asks this.
        int step = d.Height > 4 ? d.Height - 1 : 1;
        for (int y = d.Top; y <= bottom; y += step)
            for (int x = d.Left; x <= right; x++)
                if (SolidAt(e, x, y, z))
                    return false;
        return d.Attach switch
        {
            Attach.Water => !SolidAt(e, d.Left, bottom + 1, z),
            Attach.AnySide => SolidAt(e, d.Left, bottom + 1, z) || SolidAt(e, d.Left, d.Top - 1, z)
                || SolidAt(e, d.Left - 1, d.Top, z) || SolidAt(e, right + 1, d.Top, z),
            _ => true
        };
    }

    private static float DecorationZ(Decoration d)
    {
        int anchorY = d.Attach == Attach.Ceiling ? d.Top : d.Top + d.Height - 1;
        Env e = ReadEnv();
        PropSpan(d.Left, anchorY, out int lo, out int hi);
        uint h = unchecked((uint)(d.Left * 73856093 ^ anchorY * 19349663 ^ Main.worldID * 83492791));
        int home = Home(d.Left, anchorY);
        return ProbeProp(h, lo, hi, home, z => Fits(e, d, z), out int found) ? found + 0.5f : home + 0.5f;
    }

    // Probes hashed candidates across [lo..hi], then walks inward from the
    // first candidate toward `home`. False when no candidate is valid.
    private static bool ProbeProp(uint h, int lo, int hi, int home, Func<int, bool> valid, out int found)
    {
        found = home;
        if (hi < lo) return false;
        int first = PropCandidate(h, 0, lo, hi);
        for (int attempt = 0; attempt < 8; attempt++)
        {
            int z = PropCandidate(h, attempt, lo, hi);
            if (valid(z)) { found = z; return true; }
        }
        for (int z = first; z != home; z += Math.Sign(home - z))
            if (valid(z)) { found = z; return true; }
        return false;
    }

    // Deterministic 3D Z for a non-solid prop so furniture in natural
    // underground rooms hugs the room walls instead of lining up on HomeZ.
    // facingSign: -1 back wall, +1 front wall, 0 centred/scattered.
    public static float GetPropZ(int tx, int ty, ushort tileType, out int facingSign)
    {
        int home = HomeOf(tx, ty);
        // A station the player put on the middle layer is drawn where it was put.
        if (Crafting3D.IsPlacedAtHome(tx, ty))
        {
            facingSign = 0;
            return home + 0.5f;
        }

        facingSign = 0;
        // A chest somebody put down is drawn where it was put.
        if (tileType is TileID.Containers or TileID.Containers2 && !Natural3D.IsOriginalChest(tx, ty))
            return home + 0.5f;
        if (CaveDepth3D.TryChestZ(tx, ty, tileType, out int chestZ))
        {
            facingSign = chestZ < home ? 1 : -1;
            return chestZ + 0.5f;
        }
        if (tileType is TileID.ClosedDoor or TileID.OpenDoor or TileID.MinecartTrack
            or TileID.Chandeliers or TileID.HangingLanterns
            or TileID.Torches or TileID.Campfire or TileID.Rope
            or TileID.SilkRope or TileID.VineRope or TileID.WebRope)
            return home + 0.5f;
        if (!InBounds(tx, ty, home))
            return home + 0.5f;
        if (tileType == TileID.Cobweb)
            return Cobweb3D.DepthOf(tx, ty);
        if (IsTree(tileType))
            return GetTreeZ(tx, ty, tileType);

        if (TryDecoration(tx, ty, tileType, out Decoration decoration))
        {
            // A strange plant growing on a cactus stands with the cactus.
            if (tileType == TileID.DyePlants && Main.tile[tx, ty].TileFrameX / 34 == 6
                && ty + 1 < Main.maxTilesY && Main.tile[tx, ty + 1].HasTile
                && Main.tile[tx, ty + 1].TileType == TileID.Cactus)
                return GetTreeZ(tx, ty + 1, TileID.Cactus);
            return DecorationZ(decoration);
        }

        // Stable bottom-left anchor: every tile of a multi-tile prop
        // (2x2 chest, 3x2 table, ...) computes the same (ax, ay).
        int ax = tx;
        int ay = ty;
        for (int i = 0; i < 4 && ax > 0; i++)
        {
            Tile left = Main.tile[ax - 1, ty];
            if (!left.HasTile || left.TileType != tileType)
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

        // The wall the world had: building one must not move furniture.
        ushort roomWall = Natural3D.At(tx, ty).WallType;
        bool inNaturalRoom = roomWall != WallID.None
            && (!Main.wallHouse[roomWall] || ty >= (int)Main.worldSurface);

        uint h = (uint)(ax * 73856093 ^ ay * 19349663 ^ Main.worldID * 83492791);

        // Cave pots outside walled rooms sit on real cave floor at a
        // deterministic offset, only when that layer is grounded.
        if (!inNaturalRoom && tileType == TileID.Pots)
        {
            int oz = Math.Clamp(home + (int)((h % 7) - 3), 1, Depth - 2);
            if (oz != home && IsSolid(ax, ay + 1, oz) && !IsSolid(ax, ay, oz))
                return oz + 0.5f;
            return home + 0.5f;
        }

        if (!inNaturalRoom)
            return home + 0.5f;

        (int zMin, int zMax) = RoomSpan(tx, ty);

        bool flatWallDecor = tileType is TileID.Painting2X3 or TileID.Painting3X2
            or TileID.Painting3X3 or TileID.Painting6X4 or TileID.Banners;
        bool wallHugging = flatWallDecor
            || tileType is TileID.Containers or TileID.Containers2 or TileID.Dressers
            or TileID.Bookcases or TileID.WorkBenches or TileID.Furnaces or TileID.Anvils
            or TileID.Hellforge or TileID.AdamantiteForge or TileID.MythrilAnvil or TileID.Loom or TileID.Extractinator or TileID.Pianos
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
                return Math.Max(home + 1.5f, zMax - 1.35f);
            }
            facingSign = 1;
            return Math.Min(home - 0.5f, zMin + 2.35f);
        }

        if (tileType is TileID.Pots or TileID.PlanterBox
            or TileID.FishingCrate or TileID.PottedPlants1 or TileID.PottedPlants2)
        {
            float lo = zMin + 0.8f;
            float hi = zMax - 0.8f;
            if (hi <= lo)
                return home + 0.5f;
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

    public static bool TryGetTileType(int tx, int ty, int z, out ushort tileType)
    {
        tileType = 0;
        if (tx < 0 || tx >= Main.maxTilesX || ty < 0 || ty >= Main.maxTilesY || z < 0)
            return false;
        Env e = ReadEnv();
        if (z >= e.Depth || !TryGetTileType(e, tx, ty, z, out tileType))
            return false;
        if (Overrides.ContainsKey(Key(tx, ty, z)))
            return true;
        if (tileType == TileID.Mud)
            tileType = MudFace(e, tx, ty, z);
        tileType = Spread3D.Apply(tx, ty, z, tileType);
        return true;
    }

    // ---- grass on bare mud ----

    // Jungle and mushroom mud left open to the air off the middle carries its
    // grass. Decided by the natural shape, so digging never turns mud green.
    private static ushort MudFace(in Env e, int tx, int ty, int z)
    {
        if (!MayGrass(e, ty, z))
            return TileID.Mud;
        bool exposed = !NaturalSolid(e, tx, ty, z - 1) || !NaturalSolid(e, tx, ty, z + 1)
            || !NaturalSolid(e, tx - 1, ty, z) || !NaturalSolid(e, tx + 1, ty, z)
            || !NaturalSolid(e, tx, ty - 1, z) || !NaturalSolid(e, tx, ty + 1, z);
        ushort grass = exposed ? MudGrass(tx, ty) : (ushort)0;
        return grass == 0 ? TileID.Mud : grass;
    }

    private static bool MayGrass(in Env e, int ty, int z) => ty >= e.Surface && Math.Abs(z - e.HomeZ) >= 2;

    // The unedited world: no overrides, and the middle layer as it was.
    private static bool NaturalSolid(in Env e, int tx, int ty, int z)
    {
        if (z < 0 || z >= e.Depth || tx < 0 || tx >= Main.maxTilesX || ty < 0 || ty >= Main.maxTilesY)
            return true;
        var column = new Column(tx, ty) { Natural = true };
        return column.Solid(e, z, out _);
    }

    // The grass a mud face grows here, 0 outside jungle and mushroom caves.
    private static ushort MudGrass(int tx, int ty)
    {
        ushort wall = Natural3D.At(tx, ty).WallType;
        if (wall == WallID.MushroomUnsafe)
            return TileID.MushroomGrass;
        for (int d = 0; d <= 8; d++)
            for (int i = 0; i < 4; i++)
            {
                int x = tx + (i == 0 ? d : i == 1 ? -d : 0), y = ty + (i == 2 ? d : i == 3 ? -d : 0);
                if (x < 0 || x >= Main.maxTilesX || y < 0 || y >= Main.maxTilesY)
                    continue;
                NaturalTile n = Natural3D.At(x, y);
                if (n.HasTile && n.TileType is TileID.JungleGrass or TileID.MushroomGrass)
                    return n.TileType;
            }
        return wall is WallID.JungleUnsafe or WallID.MudUnsafe ? TileID.JungleGrass : (ushort)0;
    }

    // MudFace over a filled region: the neighbours are read back from `cells`,
    // and only those outside it (or edited) are generated again.
    private static void GrassCells(in Env e, int minTx, int minTy, int width, int height, ushort[] cells,
        int x0, int x1, int y0, int y1)
    {
        int startTy = Math.Max(y0, e.Surface);
        if (startTy >= y1)
            return;
        const ushort mud = TileID.Mud + 1;
        int depth = e.Depth;
        bool hasOverrides = OverrideColumns.Count > 0;
        for (int ty = startTy; ty < y1; ty++)
            for (int tx = x0; tx < x1; tx++)
            {
                int i = ((ty - minTy) * width + (tx - minTx)) * depth;
                if (cells.AsSpan(i, depth).IndexOf(mud) < 0)
                    continue;
                bool edited = hasOverrides && OverrideColumns.Contains(Key(tx, ty, 0) >> 8);
                int grass = -1; // not looked up yet
                for (int z = 0; z < depth && grass != 0; z++)
                {
                    if (cells[i + z] != mud || !MayGrass(e, ty, z)
                        || edited && Overrides.ContainsKey(Key(tx, ty, z)))
                        continue;
                    bool exposed = Air(e, tx, ty, z - 1) || Air(e, tx, ty, z + 1)
                        || Air(e, tx - 1, ty, z) || Air(e, tx + 1, ty, z)
                        || Air(e, tx, ty - 1, z) || Air(e, tx, ty + 1, z);
                    if (!exposed)
                        continue;
                    if (grass < 0)
                        grass = MudGrass(tx, ty);
                    if (grass != 0)
                        cells[i + z] = (ushort)(grass + 1);
                }
            }

        bool Air(in Env env, int tx, int ty, int z)
        {
            if (z < 0 || z >= depth)
                return false;
            if (tx < x0 || tx >= x1 || ty < y0 || ty >= y1 || hasOverrides && Overrides.ContainsKey(Key(tx, ty, z)))
                return !NaturalSolid(env, tx, ty, z);
            int cell = cells[((ty - minTy) * width + (tx - minTx)) * depth + z] - 1;
            return cell < 0 || !Main.tileSolid[cell] || Main.tileSolidTop[cell];
        }
    }

    // In-bounds voxel only.
    private static bool TryGetTileType(in Env e, int tx, int ty, int z, out ushort tileType)
    {
        if (Overrides.TryGetValue(Key(tx, ty, z), out ushort stored))
        {
            tileType = 0;
            if (stored == 0)
                return false;
            ushort ovType = (ushort)(stored - 1);
            if (ovType >= Main.tileSolid.Length || ovType >= Main.tileSolidTop.Length
                || !Main.tileSolid[ovType] || Main.tileSolidTop[ovType])
                return false;
            tileType = ovType;
            return true;
        }
        var entrance = DungeonEntrance3D.At(tx, ty, e.Depth);
        if (entrance.Owned)
        {
            int code = entrance.Evaluate(z - e.HomeZ);
            if (code <= 0) { tileType = 0; return false; }
            tileType = (ushort)(code - 1);
            return true;
        }
        var column = new Column(tx, ty);
        return column.Solid(e, z, out tileType);
    }

    // Value noise along z at fixed (x, y): the same result as SmoothNoise, but
    // the x/y work and each z lattice layer are computed once per column.
    private struct NoiseColumn
    {
        private readonly int _x0, _y0;
        private readonly float _wx, _wy;
        private int _z0;
        private float _lo, _hi;

        public NoiseColumn(float fx, float fy)
        {
            _x0 = (int)MathF.Floor(fx);
            _y0 = (int)MathF.Floor(fy);
            float tx = fx - _x0;
            float ty = fy - _y0;
            _wx = tx * tx * (3f - 2f * tx);
            _wy = ty * ty * (3f - 2f * ty);
            _z0 = int.MinValue;
            _lo = _hi = 0f;
        }

        public float At(float fz)
        {
            int z0 = (int)MathF.Floor(fz);
            float tz = fz - z0;
            tz = tz * tz * (3f - 2f * tz);
            if (z0 != _z0)
            {
                _lo = _z0 != int.MinValue && z0 == _z0 + 1 ? _hi : Layer(z0);
                _hi = Layer(z0 + 1);
                _z0 = z0;
            }
            return _lo + (_hi - _lo) * tz;
        }

        private readonly float Layer(int z)
        {
            float a = HashNoise(_x0, _y0, z);
            float b = HashNoise(_x0 + 1, _y0, z);
            float c = HashNoise(_x0, _y0 + 1, z);
            float d = HashNoise(_x0 + 1, _y0 + 1, z);
            float ab = a + (b - a) * _wx;
            float cd = c + (d - c) * _wx;
            return ab + (cd - ab) * _wy;
        }
    }

    // Noise scratch of the column being evaluated, one array per thread.
    [ThreadStatic] private static NoiseColumn[] _noise;
    private const int BroadNoise = 0, TrunkNoise = 1, CanopyNoise = 2, CloudNoise = 3,
        IslandNoise = 4, ReliefNoise = 5, DetailNoise = 6;

    private static bool IsLivingTrunk(ushort type) => type is TileID.LivingWood or TileID.LivingMahogany;
    private static bool IsLivingLeaves(ushort type) => type is TileID.LeafBlock or TileID.LivingMahoganyLeaves;

    // Offsets closer than 5 tiles, nearest first, so a scan stops at its answer.
    private static readonly (int Dx, int Dy, float Distance)[] NearestFirst = OffsetsByDistance();

    private static (int, int, float)[] OffsetsByDistance()
    {
        var offsets = new List<(int, int, float Distance)>();
        for (int dy = -4; dy <= 4; dy++)
            for (int dx = -4; dx <= 4; dx++)
                if (dx * dx + dy * dy < 25)
                    offsets.Add((dx, dy, MathF.Sqrt(dx * dx + dy * dy)));
        offsets.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        return offsets.ToArray();
    }

    // What a tile is to a Living Tree's shape: open air, part of the tree (its
    // wood, leaves, doors and hollow) or the ground around it.
    private enum TreeCell : byte { Air, Tree, Ground }

    private static TreeCell CellAt(int x, int y)
    {
        if (x < 0 || x >= Main.maxTilesX || y < 0 || y >= Main.maxTilesY)
            return TreeCell.Tree;
        NaturalTile t = Natural3D.At(x, y);
        // Most of a scan lands on the tree itself: answer that from one type read.
        if (t.HasTile && t.TileType is TileID.LivingWood or TileID.LivingMahogany or TileID.LeafBlock
            or TileID.LivingMahoganyLeaves or TileID.ClosedDoor or TileID.OpenDoor)
            return TreeCell.Tree;
        if (IsSolidPlane(t))
            return TreeCell.Ground;
        return t.WallType == WallID.LivingWoodUnsafe ? TreeCell.Tree : TreeCell.Air;
    }

    // The hollow of a grown Living Tree: its natural wall with nothing solid in it.
    private static bool IsTreeHollow(int x, int y)
    {
        if (x < 0 || x >= Main.maxTilesX || y < 0 || y >= Main.maxTilesY)
            return false;
        NaturalTile t = Natural3D.At(x, y);
        return t.WallType == WallID.LivingWoodUnsafe && !IsSolidPlane(t);
    }

    // The voxel rules for one (tx, ty) column. Everything that does not depend
    // on z is computed on first use and kept for the following layers, so the
    // tiles must not change during the column's lifetime.
    private struct Column
    {
        private readonly int tx, ty;
        public bool Shared;     // _raise/_mound hold this tx (FillVoxels)
        public bool Natural;    // as if nothing had ever been edited
        public int SharedBase;
        private int _sharedCol;
        private bool _hasRimRaise, _tRead, _islandRead, _hiveRead, _crimsonRead, _reliefRead;
        private NaturalTile _t;
        private SkyIsland3D.Island _island;
        private Beehive3D.ColumnMask _hive;
        private CrimsonVeins3D.ColumnView _crimsonView;
        private Relief3D.ColumnView _reliefView;
        private bool? _sky, _roomWall, _wet, _vault, _caveOpening, _airNeighbor, _nonHouseWall, _flankOk, _rockOk, _edgeOk, _oceanColumn, _banks;
        private int _oceanSandDy, _oceanUpDist;
        private bool _oceanSandScanned, _oceanUpScanned;
        private ushort _oceanSandType;
        private ushort _flank, _rock, _edge, _groundType;
        private int _groundScanned, _groundDy, _waterDy;
        private bool? _bank; // a column asks about one ground row only
        private bool _living;
        private float _livingShape;
        private int _livingShell, _livingFill;
        private int _noiseReady; // which _noise slots belong to this column

        // The rules of this column stand around the layer the vanilla map has here.
        private Env _around;
        private bool _aroundRead;

        [UnscopedRef]
        private ref readonly Env Around(in Env world)
        {
            if (!_aroundRead)
            {
                _aroundRead = true;
                int home = Home(tx, ty, world.Depth, world.Surface);
                _around = home == world.HomeZ ? world : new Env(world, home);
            }
            return ref _around;
        }

        private NaturalTile Nat()
        {
            if (!_tRead) { _tRead = true; _t = Natural3D.At(tx, ty); }
            return _t;
        }

        public Column(int tx, int ty) : this()
        {
            this.tx = tx;
            this.ty = ty;
        }

        public Column(int tx, int ty, in Env world, in BoxContext box, int sharedCol, LivingTree3D.Tree[] treeStrip) : this()
        {
            this.tx = tx;
            this.ty = ty;
            Shared = true;
            _sharedCol = sharedCol;
            SharedBase = sharedCol * world.Depth;
            _hasRimRaise = box.HasRimRaise;
            _t = Natural3D.At(tx, ty);
            _tRead = true;
            _aroundRead = true;
            if (!box.HasDrift)
                _around = world;
            else
            {
                int home = world.Depth / 2 + Relief3D.DriftFast(box.ReliefPlan, tx, ty, world.Depth, world.Surface);
                _around = home == world.HomeZ ? world : new Env(world, home);
            }
            _islandRead = true;
            if (box.HasSkyIsland) SkyIsland3D.TryFindBuilt(tx, ty, out _island);
            _hiveRead = true;
            if (box.HasHive) _hive = Beehive3D.GetColumn(tx, ty, world.Depth);
            _crimsonRead = true;
            if (box.HasCrimson && ty < world.Underworld - 10)
                _crimsonView = CrimsonVeins3D.GetColumn(tx, ty, world.Depth, world.Surface, world.Underworld);
            _reliefRead = true;
            if (box.HasRelief && ty < world.Surface + 2)
                _reliefView = new Relief3D.ColumnView(box.ReliefPlan, tx, ty, world.Surface, in _t);
            _treeRead = true;
            if (treeStrip != null)
            {
                LivingTree3D.ColumnFromStrip(treeStrip, tx, ty, out _treeWood, out _treeLeaves, out _woodType, out _leafType);
                _treeHere = (_treeWood | _treeLeaves) != 0;
            }
        }

        // FillVoxels value: solid or platform as type + 1, else 0. Ignores overrides.
        // A Living Tree's entrance platform ends at its trunk instead of crossing
        // the forest on every layer.
        public bool BeyondEntrance(in Env world, int z)
        {
            ref readonly Env e = ref Around(world);
            if (e.Depth < 60 || ty >= e.Surface)
                return false;
            NaturalTile t = Nat();
            return t.HasTile && t.TileType < TileID.Sets.Platforms.Length && TileID.Sets.Platforms[t.TileType]
                && IsTreeHollow(tx, ty) && OutsideTrunk(e, z);
        }

        // Whole-column shortcut when nothing can change any layer (open sky, deep plain rock).
        // Everything else falls straight through to Voxel so every rule has one copy.
        public bool TryFillUniform(in Env world, Span<ushort> col)
        {
            ref readonly Env e = ref Around(world);
            if (_hive.Active || _island != null || _crimsonView.HasAt || _reliefView.Active || _treeHere)
                return false;
            NaturalTile t = _t;
            Tile now = Main.tile[tx, ty];
            if (t.HasTile != now.HasTile || (t.HasTile && (now.TileType != t.TileType || now.IsActuated != t.IsActuated
                || ((t.TileType < Main.tileFrameImportant.Length && Main.tileFrameImportant[t.TileType])
                    || t.TileType is TileID.Containers or TileID.Containers2 or TileID.OpenDoor)
                    && !NaturalTile.From(now).SameTile(in t))))
                return false;

            if (!t.HasTile && t.WallType == WallID.None && t.LiquidAmount == 0 && ty < e.Surface + 2)
            {
                if (Sky(e))
                    return CaveDepth3D.IsAirColumnInert(ref _depth, tx, ty, e.Depth, e.Surface, e.Underworld, e.Organic);
                if (OceanColumn(e) || (ty >= e.Surface && RoomWall()))
                    return false;
                if (_hasRimRaise && (RimGround(10, out _, out _) || _waterDy == 1))
                    return false;
                if (e.Organic && !Wet()
                    && ((ty + 1 < Main.maxTilesY && IsSolidPlane(tx, ty + 1)) || (!NonHouseWall() && EdgeNeighbor(out _))))
                    return false;
                return CaveDepth3D.IsAirColumnInert(ref _depth, tx, ty, e.Depth, e.Surface, e.Underworld, e.Organic);
            }

            if (t.HasTile && !_crimsonView.HasOuter && !Sky(e))
            {
                ushort type = t.TileType;
                if (type >= Main.tileSolid.Length || type >= Main.tileSolidTop.Length
                    || !Main.tileSolid[type] || Main.tileSolidTop[type]
                    || IsDoor(type) || IsLivingTrunk(type) || IsLivingLeaves(type)
                    || (ty >= e.Underworld && type is TileID.ObsidianBrick or TileID.HellstoneBrick)
                    || (type is TileID.Sand or TileID.HardenedSand or TileID.ShellPile && OceanColumn(e))
                    || (type < TileID.Sets.Ore.Length && TileID.Sets.Ore[type]))
                    return false;
                if (ty >= e.Surface - 40 && ty <= e.Surface + 18
                    && (HasNaturalCaveWall(tx, ty + 1) || HasNaturalCaveWall(tx, ty + 2) || HasNaturalCaveWall(tx, ty + 3)))
                    return false;
                if (ty < e.Surface + 2 && _hasRimRaise && type is TileID.Grass or TileID.JungleGrass
                    or TileID.CorruptGrass or TileID.CrimsonGrass or TileID.HallowedGrass)
                    return false;
                if (e.Organic && ty > e.Surface + 4 && !IsStructuralTile(type) && !Wet() && AirNeighbor() && !NonHouseWall())
                    return false;
                if (!CaveDepth3D.IsSolidColumnInert(ref _depth, tx, ty, e.Depth, e.Surface, e.Underworld, e.Organic))
                    return false;
                col.Fill((ushort)(type + 1));
                return true;
            }
            return false;
        }

        public ushort Voxel(in Env world, int z)
        {
            ref readonly Env e = ref Around(world);
            if (Solid(e, z, out ushort type))
                return (ushort)(type + 1);
            if (e.Depth >= 60 && z != e.HomeZ
                && (_hiveRead ? _hive.Owns(z, e.HomeZ, e.Depth) : Beehive3D.Owns(tx, ty, z, e.HomeZ, e.Depth)))
                return 0;
            NaturalTile t = z == e.HomeZ ? NaturalTile.From(Main.tile[tx, ty]) : Nat();
            if (ty >= e.Underworld && IsHellRuinedWall(t.WallType)
                && (z < e.HellRoomZMin || z > e.HellRoomZMax))
                return 0;
            return t.HasTile && t.TileType < Main.tileSolidTop.Length && Main.tileSolidTop[t.TileType] && !BeyondEntrance(e, z)
                ? (ushort)(t.TileType + 1) : (ushort)0;
        }

        private bool Sky(in Env e) => _sky ??= IsSkyZone(e.Depth, tx, ty);
        private bool RoomWall() => _roomWall ??= IsRoomWallTile(tx, ty);
        private bool Wet() => _wet ??= NaturalWet(tx, ty);
        private bool VaultCorner() => _vault ??= IsVaultCorner(tx, ty);
        private bool CaveOpening() => _caveOpening ??= IsNearCaveOpening(tx, ty);
        private bool AirNeighbor() => _airNeighbor ??= HasAirNeighborInPlane(tx, ty);
        private bool NonHouseWall() => _nonHouseWall ??= HasNonHouseWallAround(tx, ty);

        private bool Flank(out ushort type)
        {
            _flankOk ??= TryRoomFlankType(tx, ty, out _flank);
            type = _flank;
            return _flankOk.Value;
        }

        private bool CaveRock(out ushort type)
        {
            _rockOk ??= TryBiomeCaveRock(tx, ty, out _rock);
            type = _rock;
            return _rockOk.Value;
        }

        private bool EdgeNeighbor(out ushort type)
        {
            _edgeOk ??= TryEdgeSolidNeighbor(tx, ty, out _edge);
            type = _edge;
            return _edgeOk.Value;
        }

        private readonly int Raise(in Env e, int z)
            => Shared
                ? (!_hasRimRaise || (z >= 10 && z < e.Depth - 10) ? 0 : _raise[SharedBase + z])
                : ValleyRimRaise(e.Depth, tx, z);

        private readonly float Mound(in Env e, int z)
        {
            if (!Shared)
                return SmoothNoise(tx * 0.05f, 0f, z * 0.05f);
            if (!_moundReady[_sharedCol])
            {
                _moundReady[_sharedCol] = true;
                _mound.AsSpan(SharedBase, e.Depth).Fill(float.NaN);
            }
            float mound = _mound[SharedBase + z];
            if (float.IsNaN(mound))
                _mound[SharedBase + z] = mound = SmoothNoise(tx * 0.05f, 0f, z * 0.05f);
            return mound;
        }
        // Ocean column: in the beach band and altitude band, not a room
        // wall or sky, with ocean evidence (sand or water) within +/-4
        // rows or +/-1 x.
        private bool OceanColumn(in Env e)
        {
            if (_oceanColumn.HasValue)
                return _oceanColumn.Value;
            int beach = Math.Min(380, Main.maxTilesX / 6);
            if ((tx >= beach && tx < Main.maxTilesX - beach) || ty < 40 || ty >= e.RockLayer
                || RoomWall() || Sky(e))
            {
                _oceanColumn = false;
                return false;
            }
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -4; dy <= 4; dy++)
                {
                    int cx = tx + dx, cy = ty + dy;
                    if (cx < 0 || cx >= Main.maxTilesX || cy < 0 || cy >= Main.maxTilesY)
                        continue;
                    NaturalTile n = Natural3D.At(cx, cy);
                    if (n.HasTile && n.TileType is TileID.Sand or TileID.HardenedSand or TileID.ShellPile)
                    {
                        _oceanColumn = true;
                        return true;
                    }
                    if (n.LiquidAmount > 0 && n.LiquidType == LiquidID.Water)
                    {
                        _oceanColumn = true;
                        return true;
                    }
                }
            _oceanColumn = false;
            return false;
        }

        private int OceanDelta(in Env e, int z)
        {
            if (e.Depth < 60 || !e.Organic || Math.Abs(z - e.HomeZ) < 2)
                return 0;
            int delta = Shared ? _oceanDelta[SharedBase + z] : OceanDeltaValue(tx, z, e.HomeZ);
            return RoomWall() || Sky(e) ? 0 : delta;
        }

        // Topmost solid ocean sand within 4 rows below this column.
        private bool OceanSandBelow(out int dy, out ushort sandType)
        {
            if (!_oceanSandScanned)
            {
                _oceanSandScanned = true;
                for (dy = 1; dy <= 4; dy++)
                {
                    if (ty + dy >= Main.maxTilesY)
                        break;
                    NaturalTile below = Natural3D.At(tx, ty + dy);
                    if (below.HasTile && below.TileType is TileID.Sand or TileID.HardenedSand or TileID.ShellPile)
                    {
                        _oceanSandDy = dy;
                        _oceanSandType = below.TileType;
                        break;
                    }
                }
            }
            dy = _oceanSandDy;
            sandType = _oceanSandType;
            return _oceanSandDy != 0;
        }

        // First row above (1..3) that is air or water, 0 if none.
        private int OceanUpDist()
        {
            if (!_oceanUpScanned)
            {
                _oceanUpScanned = true;
                for (int dy = 1; dy <= 3; dy++)
                {
                    if (ty - dy < 0)
                        break;
                    NaturalTile above = Natural3D.At(tx, ty - dy);
                    if (!above.HasTile || (above.LiquidAmount > 0 && above.LiquidType == LiquidID.Water))
                    {
                        _oceanUpDist = dy;
                        break;
                    }
                }
            }
            return _oceanUpDist;
        }

        private float Noise(int slot, float scaleX, float scaleY, float fz, float offsetX = 0f, float offsetY = 0f)
        {
            NoiseColumn[] noise = _noise ??= new NoiseColumn[7];
            if ((_noiseReady & (1 << slot)) == 0)
            {
                _noiseReady |= 1 << slot;
                noise[slot] = new NoiseColumn(tx * scaleX + offsetX, ty * scaleY + offsetY);
            }
            return noise[slot].At(fz);
        }

        private float Broad(int z) => Noise(BroadNoise, 0.08f, 0.08f, z * 0.08f);

        // Two octaves of smooth value noise over (tx, ty, z): a broad shape plus
        // a finer detail whose z frequency is high enough that relief curves into
        // arches, terraced shelves and stalactites instead of straight Z lines.
        private float Relief(int z)
        {
            float broad = Noise(ReliefNoise, 0.17f, 0.17f, z * 0.23f);
            float detail = Noise(DetailNoise, 0.43f, 0.43f, z * 0.55f + 5.1f, 37.3f, 11.7f);
            return 0.62f * broad + 0.38f * detail;
        }

        // Living Trees are drawn rounded: thickest where the 2D silhouette is
        // deep, thin at its edges. All of it is worked out once per column, from
        // tiles within the Influence margins, so an edit only changes columns
        // the renderer rebuilds.
        private void LivingProfile(in Env e)
        {
            if (_living)
                return;
            _living = true;
            float nearest = 5f; // tiles to the nearest open air
            foreach (var (dx, dy, distance) in NearestFirst)
                if (CellAt(tx + dx, ty + dy) == TreeCell.Air)
                {
                    nearest = distance;
                    break;
                }
            _livingShape = MathF.Sqrt(Math.Clamp(nearest - 1f, 0f, 4f) / 4f);
            _livingShell = 0;
            _livingFill = -1;
            NaturalTile t = Natural3D.At(tx, ty);
            if (t.HasTile && IsLivingLeaves(t.TileType))
                return;
            // The shell around the hollow has to close it.
            int half = Math.Max(e.HomeZ - e.RoomZMin, e.RoomZMax - e.HomeZ);
            _livingShell = IsTreeHollow(tx, ty) ? half + 2
                : IsTreeHollow(tx - 1, ty) || IsTreeHollow(tx + 1, ty) ? half + 1 : 0;
            _livingFill = BuriedIn();
        }

        // The ground a trunk, root or root room is buried in, or -1 above ground:
        // what stands beside the tree on this row. Where only tree is in reach (a
        // root room, a wide root) it is the ground under it, then over it.
        private readonly int BuriedIn()
        {
            int ground = -1;
            for (int side = -1; side <= 1; side += 2)
                for (int d = 1; d <= InfluenceX; d++)
                {
                    TreeCell cell = CellAt(tx + side * d, ty);
                    if (cell == TreeCell.Tree)
                        continue;
                    if (cell == TreeCell.Air)
                        return -1;
                    ground = Natural3D.At(tx + side * d, ty).TileType;
                    break;
                }
            if (ground < 0)
                ground = GroundAlong(1, InfluenceUp);
            return ground < 0 ? GroundAlong(-1, InfluenceDown) : ground;
        }

        private readonly int GroundAlong(int step, int reach)
        {
            for (int k = 1; k <= reach; k++)
            {
                TreeCell cell = CellAt(tx, ty + step * k);
                if (cell != TreeCell.Tree)
                    return cell == TreeCell.Ground ? Natural3D.At(tx, ty + step * k).TileType : -1;
            }
            return -1;
        }

        private bool OutsideTrunk(in Env e, int z)
        {
            LivingProfile(e);
            int fromHome = Math.Abs(z - e.HomeZ);
            // The full radius is 7 or 8 (9 at the noise's very top): only layers
            // between those need the noise.
            if (fromHome <= TrunkRadius(7))
                return false;
            if (fromHome > TrunkRadius(9))
                return true;
            return fromHome > TrunkRadius(7 + (int)MathF.Floor(Noise(TrunkNoise, 0.12f, 0.08f, z * 0.12f) * 2f));
        }

        private readonly int TrunkRadius(int full)
            => Math.Max(_livingShell, Math.Max(1, (int)MathF.Round(full * _livingShape)));

        // Past the trunk's surface: the ground it is buried in, or air.
        private bool Buried(in Env e, int z, out ushort tileType)
        {
            int land = e.Organic && ty < e.Surface
                ? (_reliefRead ? _reliefView.At(z, besideTree: true) : Relief3D.At(tx, ty, z, e.Depth, e.Surface, besideTree: true))
                : Relief3D.NoClaim;
            if (land != Relief3D.NoClaim)
            {
                _round = true;
                tileType = (ushort)Math.Max(0, land);
                return land >= 0;
            }
            tileType = 0;
            if (_livingFill < 0)
                return false;
            tileType = (ushort)_livingFill;
            if (tileType is TileID.Grass or TileID.JungleGrass && ty < e.Surface + 2 && Raise(e, z) > 0)
                tileType = tileType == TileID.JungleGrass ? TileID.Mud : TileID.Dirt;
            return true;
        }

        // A living column that is a pool's side or floor stays solid.
        private bool BanksLiquid()
            => _banks ??= NaturalLiquid(tx, ty) || NaturalLiquid(tx - 1, ty) || NaturalLiquid(tx + 1, ty) || NaturalLiquid(tx, ty - 1);

        // A rim hill never rests on a pool: it stops at the water. The two end
        // layers close inland pools off with their own water rows and one lip row.
        // A rim hill stands on this ground tile.
        private bool UnderRimHill()
            => ty > 0 && !IsRoomWallTile(tx, ty - 1) && !NaturalLiquid(tx, ty - 1) && (_bank ??= BankAllows(tx, ty, 1));

        private bool RimHill(in Env e, int z, int raise, out ushort tileType)
        {
            tileType = 0;
            bool closes = false;
            if (OceanColumn(e))
            {
                if (Wet())
                    return false;
            }
            else
                closes = z == 0 || z == e.Depth - 1;
            if (!closes && NaturalLiquid(tx, ty))
                return false;
            bool onWater = false;
            if (!RimGround(raise, out int dy, out ushort groundType))
            {
                if (!closes || !RimWater(out dy, out groundType))
                    return false;
                onWater = true;
            }
            if (!onWater && !(_bank ??= BankAllows(tx, ty + dy, dy)))
                return false;
            if (dy == (onWater ? 1 : raise))
                tileType = !onWater ? groundType
                    : groundType == TileID.Mud ? TileID.JungleGrass
                    : groundType == TileID.Dirt ? TileID.Grass : groundType;
            else if (groundType == TileID.JungleGrass)
                tileType = TileID.Mud;
            else if (groundType is TileID.Grass or TileID.CorruptGrass or TileID.CrimsonGrass or TileID.HallowedGrass)
                tileType = TileID.Dirt;
            else
                tileType = groundType;
            return true;
        }

        // The end wall of a pool: the water itself (dy 0) or the lip over it
        // (dy 1), made of the bed.
        private bool RimWater(out int dy, out ushort bed)
        {
            bed = 0;
            bool self = NaturalLiquid(tx, ty);
            dy = self ? 0 : _waterDy;
            if (!self && dy != 1)
                return false;
            bool water = false;
            for (int d = 0; d <= InfluenceUp && ty + d < Main.maxTilesY; d++)
            {
                if (IsSolidPlane(tx, ty + d))
                {
                    bed = Natural3D.At(tx, ty + d).TileType;
                    return true;
                }
                if (NaturalLiquid(tx, ty + d))
                    water = true;
                else if (water)
                    return false; // water hanging in mid-air
            }
            if (!CaveRock(out bed))
                bed = TileID.Stone;
            return true;
        }

        // First ground within `raise` rows below that a rim hill can grow from.
        private bool RimGround(int raise, out int groundDy, out ushort groundType)
        {
            while (_groundDy == 0 && _waterDy == 0 && _groundScanned < raise)
            {
                int dy = ++_groundScanned;
                if (ty + dy >= Main.maxTilesY)
                    break;
                NaturalTile ground = Natural3D.At(tx, ty + dy);
                if (ground.LiquidAmount > 0 && !IsSolidPlane(tx, ty + dy))
                {
                    _waterDy = dy;
                    break;
                }
                if (!ground.HasTile)
                    continue;
                ushort type = ground.TileType;
                if (type >= Main.tileSolid.Length || type >= Main.tileSolidTop.Length
                    || !Main.tileSolid[type] || Main.tileSolidTop[type]
                    || IsSkyMaterial(type)
                    || IsStructuralTile(type)
                    || type is TileID.LivingWood or TileID.LivingMahogany
                    or TileID.LeafBlock or TileID.LivingMahoganyLeaves)
                    continue;
                _groundDy = dy;
                _groundType = type;
            }
            groundDy = _groundDy;
            groundType = _groundType;
            return _groundDy != 0 && _groundDy <= raise;
        }


        // Organic fill: an air voxel on an outer layer touching a solid edge tile
        // occasionally grows a 1-block grass/dirt/stone ledge or mound, so caves
        // narrow and widen organically and the meadow gains gentle 3D undulation.
        private bool OrganicFill(in Env e, int z, out ushort tileType)
        {
            tileType = 0;
            if (Wet())
                return false;
            // Never fill inside a cozy room interior (flanks seal the outside).
            if (RoomWall() && z >= e.RoomZMin && z <= e.RoomZMax)
                return false;
            if (ty >= e.Underworld && IsHellRuinedWall(Natural3D.At(tx, ty).WallType)
                && z >= e.HellRoomZMin && z <= e.HellRoomZMax)
                return false;
            if (NonHouseWall())
                return false;
            if (!EdgeNeighbor(out ushort neighborType) || IsLivingLeaves(neighborType) || IsLivingTrunk(neighborType))
                return false;
            float strength = Math.Clamp((Math.Abs(z - e.HomeZ) - 2f) / 6f, 0f, 1f);
            if (Relief(z) > 0.12f + 0.10f * strength)
                return false;
            float mat = SmoothNoise(tx * 0.11f + 91.7f, ty * 0.11f + 47.3f, z * 0.17f + 13.1f);
            // Biome-matched: mirror the adjacent solid neighbour's material.
            // Grass only on exposed surface; below the surface use Dirt/Stone.
            if (neighborType is TileID.Grass or TileID.JungleGrass or TileID.HallowedGrass
                or TileID.CorruptGrass or TileID.CrimsonGrass or TileID.MushroomGrass)
                tileType = ty >= e.Surface ? neighborType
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


        private CaveDepth3D.Profile _depth;
        private bool _round;   // Relief3D decided the last voxel
        private bool _crimson; // CrimsonVeins3D decided the last voxel

        public bool Solid(in Env world, int z, out ushort tileType)
        {
            ref readonly Env e = ref Around(world);
            if (e.Depth >= 60 && (_hiveRead
                ? _hive.TryGetVoxel(tx, ty, z, e.HomeZ, e.Depth, out bool hiveSolid, out ushort hiveType)
                : Beehive3D.TryGetVoxel(tx, ty, z, e.HomeZ, e.Depth, out hiveSolid, out hiveType)))
            {
                tileType = hiveType;
                return hiveSolid;
            }
            bool solid = Shape(e, z, out tileType);
            // A cave open to the sky counts its mouth and the air over it; the round land shaped those.
            if (_round && ty < e.Surface - Relief3D.Widen)
                return solid || e.Depth >= 60 && z != e.HomeZ && LivingTree(z, ref tileType);
            if (_crimson)
                return solid || e.Depth >= 60 && z != e.HomeZ && LivingTree(z, ref tileType);
            bool result = CaveDepth3D.Apply(ref _depth, tx, ty, Math.Clamp(z - e.HomeZ + e.Depth / 2, 0, e.Depth - 1),
                e.Depth, e.Surface, e.Underworld, e.Organic, solid, ref tileType);
            if (result && tileType == TileID.Crimstone && e.Organic && e.Depth >= 60
                && (_crimsonRead
                    ? _crimsonView.HasOuter && _crimsonView.TryOuterRock(z, e.HomeZ, out ushort outer)
                    : CrimsonVeins3D.TryOuterRock(tx, ty, z, e.Depth, e.Surface, e.HomeZ, out outer)))
                tileType = outer;
            return result || e.Depth >= 60 && z != e.HomeZ && LivingTree(z, ref tileType);
        }

        // What a mother tree adds to the air off the middle.
        private bool _treeRead, _treeHere;
        private UInt128 _treeWood, _treeLeaves;
        private ushort _woodType, _leafType;

        private bool LivingTree(int z, ref ushort tileType)
        {
            if (!_treeRead)
            {
                _treeRead = true;
                LivingTree3D.Column(tx, ty, out _treeWood, out _treeLeaves, out _woodType, out _leafType);
                _treeHere = (_treeWood | _treeLeaves) != 0;
            }
            if (!_treeHere) // UInt128 shifts are too slow to pay for in every column
                return false;
            UInt128 bit = UInt128.One << z;
            if (((_treeWood | _treeLeaves) & bit) == 0)
                return false;
            tileType = (_treeWood & bit) != 0 ? _woodType : _leafType;
            return true;
        }

        private bool Shape(in Env e, int z, out ushort tileType)
        {
            tileType = 0;
            _round = false;
            _crimson = false;
            if (e.Depth >= 60)
            {
                if (!_islandRead) { _islandRead = true; SkyIsland3D.TryFind(tx, ty, out _island); }
                int house = _island == null ? Landmark3D.Defer : Landmark3D.Pavilion(_island, tx, ty, z - e.HomeZ);
                if (house != Landmark3D.Defer)
                {
                    tileType = (ushort)house;
                    return house != 0;
                }
                if (_island != null && !_island.IsHouseCell(tx, ty, z))
                {
                    if (z != e.HomeZ)
                        return _island.Solid(tx, ty, z, out tileType);
                    Tile lt = Main.tile[tx, ty];
                    if (lt.HasTile && lt.TileType < Main.tileSolid.Length && lt.TileType < Main.tileSolidTop.Length
                        && Main.tileSolid[lt.TileType] && !Main.tileSolidTop[lt.TileType])
                    {
                        tileType = lt.TileType;
                        return true;
                    }
                    return false;
                }
            }
            // Organic relief only touches outer layers; HomeZ +/- 1 stays 100%
            // faithful to the vanilla 2D slice so the floor near home never breaks.
            int fromHome = Math.Abs(z - e.HomeZ);
            NaturalTile t = Nat();
            if (e.Organic && fromHome >= 1 && e.Depth >= 60 && ty < e.Underworld - 10)
            {
                int crimson = _crimsonRead
                    ? (_crimsonView.HasAt ? _crimsonView.At(ty, z, e.Depth, e.Surface, e.HomeZ, in t) : CrimsonVeins3D.NoClaim)
                    : CrimsonVeins3D.At(tx, ty, z, e.Depth, e.Surface, e.HomeZ);
                if (crimson != CrimsonVeins3D.NoClaim)
                {
                    _crimson = true;
                    tileType = (ushort)Math.Max(0, crimson);
                    return crimson >= 0;
                }
            }
            bool organic = e.Organic && fromHome >= 2;

            if (!Natural)
            {
                // The middle layer is vanilla: a block that was mined, placed or
                // swung since shows exactly as it is now.
                if (fromHome == 0 && !Natural3D.Unchanged(tx, ty))
                {
                    Tile now = Main.tile[tx, ty];
                    if (!now.HasTile || now.TileType >= Main.tileSolid.Length || now.TileType >= Main.tileSolidTop.Length
                        || !Main.tileSolid[now.TileType] || Main.tileSolidTop[now.TileType])
                        return false;
                    tileType = now.TileType;
                    return true;
                }
                // A door is three layers thick and swings on all of them.
                if (fromHome == 1)
                {
                    Tile now = Main.tile[tx, ty];
                    bool isDoor = now.HasTile && IsDoor(now.TileType);
                    if (isDoor || t.HasTile && IsDoor(t.TileType))
                    {
                        if (!isDoor || now.TileType is TileID.OpenDoor or TileID.TallGateOpen)
                            return false;
                        tileType = now.TileType;
                        return true;
                    }
                }
            }
            if (organic && (_reliefRead ? (_reliefView.Active && (_reliefView.AtLand || !Sky(e))) : (!Sky(e) || Relief3D.AtLand(tx, ty, e.Depth, e.Surface))))
            {
                int round = _reliefRead ? _reliefView.At(z) : Relief3D.At(tx, ty, z, e.Depth, e.Surface);
                if (round != Relief3D.NoClaim)
                {
                    _round = true;
                    tileType = (ushort)Math.Max(0, round);
                    return round >= 0;
                }
                // Around the hollow of a Living Tree lies the same land as around its wood.
                if (t.WallType == WallID.LivingWoodUnsafe && !IsSolidPlane(t) && ty < e.Surface && !Wet() && OutsideTrunk(e, z)
                    && (_reliefRead ? _reliefView.At(z, besideTree: true) : Relief3D.At(tx, ty, z, e.Depth, e.Surface, besideTree: true)) != Relief3D.NoClaim)
                    return Buried(e, z, out tileType);
            }
            // Replaceable surface clutter (wild grass etc. at groundTy - 1) must
            // run through the air fill below, or rim hills / mounds leave a
            // hollow air gap under every terrace. Non-solid clutter that fills
            // nothing still returns false below, as before.
            bool inRimHill = ty < e.Surface + 2 && !Sky(e) && Raise(e, z) > 0;
            // An open door keeps the walls around it: the hinge column follows the
            // ClosedDoor rule below, the leaf hangs in what is air when closed.
            bool openDoor = t.HasTile && t.TileType == TileID.OpenDoor;
            bool openLeaf = IsOpenDoorLeaf(t);
            bool asAir = !t.HasTile || openLeaf || (inRimHill && IsNonSolidForRimHill(t)) || (fromHome >= 2 && IsReplaceableSurfaceClutter(t));
            // Furniture and platforms leave the depth behind them sealed like bare air does.
            bool furnished = !asAir && !openDoor && !IsSolidPlane(tx, ty) && !OceanColumn(e);
            if (asAir || furnished)
            {
                // Sky zone: no valley rim / mounds / cavern envelope / organic
                // fill. Skyware (DiscWall) air seals only the house's own
                // front/back walls at HomeZ ± 6, leaving |z - HomeZ| > 6 open
                // sky so the pavilion can be walked all around.
                if (Sky(e))
                {
                    if (t.WallType == WallID.DiscWall && Math.Abs(z - e.HomeZ) == 6)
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
                if (OceanColumn(e))
                {
                    int delta = OceanDelta(e, z);
                    if (delta > 0 && z >= 1 && z <= e.Depth - 2
                        && OceanSandBelow(out int dy, out ushort sand) && dy <= delta)
                    {
                        tileType = sand;
                        return true;
                    }
                    if (e.Depth > 40 && ty >= e.Surface + 2 && ty < e.Underworld && Wet())
                    {
                        if (z == 0 || z == e.Depth - 1)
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
                if (RoomWall())
                {
                    if (ty >= e.Underworld && IsHellRuinedWall(t.WallType))
                    {
                        if (z >= e.HellRoomZMin && z <= e.HellRoomZMax)
                        {
                            if ((z == e.HellRoomZMin || z == e.HellRoomZMax) && VaultCorner()
                                && Flank(out ushort vault))
                            {
                                tileType = vault;
                                return true;
                            }
                            return false;
                        }
                        if (z == e.HellRoomZMin - 1 || z == e.HellRoomZMax + 1)
                        {
                            if (Flank(out ushort shell))
                            {
                                tileType = shell;
                                return true;
                            }
                        }
                        // Outside the shell: fall through to the cavern envelope.
                    }
                    else
                    {
                        // The hollow of an above-ground Living Tree is sealed by
                        // the trunk's rounded shell, not by a slab of every layer.
                        if ((z < e.RoomZMin || z > e.RoomZMax) && e.Depth >= 60 && ty < e.Surface
                            && t.WallType == WallID.LivingWoodUnsafe && !Wet() && OutsideTrunk(e, z))
                            return Buried(e, z, out tileType);
                        if (z < e.RoomZMin || z > e.RoomZMax)
                        {
                            if (Flank(out ushort flank))
                            {
                                tileType = flank;
                                return true;
                            }
                        }
                        if ((z == e.RoomZMin || z == e.RoomZMax) && VaultCorner()
                            && Flank(out ushort vault))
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
                if (e.Depth > 40 && ty >= e.Surface + 2)
                {
                    if (ty >= e.Underworld)
                    {
                        if (Wet())
                        {
                            if (z == 0 || z == e.Depth - 1)
                            {
                                if (CaveRock(out ushort rock))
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
                            int wobble = (int)MathF.Round((Broad(z) - 0.5f) * 6f);
                            if (z == 0 || z == e.Depth - 1
                                || z < e.HellZMin + wobble || z > e.HellZMax + wobble)
                            {
                                if (CaveRock(out ushort rock))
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
                        int wobble = (int)MathF.Round((Broad(z) - 0.5f) * 6f);
                        int funnel = Math.Max(0, (e.Surface + 20 - ty) / 3);
                        if (z < e.UndergroundZMin - funnel + wobble || z > e.UndergroundZMax + funnel + wobble)
                        {
                            if (RoomWall())
                            {
                                if (Flank(out ushort flank))
                                {
                                    tileType = flank;
                                    return true;
                                }
                            }
                            else if (CaveRock(out ushort rock))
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
                    return false; // no relief grows into it
                // Surface natural valley rim hills (Depth >= 60): raise the surface
                // smoothly toward the z edges instead of a floating plank cut-off.
                if (ty < e.Surface + 2 && !Sky(e))
                {
                    int raise = Raise(e, z);
                    if (raise > 0 && !RoomWall()
                        && RimHill(e, z, raise, out tileType))
                        return true;
                }
                if (t.HasTile && inRimHill && !openLeaf)
                    return false; // rim hill only: don't trigger mounds / organic fill over Sunflowers/Trees
                // Gentle valley floor undulation (Depth >= 60, surface air only):
                // broad +1 block meadow mounds, never noisy 1-block spikes.
                if (organic && fromHome >= 6 && Raise(e, z) == 0
                    && !Sky(e) && !Wet() && !RoomWall() && !CaveOpening()
                    && ty + 1 < Main.maxTilesY)
                {
                    NaturalTile below = Natural3D.At(tx, ty + 1);
                    if (below.HasTile && below.TileType < Main.tileSolid.Length
                        && below.TileType < Main.tileSolidTop.Length
                        && Main.tileSolid[below.TileType] && !Main.tileSolidTop[below.TileType]
                        && !IsSkyMaterial(below.TileType) && !IsStructuralTile(below.TileType)
                        && !IsLivingLeaves(below.TileType) && !IsLivingTrunk(below.TileType))
                    {
                        float mound = Mound(e, z);
                        if (mound > 0.70f)
                        {
                            tileType = below.TileType;
                            return true;
                        }
                    }
                }
                if (organic && OrganicFill(e, z, out tileType))
                    return true;
                return false;
            }

            ushort type = t.TileType;
            // Ocean dips: carve ocean sand within 3 rows of water/air above
            // when delta < 0, never punching through (two solid below).
            if (type is TileID.Sand or TileID.HardenedSand or TileID.ShellPile
                && OceanColumn(e) && z >= 1 && z <= e.Depth - 2)
            {
                int delta = OceanDelta(e, z);
                int upDist = OceanUpDist();
                if (delta < 0 && upDist != 0 && upDist <= -delta
                    && IsSolidPlane(tx, ty + 1) && IsSolidPlane(tx, ty + 2))
                    return false;
            }

            // ClosedDoor: solid only at the doorway (HomeZ +/- 1). Flanks get
            // solid jambs inside rooms; on the surface they stay open so the
            // visible door model lines up with the collision.
            if (type == TileID.ClosedDoor || openDoor)
            {
                if (fromHome <= 1)
                {
                    if (openDoor)
                        return false;
                    tileType = type;
                    return true;
                }
                if (ty >= e.Underworld && fromHome > e.HellShellHalf)
                    return false;
                // Sky houses (DiscWall / sky zone): Sunplate jambs only within
                // HomeZ ± 6, matching the Sunplate pavilion shell; air beyond.
                if (t.WallType == WallID.DiscWall || Sky(e))
                {
                    if (fromHome <= 6)
                    {
                        tileType = TileID.Sunplate;
                        return true;
                    }
                    return false;
                }
                if (ty >= e.Surface || (t.WallType != WallID.None && !Main.wallHouse[t.WallType]))
                {
                    if (Flank(out ushort jamb))
                    {
                        tileType = jamb;
                        return true;
                    }
                }
                return false;
            }

            // Ruined tower bricks stand only within the shell (HomeZ ± 11);
            // beyond it the volcanic cavern is open, not a 96-deep slab.
            if (ty >= e.Underworld && type is (TileID.ObsidianBrick or TileID.HellstoneBrick)
                && fromHome > e.HellShellHalf)
                return false;

            bool isTrunk = type == TileID.LivingWood || type == TileID.LivingMahogany;
            bool isCanopy = type == TileID.LeafBlock || type == TileID.LivingMahoganyLeaves;
            // Above ground the trunk is rounded; underground it stays solid.
            if (isTrunk && e.Depth >= 60 && ty < e.Surface && fromHome > 1
                && !BanksLiquid() && OutsideTrunk(e, z))
                return Buried(e, z, out tileType);
            if (BeyondEntrance(e, z))
                return Buried(e, z, out tileType);
            if (isCanopy && fromHome > 0 && !BanksLiquid())
            {
                // Rounded 3D leaf dome: the z allowance tapers to the edges of
                // the 2D crown.
                int baseAllowance = e.Depth >= 60
                    ? 12 - (int)MathF.Floor(Broad(z) * 4f)
                    : 6 - (int)MathF.Floor(Noise(CanopyNoise, 0.09f, 0.09f, z * 0.09f) * 3f);
                LivingProfile(e);
                if (fromHome > (int)MathF.Round(baseAllowance * _livingShape) || fromHome >= 4 && Relief(z) > 0.72f)
                    return Buried(e, z, out tileType);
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
            if (Sky(e))
            {
                if (type == TileID.Sunplate)
                {
                    if (fromHome > 6)
                        return false;
                }
                else
                {
                    ComputeSkySpan(tx, ty, out float midX, out float halfW,
                        out bool isSmallCloud, out bool hasFeature);
                    if (isSmallCloud && type is TileID.Cloud or TileID.RainCloud or TileID.SnowCloud)
                    {
                        float cloudCenterZ;
                        if (hasFeature || e.Depth <= 32)
                        {
                            cloudCenterZ = e.HomeZ;
                        }
                        else
                        {
                            int cloudMargin = 16;
                            uint ch = unchecked((uint)(int)midX * 73856093u
                                ^ (uint)(ty / 12) * 19349663u ^ (uint)Main.worldID);
                            cloudCenterZ = cloudMargin
                                + (ch % (uint)Math.Max(1, e.Depth - 2 * cloudMargin));
                        }
                        float u = Math.Clamp((tx - midX) / Math.Max(2f, halfW), -1f, 1f);
                        float zRad = MathF.Sqrt(Math.Max(0f, 1f - u * u))
                            * Math.Clamp(halfW * 0.85f, 2.5f, 7f)
                            + (Noise(CloudNoise, 0.2f, 0.2f, z * 0.2f) - 0.5f) * 2.2f;
                        if (MathF.Abs(z - cloudCenterZ) > zRad)
                            return false;
                    }
                    else
                    {
                        float u = Math.Clamp((tx - midX) / Math.Max(6f, halfW), -1f, 1f);
                        float baseRad = Math.Clamp(halfW * 0.68f, 9f, 20f);
                        float zRad = MathF.Sqrt(Math.Max(0f, 1f - u * u)) * baseRad
                            + (Noise(IslandNoise, 0.12f, 0.12f, z * 0.12f) - 0.45f) * 3.0f;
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
                        bool hasLiquid = Wet();
                        float limit = hasLiquid ? zRad + 1.5f : zRad;
                        if (fromHome > limit)
                            return false;
                        // Watertight Sky Lakes: rim band stays solid (skip
                        // later organic/rim handling, which is below-surface anyway).
                        if (hasLiquid && fromHome > zRad - 1.5f)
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
            if (ty >= e.Surface - 40 && ty <= e.Surface + 18
                && (type is TileID.Dirt or TileID.Stone or TileID.Mud
                or TileID.Sandstone or TileID.SnowBlock or TileID.IceBlock
                or TileID.Crimstone or TileID.Ebonstone or TileID.CrimsonGrass
                or TileID.CorruptGrass or TileID.HardenedSand)
                && !IsStructuralTile(type) && !Wet()
                && !IsLivingWall(t.WallType))
            {
                int wobble = (int)MathF.Round((Broad(z) - 0.5f) * 4f);
                bool below1 = ty + 1 < Main.maxTilesY
                    && !Natural3D.At(tx, ty + 1).HasTile && HasNaturalCaveWall(tx, ty + 1);
                if (below1 && fromHome <= 11 + wobble)
                    return false;
                bool below2 = ty + 2 < Main.maxTilesY
                    && !Natural3D.At(tx, ty + 2).HasTile && HasNaturalCaveWall(tx, ty + 2);
                if (below2 && IsSolidPlane(tx, ty + 1) && fromHome <= 7 + wobble)
                    return false;
                bool below3 = ty + 3 < Main.maxTilesY
                    && !Natural3D.At(tx, ty + 3).HasTile && HasNaturalCaveWall(tx, ty + 3);
                if (below3 && IsSolidPlane(tx, ty + 1) && IsSolidPlane(tx, ty + 2)
                    && IsSolidPlane(tx, ty - 1) && IsSolidPlane(tx, ty - 2)
                    && fromHome <= 4 + wobble)
                    return false;
            }
            // A rim hill sitting on a surface grass tile buries it: return
            // subsurface instead of a green stripe inside the hillside.
            ushort turf = fromHome >= 2 && CaveDepth3D.OreLawn(tx, ty, e.Surface, type, out ushort lawn) ? lawn : type;
            if ((turf is TileID.Grass or TileID.JungleGrass or TileID.CorruptGrass
                or TileID.CrimsonGrass or TileID.HallowedGrass)
                && !Sky(e) && ty < e.Surface + 2 && Raise(e, z) > 0 && UnderRimHill())
            {
                tileType = turf == TileID.JungleGrass ? TileID.Mud : TileID.Dirt;
                return true;
            }

            // Organic relief: carve cave walls, arches and surface edges on outer
            // layers. Structural tiles, living trees/canopies, ores and liquid
            // basins are exempt (watertight pools).
            if (organic && ty > e.Surface + 4 && !isTrunk && !isCanopy && !IsStructuralTile(type)
                && !Wet() && AirNeighbor() && !NonHouseWall())
            {
                float strength = Math.Clamp((fromHome - 2f) / 6f, 0f, 1f);
                if (Relief(z) > 0.65f - 0.20f * strength)
                    return false;
            }

            tileType = type;
            return true;
        }
    }

    // True when any (x, y) neighbor in the 2D plane is air: cave walls,
    // ceilings and surface edges - exactly what organic relief carves.
    private static bool HasAirNeighborInPlane(int tx, int ty)
    {
        return !IsSolidPlane(tx + 1, ty) || !IsSolidPlane(tx - 1, ty)
            || !IsSolidPlane(tx, ty + 1) || !IsSolidPlane(tx, ty - 1);
    }

    internal static bool IsOpenDoorLeaf(NaturalTile t)
        => t.HasTile && t.TileType == TileID.OpenDoor && t.TileFrameX % 72 is >= 18 and < 54;

    internal static bool IsDoor(ushort type)
        => type is TileID.ClosedDoor or TileID.OpenDoor or TileID.TallGateClosed or TileID.TallGateOpen;

    private static bool IsSolidPlane(int tx, int ty)
        => tx >= 0 && tx < Main.maxTilesX && ty >= 0 && ty < Main.maxTilesY && IsSolidPlane(Natural3D.At(tx, ty));

    // The ground as it is now, which trees grow on.
    private static bool IsLivePlane(int tx, int ty)
        => tx >= 0 && tx < Main.maxTilesX && ty >= 0 && ty < Main.maxTilesY
            && IsSolidPlane(NaturalTile.From(Main.tile[tx, ty]));

    private static bool IsSolidPlane(NaturalTile t)
    {
        if (!t.HasTile)
            return false;
        ushort type = t.TileType;
        if (type == TileID.OpenDoor && !IsOpenDoorLeaf(t))
            return true;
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

    internal static float SmoothNoise(float fx, float fy, float fz)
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

    private static readonly HashSet<long> ActuatedVoxels = new();
    public static bool HasActuatedOffHome => ActuatedVoxels.Count > 0;

    internal static long VoxelKey(int tx, int ty, int z) => Key(tx, ty, z);

    public static bool IsActuated(int tx, int ty, int z)
    {
        if (!InBounds(tx, ty, z))
            return false;
        if (Main.tile[tx, ty].IsActuated && z == Home(tx, ty))
            return true;
        return ActuatedVoxels.Count != 0 && ActuatedVoxels.Contains(Key(tx, ty, z));
    }

    public static void SetActuated(int tx, int ty, int z, bool actuated)
    {
        if (!InBounds(tx, ty, z))
            return;
        if (z == Home(tx, ty))
        {
            Tile t = Main.tile[tx, ty];
            if (t.IsActuated == actuated)
                return;
            EditTiles(tx, ty, () => { Tile mt = Main.tile[tx, ty]; mt.IsActuated = actuated; });
            return;
        }
        long key = Key(tx, ty, z);
        bool changed = actuated ? ActuatedVoxels.Add(key) : ActuatedVoxels.Remove(key);
        if (changed)
            RecordSingleEdit(tx, ty);
    }

    internal static void CopyActuatedOffHome(int minTx, int minTy, int maxTx, int maxTy, HashSet<long> dest)
    {
        dest.Clear();
        if (ActuatedVoxels.Count == 0)
            return;
        foreach (long k in ActuatedVoxels)
        {
            int tx = (int)(k / TxStride);
            long rem = k % TxStride;
            int ty = (int)(rem / TyStride);
            if (tx >= minTx && tx <= maxTx && ty >= minTy && ty <= maxTy)
                dest.Add(k);
        }
    }

    public static bool IsSolid(int tx, int ty, int z)
    {
        if (z < 0 || tx < 0 || tx >= Main.maxTilesX || ty < 0 || ty >= Main.maxTilesY)
            return true;
        Env e = ReadEnv();
        if (z >= e.Depth)
            return true;
        if (Main.tile[tx, ty].IsActuated && z == Home(tx, ty, e.Depth, e.Surface))
            return false;
        if (ActuatedVoxels.Count != 0 && ActuatedVoxels.Contains(Key(tx, ty, z)))
            return false;

        return TryGetTileType(e, tx, ty, z, out ushort type)
            && type < Main.tileSolid.Length && type < Main.tileSolidTop.Length
            && Main.tileSolid[type] && !Main.tileSolidTop[type];
    }

    internal static bool ColumnEdited(int tx, int ty) => OverrideColumns.Contains(Key(tx, ty, 0) >> 8);

    // A block somebody put where the world had none.
    internal static bool IsPlaced(int tx, int ty, int z)
        => (z == Home(tx, ty) || Overrides.TryGetValue(Key(tx, ty, z), out ushort stored) && stored != 0) && !IsSolidPlane(tx, ty);

    // A torch or the like stored off the middle layer.
    internal static bool HasPlacedProp(int tx, int ty, int z)
        => Overrides.TryGetValue(Key(tx, ty, z), out ushort stored) && stored != 0 && OverrideVoxel(stored) == 0;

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
        NaturalTile t = z == Home(tx, ty) ? NaturalTile.From(Main.tile[tx, ty]) : Natural3D.At(tx, ty);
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
        if (Main.tile[tx, ty].IsActuated && z == Home(tx, ty))
            return false;
        if (ActuatedVoxels.Count != 0 && ActuatedVoxels.Contains(Key(tx, ty, z)))
            return false;
        if (ty >= UnderworldY && tx >= 0 && tx < Main.maxTilesX && ty >= 0 && ty < Main.maxTilesY
            && IsHellRuinedWall(Natural3D.At(tx, ty).WallType)
            && (z < HellRoomZMin || z > HellRoomZMax))
            return false;
        if (!Overrides.ContainsKey(Key(tx, ty, z)) && new Column(tx, ty).BeyondEntrance(ReadEnv(), z))
            return false;
        if (type < Main.tileSolidTop.Length && Main.tileSolidTop[type]
            && !TryGetTileType(tx, ty, z, out _)) // sealed: rock or a room's wall, past the platform's end
        {
            tileType = type;
            return true;
        }
        return false;
    }
    // Removes one voxel (and, on the vanilla layer, its 2D tile) and records the edit.
    private static void KillVoxel(int tx, int ty, int z, int tileType)
    {
        bool killTile = z == Home(tx, ty) && Main.tile[tx, ty].HasTile;

        Placing3D.Drop(tx, ty, z, killTile ? -1 : tileType);
        Hazards3D.ClearOffHomePropState(tx, ty, z);
        long key = Key(tx, ty, z);
        ActuatedVoxels.Remove(key);
        SetOverride(key, 0);

        if (killTile)
            EditVoxelTile(tx, ty, () => WorldGen.KillTile(tx, ty, noItem: false));
        else
            RecordSingleEdit(tx, ty);
        LiquidFlow3D.NotifyEdit(tx, ty, z);
        FallingBlocks3D.NotifyEdit(tx, ty, z);
    }

    // Removes an off-Home falling voxel cleanly without dropping an item.
    internal static void DetachFallingVoxel(int tx, int ty, int z)
    {
        long key = Key(tx, ty, z);
        ActuatedVoxels.Remove(key);
        SetOverride(key, 0);
        RecordOverrideEdit(tx, ty, z, 0);
        LiquidFlow3D.NotifyEdit(tx, ty, z);
    }

    // Lands an off-Home falling voxel as a solid block.
    internal static void LandFallingVoxel(int tx, int ty, int z, ushort tileType)
    {
        ushort stored = (ushort)(tileType + 1);
        SetOverride(Key(tx, ty, z), stored);
        RecordOverrideEdit(tx, ty, z, OverrideVoxel(stored));
        LiquidFlow3D.NotifyEdit(tx, ty, z);
    }

    // Converts an existing solid voxel in place (used by grass seeds and Staff/Axe of Regrowth).
    internal static bool ConvertBlock(int tx, int ty, int z, ushort newType)
    {
        if (!InBounds(tx, ty, z) || IsActuated(tx, ty, z))
            return false;
        SetOverride(Key(tx, ty, z), (ushort)(newType + 1));
        if (z == Home(tx, ty) && Main.tile[tx, ty].HasTile)
            EditVoxelTile(tx, ty, () =>
            {
                Tile t = Main.tile[tx, ty];
                t.TileType = newType;
                WorldGen.SquareTileFrame(tx, ty);
            });
        else
            RecordSingleEdit(tx, ty);
        return true;
    }

    // Main.tile changes made by vanilla calls cascade (trees, doors, multi-tile
    // furniture, vines, falling sand), so the edit log records what actually
    // changed: snapshot a window around the target, run the edit, compare.
    private const int WatchSide = 8, WatchAbove = 80, WatchBelow = 60;
    private static ulong[] _watch = Array.Empty<ulong>();

    private static ulong TileSignature(int tx, int ty)
    {
        Tile t = Main.tile[tx, ty];
        ulong signature = (ulong)t.WallType << 48;
        if (!t.HasTile)
            return signature;
        ushort type = t.TileType;
        signature |= 1UL | (ulong)type << 1;
        // Autotile frames of plain blocks do not affect 3D geometry.
        if (type < Main.tileFrameImportant.Length && Main.tileFrameImportant[type])
            signature |= (ulong)(ushort)t.TileFrameX << 17 | (ulong)((ushort)t.TileFrameY & 0x7FFF) << 33;
        signature ^= ((ulong)t.Slope | (t.IsHalfBlock ? 8UL : 0UL) | (t.IsActuated ? 16UL : 0UL)) << 59;
        return signature;
    }

    // Runs a vanilla tile edit aimed at (tx, ty) and records the tiles it changed.
    public static void EditTiles(int tx, int ty, Action edit)
        => EditTiles(new EditRegion(tx, ty, tx, ty), () => { edit(); return false; });

    // Same, for an edit that also changed this voxel's override.
    private static void EditVoxelTile(int tx, int ty, Action edit)
        => EditTiles(new EditRegion(tx, ty, tx, ty), () => { edit(); return true; });

    // `edit` returns true when the target itself must be logged even if its
    // Main.tile cells did not change (overrides were written there).
    internal static void EditTiles(EditRegion target, Func<bool> edit)
    {
        int x0 = Math.Max(0, target.MinTx - WatchSide), x1 = Math.Min(Main.maxTilesX - 1, target.MaxTx + WatchSide);
        int y0 = Math.Max(0, target.MinTy - WatchAbove), y1 = Math.Min(Main.maxTilesY - 1, target.MaxTy + WatchBelow);
        int width = Math.Max(0, x1 - x0 + 1), height = Math.Max(0, y1 - y0 + 1);
        if (_watch.Length < width * height)
            _watch = new ulong[width * height];
        ulong[] before = _watch;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                before[y * width + x] = TileSignature(x0 + x, y0 + y);

        bool logTarget = edit();

        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
        if (logTarget)
            (minX, minY, maxX, maxY) = (target.MinTx, target.MinTy, target.MaxTx, target.MaxTy);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                if (before[y * width + x] == TileSignature(x0 + x, y0 + y))
                    continue;
                minX = Math.Min(minX, x0 + x);
                minY = Math.Min(minY, y0 + y);
                maxX = Math.Max(maxX, x0 + x);
                maxY = Math.Max(maxY, y0 + y);
            }
        }
        if (minX > maxX)
            return;
        if (minX == maxX && minY == maxY)
            RecordSingleEdit(minX, minY);
        else
            NotifyExternalTileEdits(minX, minY, maxX, maxY);
    }

    // Mines a platform voxel (MineBlock skips solidTop tiles).
    public static bool MinePlatform(int tx, int ty, int z)
    {
        if (Chest3D.ProtectsCell(tx, ty, z))
            return false;
        if (!TryGetPlatformType(tx, ty, z, out ushort type))
            return false;

        KillVoxel(tx, ty, z, type);

        try
        {
            SoundEngine.PlaySound(SoundID.Dig);
        }
        catch
        {
            // Sound is best-effort; never break the edit.
        }
        Item3D.RecordDropHint(tx + 0.5f, -ty - 0.5f, z + 0.5f);
        return true;
    }

    // Real Terraria lighting for a tile column, floored so caves stay readable.
    // When underground, applies CaveLight3D's torch boost and cave brightness floor.
    public static Color GetTileLight(int tx, int ty, float minBrightness = 0.28f, bool underground = false)
    {
        try
        {
            Color c = Lighting.GetColor(tx, ty);
            if (underground)
                return CaveLight3D.ApplyUndergroundLight(c, minBrightness);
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
        if (!InBounds(tx, ty, 0))
            return false;
        return Main.tile[tx, ty].HasTile;
    }

    public static bool MineBlock(int tx, int ty, int z)
    {
        if (!InBounds(tx, ty, z) || Chest3D.ProtectsCell(tx, ty, z))
            return false;
        if (Door3D.BreakAt(tx, ty, z))
            return true;
        // The bare block: mud drops mud, with or without grass on it.
        Env e = ReadEnv();
        if (!TryGetTileType(e, tx, ty, z, out ushort type))
            return false;
        if (!Overrides.ContainsKey(Key(tx, ty, z)))
            type = Spread3D.Apply(tx, ty, z, type);

        KillVoxel(tx, ty, z, type);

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
            if (z == Home(tx, ty) || HasLiquidNeighbor(tx, ty))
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

        Item3D.RecordDropHint(tx + 0.5f, -ty - 0.5f, z + 0.5f);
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
        => PlaceProp(tx, ty, z, tileType, 0, 1);

    public static bool PlaceProp(int tx, int ty, int z, int tileType, int style, int direction)
    {
        if (!InBounds(tx, ty, z) || tileType < 0 || tileType > ushort.MaxValue - 1)
            return false;
        // Stations, chests, banks and buff stations are multi-tile objects with a style.
        if (Chest3D.IsChestTile(tileType))
            return Chest3D.Place(tx, ty, z, tileType, style, requireFloor: false);
        if (Crafting3D.IsPlacedObject(tileType))
            return Crafting3D.Place(tx, ty, z, tileType, style, direction);
        if (IsSolid(tx, ty, z) || TryGetOverride(tx, ty, z, out _) || Crafting3D.TryFindAt(tx, ty, z, out _)
            || Chest3D.TryFindAt(tx, ty, z, out _) || Door3D.TryFindAt(tx, ty, z, out _))
            return false;

        SetOverride(Key(tx, ty, z), (ushort)(tileType + 1));

        if (z == Home(tx, ty) && !Main.tile[tx, ty].HasTile)
            EditVoxelTile(tx, ty, () => WorldGen.PlaceTile(tx, ty, tileType, forced: true, style: style));
        else
            RecordSingleEdit(tx, ty);

        try
        {
            SoundEngine.PlaySound(SoundID.Dig);
        }
        catch
        {
            // Sound is best-effort; never break the edit.
        }
        return true;
    }

    // The anchor cell of a 3D crafting station or chest.
    internal static void SetPropCell(int tx, int ty, int z, int tileType)
    {
        SetOverride(Key(tx, ty, z), (ushort)(tileType + 1));
        RecordSingleEdit(tx, ty);
    }

    internal static void ClearPropCell(int tx, int ty, int z)
    {
        SetOverride(Key(tx, ty, z), 0);
        RecordSingleEdit(tx, ty);
    }

    // Removes a non-solid prop placed by PlaceProp at an exact Z layer.
    public static bool MineOverrideProp(int tx, int ty, int z)
    {
        if (Chest3D.TryFindAt(tx, ty, z, out var chest))
            return Chest3D.TryBreak(chest);
        if (Door3D.BreakAt(tx, ty, z))
            return true;
        if (!TryGetOverride(tx, ty, z, out ushort type))
            return false;
        if (type >= Main.tileSolid.Length || type >= Main.tileSolidTop.Length)
            return false;
        if (Main.tileSolid[type] && !Main.tileSolidTop[type])
            return false;

        // Crafting3D drops its placed objects itself.
        bool killTile = z == Home(tx, ty) && Main.tile[tx, ty].HasTile;
        Placing3D.Drop(tx, ty, z, killTile || Crafting3D.IsPlacedObject(type) ? -1 : type);
        Hazards3D.ClearOffHomePropState(tx, ty, z);
        SetOverride(Key(tx, ty, z), 0);

        if (killTile)
            EditVoxelTile(tx, ty, () => WorldGen.KillTile(tx, ty, noItem: false));
        else
            RecordSingleEdit(tx, ty);

        try
        {
            SoundEngine.PlaySound(SoundID.Dig);
        }
        catch
        {
            // Sound is best-effort; never break the edit.
        }
        return true;
    }

    // Collects world positions of torch/campfire overrides within `range`
    // tiles (in the tx/ty plane) of the centre, and refreshes their vanilla
    // 2D light so caves brighten even when the prop sits on an outer Z layer.
    // Every torch around a tile, on the vanilla layer and off it.
    internal static void CollectTorches(int centerTx, int centerTy, int range, List<SmartTools3D.Point3> torches)
    {
        torches.Clear();
        foreach (long key in LightProps)
        {
            int tx = (int)(key / TxStride), ty = (int)(key % TxStride / TyStride), z = (int)(key % TxStride % TyStride);
            if (Math.Abs(tx - centerTx) <= range && Math.Abs(ty - centerTy) <= range
                && TryGetOverride(tx, ty, z, out ushort type) && TileID.Sets.Torch[type])
                torches.Add(new(tx, ty, z));
        }
        for (int tx = Math.Max(0, centerTx - range); tx <= Math.Min(Main.maxTilesX - 1, centerTx + range); tx++)
        for (int ty = Math.Max(0, centerTy - range); ty <= Math.Min(Main.maxTilesY - 1, centerTy + range); ty++)
        {
            Tile tile = Main.tile[tx, ty];
            if (tile.HasTile && TileID.Sets.Torch[tile.TileType])
                torches.Add(new(tx, ty, HomeOf(tx, ty)));
        }
    }

    public static void CollectNearbyLightProps(int centerTx, int centerTy, int range, List<Vector3> outPositions)
        => CollectNearbyLightProps(centerTx, centerTy, range, outPositions, addVanillaLight: true);

    public static void CollectNearbyLightProps(int centerTx, int centerTy, int range, List<Vector3> outPositions, bool addVanillaLight)
    {
        if (outPositions == null)
            return;
        foreach (long key in LightProps)
        {
            int tx = (int)(key / TxStride);
            long rem = key % TxStride;
            int ty = (int)(rem / TyStride);
            int z = (int)(rem % TyStride);
            int dx = tx - centerTx;
            int dy = ty - centerTy;
            if (dx * dx + dy * dy > range * range)
                continue;
            if (TryGetOverride(tx, ty, z, out ushort lightType) && Hazards3D.IsToggleableBuffProp(lightType)
                && !Hazards3D.IsOffHomePropLit(tx, ty, z))
                continue;
            outPositions.Add(new Vector3(tx + 0.5f, -(ty + 0.5f), z + 0.5f));
            if (!addVanillaLight)
                continue;
            try
            {
                float r = 0.95f, g = 0.78f, b = 0.52f;
                int style = TryGetOverride(tx, ty, z, out ushort type) && type == TileID.Torches ? SmartTools3D.TorchStyle(tx, ty, z) : 0;
                if (style > 0)
                    TorchID.TorchColor(style, out r, out g, out b);
                Lighting.AddLight(tx, ty, r, g, b);
            }
            catch
            {
                // Lighting is best-effort; the position list still feeds Warm().
            }
        }
    }

    // The crater of the mod's own bombs, dynamite and grenades.
    public static int CarveSphereCrater(int cx, int cy, int cz, float radius)
        => CarveExplosion(cx, cy, cz, radius, null, false);

    // Carves a vanilla projectile explosion crater through World3D's edit path,
    // respecting vanilla's protected tiles at every depth layer (and walls on HomeZ).
    public static int CarveExplosion(int cx, int cy, int cz, float radius, Projectile source, bool wallSplode)
    {
        if (radius <= 0f)
            return 0;
        int r = (int)Math.Ceiling(radius);
        int carved = 0;
        var area = new EditRegion(cx - r, cy - r, cx + r, cy + r);
        EditTiles(area, () => (carved = CarveExplosionColumns(cx, cy, cz, r, radius * radius, source, wallSplode)) > 0);
        if (carved > 0)
            Item3D.RecordDropHint(cx + 0.5f, -cy - 0.5f, cz + 0.5f);
        return carved;
    }

    private static bool CanExplodeVoxel(int tx, int ty, int z, ushort tileType, int homeZ, Projectile source)
    {
        if (tileType < Main.tileDungeon.Length && Main.tileDungeon[tileType])
            return false;
        if (tileType < TileID.Sets.BasicChest.Length && TileID.Sets.BasicChest[tileType])
            return false;
        if (tileType < TileID.Sets.BasicDresser.Length && TileID.Sets.BasicDresser[tileType])
            return false;
        if (tileType is TileID.Containers or TileID.Containers2 or TileID.DemonAltar or TileID.Dressers
            or TileID.Cobalt or TileID.Mythril or TileID.Adamantite or TileID.Chlorophyte
            or TileID.Palladium or TileID.Orichalcum or TileID.Titanium or TileID.LihzahrdBrick
            or TileID.LihzahrdAltar or TileID.DisplayDoll or TileID.HatRack
            or TileID.ShadowOrbs or TileID.BlueDungeonBrick or TileID.GreenDungeonBrick or TileID.PinkDungeonBrick)
            return false;
        if (!Main.hardMode && tileType is TileID.Meteorite or TileID.Hellstone)
            return false;
        if (!Main.hardMode && tileType == TileID.Hellforge && ty >= Main.UnderworldLayer)
            return false;
        if (Main.getGoodWorld && tileType is TileID.Spikes or TileID.WoodenSpikes)
            return false;
        if (Crafting3D.TryFindAt(tx, ty, z, out _) || (ty > 0 && Crafting3D.TryFindAt(tx, ty - 1, z, out _)))
            return false;
        if (z == homeZ && Main.tile[tx, ty].HasTile)
        {
            if (ty - 1 >= 0 && Main.tile[tx, ty - 1].HasTile)
            {
                ushort above = Main.tile[tx, ty - 1].TileType;
                if (above is TileID.Containers or TileID.Containers2
                    || (above < TileID.Sets.BasicChest.Length && TileID.Sets.BasicChest[above])
                    || (above < TileID.Sets.BasicDresser.Length && TileID.Sets.BasicDresser[above]))
                    return false;
            }
            if (source != null)
            {
                try
                {
                    if (!source.CanExplodeTile(tx, ty))
                        return false;
                }
                catch
                {
                    // Headless runs without loaded mod hooks still honor the vanilla checks above.
                }
            }
        }
        return true;
    }

    private static int CarveExplosionColumns(int cx, int cy, int cz, int r, float r2, Projectile source, bool wallSplode)
    {
        Env e = ReadEnv();
        int carved = 0;
        var drops = new Dictionary<int, int>(); // one stack per item: Main.item has 400 slots
        for (int tx = cx - r; tx <= cx + r; tx++)
        {
            for (int ty = cy - r; ty <= cy + r; ty++)
            {
                int dx = tx - cx;
                int dy = ty - cy;
                if (dx * dx + dy * dy > r2 || !InBounds(tx, ty, 0))
                    continue;

                var column = new Column(tx, ty);
                int home = Home(tx, ty);
                var carvedZs = new List<int>();
                var entrance = DungeonEntrance3D.At(tx, ty, e.Depth);
                int before = carved;
                bool homeBlocked = false;
                int zMax = Math.Min(e.Depth - 1, cz + r);
                for (int z = Math.Max(0, cz - r); z <= zMax; z++)
                {
                    int dz = z - cz;
                    if (dx * dx + dy * dy + dz * dz > r2 || Chest3D.ProtectsCell(tx, ty, z))
                        continue;
                    long key = Key(tx, ty, z);
                    bool placed = Overrides.TryGetValue(key, out ushort stored);
                    ushort voxel = placed ? OverrideVoxel(stored)
                        : entrance.Owned ? entrance.Voxel(z - e.HomeZ) : column.Voxel(e, z);
                    if (voxel == 0)
                        continue;
                    if (!placed)
                        voxel = (ushort)(Spread3D.Apply(tx, ty, z, (ushort)(voxel - 1)) + 1);
                    ushort tileType = (ushort)(voxel - 1);
                    if (!CanExplodeVoxel(tx, ty, z, tileType, home, source))
                    {
                        if (z == home)
                            homeBlocked = true;
                        continue;
                    }
                    carved++;
                    bool vanillaDrops = z == home && Main.tile[tx, ty].HasTile;
                    var (item, stack) = Placing3D.Take(tx, ty, z, vanillaDrops ? -1 : tileType);
                    drops[item] = drops.GetValueOrDefault(item) + stack;
                    ActuatedVoxels.Remove(key);
                    SetOverride(key, 0);
                    if (z == home && Main.tile[tx, ty].HasTile)
                        WorldGen.KillTile(tx, ty, noItem: false);
                    carvedZs.Add(z);
                }
                if (wallSplode && !homeBlocked && Main.tile[tx, ty].WallType > WallID.None)
                {
                    int dzHome = home - cz;
                    if (dx * dx + dy * dy + dzHome * dzHome <= r2)
                    {
                        bool canWall = true;
                        try { canWall = Terraria.ModLoader.WallLoader.CanExplode(tx, ty, Main.tile[tx, ty].WallType); } catch { }
                        if (canWall)
                        {
                            WorldGen.KillWall(tx, ty);
                            carved++;
                        }
                    }
                }
                foreach (int czCarved in carvedZs)
                {
                    LiquidFlow3D.NotifyEdit(tx, ty, czCarved);
                    FallingBlocks3D.NotifyEdit(tx, ty, czCarved);
                }
                if (carved == before)
                    continue;
                try
                {
                    if (HasLiquidNeighbor(tx, ty))
                        Liquid.AddWater(tx, ty);
                }
                catch
                {
                    // Liquid flow is best-effort; never break the carve.
                }
            }
        }
        foreach (var (item, stack) in drops)
            Placing3D.Spawn(cx, cy, item, stack);
        return carved;
    }

    public static bool PlaceBlock(int tx, int ty, int z, int tileType, int style = 0)
    {
        if (!InBounds(tx, ty, z) || tileType < 0 || tileType > ushort.MaxValue - 1)
            return false;
        if (Door3D.IsClosedDoorTile(tileType))
            return Door3D.Place(tx, ty, z, tileType, style);
        if (TryGetTileType(tx, ty, z, out _) || IsPlatform(tx, ty, z) || Crafting3D.TryFindAt(tx, ty, z, out _)
            || Chest3D.TryFindAt(tx, ty, z, out _) || Door3D.TryFindAt(tx, ty, z, out _))
            return false;

        bool placeTile = z == Home(tx, ty) && !Main.tile[tx, ty].HasTile;

        Placing3D.Drop(tx, ty, z, -1); // a torch or other prop this block replaces
        SetOverride(Key(tx, ty, z), (ushort)(tileType + 1));

        if (placeTile)
            EditVoxelTile(tx, ty, () =>
            {
                WorldGen.PlaceTile(tx, ty, tileType, forced: true, style: style);
                WorldGen.SquareTileFrame(tx, ty);
            });
        else
            RecordSingleEdit(tx, ty);

        LiquidFlow3D.NotifyEdit(tx, ty, z);
        FallingBlocks3D.NotifyPlaced(tx, ty, z, (ushort)tileType);

        try
        {
            SoundEngine.PlaySound(SoundID.Dig);
        }
        catch
        {
            // Sound is best-effort; never break the edit.
        }
        return true;
    }
}
