using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace Terrarium3D;

// Shapes the underground Crimson into organic 3D veins that wind far across the
// depth between the two glass walls:
//   - each Crimson computes a smooth 1-Lipschitz Drift(tx, ty) field used by
//     Relief3D.Drift / World3D.Home so the whole tunnel, its blocks, hearts,
//     altars, stalactites, pots and water move together toward different glasses;
//   - Drift fades cleanly to 0 before the surface rule's drift, before the
//     underworld, with distance from the Crimson, and around hives, dungeon,
//     living trees, houses and the temple;
//   - every tube and heart chamber wraps organically around its local Home layer
//     with a bumpy crimstone rind that fades unevenly over ~40 rows into the
//     surface land (no flat horizontal cut line, no dirt collar in the mouth).
// Built once per world from Natural3D (never live edits), O(1) lookup per voxel.
internal static class CrimsonVeins3D
{
    internal const int NoClaim = -2, Air = -1;

    private const int Strip = 32;
    private const int Pad = 20;           // margin around each Crimson for lining and rock fade
    private const int DriftPad = 48;      // margin beyond the Crimson where Drift fades back to 0
    private const int MinCavityAir = 180; // smallest heartless CrimstoneUnsafe component to shape
    private const int Lining = 5;         // base crimstone shell thickness around tubes/chambers
    private const int GlassMargin = 4;    // vein air never gets closer than this to z = 0 / depth - 1
    private const int BlendReach = 42;    // rows above surface where Crimson throat/blend begins

    private const byte FlagCavity = 1;    // natural air (or non-solid) inside wall 83
    private const byte FlagHeartPod = 2;  // crimstone right around a heart opened off Home
    private const byte FlagRim = 4;       // solid crimstone belonging to this Crimson's shell

    private sealed class Region
    {
        public Rectangle Box;             // voxel-shaping box
        public Rectangle DriftBox;        // larger box where Home drifts smoothly to/from 0
        public sbyte[] Drift;             // per (tx, ty) in DriftBox: offset from depth / 2
        public byte[] Flags;              // per (tx, ty) in Box
        public byte[] AirLo, AirHi;       // open z interval [lo..hi], empty when lo > hi
        public byte[] SkinLo, SkinHi;     // crimstone rind z interval [lo..hi], empty when lo > hi
        public ushort[] Host;             // ordinary rock type outside the rind
        public int Seed;
        public Vector2 Mid;               // center of the big central chamber
        public float MidR;
        public List<Vector2> Hearts = new();
    }

    private static int _version = -1, _depth, _surface, _underworld;
    private static LandShape _shape;
    private static readonly object Gate = new();
    private static Dictionary<int, Region[]> _strips;
    private static Dictionary<int, Region[]> _driftStrips;
    private static List<Region> _regions;

    internal static void Reset()
    {
        lock (Gate)
        {
            _version = -1;
            _strips = null;
            _driftStrips = null;
            _regions = null;
        }
    }

    // Offset from depth / 2 for World3D.Home(tx, ty) below the surface rule's drift.
    internal static int Drift(int tx, int ty, int depth, int surface)
    {
        if (depth < 60 || Relief3D.Shape != LandShape.Round || ty < surface - Relief3D.Widen)
            return 0;
        int underworld = World3D.UnderworldY;
        if (ty >= underworld - 24)
            return 0;
        Ensure(depth, surface, underworld);
        Dictionary<int, Region[]> dStrips = _driftStrips;
        if (dStrips == null || !dStrips.TryGetValue(tx / Strip, out Region[] list))
            return 0;
        for (int r = 0; r < list.Length; r++)
        {
            Region reg = list[r];
            if (!reg.DriftBox.Contains(tx, ty))
                continue;
            int d = reg.Drift[(ty - reg.DriftBox.Y) * reg.DriftBox.Width + (tx - reg.DriftBox.X)];
            if (d != 0)
                return d;
        }
        return 0;
    }

    // What the underground Crimson has at (tx, ty, z): a tile type, Air, or NoClaim.
    internal static int At(int tx, int ty, int z, int depth, int surface, int home)
    {
        if (depth < 60 || Relief3D.Shape == LandShape.Stretched || ty < surface - BlendReach)
            return NoClaim;
        if (z == home)
            return NoClaim;
        int underworld = World3D.UnderworldY;
        if (ty >= underworld - 10)
            return NoClaim;

        Dictionary<int, Region[]> strips = Ensure(depth, surface, underworld);
        if (strips == null || !strips.TryGetValue(tx / Strip, out Region[] list))
            return NoClaim;

        for (int r = 0; r < list.Length; r++)
        {
            Region reg = list[r];
            if (!reg.Box.Contains(tx, ty))
                continue;
            int i = (ty - reg.Box.Y) * reg.Box.Width + (tx - reg.Box.X);
            byte f = reg.Flags[i];
            if (f == 0 && reg.SkinLo[i] > reg.SkinHi[i])
                continue;

            NaturalTile t = Natural3D.At(tx, ty);
            if (IsProtected(t))
                return NoClaim;

            bool solid = IsSolid(t);
            // Wavy uneven transition between full-depth surface land and the underground rind.
            // Eliminates the flat horizontal line at surface + 2 and softens the mouth collar.
            int seamY = surface + 2 + (int)MathF.Round(
                Noise(tx * 0.04f, 0f, reg.Seed + 211) * 14f +
                Noise(tx * 0.12f, 0f, reg.Seed + 223) * 5f);
            float blend = Smooth(Math.Clamp((ty - (seamY - 20)) / 42f, 0f, 1f));
            bool inSurfaceBand = ty < surface + 2;

            // Compute blended crimstone rind around this column's opening.
            int sLo = reg.SkinLo[i], sHi = reg.SkinHi[i];
            if (sLo <= sHi && blend < 1f)
            {
                float expand = (1f - blend) * (depth * 0.55f)
                    + (1f - blend) * Noise(tx * 0.09f, ty * 0.09f, reg.Seed + 241) * 10f;
                int ex = Math.Max(0, (int)MathF.Round(expand));
                sLo = Math.Max(0, sLo - ex);
                sHi = Math.Min(depth - 1, sHi + ex);
            }

            if ((f & FlagCavity) != 0)
            {
                // Above surface + 2, let Relief3D shape the mouth air, only keeping crimstone walls.
                if (inSurfaceBand)
                    return NoClaim;
                if (z >= reg.AirLo[i] && z <= reg.AirHi[i])
                    return Air;
                if (z >= sLo && z <= sHi)
                    return TileID.Crimstone;
                return reg.Host[i];
            }
            if ((f & FlagHeartPod) != 0 && !inSurfaceBand)
            {
                if (z >= reg.AirLo[i] && z <= reg.AirHi[i])
                    return Air;
                if (z >= sLo && z <= sHi)
                    return TileID.Crimstone;
                if (t.HasTile && t.TileType == TileID.Crimstone)
                    return reg.Host[i];
                return NoClaim;
            }
            // Non-Crimson caves crossing the Crimson stay completely as they are.
            if (!solid)
                return NoClaim;
            // Inside the upper mouth throat (above surface + 2), paint bare dirt walls beside
            // the Crimson shaft as crimstone so there is no brown dirt collar inside the throat.
            if (inSurfaceBand)
            {
                if (t.TileType is TileID.Dirt or TileID.Stone or TileID.ClayBlock
                    && sLo <= sHi && z >= reg.SkinLo[i] && z <= reg.SkinHi[i]
                    && NearCavity(reg, tx, ty, 3) && ty > Natural3D.GroundTop(tx) + 2)
                    return TileID.Crimstone;
                if (blend <= 0f)
                    return NoClaim;
                if (t.TileType == TileID.Crimstone)
                {
                    if (z >= sLo && z <= sHi)
                        return TileID.Crimstone;
                    if ((f & FlagRim) != 0)
                        return reg.Host[i];
                }
                return NoClaim;
            }
            if (t.TileType == TileID.Crimstone)
            {
                if (z >= sLo && z <= sHi)
                    return TileID.Crimstone;
                if ((f & FlagRim) != 0)
                    return reg.Host[i];
                return NoClaim;
            }
            if (IsHostRock(t.TileType) && z >= reg.SkinLo[i] && z <= reg.SkinHi[i])
                return TileID.Crimstone;
            return NoClaim;
        }
        return NoClaim;
    }

