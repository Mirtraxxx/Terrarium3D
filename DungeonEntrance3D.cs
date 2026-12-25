using System;
using System.Collections.Generic;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader.IO;

namespace Terrarium3D;

// Snapshot the entrance before any HomeZ edits. Signed voxel codes are
// type + 1 for solids, -(type + 1) for platforms and zero for air.
internal sealed class DungeonEntrance3D
{
    private const string Key = "dungeonEntrance4";
    private const int Radius = 96, Width = Radius * 2 + 1;
    private static DungeonEntrance3D current;
    private static bool scanned;
    private readonly int center, floor, surface, top, brick, left, right, gate, facing, keepDeck, porchDeck;
    private readonly int[] cells, profile;
    private readonly int[] decks; // per column: the row of its roof between the merlons
    private readonly int highest;
    private const int Apron = 5;
    private const int Connected = 1 << 20;
    private const int Stride = 7; // roof, ceiling, ground, topsoil, subsoil, step, pillar

    private DungeonEntrance3D(int[] header, int[] cells, int[] profile)
    {
        center = header[0];
        floor = header[1];
        surface = header[2];
        top = Math.Max(0, floor - Radius);
        brick = header[3];
        left = header[4];
        right = header[5];
        gate = header[6];
        facing = header[7];
        keepDeck = header[8];
        porchDeck = header[9];
        this.cells = cells;
        this.profile = profile;
        // Merlons and turrets stand a few rows over the roof they are on. What stands higher has a roof of its own.
        decks = new int[Width];
        highest = keepDeck;
        int Roof(int i) => profile[Math.Clamp(i, left - center + Radius, right - center + Radius) * Stride];
        for (int i = left - center + Radius; i <= right - center + Radius; i++)
        {
            int Around(int reach)
            {
                int before = 0, after = 0;
                for (int d = 0; d <= reach; d++)
                    (before, after) = (Math.Max(before, Roof(i - d)), Math.Max(after, Roof(i + d)));
                return Math.Min(before, after);
            }
            int roof = Around(8);
            if (roof - Roof(i) > 6)
                roof = Around(3);
            bool keep = (i - Radius + center - gate) * facing <= 0;
            decks[i] = Math.Min(roof, keep ? keepDeck : porchDeck);
            highest = Math.Min(highest, decks[i]);
        }
    }

    internal static void Reset()
    {
        scanned = false;
        current = null;
    }

    internal static void Save(TagCompound tag)
    {
        if (current is not { } d) return;
        tag[Key] = new TagCompound {
            ["bounds"] = new[] { d.center, d.floor, d.surface, d.brick, d.left, d.right,
                d.gate, d.facing, d.keepDeck, d.porchDeck },
            ["cells"] = d.cells, ["profile"] = d.profile
        };
    }

    internal static void Load(TagCompound tag)
    {
        Reset();
        if (!tag.ContainsKey(Key)) return;
        var data = tag.GetCompound(Key);
        int[] h = data.GetIntArray("bounds"), map = data.GetIntArray("cells"), p = data.GetIntArray("profile");
        if (h.Length != 10 || h[0] != Main.dungeonX || h[2] != (int)Main.worldSurface ||
            h[1] < 0 || h[1] >= h[2] || p.Length != Width * Stride ||
            map.Length != Width * (h[2] - Math.Max(0, h[1] - Radius))) return;
        current = new(h, map, p);
        scanned = true;
    }

    private static bool Brick(int type) => type is TileID.BlueDungeonBrick or TileID.GreenDungeonBrick or TileID.PinkDungeonBrick;
    private static bool Wall(int w) => w is WallID.BlueDungeonUnsafe or WallID.BlueDungeonSlabUnsafe or WallID.BlueDungeonTileUnsafe
        or WallID.GreenDungeonUnsafe or WallID.GreenDungeonSlabUnsafe or WallID.GreenDungeonTileUnsafe
        or WallID.PinkDungeonUnsafe or WallID.PinkDungeonSlabUnsafe or WallID.PinkDungeonTileUnsafe;

    private static int Source(NaturalTile t) => !t.HasTile || t.IsActuated ? 0 :
        Main.tileSolidTop[t.TileType] ? -1 - t.TileType : Main.tileSolid[t.TileType] ? 1 + t.TileType : 0;

