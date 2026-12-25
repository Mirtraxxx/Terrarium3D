using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;

namespace Terrarium3D;

// Backgrounds that follow the land: sculpted rock behind the glass of caves (ReliefRock) and
// ridges with vanilla's art on the horizon (TerracedBiomeRidges). Biomes blend across the
// world instead of switching on the player's zone.
internal sealed class BiomeBackground3D
{
    internal enum BiomeKind : byte
    {
        Forest = 0,
        UndergroundDirt = 1,
        Cavern = 2,
        Jungle = 3,
        Snow = 4,
        Corrupt = 5,
        Crimson = 6,
        Hallow = 7,
        Desert = 8,
        Ocean = 9,
        Mushroom = 10,
        Underworld = 11,
        Count = 12
    }

    internal readonly record struct BiomeSample(
        BiomeKind Primary,
        BiomeKind Secondary,
        float SecondaryWeight,
        Color HazeColor,
        Color DeepShadow,
        Color RidgeColor,
        float GroundY);

    // Compact read-only snapshot captured on the main thread for worker-thread relief meshing.
    internal sealed class UndergroundSlice
    {
        internal const int CellShift = 3; // 8-tile cells
        internal const int CellSize = 1 << CellShift;
        internal int OriginCx, OriginCy, Width, Height;
        internal BiomeKind[] Cells = Array.Empty<BiomeKind>();
        internal readonly Texture2D[] Textures = new Texture2D[(int)BiomeKind.Count];

        internal void Sample(float worldX, float worldY, out BiomeKind primary, out BiomeKind secondary,
            out float secondaryWeight, out Color tint)
        {
            Span<float> w = stackalloc float[(int)BiomeKind.Count];
            float fx = worldX / CellSize - 0.5f;
            float fy = worldY / CellSize - 0.5f;
            int cx0 = (int)MathF.Floor(fx);
            int cy0 = (int)MathF.Floor(fy);
            float tx = fx - cx0;
            float ty = fy - cy0;
            // 3x3 tent filter gives a smooth ~24-tile transition across biome borders.
            for (int dy = -1; dy <= 1; dy++)
            {
                float wy = MathF.Max(0f, 1.35f - MathF.Abs(dy - ty));
                if (wy <= 0f) continue;
                int gy = Math.Clamp(cy0 + dy - OriginCy, 0, Height - 1);
                for (int dx = -1; dx <= 1; dx++)
                {
                    float wx = MathF.Max(0f, 1.35f - MathF.Abs(dx - tx));
                    if (wx <= 0f) continue;
                    int gx = Math.Clamp(cx0 + dx - OriginCx, 0, Width - 1);
                    w[(int)Cells[gy * Width + gx]] += wx * wy;
                }
            }
            PickTopTwo(w, out primary, out secondary, out secondaryWeight, out _, out _, out tint);
        }
    }

    // ---- Palette & texture tables ----

    internal static void PaletteOf(BiomeKind kind, out Color haze, out Color deepShadow, out Color ridge)
    {
        switch (kind)
        {
            case BiomeKind.Jungle:
                haze = new Color(26, 78, 44);
                deepShadow = new Color(10, 26, 15);
                ridge = new Color(56, 122, 50);
                break;
            case BiomeKind.Snow:
                haze = new Color(46, 86, 126);
                deepShadow = new Color(14, 24, 38);
                ridge = new Color(205, 228, 244);
                break;
            case BiomeKind.Corrupt:
                haze = new Color(66, 36, 102);
                deepShadow = new Color(20, 11, 32);
                ridge = new Color(104, 84, 142);
                break;
            case BiomeKind.Crimson:
                haze = new Color(96, 26, 34);
                deepShadow = new Color(30, 9, 12);
                ridge = new Color(156, 60, 66);
                break;
            case BiomeKind.Hallow:
                haze = new Color(78, 46, 112);
                deepShadow = new Color(22, 14, 34);
                ridge = new Color(106, 174, 212);
                break;
            case BiomeKind.Desert:
                haze = new Color(88, 64, 34);
                deepShadow = new Color(26, 18, 10);
                ridge = new Color(216, 190, 132);
                break;
            case BiomeKind.Ocean:
                haze = new Color(30, 74, 112);
                deepShadow = new Color(10, 22, 36);
                ridge = new Color(46, 114, 176);
                break;
            case BiomeKind.Mushroom:
                haze = new Color(24, 58, 134);
                deepShadow = new Color(8, 18, 42);
                ridge = new Color(58, 92, 178);
                break;
            case BiomeKind.Underworld:
                haze = new Color(96, 34, 22);
                deepShadow = new Color(34, 12, 9);
                ridge = new Color(78, 52, 50);
                break;
            case BiomeKind.UndergroundDirt:
                haze = new Color(52, 38, 28);
                deepShadow = new Color(18, 13, 10);
                ridge = new Color(122, 90, 68);
                break;
            case BiomeKind.Cavern:
                haze = new Color(30, 38, 54);
                deepShadow = new Color(11, 14, 22);
                ridge = new Color(110, 114, 124);
                break;
            default: // Forest
                haze = new Color(40, 48, 56);
                deepShadow = new Color(14, 17, 22);
                ridge = new Color(72, 148, 66);
                break;
        }
    }

    internal static Color ReliefRockTint(BiomeKind kind) => kind switch
    {
        BiomeKind.Jungle => new Color(218, 255, 206),
        BiomeKind.Snow => new Color(224, 245, 255),
        BiomeKind.Corrupt => new Color(230, 205, 255),
        BiomeKind.Crimson => new Color(255, 202, 202),
        BiomeKind.Hallow => new Color(242, 218, 255),
        BiomeKind.Desert => new Color(255, 236, 202),
        BiomeKind.Mushroom => new Color(196, 224, 255),
        BiomeKind.Underworld => new Color(255, 204, 188),
        BiomeKind.UndergroundDirt => new Color(244, 230, 216),
        _ => new Color(230, 236, 248),
    };

    internal static int UndergroundTextureId(BiomeKind kind) => kind switch
    {
        BiomeKind.Underworld => 125 + Math.Clamp(Main.hellBackStyle, 0, 2),
        BiomeKind.Mushroom => 65,
        BiomeKind.Snow => Main.iceBackStyle switch
        {
            1 => 117, 2 => 167, 3 => 119, _ => 32
        },
        BiomeKind.Jungle => Main.jungleBackStyle == 0 ? 149 : 156,
        BiomeKind.Corrupt => 193 + Math.Abs(Main.worldID) % 4,
        BiomeKind.Crimson => 188 + Math.Abs(Main.worldID) % 5,
        BiomeKind.Hallow => 197 + Math.Abs(Main.worldID) % 3,
        BiomeKind.Desert => 291,
        BiomeKind.UndergroundDirt => Main.undergroundBackground switch
        {
            3 => 67, 4 => 71, 5 => 74, 6 => 78, 7 => 81, 8 => 84, 9 => 87, 10 => 122, _ => 2
        },
        _ => Main.undergroundBackground switch
        {
            3 => 69, 4 => 72, 5 => 76, 6 => 80, 7 => 82, 8 => 86, 9 => 89, 10 => 124, _ => 3
        }
    };

