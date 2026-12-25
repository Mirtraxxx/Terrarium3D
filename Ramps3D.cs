using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace Terrarium3D;

// Natural ground whose open edges slope down. The mesh and everything that stands
// on the ground read the same corners, so what is drawn is what is walked on.
internal static class Ramps3D
{
    internal static Func<GroundShape> Wanted = () => TerrariumConfig.Instance?.GroundShape ?? GroundShape.Cubes;

    internal static float DropOf(GroundShape shape) => shape switch { GroundShape.Soft => 0.5f, GroundShape.Ramps => 1f, _ => 0f };
    internal static float Drop => DropOf(Wanted());
    internal static bool On => Wanted() != GroundShape.Cubes;

    // What a cell is to the corners round it. Beyond the world is 0: it decides nothing.
    internal const byte Open = 1, Ground = 2, Prop = 4, Rigid = 8, Wet = 16;

    // Corners in the order (0,0) (1,0) (1,1) (0,1) of (x, z), then the centre:
    // how far the top is lowered and the underside raised.
    internal struct Shape
    {
        public float T0, T1, T2, T3, T4, B0, B1, B2, B3, B4;
        public byte Ups, Downs; // one bit a corner

        public readonly bool Flat => (Ups | Downs) == 0;
        // The seam joins corners 0 and 2, or 1 and 3: the odd corner gets its own triangle.
        internal static bool Seam02(byte corners) => (corners & 1) == (corners >> 2 & 1);

        // Height of the top over the cell's floor.
        public readonly float Top(float x, float z)
        {
            if (Ups == 0)
                return 1f;
            if (Ups == 15)
            {
                float u = x - 0.5f, v = z - 0.5f, m = 2f * MathF.Max(MathF.Abs(u), MathF.Abs(v));
                if (m < 1e-5f)
                    return 1f - T4;
                float ex = u / m + 0.5f, ez = v / m + 0.5f;
                float rim = MathF.Abs(u) >= MathF.Abs(v)
                    ? u > 0f ? MathHelper.Lerp(T1, T2, ez) : MathHelper.Lerp(T0, T3, ez)
                    : v > 0f ? MathHelper.Lerp(T3, T2, ex) : MathHelper.Lerp(T0, T1, ex);
                return 1f - MathHelper.Lerp(T4, rim, m);
            }
            if (Seam02(Ups))
                return 1f - (x >= z ? T0 + x * (T1 - T0) + z * (T2 - T1) : T0 + z * (T3 - T0) + x * (T2 - T3));
            return 1f - (x + z <= 1f ? T0 + x * (T1 - T0) + z * (T3 - T0) : T2 + (1f - x) * (T3 - T2) + (1f - z) * (T1 - T2));
        }
    }

    // `cells`: 27 states round the cell, [dy + 1][dx + 1][dz + 1], dy growing downwards.
    internal static Shape Build(ReadOnlySpan<byte> cells, float drop)
    {
        Shape s = default;
        for (int k = 0; k < 4; k++)
        {
            int x = k is 1 or 2 ? 3 : -3, z = k >= 2 ? 1 : -1;
            int Round(ReadOnlySpan<byte> c, int at) => c[at] | c[at + x] | c[at + z] | c[at + x + z];
            int level = Round(cells, 13);
            if ((level & (Rigid | Wet)) != 0 || (level & (Open | Prop)) == 0)
                continue;
            if ((Round(cells, 4) & ~Open) == 0) s.Ups |= (byte)(1 << k);
            if ((Round(cells, 22) & ~Open) == 0) s.Downs |= (byte)(1 << k);
        }
        if (s.Flat)
            return s;
        float Lower(int k, byte own, byte other)
            => (own >> k & 1) == 0 ? 0f : (other >> k & 1) != 0 ? MathF.Min(drop, 0.5f) : drop;
        s.T0 = Lower(0, s.Ups, s.Downs); s.T1 = Lower(1, s.Ups, s.Downs);
        s.T2 = Lower(2, s.Ups, s.Downs); s.T3 = Lower(3, s.Ups, s.Downs);
        s.B0 = Lower(0, s.Downs, s.Ups); s.B1 = Lower(1, s.Downs, s.Ups);
        s.B2 = Lower(2, s.Downs, s.Ups); s.B3 = Lower(3, s.Downs, s.Ups);
        s.T4 = s.B4 = drop * 0.45f;
        return s;
    }