    // If a neighboring non-Crimson cave or CaveDepth3D copied Crimstone from the 2D
    // slice beyond this Crimson's crimstone rind, replace it with the ordinary host rock.
    internal static bool TryOuterRock(int tx, int ty, int z, int depth, int surface, int home, out ushort rock)
    {
        rock = 0;
        if (depth < 60 || Relief3D.Shape == LandShape.Stretched || ty < surface - 18 || z == home)
            return false;
        int underworld = World3D.UnderworldY;
        if (ty >= underworld - 10)
            return false;
        Dictionary<int, Region[]> strips = Ensure(depth, surface, underworld);
        if (strips == null || !strips.TryGetValue(tx / Strip, out Region[] list))
            return false;
        for (int r = 0; r < list.Length; r++)
        {
            Region reg = list[r];
            if (!reg.Box.Contains(tx, ty))
                continue;
            int i = (ty - reg.Box.Y) * reg.Box.Width + (tx - reg.Box.X);
            int seamY = surface + 2 + (int)MathF.Round(
                Noise(tx * 0.04f, 0f, reg.Seed + 211) * 14f +
                Noise(tx * 0.12f, 0f, reg.Seed + 223) * 5f);
            float blend = Smooth(Math.Clamp((ty - (seamY - 20)) / 42f, 0f, 1f));
            if (blend <= 0f)
                return false;
            int sLo = reg.SkinLo[i], sHi = reg.SkinHi[i];
            if (sLo <= sHi && blend < 1f)
            {
                int ex = Math.Max(0, (int)MathF.Round((1f - blend) * (depth * 0.55f)));
                sLo = Math.Max(0, sLo - ex);
                sHi = Math.Min(depth - 1, sHi + ex);
            }
            if (z >= sLo && z <= sHi)
                return false;
            rock = reg.Host[i];
            return true;
        }
        return false;
    }

    private static bool NearCavity(Region reg, int tx, int ty, int radius)
    {
        int bw = reg.Box.Width, bh = reg.Box.Height;
        for (int dy = -radius; dy <= radius; dy++)
            for (int dx = -radius; dx <= radius; dx++)
            {
                int lx = tx + dx - reg.Box.X, ly = ty + dy - reg.Box.Y;
                if ((uint)lx < bw && (uint)ly < bh && (reg.Flags[ly * bw + lx] & FlagCavity) != 0)
                    return true;
            }
        return false;
    }

    // For tests and tools: returns info about all detected underground Crimsons.
    internal static int RegionCount
    {
        get
        {
            var strips = Ensure(World3D.Depth, (int)Main.worldSurface, World3D.UnderworldY);
            return strips == null ? 0 : _regions.Count;
        }
    }

    internal static (Rectangle Box, Vector2 Mid, float MidR, Vector2[] Hearts) RegionInfo(int index)
    {
        Ensure(World3D.Depth, (int)Main.worldSurface, World3D.UnderworldY);
        Region r = _regions[index];
        return (r.Box, r.Mid, r.MidR, r.Hearts.ToArray());
    }

    // ---- lazy build ----

    private static Dictionary<int, Region[]> Ensure(int depth, int surface, int underworld)
    {
        Natural3D.Ensure();
        int ver = Natural3D.Version;
        LandShape shape = Relief3D.Shape;
        if (_version == ver && _depth == depth && _surface == surface && _underworld == underworld && _shape == shape)
            return _strips;
        lock (Gate)
        {
            if (_version == ver && _depth == depth && _surface == surface && _underworld == underworld && _shape == shape)
                return _strips;
            var regions = Scan(depth, surface, underworld);
            Dictionary<int, Region[]> strips = IndexStrips(regions, r => r.Box);
            Dictionary<int, Region[]> driftStrips = IndexStrips(regions, r => r.DriftBox);
            _regions = regions;
            _strips = strips;
            _driftStrips = driftStrips;
            _depth = depth;
            _surface = surface;
            _underworld = underworld;
            _shape = shape;
            _version = ver;
            return _strips;
        }
    }

    private static Dictionary<int, Region[]> IndexStrips(List<Region> regions, Func<Region, Rectangle> getBox)
    {
        if (regions.Count == 0)
            return null;
        var temp = new Dictionary<int, List<Region>>();
        foreach (Region reg in regions)
        {
            Rectangle b = getBox(reg);
            int s0 = b.Left / Strip, s1 = (b.Right - 1) / Strip;
            for (int s = s0; s <= s1; s++)
            {
                if (!temp.TryGetValue(s, out var list))
                    temp[s] = list = new();
                list.Add(reg);
            }
        }
        var result = new Dictionary<int, Region[]>(temp.Count);
        foreach (var (s, list) in temp)
            result[s] = list.ToArray();
        return result;
    }

