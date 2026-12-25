using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace Terrarium3D;

// Shapes the underground Crimson into organic 3D veins instead of straight
// corridors stretched from glass to glass:
//   - the entrance tunnel and every finger tunnel are round tubes that wind
//     through the depth around the 2D slice;
//   - the central cavern becomes a large round chamber slightly off-center;
//   - each Crimson Heart sits inside a round bulbous chamber;
//   - a bumpy crimstone rind a few blocks thick wraps every tube and chamber,
//     with ordinary rock (stone / dirt) beyond.
// Home and Home +/- 1 stay 100% faithful to the 2D map. Other caves, dungeon
// bricks, constructed rooms, ores and living trees are left untouched.
// Built once per world from Natural3D (never live edits), O(1) lookup per voxel.
internal static class CrimsonVeins3D
{
    internal const int NoClaim = -2, Air = -1;

    private const int Strip = 32;
    private const int Pad = 18;           // margin around each Crimson for lining and rock fade
    private const int MinCavityAir = 180; // smallest heartless CrimstoneUnsafe component to shape
    private const int Lining = 5;         // base crimstone shell thickness around tubes/chambers
    private const int GlassMargin = 4;    // vein air never gets closer than this to z = 0 / depth - 1

    private const byte FlagCavity = 1;    // natural air (or non-solid) inside wall 83
    private const byte FlagHeartPod = 2;  // crimstone right around a heart opened off Home
    private const byte FlagRim = 4;       // solid crimstone belonging to this Crimson's shell

    private sealed class Region
    {
        public Rectangle Box;
        public byte[] Flags;
        public byte[] AirLo, AirHi;       // open z interval [lo..hi], empty when lo > hi
        public byte[] SkinLo, SkinHi;     // crimstone rind z interval [lo..hi], empty when lo > hi
        public ushort[] Host;             // ordinary rock type outside the rind
        public Vector2 Mid;               // center of the big central chamber
        public float MidR;
        public List<Vector2> Hearts = new();
    }

    private static int _version = -1, _depth, _surface, _underworld;
    private static readonly object Gate = new();
    private static Dictionary<int, Region[]> _strips;
    private static List<Region> _regions;

    internal static void Reset()
    {
        lock (Gate)
        {
            _version = -1;
            _strips = null;
            _regions = null;
        }
    }