    internal static (int Far, int Mid, int Near) SurfaceTextureIds(BiomeKind kind)
    {
        static int Pick(int preferred, int fallback) => preferred > 0 ? preferred : fallback;
        static (int, int, int) Set(int[] layers, int far, int mid, int defFar, int defMid, int defNear)
        {
            int l0 = layers is { Length: > 0 } ? layers[0] : -1;
            int l1 = layers is { Length: > 1 } ? layers[1] : -1;
            int l2 = layers is { Length: > 2 } ? layers[2] : -1;
            int last = l2 > 0 ? l2 : l1 > 0 ? l1 : l0;
            if (far > 0 && mid > 0)
                return (far, mid, Pick(last, defNear));
            if (far > 0)
                return (far, Pick(l0 > 0 ? l0 : l1, defMid), Pick(last, defNear));
            if (l0 > 0 || l1 > 0 || l2 > 0)
                return (Pick(l0, defFar), Pick(l1 > 0 ? l1 : l0, defMid), Pick(l2 > 0 ? l2 : l1, defNear));
            return (defFar, defMid, defNear);
        }

        return kind switch
        {
            BiomeKind.Jungle => Set(Main.jungleBG, -1, -1, 59, 60, 61),
            BiomeKind.Snow => Set(Main.snowBG,
                Main.snowMntBG is { Length: > 0 } ? Main.snowMntBG[0] : -1,
                Main.snowMntBG is { Length: > 1 } ? Main.snowMntBG[1] : -1,
                98, 99, 259),
            BiomeKind.Corrupt => Set(Main.corruptBG, 24, -1, 24, 12, 14),
            BiomeKind.Crimson => Set(Main.crimsonBG, WorldGen.crimsonBG == 5 ? -1 : 24, -1, 24, 215, 216),
            BiomeKind.Hallow => Set(Main.hallowBG, WorldGen.hallowBG == 3 ? 246 : -1, -1, 243, 244, 245),
            BiomeKind.Desert => Set(Main.desertBG, WorldGen.desertBG == 4 ? -1 : 23, -1, 23, 108, 109),
            BiomeKind.Ocean => (Pick(Main.oceanBG, 28), -1, -1),
            BiomeKind.Mushroom => (24, 235, -1),
            _ => Set(Main.treeBGSet1,
                Main.treeMntBGSet1 is { Length: > 0 } ? Main.treeMntBGSet1[0] : -1,
                Main.treeMntBGSet1 is { Length: > 1 } ? Main.treeMntBGSet1[1] : -1,
                7, 90, 92)
        };
    }

    private static Texture2D LoadBg(int id)
    {
        if (id == 173)
            id = 251 + (int)(Main.GameUpdateCount / 10 % 4);
        if ((uint)id >= TextureAssets.Background.Length)
            return null;
        var asset = TextureAssets.Background[id];
        if (asset?.IsLoaded != true)
        {
            try { Main.instance?.LoadBackground(id); }
            catch { return null; }
            asset = TextureAssets.Background[id];
        }
        return asset?.IsLoaded == true && asset.Value is { IsDisposed: false } tex ? tex : null;
    }

    // ---- Spatial biome fields (main-thread updated, zero per-frame allocations) ----

    private const int SurfaceStride = 8;
    private const int SurfaceSlots = 256; // 2048 tiles wide
    private readonly int[] _surfKey = new int[SurfaceSlots];
    private readonly int[] _surfGround = new int[SurfaceSlots];
    private readonly BiomeKind[] _surfKind = new BiomeKind[SurfaceSlots];
    private int _surfWorld = int.MinValue;
    private int _surfDepth = -1;

    private const int UgShift = UndergroundSlice.CellShift;
    private const int UgSize = UndergroundSlice.CellSize;
    private const int UgW = 64, UgH = 48; // 512 x 384 tile sliding window
    private readonly long[] _ugKey = new long[UgW * UgH];
    private readonly BiomeKind[] _ugKind = new BiomeKind[UgW * UgH];
    private int _ugWorld = int.MinValue;

    public BiomeBackground3D()
    {
        Array.Fill(_surfKey, int.MinValue);
        Array.Fill(_ugKey, long.MinValue);
    }

    internal static BiomeKind ClassifyTile(ushort tile, ushort wall, int tx, int ty, int groundY, bool underground)
    {
        if (underground && ty >= World3D.UnderworldY - 12)
            return BiomeKind.Underworld;

        // Check tile first, then natural wall.
        BiomeKind fromTile = tile switch
        {
            TileID.MushroomGrass => BiomeKind.Mushroom,
            TileID.SnowBlock or TileID.IceBlock or TileID.Slush => BiomeKind.Snow,
            TileID.CorruptIce => BiomeKind.Corrupt,
            TileID.FleshIce => BiomeKind.Crimson,
            TileID.HallowedIce => BiomeKind.Hallow,
            TileID.JungleGrass or TileID.Mud or TileID.Hive => BiomeKind.Jungle,
            TileID.CorruptGrass or TileID.Ebonstone or TileID.Ebonsand
                or TileID.CorruptHardenedSand or TileID.CorruptSandstone or TileID.CorruptJungleGrass => BiomeKind.Corrupt,
            TileID.CrimsonGrass or TileID.Crimstone or TileID.Crimsand
                or TileID.CrimsonHardenedSand or TileID.CrimsonSandstone or TileID.CrimsonJungleGrass => BiomeKind.Crimson,
            TileID.HallowedGrass or TileID.Pearlstone or TileID.Pearlsand
                or TileID.HallowHardenedSand or TileID.HallowSandstone => BiomeKind.Hallow,
            TileID.Sand or TileID.HardenedSand or TileID.Sandstone or TileID.FossilOre =>
                !underground && World3D.IsOceanBand(tx, groundY) ? BiomeKind.Ocean : BiomeKind.Desert,
            _ => BiomeKind.Count
        };
        if (fromTile != BiomeKind.Count)
            return fromTile;

        BiomeKind fromWall = wall switch
        {
            WallID.MushroomUnsafe or WallID.Mushroom => BiomeKind.Mushroom,
            WallID.SnowWallUnsafe or WallID.IceUnsafe => BiomeKind.Snow,
            WallID.JungleUnsafe or WallID.JungleUnsafe1 or WallID.JungleUnsafe2 or WallID.JungleUnsafe3
                or WallID.JungleUnsafe4 or WallID.MudUnsafe or WallID.HiveUnsafe => BiomeKind.Jungle,
            WallID.EbonstoneUnsafe or WallID.CorruptionUnsafe1 or WallID.CorruptionUnsafe2
                or WallID.CorruptionUnsafe3 or WallID.CorruptionUnsafe4 => BiomeKind.Corrupt,
            WallID.CrimstoneUnsafe or WallID.CrimsonUnsafe1 or WallID.CrimsonUnsafe2
                or WallID.CrimsonUnsafe3 or WallID.CrimsonUnsafe4 => BiomeKind.Crimson,
            WallID.PearlstoneBrick or WallID.HallowUnsafe1 or WallID.HallowUnsafe2
                or WallID.HallowUnsafe3 or WallID.HallowUnsafe4 => BiomeKind.Hallow,
            WallID.HardenedSand or WallID.Sandstone => BiomeKind.Desert,
            _ => BiomeKind.Count
        };
        if (fromWall != BiomeKind.Count)
            return fromWall;

        if (!underground)
            return BiomeKind.Forest;
        return ty >= (int)Main.rockLayer ? BiomeKind.Cavern : BiomeKind.UndergroundDirt;
    }

    internal void UpdateSurface(int px, int depth)
    {
        if (Main.maxTilesX <= 0 || Main.maxTilesY <= 0)
            return;
        if (_surfWorld != Main.worldID || _surfDepth != depth)
        {
            _surfWorld = Main.worldID;
            _surfDepth = depth;
            Array.Fill(_surfKey, int.MinValue);
        }
        int cMin = (px - 960) / SurfaceStride;
        int cMax = (px + 960) / SurfaceStride;
        for (int c = cMin; c <= cMax; c++)
        {
            int slot = ((c % SurfaceSlots) + SurfaceSlots) % SurfaceSlots;
            if (_surfKey[slot] == c)
                continue;
            int rawTx = c * SurfaceStride;
            int tx = Math.Clamp(rawTx, 1, Main.maxTilesX - 2);
            var (ground, material, water, _, _) = HorizonGeometry3D.Snapshot.Probe(tx, depth);
            ushort wall = ground < Main.maxTilesY ? Main.tile[tx, ground].WallType : WallID.None;
            BiomeKind kind = ClassifyTile(material, wall, tx, ground, ground, false);
            if (water > 0f && World3D.IsOceanBand(tx, ground))
            {
                kind = BiomeKind.Ocean;
                ground = (int)MathF.Round(water);
            }
            // Terraria's outer world-edge columns can hold dry filler (e.g. clay/stone) beside the sea.
            // Probe slightly inward so edge and out-of-bounds sea columns continue as Ocean at sea level.
            if (rawTx <= 16 || rawTx >= Main.maxTilesX - 17)
            {
                int probeTx = Math.Clamp(rawTx <= 16 ? 16 : Main.maxTilesX - 17, 1, Main.maxTilesX - 2);
                var (pg, pmat, pwater, _, _) = HorizonGeometry3D.Snapshot.Probe(probeTx, depth);
                if (pwater > 0f && World3D.IsOceanBand(probeTx, pg))
                {
                    kind = BiomeKind.Ocean;
                    ground = (int)MathF.Round(pwater);
                }
                else if (rawTx < 1 || rawTx > Main.maxTilesX - 2)
                {
                    ushort pwall = pg < Main.maxTilesY ? Main.tile[probeTx, pg].WallType : WallID.None;
                    kind = ClassifyTile(pmat, pwall, probeTx, pg, pg, false);
                    ground = pg;
                }
            }
            _surfKey[slot] = c;
            _surfGround[slot] = ground;
            _surfKind[slot] = kind;
        }
    }