    private static DungeonEntrance3D Detect()
    {
        int cx = Main.dungeonX, f = Main.dungeonY, end = (int)Main.worldSurface;
        if (!WorldGen.InWorld(cx, f, 20) || f >= end) return null;
        while (f < end && !(Natural3D.At(cx, f).HasTile && Brick(Natural3D.At(cx, f).TileType))) f++;
        if (f >= end) return null;

        int start = Math.Max(0, f - Radius);
        int Index(int x, int y) => (y - start) * Width + x - cx + Radius;
        var map = new int[(end - start) * Width];
        var queue = new Queue<(int x, int y)>();
        void Visit(int x, int y)
        {
            if (Math.Abs(x - cx) > Radius || x < 1 || x >= Main.maxTilesX - 1 || y < start || y >= end) return;
            int i = Index(x, y);
            if (map[i] != 0) return;
            NaturalTile t = Natural3D.At(x, y);
            if (!(t.HasTile && Brick(t.TileType)) && !Wall(t.WallType)) return;
            map[i] = Connected + Source(t);
            queue.Enqueue((x, y));
        }
        Visit(cx, f);
        int lo = cx, hi = cx, walls = 0, count = 0, dominant = 0, peak = 0;
        var colors = new Dictionary<int, int>();
        while (queue.TryDequeue(out var cell))
        {
            var (x, y) = cell;
            NaturalTile t = Natural3D.At(x, y);
            if (y <= f)
            {
                lo = Math.Min(lo, x);
                hi = Math.Max(hi, x);
                if (Wall(t.WallType)) walls++;
                if (t.HasTile && Brick(t.TileType))
                {
                    count++;
                    int n = colors[t.TileType] = colors.GetValueOrDefault(t.TileType) + 1;
                    if (n > peak) { peak = n; dominant = t.TileType; }
                }
            }
            Visit(x - 1, y); Visit(x + 1, y); Visit(x, y - 1); Visit(x, y + 1);
        }
        if (count < 12 || walls < 8 || hi - lo < 6) return null;

        bool Masonry(int x, int y) => map[Index(x, y)] == Connected + dominant + 1;
        int Offset(int x) => (x - cx + Radius) * Stride;
        var p = new int[Width * Stride];

        // A staircase continues beyond the roof and below the landing.
        int Step(int x)
        {
            for (int y = f; y < Math.Min(f + 16, end); y++)
                if (Masonry(x, y)) return y;
            return end;
        }
        int roofLeft = lo, roofRight = hi;
        // Steps under the ground are none: the land over them stays.
        bool Buried(int x)
        {
            for (int y = Math.Max(start, f - 24); y < Step(x); y++)
                if (Source(Natural3D.At(x, y)) > 0 && !Brick(Natural3D.At(x, y).TileType)) return true;
            return false;
        }
        while (lo > cx - Radius && Step(lo - 1) < end && !Buried(lo - 1)) lo--;
        while (hi < cx + Radius && Step(hi + 1) < end && !Buried(hi + 1)) hi++;

        // The long uninterrupted run of wall or solid masonry is the keep.
        // Short wall strips separated by clear bays are the actual supports.
        int run = 0, longest = 0, keepLeft = 0, keepRight = 0, bays = 0;
        for (int x = lo; x <= hi; x++)
        {
            int k = Offset(x), roof = f, ceiling = f;
            for (int y = start; y < f - 3; y++)
            {
                if (!Masonry(x, y)) continue;
                roof = Math.Min(roof, y);
                if (ceiling == f || y == ceiling + 1) ceiling = y;
            }
            p[k] = roof;
            p[k + 1] = ceiling;
            p[k + 5] = Step(x);
            int wall = 0, clear = 0;
            for (int y = Math.Min(ceiling + 1, f - 3); y < f; y++)
            {
                NaturalTile t = Natural3D.At(x, y);
                if (Wall(t.WallType)) wall++;
                else if (!Masonry(x, y)) clear++;
            }
            bool covered = roof < f && (clear <= 1 || ceiling >= f - 4);
            run = covered ? run + 1 : 0;
            if (run > longest)
            {
                longest = run;
                keepLeft = x - run + 1;
                keepRight = x;
            }
            if (roof < f && p[k + 5] == f && clear >= 3) bays++;
            if (wall >= 3 && wall > clear) p[k + 6] = 1;
        }
        if (longest < 7 || bays < 2) return null;
        int dir = roofRight - keepRight > keepLeft - roofLeft ? 1 : -1;
        int gate = dir > 0 ? keepRight : keepLeft;
        // Keep a wider base and cap on broad strips. Work in entrance
        // coordinates so mirrored dungeons have mirrored pillar footprints.
        for (int x = gate + dir; x >= lo && x <= hi; x += dir)
        {
            int k = Offset(x);
            if (p[k + 6] != 0 && p[Offset(x - dir) + 6] == 0 &&
                x + 2 * dir >= lo && x + 2 * dir <= hi &&
                p[Offset(x + dir) + 6] != 0 && p[Offset(x + 2 * dir) + 6] != 0)
                p[k + 6] = 2;
        }
        int keepDeck = start, porchDeck = start;
        for (int x = lo; x <= hi; x++)
        {
            int roof = p[Offset(x)];
            if (roof == f) continue;
            if ((x - gate) * dir <= 0) keepDeck = Math.Max(keepDeck, roof);
            else porchDeck = Math.Max(porchDeck, roof);
        }

        (int y, int soil, int sub) Ground(int edge, int step)
        {
            for (int x = edge + step; Math.Abs(x - cx) <= Radius && x > 0 && x < Main.maxTilesX - 1; x += step)
                for (int y = start; y < end; y++)
                {
                    int code = Source(Natural3D.At(x, y));
                    if (code <= 0 || Brick(code - 1) || map[Index(x, y)] != 0) continue;
                    int sub = Source(Natural3D.At(x, y + 1));
                    return (y, code, sub > 0 && !Brick(sub - 1) ? sub : TileID.Dirt + 1);
                }
            return (f, TileID.Grass + 1, TileID.Dirt + 1);
        }
        var a = Ground(lo, -1);
        var b = Ground(hi, 1);
        for (int x = Math.Max(1, Math.Max(cx - Radius, lo - Apron));
            x <= Math.Min(Main.maxTilesX - 2, Math.Min(cx + Radius, hi + Apron)); x++)
        {
            int k = Offset(x);
            float t = (x - lo + 1f) / (hi - lo + 2);
            var soil = t < .5f ? a : b;
            p[k + 2] = (int)Math.Round(a.y + (b.y - a.y) * Math.Clamp(t, 0f, 1f));
            // A high bank against the keep must not rise through open bays.
            if ((x - gate) * dir > 0 && p[k + 5] == f)
                p[k + 2] = Math.Max(f, p[k + 2]);
            p[k + 3] = soil.soil;
            p[k + 4] = soil.sub;
            for (int y = start; y < end; y++)
            {
                int i = Index(x, y);
                if (map[i] == 0) map[i] = Source(Natural3D.At(x, y));
            }
        }
        return new(new[] { cx, f, end, dominant + 1, lo, hi, gate, dir, keepDeck, porchDeck }, map, p);
    }

