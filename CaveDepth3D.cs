using System;
using Terraria;
using Terraria.ID;

namespace Terrarium3D;

// Depth variety under the surface. World3D decides the voxel and Apply then
// changes it:
//   - cave air: how far it stays open in front and behind varies per tile and
//     biome, rounded towards the 2D cave walls, with rock pillars;
//   - rock: alcoves beside caves, and pockets (some with a tunnel) in the depth;
//   - ore: a rounded vein at HomeZ plus two lenses at other depths, host rock
//     elsewhere. Only ever a subset of the old full-depth bar;
//   - natural cave chests: drawn 6..16 layers off HomeZ, in a niche.
// HomeZ +/- 1, built rooms and anything near liquid are never changed.
// Everything is computed once per column from the original tiles around it
// (Natural3D) and the world id, so no edit reshapes it.
public static class CaveDepth3D
{
    private const int KeepLedges = 12;  // layers where World3D's own ledges stay
    private const byte NoLo = 255;

    private enum Biome { Stone, Ice, Jungle, Desert, Evil, Mushroom }

    internal struct Profile
    {
        public bool Ready, Active, Envelope, Carves, ChestAir, ChestFloor, Pillar;
        public ushort Host, Ore;               // Ore: own ore type, 0 if none
        public ushort Rock;                    // own rock, where a pillar's ends must hold
        public byte Front, Back;               // open layers below / above HomeZ
        public byte PillarLo, PillarHi;        // z range of the pillar through this x
        public byte A0, A1, B0, B1, C0, C1;    // z ranges carved open
        public byte Core, S0, S1, T0, T1;      // ore: half thickness, two lenses
        public byte ChestZ;
    }

    internal static bool Apply(ref Profile p, int tx, int ty, int z, int depth, int surface, int underworld,
        bool organic, bool solid, ref ushort type)
    {
        int d = z - depth / 2, f = Math.Abs(d);
        if (f <= 1)
            return solid;
        // Above ground only ore is shaped: a lone tile of it would run from glass to glass.
        if (ty < surface && !(solid && IsOre(type)))
            return solid;
        if (!p.Ready)
            Load(ref p, tx, ty, depth, surface, underworld, organic);
        if (!p.Active)
            return solid;
        if (p.ChestZ != 0 && Math.Abs(z - p.ChestZ) <= 1)
        {
            if (p.ChestFloor)
            {
                type = p.Host;
                return true;
            }
            if (p.ChestAir)
            {
                type = 0;
                return false;
            }
        }
        bool pillar = z >= p.PillarLo && z <= p.PillarHi;
        // Neither relief nor a recess undercuts the floor or ceiling of a pillar.
        if (pillar && !solid && p.Rock != 0)
        {
            type = p.Rock;
            solid = true;
        }
        if (p.Envelope)
        {
            int open = d < 0 ? p.Front : p.Back;
            if (f > open || pillar && p.Pillar)
            {
                if (!solid)
                {
                    type = p.Host;
                    solid = true;
                }
            }
            else if (f > KeepLedges)
            {
                type = 0;
                solid = false;
            }
        }
        if (p.Carves && !(pillar && p.Rock != 0)
            && (z >= p.A0 && z <= p.A1 || z >= p.B0 && z <= p.B1 || z >= p.C0 && z <= p.C1))
        {
            type = 0;
            return false;
        }
        // Ore only survives where this column's own vein is; rock copied from a
        // neighbouring ore tile becomes host rock too.
        if (solid && IsOre(type) && !(type == p.Ore
            && (f <= p.Core || z >= p.S0 && z <= p.S1 || z >= p.T0 && z <= p.T1)))
            type = p.Host;
        return solid;
    }

    // Collision asks about the same few columns many times a tick, and a profile
    // only depends on the original tiles: the last one built in each cell of a
    // 64 x 64 window is kept. One cache per thread, so none is read half written.
    [ThreadStatic] private static (long Key, Profile Profile)[] _cache;

    private static void Load(ref Profile p, int tx, int ty, int depth, int surface, int underworld, bool organic)
    {
        _cache ??= new (long, Profile)[64 * 64];
        ref var slot = ref _cache[(tx & 63) * 64 + (ty & 63)];
        // Surface and underworld belong to the world, so the version covers them.
        long key = (long)Natural3D.Version << 40 | (long)depth << 31 | (organic ? 1L << 30 : 0)
            | (long)tx << 15 | (uint)ty;
        if (slot.Key != key)
        {
            Build(ref p, tx, ty, depth, surface, underworld, organic);
            slot = (key, p);
        }
        p = slot.Profile;
    }

