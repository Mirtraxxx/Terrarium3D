using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace Terrarium3D;

// How far caves open into the depth. Today: the old 32 or so layers everywhere.
// Larga / Gigante: tunnels stay as Today, big caverns open to about 60 / 80 of
// the 96 layers, with rock pillars, and floors, walls and strata bend in depth.
public enum CaveWidth { Today, Larga, Gigante }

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
    internal static CaveWidth Width { get; private set; } = CaveWidth.Larga;

    // Reshapes the depth at once. Whoever stands where rock closes goes to the middle.
    internal static void SetWidth(CaveWidth width)
    {
        if (Width == width)
            return;
        Width = width;
        World3D.NotifyReshaped();
        if (TerrariumSystem.Active3D)
            TerrariumSystem.Player.LeaveRock();
    }

    // Underground mobs may appear this far in front of and behind HomeZ.
    internal static int MobHalfSpan => Width switch
    {
        CaveWidth.Larga => 32,
        CaveWidth.Gigante => 42,
        _ => World3D.UndergroundHalfSpan,
    };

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
        // Wide caves only.
        public bool Detail;                    // pillars, rubble or strata below
        public ulong Halls;                    // up to four hall pillars through this column, lo | hi << 8
        // Tiles to the rock that rubble banks against, 0: none. On that rock
        // itself, 1: the cell next to it may hold rubble, so it is not recessed.
        public byte Floor, Ceil, Left, Right;
        public ushort Strata;                  // own rock, whose layers bend in depth; 0: keep

        public readonly bool InHall(int z)
        {
            for (ulong h = Halls; h != 0; h >>= 16)
                if (z >= (byte)h && z <= (byte)(h >> 8))
                    return true;
            return false;
        }
    }

    internal static bool IsAirColumnInert(ref Profile p, int tx, int ty, int depth, int surface, int underworld, bool organic)
    {
        if (depth < 60 || (ty < surface && Width == CaveWidth.Today))
            return true;
        if (!p.Ready)
            Load(ref p, tx, ty, depth, surface, underworld, organic);
        return !p.Active && !p.Detail;
    }

    internal static bool IsSolidColumnInert(ref Profile p, int tx, int ty, int depth, int surface, int underworld, bool organic)
    {
        if (depth < 60 || (ty < surface && Width == CaveWidth.Today))
            return true;
        if (!p.Ready)
            Load(ref p, tx, ty, depth, surface, underworld, organic);
        return !p.Envelope && !p.Carves && !p.Detail && p.ChestZ == 0 && p.Ore == 0;
    }

    internal static bool Apply(ref Profile p, int tx, int ty, int z, int depth, int surface, int underworld,
        bool organic, bool solid, ref ushort type)
    {
        int d = z - depth / 2, f = Math.Abs(d);
        if (f <= 1)
            return solid;
        // Above ground only ore is shaped: a lone tile of it would run from glass to glass.
        if (ty < surface && Width == CaveWidth.Today && !(solid && IsOre(type)))
            return solid;
        if (!p.Ready)
            Load(ref p, tx, ty, depth, surface, underworld, organic);
        if (!p.Active)
        {
            if (solid && IsOre(type))
                type = ty >= surface ? p.Host : LawnAt(tx, ty, out ushort lawn) ? lawn : HostRock(tx, ty);
            return p.Detail ? Detail(in p, tx, ty, z, f, solid, ref type) : solid;
        }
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
        bool hall = p.Halls != 0 && p.InHall(z);
        // A pillar keeps the rock it stands on whole. A hall pillar leaves ore
        // columns alone: holding their recesses shut would add ore.
        bool held = pillar || hall && p.Ore == 0;
        // Neither relief nor a recess undercuts the floor or ceiling of a pillar.
        if (held && !solid && p.Rock != 0)
        {
            type = p.Rock;
            solid = true;
        }
        if (p.Envelope)
        {
            int open = d < 0 ? p.Front : p.Back;
            if (f > open || pillar && p.Pillar || hall)
            {
                // A wide cave ends far from where World3D sealed it with plain
                // rock, so its walls take the rock of the cave.
                if (!solid || f > KeepLedges && Width != CaveWidth.Today)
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
        // Nothing is carved out of rubble, or from the rock it rests on.
        if (p.Carves && !(held && p.Rock != 0) && !Banked(in p, tx, ty, z, f)
            && (z >= p.A0 && z <= p.A1 || z >= p.B0 && z <= p.B1 || z >= p.C0 && z <= p.C1))
        {
            type = 0;
            return false;
        }
        // Ore only survives where this column's own vein is; rock copied from a
        // neighbouring ore tile becomes host rock too.
        if (solid && IsOre(type) && !(type == p.Ore
            && (f <= p.Core || z >= p.S0 && z <= p.S1 || z >= p.T0 && z <= p.T1)))
            type = ty >= surface ? p.Host : LawnAt(tx, ty, out ushort lawn) ? lawn : HostRock(tx, ty);
        return p.Detail ? Detail(in p, tx, ty, z, f, solid, ref type) : solid;
    }

    // Wide caves: rubble banked against floors, ceilings and walls, and rock
    // layers that rise and fall through the depth.
    private static bool Detail(in Profile p, int tx, int ty, int z, int f, bool solid, ref ushort type)
    {
        if (!solid)
        {
            if (!Banked(in p, tx, ty, z, f))
                return false;
            type = p.Host;
            return true;
        }
        if (p.Strata != 0 && type == p.Strata && f >= 3)
        {
            float ramp = Math.Min(1f, (f - 2) / 8f);
            int y = ty + (int)MathF.Round(ramp * Line(tx, Bend)[z]);
            if (y != ty && y >= 0 && y < Main.maxTilesY)
            {
                NaturalTile n = Natural3D.At(tx, y);
                if (IsSolidTile(n) && IsStrata(n.TileType))
                    type = n.TileType;
            }
        }
        return true;
    }

    // One step high beside the middle, so it can always be walked; more farther out.
    private static bool Banked(in Profile p, int tx, int ty, int z, int f)
    {
        if (f < 5 || (p.Floor | p.Ceil | p.Left | p.Right) == 0)
            return false;
        int cap = f < 14 ? 1 : 3;
        return Piled(p.Floor, cap, tx, z, 0, 0.40f) || Piled(p.Ceil, cap, tx, z, 1, 0.52f)
            || Piled(p.Left, cap, ty, z, 2, 0.45f) || Piled(p.Right, cap, ty, z, 3, 0.45f);
    }

    private static bool Piled(int distance, int cap, int along, int z, int side, float level)
        => distance != 0 && distance <= cap && (Line(along, side)[z] - level) * 11f >= distance;

    // The noise of the wide caves along z for one x (or y) never changes within a
    // world, so it is kept: rubble against each of the four sides, and Bend, how
    // many rows a rock layer has moved.
    private const int Bend = 4, Lines = 5;
    [ThreadStatic] private static (long Key, float[] Values)[] _lines;

    private static float[] Line(int along, int kind)
    {
        _lines ??= new (long, float[])[64 * Lines];
        ref var slot = ref _lines[(along & 63) * Lines + kind];
        long key = (long)Main.worldID << 32 | (uint)along;
        if (slot.Values == null || slot.Key != key)
        {
            slot = (key, slot.Values ?? new float[256]);
            for (int z = 0; z < slot.Values.Length; z++)
                slot.Values[z] = kind == Bend
                    ? (Noise(along * 0.07f, z * 0.09f, 121) - 0.5f) * 10f + (Noise(along * 0.21f, z * 0.23f, 122) - 0.5f) * 4f
                    : Noise(along * 0.13f, z * 0.11f, 111 + kind);
        }
        return slot.Values;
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
        long key = (long)Natural3D.Version << 40 | (long)Width << 38 | (long)depth << 31 | (organic ? 1L << 30 : 0)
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
        bool wide = Width != CaveWidth.Today;
        // A cave that starts above the underground is already open through the
        // depth: only its straight floors and layers are broken up.
        if (wide && organic && ty < surface + 2 && ty >= surface - 80
            && BesideCaveWall(tx, ty) && !NearBuiltOrLiquid(tx, ty))
        {
            p.Host = HostRock(tx, ty);
            Surfaces(ref p, tx, ty, surface);
        }
        NaturalTile t = Natural3D.At(tx, ty);
        int home = depth / 2;
        if (ty >= surface)
            p.Host = HostRock(tx, ty);
        if (t.HasTile && IsOre(t.TileType))
        {
            p.Ore = t.TileType;
            OreShape(ref p, tx, ty, home, depth);
            p.Active = true;
        }
        // Wide caves also take the band under the surface, which they only widen.
        bool shallow = ty < surface + 12;
        if (!organic || ty < surface + (wide ? 2 : 12) || ty >= underworld - 10)
            return;

        bool solidTile = IsSolidTile(t);
        bool open = !t.HasTile || (!Main.tileSolid[t.TileType] && !Main.tileSolidTop[t.TileType]
            && t.TileType is not (TileID.ClosedDoor or TileID.OpenDoor or TileID.Trees));
        bool rock = solidTile && (p.Ore != 0 || IsNaturalRock(t.TileType));
        if (!open && !rock)
            return;
        if (!shallow)
            Pillar(ref p, tx, home);
        if (rock && p.PillarLo != NoLo)
            p.Rock = p.Ore != 0 ? p.Host : t.TileType;
        if (NearBuiltOrLiquid(tx, ty) || World3D.IsRoomWallTile(tx, ty))
        {
            p.Active |= p.PillarLo != NoLo;
            return;
        }
        if (wide)
        {
            if (!shallow)
                HallPillars(ref p, tx, ty, home);
            if (rock && p.Halls != 0 && p.Ore == 0)
                p.Rock = t.TileType;
            Surfaces(ref p, tx, ty, surface);
        }

        Biome biome = BiomeOf(t, p.Host);
        if (open)
        {
            p.Envelope = true;
            // No narrower than what World3D leaves open just under the surface.
            int least = shallow ? World3D.UndergroundHalfSpan + Math.Max(0, (surface + 20 - ty) / 3) + 3 : 0;
            float size = wide ? Hall(tx, ty) : 0f;
            p.Front = (byte)Math.Max(least, Open(biome, tx, ty, 0, home, size));
            p.Back = (byte)Math.Max(least, Open(biome, tx, ty, 1, home, size));
            p.Pillar = biome is Biome.Stone or Biome.Ice;
        }
        NearChest(ref p, tx, ty, depth, solidTile);
        if (!shallow && p.ChestZ == 0 && !HoldsSomething(tx, ty) && !IsSand(tx, ty) && !IsSand(tx, ty - 1))
        {
            Pocket(ref p, biome, tx, ty, home, depth);
            if (rock)
                Alcoves(ref p, tx, ty, home, depth);
        }
        p.Active |= p.Envelope || p.Carves || p.ChestZ != 0 || p.PillarLo != NoLo || p.Halls != 0;
    }

    // Open layers on one side of HomeZ. A hall (size 1) opens far past what a
    // tunnel (size 0) does, its walls rounded towards the 2D rock around it.
    private static int Open(Biome biome, int tx, int ty, int side, int home, float size)
    {
        int wall = Distance(tx, ty, true);
        float round = wall switch { 1 => 0.4f, 2 => 0.6f, 3 => 0.78f, 4 => 0.9f, _ => 1f };
        float extent = Extent(biome, tx, ty, side);
        int narrow = Math.Clamp((int)(extent * round), 5, Math.Min(30, home - 4));
        if (size <= 0f)
            return narrow;
        int max = home - 3; // the outer layers stay rock
        float wide = (Width == CaveWidth.Larga ? 31f : 43f) + (extent - 16f) * 0.5f
            + (Noise(tx * 0.045f, ty * 0.07f, 91 + side) - 0.5f) * 20f
            + (Noise(tx * 0.13f, ty * 0.15f, 93 + side) - 0.5f) * 7f
            // Ribs: tall buttresses standing out of the walls of a hall.
            - MathF.Max(0f, Noise(tx * 0.17f, ty * 0.04f, 95 + side) - 0.6f) * 34f;
        // Eased into the last layers, so no wall lies flat against the glass.
        if (wide > max - 6)
            wide = max - 6 + 6f * MathF.Tanh((wide - (max - 6)) / 8f);
        float d = Math.Min(RockDistance(tx, ty), 7) / 7f;
        wide *= MathF.Sqrt(d * (2f - d));
        return Math.Clamp(narrow + (int)(size * MathF.Max(0f, wide - narrow)), 5, max);
    }

    // 0 in a tunnel or a small cave, 1 in a big cavern: the open share of the
    // tiles around, smooth because it is blended from points 4 tiles apart.
    private static float Hall(int tx, int ty)
    {
        int lx = tx >> 2, ly = ty >> 2;
        float u = (tx & 3) / 4f, v = (ty & 3) / 4f;
        float top = MathHelper.Lerp(OpenShare(lx, ly), OpenShare(lx + 1, ly), u);
        float bottom = MathHelper.Lerp(OpenShare(lx, ly + 1), OpenShare(lx + 1, ly + 1), u);
        float t = Math.Clamp((MathHelper.Lerp(top, bottom, v) - 0.28f) / 0.3f, 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    [ThreadStatic] private static (long Key, float Share)[] _shares;

    private static float OpenShare(int lx, int ly)
    {
        _shares ??= new (long, float)[64 * 64];
        ref var slot = ref _shares[(lx & 63) * 64 + (ly & 63)];
        long key = (long)Natural3D.Version << 32 | (long)lx << 16 | (uint)ly;
        if (slot.Key != key)
        {
            int open = 0, all = 0;
            for (int y = Math.Max(0, ly * 4 - 8); y <= Math.Min(Main.maxTilesY - 1, ly * 4 + 8); y++)
                for (int x = Math.Max(0, lx * 4 - 8); x <= Math.Min(Main.maxTilesX - 1, lx * 4 + 8); x++, all++)
                    if (!IsSolidTile(Natural3D.At(x, y)))
                        open++;
            slot = (key, all == 0 ? 0f : (float)open / all);
        }
        return slot.Share;
    }

    // Like Distance to rock, but up to 7 and ignoring lone blocks.
    private static int RockDistance(int tx, int ty)
    {
        for (int d = 1; d < 7; d++)
            for (int i = 0; i < 4; i++)
            {
                int dx = i == 0 ? 1 : i == 1 ? -1 : 0, dy = i == 2 ? 1 : i == 3 ? -1 : 0;
                if (SolidAt(tx + dx * d, ty + dy * d) && SolidAt(tx + dx * (d + 1), ty + dy * (d + 1)))
                    return d;
            }
        return 7;
    }

    private static bool SolidAt(int x, int y)
        => x >= 0 && x < Main.maxTilesX && y >= 0 && y < Main.maxTilesY && IsSolidTile(Natural3D.At(x, y));

    // Columns standing in the halls, bent and uneven, on two rings each side of
    // the middle. They change slowly with x and y, so none stops in mid-air.
    private static void HallPillars(ref Profile p, int tx, int ty, int home)
    {
        const int Cell = 13;
        for (int ring = 0; ring < 4; ring++)
        {
            int shift = ring * 4, cx = (tx + shift) / Cell;
            if (Hash(cx, ring, 101) > 0.6f)
                continue;
            float px = cx * Cell - shift + 4f + Hash(cx, ring, 102) * 5f
                + (Noise(ty * 0.07f, cx * 3.7f, 105 + ring) - 0.5f) * 3f;
            float radius = (1.3f + Hash(cx, ring, 104) * 1.2f) * (0.8f + Noise(ty * 0.19f, cx * 7.3f, 107 + ring) * 0.5f);
            float dx = tx + 0.5f - px;
            if (MathF.Abs(dx) >= radius)
                continue;
            float half = MathF.Sqrt(radius * radius - dx * dx);
            float center = home + (ring < 2 ? -1 : 1) * ((ring & 1) == 0 ? 21 : 33)
                + (Hash(cx, ring, 103) - 0.5f) * 7f + (Noise(ty * 0.06f, cx * 5.1f, 109 + ring) - 0.5f) * 4f;
            int lo = Math.Clamp((int)MathF.Round(center - half), 3, 250);
            int hi = Math.Clamp((int)MathF.Round(center + half), 3, 250);
            p.Halls = p.Halls << 16 | (uint)(lo | hi << 8);
            p.Detail = true;
        }
    }

    // Where rubble can bank up against this cell, and whether its own layer bends.
    private static void Surfaces(ref Profile p, int tx, int ty, int surface)
    {
        // Down to here World3D arches the cave mouths open: nothing hangs from
        // those ceilings.
        bool arches = ty <= surface + 21;
        NaturalTile t = Natural3D.At(tx, ty);
        if (IsSolidTile(t))
        {
            if (IsStrata(t.TileType))
            {
                int y0 = Math.Max(0, ty - 7), y1 = Math.Min(Main.maxTilesY - 1, ty + 7);
                for (int sy = y0; sy <= y1; sy++)
                {
                    if (sy == ty) continue;
                    NaturalTile n = Natural3D.At(tx, sy);
                    if (IsSolidTile(n) && IsStrata(n.TileType) && n.TileType != t.TileType)
                    {
                        p.Strata = t.TileType;
                        p.Detail = true;
                        break;
                    }
                }
            }
            if (IsNaturalRock(t.TileType) && !IsOre(t.TileType))
            {
                p.Floor = (byte)(SolidAt(tx, ty - 1) ? 0 : 1);
                p.Ceil = (byte)(arches || SolidAt(tx, ty + 1) ? 0 : 1);
                p.Left = (byte)(SolidAt(tx + 1, ty) ? 0 : 1);
                p.Right = (byte)(SolidAt(tx - 1, ty) ? 0 : 1);
                p.Detail |= (p.Floor | p.Ceil | p.Left | p.Right) != 0;
            }
            return;
        }
        if (t.HasTile && (Main.tileSolid[t.TileType] || Main.tileSolidTop[t.TileType]
                || t.TileType is TileID.ClosedDoor or TileID.OpenDoor or TileID.Trees)
            || HoldsSomething(tx, ty) || IsSand(tx, ty) || IsSand(tx, ty - 1))
            return;
        int down = Reach(tx, ty, 0, 1), up = Reach(tx, ty, 0, -1), left = Reach(tx, ty, -1, 0), right = Reach(tx, ty, 1, 0);
        // Above the underground only under a roof: outdoors the hills keep their shape.
        if (ty < surface + 2 && up > 8)
            return;
        // Only where there is room to spare: a tunnel is never clogged.
        if (down + up - 1 >= 7)
        {
            p.Floor = (byte)(down <= 3 ? down : 0);
            p.Ceil = (byte)(up <= 3 && !arches ? up : 0);
        }
        if (left + right - 1 >= 7)
        {
            p.Left = (byte)(left <= 3 ? left : 0);
            p.Right = (byte)(right <= 3 ? right : 0);
        }
        if ((p.Floor | p.Ceil | p.Left | p.Right) == 0)
            return;
        // Asked last: it is the dearest question, and few cells get this far.
        if (BuiltOrLiquidWithin(tx, ty, 5))
            p.Floor = p.Ceil = p.Left = p.Right = 0;
        else
            p.Detail = true;
    }

    // Tiles to the first solid one that way, up to 8; 9 if none, or if it is not
    // plain rock: rubble never rests on anything built, or on ore.
    private static int Reach(int tx, int ty, int dx, int dy)
    {
        for (int d = 1; d <= 8; d++)
        {
            int x = tx + dx * d, y = ty + dy * d;
            if (x < 0 || x >= Main.maxTilesX || y < 0 || y >= Main.maxTilesY)
                break;
            NaturalTile n = Natural3D.At(x, y);
            if (IsSolidTile(n))
                return IsNaturalRock(n.TileType) && !IsOre(n.TileType) ? d : 9;
        }
        return 9;
    }

    private static bool IsStrata(ushort type) => type is TileID.Dirt or TileID.Stone or TileID.ClayBlock or TileID.Mud
        or TileID.SnowBlock or TileID.IceBlock or TileID.Sandstone or TileID.HardenedSand or TileID.Ebonstone
        or TileID.Crimstone or TileID.Pearlstone or TileID.Granite or TileID.Marble;

    // A natural cave wall here or beside: the inside of a cave, not open country.
    private static bool BesideCaveWall(int tx, int ty)
    {
        for (int i = 0; i < 5; i++)
        {
            int x = tx + (i == 1 ? 1 : i == 2 ? -1 : 0), y = ty + (i == 3 ? 1 : i == 4 ? -1 : 0);
            if (x < 0 || x >= Main.maxTilesX || y < 0 || y >= Main.maxTilesY)
                continue;
            ushort wall = Natural3D.At(x, y).WallType;
            if (wall != WallID.None && !Main.wallHouse[wall] && !World3D.IsConstructedRoomWall(wall))
                return true;
        }
        return false;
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
    private static bool NearBuiltOrLiquid(int tx, int ty) => BuiltOrLiquidWithin(tx, ty, 2);

    private static bool BuiltOrLiquidWithin(int tx, int ty, int reach)
    {
        for (int y = Math.Max(0, ty - reach); y <= Math.Min(Main.maxTilesY - 1, ty + reach); y++)
            for (int x = Math.Max(0, tx - reach); x <= Math.Min(Main.maxTilesX - 1, tx + reach); x++)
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