    internal static (int Roof, int Deck, int Edge, int Lip, ushort Brick) Horizon(int x, int depth)
    {
        if (depth < 60 || current is not { } d || x < d.left || x > d.right) return default;
        int roof = d.profile[(x - d.center + Radius) * Stride];
        if (roof >= d.floor) return default;
        int along = (x - d.gate) * d.facing;
        int end = d.facing > 0 ? x - d.left : d.right - x;
        int deck = d.decks[x - d.center + Radius];
        bool tower = along <= 0 ? end < 7 || along > -7 : deck - roof >= 3;
        return (roof, deck, depth / 2 - (along > 0 ? 9 : tower ? 4 : 5), tower ? 6 : 1, (ushort)(d.brick - 1));
    }

    // Whether the entrance and the land it levels reach this column.
    internal static bool Owns(int x)
        => Math.Abs(x - Main.dungeonX) <= Radius && At(x, 0, World3D.Depth) is var _
            && current is { } d && x >= d.left - Apron - 2 && x <= d.right + Apron + 2;

    internal static bool OverlapsBox(int x0, int y0, int x1, int y1, int depth)
    {
        if (depth < 60 || y0 >= (int)Main.worldSurface
            || x1 <= Main.dungeonX - Radius || x0 > Main.dungeonX + Radius)
            return false;
        if (!scanned)
        {
            current = Detect();
            scanned = true;
        }
        return current is { } d && y1 > d.top && y0 < d.surface
            && x1 > d.center - Radius && x0 <= d.center + Radius;
    }

    internal static Column At(int x, int y, int depth)
    {
        if (depth < 60 || y >= (int)Main.worldSurface || Math.Abs(x - Main.dungeonX) > Radius) return default;
        if (!scanned)
        {
            current = Detect();
            scanned = true;
        }
        if (current is not { } d || y < d.top || y >= d.surface) return default;
        int i = x - d.center + Radius;
        if ((uint)i >= Width) return default;
        int raw = d.cells[(y - d.top) * Width + i];
        bool member = raw > Connected / 2;
        int k = i * Stride;
        // Organic rim hills sample nearby masonry. Own the air over the
        // parapets too, or those samples can leave dirt suspended above them.
        if (!member && (x < d.left - Apron || x > d.right + Apron ||
            y < Math.Min(d.highest - 12, d.profile[k + 2]) ||
            y > Math.Max(d.floor + 16, d.profile[k + 2]))) return default;
        return new Column(d, x, y, k, member ? raw - Connected : raw, member, depth);
    }