    private static void Build(ref Profile p, int tx, int ty, int depth, int surface, int underworld, bool organic)
    {
        p.Ready = true;
        p.A0 = p.B0 = p.C0 = p.S0 = p.T0 = p.PillarLo = NoLo;
        if (depth < 60)
            return;
        NaturalTile t = Natural3D.At(tx, ty);
        int home = depth / 2;
        p.Active = true;
        p.Host = ty < surface && LawnAt(tx, ty, out ushort lawn) ? lawn : HostRock(tx, ty);
        if (t.HasTile && IsOre(t.TileType))
        {
            p.Ore = t.TileType;
            OreShape(ref p, tx, ty, home, depth);
        }
        if (!organic || ty < surface + 12 || ty >= underworld - 10)
            return;

        bool solidTile = IsSolidTile(t);
        bool open = !t.HasTile || (!Main.tileSolid[t.TileType] && !Main.tileSolidTop[t.TileType]
            && t.TileType is not (TileID.ClosedDoor or TileID.OpenDoor or TileID.Trees));
        bool rock = solidTile && (p.Ore != 0 || IsNaturalRock(t.TileType));
        if (!open && !rock)
            return;
        Pillar(ref p, tx, home);
        if (rock && p.PillarLo != NoLo)
            p.Rock = p.Ore != 0 ? p.Host : t.TileType;
        if (NearBuiltOrLiquid(tx, ty) || World3D.IsRoomWallTile(tx, ty))
            return;

        Biome biome = BiomeOf(t, p.Host);
        int maxOpen = Math.Min(30, home - 4);
        if (open)
        {
            p.Envelope = true;
            int wall = Distance(tx, ty, true);
            float round = wall switch { 1 => 0.4f, 2 => 0.6f, 3 => 0.78f, 4 => 0.9f, _ => 1f };
            p.Front = (byte)Math.Clamp((int)(Extent(biome, tx, ty, 0) * round), 5, maxOpen);
            p.Back = (byte)Math.Clamp((int)(Extent(biome, tx, ty, 1) * round), 5, maxOpen);
            p.Pillar = biome is Biome.Stone or Biome.Ice;
        }
        NearChest(ref p, tx, ty, depth, solidTile);
        if (p.ChestZ != 0 || HoldsSomething(tx, ty) || IsSand(tx, ty) || IsSand(tx, ty - 1))
            return;
        Pocket(ref p, biome, tx, ty, home, depth);
        if (rock)
            Alcoves(ref p, tx, ty, home, depth);
    }

    // Open layers on one side of HomeZ, before rounding: a height field whose
    // grain gives each biome its shape.
    private static float Extent(Biome biome, int tx, int ty, int side)
    {
        var (fx, fy, detail, step, mean) = biome switch
        {
            Biome.Ice => (0.21f, 0.045f, 0.25f, 5, 0),       // tall faceted slots
            Biome.Jungle => (0.11f, 0.14f, 0.5f, 1, 3),      // roomy and lumpy
            Biome.Desert => (0.025f, 0.37f, 0.15f, 4, 0),    // flat strata
            Biome.Evil => (0.33f, 0.07f, 0.3f, 4, -4),       // tight jagged ribs
            Biome.Mushroom => (0.05f, 0.07f, 0.1f, 1, 6),    // wide domes
            _ => (0.1f, 0.14f, 0.3f, 2, 0),                   // big rounded caverns
        };
        float n = Noise(tx * fx, ty * fy, side) * (1f - detail)
            + Noise(tx * fx * 2.7f, ty * fy * 2.7f, side + 7) * detail;
        n = Math.Clamp((n - 0.5f) * 2f + 0.5f, 0f, 1f);
        // Boulder-sized bumps, so no wall stays flat.
        float bump = biome == Biome.Desert ? 0f : (Noise(tx * 0.34f, ty * 0.41f, side + 11) - 0.5f) * 9f;
        float open = 16f + mean * 2 / 3f + (n - 0.5f) * 24f + bump;
        // Stone caverns get tall buttresses and the niches between them.
        if (biome == Biome.Stone)
            open -= MathF.Max(0f, Noise(tx * 0.23f, ty * 0.11f, side + 13) - 0.57f) * 30f;
        // Jungle keeps root-like shelves every few rows.
        if (biome == Biome.Jungle && (ty + (int)(Noise(tx * 0.13f, side, 9) * 4f)) % 6 == 0)
            open *= 0.6f;
        return MathF.Round(open / step) * step;
    }