    // ---- what the world is made of ----

    private static bool[] _ground = Array.Empty<bool>();

    // Earth, not buildings: bricks, wood and glass stay square.
    internal static bool IsGround(ushort type)
    {
        if (_ground.Length != Main.tileSolid.Length)
            _ground = LearnGround();
        return _ground[type];
    }

    private static bool[] LearnGround()
    {
        var ground = new bool[Main.tileSolid.Length];
        foreach (ushort type in new[]
        {
            TileID.Dirt, TileID.Stone, TileID.Mud, TileID.ClayBlock, TileID.Ash, TileID.AshGrass, TileID.Silt, TileID.Slush,
            TileID.SnowBlock, TileID.Marble, TileID.Granite, TileID.Hive, TileID.Obsidian, TileID.DesertFossil, TileID.Cloud,
            TileID.RainCloud, TileID.SnowCloud, TileID.MushroomGrass, TileID.JungleGrass, TileID.CorruptJungleGrass,
            TileID.CrimsonJungleGrass, TileID.Sapphire, TileID.Ruby, TileID.Emerald, TileID.Topaz, TileID.Amethyst, TileID.Diamond
        })
            ground[type] = true;
        for (int type = 0; type < ground.Length; type++)
        {
            ground[type] |= GrassTop3D.IsGrass((ushort)type) || TileID.Sets.Ore[type] || TileID.Sets.Conversion.Stone[type]
                || TileID.Sets.Conversion.Moss[type] || TileID.Sets.Conversion.Sand[type] || TileID.Sets.Conversion.Sandstone[type]
                || TileID.Sets.Conversion.HardenedSand[type] || TileID.Sets.Conversion.Ice[type];
            ground[type] &= Main.tileSolid[type] && !Main.tileSolidTop[type];
        }
        return ground;
    }

    internal static byte StateOf(ushort type)
        => type >= Main.tileSolid.Length ? Open : TileID.Sets.Platforms[type] ? Rigid
            : !Main.tileSolid[type] || Main.tileSolidTop[type] ? Open : IsGround(type) ? Ground : Rigid;

    // Water keeps square banks, at every depth of its row.
    internal static bool WetColumn(int tx, int ty)
    {
        if (Main.tile[tx, ty].LiquidAmount > 0 || LiquidFlow3D.ColumnHasLiquid(tx, ty))
            return true;
        if (World3D.IsOceanBand(tx, ty))
            for (int up = 1; up <= 3 && ty >= up; up++)
                if (Main.tile[tx, ty - up].LiquidAmount > 0)
                    return true;
        return false;
    }

    // Depth of the plant, tree or furniture the tile holds, or -1.
    internal static int PropLayer(int tx, int ty)
    {
        Tile t = Main.tile[tx, ty];
        return !t.HasTile || t.TileType == TileID.Cobweb || StateOf(t.TileType) != Open ? -1
            : (int)MathF.Floor(World3D.GetPropZ(tx, ty, t.TileType));
    }

    private static byte StateAt(int tx, int ty, int z)
    {
        if (!World3D.InBounds(tx, ty, z))
            return 0;
        byte state = World3D.TryGetTileType(tx, ty, z, out ushort type) ? StateOf(type) : Open;
        if (state != Open)
            return state == Ground && !World3D.IsPlaced(tx, ty, z) && !World3D.IsActuated(tx, ty, z) ? Ground : Rigid;
        if (World3D.TryGetPlatformType(tx, ty, z, out _))
            return Rigid;
        if (WetColumn(tx, ty) || SkyIsland3D.IsInsideIsland(tx, ty) && SkyIsland3D.TryGetWater(tx, ty, z, out _, out _)
            || Beehive3D.TryQueryLiquid(tx, ty, z, out bool hasHoney, out _, out _) && hasHoney)
            return Wet;
        return PropLayer(tx, ty) == z || World3D.HasPlacedProp(tx, ty, z) ? Prop : Open;
    }