    internal BiomeSample SampleSurface(float worldX)
    {
        Span<float> w = stackalloc float[(int)BiomeKind.Count];
        float fc = worldX / SurfaceStride;
        int c0 = (int)MathF.Floor(fc);
        float frac = fc - c0;
        float groundSum = 0f, weightSum = 0f;
        // +/- 48 tiles (13 samples * 8 tiles) smooth tent kernel for gradual biome transitions.
        for (int dc = -6; dc <= 6; dc++)
        {
            float dist = MathF.Abs(dc - frac);
            float wt = MathF.Max(0f, 1f - dist / 6.5f);
            if (wt <= 0f) continue;
            int c = c0 + dc;
            int slot = ((c % SurfaceSlots) + SurfaceSlots) % SurfaceSlots;
            BiomeKind k = _surfKey[slot] == c ? _surfKind[slot] : BiomeKind.Forest;
            int g = _surfKey[slot] == c ? _surfGround[slot] : (int)Main.worldSurface;
            w[(int)k] += wt;
            groundSum += g * wt;
            weightSum += wt;
        }
        PickTopTwo(w, out BiomeKind primary, out BiomeKind secondary, out float secW,
            out Color haze, out Color shadow, out Color ridge);
        float groundY = weightSum > 0f ? groundSum / weightSum : (float)Main.worldSurface;
        return new BiomeSample(primary, secondary, secW, haze, shadow, ridge, groundY);
    }

    internal void UpdateUnderground(int px, int py)
    {
        if (Main.maxTilesX <= 0 || Main.maxTilesY <= 0)
            return;
        if (_ugWorld != Main.worldID)
        {
            _ugWorld = Main.worldID;
            Array.Fill(_ugKey, long.MinValue);
        }
        int cxMin = (px - 120) >> UgShift, cxMax = (px + 120) >> UgShift;
        int cyMin = (py - 88) >> UgShift, cyMax = (py + 88) >> UgShift;
        for (int cy = cyMin; cy <= cyMax; cy++)
        {
            int sy = ((cy % UgH) + UgH) % UgH;
            for (int cx = cxMin; cx <= cxMax; cx++)
            {
                int sx = ((cx % UgW) + UgW) % UgW;
                int idx = sy * UgW + sx;
                long key = ((long)cx << 32) | (uint)cy;
                if (_ugKey[idx] == key)
                    continue;
                _ugKey[idx] = key;
                _ugKind[idx] = ProbeUndergroundCell(cx, cy);
            }
        }
    }

    private static BiomeKind ProbeUndergroundCell(int cx, int cy)
    {
        int baseX = cx << UgShift;
        int baseY = cy << UgShift;
        Span<int> votes = stackalloc int[(int)BiomeKind.Count];
        // Sample 4 sparse points in the 8x8 cell; if a point is open air with no natural
        // wall, scan up/down to the cave's floor or ceiling rock so open caverns inherit
        // their surrounding biome instead of falling back to generic Cavern.
        for (int i = 0; i < 4; i++)
        {
            int tx = Math.Clamp(baseX + ((i & 1) == 0 ? 2 : 6), 1, Main.maxTilesX - 2);
            int ty = Math.Clamp(baseY + (i < 2 ? 2 : 6), 1, Main.maxTilesY - 2);
            BiomeKind k = ProbePointBiome(tx, ty);
            int weight = k is BiomeKind.UndergroundDirt or BiomeKind.Cavern or BiomeKind.Forest ? 1 : 4;
            votes[(int)k] += weight;
        }
        int best = (int)BiomeKind.Cavern, bestVotes = -1;
        for (int i = 0; i < votes.Length; i++)
            if (votes[i] > bestVotes) { bestVotes = votes[i]; best = i; }
        return (BiomeKind)best;
    }

    private static BiomeKind ProbePointBiome(int tx, int ty)
    {
        Tile t = Main.tile[tx, ty];
        if (t.HasTile || t.WallType != WallID.None)
            return ClassifyTile(t.HasTile ? t.TileType : ushort.MaxValue, t.WallType, tx, ty, (int)Main.worldSurface, true);
        // Open cavern air: check nearest floor/ceiling within +/- 24 rows (step 2 for speed).
        for (int dy = 2; dy <= 24; dy += 2)
        {
            int yDown = ty + dy;
            if (yDown < Main.maxTilesY - 1)
            {
                Tile d = Main.tile[tx, yDown];
                if (d.HasTile || d.WallType != WallID.None)
                    return ClassifyTile(d.HasTile ? d.TileType : ushort.MaxValue, d.WallType, tx, yDown, (int)Main.worldSurface, true);
            }
            int yUp = ty - dy;
            if (yUp > 1)
            {
                Tile u = Main.tile[tx, yUp];
                if (u.HasTile || u.WallType != WallID.None)
                    return ClassifyTile(u.HasTile ? u.TileType : ushort.MaxValue, u.WallType, tx, yUp, (int)Main.worldSurface, true);
            }
        }
        return ty >= (int)Main.rockLayer ? BiomeKind.Cavern : BiomeKind.UndergroundDirt;
    }

    internal BiomeSample SampleUnderground(float worldX, float worldY)
    {
        Span<float> w = stackalloc float[(int)BiomeKind.Count];
        float fx = worldX / UgSize - 0.5f;
        float fy = worldY / UgSize - 0.5f;
        int cx0 = (int)MathF.Floor(fx);
        int cy0 = (int)MathF.Floor(fy);
        float tx = fx - cx0;
        float ty = fy - cy0;
        for (int dy = -2; dy <= 2; dy++)
        {
            float wy = MathF.Max(0f, 1f - MathF.Abs(dy - ty) / 2.2f);
            if (wy <= 0f) continue;
            int cy = cy0 + dy;
            int sy = ((cy % UgH) + UgH) % UgH;
            for (int dx = -2; dx <= 2; dx++)
            {
                float wx = MathF.Max(0f, 1f - MathF.Abs(dx - tx) / 2.2f);
                if (wx <= 0f) continue;
                int cx = cx0 + dx;
                int sx = ((cx % UgW) + UgW) % UgW;
                int idx = sy * UgW + sx;
                long key = ((long)cx << 32) | (uint)cy;
                BiomeKind k = _ugKey[idx] == key ? _ugKind[idx] : BiomeKind.Cavern;
                w[(int)k] += wx * wy;
            }
        }
        PickTopTwo(w, out BiomeKind primary, out BiomeKind secondary, out float secW,
            out Color haze, out Color shadow, out Color ridge);
        return new BiomeSample(primary, secondary, secW, haze, shadow, ridge, (float)Main.worldSurface);
    }

    internal UndergroundSlice CaptureUndergroundSlice(Rectangle core, UndergroundSlice reuse)
    {
        int cx0 = (core.Left >> UgShift) - 2;
        int cy0 = (core.Top >> UgShift) - 2;
        int cx1 = (core.Right >> UgShift) + 2;
        int cy1 = (core.Bottom >> UgShift) + 2;
        int w = cx1 - cx0 + 1, h = cy1 - cy0 + 1;
        var slice = reuse ?? new UndergroundSlice();
        slice.OriginCx = cx0;
        slice.OriginCy = cy0;
        slice.Width = w;
        slice.Height = h;
        if (slice.Cells.Length < w * h)
            slice.Cells = new BiomeKind[w * h];
        Array.Clear(slice.Textures);
        for (int y = 0; y < h; y++)
        {
            int cy = cy0 + y;
            int sy = ((cy % UgH) + UgH) % UgH;
            for (int x = 0; x < w; x++)
            {
                int cx = cx0 + x;
                int sx = ((cx % UgW) + UgW) % UgW;
                int idx = sy * UgW + sx;
                long key = ((long)cx << 32) | (uint)cy;
                if (_ugKey[idx] != key)
                {
                    _ugKey[idx] = key;
                    _ugKind[idx] = ProbeUndergroundCell(cx, cy);
                }
                BiomeKind k = _ugKind[idx];
                slice.Cells[y * w + x] = k;
                if (slice.Textures[(int)k] == null)
                    slice.Textures[(int)k] = LoadBg(UndergroundTextureId(k));
            }
        }
        return slice;
    }