    internal readonly struct Column
    {
        private readonly DungeonEntrance3D d;
        private readonly int x, y, k, source, span, keepHalf;
        private readonly bool member;
        internal bool Owned => d != null;

        internal Column(DungeonEntrance3D d, int x, int y, int k, int source, bool member, int depth)
        {
            this.d = d; this.x = x; this.y = y; this.k = k; this.source = source; this.member = member;
            // Leave room for one projecting course and three natural edge columns.
            keepHalf = depth / 2 - 5;
            span = y < d.surface - 6 ? 3 :
                3 + (World3D.RoomDepth / 2 - 3) * (7 - (d.surface - y)) / 6;
        }

        internal ushort Voxel(int dz) => (ushort)Math.Abs(Evaluate(dz));

        internal int Evaluate(int dz)
        {
            int z = Math.Abs(dz), h = d.floor - y, brick = d.brick;
            if (z == 0) return Source(NaturalTile.From(Main.tile[x, y]));
            if (z == 1)
            {
                // A door swings on all three of its layers.
                NaturalTile now = NaturalTile.From(Main.tile[x, y]);
                bool door = now.HasTile && World3D.IsDoor(now.TileType);
                return door ? Source(now) : source > 0 && World3D.IsDoor((ushort)(source - 1)) ? 0 : source;
            }
            if (h <= 0 && member)
            {
                if (z <= span) return source;
                if (h < 0 && z <= span + 2) return brick;
            }
            if (x < d.left || x > d.right)
            {
                if (!member) return source;
                return z <= span + 2 ? brick : TileID.Dirt + 1;
            }

            int[] p = d.profile;
            int along = (x - d.gate) * d.facing;
            bool keep = along <= 0;
            int end = d.facing > 0 ? x - d.left : d.right - x;
            // Project square bastions and narrow piers beyond the curtain wall.
            bool bastion = keep && (end < 7 || along > -7);
            bool pier = keep && (end % 10 < 2 || y - d.decks[k / Stride] is 6 or 7 || h <= 2);
            int edge = keep ? keepHalf + (bastion || pier ? 1 : 0) : keepHalf - 4;
            int ground = p[k + 2], roof = p[k], ceiling = p[k + 1];
            int level = roof < d.floor ? d.floor : p[k + 5];
            if (z > edge)
            {
                int dist = z - edge;
                if (!keep && level == d.floor && ground > level && z <= keepHalf + 1)
                {
                    int step = level + (dist + 1) / 2;
                    if (step <= ground && y < ground + 2) return y >= step ? brick : 0;
                }
                int blend = keepHalf + 2 - edge;
                int grade = level + (int)Math.Round((ground - level) * Math.Min(dist, blend) / (float)blend);
                return y < grade ? 0 : y == grade ? p[k + 3] : p[k + 4];
            }
            if (y >= level) return y <= level + 2 || (member && source == brick && h >= -6) ? brick : p[k + 4];
            if (roof == d.floor || y < roof) return 0;

            // Preserve the vanilla skyline on the parapets. Recess the deck
            // between them so the tall end turrets stand at the corners.
            int deck = d.decks[k / Stride];
            bool corner = keep ? bastion : deck - roof >= 3;
            int lip = corner ? 6 : 1;
            if (y < deck)
                return z >= edge - lip || z <= 2 ||
                    corner && (end < 2 || along >= -1) && z % 6 < 3 && y >= deck - 2 ? brick : 0;
            if (y <= ceiling)
            {
                if (keep && along > -5 && Arch(z, h)) return 0;
                return brick;
            }
            if (keep)
            {
                if (z >= keepHalf - 1 || end < 3 || corner && z >= edge - 5) return brick;
                if (along > -4) return Arch(z, h) ? 0 : brick;
                return source;
            }

            // Trim the edges of broad wall strips between plinth and capital.
            // All gaps retain an uninterrupted front-to-back sightline.
            if (p[k + 6] == 0) return 0;
            // The outer capital meets the roof edge. Split the remaining
            // distance evenly between the inner, middle and outer rows.
            int outer = edge - 2, inner = (outer + 2) / 4;
            int row = Math.Min(Math.Abs(z - inner), Math.Abs(z - (inner + outer) / 2));
            row = Math.Min(row, Math.Abs(z - outer));
            bool trim = h == 1 || y == ceiling + 1;
            if (row > (trim ? 2 : 1)) return 0;
            if (!trim && p[k + 6] == 2) return 0;
            return brick;
        }

        // The wide opening into the keep. The world's own door is only three layers
        // wide: its column closes the rest, so the door hangs in a wall.
        private bool Arch(int z, int h)
        {
            if (z > 5 || h > (z < 4 ? 7 : 6)) return false;
            NaturalTile t = Natural3D.At(x, d.floor - 2);
            return !(t.HasTile && World3D.IsDoor(t.TileType) && !World3D.IsOpenDoorLeaf(t));
        }
    }
}