    // What the underground Crimson has at (tx, ty, z): a tile type, Air, or NoClaim.
    internal static int At(int tx, int ty, int z, int depth, int surface, int home)
    {
        if (depth < 60 || Relief3D.Shape == LandShape.Stretched || ty < surface + 2)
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
            if ((f & FlagCavity) != 0)
            {
                if (z >= reg.AirLo[i] && z <= reg.AirHi[i])
                    return Air;
                if (z >= reg.SkinLo[i] && z <= reg.SkinHi[i])
                    return TileID.Crimstone;
                return reg.Host[i];
            }
            if ((f & FlagHeartPod) != 0)
            {
                if (z >= reg.AirLo[i] && z <= reg.AirHi[i])
                    return Air;
                if (z >= reg.SkinLo[i] && z <= reg.SkinHi[i])
                    return TileID.Crimstone;
                if (t.HasTile && t.TileType == TileID.Crimstone)
                    return reg.Host[i];
                return NoClaim;
            }
            // Non-Crimson caves crossing the Crimson stay completely as they are.
            if (!solid)
                return NoClaim;
            if (t.TileType == TileID.Crimstone)
            {
                if (z >= reg.SkinLo[i] && z <= reg.SkinHi[i])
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
        if (depth < 60 || Relief3D.Shape == LandShape.Stretched || ty < surface + 2 || z == home)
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
            if (z >= reg.SkinLo[i] && z <= reg.SkinHi[i])
                return false;
            rock = reg.Host[i];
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
        if (_version == ver && _depth == depth && _surface == surface && _underworld == underworld)
            return _strips;
        lock (Gate)
        {
            if (_version == ver && _depth == depth && _surface == surface && _underworld == underworld)
                return _strips;
            var regions = Scan(depth, surface, underworld);
            Dictionary<int, Region[]> strips = null;
            if (regions.Count > 0)
            {
                var temp = new Dictionary<int, List<Region>>();
                foreach (Region reg in regions)
                {
                    int s0 = reg.Box.Left / Strip, s1 = (reg.Box.Right - 1) / Strip;
                    for (int s = s0; s <= s1; s++)
                    {
                        if (!temp.TryGetValue(s, out var list))
                            temp[s] = list = new();
                        list.Add(reg);
                    }
                }
                strips = new();
                foreach (var (s, list) in temp)
                    strips[s] = list.ToArray();
            }
            _regions = regions;
            _strips = strips;
            _depth = depth;
            _surface = surface;
            _underworld = underworld;
            _version = ver;
            return _strips;
        }
    }

    private static bool IsCrimsonWall(ushort wall) => wall == WallID.CrimstoneUnsafe;

    private static bool IsDungeonWall(ushort w) => w is WallID.BlueDungeonUnsafe or WallID.BlueDungeonSlabUnsafe
        or WallID.BlueDungeonTileUnsafe or WallID.GreenDungeonUnsafe or WallID.GreenDungeonSlabUnsafe
        or WallID.GreenDungeonTileUnsafe or WallID.PinkDungeonUnsafe or WallID.PinkDungeonSlabUnsafe
        or WallID.PinkDungeonTileUnsafe;

    private static bool IsDungeonBrick(ushort t) => t is TileID.BlueDungeonBrick or TileID.GreenDungeonBrick or TileID.PinkDungeonBrick;

    private static bool IsProtected(NaturalTile t)
    {
        if (t.WallType != 0 && (IsDungeonWall(t.WallType) || t.WallType == WallID.LivingWoodUnsafe || Main.wallHouse[t.WallType]))
            return true;
        if (!t.HasTile)
            return false;
        ushort type = t.TileType;
        if (IsDungeonBrick(type) || type is TileID.LivingWood or TileID.LivingMahogany or TileID.LeafBlock or TileID.LivingMahoganyLeaves)
            return true;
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

        // Track visited wall-83 cells over [yStart..yEnd).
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

                    // 4-connected flood-fill through natural CrimstoneUnsafe wall.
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
                // Must actually reach below the surface line to be an underground Crimson.
                if (y1 < surface + 4)
                    continue;

                int bx0 = Math.Max(0, x0 - Pad);
                int by0 = Math.Max(0, y0 - Pad);
                int bx1 = Math.Min(w - 1, x1 + Pad);
                int by1 = Math.Min(underworld - 1, y1 + Pad);
                var box = new Rectangle(bx0, by0, bx1 - bx0 + 1, by1 - by0 + 1);
                Region built = BuildRegion(box, queue, hearts, depth, surface);
                if (built != null)
                    regions.Add(built);
            }
        }
        return regions;
    }

    private static Region BuildRegion(Rectangle box, List<(int X, int Y)> cells, List<Vector2> hearts, int depth, int surface)
    {
        int bw = box.Width, bh = box.Height, total = bw * bh;
        int home = depth / 2;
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

        // 2. Host rock outside the crimstone shell (Stone / Dirt / local rock),
        //    sampled from non-crimstone solid neighbors or rockLayer fallback.
        int rockLayer = (int)Main.rockLayer;
        for (int ly = 0; ly < bh; ly++)
        {
            int ty = box.Y + ly;
            ushort fallback = ty >= rockLayer ? TileID.Stone : TileID.Dirt;
            for (int lx = 0; lx < bw; lx++)
            {
                int i = ly * bw + lx;
                NaturalTile n = Natural3D.At(box.X + lx, ty);
                if (n.HasTile && IsSolid(n) && IsHostRock(n.TileType))
                    host[i] = n.TileType;
                else
                    host[i] = 0;
            }
        }
        // Simple 2-pass nearest-neighbor propagation of host rock into crimstone/cavity cells.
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
                // Keep natural host rock as Stone/Dirt rather than odd isolated clay speckles inside a rock wall.
                if (hType == TileID.ClayBlock) hType = fallback;
                host[i] = hType;
            }
        }

        // 3. Distance transform inside cavity air:
        //    dist = distance to nearest solid cell (0 on rock, max at central chamber center)
        //    ball = radius of largest inscribed disc inside cavity covering (x, y)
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
                // Prefer chamber cells below surface + 10 for the central chamber seed.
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
            // Fallback: pick deepest max-dist air cell.
            for (int i = 0; i < total; i++)
                if (isAir[i] && dist[i] > bestDist) { bestDist = dist[i]; midIdx = i; }
        }
        if (midIdx < 0)
            return null;

        float midX = box.X + midIdx % bw + 0.5f;
        float midY = box.Y + midIdx / bw + 0.5f;
        float midR = Math.Max(4f, bestDist);

        // 4. Mark solid crimstone belonging to this Crimson's shell (outDist <= 18 from cavity/wall).
        var outDist = new float[total];
        for (int i = 0; i < total; i++)
            outDist[i] = (isAir[i] || compWall[i]) ? 0f : 1e6f;
        Transform(outDist, bw, bh);
        for (int ly = 0; ly < bh; ly++)
            for (int lx = 0; lx < bw; lx++)
            {
                int i = ly * bw + lx;
                if (outDist[i] <= 18f * 18f)
                    flags[i] |= FlagRim;
            }

        // Seed deterministic per-Crimson winding phase & central chamber depth bias.
        int seed = unchecked((int)(midX * 73856093 + midY * 19349663 + Main.worldID * 83492791));
        float chamberSide = ((Mix((uint)seed) & 0xFFFF) / 32767.5f - 1f);
        // Clearly off-center (8..14 layers away from Home) so the big chamber isn't always dead-center.
        float chamberShift = MathF.Sign(chamberSide == 0f ? 1f : chamberSide)
            * MathHelper.Lerp(8f, Math.Min(14f, Math.Max(6f, depth * 0.16f)), MathF.Abs(chamberSide));

        // 5. Compute raw winding radius & centerline shift per cavity air cell, then smooth
        //    so chamber-to-tunnel junctions blend organically with no sharp cliff walls.
        int minZ = GlassMargin;
        int maxZ = depth - 1 - GlassMargin;
        float[] rzMap = new float[total];
        float[] shiftMap = new float[total];

        for (int ly = 0; ly < bh; ly++)
        {
            int ty = box.Y + ly;
            float belowSurf = Smooth(Math.Clamp((ty - (surface + 1)) / 22f, 0f, 1f));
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
                float tunnelR = Math.Clamp(b * 1.25f + 2.2f, 6.5f, 17f);
                float chamberR = Math.Min(b * 1.05f, depth * 0.34f);
                float rz = MathHelper.Lerp(tunnelR, chamberR, tChamber);

                // Subtle organic pulsing / rib rings along the vein.
                float ribPhase = Noise(tx * 0.08f, ty * 0.08f, seed + 31) * 4f;
                float rib = MathF.Sin(rad * 0.50f + ribPhase);
                float rough = (Noise(tx * 0.11f, ty * 0.11f, seed + 47) - 0.5f) * 2f;
                rz *= 1f + 0.10f * rib + 0.09f * rough;
                rzMap[i] = rz;

                // Strong winding centerline offset in depth, unique per branch angle!
                float branchPhase = Noise(MathF.Cos(ang) * 2.3f, MathF.Sin(ang) * 2.3f, seed + 5) * MathHelper.TwoPi;
                float wave = 0.72f * MathF.Sin(rad * 0.135f + branchPhase)
                    + 0.38f * (Noise(tx * 0.042f, ty * 0.042f, seed + 19) - 0.5f) * 2.5f;
                float maxShift = Math.Max(0f, rz - 1.8f);
                float branchShift = Math.Clamp(wave * maxShift, -maxShift, maxShift);
                // Keep vein well clear of both glasses.
                float glassCap = Math.Max(0f, Math.Min(home - minZ, maxZ - home) - rz);
                float shift = Math.Clamp(MathHelper.Lerp(branchShift, chamberShift, tChamber) * belowSurf, -glassCap - 4f, glassCap + 4f);
                shiftMap[i] = shift;
            }
        }

        // Two-pass box blur over air cells removes any abrupt step between chamber and tunnels.
        BlurAir(rzMap, isAir, bw, bh, 3);
        BlurAir(shiftMap, isAir, bw, bh, 4);

        for (int ly = 0; ly < bh; ly++)
        {
            int ty = box.Y + ly;
            float belowSurf = Smooth(Math.Clamp((ty - (surface + 1)) / 22f, 0f, 1f));
            for (int lx = 0; lx < bw; lx++)
            {
                int i = ly * bw + lx;
                if (!isAir[i])
                    continue;
                float d = dist[i];
                float b = MathF.Sqrt(Math.Max(1f, -ballField[i]));
                float rz = rzMap[i];
                float shift = shiftMap[i] * belowSurf;
                shiftMap[i] = shift;

                // Circular tube cross-section: chord half-width sqrt(d * (2R - d)).
                float R = Math.Max(b, 3f);
                float frac = Math.Clamp(d * (2f * R - d) / (R * R), 0f, 1f);
                float openHalf = Math.Max(2.5f, rz * MathF.Sqrt(frac));
                float cz = home + shift;
                int lo = Math.Clamp((int)MathF.Ceiling(cz - openHalf), minZ, home - 1);
                int hi = Math.Clamp((int)MathF.Floor(cz + openHalf), home + 1, maxZ);
                // Ensure every walkable tunnel cell stays at least 5 blocks wide in depth.
                if (d >= 1.5f && hi - lo + 1 < 5)
                {
                    if (shift >= 0f) hi = Math.Min(maxZ, lo + 4);
                    else lo = Math.Max(minZ, hi - 4);
                    lo = Math.Min(lo, home - 1);
                    hi = Math.Max(hi, home + 1);
                }
                airLo[i] = (byte)lo;
                airHi[i] = (byte)hi;
            }
        }

        // 6. Sculpt round bulbous heart chambers around every Crimson Heart, offset cleanly
        //    to one side of Home so Home becomes a natural alcove side rather than a flat wall
        //    splitting the chamber down its middle.
        foreach (Vector2 hc in hearts)
        {
            int hx = (int)hc.X, hy = (int)hc.Y;
            float baseShift = 0f;
            float bestHeartD2 = 1e9f;
            for (int dy = -12; dy <= 12; dy++)
                for (int dx = -12; dx <= 12; dx++)
                {
                    int lx = hx + dx - box.X, ly = hy + dy - box.Y;
                    if ((uint)lx >= bw || (uint)ly >= bh) continue;
                    int idx = ly * bw + lx;
                    if (!isAir[idx]) continue;
                    float d2 = dx * dx + dy * dy;
                    if (d2 < bestHeartD2) { bestHeartD2 = d2; baseShift = shiftMap[idx]; }
                }
            float sign = baseShift != 0f ? MathF.Sign(baseShift) : (((Mix((uint)(hx * 31 + hy * 97 + seed)) & 1) == 0) ? 1f : -1f);
            float heartShift = Math.Clamp(sign * Math.Max(4.2f, Math.Min(6.0f, MathF.Abs(baseShift) + 1.5f)), -6.5f, 6.5f);
            float heartZ = home + heartShift;
            float podR = 7.0f;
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
                    float rN = podR + 0.65f * Noise(tx * 0.25f, ty * 0.25f, seed + 71);
                    float u2 = (tx + 0.5f - hc.X) * (tx + 0.5f - hc.X) + (ty + 0.5f - hc.Y) * (ty + 0.5f - hc.Y);
                    if (u2 >= rN * rN)
                        continue;
                    float hz = MathF.Sqrt(rN * rN - u2);
                    int lo = Math.Clamp((int)MathF.Ceiling(heartZ - hz), minZ, maxZ);
                    int hi = Math.Clamp((int)MathF.Floor(heartZ + hz), minZ, maxZ);
                    if (lo > hi)
                        continue;
                    // On solid crimstone cells outside the 2D pocket, keep the dome cleanly on
                    // the off-center side of Home so we don't leave a thin wall slicing its center.
                    if (!isAir[i])
                    {
                        if (heartShift >= 0f) lo = Math.Max(lo, home + 1);
                        else hi = Math.Min(hi, home - 1);
                        if (lo > hi)
                            continue;
                        flags[i] |= FlagHeartPod;
                    }
                    if (lo < airLo[i]) airLo[i] = (byte)lo;
                    if (hi > airHi[i]) airHi[i] = (byte)hi;
                }
        }

        // 7. Dilate every open vein/chamber cell by Lining blocks in 3D to form the bumpy crimstone rind.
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
                // Skip interior cells whose neighbors have the same or wider opening in every direction.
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

        // Bumpy outer edge on the crimstone rind so stone/crimstone never looks ruler-smooth.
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
            Flags = flags,
            AirLo = airLo,
            AirHi = airHi,
            SkinLo = skinLo,
            SkinHi = skinHi,
            Host = host,
            Mid = new Vector2(midX, midY),
            MidR = midR,
            Hearts = hearts,
        };
    }

    // ---- math helpers ----

    private static float Smooth(float t) => t * t * (3f - 2f * t);

    // Separable blur over cavity air cells only, preventing sharp step jumps between rooms and tubes.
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

    // Smooth value noise in [-1, 1] over (x, y).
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

    // Felzenszwalb exact squared Euclidean distance transform in-place over w x h.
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