    private static void PickTopTwo(ReadOnlySpan<float> w, out BiomeKind primary, out BiomeKind secondary,
        out float secW, out Color haze, out Color shadow, out Color ridge)
    {
        int p = 0, s = 0;
        float pw = -1f, sw = -1f, sum = 0f;
        Vector3 hazeAcc = Vector3.Zero, shadowAcc = Vector3.Zero, ridgeAcc = Vector3.Zero;
        for (int i = 0; i < w.Length; i++)
        {
            float wi = w[i];
            if (wi <= 0f) continue;
            sum += wi;
            PaletteOf((BiomeKind)i, out Color h, out Color sh, out Color r);
            hazeAcc += h.ToVector3() * wi;
            shadowAcc += sh.ToVector3() * wi;
            ridgeAcc += r.ToVector3() * wi;
            if (wi > pw) { sw = pw; s = p; pw = wi; p = i; }
            else if (wi > sw) { sw = wi; s = i; }
        }
        if (sum <= 1e-5f)
        {
            primary = secondary = BiomeKind.Forest;
            secW = 0f;
            PaletteOf(BiomeKind.Forest, out haze, out shadow, out ridge);
            return;
        }
        primary = (BiomeKind)p;
        secondary = sw > 0f ? (BiomeKind)s : primary;
        float raw = sw > 0f ? sw / (pw + sw) : 0f;
        secW = raw < 0.03f ? 0f : MathHelper.SmoothStep(0f, 1f, raw);
        float inv = 1f / sum;
        haze = new Color(hazeAcc * inv);
        shadow = new Color(shadowAcc * inv);
        ridge = new Color(ridgeAcc * inv);
    }

    // ---- Deterministic smooth noise (world-locked, allocation-free) ----

    private static float Hash2(int x, int y, int seed)
    {
        uint h = (uint)(x * 374761393 + y * 668265263 + seed * 1442695041);
        h = (h ^ (h >> 13)) * 1274126177u;
        return (h ^ (h >> 16)) * (1f / 4294967296f);
    }

    internal static float SmoothNoise(float x, float y, int seed)
    {
        int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
        float tx = x - x0, ty = y - y0;
        tx = tx * tx * (3f - 2f * tx);
        ty = ty * ty * (3f - 2f * ty);
        float a = Hash2(x0, y0, seed), b = Hash2(x0 + 1, y0, seed);
        float c = Hash2(x0, y0 + 1, seed), d = Hash2(x0 + 1, y0 + 1, seed);
        return MathHelper.Lerp(MathHelper.Lerp(a, b, tx), MathHelper.Lerp(c, d, tx), ty);
    }

    // =========================================================================
    // UNDERGROUND: sculpted relief rock behind the glass
    // =========================================================================

    private static float ReliefDepth(BiomeKind kind, float x, float y, int side)
    {
        int seed = 41 + side * 17;
        float broad = SmoothNoise(x * 0.085f, y * 0.095f, seed);
        float mid = SmoothNoise(x * 0.19f, y * 0.21f, seed + 5);
        float raw = kind switch
        {
            // Faceted crystalline glacial terraces
            BiomeKind.Snow => MathF.Floor((broad * 0.72f + mid * 0.28f) * 4f) / 4f * 0.75f + mid * 0.25f,
            // Terraced mossy overhangs and gentle vertical root ribs
            BiomeKind.Jungle => broad * 0.58f + (0.5f + 0.5f * MathF.Sin(y * 0.34f + broad * 2.5f)) * 0.24f + mid * 0.18f,
            // Organic ribbed ridges and vertical cavern veins
            BiomeKind.Crimson or BiomeKind.Corrupt => SmoothNoise(x * 0.17f, y * 0.075f, seed + 9) * 0.72f + mid * 0.28f,
            // Stratified sandstone ledges
            BiomeKind.Desert => MathF.Floor(SmoothNoise(x * 0.05f, y * 0.24f, seed + 3) * 4.5f) / 4.5f,
            // Rounded sedimentary boulders & ledges
            _ => broad * 0.70f + mid * 0.30f
        };
        return Math.Clamp(raw, 0f, 1f);
    }