    private static bool IsCrimsonWall(ushort wall) => wall == WallID.CrimstoneUnsafe;

    private static bool IsDungeonWall(ushort w) => w is WallID.BlueDungeonUnsafe or WallID.BlueDungeonSlabUnsafe
        or WallID.BlueDungeonTileUnsafe or WallID.GreenDungeonUnsafe or WallID.GreenDungeonSlabUnsafe
        or WallID.GreenDungeonTileUnsafe or WallID.PinkDungeonUnsafe or WallID.PinkDungeonSlabUnsafe
        or WallID.PinkDungeonTileUnsafe;

    private static bool IsDungeonBrick(ushort t) => t is TileID.BlueDungeonBrick or TileID.GreenDungeonBrick or TileID.PinkDungeonBrick;

    private static bool IsDriftZeroTile(NaturalTile t)
    {
        if (t.WallType != 0 && (IsDungeonWall(t.WallType)
            || t.WallType == WallID.LivingWoodUnsafe
            || t.WallType == WallID.HiveUnsafe
            || t.WallType == WallID.LihzahrdBrickUnsafe
            || Main.wallHouse[t.WallType]))
            return true;
        if (!t.HasTile)
            return false;
        ushort type = t.TileType;
        return IsDungeonBrick(type)
            || type is TileID.LivingWood or TileID.LivingMahogany or TileID.LeafBlock or TileID.LivingMahoganyLeaves
            || type is TileID.Hive or TileID.LihzahrdBrick;
    }

    private static bool IsProtected(NaturalTile t)
    {
        if (IsDriftZeroTile(t))
            return true;
        if (!t.HasTile)
            return false;
        ushort type = t.TileType;
        if (type < TileID.Sets.Ore.Length && TileID.Sets.Ore[type])
            return true;
        if (World3D.IsStructuralTile(type) && type is not (TileID.Pots or TileID.Heart or TileID.ShadowOrbs or TileID.DemonAltar))
            return true;
        return false;
    }

    private static bool IsSolid(NaturalTile t)
        => t.HasTile && t.TileType < Main.tileSolid.Length && t.TileType < Main.tileSolidTop.Length
            && Main.tileSolid[t.TileType] && !Main.tileSolidTop[t.TileType];

    private static bool IsHostRock(ushort type)
        => type is TileID.Stone or TileID.Dirt or TileID.ClayBlock or TileID.Mud
            or TileID.Sandstone or TileID.HardenedSand or TileID.Granite or TileID.Marble
            or TileID.SnowBlock or TileID.IceBlock;

    private static List<Region> Scan(int depth, int surface, int underworld)
    {
        var regions = new List<Region>();
        int w = Main.maxTilesX, h = Main.maxTilesY;
        int yStart = Math.Max(10, surface - 70);
        int yEnd = Math.Min(h - 1, underworld - 10);
        if (w <= 0 || yStart >= yEnd)
            return regions;

        var seen = new HashSet<long>();
        var queue = new List<(int X, int Y)>(4096);
        var hearts = new List<Vector2>();

        for (int y = yStart; y < yEnd; y++)
        {
            for (int x = 1; x < w - 1; x++)
            {
                NaturalTile n = Natural3D.At(x, y);
                if (!IsCrimsonWall(n.WallType) || IsProtected(n))
                    continue;
                long startKey = (long)x << 16 | (uint)y;
                if (!seen.Add(startKey))
                    continue;

                queue.Clear();
                hearts.Clear();
                queue.Add((x, y));
                int x0 = x, x1 = x, y0 = y, y1 = y, airCount = 0;

                for (int qi = 0; qi < queue.Count; qi++)
                {
                    var (cx, cy) = queue[qi];
                    if (cx < x0) x0 = cx;
                    if (cx > x1) x1 = cx;
                    if (cy < y0) y0 = cy;
                    if (cy > y1) y1 = cy;
                    NaturalTile ct = Natural3D.At(cx, cy);
                    if (!IsSolid(ct))
                        airCount++;
                    if (ct.HasTile && ct.TileType == TileID.ShadowOrbs
                        && ct.TileFrameX % 36 == 0 && ct.TileFrameY % 36 == 0)
                        hearts.Add(new Vector2(cx + 1f, cy + 1f));

                    TryPush(cx - 1, cy);
                    TryPush(cx + 1, cy);
                    TryPush(cx, cy - 1);
                    TryPush(cx, cy + 1);
                }

                void TryPush(int nx, int ny)
                {
                    if (nx < 1 || nx >= w - 1 || ny < yStart || ny >= yEnd)
                        return;
                    NaturalTile nt = Natural3D.At(nx, ny);
                    if (!IsCrimsonWall(nt.WallType) || IsProtected(nt))
                        return;
                    long k = (long)nx << 16 | (uint)ny;
                    if (seen.Add(k))
                        queue.Add((nx, ny));
                }

                if (hearts.Count == 0 && airCount < MinCavityAir)
                    continue;
                if (y1 < surface + 4)
                    continue;

                int bx0 = Math.Max(0, x0 - Pad);
                int by0 = Math.Max(0, y0 - Pad);
                int bx1 = Math.Min(w - 1, x1 + Pad);
                int by1 = Math.Min(underworld - 1, y1 + Pad);
                var box = new Rectangle(bx0, by0, bx1 - bx0 + 1, by1 - by0 + 1);
                Region built = BuildRegion(box, queue, hearts, depth, surface, underworld);
                if (built != null)
                    regions.Add(built);
            }
        }
        return regions;
    }

