using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;

namespace Terrarium3D;

// Spatial biome background prototypes for underground (ReliefRock, BiomeHaze, ParallaxLayers)
// and surface (HorizonAnchoredLayers, TerracedBiomeRidges). All biome transitions blend
// smoothly across world space rather than switching globally on Main.LocalPlayer.Zone*.
internal sealed class BiomeBackground3D : IDisposable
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
            _ridgeValid = false;
        }
        int cMin = (px - 960) / SurfaceStride;
        int cMax = (px + 960) / SurfaceStride;
        for (int c = cMin; c <= cMax; c++)
        {
            int slot = ((c % SurfaceSlots) + SurfaceSlots) % SurfaceSlots;
            if (_surfKey[slot] == c)
                continue;
            int tx = Math.Clamp(c * SurfaceStride, 1, Main.maxTilesX - 2);
            var (ground, material, _, _, _) = HorizonGeometry3D.Snapshot.Probe(tx, depth);
            ushort wall = ground < Main.maxTilesY ? Main.tile[tx, ground].WallType : WallID.None;
            _surfKey[slot] = c;
            _surfGround[slot] = ground;
            _surfKind[slot] = ClassifyTile(material, wall, tx, ground, ground, false);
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

    private static float SmoothNoise(float x, float y, int seed)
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
    // UNDERGROUND DIRECTION U1: Sculpted 3D Biome Relief Rock Wall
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
        bool hasLights = mesh.HoldingLight || mesh.PlacedLights.Count > 0;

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
                    bool anyOpen = false;
                    for (int sy = y0; sy < y1 && !anyOpen; sy++)
                        for (int sx = tx; sx < x1 && !anyOpen; sx++)
                            if (!IsSolidCell(sx, sy, edgeZ))
                                anyOpen = true;
                    if (!anyOpen)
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

                    // Exact cave light from the tile beside the relief (no artificial glow floor or multiplier).
                    int lightTx = Math.Clamp((tx + x1) / 2, mesh.Core.Left, mesh.Core.Right - 1);
                    int lightTy = Math.Clamp((y0 + y1) / 2, mesh.Core.Top, mesh.Core.Bottom - 1);
                    int tileIdx = (lightTy - mesh.Padded.Y) * gridW + lightTx - mesh.Padded.X;
                    Color rawLight = mesh.TileLight[tileIdx];
                    Vector3 baseLight = rawLight.ToVector3();

                    Vector3 tintA = ReliefRockTint(primary).ToVector3();
                    Vector3 tintB = ReliefRockTint(secondary).ToVector3();
                    Vector3 rockTint = secW > 0.02f ? Vector3.Lerp(tintA, tintB, secW) : tintA;

                    // Subtle facet shading bounded strictly to <= 1.0 so unlit rock never glows.
                    Vector3 lightDir = Vector3.Normalize(new Vector3(0.28f, 0.62f, back ? -0.73f : 0.73f));
                    Color ShadeTri(Vector3 a, Vector3 b, Vector3 c, float avgRecede)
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
                        Vector3 col = baseLight * rockTint * shade;
                        Color baseCol = new(Math.Clamp(col.X, 0f, 1f), Math.Clamp(col.Y, 0f, 1f), Math.Clamp(col.Z, 0f, 1f));
                        if (!hasLights)
                            return baseCol;
                        // Apply the exact same 3D held/placed torch lighting as adjacent blocks.
                        Vector3 mid = (a + b + c) * (1f / 3f);
                        return CaveLight3D.Warm(baseCol, mid.X, mid.Y, mid.Z,
                            mesh.HoldingLight, mesh.LightOrigin, mesh.PlacedLights, in mesh.WarmParams);
                    }

                    // World-locked UVs shifted gently by relief depth so facets avoid stretching.
                    float invW = 16f / Math.Max(1, texA.Width);
                    float invH = 16f / Math.Max(1, texA.Height);
                    Vector2 Uv(float vx, float vy, float vz) => new((vx + vz * 0.20f) * invW, (vy + vz * 0.12f) * invH);

                    Vector2 uv00 = Uv(tx, y0, r00), uv10 = Uv(x1, y0, r10);
                    Vector2 uv11 = Uv(x1, y1, r11), uv01 = Uv(tx, y1, r01);

                    Color c1 = ShadeTri(p00, p10, p11, (r00 + r10 + r11) / 3f);
                    Color c2 = ShadeTri(p00, p11, p01, (r00 + r11 + r01) / 3f);

                    static void AddTri(List<VertexPositionColorTexture> dst, Vector3 a, Vector3 b, Vector3 c,
                        Vector2 ua, Vector2 ub, Vector2 uc, Color col)
                    {
                        dst.Add(new(a, col, ua));
                        dst.Add(new(b, col, ub));
                        dst.Add(new(c, col, uc));
                    }

                    var bucketA = mesh.Bucket(baseLayer, (ushort)primary, texA);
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
                        var bucketB = mesh.Bucket(blendLayer, (ushort)secondary, texB);
                        Color b1 = c1 * secW;
                        Color b2 = c2 * secW;
                        if (back)
                        {
                            AddTri(bucketB, p00 + nudge, p10 + nudge, p11 + nudge, UvB(tx, y0, r00), UvB(x1, y0, r10), UvB(x1, y1, r11), b1);
                            AddTri(bucketB, p00 + nudge, p11 + nudge, p01 + nudge, UvB(tx, y0, r00), UvB(x1, y1, r11), UvB(tx, y1, r01), b2);
                        }
                        else
                        {
                            AddTri(bucketB, p10 + nudge, p00 + nudge, p01 + nudge, UvB(x1, y0, r10), UvB(tx, y0, r00), UvB(tx, y1, r01), b1);
                            AddTri(bucketB, p10 + nudge, p01 + nudge, p11 + nudge, UvB(x1, y0, r10), UvB(tx, y1, r01), UvB(x1, y1, r11), b2);
                        }
                    }
                }
            }
        }
    }

    // =========================================================================
    // UNDERGROUND DIRECTION U2: Biome-Tinted Atmospheric Haze & Spatial Veils
    // =========================================================================

    private Texture2D _mistTexture;
    private VertexPositionColorTexture[] _scratch = new VertexPositionColorTexture[4096];

    private void EnsureMistTexture(GraphicsDevice gd)
    {
        if (_mistTexture is { IsDisposed: false })
            return;
        const int sz = 64;
        var px = new Color[sz * sz];
        for (int y = 0; y < sz; y++)
        {
            float v = (y + 0.5f) / sz * 2f - 1f;
            for (int x = 0; x < sz; x++)
            {
                float u = (x + 0.5f) / sz * 2f - 1f;
                float r2 = u * u + v * v;
                float soft = MathF.Max(0f, 1f - r2);
                soft = soft * soft; // smooth Gaussian-like radial falloff, zero hard box edges
                // Subtle wispy organic modulation
                float wisp = 0.85f + 0.15f * MathF.Sin(u * 3.1f + v * 2.3f) * MathF.Cos(v * 2.7f - u * 1.9f);
                byte a = (byte)Math.Clamp(soft * wisp * 255f, 0f, 255f);
                px[y * sz + x] = new Color(a, a, a, a); // premultiplied white for AlphaBlend
            }
        }
        _mistTexture = new Texture2D(gd, sz, sz);
        _mistTexture.SetData(px);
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

    internal void DrawUndergroundHaze(GraphicsDevice gd, BasicEffect effect, Vector3 eye, int depth)
    {
        float mistScale = Math.Clamp(CaveLight3D.CaveBrightness * 1.4f, 0f, 1f);
        if (mistScale <= 0.01f)
            return;
        EnsureMistTexture(gd);
        int count = 0;
        void AddQuad(Vector3 center, Vector3 right, Vector3 up, Color color)
        {
            if (count + 6 > _scratch.Length) Array.Resize(ref _scratch, _scratch.Length * 2);
            Vector3 a = center - right + up, b = center + right + up;
            Vector3 c = center + right - up, d = center - right - up;
            _scratch[count++] = new(a, color, new(0f, 0f));
            _scratch[count++] = new(b, color, new(1f, 0f));
            _scratch[count++] = new(c, color, new(1f, 1f));
            _scratch[count++] = new(a, color, new(0f, 0f));
            _scratch[count++] = new(c, color, new(1f, 1f));
            _scratch[count++] = new(d, color, new(0f, 1f));
        }

        int homeZ = depth / 2;
        int minX = ((int)MathF.Floor(eye.X) - 64) / 16 * 16;
        int maxX = ((int)MathF.Floor(eye.X) + 64) / 16 * 16;
        int minY = ((int)MathF.Floor(-eye.Y) - 32) / 16 * 16;
        int maxY = ((int)MathF.Floor(-eye.Y) + 32) / 16 * 16;

        // 1) Depth mist veils along Z (softly enveloping distant cave walls and outer boundary).
        Span<float> zPlanes = stackalloc float[] { 4f, homeZ - 28f, homeZ - 16f, homeZ + 16f, homeZ + 28f, depth - 4f };
        for (int p = 0; p < zPlanes.Length; p++)
        {
            float pz = zPlanes[p];
            if (pz <= 1f || pz >= depth - 1f) continue;
            float zDist = MathF.Abs(pz - eye.Z);
            if (zDist < 9f) continue;
            float distFade = Math.Clamp((zDist - 9f) / 14f, 0f, 1f);
            float baseAlpha = p is 0 or 5 ? 0.62f : p is 1 or 4 ? 0.36f : 0.22f;
            float alpha = baseAlpha * distFade * mistScale;
            for (int wx = minX; wx <= maxX; wx += 14)
            {
                for (int wy = minY; wy <= maxY; wy += 14)
                {
                    var sample = SampleUnderground(wx, wy);
                    Color col = sample.HazeColor * alpha;
                    AddQuad(new(wx, -wy, pz), Vector3.UnitX * 15f, Vector3.Up * 14f, col);
                }
            }
        }

        // 2) Cross-corridor spatial mist curtains along X so approaching biomes glow ahead down tunnels.
        int startX = ((int)MathF.Floor(eye.X) - 60) / 18 * 18;
        int endX = ((int)MathF.Floor(eye.X) + 60) / 18 * 18;
        for (int wx = startX; wx <= endX; wx += 18)
        {
            float dx = MathF.Abs(wx - eye.X);
            if (dx < 14f || dx > 56f) continue;
            float fade = Math.Clamp((dx - 14f) / 14f, 0f, 1f) * Math.Clamp((58f - dx) / 16f, 0f, 1f);
            for (int wy = minY; wy <= maxY; wy += 16)
            {
                var sample = SampleUnderground(wx, wy);
                Color col = sample.HazeColor * (0.28f * fade * mistScale);
                AddQuad(new(wx, -wy, homeZ), Vector3.UnitZ * (depth * 0.42f), Vector3.Up * 14f, col);
            }
        }

        if (count == 0)
            return;
        var prevBlend = gd.BlendState;
        var prevDepth = gd.DepthStencilState;
        var prevRast = gd.RasterizerState;
        var prevSamp = gd.SamplerStates[0];
        var prevTex = effect.Texture;
        bool prevFog = effect.FogEnabled;
        try
        {
            gd.BlendState = BlendState.AlphaBlend;
            gd.DepthStencilState = DepthStencilState.DepthRead;
            gd.RasterizerState = RasterizerState.CullNone;
            gd.SamplerStates[0] = SamplerState.LinearClamp;
            effect.FogEnabled = false;
            effect.Texture = _mistTexture;
            foreach (var pass in effect.CurrentTechnique.Passes)
            {
                pass.Apply();
                gd.DrawUserPrimitives(PrimitiveType.TriangleList, _scratch, 0, count / 3);
            }
        }
        finally
        {
            gd.BlendState = prevBlend;
            gd.DepthStencilState = prevDepth;
            gd.RasterizerState = prevRast;
            gd.SamplerStates[0] = prevSamp;
            effect.Texture = prevTex;
            effect.FogEnabled = prevFog;
        }
    }

    // =========================================================================
    // UNDERGROUND DIRECTION U3: Closer Multi-Layer Vanilla Cave Art Parallax
    // =========================================================================

    private readonly Dictionary<Texture2D, Texture2D> _archTextures = new();

    // Builds an organic cavern-arch & stalactite framing texture (2x2 tiled source)
    // so Layer 1 opens wide irregular rock arches into deeper parallax layers instead of a grid.
    private Texture2D GetArchFrameTexture(GraphicsDevice gd, Texture2D source)
    {
        if (source == null || source.IsDisposed)
            return null;
        if (_archTextures.TryGetValue(source, out var cached) && cached is { IsDisposed: false })
            return cached;
        int sw = source.Width, sh = source.Height;
        var pixels = new Color[sw * sh];
        source.GetData(pixels);
        int w = sw * 2, h = sh * 2;
        var arch = new Color[w * h];
        for (int y = 0; y < h; y++)
        {
            float ny = y / (float)h;
            for (int x = 0; x < w; x++)
            {
                float nx = x / (float)w;
                // Wide irregular cavern archway opening with organic rocky rim and stalactite teeth:
                // periodic in [0..1) so PointWrap tiles seamlessly without a square waffle pattern.
                float ax = MathF.Cos(nx * MathF.Tau);
                float ax2 = MathF.Sin(nx * MathF.Tau * 2f + 0.9f);
                float ax3 = MathF.Cos(nx * MathF.Tau * 3f - 1.4f);
                float ay = MathF.Cos(ny * MathF.Tau);
                float ay2 = MathF.Sin(ny * MathF.Tau * 2f + 0.5f);
                // Arch opening centered around ny ~ 0.5, rock roof overhangs near ny ~ 0/1,
                // staggered rock pillars at ax ~ 1 with jagged rocky edges.
                float pillar = ax * 0.48f + ax2 * 0.24f + ax3 * 0.14f;
                float roof = ay * 0.46f + ay2 * 0.16f + MathF.Sin(nx * MathF.Tau * 7f + ny * 4f) * 0.12f;
                float jag = MathF.Sin(nx * MathF.Tau * 11f - ny * MathF.Tau * 5f) * 0.08f
                    + MathF.Cos(nx * MathF.Tau * 5f + ny * MathF.Tau * 9f) * 0.07f;
                float rock = MathF.Max(pillar, roof) + jag;
                if (rock > 0.16f)
                {
                    Color c = pixels[(y % sh) * sw + (x % sw)];
                    float edge = Math.Clamp((rock - 0.16f) / 0.22f, 0f, 1f);
                    float shade = 0.55f + 0.45f * edge;
                    arch[y * w + x] = new Color((byte)(c.R * shade), (byte)(c.G * shade), (byte)(c.B * shade), (byte)255);
                }
                else
                {
                    arch[y * w + x] = Color.Transparent;
                }
            }
        }
        var tex = new Texture2D(gd, w, h);
        tex.SetData(arch);
        _archTextures[source] = tex;
        return tex;
    }

    private readonly Dictionary<(Texture2D Tex, bool Cutout, bool Blend), List<VertexPositionColorTexture>> _u3Batches = new();

    internal void DrawUndergroundParallax(GraphicsDevice gd, BasicEffect effect, AlphaTestEffect alphaEffect,
        Vector3 eye, int depth, bool diorama, float fogStart, float fogEnd, Vector3 fogColor)
    {
        foreach (var list in _u3Batches.Values)
            list.Clear();

        void AddBatchQuad(Texture2D tex, bool cutout, bool blend,
            Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3,
            Vector2 uv0, Vector2 uv1, Vector2 uv2, Vector2 uv3, Color col)
        {
            var key = (tex, cutout, blend);
            if (!_u3Batches.TryGetValue(key, out var list))
                _u3Batches[key] = list = new List<VertexPositionColorTexture>(256);
            list.Add(new(p0, col, uv0));
            list.Add(new(p1, col, uv1));
            list.Add(new(p2, col, uv2));
            list.Add(new(p0, col, uv0));
            list.Add(new(p2, col, uv2));
            list.Add(new(p3, col, uv3));
        }

        int surfaceY = (int)Main.worldSurface;
        int minX = ((int)MathF.Floor(eye.X) - 72) / 8 * 8;
        int maxX = ((int)MathF.Floor(eye.X) + 72) / 8 * 8;
        int minY = Math.Max(surfaceY, ((int)MathF.Floor(-eye.Y) - 40) / 8 * 8);
        int maxY = ((int)MathF.Floor(-eye.Y) + 40) / 8 * 8;

        // Three receding parallax layers behind each open side:
        // L0: near vanilla rock-arch cutout (closer than glass, stays behind open camera span)
        // L1: mid vanilla biome art (1.28x scale, parallax shift)
        // L2: deep recessed biome art (1.8x scale, stronger parallax & biome tint)
        for (int side = 0; side < (diorama ? 1 : 2); side++)
        {
            bool back = side == 0;
            // Push near arch layer closer to the cave, but keep >= 12 tiles from camera eye.
            float zNear = back ? MathF.Max(depth - 7f, eye.Z + 12f) : MathF.Min(7f, eye.Z - 12f);
            float zMid = back ? MathF.Max(depth + 2f, zNear + 8f) : MathF.Min(-2f, zNear - 8f);
            float zFar = back ? zMid + 14f : zMid - 14f;

            // Value separation: darkest shadowed foreground arch frame, readable mid biome art,
            // deep misty recess behind it so parallax layers read as receding cavern chambers.
            Span<(float Z, float Scale, float Parallax, float Bright, float TintMix, bool Cutout)> planes = stackalloc[]
            {
                (zFar,  1.95f, 0.30f, 0.52f, 0.46f, false),
                (zMid,  1.35f, 0.15f, 0.72f, 0.18f, false),
                (zNear, 1.35f, 0.04f, 0.48f, 0.10f, true),
            };

            for (int p = 0; p < planes.Length; p++)
            {
                var pl = planes[p];
                for (int wy = minY; wy < maxY; wy += 8)
                {
                    int wy1 = wy + 8;
                    for (int wx = minX; wx < maxX; wx += 8)
                    {
                        int wx1 = wx + 8;
                        var sample = SampleUnderground(wx + 4f, wy + 4f);
                        Texture2D rawA = LoadBg(UndergroundTextureId(sample.Primary));
                        if (rawA == null) continue;
                        Texture2D texA = pl.Cutout ? GetArchFrameTexture(gd, rawA) : rawA;
                        if (texA == null) continue;

                        Vector3 baseCol = Vector3.Lerp(new Vector3(pl.Bright), sample.HazeColor.ToVector3() * 1.45f, pl.TintMix);
                        Color colA = new(Math.Clamp(baseCol.X, 0f, 1f), Math.Clamp(baseCol.Y, 0f, 1f), Math.Clamp(baseCol.Z, 0f, 1f));

                        float pxOff = (eye.X - (wx + 4f)) * pl.Parallax;
                        float pyOff = (-eye.Y - (wy + 4f)) * pl.Parallax * 0.7f;
                        float uScale = 16f / (texA.Width * pl.Scale);
                        float vScale = 16f / (texA.Height * pl.Scale);
                        float u0 = (wx + pxOff) * uScale, u1 = (wx1 + pxOff) * uScale;
                        float v0 = (wy + pyOff) * vScale, v1 = (wy1 + pyOff) * vScale;

                        Vector3 a = new(wx, -wy, pl.Z), b = new(wx1, -wy, pl.Z);
                        Vector3 c = new(wx1, -wy1, pl.Z), d = new(wx, -wy1, pl.Z);
                        AddBatchQuad(texA, pl.Cutout, false, a, b, c, d,
                            new(u0, v0), new(u1, v0), new(u1, v1), new(u0, v1), colA);

                        // Smooth spatial biome crossfade on non-cutout parallax layers.
                        if (!pl.Cutout && sample.SecondaryWeight > 0.04f && sample.Secondary != sample.Primary)
                        {
                            Texture2D rawB = LoadBg(UndergroundTextureId(sample.Secondary));
                            if (rawB != null && rawB != rawA)
                            {
                                float uScaleB = 16f / (rawB.Width * pl.Scale);
                                float vScaleB = 16f / (rawB.Height * pl.Scale);
                                float ub0 = (wx + pxOff) * uScaleB, ub1 = (wx1 + pxOff) * uScaleB;
                                float vb0 = (wy + pyOff) * vScaleB, vb1 = (wy1 + pyOff) * vScaleB;
                                Vector3 nudge = new(0f, 0f, back ? -0.05f : 0.05f);
                                AddBatchQuad(rawB, false, true, a + nudge, b + nudge, c + nudge, d + nudge,
                                    new(ub0, vb0), new(ub1, vb0), new(ub1, vb1), new(ub0, vb1), colA * sample.SecondaryWeight);
                            }
                        }
                    }
                }
            }
        }

        var prevBlend = gd.BlendState;
        var prevDepth = gd.DepthStencilState;
        var prevRast = gd.RasterizerState;
        var prevSamp = gd.SamplerStates[0];
        bool prevFog = effect.FogEnabled;
        float prevFs = effect.FogStart, prevFe = effect.FogEnd;
        Vector3 prevFc = effect.FogColor;
        var prevTex = effect.Texture;
        try
        {
            gd.RasterizerState = RasterizerState.CullNone;
            gd.SamplerStates[0] = SamplerState.PointWrap;
            effect.FogEnabled = true;
            effect.FogStart = fogStart;
            effect.FogEnd = fogEnd;
            effect.FogColor = fogColor;

            // Pass 1: Opaque far & mid layers (back-to-front depth tested against cave geometry).
            gd.BlendState = BlendState.Opaque;
            gd.DepthStencilState = DepthStencilState.Default;
            foreach (var ((tex, cutout, blend), list) in _u3Batches)
            {
                if (cutout || blend || list.Count == 0) continue;
                CopyToScratch(list);
                effect.Texture = tex;
                foreach (var pass in effect.CurrentTechnique.Passes)
                {
                    pass.Apply();
                    gd.DrawUserPrimitives(PrimitiveType.TriangleList, _scratch, 0, list.Count / 3);
                }
            }

            // Pass 2: Smooth spatial biome crossfades on far & mid layers.
            gd.BlendState = BlendState.AlphaBlend;
            gd.DepthStencilState = DepthStencilState.DepthRead;
            foreach (var ((tex, cutout, blend), list) in _u3Batches)
            {
                if (cutout || !blend || list.Count == 0) continue;
                CopyToScratch(list);
                effect.Texture = tex;
                foreach (var pass in effect.CurrentTechnique.Passes)
                {
                    pass.Apply();
                    gd.DrawUserPrimitives(PrimitiveType.TriangleList, _scratch, 0, list.Count / 3);
                }
            }

            // Pass 3: Near cavern arch cutout frame (AlphaTestEffect).
            if (alphaEffect != null)
            {
                gd.BlendState = BlendState.Opaque;
                gd.DepthStencilState = DepthStencilState.Default;
                alphaEffect.World = Matrix.Identity;
                alphaEffect.View = effect.View;
                alphaEffect.Projection = effect.Projection;
                alphaEffect.FogEnabled = true;
                alphaEffect.FogStart = fogStart;
                alphaEffect.FogEnd = fogEnd;
                alphaEffect.FogColor = fogColor;
                foreach (var ((tex, cutout, blend), list) in _u3Batches)
                {
                    if (!cutout || list.Count == 0) continue;
                    CopyToScratch(list);
                    alphaEffect.Texture = tex;
                    foreach (var pass in alphaEffect.CurrentTechnique.Passes)
                    {
                        pass.Apply();
                        gd.DrawUserPrimitives(PrimitiveType.TriangleList, _scratch, 0, list.Count / 3);
                    }
                }
            }
        }
        finally
        {
            gd.BlendState = prevBlend;
            gd.DepthStencilState = prevDepth;
            gd.RasterizerState = prevRast;
            gd.SamplerStates[0] = prevSamp;
            effect.FogEnabled = prevFog;
            effect.FogStart = prevFs;
            effect.FogEnd = prevFe;
            effect.FogColor = prevFc;
            effect.Texture = prevTex;
        }
    }

    private void CopyToScratch(List<VertexPositionColorTexture> list)
    {
        if (_scratch.Length < list.Count)
            _scratch = new VertexPositionColorTexture[Math.Max(_scratch.Length * 2, list.Count)];
        list.CopyTo(_scratch, 0);
    }

    // =========================================================================
    // SURFACE DIRECTIONS S1 & S2: Spatially Blended Horizon-Anchored Vanilla Art
    // =========================================================================

    private readonly List<VertexPositionColorTexture>[] _surfKindBatches = InitKindBatches();
    private const int RingPanels = 96;
    private readonly Vector3[] _ringPos = new Vector3[RingPanels];
    private readonly float[] _ringX = new float[RingPanels];
    private readonly float[] _ringWeights = new float[RingPanels * (int)BiomeKind.Count];
    private readonly Color[] _ringRidge = new Color[RingPanels];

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

    // Shared smooth-ellipse panorama builder anchored to real SurfaceField GroundY (never eye.Y).
    // Transitions biomes by sinking outgoing trees/mountains behind the hills while keeping them
    // solid opaque — zero ghost transparency and zero vertical sky cutoff edges.
    internal void DrawSurfaceAnchoredLayers(GraphicsDevice gd, BasicEffect effect, Texture2D white,
        Vector3 eye, float playerX, int depth, Color skyTint, Color haze, bool withRidges)
    {
        // Keep warm sunset orange, Blood Moon crimson, rain overcast, and night indigo intact
        // instead of washing colored skies back to pure white.
        float warmth = Math.Clamp((skyTint.R - skyTint.B) / 140f, 0f, 1f);
        float whiteMix = Main.dayTime ? 0.44f * Weather3D.Clearness * (1f - 0.85f * warmth) : 0f;
        Color mountainTint = Color.Lerp(skyTint, Color.White, whiteMix);

        if (withRidges)
        {
            DrawBiomeLayer(gd, effect, white, eye, playerX, depth, 0, 270f, 520f, 205f, 0.30f, 0.05f, mountainTint, haze, true, 0f);
            DrawBiomeLayer(gd, effect, white, eye, playerX, depth, 1, 195f, 440f, 145f, 0.16f, 0.10f, mountainTint, haze, false, 2f);
            DrawBiomeLayer(gd, effect, white, eye, playerX, depth, 2, 132f, 365f, 96f, 0.06f, 0.16f, mountainTint, haze, false, 6f);
        }
        else
        {
            DrawBiomeLayer(gd, effect, white, eye, playerX, depth, 0, 248f, 500f, 196f, 0.30f, 0.05f, mountainTint, haze, true, 0f);
            DrawBiomeLayer(gd, effect, white, eye, playerX, depth, 1, 162f, 415f, 130f, 0.16f, 0.11f, mountainTint, haze, false, 0f);
            DrawBiomeLayer(gd, effect, white, eye, playerX, depth, 2, 92f, 330f, 84f, 0.06f, 0.17f, mountainTint, haze, false, 0f);
        }
    }

    private void DrawBiomeLayer(GraphicsDevice gd, BasicEffect effect, Texture2D white,
        Vector3 eye, float playerX, int depth, int layerSlot,
        float zOut, float xHalf, float height, float mist, float scroll,
        Color mountainTint, Color haze, bool drawSkirt, float ridgeLift)
    {
        const int count = (int)BiomeKind.Count;
        for (int k = 0; k < count; k++)
            _surfKindBatches[k].Clear();

        float zCenter = depth * 0.5f;
        float zRad = depth * 0.5f + zOut;
        float xRad = MathF.Max(zRad + 60f, xHalf);
        float sinkBase = layerSlot == 2 ? 12f : layerSlot == 1 ? 18f : 26f;

        for (int i = 0; i < RingPanels; i++)
        {
            float angle = i * MathF.Tau / RingPanels;
            float wx = eye.X + MathF.Cos(angle) * xRad;
            float wz = zCenter + MathF.Sin(angle) * zRad;
            _ringX[i] = wx;
            Span<float> w = _ringWeights.AsSpan(i * count, count);
            SampleSurfaceWeights(wx, w, out float gy, out Color ridge);
            _ringRidge[i] = ridge;
            _ringPos[i] = new Vector3(wx, -gy - sinkBase + ridgeLift, wz);
        }

        // Grounded biome-colored skirt extends deep below the horizon so looking down from a
        // sky island or tall tower never exposes an open sky gap beneath the foothills.
        if (drawSkirt)
        {
            int sc = 0;
            Vector3 lightTint = Weather3D.LightTint();
            float dayScale = Main.dayTime ? 1f : 0.45f;
            Vector3 down = Vector3.Down * 420f;
            for (int i = 0; i < RingPanels; i++)
            {
                int j = (i + 1) % RingPanels;
                Vector3 a = _ringPos[i], b = _ringPos[j];
                Color ca = Color.Lerp(new Color(_ringRidge[i].ToVector3() * lightTint * dayScale), haze, 0.32f);
                Color cb = Color.Lerp(new Color(_ringRidge[j].ToVector3() * lightTint * dayScale), haze, 0.32f);
                ca.A = cb.A = 255;
                if (sc + 6 > _scratch.Length) Array.Resize(ref _scratch, _scratch.Length * 2);
                _scratch[sc++] = new(a + Vector3.Up * 18f, ca, Vector2.Zero);
                _scratch[sc++] = new(b + Vector3.Up * 18f, cb, Vector2.Zero);
                _scratch[sc++] = new(b + down, cb, Vector2.Zero);
                _scratch[sc++] = new(a + Vector3.Up * 18f, ca, Vector2.Zero);
                _scratch[sc++] = new(b + down, cb, Vector2.Zero);
                _scratch[sc++] = new(a + down, ca, Vector2.Zero);
            }
            effect.FogEnabled = false;
            effect.Texture = white;
            foreach (var pass in effect.CurrentTechnique.Passes)
            {
                pass.Apply();
                gd.DrawUserPrimitives(PrimitiveType.TriangleList, _scratch, 0, sc / 3);
            }
        }

        int PickId(BiomeKind kind)
        {
            var (far, mid, near) = SurfaceTextureIds(kind);
            return layerSlot switch
            {
                0 => far,
                1 => mid,
                _ => near
            };
        }

        // Biome silhouettes remain 100% solid opaque while visible; they transition by sinking
        // smoothly into the foothills/valley as weight drops, avoiding ghost trees and vertical seams.
        float sinkDrop = height * (layerSlot == 0 ? 0.85f : 0.92f);

        float arc = 0f;
        for (int i = 0; i < RingPanels; i++)
        {
            int j = (i + 1) % RingPanels;
            Vector3 a = _ringPos[i], b = _ringPos[j];
            float segLen = Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
            int offA = i * count, offB = j * count;

            for (int k = 0; k < count; k++)
            {
                float wa = _ringWeights[offA + k];
                float wb = _ringWeights[offB + k];
                if (wa <= 0.005f && wb <= 0.005f)
                    continue;
                int id = PickId((BiomeKind)k);
                if (id <= 0)
                    continue;
                Texture2D tex = LoadBg(id);
                if (tex == null)
                    continue;

                int ticks = id switch { 235 => 20, 219 or 220 or 221 or 271 or 272 or 273 => 15, 281 => 5, _ => 0 };
                int frame = ticks == 0 ? 0 : (int)(Main.GameUpdateCount / ticks % 4);
                float span = ticks == 0 ? 1f : 0.5f;
                float uBase = (frame % 2) * span, vBase = (frame / 2) * span;
                float texWidth = height * (tex.Width / (float)tex.Height);
                float offset = (playerX * scroll / texWidth) % 1f;
                if (offset < 0f) offset += 1f;
                float s0 = offset + arc / texWidth;
                float s1 = offset + (arc + segLen) / texWidth;

                float riseA = MathF.Pow(Math.Clamp((wa - 0.02f) / 0.58f, 0f, 1f), 0.72f);
                float riseB = MathF.Pow(Math.Clamp((wb - 0.02f) / 0.58f, 0f, 1f), 0.72f);
                // Keep trees/peaks fully opaque while risen; taper alpha only when sunk behind the skirt.
                float alphaA = Math.Clamp((wa - 0.005f) / 0.11f, 0f, 1f);
                float alphaB = Math.Clamp((wb - 0.005f) / 0.11f, 0f, 1f);
                Vector3 paBase = a + Vector3.Down * ((1f - riseA) * sinkDrop);
                Vector3 pbBase = b + Vector3.Down * ((1f - riseB) * sinkDrop);

                var list = _surfKindBatches[k];
                for (float x = s0; x < s1;)
                {
                    float cell = MathF.Floor(x);
                    float next = Math.Min(s1, cell + 1f);
                    float t0 = (x - s0) / MathF.Max(1e-5f, s1 - s0);
                    float t1 = (next - s0) / MathF.Max(1e-5f, s1 - s0);
                    Vector3 p = Vector3.Lerp(paBase, pbBase, t0);
                    Vector3 q = Vector3.Lerp(paBase, pbBase, t1);
                    float aa = MathHelper.Lerp(alphaA, alphaB, t0);
                    float ab = MathHelper.Lerp(alphaA, alphaB, t1);
                    float su = uBase + span * (x - cell);
                    float tu = uBase + span * (next - cell);
                    float vTop = vBase + span * 0.005f;
                    float vBot = vBase + span * 0.995f;
                    Color cL = mountainTint * aa;
                    Color cR = mountainTint * ab;
                    list.Add(new(p, cL, new(su, vBot)));
                    list.Add(new(q, cR, new(tu, vBot)));
                    list.Add(new(q + Vector3.Up * height, cR, new(tu, vTop)));
                    list.Add(new(p, cL, new(su, vBot)));
                    list.Add(new(q + Vector3.Up * height, cR, new(tu, vTop)));
                    list.Add(new(p + Vector3.Up * height, cL, new(su, vTop)));
                    x = next;
                }
            }
            arc += segLen;
        }

        const float fogRange = 100000f;
        effect.FogColor = haze.ToVector3();
        effect.FogStart = -mist * fogRange;
        effect.FogEnd = effect.FogStart + fogRange;
        effect.FogEnabled = true;
        // Deterministic draw order by BiomeKind (no Dictionary hash order flickering).
        for (int k = 0; k < count; k++)
        {
            var list = _surfKindBatches[k];
            if (list.Count == 0) continue;
            int id = PickId((BiomeKind)k);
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
    // SURFACE DIRECTION S2: Cached 3D Biome Foothill & Mountain Ridges
    // =========================================================================

    private VertexPositionColorTexture[] _ridgeVerts = Array.Empty<VertexPositionColorTexture>();
    private int _ridgeVertCount;
    private int _ridgeCenterX = int.MinValue;
    private int _ridgeDepth = -1;
    private LandShape _ridgeShape = (LandShape)(-1);
    private bool _ridgeValid;

    private static float BiomeRidgeProfile(BiomeKind kind, float x, float dz, float t)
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

    internal void DrawSurfaceRidges(GraphicsDevice gd, BasicEffect effect, Texture2D white,
        int px, int depth, Color daylight, Color haze)
    {
        int snappedX = px / 32 * 32;
        LandShape shape = Relief3D.Shape;
        if (!_ridgeValid || _ridgeCenterX != snappedX || _ridgeDepth != depth || _ridgeShape != shape)
            RebuildRidges(snappedX, depth);
        if (_ridgeVertCount == 0)
            return;

        var prevRast = gd.RasterizerState;
        var prevTex = effect.Texture;
        var prevDiffuse = effect.DiffuseColor;
        try
        {
            gd.RasterizerState = RasterizerState.CullNone;
            effect.Texture = white;
            effect.DiffuseColor = daylight.ToVector3();
            foreach (var pass in effect.CurrentTechnique.Passes)
            {
                pass.Apply();
                gd.DrawUserPrimitives(PrimitiveType.TriangleList, _ridgeVerts, 0, _ridgeVertCount / 3);
            }
        }
        finally
        {
            gd.RasterizerState = prevRast;
            effect.Texture = prevTex;
            effect.DiffuseColor = prevDiffuse;
        }
    }

    private static readonly float[] RidgeRings = { 0f, 16f, 44f, 88f, 142f };

    private void RebuildRidges(int centerX, int depth)
    {
        _ridgeCenterX = centerX;
        _ridgeDepth = depth;
        _ridgeShape = Relief3D.Shape;
        _ridgeValid = true;
        _ridgeVertCount = 0;

        // Five progressively coarser rings stitched directly onto z = 0 and z = depth.
        float[] rings = RidgeRings;
        const int xStep = 16;
        const int halfSpan = 576;
        int cols = (halfSpan * 2) / xStep + 1;
        int needed = 2 * (cols - 1) * (rings.Length - 1) * 6 + 2 * (cols - 1) * 6;
        if (_ridgeVerts.Length < needed)
            _ridgeVerts = new VertexPositionColorTexture[needed];

        int minX = Math.Max(0, centerX - halfSpan);
        int maxX = Math.Min(Main.maxTilesX - 1, centerX + halfSpan);
        LandShape shape = Relief3D.Shape;

        for (int side = 0; side < 2; side++)
        {
            bool back = side == 1;
            int edgeZ = back ? depth - 1 : 0;
            float baseZ = back ? depth : 0f;
            float dir = back ? 1f : -1f;

            Vector3 EvalPoint(int wx, int rIdx, out Color col)
            {
                float dz = rings[rIdx];
                var sample = SampleSurface(wx);
                float groundY = sample.GroundY;
                float t = rIdx == 0 ? 0f : MathF.Pow(dz / rings[^1], 0.82f);
                bool ocean = sample.Primary == BiomeKind.Ocean && sample.SecondaryWeight < 0.5f;
                // Match HorizonGeometry3D.Height at the valley rim (including Relief3D round hills).
                int reliefRow = !ocean && shape != LandShape.Stretched ? Relief3D.GroundRow(wx, edgeZ, depth) : -1;
                float rimGround = reliefRow >= 0
                    ? reliefRow
                    : groundY - (ocean ? World3D.OceanDeltaValue(wx, edgeZ, depth / 2) : World3D.ValleyRimRaise(depth, wx, edgeZ));
                float anchorGround = MathHelper.Lerp(rimGround, groundY, Math.Min(1f, rIdx * 0.5f));
                float rise = 0f;
                if (rIdx > 0)
                {
                    float rA = BiomeRidgeProfile(sample.Primary, wx, dz * dir + baseZ, t);
                    rise = sample.SecondaryWeight > 0.02f
                        ? MathHelper.Lerp(rA, BiomeRidgeProfile(sample.Secondary, wx, dz * dir + baseZ, t), sample.SecondaryWeight)
                        : rA;
                }
                float y = -anchorGround + rise;
                float bandShade = 0.94f - 0.14f * t;
                Vector3 rgb = sample.RidgeColor.ToVector3() * bandShade;
                if (sample.Primary == BiomeKind.Snow && rise > 20f)
                    rgb = Vector3.Lerp(rgb, new Vector3(0.92f, 0.96f, 1f), Math.Clamp((rise - 20f) / 18f, 0f, 0.55f));
                col = new Color(Math.Clamp(rgb.X, 0f, 1f), Math.Clamp(rgb.Y, 0f, 1f), Math.Clamp(rgb.Z, 0f, 1f));
                return new Vector3(wx, y, baseZ + dz * dir);
            }

            for (int wx = minX; wx < maxX; wx += xStep)
            {
                int wx1 = Math.Min(wx + xStep, maxX);
                for (int r = 0; r < rings.Length - 1; r++)
                {
                    Vector3 p00 = EvalPoint(wx, r, out Color c00);
                    Vector3 p10 = EvalPoint(wx1, r, out Color c10);
                    Vector3 p11 = EvalPoint(wx1, r + 1, out Color c11);
                    Vector3 p01 = EvalPoint(wx, r + 1, out Color c01);

                    // Slope-based shading matching HorizonGeometry3D.cs so the seam is invisible.
                    float dx = (p10.Y - p00.Y) / Math.Max(1, wx1 - wx);
                    float dz = (p01.Y - p00.Y) / MathF.Max(1f, rings[r + 1] - rings[r]);
                    float up = 1f / MathF.Sqrt(1f + dx * dx + dz * dz);
                    float grain = ((wx * 73 ^ (r + side * 13) * 151) & 31) * 0.0018f - 0.028f;
                    float shade = 0.66f + (0.34f - 0.08f * dx + 0.06f * dz) * up + grain;
                    Color Tint(Color c) => new(c.ToVector3() * Math.Clamp(shade, 0.45f, 1.08f));

                    Color t00 = Tint(c00), t10 = Tint(c10), t11 = Tint(c11), t01 = Tint(c01);
                    _ridgeVerts[_ridgeVertCount++] = new(p00, t00, Vector2.Zero);
                    _ridgeVerts[_ridgeVertCount++] = new(p10, t10, Vector2.Zero);
                    _ridgeVerts[_ridgeVertCount++] = new(p11, t11, Vector2.Zero);
                    _ridgeVerts[_ridgeVertCount++] = new(p00, t00, Vector2.Zero);
                    _ridgeVerts[_ridgeVertCount++] = new(p11, t11, Vector2.Zero);
                    _ridgeVerts[_ridgeVertCount++] = new(p01, t01, Vector2.Zero);
                    // Deep outer drop wall so looking down from a sky island or tower never shows a floating edge.
                    if (r == rings.Length - 2)
                    {
                        Vector3 drop = Vector3.Down * 280f;
                        Color d0 = new(t01.ToVector3() * 0.68f), d1 = new(t11.ToVector3() * 0.68f);
                        _ridgeVerts[_ridgeVertCount++] = new(p01, t01, Vector2.Zero);
                        _ridgeVerts[_ridgeVertCount++] = new(p11, t11, Vector2.Zero);
                        _ridgeVerts[_ridgeVertCount++] = new(p11 + drop, d1, Vector2.Zero);
                        _ridgeVerts[_ridgeVertCount++] = new(p01, t01, Vector2.Zero);
                        _ridgeVerts[_ridgeVertCount++] = new(p11 + drop, d1, Vector2.Zero);
                        _ridgeVerts[_ridgeVertCount++] = new(p01 + drop, d0, Vector2.Zero);
                    }
                }
            }
        }
    }

    public void Dispose()
    {
        _mistTexture?.Dispose();
        _mistTexture = null;
        foreach (var tex in _archTextures.Values)
            tex?.Dispose();
        _archTextures.Clear();
        _ridgeValid = false;
    }
}