    // ---- standing on it ----

    // A crowd asks for the same few cells over and over.
    private struct Known { public long Key; public ulong Stamp; public Shape Shape; public bool Ground; }
    private static readonly Known[] _known = new Known[2048];

    private static bool TryShape(int tx, int ty, int z, out Shape shape)
    {
        long key = 1L + z + 256L * (ty + 65536L * tx);
        // Water and plants change without an edit, hence the clock.
        ulong stamp = 1UL + (byte)Wanted() + 4UL * (Main.GameUpdateCount / 20 + ((ulong)World3D.Version << 32));
        ref Known known = ref _known[(uint)(tx * 73856093 ^ ty * 19349663 ^ z * 83492791) % 2048];
        if (known.Key != key || known.Stamp != stamp)
        {
            known = new Known { Key = key, Stamp = stamp, Ground = StateAt(tx, ty, z) == Ground };
            if (known.Ground)
            {
                Span<byte> cells = stackalloc byte[27];
                for (int i = 0; i < 27; i++)
                    cells[i] = StateAt(tx + i / 3 % 3 - 1, ty + i / 9 - 1, z + i % 3 - 1);
                known.Shape = Build(cells, Drop);
            }
        }
        shape = known.Shape;
        return known.Ground;
    }

    // Height of the ground over a solid cell's floor, 0..1.
    internal static float TopAt(int tx, int ty, int z, float x, float zz)
        => TryShape(tx, ty, z, out Shape shape) ? shape.Top(x, zz) : 1f;

    // The ground under a point, no farther up or down than asked; NaN without one.
    internal static float FloorUnder(Vector3 feet, float up, float down)
    {
        int x = (int)MathF.Floor(feet.X), z = (int)MathF.Floor(feet.Z);
        for (int y = (int)MathF.Floor(feet.Y + up); y >= (int)MathF.Floor(feet.Y - down - 0.001f); y--)
        {
            if (!World3D.IsSolid(x, -y - 1, z))
                continue;
            float top = y + TopAt(x, -y - 1, z, feet.X - x, feet.Z - z);
            return top <= feet.Y + up + 0.001f && top >= feet.Y - down - 0.001f ? top : float.NaN;
        }
        return float.NaN;
    }

    // After a sideways move: up the slope, and down it for a body that stands.
    internal static void Follow(ref Vector3 feet, float half, float moved, bool standing)
    {
        float reach = moved * 1.5f * Reach + 0.03f, down = standing ? reach : 0f;
        float floor = FloorUnder(feet, reach, down);
        // A soft edge is half a block high: the ground beside the feet lifts them before they are over it.
        for (int x = (int)MathF.Floor(feet.X - half); x <= (int)MathF.Floor(feet.X + half); x++)
        for (int z = (int)MathF.Floor(feet.Z - half); z <= (int)MathF.Floor(feet.Z + half); z++)
            for (int y = (int)MathF.Floor(feet.Y + Reach * 0.5f); y >= (int)MathF.Floor(feet.Y - down); y--)
            {
                if (!World3D.IsSolid(x, -y - 1, z))
                    continue;
                if (!TryShape(x, -y - 1, z, out Shape shape))
                    break;
                var (beside, top) = Beside(shape, feet, x, y, z);
                top -= Rounded(beside);
                if (beside > 0f && top <= feet.Y + reach && top >= feet.Y - down && !(top <= floor))
                    floor = top;
                break;
            }
        if (!float.IsNaN(floor))
            feet.Y = floor;
    }

    // Feet at this distance from an edge stand this much under it, so a ledge is climbed
    // over the body's half width instead of in one jolt. Steeper than any slope.
    private const float Reach = 1.7f;
    private static float Rounded(float beside) => MathF.Min(beside, 0.5f) * Reach;
    private static float Allowed(float beside) => Rounded(beside) + 0.03f;

    // Top of what the last downward Hits landed on.
    internal static float LandTop;