    private static Region BuildRegion(Rectangle box, List<(int X, int Y)> cells, List<Vector2> hearts,
        int depth, int surface, int underworld)
    {
        int bw = box.Width, bh = box.Height, total = bw * bh;
        int homeZ = depth / 2;
        var flags = new byte[total];
        var airLo = new byte[total];
        var airHi = new byte[total];
        var skinLo = new byte[total];
        var skinHi = new byte[total];
        var host = new ushort[total];
        Array.Fill(airLo, (byte)255);
        Array.Fill(skinLo, (byte)255);

        // 1. Mark cavity air & wall-83 membership from the flood-filled component.
        var compWall = new bool[total];
        var isAir = new bool[total];
        foreach (var (tx, ty) in cells)
        {
            int i = (ty - box.Y) * bw + (tx - box.X);
            compWall[i] = true;
            if (!IsSolid(Natural3D.At(tx, ty)))
            {
                isAir[i] = true;
                flags[i] |= FlagCavity;
            }
        }

        // 2. Host rock outside the crimstone shell (Stone / Dirt / local rock).
        int rockLayer = (int)Main.rockLayer;
        for (int ly = 0; ly < bh; ly++)
        {
            int ty = box.Y + ly;
            for (int lx = 0; lx < bw; lx++)
            {
                int i = ly * bw + lx;
                NaturalTile n = Natural3D.At(box.X + lx, ty);
                host[i] = (n.HasTile && IsSolid(n) && IsHostRock(n.TileType)) ? n.TileType : (ushort)0;
            }
        }
        for (int pass = 0; pass < 2; pass++)
        {
            for (int ly = 0; ly < bh; ly++)
                for (int lx = 0; lx < bw; lx++)
                {
                    int i = ly * bw + lx;
                    if (host[i] != 0) continue;
                    if (lx > 0 && host[i - 1] != 0) host[i] = host[i - 1];
                    else if (ly > 0 && host[i - bw] != 0) host[i] = host[i - bw];
                }
            for (int ly = bh - 1; ly >= 0; ly--)
                for (int lx = bw - 1; lx >= 0; lx--)
                {
                    int i = ly * bw + lx;
                    if (host[i] != 0) continue;
                    if (lx + 1 < bw && host[i + 1] != 0) host[i] = host[i + 1];
                    else if (ly + 1 < bh && host[i + bw] != 0) host[i] = host[i + bw];
                }
        }
        for (int ly = 0; ly < bh; ly++)
        {
            ushort fallback = (box.Y + ly) >= rockLayer ? TileID.Stone : TileID.Dirt;
            for (int lx = 0; lx < bw; lx++)
            {
                int i = ly * bw + lx;
                ushort hType = host[i] != 0 ? host[i] : fallback;
                if (hType == TileID.ClayBlock) hType = fallback;
                host[i] = hType;
            }
        }

        // 3. Distance transform inside cavity air: dist to wall & maximal inscribed ball.
        var distField = new float[total];
        for (int i = 0; i < total; i++)
            distField[i] = isAir[i] ? 1e6f : 0f;
        Transform(distField, bw, bh);

        var dist = new float[total];
        var ballField = new float[total];
        int midIdx = -1;
        float bestDist = -1f;
        for (int i = 0; i < total; i++)
        {
            if (isAir[i])
            {
                float d = MathF.Sqrt(distField[i]);
                dist[i] = d;
                ballField[i] = -Math.Min(distField[i], 36f * 36f);
                int ty = box.Y + i / bw;
                if (ty >= surface + 6 && d > bestDist)
                {
                    bestDist = d;
                    midIdx = i;
                }
            }
            else
            {
                ballField[i] = 1e6f;
            }
        }
        Transform(ballField, bw, bh);

        if (midIdx < 0)
        {
            for (int i = 0; i < total; i++)
                if (isAir[i] && dist[i] > bestDist) { bestDist = dist[i]; midIdx = i; }
        }
        if (midIdx < 0)
            return null;

        float midX = box.X + midIdx % bw + 0.5f;
        float midY = box.Y + midIdx / bw + 0.5f;
        float midR = Math.Max(4f, bestDist);

        // 4. Mark solid crimstone belonging to this Crimson's shell.
        var outDist = new float[total];
        for (int i = 0; i < total; i++)
            outDist[i] = (isAir[i] || compWall[i]) ? 0f : 1e6f;
        Transform(outDist, bw, bh);
        for (int i = 0; i < total; i++)
            if (outDist[i] <= 20f * 20f)
                flags[i] |= FlagRim;

        int seed = unchecked((int)(midX * 73856093 + midY * 19349663 + Main.worldID * 83492791));

        // 5. Build the wide, smooth, 1-Lipschitz Home Drift field so the entire Crimson
        //    network swings boldly across the depth between both glass walls.
        int dx0 = Math.Max(0, box.Left - DriftPad);
        int dy0 = Math.Max(0, box.Top - DriftPad);
        int dx1 = Math.Min(Main.maxTilesX - 1, box.Right - 1 + DriftPad);
        int dy1 = Math.Min(Main.maxTilesY - 1, box.Bottom - 1 + DriftPad);
        var driftBox = new Rectangle(dx0, dy0, dx1 - dx0 + 1, dy1 - dy0 + 1);
        sbyte[] drift = BuildDrift(driftBox, midX, midY, midR, hearts, depth, surface, underworld, seed);

        int LocalHome(int tx, int ty)
        {
            if (Relief3D.Shape != LandShape.Round || !driftBox.Contains(tx, ty))
                return homeZ;
            return homeZ + drift[(ty - driftBox.Y) * driftBox.Width + (tx - driftBox.X)];
        }

        // 6. Compute smooth vein tube [airLo..airHi] centered right on each cell's local Home!
        int minZ = GlassMargin;
        int maxZ = depth - 1 - GlassMargin;
        float[] rzMap = new float[total];
        float[] wobbleMap = new float[total];

        for (int ly = 0; ly < bh; ly++)
        {
            int ty = box.Y + ly;
            float belowSurf = Smooth(Math.Clamp((ty - (surface + 1)) / 20f, 0f, 1f));
            for (int lx = 0; lx < bw; lx++)
            {
                int i = ly * bw + lx;
                if (!isAir[i])
                    continue;
                int tx = box.X + lx;
                float b = MathF.Sqrt(Math.Max(1f, -ballField[i]));
                float dx = tx + 0.5f - midX, dy = ty + 0.5f - midY;
                float rad = MathF.Sqrt(dx * dx + dy * dy);
                float ang = MathF.Atan2(dy, dx);

                float tChamber = Smooth(Math.Clamp((b - 10f) / 10f, 0f, 1f));
                float tunnelR = Math.Clamp(b * 1.15f + 1.8f, 5.8f, 14f);
                float chamberR = Math.Min(b * 0.96f, depth * 0.30f);
                float rz = MathHelper.Lerp(tunnelR, chamberR, tChamber);

                // Subtle organic pulsing / rib rings along the vein.
                float ribPhase = Noise(tx * 0.08f, ty * 0.08f, seed + 31) * 4f;
                float rib = MathF.Sin(rad * 0.52f + ribPhase);
                float rough = (Noise(tx * 0.11f, ty * 0.11f, seed + 47) - 0.5f) * 2f;
                rz *= 1f + 0.11f * rib + 0.09f * rough;
                rzMap[i] = rz;

                // Tiny organic curve around the already steeply split Home layer.
                float branchPhase = Noise(MathF.Cos(ang) * 2.3f, MathF.Sin(ang) * 2.3f, seed + 5) * MathHelper.TwoPi;
                float wave = 0.55f * MathF.Sin(rad * 0.09f + branchPhase)
                    + 0.35f * Noise(tx * 0.05f, ty * 0.05f, seed + 19);
                wobbleMap[i] = Math.Clamp(wave * Math.Min(2.4f, rz * 0.3f), -2.4f, 2.4f) * belowSurf;
            }
        }

        BlurAir(rzMap, isAir, bw, bh, 3);
        BlurAir(wobbleMap, isAir, bw, bh, 3);

        for (int ly = 0; ly < bh; ly++)
        {
            int ty = box.Y + ly;
            for (int lx = 0; lx < bw; lx++)
            {
                int i = ly * bw + lx;
                if (!isAir[i])
                    continue;
                int tx = box.X + lx;
                int localHome = LocalHome(tx, ty);
                float d = dist[i];
                float b = MathF.Sqrt(Math.Max(1f, -ballField[i]));
                float rz = rzMap[i];
                float cz = localHome + wobbleMap[i];

                // Circular tube cross-section: chord half-width sqrt(d * (2R - d)).
                float R = Math.Max(b, 3f);
                float frac = Math.Clamp(d * (2f * R - d) / (R * R), 0f, 1f);
                float openHalf = Math.Max(2.5f, rz * MathF.Sqrt(frac));
                int lo = Math.Clamp((int)MathF.Ceiling(cz - openHalf), minZ, localHome - 1);
                int hi = Math.Clamp((int)MathF.Floor(cz + openHalf), localHome + 1, maxZ);
                if (d >= 1.5f && hi - lo + 1 < 5)
                {
                    if (localHome >= homeZ) lo = Math.Max(minZ, hi - 4);
                    else hi = Math.Min(maxZ, lo + 4);
                    lo = Math.Min(lo, localHome - 1);
                    hi = Math.Max(hi, localHome + 1);
                }
                lo = Math.Clamp(lo, minZ, maxZ);
                hi = Math.Clamp(hi, lo, maxZ);
                airLo[i] = (byte)lo;
                airHi[i] = (byte)hi;
            }
        }

        // 7. Sculpt round bulbous heart chambers centered directly on each Crimson Heart's local Home
        //    so hearts near either glass stay round and clean with no diagonal sliver pockets.
        foreach (Vector2 hc in hearts)
        {
            int hx = (int)hc.X, hy = (int)hc.Y;
            int localHome = LocalHome(hx, hy);
            float podR = 6.6f;
            float heartZ = Math.Clamp(localHome, minZ + podR, maxZ - podR);
            int pr = (int)MathF.Ceiling(podR + 1.5f);
            for (int dy = -pr; dy <= pr; dy++)
                for (int dx = -pr; dx <= pr; dx++)
                {
                    int tx = hx + dx, ty = hy + dy;
                    int lx = tx - box.X, ly = ty - box.Y;
                    if ((uint)lx >= bw || (uint)ly >= bh || ty < surface + 2)
                        continue;
                    int i = ly * bw + lx;
                    NaturalTile nt = Natural3D.At(tx, ty);
                    if (!compWall[i] && !(nt.HasTile && nt.TileType == TileID.Crimstone))
                        continue;
                    if (IsProtected(nt))
                        continue;
                    float rN = podR + 0.6f * Noise(tx * 0.25f, ty * 0.25f, seed + 71);
                    float u2 = (tx + 0.5f - hc.X) * (tx + 0.5f - hc.X) + (ty + 0.5f - hc.Y) * (ty + 0.5f - hc.Y);
                    if (u2 >= rN * rN)
                        continue;
                    float hz = MathF.Sqrt(rN * rN - u2);
                    int lo = Math.Clamp((int)MathF.Ceiling(heartZ - hz), minZ, maxZ);
                    int hi = Math.Clamp((int)MathF.Floor(heartZ + hz), minZ, maxZ);
                    if (lo > hi)
                        continue;
                    if (!isAir[i])
                        flags[i] |= FlagHeartPod;
                    if (lo < airLo[i]) airLo[i] = (byte)lo;
                    if (hi > airHi[i]) airHi[i] = (byte)hi;
                }
        }

        // 8. Dilate every open vein/chamber cell by Lining blocks in 3D for the crimstone rind.
        int maxL = Lining + 1;
        var dzByDist = new byte[maxL + 1, maxL + 1];
        for (int dy = 0; dy <= maxL; dy++)
            for (int dx = 0; dx <= maxL; dx++)
            {
                float d2 = dx * dx + dy * dy;
                float r2 = (Lining + 0.4f) * (Lining + 0.4f);
                dzByDist[dy, dx] = d2 <= r2 ? (byte)MathF.Round(MathF.Sqrt(r2 - d2)) : (byte)255;
            }

        for (int ly = 0; ly < bh; ly++)
        {
            for (int lx = 0; lx < bw; lx++)
            {
                int i = ly * bw + lx;
                if (airLo[i] > airHi[i])
                    continue;
                int lo = airLo[i], hi = airHi[i];
                bool interior = lx > 0 && lx + 1 < bw && ly > 0 && ly + 1 < bh
                    && airLo[i - 1] <= lo && airHi[i - 1] >= hi
                    && airLo[i + 1] <= lo && airHi[i + 1] >= hi
                    && airLo[i - bw] <= lo && airHi[i - bw] >= hi
                    && airLo[i + bw] <= lo && airHi[i + bw] >= hi;
                if (interior)
                {
                    int sLo = Math.Max(0, lo - Lining);
                    int sHi = Math.Min(depth - 1, hi + Lining);
                    if (sLo < skinLo[i]) skinLo[i] = (byte)sLo;
                    if (sHi > skinHi[i]) skinHi[i] = (byte)sHi;
                    continue;
                }
                int yMin = Math.Max(0, ly - Lining), yMax = Math.Min(bh - 1, ly + Lining);
                int xMin = Math.Max(0, lx - Lining), xMax = Math.Min(bw - 1, lx + Lining);
                for (int ny = yMin; ny <= yMax; ny++)
                {
                    int ady = Math.Abs(ny - ly);
                    int rowBase = ny * bw;
                    for (int nx = xMin; nx <= xMax; nx++)
                    {
                        byte dz = dzByDist[ady, Math.Abs(nx - lx)];
                        if (dz == 255)
                            continue;
                        int j = rowBase + nx;
                        int sLo = Math.Max(0, lo - dz);
                        int sHi = Math.Min(depth - 1, hi + dz);
                        if (sLo < skinLo[j]) skinLo[j] = (byte)sLo;
                        if (sHi > skinHi[j]) skinHi[j] = (byte)sHi;
                    }
                }
            }
        }

        // Bumpy outer edge on the crimstone rind.
        for (int ly = 0; ly < bh; ly++)
        {
            int ty = box.Y + ly;
            for (int lx = 0; lx < bw; lx++)
            {
                int i = ly * bw + lx;
                if (skinLo[i] > skinHi[i])
                    continue;
                int tx = box.X + lx;
                int bLo = (int)MathF.Round(Noise(tx * 0.16f, ty * 0.16f, seed + 101) * 1.6f);
                int bHi = (int)MathF.Round(Noise(tx * 0.16f, ty * 0.16f, seed + 103) * 1.6f);
                int safeLo = airLo[i] <= airHi[i] ? Math.Max(0, airLo[i] - 3) : skinLo[i];
                int safeHi = airLo[i] <= airHi[i] ? Math.Min(depth - 1, airHi[i] + 3) : skinHi[i];
                skinLo[i] = (byte)Math.Clamp(skinLo[i] + bLo, 0, Math.Min(safeLo, (int)skinHi[i]));
                skinHi[i] = (byte)Math.Clamp(skinHi[i] + bHi, Math.Max(safeHi, (int)skinLo[i]), depth - 1);
            }
        }

        return new Region
        {
            Box = box,
            DriftBox = driftBox,
            Drift = drift,
            Flags = flags,
            AirLo = airLo,
            AirHi = airHi,
            SkinLo = skinLo,
            SkinHi = skinHi,
            Host = host,
            Seed = seed,
            Mid = new Vector2(midX, midY),
            MidR = midR,
            Hearts = hearts,
        };
    }