    internal static void EmitReliefChunk(Renderer3D.ChunkMesh mesh, UndergroundSlice slice, int surfaceY)
    {
        if (slice == null)
            return;
        int depth = mesh.Depth;
        // Relief sculpts strictly OUTWARD behind the outer glass (z <= -0.06 and z >= depth + 0.06),
        // pinned to the glass face at every solid border cell. Zero protrusion into playable [0, depth],
        // so nobody can walk into it and nothing reachable can ever be hidden or clipped by it.
        const float glassOffset = 0.06f;
        const float maxProtrude = 5.4f;
        ushort[] grid = mesh.Grid;
        var cells = mesh.Cells;
        int gridW = Renderer3D.GridWidth;

        bool IsSolidCell(int tx, int ty, int z)
        {
            if (tx < mesh.Padded.Left || tx >= mesh.Padded.Right || ty < mesh.Padded.Top || ty >= mesh.Padded.Bottom)
                return false;
            int tile = (ty - mesh.Padded.Y) * gridW + tx - mesh.Padded.X;
            return (cells[grid[tile * depth + z]].Flags & Renderer3D.CellFlags.Solid) != 0;
        }

        // Pin vertices touching any solid boundary cell so the sculpted alcove seals seamlessly
        // against the outer voxel faces and matches identically across adjacent chunk borders.
        bool PinsToGlass(int vx, int vy, int edgeZ)
            => IsSolidCell(vx - 1, vy - 1, edgeZ) || IsSolidCell(vx, vy - 1, edgeZ)
            || IsSolidCell(vx - 1, vy, edgeZ) || IsSolidCell(vx, vy, edgeZ);

        // Step 2x2 tiles: sculpted rocky facets at ~1/4 the grid resolution of per-tile quads.
        const int step = 2;
        for (int side = 0; side < 2; side++)
        {
            bool back = side == 1;
            int edgeZ = back ? depth - 1 : 0;
            Renderer3D.Layer baseLayer = back ? Renderer3D.Layer.BiomeBack : Renderer3D.Layer.BiomeFront;
            Renderer3D.Layer blendLayer = back ? Renderer3D.Layer.BiomeBlendBack : Renderer3D.Layer.BiomeBlendFront;

            for (int ty = mesh.Core.Top; ty < mesh.Core.Bottom; ty += step)
            {
                if (ty + step <= surfaceY)
                    continue;
                int y1 = Math.Min(ty + step, mesh.Core.Bottom);
                int y0 = Math.Max(ty, surfaceY);
                if (y1 <= y0) continue;

                for (int tx = mesh.Core.Left; tx < mesh.Core.Right; tx += step)
                {
                    int x1 = Math.Min(tx + step, mesh.Core.Right);
                    int lightTx = -1, lightTy = 0; // an open cell in front, the one its light comes from
                    for (int sy = y0; sy < y1 && lightTx < 0; sy++)
                        for (int sx = tx; sx < x1 && lightTx < 0; sx++)
                            if (!IsSolidCell(sx, sy, edgeZ))
                                (lightTx, lightTy) = (sx, sy);
                    if (lightTx < 0)
                        continue;

                    slice.Sample(tx + 1f, (y0 + y1) * 0.5f, out BiomeKind primary, out BiomeKind secondary,
                        out float secW, out _);
                    Texture2D texA = slice.Textures[(int)primary];
                    if (texA == null)
                        continue;
                    Texture2D texB = secW > 0.04f ? slice.Textures[(int)secondary] : null;

                    float SampleZ(int vx, int vy, out float recede)
                    {
                        if (PinsToGlass(vx, vy, edgeZ))
                        {
                            recede = 0f;
                            return back ? (depth + glassOffset) : -glassOffset;
                        }
                        slice.Sample(vx, vy, out BiomeKind vp, out BiomeKind vs, out float vw, out _);
                        float h = ReliefDepth(vp, vx, vy, side);
                        if (vw > 0.02f)
                            h = MathHelper.Lerp(h, ReliefDepth(vs, vx, vy, side), vw);
                        float surfFade = Math.Clamp((vy - surfaceY) / 4f, 0.25f, 1f);
                        recede = (0.4f + h * (maxProtrude - 0.4f)) * surfFade;
                        return back ? (depth + glassOffset + recede) : (-glassOffset - recede);
                    }

                    // Four corners of the sculpted 2x2 rock alcove behind the glass.
                    float z00 = SampleZ(tx, y0, out float r00);
                    float z10 = SampleZ(x1, y0, out float r10);
                    float z11 = SampleZ(x1, y1, out float r11);
                    float z01 = SampleZ(tx, y1, out float r01);
                    Vector3 p00 = new(tx, -y0, z00);
                    Vector3 p10 = new(x1, -y0, z10);
                    Vector3 p11 = new(x1, -y1, z11);
                    Vector3 p01 = new(tx, -y1, z01);

                    int tileIdx = (lightTy - mesh.Padded.Y) * gridW + lightTx - mesh.Padded.X;
                    Color rawLight = mesh.TileLight[tileIdx];
                    Vector3 baseLight = rawLight.ToVector3();
                    uint cell = VoxelLight3D.PackCell(lightTx - mesh.Core.Left, lightTy - mesh.Core.Top, edgeZ);

                    Vector3 tintA = ReliefRockTint(primary).ToVector3();
                    Vector3 tintB = ReliefRockTint(secondary).ToVector3();
                    Vector3 rockTint = secW > 0.02f ? Vector3.Lerp(tintA, tintB, secW) : tintA;

                    // Subtle facet shading bounded strictly to <= 1.0 so unlit rock never glows.
                    Vector3 lightDir = Vector3.Normalize(new Vector3(0.28f, 0.62f, back ? -0.73f : 0.73f));
                    Vector3 ShadeTri(Vector3 a, Vector3 b, Vector3 c, float avgRecede)
                    {
                        Vector3 n = Vector3.Cross(b - a, c - a);
                        float len = n.Length();
                        if (len > 1e-5f) n /= len;
                        else n = back ? -Vector3.UnitZ : Vector3.UnitZ;
                        if (back && n.Z > 0f || !back && n.Z < 0f) n = -n;
                        float ndl = Vector3.Dot(n, lightDir) * 0.5f + 0.5f;
                        // Deeper alcoves sit slightly darker in shadow; rim facets catch cave light.
                        float recedeFrac = Math.Clamp(avgRecede / maxProtrude, 0f, 1f);
                        float ao = 1f - 0.22f * recedeFrac;
                        float shade = (0.78f + 0.22f * ndl) * ao;
                        return rockTint * shade;
                    }

                    // World-locked UVs shifted gently by relief depth so facets avoid stretching.
                    float invW = 16f / Math.Max(1, texA.Width);
                    float invH = 16f / Math.Max(1, texA.Height);
                    Vector2 Uv(float vx, float vy, float vz) => new((vx + vz * 0.20f) * invW, (vy + vz * 0.12f) * invH);

                    Vector2 uv00 = Uv(tx, y0, r00), uv10 = Uv(x1, y0, r10);
                    Vector2 uv11 = Uv(x1, y1, r11), uv01 = Uv(tx, y1, r01);

                    Vector3 c1 = ShadeTri(p00, p10, p11, (r00 + r10 + r11) / 3f);
                    Vector3 c2 = ShadeTri(p00, p11, p01, (r00 + r11 + r01) / 3f);

                    void AddTri(Renderer3D.ChunkMesh.BucketData dst, Vector3 a, Vector3 b, Vector3 c,
                        Vector2 ua, Vector2 ub, Vector2 uc, Vector3 tint, float opacity = 1f)
                    {
                        Color col = new Color(baseLight * tint) * opacity, scale = new Color(tint) * opacity;
                        dst.Faces.Add(new(a, col, ua));
                        dst.Faces.Add(new(b, col, ub));
                        dst.Faces.Add(new(c, col, uc));
                        dst.AddTriMeta(scale, scale, scale, cell);
                    }

                    var bucketA = mesh.BucketInfo(baseLayer, (ushort)primary, texA);
                    if (back)
                    {
                        AddTri(bucketA, p00, p10, p11, uv00, uv10, uv11, c1);
                        AddTri(bucketA, p00, p11, p01, uv00, uv11, uv01, c2);
                    }
                    else
                    {
                        AddTri(bucketA, p10, p00, p01, uv10, uv00, uv01, c1);
                        AddTri(bucketA, p10, p01, p11, uv10, uv01, uv11, c2);
                    }

                    if (texB != null && texB != texA)
                    {
                        // Nudge blend layer 0.02 toward player — still strictly outside [0, depth] (>= depth+0.04 or <= -0.04).
                        Vector3 nudge = new(0f, 0f, back ? -0.02f : 0.02f);
                        float invWb = 16f / Math.Max(1, texB.Width);
                        float invHb = 16f / Math.Max(1, texB.Height);
                        Vector2 UvB(float vx, float vy, float vz) => new((vx + vz * 0.20f) * invWb, (vy + vz * 0.12f) * invHb);
                        var bucketB = mesh.BucketInfo(blendLayer, (ushort)secondary, texB);
                        if (back)
                        {
                            AddTri(bucketB, p00 + nudge, p10 + nudge, p11 + nudge, UvB(tx, y0, r00), UvB(x1, y0, r10), UvB(x1, y1, r11), c1, secW);
                            AddTri(bucketB, p00 + nudge, p11 + nudge, p01 + nudge, UvB(tx, y0, r00), UvB(x1, y1, r11), UvB(tx, y1, r01), c2, secW);
                        }
                        else
                        {
                            AddTri(bucketB, p10 + nudge, p00 + nudge, p01 + nudge, UvB(x1, y0, r10), UvB(tx, y0, r00), UvB(tx, y1, r01), c1, secW);
                            AddTri(bucketB, p10 + nudge, p01 + nudge, p11 + nudge, UvB(x1, y0, r10), UvB(tx, y1, r01), UvB(x1, y1, r11), c2, secW);
                        }
                    }
                }
            }
        }
    }

    // CaveLight3D.UndergroundFog owns fog distance (fogStart/fogEnd) and brightness.
    // The biome may only tint the color while preserving its peak luminance.
    internal void GetUndergroundFog(UndergroundBackgroundStyle mode, Vector3 eye, Vector3 forward, bool inHell,
        ref float fogStart, ref float fogEnd, ref Vector3 fogColor)
    {
        if (inHell || mode == UndergroundBackgroundStyle.Today)
            return;
        float baseLum = MathF.Max(fogColor.X, MathF.Max(fogColor.Y, fogColor.Z));
        if (baseLum <= 1e-4f)
            return;
        var here = SampleUnderground(eye.X, -eye.Y);
        var ahead = SampleUnderground(eye.X + forward.X * 26f, -(eye.Y + forward.Y * 18f));
        Vector3 rawBiome = Vector3.Lerp(here.HazeColor.ToVector3(), ahead.HazeColor.ToVector3(), 0.38f);
        float biomePeak = MathF.Max(rawBiome.X, MathF.Max(rawBiome.Y, rawBiome.Z));
        if (biomePeak <= 1e-4f)
            return;
        Vector3 hue = rawBiome / biomePeak;
        Vector3 tinted = Vector3.Lerp(fogColor, hue * baseLum, 0.72f);
        float tintedPeak = MathF.Max(tinted.X, MathF.Max(tinted.Y, tinted.Z));
        if (tintedPeak > 1e-4f)
            fogColor = tinted * (baseLum / tintedPeak);
    }

    private VertexPositionColorTexture[] _scratch = new VertexPositionColorTexture[4096];