    // The body's box against the world, standing on the point under its middle.
    // axis: the way it just moved from `prev`, or -1 when it only asks for room.
    internal static bool Hits(Vector3 prev, Vector3 feet, float half, float height, int axis,
        out int minIx, out int maxIx, out int minIy, out int maxIy, out int minIz, out int maxIz)
    {
        const float eps = 0.002f;
        minIx = minIy = minIz = int.MaxValue;
        maxIx = maxIy = maxIz = int.MinValue;
        LandTop = float.MinValue;
        int footRow = (int)MathF.Floor(MathF.Max(prev.Y, feet.Y));
        if (axis < 0) footRow = (int)MathF.Floor(feet.Y);
        bool falling = axis == 1 && feet.Y <= prev.Y, hit = false;
        for (int ix = (int)MathF.Floor(feet.X - half); ix <= (int)MathF.Floor(feet.X + half - eps); ix++)
        for (int iy = (int)MathF.Floor(feet.Y); iy <= (int)MathF.Floor(feet.Y + height - eps); iy++)
        for (int iz = (int)MathF.Floor(feet.Z - half); iz <= (int)MathF.Floor(feet.Z + half - eps); iz++)
        {
            if (!World3D.IsSolid(ix, -iy - 1, iz))
                continue;
            float top = iy + 1f;
            if (iy <= footRow + 1 && TryShape(ix, -iy - 1, iz, out Shape shape))
            {
                (float beside, top) = Beside(shape, feet, ix, iy, iz);
                if (feet.Y >= top)
                    continue;
                if (falling)
                {
                    top -= Rounded(beside);
                    if (feet.Y >= top)
                        continue;
                    if (beside > 0f && prev.Y < top - 0.005f)
                        continue;
                }
                else
                {
                    if (top - feet.Y <= Allowed(beside))
                        continue;
                    // Already past the edge (it fell beside it): only going farther in is blocked.
                    if (axis is 0 or 2 && beside > 0f)
                    {
                        var (was, wasTop) = Beside(shape, prev, ix, iy, iz);
                        if (beside >= was - eps && was < half && wasTop - prev.Y > Allowed(was))
                            continue;
                    }
                }
            }
            hit = true;
            LandTop = MathF.Max(LandTop, top);
            minIx = Math.Min(minIx, ix); maxIx = Math.Max(maxIx, ix);
            minIy = Math.Min(minIy, iy); maxIy = Math.Max(maxIy, iy);
            minIz = Math.Min(minIz, iz); maxIz = Math.Max(maxIz, iz);
        }
        return hit;
    }

    // How far the feet are from the cell, and the ground's height at its nearest point.
    private static (float Beside, float Top) Beside(in Shape shape, Vector3 feet, int ix, int iy, int iz)
    {
        float x = Math.Clamp(feet.X - ix, 0f, 1f), z = Math.Clamp(feet.Z - iz, 0f, 1f);
        return (MathF.Abs(feet.X - ix - x) + MathF.Abs(feet.Z - iz - z), iy + shape.Top(x, z));
    }

    // A slope looks like a wall to a probe at knee height: is it one that can be walked up?
    internal static bool Climbs(Vector3 feet, float x, float z)
        => On && !float.IsNaN(FloorUnder(new Vector3(x, feet.Y, z), 1.75f, 0f))
            && !float.IsNaN(FloorUnder(new Vector3((feet.X + x) * 0.5f, feet.Y, (feet.Z + z) * 0.5f), 1f, 0f));

    // True when a body with its feet here stands over this cell's slope, not in it.
    internal static bool StandsOver(Vector3 feet, int tx, int ty, int z)
    {
        if (!On || !TryShape(tx, ty, z, out Shape shape))
            return false;
        var (beside, top) = Beside(shape, feet, tx, -ty - 1, z);
        return top - feet.Y <= Allowed(beside);
    }

    // How far a thing at rest in 2D must move, down or up, to lie on the 3D ground.
    internal static float Settle(float x, float bottom, float z)
    {
        Vector3 at = new(x, bottom, z);
        float floor = FloorUnder(at, 0.05f, 2f); // it may hang over a step and its slope
        if (float.IsNaN(floor))
            floor = FloorUnder(at, 1f, 0f); // in the block: 2D slopes and half blocks lie lower than the cube
        return float.IsNaN(floor) ? 0f : floor - bottom;
    }
}