    // Smooth, 1-Lipschitz Drift field over DriftBox: big chamber pushed off to one side,
    // fingers alternating toward opposite glass walls (hearts 25+ layers from middle where
    // room allows), multi-tile objects flat, fading to 0 at surface/underworld/borders/
    // dungeon/hives/living trees/houses/temple.
    private static sbyte[] BuildDrift(Rectangle db, float midX, float midY, float midR,
        List<Vector2> hearts, int depth, int surface, int underworld, int seed)
    {
        int dw = db.Width, dh = db.Height, total = dw * dh;
        int homeZ = depth / 2;
        int maxSafe = Math.Clamp(homeZ - 10, 10, 38); // e.g. 38 for depth=96 -> hearts near z=10 or z=86 (10 layers from glass)

        var zero = new bool[total];
        int surfLimit = surface - Relief3D.Widen;
        int underLimit = underworld - 24;

        for (int ly = 0; ly < dh; ly++)
        {
            int ty = db.Y + ly;
            int row = ly * dw;
            bool edgeY = ly == 0 || ly == dh - 1 || ty <= surfLimit || ty >= underLimit;
            for (int lx = 0; lx < dw; lx++)
            {
                if (edgeY || lx == 0 || lx == dw - 1)
                {
                    zero[row + lx] = true;
                    continue;
                }
                if (IsDriftZeroTile(Natural3D.At(db.X + lx, ty)))
                    zero[row + lx] = true;
            }
        }

        // Choose a modest off-center chamber and sharply alternating fingers shooting
        // to opposite glasses (up to ~45 deg), plus a dramatic swing in the entrance tunnel.
        float chamberSign = (Mix((uint)(seed + 13)) & 1) == 0 ? 1f : -1f;
        float chamberTarget = chamberSign * Math.Min(maxSafe * 0.32f, 12f);

        var orderedHearts = new List<(Vector2 Pos, float Ang)>(hearts.Count);
        foreach (Vector2 hc in hearts)
            orderedHearts.Add((hc, MathF.Atan2(hc.Y - midY, hc.X - midX)));
        orderedHearts.Sort((a, b) => a.Ang.CompareTo(b.Ang));

        var heartTargets = new List<(Vector2 Pos, float Target)>(orderedHearts.Count);
        for (int k = 0; k < orderedHearts.Count; k++)
        {
            float sign = ((k & 1) == 0 ? -chamberSign : chamberSign);
            float mag = Math.Clamp(maxSafe - (Mix((uint)(seed + 79 * (k + 1))) % 3), 10f, maxSafe);
            heartTargets.Add((orderedHearts[k].Pos, sign * mag));
        }

        // Fast 4x coarse Laplace diffusion so each branch shoots out cleanly at a steep angle
        // with a slight curve rather than waving around the middle.
        const int S = 4;
        int cw = (dw + S - 1) / S + 1, ch = (dh + S - 1) / S + 1;
        var cVal = new float[cw * ch];
        var cPin = new bool[cw * ch];

        for (int cy = 0; cy < ch; cy++)
            for (int cx = 0; cx < cw; cx++)
            {
                int ci = cy * cw + cx;
                if (cx == 0 || cy == 0 || cx == cw - 1 || cy == ch - 1) { cPin[ci] = true; continue; }
                bool anyZero = false;
                for (int dy = 0; dy < S && !anyZero; dy++)
                    for (int dx = 0; dx < S && !anyZero; dx++)
                    {
                        int lx = cx * S + dx, ly = cy * S + dy;
                        if (lx >= dw || ly >= dh || zero[ly * dw + lx]) anyZero = true;
                    }
                if (anyZero) { cPin[ci] = true; continue; }
            }

        void PinDisk(float wx, float wy, float rad, float target)
        {
            int px0 = Math.Max(1, (int)((wx - rad - db.X) / S));
            int px1 = Math.Min(cw - 2, (int)((wx + rad - db.X) / S));
            int py0 = Math.Max(1, (int)((wy - rad - db.Y) / S));
            int py1 = Math.Min(ch - 2, (int)((wy + rad - db.Y) / S));
            for (int cy = py0; cy <= py1; cy++)
                for (int cx = px0; cx <= px1; cx++)
                {
                    int ci = cy * cw + cx;
                    if (cPin[ci]) continue;
                    float dx = db.X + cx * S - wx, dy = db.Y + cy * S - wy;
                    if (dx * dx + dy * dy <= rad * rad)
                    {
                        cVal[ci] = target;
                        cPin[ci] = true;
                    }
                }
        }
        PinDisk(midX, midY, Math.Max(5f, midR * 0.26f), chamberTarget);
        foreach (var (pos, target) in heartTargets)
            PinDisk(pos.X, pos.Y, 6.5f, target);
        // Swing the entrance tunnel toward the opposite side on its way down from the mouth.
        int entLo = Math.Max(db.Y + 1, surfLimit + 20);
        int entHi = Math.Min(db.Bottom - 2, (int)(midY - midR * 0.5f));
        if (entLo <= entHi)
        {
            int entY = Math.Clamp((int)((surface + 12 + midY - midR) * 0.5f), entLo, entHi);
            int entSumX = 0, entN = 0;
            int entRow = (entY - db.Y) * dw;
            for (int lx = 0; lx < dw; lx++)
                if (!zero[entRow + lx] && Natural3D.At(db.X + lx, entY).WallType == WallID.CrimstoneUnsafe)
                { entSumX += db.X + lx; entN++; }
            if (entN > 0)
                PinDisk(entSumX / (float)entN, entY, 5.5f, -chamberSign * Math.Min(26f, maxSafe * 0.72f));
        }

        var cNext = new float[cw * ch];
        for (int iter = 0; iter < 160; iter++)
        {
            for (int cy = 1; cy < ch - 1; cy++)
            {
                int row = cy * cw;
                for (int cx = 1; cx < cw - 1; cx++)
                {
                    int ci = row + cx;
                    cNext[ci] = cPin[ci]
                        ? cVal[ci]
                        : 0.25f * (cVal[ci - 1] + cVal[ci + 1] + cVal[ci - cw] + cVal[ci + cw]);
                }
            }
            (cVal, cNext) = (cNext, cVal);
        }

        // Bilinearly upsample to full resolution.
        var drift = new sbyte[total];
        for (int ly = 0; ly < dh; ly++)
        {
            float fy = ly / (float)S;
            int y0 = Math.Min(ch - 2, (int)fy);
            float ty = fy - y0;
            int row = ly * dw;
            for (int lx = 0; lx < dw; lx++)
            {
                int i = row + lx;
                if (zero[i]) { drift[i] = 0; continue; }
                float fx = lx / (float)S;
                int x0 = Math.Min(cw - 2, (int)fx);
                float tx = fx - x0;
                float a = MathHelper.Lerp(cVal[y0 * cw + x0], cVal[y0 * cw + x0 + 1], tx);
                float b = MathHelper.Lerp(cVal[(y0 + 1) * cw + x0], cVal[(y0 + 1) * cw + x0 + 1], tx);
                drift[i] = (sbyte)Math.Clamp((int)MathF.Round(MathHelper.Lerp(a, b, ty)), -maxSafe, maxSafe);
            }
        }

        // Legal [lo, hi] integer bounds enforcing |d(a) - d(b)| <= 1 everywhere and d == 0 on zero[].
        var lo = new int[total];
        var hi = new int[total];
        for (int i = 0; i < total; i++)
        {
            if (zero[i]) { lo[i] = hi[i] = 0; }
            else { lo[i] = -maxSafe; hi[i] = maxSafe; }
        }
        PropagateBounds(lo, hi, dw, dh);

        // Pin multi-tile objects (hearts, altars, pots, chests) to a single flat layer.
        // Immediately tighten neighbor bounds outward so no two objects can ever create
        // conflicting bounds (lo > hi) anywhere in DriftBox.
        var qx = new Queue<int>();
        void TightenCell(int x, int y)
        {
            qx.Enqueue(y * dw + x);
            while (qx.Count > 0)
            {
                int i = qx.Dequeue();
                int x_ = i % dw, y_ = i / dw;
                int l = lo[i], h = hi[i];
                void Step(int ni)
                {
                    bool ch = false;
                    if (l - 1 > lo[ni]) { lo[ni] = l - 1; ch = true; }
                    if (h + 1 < hi[ni]) { hi[ni] = h + 1; ch = true; }
                    if (ch) qx.Enqueue(ni);
                }
                if (x_ > 0) Step(i - 1);
                if (x_ + 1 < dw) Step(i + 1);
                if (y_ > 0) Step(i - dw);
                if (y_ + 1 < dh) Step(i + dw);
            }
        }

        void PinRect(int x0, int y0, int wObj, int hObj)
        {
            int ax = Math.Clamp(x0 - db.X, 0, dw - 1), ay = Math.Clamp(y0 - db.Y, 0, dh - 1);
            int bx = Math.Clamp(x0 + wObj - 1 - db.X, 0, dw - 1), by = Math.Clamp(y0 + hObj - 1 - db.Y, 0, dh - 1);
            int minH = maxSafe, maxL = -maxSafe, sum = 0, n = 0;
            for (int y = ay; y <= by; y++)
                for (int x = ax; x <= bx; x++)
                {
                    int i = y * dw + x;
                    if (lo[i] > maxL) maxL = lo[i];
                    if (hi[i] < minH) minH = hi[i];
                    sum += drift[i];
                    n++;
                }
            if (n == 0 || maxL > minH)
                return;
            // Pick the value closest to average that stays feasible for the whole object.
            int val = Math.Clamp((int)MathF.Round(sum / (float)n), maxL, minH);
            for (int y = ay; y <= by; y++)
                for (int x = ax; x <= bx; x++)
                {
                    int i = y * dw + x;
                    lo[i] = hi[i] = val;
                    drift[i] = (sbyte)val;
                }
            for (int y = ay; y <= by; y++)
                for (int x = ax; x <= bx; x++)
                    TightenCell(x, y);
        }

        // Hearts first so their target value is locked cleanly.
        foreach (Vector2 hc in hearts)
            PinRect((int)hc.X - 1, (int)hc.Y - 1, 2, 2);

        // Altars, pots and chests share one layer per object.
        for (int ly = 0; ly < dh; ly++)
        {
            int ty = db.Y + ly;
            for (int lx = 0; lx < dw; lx++)
            {
                int tx = db.X + lx;
                NaturalTile nt = Natural3D.At(tx, ty);
                if (!nt.HasTile) continue;
                if (nt.TileType == TileID.DemonAltar && nt.TileFrameX % 54 == 0 && nt.TileFrameY % 36 == 0)
                    PinRect(tx, ty, 3, 2);
                else if (nt.TileType is TileID.Pots or TileID.Containers or TileID.Containers2
                    && nt.TileFrameX % 36 == 0 && nt.TileFrameY % 36 == 0)
                    PinRect(tx, ty, 2, 2);
            }
        }

        // Final integer clamp and exact 1-Lipschitz smoothing so NO adjacent pair ever differs by > 1.
        for (int i = 0; i < total; i++)
            drift[i] = (sbyte)Math.Clamp(drift[i], lo[i], hi[i]);
        // Exact iterative 1-Lipschitz repair (respects every pinned lo == hi cell).
        for (int pass = 0; pass < maxSafe * 2; pass++)
        {
            bool changed = false;
            for (int ly = 0; ly < dh; ly++)
            {
                int row = ly * dw;
                for (int lx = 0; lx < dw; lx++)
                {
                    int i = row + lx;
                    int v = drift[i];
                    if (lx > 0) v = Math.Clamp(v, drift[i - 1] - 1, drift[i - 1] + 1);
                    if (ly > 0) v = Math.Clamp(v, drift[i - dw] - 1, drift[i - dw] + 1);
                    v = Math.Clamp(v, lo[i], hi[i]);
                    if (v != drift[i]) { drift[i] = (sbyte)v; changed = true; }
                }
            }
            for (int ly = dh - 1; ly >= 0; ly--)
            {
                int row = ly * dw;
                for (int lx = dw - 1; lx >= 0; lx--)
                {
                    int i = row + lx;
                    int v = drift[i];
                    if (lx + 1 < dw) v = Math.Clamp(v, drift[i + 1] - 1, drift[i + 1] + 1);
                    if (ly + 1 < dh) v = Math.Clamp(v, drift[i + dw] - 1, drift[i + dw] + 1);
                    v = Math.Clamp(v, lo[i], hi[i]);
                    if (v != drift[i]) { drift[i] = (sbyte)v; changed = true; }
                }
            }
            if (!changed) break;
        }
        return drift;
    }