    private void CopyToScratch(List<VertexPositionColorTexture> list)
    {
        if (_scratch.Length < list.Count)
            _scratch = new VertexPositionColorTexture[Math.Max(_scratch.Length * 2, list.Count)];
        list.CopyTo(_scratch, 0);
    }

    // =========================================================================
    // SURFACE: vanilla art on the horizon, blended across biomes
    // =========================================================================

    private readonly List<VertexPositionColorTexture>[] _surfKindBatches = InitKindBatches();
    private const int StripStep = 16;
    private const int CapSegments = 16;
    private readonly List<Vector3> _loopPos = new(256);
    private readonly List<float> _loopX = new(256);
    private readonly List<float> _loopArc = new(256);
    private readonly List<float> _loopAlpha = new(256);
    private readonly List<float> _loopWeights = new(256 * (int)BiomeKind.Count);
    private readonly List<Color> _loopRidge = new(256);
    private readonly List<VertexPositionColorTexture> _skirtVerts = new(1024);
    private readonly List<VertexPositionColorTexture> _seaVerts = new(512);

    // Cached world-X surface samples shared across all 3 layers in a single frame.
    private int _wallGridStart = int.MinValue;
    private int _wallGridCount;
    private float[] _wallWeights = Array.Empty<float>();
    private float[] _wallGround = Array.Empty<float>();
    private Color[] _wallRidge = Array.Empty<Color>();

    private static List<VertexPositionColorTexture>[] InitKindBatches()
    {
        var arr = new List<VertexPositionColorTexture>[(int)BiomeKind.Count];
        for (int i = 0; i < arr.Length; i++)
            arr[i] = new List<VertexPositionColorTexture>(128);
        return arr;
    }

    private void SampleSurfaceWeights(float worldX, Span<float> dest, out float groundY, out Color ridge)
    {
        dest.Clear();
        float fc = worldX / SurfaceStride;
        int c0 = (int)MathF.Floor(fc);
        float frac = fc - c0;
        float groundSum = 0f, weightSum = 0f;
        Vector3 ridgeAcc = Vector3.Zero;
        // +/- 48 tiles smooth tent kernel: continuous across every biome boundary.
        for (int dc = -6; dc <= 6; dc++)
        {
            float dist = MathF.Abs(dc - frac);
            float wt = MathF.Max(0f, 1f - dist / 6.5f);
            if (wt <= 0f) continue;
            int c = c0 + dc;
            int slot = ((c % SurfaceSlots) + SurfaceSlots) % SurfaceSlots;
            BiomeKind k = _surfKey[slot] == c ? _surfKind[slot] : BiomeKind.Forest;
            int g = _surfKey[slot] == c ? _surfGround[slot] : (int)Main.worldSurface;
            dest[(int)k] += wt;
            groundSum += g * wt;
            weightSum += wt;
            PaletteOf(k, out _, out _, out Color r);
            ridgeAcc += r.ToVector3() * wt;
        }
        if (weightSum > 1e-5f)
        {
            float inv = 1f / weightSum;
            for (int i = 0; i < dest.Length; i++)
                dest[i] *= inv;
            groundY = groundSum * inv;
            ridge = new Color(ridgeAcc * inv);
        }
        else
        {
            dest[(int)BiomeKind.Forest] = 1f;
            groundY = (float)Main.worldSurface;
            PaletteOf(BiomeKind.Forest, out _, out _, out ridge);
        }
    }

    private void CacheWallColumns(int gridStart, int count)
    {
        const int kinds = (int)BiomeKind.Count;
        if (_wallWeights.Length < count * kinds)
            _wallWeights = new float[count * kinds];
        if (_wallGround.Length < count)
        {
            _wallGround = new float[count];
            _wallRidge = new Color[count];
        }
        _wallGridStart = gridStart;
        _wallGridCount = count;
        for (int i = 0; i < count; i++)
        {
            float wx = gridStart + i * StripStep;
            SampleSurfaceWeights(wx, _wallWeights.AsSpan(i * kinds, kinds), out _wallGround[i], out _wallRidge[i]);
        }
    }

    internal static (float ZOut, float XSpan, float Height, float Mist, float SinkBase, float RidgeLift) SurfaceLayerSpec(int layerSlot) => layerSlot switch
    {
        0 => (270f, 560f, 205f, 0.30f, 26f, 0f),
        1 => (195f, 520f, 145f, 0.16f, 18f, 2f),
        _ => (132f, 480f, 96f, 0.06f, 12f, 6f),
    };

    private static int PickSurfaceId(BiomeKind kind, int layerSlot)
    {
        var (far, mid, near) = SurfaceTextureIds(kind);
        return layerSlot switch
        {
            0 => far,
            1 => mid,
            _ => near
        };
    }

    // World-fixed horizon walls along both glass sides (z = -zOut and z = depth + zOut),
    // joined by curved haze-faded end caps so walking leaves every painted mountain and tree
    // anchored in world space with natural 3D parallax and zero gaps in any look direction.
    internal void DrawSurfaceAnchoredLayers(GraphicsDevice gd, BasicEffect effect, Texture2D white,
        Vector3 eye, float playerX, int depth, Color skyTint, Color haze)
    {
        float warmth = Math.Clamp((skyTint.R - skyTint.B) / 140f, 0f, 1f);
        float whiteMix = Main.dayTime ? 0.44f * Weather3D.Clearness * (1f - 0.85f * warmth) : 0f;
        Color mountainTint = Color.Lerp(skyTint, Color.White, whiteMix);

        int maxSpan = (int)SurfaceLayerSpec(0).XSpan;
        int gridStart = (int)MathF.Floor((eye.X - maxSpan) / StripStep) * StripStep;
        int gridEnd = (int)MathF.Ceiling((eye.X + maxSpan) / StripStep) * StripStep;
        CacheWallColumns(gridStart, (gridEnd - gridStart) / StripStep + 1);

        for (int slot = 0; slot < 3; slot++)
        {
            var spec = SurfaceLayerSpec(slot);
            DrawBiomeLayer(gd, effect, white, eye.X, depth, slot,
                spec.ZOut, spec.XSpan, spec.Height, spec.Mist, spec.SinkBase, spec.RidgeLift,
                mountainTint, haze, slot == 0);
        }
    }