    // Floor-to-ceiling rock columns standing inside stone and ice chambers. Placed
    // by x alone: every row of a chamber agrees, so no pillar stops in mid-air.
    private static void Pillar(ref Profile p, int tx, int home)
    {
        const int Cell = 11;
        int cx = tx / Cell;
        if (Hash(cx, 0, 71) > 0.45f)
            return;
        int px = cx * Cell + 2 + (int)(Hash(cx, 0, 72) * (Cell - 4));
        int dx = Math.Abs(tx - px);
        if (dx > 1)
            return;
        int side = Hash(cx, 0, 73) < 0.5f ? -1 : 1;
        int z = home + side * (7 + (int)(Hash(cx, 0, 74) * 9f));
        int half = dx == 0 ? 1 : 0;
        p.PillarLo = (byte)(z - half);
        p.PillarHi = (byte)(z + half);
    }

    // One hidden chamber per 16x12 cell at most, some with a tunnel towards HomeZ.
    private static void Pocket(ref Profile p, Biome biome, int tx, int ty, int home, int depth)
    {
        int cx = tx / 16, cy = ty / 12;
        float chance = 0.45f + (biome == Biome.Jungle ? 0.15f : 0f);
        if (Hash(cx, cy, 61) >= chance)
            return;
        int px = cx * 16 + 6 + (int)(Hash(cx, cy, 62) * 5f), py = cy * 12 + 5 + (int)(Hash(cx, cy, 63) * 3f);
        float rx = 3f + Hash(cx, cy, 64) * 3f, ry = 2.5f + Hash(cx, cy, 65) * 2f, rz = 3f + Hash(cx, cy, 66) * 5f;
        int side = Hash(cx, cy, 67) < 0.5f ? -1 : 1;
        int center = home + side * (10 + (int)(Hash(cx, cy, 68) * 16f));
        float u = (tx - px) / rx, v = (ty - py) / ry;
        float q = 1f - u * u - v * v + (Noise(tx * 0.45f, ty * 0.45f, 69) - 0.5f) * 0.5f;
        float half = q > 0f ? rz * MathF.Sqrt(Math.Min(q, 1f)) : 0f;
        int lo = center - (int)half, hi = center + (int)half;
        bool inside = half >= 1f;
        // A rounded mouth about 5 wide and 4 tall.
        float mx = tx - px, my = ty - py + 0.5f;
        if (Hash(cx, cy, 70) < 0.6f && mx * mx / 4.8f + my * my / 4.5f <= 1f)
        {
            int mouth = home + side * 2;
            lo = Math.Min(inside ? lo : center, mouth);
            hi = Math.Max(inside ? hi : center, mouth);
            inside = true;
        }
        if (!inside)
            return;
        (p.A0, p.A1) = Clip(lo, hi, side, home, depth);
        p.Carves = true;
    }

    // Recesses in cave walls: the outline of the cave grows at some depths.
    private static void Alcoves(ref Profile p, int tx, int ty, int home, int depth)
    {
        int air = Distance(tx, ty, false);
        if (air > 3)
            return;
        float threshold = 0.60f + 0.05f * (air - 1);
        for (int side = -1; side <= 1; side += 2)
        {
            float n = Noise(tx * 0.19f, ty * 0.23f, 21 + side);
            if (n <= threshold)
                continue;
            int start = 5 + (int)(Noise(tx * 0.06f, ty * 0.08f, 31 + side) * 14f);
            int length = 2 + (int)((n - threshold) * 30f);
            var (lo, hi) = side < 0 ? (home - start - length, home - start) : (home + start, home + start + length);
            if (side < 0)
                (p.B0, p.B1) = Clip(lo, hi, side, home, depth);
            else
                (p.C0, p.C1) = Clip(lo, hi, side, home, depth);
            p.Carves = true;
        }
    }