    private static void PropagateBounds(int[] lo, int[] hi, int w, int h)
    {
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            for (int x = 0; x < w; x++)
            {
                int i = row + x;
                if (x > 0) { if (lo[i - 1] - 1 > lo[i]) lo[i] = lo[i - 1] - 1; if (hi[i - 1] + 1 < hi[i]) hi[i] = hi[i - 1] + 1; }
                if (y > 0) { if (lo[i - w] - 1 > lo[i]) lo[i] = lo[i - w] - 1; if (hi[i - w] + 1 < hi[i]) hi[i] = hi[i - w] + 1; }
            }
        }
        for (int y = h - 1; y >= 0; y--)
        {
            int row = y * w;
            for (int x = w - 1; x >= 0; x--)
            {
                int i = row + x;
                if (x + 1 < w) { if (lo[i + 1] - 1 > lo[i]) lo[i] = lo[i + 1] - 1; if (hi[i + 1] + 1 < hi[i]) hi[i] = hi[i + 1] + 1; }
                if (y + 1 < h) { if (lo[i + w] - 1 > lo[i]) lo[i] = lo[i + w] - 1; if (hi[i + w] + 1 < hi[i]) hi[i] = hi[i + w] + 1; }
            }
        }
    }

    // ---- math helpers ----

    private static float Smooth(float t) => t * t * (3f - 2f * t);

    private static void BlurAir(float[] field, bool[] isAir, int w, int h, int radius)
    {
        var tmp = new float[field.Length];
        for (int pass = 0; pass < 2; pass++)
        {
            for (int y = 0; y < h; y++)
            {
                int row = y * w;
                for (int x = 0; x < w; x++)
                {
                    int i = row + x;
                    if (!isAir[i]) continue;
                    float sum = 0f; int n = 0;
                    int x0 = Math.Max(0, x - radius), x1 = Math.Min(w - 1, x + radius);
                    for (int kx = x0; kx <= x1; kx++)
                        if (isAir[row + kx]) { sum += field[row + kx]; n++; }
                    tmp[i] = sum / n;
                }
            }
            for (int y = 0; y < h; y++)
            {
                int row = y * w;
                for (int x = 0; x < w; x++)
                {
                    int i = row + x;
                    if (!isAir[i]) continue;
                    float sum = 0f; int n = 0;
                    int y0 = Math.Max(0, y - radius), y1 = Math.Min(h - 1, y + radius);
                    for (int ky = y0; ky <= y1; ky++)
                        if (isAir[ky * w + x]) { sum += tmp[ky * w + x]; n++; }
                    field[i] = sum / n;
                }
            }
        }
    }

    private static uint Mix(uint h)
    {
        h ^= h >> 13;
        h *= 0x5bd1e995u;
        return h ^ (h >> 15);
    }

    private static float Noise(float x, float y, int seed)
    {
        int ix = (int)MathF.Floor(x), iy = (int)MathF.Floor(y);
        float fx = x - ix, fy = y - iy;
        fx = fx * fx * (3f - 2f * fx);
        fy = fy * fy * (3f - 2f * fy);
        float At(int a, int b)
            => (Mix(Mix((uint)(a * 7349 + b * 9173 + seed * 11717 + Main.worldID * 331))) & 0xFFFF) / 32767.5f - 1f;
        return MathHelper.Lerp(
            MathHelper.Lerp(At(ix, iy), At(ix + 1, iy), fx),
            MathHelper.Lerp(At(ix, iy + 1), At(ix + 1, iy + 1), fx), fy);
    }

    private static void Transform(float[] field, int w, int h)
    {
        int n = Math.Max(w, h);
        var f = new float[n];
        var z = new double[n + 1];
        var v = new int[n];
        for (int x = 0; x < w; x++)
            RunLine(field, x, w, h, f, z, v);
        for (int y = 0; y < h; y++)
            RunLine(field, y * w, 1, w, f, z, v);
    }

    private static void RunLine(float[] field, int start, int step, int n, float[] f, double[] z, int[] v)
    {
        for (int i = 0; i < n; i++)
            f[i] = field[start + i * step];
        int k = 0;
        v[0] = 0;
        z[0] = double.NegativeInfinity;
        z[1] = double.PositiveInfinity;
        for (int q = 1; q < n; q++)
        {
            double s;
            while (true)
            {
                int r = v[k];
                s = ((f[q] + (double)q * q) - (f[r] + (double)r * r)) / (2.0 * (q - r));
                if (s > z[k])
                    break;
                k--;
            }
            v[++k] = q;
            z[k] = s;
            z[k + 1] = double.PositiveInfinity;
        }
        k = 0;
        for (int q = 0; q < n; q++)
        {
            while (z[k + 1] < q)
                k++;
            double d = q - v[k];
            field[start + q * step] = f[v[k]] + (float)(d * d);
        }
    }
}