    // Builds world-locked side-wall and end-cap geometry for one layer. Separated from GPU draw
    // so headless tests can inspect vertex positions, UVs, colors, and loop closure directly.
    internal void BuildSurfaceLayer(float eyeX, int depth, int layerSlot,
        float zOut, float xSpan, float height, float sinkBase, float ridgeLift,
        Color mountainTint, Color haze, bool buildSkirt, Func<int, (int Width, int Height)> texSize)
    {
        const int kinds = (int)BiomeKind.Count;
        for (int k = 0; k < kinds; k++)
            _surfKindBatches[k].Clear();
        _skirtVerts.Clear();
        _seaVerts.Clear();
        _loopPos.Clear();
        _loopX.Clear();
        _loopArc.Clear();
        _loopAlpha.Clear();
        _loopWeights.Clear();
        _loopRidge.Clear();

        int x0 = (int)MathF.Floor((eyeX - xSpan) / StripStep) * StripStep;
        int x1 = (int)MathF.Ceiling((eyeX + xSpan) / StripStep) * StripStep;
        int colCount = (x1 - x0) / StripStep + 1;
        if (_wallGridStart == int.MinValue || x0 < _wallGridStart || x0 + (colCount - 1) * StripStep > _wallGridStart + (_wallGridCount - 1) * StripStep)
            CacheWallColumns(x0, colCount);

        int baseCol = (x0 - _wallGridStart) / StripStep;
        float zCenter = depth * 0.5f;
        float zRad = depth * 0.5f + zOut;

        void PushVertex(Vector3 pos, float wx, float arc, float capFade, int wallCol)
        {
            _loopPos.Add(pos);
            _loopX.Add(wx);
            _loopArc.Add(arc);
            _loopAlpha.Add(capFade);
            _loopRidge.Add(_wallRidge[wallCol]);
            int src = wallCol * kinds;
            for (int k = 0; k < kinds; k++)
                _loopWeights.Add(_wallWeights[src + k]);
        }

        // North wall (z = -zOut): x0 -> x1, fixed world X.
        for (int i = 0; i < colCount; i++)
        {
            int c = baseCol + i;
            float wx = x0 + i * StripStep;
            PushVertex(new Vector3(wx, -_wallGround[c] - sinkBase + ridgeLift, -zOut), wx, wx, 1f, c);
        }

        // East curved cap: (x1, -zOut) -> (x1 + zRad, zCenter) -> (x1, depth + zOut).
        int eastCol = baseCol + colCount - 1;
        float eastY = -_wallGround[eastCol] - sinkBase + ridgeLift;
        for (int i = 1; i < CapSegments; i++)
        {
            float t = i / (float)CapSegments;
            float ang = -MathF.PI * 0.5f + t * MathF.PI;
            float cx = x1 + MathF.Cos(ang) * zRad;
            float cz = zCenter + MathF.Sin(ang) * zRad;
            float edge = MathF.Min(t, 1f - t) * 2f;
            float fade = 1f - MathHelper.SmoothStep(0f, 1f, edge);
            // Mirror arc from each wall corner into the faded apex so neither corner compresses UVs.
            float arc = x1 + (t <= 0.5f ? t : 1f - t) * MathF.PI * zRad;
            PushVertex(new Vector3(cx, eastY, cz), cx, arc, fade, eastCol);
        }

        // South wall (z = depth + zOut): x1 -> x0, fixed world X.
        for (int i = colCount - 1; i >= 0; i--)
        {
            int c = baseCol + i;
            float wx = x0 + i * StripStep;
            PushVertex(new Vector3(wx, -_wallGround[c] - sinkBase + ridgeLift, depth + zOut), wx, wx, 1f, c);
        }

        // West curved cap: (x0, depth + zOut) -> (x0 - zRad, zCenter) -> (x0, -zOut).
        int westCol = baseCol;
        float westY = -_wallGround[westCol] - sinkBase + ridgeLift;
        for (int i = 1; i < CapSegments; i++)
        {
            float t = i / (float)CapSegments;
            float ang = MathF.PI * 0.5f + t * MathF.PI;
            float cx = x0 + MathF.Cos(ang) * zRad;
            float cz = zCenter + MathF.Sin(ang) * zRad;
            float edge = MathF.Min(t, 1f - t) * 2f;
            float fade = 1f - MathHelper.SmoothStep(0f, 1f, edge);
            float arc = x0 - (t <= 0.5f ? t : 1f - t) * MathF.PI * zRad;
            PushVertex(new Vector3(cx, westY, cz), cx, arc, fade, westCol);
        }

        int n = _loopPos.Count;

        // Grounded biome-colored skirt seals the entire perimeter so sky islands and tall towers
        // never expose an open sky gap beneath the hills.
        if (buildSkirt)
        {
            Vector3 lightTint = Weather3D.LightTint();
            float dayScale = Main.dayTime ? 1f : 0.45f;
            Vector3 up = Vector3.Up * 8f;
            Vector3 down = Vector3.Down * 420f;
            Color seaNear = Color.Lerp(new Color(HorizonGeometry3D.Blue.ToVector3() * lightTint * dayScale), haze, 0.28f);
            Color seaFar = Color.Lerp(seaNear, haze, 0.85f);
            int ridgeFar = Ridge3D.Deep;
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                Vector3 a = _loopPos[i], b = _loopPos[j];
                Color ca = Color.Lerp(new Color(_loopRidge[i].ToVector3() * lightTint * dayScale), haze, 0.36f);
                Color cb = Color.Lerp(new Color(_loopRidge[j].ToVector3() * lightTint * dayScale), haze, 0.36f);
                // Gently haze the skirt across the far west/east caps to match the fogged horizon.
                ca = Color.Lerp(haze, ca, _loopAlpha[i]);
                cb = Color.Lerp(haze, cb, _loopAlpha[j]);
                ca.A = cb.A = 255;
                _skirtVerts.Add(new(a + up, ca, Vector2.Zero));
                _skirtVerts.Add(new(b + up, cb, Vector2.Zero));
                _skirtVerts.Add(new(b + down, cb, Vector2.Zero));
                _skirtVerts.Add(new(a + up, ca, Vector2.Zero));
                _skirtVerts.Add(new(b + down, cb, Vector2.Zero));
                _skirtVerts.Add(new(a + down, ca, Vector2.Zero));

                // Flat horizontal sea sheet from Ridge3D's far edge (and world X ends) out to the ocean horizon loop.
                float oa = _loopWeights[i * kinds + (int)BiomeKind.Ocean];
                float ob = _loopWeights[j * kinds + (int)BiomeKind.Ocean];
                if (oa > 0.02f || ob > 0.02f)
                {
                    float seaYa = a.Y + sinkBase - ridgeLift;
                    float seaYb = b.Y + sinkBase - ridgeLift;
                    Vector3 farA = new(a.X, seaYa, a.Z);
                    Vector3 farB = new(b.X, seaYb, b.Z);
                    Vector3 nearA = new(Math.Clamp(a.X, 0f, Main.maxTilesX), seaYa, Math.Clamp(a.Z, -ridgeFar, depth + ridgeFar));
                    Vector3 nearB = new(Math.Clamp(b.X, 0f, Main.maxTilesX), seaYb, Math.Clamp(b.Z, -ridgeFar, depth + ridgeFar));
                    float fa = MathHelper.SmoothStep(0f, 1f, Math.Clamp(oa, 0f, 1f));
                    float fb = MathHelper.SmoothStep(0f, 1f, Math.Clamp(ob, 0f, 1f));
                    Color cNearA = seaNear * fa, cNearB = seaNear * fb;
                    Color cFarA = seaFar * fa, cFarB = seaFar * fb;
                    _seaVerts.Add(new(nearA, cNearA, Vector2.Zero));
                    _seaVerts.Add(new(nearB, cNearB, Vector2.Zero));
                    _seaVerts.Add(new(farB, cFarB, Vector2.Zero));
                    _seaVerts.Add(new(nearA, cNearA, Vector2.Zero));
                    _seaVerts.Add(new(farB, cFarB, Vector2.Zero));
                    _seaVerts.Add(new(farA, cFarA, Vector2.Zero));
                }
            }
        }

        Span<float> effA = stackalloc float[kinds];
        Span<float> effB = stackalloc float[kinds];
        Span<int> texId = stackalloc int[kinds];
        Span<float> texW = stackalloc float[kinds];
        Span<int> texTicks = stackalloc int[kinds];
        for (int k = 0; k < kinds; k++)
        {
            int id = PickSurfaceId((BiomeKind)k, layerSlot);
            texId[k] = id;
            if (id <= 0) continue;
            var (tw, th) = texSize(id);
            if (tw <= 0 || th <= 0) { texId[k] = 0; continue; }
            float layerH = k == (int)BiomeKind.Ocean ? 138f : height;
            texW[k] = (k == (int)BiomeKind.Ocean ? 260f : layerH) * (tw / (float)th);
            texTicks[k] = id switch { 235 => 20, 219 or 220 or 221 or 271 or 272 or 273 => 15, 281 => 5, _ => 0 };
        }

        // Fixed-order Porter-Duff weights with a smooth low-weight fade envelope:
        // solid opaque inside every biome and across the overlap core, never terminating
        // in a vertical cliff where a taller silhouette fades past a shorter biome.
        static void ComputeAlphas(ReadOnlySpan<float> weights, ReadOnlySpan<int> ids, Span<float> dst)
        {
            float missingWeight = 0f;
            bool hasOcean = weights[(int)BiomeKind.Ocean] > 0.002f;
            for (int k = 0; k < kinds; k++)
                if (weights[k] > 0.002f && ids[k] <= 0)
                    missingWeight += weights[k];
            float prefix = 0f;
            for (int k = 0; k < kinds; k++)
            {
                float wk = weights[k];
                if (wk <= 0.002f || ids[k] <= 0)
                {
                    dst[k] = 0f;
                    continue;
                }
                prefix += wk;
                // When a neighbour lacks art on this layer (e.g. Ocean mid/near), fade linearly with the
                // already-smoothed tent weight so hills never hit a steep cutoff across the beach.
                float env = missingWeight > 0f
                    ? Math.Clamp(1f - missingWeight, 0f, 1f)
                    : MathHelper.SmoothStep(0f, 1f, Math.Clamp(wk / (hasOcean && k != (int)BiomeKind.Ocean ? 0.85f : 0.25f), 0f, 1f));
                dst[k] = Math.Clamp(wk / prefix, 0f, 1f) * env;
            }
        }

        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            float fadeA = _loopAlpha[i], fadeB = _loopAlpha[j];
            if (fadeA <= 0.001f && fadeB <= 0.001f)
                continue;
            Vector3 a = _loopPos[i], b = _loopPos[j];
            float arcA = _loopArc[i], arcB = _loopArc[j];
            int offA = i * kinds, offB = j * kinds;
            ReadOnlySpan<float> allWeights = CollectionsMarshal.AsSpan(_loopWeights);
            ComputeAlphas(allWeights.Slice(offA, kinds), texId, effA);
            ComputeAlphas(allWeights.Slice(offB, kinds), texId, effB);