    // Never within HomeZ +/- 1, never through the glass.
    private static (byte, byte) Clip(int lo, int hi, int side, int home, int depth)
    {
        lo = Math.Max(lo, side < 0 ? 3 : home + 2);
        hi = Math.Min(hi, side < 0 ? home - 2 : depth - 4);
        return lo <= hi ? ((byte)lo, (byte)hi) : (NoLo, (byte)0);
    }

    private static void OreShape(ref Profile p, int tx, int ty, int home, int depth)
    {
        p.Core = (byte)(1 + (int)(Noise(tx * 0.4f, ty * 0.4f, 40) * 5f));
        for (int k = 0; k < 2; k++)
        {
            int half = (int)((Noise(tx * 0.27f, ty * 0.27f, 43 + k) - 0.42f) * 10f);
            if (half < 0)
                continue;
            int center = home + (k == 0 ? 1 : -1)
                * (11 + (int)(Noise(tx * 0.05f, ty * 0.05f, 41 + k) * 16f));
            byte lo = (byte)Math.Clamp(center - half, 2, depth - 3), hi = (byte)Math.Clamp(center + half, 2, depth - 3);
            if (k == 0)
                (p.S0, p.S1) = (lo, hi);
            else
                (p.T0, p.T1) = (lo, hi);
        }
    }

    // ---- chests ----

    // The depth of a chest that came with the world, as it stands now. False: it
    // stays where World3D puts it.
    internal static bool TryChestZ(int tx, int ty, ushort tileType, out int z)
    {
        z = 0;
        if (tileType is not (TileID.Containers or TileID.Containers2) || !Natural3D.IsOriginalChest(tx, ty))
            return false;
        Tile t = Main.tile[tx, ty];
        int ax = tx - (t.TileFrameX % 36 >= 18 ? 1 : 0), ay = ty - (t.TileFrameY % 36 >= 18 ? 1 : 0);
        return !Crafting3D.IsPlacedAtHome(ax, ay) && ChestDepth(ax, ay, World3D.Depth, out z);
    }

    // Where the chest the world had with this anchor belongs: natural cave
    // chests only (rooms, built floors and watersides keep theirs).
    private static bool ChestDepth(int ax, int ay, int depth, out int z)
    {
        z = 0;
        if (depth < 60 || ay < (int)Main.worldSurface + 12 || ay >= World3D.UnderworldY - 10
            || ax < 4 || ax >= Main.maxTilesX - 4 || ay >= Main.maxTilesY - 4
            || !NaturalFloor(ax, ay + 2) || !NaturalFloor(ax + 1, ay + 2) || NearBuiltOrLiquid(ax, ay))
            return false;
        int distance = 6 + (int)(Hash(ax, ay, 81) * 7f);
        z = depth / 2 + (Hash(ax, ay, 82) < 0.5f ? -distance : distance);
        return true;
    }

    private static bool NaturalFloor(int x, int y)
        => IsSolidTile(Natural3D.At(x, y)) && IsNaturalRock(Natural3D.At(x, y).TileType);

    // Keeps the niche of a nearby moved chest: air in its cells and around them,
    // and a floor under it.
    private static void NearChest(ref Profile p, int tx, int ty, int depth, bool solidTile)
    {
        for (int ay = ty - 2; ay <= ty + 1; ay++)
            for (int ax = tx - 2; ax <= tx + 1; ax++)
            {
                if (ax < 0 || ax >= Main.maxTilesX || ay < 0 || ay >= Main.maxTilesY)
                    continue;
                NaturalTile c = Natural3D.At(ax, ay);
                if (!c.HasTile || c.TileType is not (TileID.Containers or TileID.Containers2)
                    || c.TileFrameX % 36 != 0 || c.TileFrameY != 0
                    || !ChestDepth(ax, ay, depth, out int z))
                    continue;
                int dx = tx - ax, dy = ty - ay, home = depth / 2;
                if (dy == 2)
                {
                    if (!solidTile)
                        continue;
                    p.ChestFloor = true;
                }
                else if (p.Envelope)
                {
                    int need = Math.Abs(z - home) + (dy >= 0 && dx is 0 or 1 ? 2 : 0);
                    if (z < home)
                        p.Front = (byte)Math.Max((int)p.Front, need);
                    else
                        p.Back = (byte)Math.Max((int)p.Back, need);
                    p.ChestAir = dy is 0 or 1 && dx is 0 or 1;
                    p.PillarLo = NoLo;
                    p.PillarHi = 0;
                }
                p.ChestZ = (byte)z;
                return;
            }
    }

    // ---- tiles ----

    private static bool IsOre(ushort type)
        => type < TileID.Sets.Ore.Length && TileID.Sets.Ore[type] || type is >= 63 and <= 68; // gems

    private static bool IsSolidTile(NaturalTile t)
        => t.HasTile && t.TileType < Main.tileSolid.Length && t.TileType < Main.tileSolidTop.Length
            && Main.tileSolid[t.TileType] && !Main.tileSolidTop[t.TileType];

    private static bool IsNaturalRock(ushort type) => type is TileID.Dirt or TileID.Stone or TileID.Mud
        or TileID.ClayBlock or TileID.SnowBlock or TileID.IceBlock or TileID.CorruptIce or TileID.FleshIce
        or TileID.HallowedIce or TileID.Sandstone or TileID.HardenedSand or TileID.CorruptSandstone
        or TileID.CrimsonSandstone or TileID.HallowSandstone or TileID.CorruptHardenedSand
        or TileID.CrimsonHardenedSand or TileID.HallowHardenedSand or TileID.Ebonstone or TileID.Crimstone
        or TileID.Pearlstone or TileID.Granite or TileID.Marble or TileID.Ash or TileID.Grass
        or TileID.JungleGrass or TileID.MushroomGrass or TileID.CorruptGrass or TileID.CrimsonGrass
        or TileID.HallowedGrass;

    // The rock a vein or a cave sits in: the nearest natural, non-ore tile.
    private static ushort HostRock(int tx, int ty)
    {
        for (int d = 0; d <= 4; d++)
            for (int i = 0; i < (d == 0 ? 1 : 4); i++)
            {
                int x = tx + (i == 0 ? d : i == 1 ? -d : 0), y = ty + (i == 2 ? d : i == 3 ? -d : 0);
                if (x < 0 || x >= Main.maxTilesX || y < 0 || y >= Main.maxTilesY)
                    continue;
                NaturalTile n = Natural3D.At(x, y);
                if (IsSolidTile(n) && IsNaturalRock(n.TileType))
                    return n.TileType is TileID.JungleGrass or TileID.MushroomGrass ? TileID.Mud
                        : n.TileType is TileID.Grass or TileID.CorruptGrass or TileID.CrimsonGrass
                            or TileID.HallowedGrass ? TileID.Dirt : n.TileType;
            }
        return Natural3D.At(tx, ty).WallType switch
        {
            WallID.CrimstoneUnsafe => TileID.Crimstone,
            WallID.EbonstoneUnsafe => TileID.Ebonstone,
            WallID.SnowWallUnsafe => TileID.SnowBlock,
            WallID.IceUnsafe => TileID.IceBlock,
            WallID.MudUnsafe or WallID.JungleUnsafe or WallID.MushroomUnsafe => TileID.Mud,
            WallID.Sandstone => TileID.Sandstone,
            WallID.DirtUnsafe => TileID.Dirt,
            _ => ty >= World3D.UnderworldY ? TileID.Ash : TileID.Stone,
        };
    }

    // The lawn that takes over from surface ore off the middle.
    internal static bool OreLawn(int tx, int ty, int surface, ushort type, out ushort grass)
    {
        grass = 0;
        return ty < surface && IsOre(type) && LawnAt(tx, ty, out grass);
    }

    // The grass beside a bare tile, up to 4 across and one step up or down.
    private static bool LawnAt(int tx, int ty, out ushort grass)
    {
        grass = 0;
        if (ty < 1 || IsSolidTile(Natural3D.At(tx, ty - 1)))
            return false;
        for (int d = 1; d <= 4; d++)
            for (int i = 0; i < 6; i++)
            {
                int x = tx + (i % 2 == 0 ? d : -d), y = ty + (i / 2 == 2 ? -1 : i / 2);
                if (x < 0 || x >= Main.maxTilesX || y >= Main.maxTilesY)
                    continue;
                NaturalTile n = Natural3D.At(x, y);
                if (IsSolidTile(n) && GrassTop3D.IsGrass(n.TileType))
                {
                    grass = n.TileType;
                    return true;
                }
            }
        return false;
    }