            bool reverse = arcB < arcA;
            if (reverse)
            {
                (a, b) = (b, a);
                (arcA, arcB) = (arcB, arcA);
                (fadeA, fadeB) = (fadeB, fadeA);
            }
            float spanArc = arcB - arcA;
            if (spanArc < 1e-4f)
                continue;

            for (int k = 0; k < kinds; k++)
            {
                if (texId[k] <= 0) continue;
                float aa = (reverse ? effB[k] : effA[k]) * fadeA;
                float ab = (reverse ? effA[k] : effB[k]) * fadeB;
                if (aa <= 0.002f && ab <= 0.002f)
                    continue;

                int ticks = texTicks[k];
                int frame = ticks == 0 ? 0 : (int)(Main.GameUpdateCount / ticks % 4);
                float span = ticks == 0 ? 1f : 0.5f;
                float uBase = (frame % 2) * span, vBase = (frame / 2) * span;
                float invW = 1f / texW[k];
                float s0 = arcA * invW;
                float s1 = arcB * invW;
                float vTop = vBase + span * 0.005f;
                float vBot = vBase + span * 0.995f;

                var list = _surfKindBatches[k];
                bool isOcean = k == (int)BiomeKind.Ocean;
                // Background_28 has its horizon line ~18% from the top (water below, distant islands above).
                // Keep the sea horizon near sea level instead of stretching the blue water band into the sky.
                float yOff = isOcean ? sinkBase - ridgeLift - 110f : 0f;
                float quadH = isOcean ? 138f : height;
                Color botTint = isOcean ? Color.Lerp(mountainTint, haze, 0.35f) : mountainTint;
                Color topTint = isOcean ? Color.Lerp(mountainTint, haze, 0.65f) : mountainTint;
                for (float x = s0; x < s1;)
                {
                    float cell = MathF.Floor(x);
                    float next = Math.Min(s1, cell + 1f);
                    float t0 = (x - s0) / MathF.Max(1e-5f, s1 - s0);
                    float t1 = (next - s0) / MathF.Max(1e-5f, s1 - s0);
                    Vector3 p = Vector3.Lerp(a, b, t0) + Vector3.Up * yOff;
                    Vector3 q = Vector3.Lerp(a, b, t1) + Vector3.Up * yOff;
                    float ca = MathHelper.Lerp(aa, ab, t0);
                    float cb = MathHelper.Lerp(aa, ab, t1);
                    float su = uBase + span * (x - cell);
                    float tu = uBase + span * (next - cell);
                    Color cLB = botTint * ca, cRB = botTint * cb;
                    Color cLT = topTint * ca, cRT = topTint * cb;
                    list.Add(new(p, cLB, new(su, vBot)));
                    list.Add(new(q, cRB, new(tu, vBot)));
                    list.Add(new(q + Vector3.Up * quadH, cRT, new(tu, vTop)));
                    list.Add(new(p, cLB, new(su, vBot)));
                    list.Add(new(q + Vector3.Up * quadH, cRT, new(tu, vTop)));
                    list.Add(new(p + Vector3.Up * quadH, cLT, new(su, vTop)));
                    x = next;
                }
            }
        }
    }

    internal ReadOnlySpan<VertexPositionColorTexture> LastSkirt => CollectionsMarshal.AsSpan(_skirtVerts);
    internal ReadOnlySpan<VertexPositionColorTexture> LastBiomeBatch(BiomeKind kind) => CollectionsMarshal.AsSpan(_surfKindBatches[(int)kind]);
    internal ReadOnlySpan<Vector3> LastLoopPositions => CollectionsMarshal.AsSpan(_loopPos);

    private void DrawBiomeLayer(GraphicsDevice gd, BasicEffect effect, Texture2D white,
        float eyeX, int depth, int layerSlot, float zOut, float xSpan, float height, float mist,
        float sinkBase, float ridgeLift, Color mountainTint, Color haze, bool drawSkirt)
    {
        BuildSurfaceLayer(eyeX, depth, layerSlot, zOut, xSpan, height, sinkBase, ridgeLift, mountainTint, haze, drawSkirt,
            static id => LoadBg(id) is { } t ? (t.Width, t.Height) : (0, 0));

        if (drawSkirt && _skirtVerts.Count > 0)
        {
            CopyToScratch(_skirtVerts);
            effect.FogEnabled = false;
            effect.Texture = white;
            foreach (var pass in effect.CurrentTechnique.Passes)
            {
                pass.Apply();
                gd.DrawUserPrimitives(PrimitiveType.TriangleList, _scratch, 0, _skirtVerts.Count / 3);
            }
        }

        if (drawSkirt && _seaVerts.Count > 0)
        {
            CopyToScratch(_seaVerts);
            effect.FogEnabled = false;
            effect.Texture = white;
            foreach (var pass in effect.CurrentTechnique.Passes)
            {
                pass.Apply();
                gd.DrawUserPrimitives(PrimitiveType.TriangleList, _scratch, 0, _seaVerts.Count / 3);
            }
        }

        const float fogRange = 100000f;
        effect.FogColor = haze.ToVector3();
        effect.FogStart = -mist * fogRange;
        effect.FogEnd = effect.FogStart + fogRange;
        effect.FogEnabled = true;
        // Deterministic draw order by BiomeKind (no Dictionary hash order flickering).
        for (int k = 0; k < (int)BiomeKind.Count; k++)
        {
            var list = _surfKindBatches[k];
            if (list.Count == 0) continue;
            int id = PickSurfaceId((BiomeKind)k, layerSlot);
            Texture2D tex = LoadBg(id);
            if (tex == null) continue;
            CopyToScratch(list);
            effect.Texture = tex;
            foreach (var pass in effect.CurrentTechnique.Passes)
            {
                pass.Apply();
                gd.DrawUserPrimitives(PrimitiveType.TriangleList, _scratch, 0, list.Count / 3);
            }
        }
        effect.FogEnabled = false;
    }

    // =========================================================================
    // SURFACE: foothills, built by Ridge3D
    // =========================================================================

    // How far the foothills rise, t = 0 at the glass to 1 at the far end.
    internal static float RidgeProfile(BiomeKind kind, float x, float dz, float t)
    {
        float n1 = SmoothNoise(x * 0.015f, dz * 0.022f, 301);
        float n2 = SmoothNoise(x * 0.038f, dz * 0.045f, 307);
        return kind switch
        {
            BiomeKind.Ocean => -2f * t, // flat shimmering ocean surface
            BiomeKind.Desert => (3f + n1 * 11f + n2 * 4f) * t,
            BiomeKind.Snow => (5f + MathF.Pow(n1, 1.25f) * 20f + MathF.Abs(n2 - 0.5f) * 10f) * t,
            BiomeKind.Jungle => (4f + MathF.Floor(n1 * 4f) / 4f * 16f + n2 * 6f) * t,
            BiomeKind.Crimson or BiomeKind.Corrupt => (4f + MathF.Abs(n1 - 0.5f) * 24f + n2 * 7f) * t,
            BiomeKind.Hallow => (4f + n1 * 16f + n2 * 6f) * t,
            _ => (3f + n1 * 14f + n2 * 5f) * t // rolling Forest foothills that leave vanilla trees & peaks visible
        };
    }
}