    private static Biome BiomeOf(NaturalTile t, ushort host)
    {
        if (t.WallType == WallID.MushroomUnsafe || t.HasTile && t.TileType == TileID.MushroomGrass)
            return Biome.Mushroom;
        return host switch
        {
            TileID.SnowBlock or TileID.IceBlock or TileID.CorruptIce or TileID.FleshIce
                or TileID.HallowedIce => Biome.Ice,
            TileID.Mud => Biome.Jungle,
            TileID.Sandstone or TileID.HardenedSand or TileID.CorruptSandstone or TileID.CrimsonSandstone
                or TileID.HallowSandstone or TileID.CorruptHardenedSand or TileID.CrimsonHardenedSand
                or TileID.HallowHardenedSand => Biome.Desert,
            TileID.Ebonstone or TileID.Crimstone => Biome.Evil,
            _ => Biome.Stone,
        };
    }

    // Tiles away, up to 4, of the nearest rock (or open cell) in a straight line; 5 if none.
    private static int Distance(int tx, int ty, bool toRock)
    {
        for (int d = 1; d <= 4; d++)
            for (int i = 0; i < 4; i++)
            {
                int x = tx + (i == 0 ? d : i == 1 ? -d : 0), y = ty + (i == 2 ? d : i == 3 ? -d : 0);
                if (x >= 0 && x < Main.maxTilesX && y >= 0 && y < Main.maxTilesY
                    && IsSolidTile(Natural3D.At(x, y)) == toRock)
                    return d;
            }
        return 5;
    }

    // Rooms, anything built, and liquids (which would be left hanging).
    private static bool NearBuiltOrLiquid(int tx, int ty)
    {
        for (int y = Math.Max(0, ty - 2); y <= Math.Min(Main.maxTilesY - 1, ty + 2); y++)
            for (int x = Math.Max(0, tx - 2); x <= Math.Min(Main.maxTilesX - 1, tx + 2); x++)
            {
                NaturalTile n = Natural3D.At(x, y);
                if (n.LiquidAmount > 0
                    || n.WallType != WallID.None && (World3D.IsConstructedRoomWall(n.WallType) || Main.wallHouse[n.WallType]))
                    return true;
                if (!n.HasTile || IsOre(n.TileType))
                    continue;
                ushort type = n.TileType;
                if (type < Main.tileSolidTop.Length && Main.tileSolidTop[type] && type != TileID.Pots
                    || type is not (TileID.Containers or TileID.Containers2 or TileID.Pots
                        or TileID.Cloud or TileID.RainCloud) && World3D.IsStructuralTile(type))
                    return true;
            }
        return false;
    }

    // A crystal, orb or altar standing on this tile keeps its ground.
    private static bool HoldsSomething(int tx, int ty)
    {
        for (int y = Math.Max(0, ty - 2); y < ty; y++)
            if (Natural3D.At(tx, y).HasTile && Natural3D.At(tx, y).TileType
                is TileID.Containers or TileID.Containers2 or TileID.Heart or TileID.ShadowOrbs or TileID.DemonAltar)
                return true;
        return false;
    }

    private static bool IsSand(int tx, int ty)
        => ty >= 0 && Natural3D.At(tx, ty).HasTile && Natural3D.At(tx, ty).TileType
            is TileID.Sand or TileID.Ebonsand or TileID.Crimsand or TileID.Pearlsand or TileID.Silt or TileID.Slush;

    // ---- noise, stable per world ----

    private static float Hash(int x, int y, int seed)
    {
        uint h = unchecked((uint)(x * 7349 + y * 9173 + seed * 104729 + Main.worldID * 331));
        h ^= h >> 13;
        h *= 0x5bd1e995u;
        h ^= h >> 15;
        return (h & 0xFFFF) / 65535f;
    }

    private static float Noise(float fx, float fy, int seed)
    {
        int x = (int)MathF.Floor(fx), y = (int)MathF.Floor(fy);
        float tx = fx - x, ty = fy - y;
        tx = tx * tx * (3f - 2f * tx);
        ty = ty * ty * (3f - 2f * ty);
        float a = Hash(x, y, seed), b = Hash(x + 1, y, seed), c = Hash(x, y + 1, seed), d = Hash(x + 1, y + 1, seed);
        float ab = a + (b - a) * tx;
        return ab + (c + (d - c) * tx - ab) * ty;
    }
}
