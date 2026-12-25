using System;
using System.Collections.Generic;
using Terraria;
using Terraria.GameContent.Generation;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.WorldBuilding;

namespace Terrarium3D;

public enum CaveHeight { Normal, Double, Triple }

// Taller caves in new worlds: one generation pass that raises cave ceilings in the
// real tiles. Floors stay where they are, so routes and slopes do not change.
public static class CaveHeight3D
{
    public const string PassName = "Terrarium3D: Cave Height";

    // The first of these vanilla passes that exists: ores, webs, chests, liquids and
    // structures are placed on the finished caves.
    private static readonly string[] Before = { "Shinies", "Webs", "Underworld", "Corruption" };

    private const int SurfaceCover = 14;   // rows under the ground that are never opened
    private const int SurfaceRamp = 16;    // rows below that where the raise grows to full
    private const int HellCover = 230;     // rows above the world's bottom left alone
    private const int HellRamp = 25;       // rows above that where the raise fades out
    private const int MinCave = 24;        // smaller pockets stay as they are
    private const int Pocket = 12;         // open specks and crawlspaces a raised cave may take in
    private const int FullHeight = 12;     // caves up to this height are raised in full
    private const int HugeHeight = 30;     // caves this tall are left alone
    private const int Reach = 4;           // columns each side that set a column's raise
    private const int SpanReach = 12;      // columns each side counted for a pocket's width cap
    private const int Wall = 2;            // rock left between a raised cave and another one
    private const int Slot = 1;            // columns each side of the narrowest raised slot
    private const int Chimney = 2;         // columns each side needed for tall (>6) ceiling raises
    private const int Vault = 3;           // columns each side the new ceiling is averaged over

    // Normal adds nothing: the seed gives the vanilla world.
    public static void AddPasses(List<GenPass> tasks, ref double totalWeight, CaveHeight height, int seed)
    {
        if (height == CaveHeight.Normal) return;
        int at = -1;
        for (int i = 0; i < Before.Length && at < 0; i++)
            at = tasks.FindIndex(p => p.Name == Before[i]);
        if (at < 0) return;
        const double weight = 20;
        tasks.Insert(at, new PassLegacy(PassName, (progress, _) =>
        {
            progress.Message = Terraria.Localization.Language.GetTextValue("Mods.Terrarium3D.WorldGen.CaveHeight");
            int ocean = GenVars.beachBordersWidth > 0 ? GenVars.beachBordersWidth + 100 : 0;
            Raise(height, seed, ocean);
        }, weight));
        totalWeight += weight;
    }

    // `ocean` columns at each side of the world are only raised below the rock layer.
    public static void Raise(CaveHeight height, int seed, int ocean)
    {
        if (height == CaveHeight.Normal) return;
        new Carver(height == CaveHeight.Triple ? 3 : 2, seed, ocean).Run();
    }

    private struct Run
    {
        public int X, Top, Bottom, Cave;
        public float Raise;
        public int Height => Bottom - Top + 1;
    }

    private sealed class Carver
    {
        private static readonly (int dx, int dy)[] Dir4 = { (-1, 0), (1, 0), (0, -1), (0, 1) };

        private readonly int factor, seed, ocean, width, height;
        private readonly int keep;          // rock left under the floor of whatever is above
        private readonly int[] ceiling;     // highest row each column may open
        private readonly int[] label;       // cave number per open cell, 0 = rock or out of bounds
        private readonly bool[] open;       // as generated, before any carving
        private readonly List<int> sizes = new() { 0 }, widths = new() { 0 };
        private readonly List<Run> runs = new();
        private readonly int[] first;       // runs of column x are first[x] .. first[x + 1] - 1
        private int[] prev, next;           // neighbouring run in x - 1 / x + 1, or -1
        private readonly List<(int X, int Y)> carved = new();

        public Carver(int factor, int seed, int ocean)
        {
            this.factor = factor;
            this.seed = seed;
            this.ocean = ocean;
            keep = factor == 2 ? 2 : 1;
            width = Main.maxTilesX;
            height = Main.maxTilesY;
            ceiling = new int[width];
            label = new int[width * height];
            open = new bool[width * height];
            first = new int[width + 1];
        }

        private int Index(int x, int y) => x * height + y;

        private static bool Solid(int x, int y)
        {
            Tile t = Main.tile[x, y];
            return t.HasTile && Main.tileSolid[t.TileType] && !Main.tileSolidTop[t.TileType];
        }

        public void Run()
        {
            if (width < 12 || height <= HellCover + SurfaceCover + 4) return;
            for (int x = 0; x < width; x++)
                for (int y = 0; y < height; y++)
                    open[Index(x, y)] = !Solid(x, y);
            Ceilings();
            Caves();
            Columns();
            Link();
            Plan();
            Carve();
            Tidy();
        }

        // The ground is the first row with mostly rock under it, so islands in the sky
        // are not taken for it. Its lowest point nearby counts, for cliffs and pits.
        private void Ceilings()
        {
            const int Probe = 40, Mostly = 26, Near = 10;
            int probe = Math.Min(Probe, height - 1);
            int mostly = Math.Min(Mostly, probe);
            var ground = new int[width];
            for (int x = 0; x < width; x++)
            {
                int solid = 0;
                for (int y = 0; y < probe; y++)
                    if (!open[Index(x, y)]) solid++;
                int top = 0;
                while (top + probe < height - 1 && (open[Index(x, top)] || solid < mostly))
                {
                    if (!open[Index(x, top)]) solid--;
                    if (!open[Index(x, top + probe)]) solid++;
                    top++;
                }
                ground[x] = top;
            }
            for (int x = 0; x < width; x++)
            {
                int low = 0;
                for (int i = Math.Max(0, x - Near); i <= Math.Min(width - 1, x + Near); i++)
                    low = Math.Max(low, ground[i]);
                ceiling[x] = low + SurfaceCover;
                if (x < ocean || x >= width - ocean)
                    ceiling[x] = Math.Max(ceiling[x], (int)Main.rockLayer);
            }
        }

        private bool Inside(int x, int y) => x >= 5 && x < width - 5 && y >= ceiling[x] && y < height - HellCover;

        private void Caves()
        {
            var stack = new Stack<int>();
            for (int x = 0; x < width; x++)
                for (int y = 0; y < height; y++)
                {
                    int start = Index(x, y);
                    if (label[start] != 0 || !open[start] || !Inside(x, y)) continue;
                    int cave = sizes.Count, size = 0, left = x, right = x;
                    label[start] = cave;
                    stack.Push(start);
                    while (stack.Count > 0)
                    {
                        int i = stack.Pop(), cx = i / height, cy = i % height;
                        size++;
                        left = Math.Min(left, cx);
                        right = Math.Max(right, cx);
                        Visit(cx - 1, cy);
                        Visit(cx + 1, cy);
                        Visit(cx, cy - 1);
                        Visit(cx, cy + 1);
                    }
                    sizes.Add(size);
                    widths.Add(right - left + 1);

                    void Visit(int vx, int vy)
                    {
                        if (!Inside(vx, vy)) return;
                        int v = Index(vx, vy);
                        if (label[v] != 0 || !open[v]) return;
                        label[v] = cave;
                        stack.Push(v);
                    }
                }
        }

        // Every vertical stretch of a cave that stands on rock and has rock above.
        private void Columns()
        {
            for (int x = 0; x < width; x++)
            {
                first[x] = runs.Count;
                for (int y = 1; y < height - 1; y++)
                {
                    int cave = label[Index(x, y)];
                    if (cave == 0 || sizes[cave] < MinCave || widths[cave] < 5) continue;
                    int top = y;
                    while (y + 1 < height && label[Index(x, y + 1)] == cave) y++;
                    if (!open[Index(x, top - 1)] && !open[Index(x, y + 1)])
                        runs.Add(new Run { X = x, Top = top, Bottom = y, Cave = cave });
                }
            }
            first[width] = runs.Count;
        }

        // Precompute the run in the previous/next column that continues each run, or -1.
        private void Link()
        {
            prev = new int[runs.Count];
            next = new int[runs.Count];
            for (int i = 0; i < runs.Count; i++)
            {
                prev[i] = Neighbour(i, -1);
                next[i] = Neighbour(i, 1);
            }
        }

        private int Neighbour(int run, int step)
        {
            Run r = runs[run];
            int x = r.X + step, best = -1, most = -1;
            if (x < 0 || x >= width) return -1;
            for (int i = first[x]; i < first[x + 1]; i++)
            {
                Run o = runs[i];
                int overlap = Math.Min(o.Bottom, r.Bottom) - Math.Max(o.Top, r.Top) + 1;
                if (o.Cave == r.Cave && overlap >= 0 && overlap > most) (best, most) = (i, overlap);
            }
            return best;
        }

        // How many rows each run should gain: from the usual height around it (not its
        // own, which would copy every notch upwards), ragged, and domed at the ends.
        private void Plan()
        {
            var wanted = new float[runs.Count];
            var near = new List<int>(2 * Reach + 1);
            for (int i = 0; i < runs.Count; i++)
            {
                near.Clear();
                near.Add(runs[i].Height);
                int left = 0, right = 0, span = 1;
                for (int at = i; left < SpanReach && (at = prev[at]) >= 0; left++)
                {
                    span++;
                    if (left < Reach) near.Add(runs[at].Height);
                }
                for (int at = i; right < SpanReach && (at = next[at]) >= 0; right++)
                {
                    span++;
                    if (right < Reach) near.Add(runs[at].Height);
                }
                near.Sort();
                float usual = Math.Max(3, near[near.Count * 3 / 5]);
                float part = usual <= FullHeight ? usual
                    : FullHeight * Math.Max(0f, (HugeHeight - usual) / (HugeHeight - FullHeight));
                Run r = runs[i];
                float ragged = 1.6f + 0.35f * Noise(r.X, r.Top, 13, 0) + 0.15f * Noise(r.X, r.Top, 5, 1);
                float end = Math.Min(1f, (Math.Min(left, right) + 2) / 4f);
                float maxBySpan = span * (factor == 2 ? 0.9f : 1.25f);
                wanted[i] = Math.Min((factor - 1) * part * ragged * end, maxBySpan);
            }
            int hellFloor = height - HellCover;
            for (int i = 0; i < runs.Count; i++)
            {
                float sum = wanted[i] * 2;
                int count = 2;
                int l = prev[i], r = next[i];
                if (l >= 0) { sum += wanted[l]; count++; }
                if (r >= 0) { sum += wanted[r]; count++; }
                Run run = runs[i];
                float topFade = Math.Clamp((run.Top - ceiling[run.X]) / (float)SurfaceRamp, 0f, 1f);
                float bottomFade = Math.Clamp((hellFloor - run.Bottom) / (float)HellRamp, 0f, 1f);
                run.Raise = sum / count * Math.Min(topFade, bottomFade);
                runs[i] = run;
            }
        }

        // How far each column can really go, then shaped: no slots too narrow to matter,
        // and a vault over the new ceiling instead of a comb of single columns.
        private int[] Allowed()
        {
            var rows = new int[runs.Count];
            for (int i = 0; i < runs.Count; i++)
            {
                Run run = runs[i];
                int want = (int)MathF.Round(run.Raise), n = 0;
                while (n < want && CanOpen(run.X, run.Top - 1 - n, run.Cave)) n++;
                rows[i] = n;
            }
            var openRows = Morph(Morph(rows, Slot, erode: true), Slot, erode: false);
            var wideRows = Morph(Morph(rows, Chimney, erode: true), Chimney, erode: false);
            for (int i = 0; i < openRows.Length; i++)
                openRows[i] = Math.Min(rows[i], Math.Min(openRows[i], wideRows[i] + 6));
            var shaped = new int[runs.Count];
            for (int i = 0; i < runs.Count; i++)
            {
                int sum = runs[i].Top - openRows[i], count = 1;
                for (int n = 0, at = i; n < Vault && (at = prev[at]) >= 0; n++) { sum += runs[at].Top - openRows[at]; count++; }
                for (int n = 0, at = i; n < Vault && (at = next[at]) >= 0; n++) { sum += runs[at].Top - openRows[at]; count++; }
                int up = (int)MathF.Round(runs[i].Top - (float)sum / count + Noise(runs[i].X, runs[i].Top, 3, 2));
                shaped[i] = Math.Clamp(up, 0, openRows[i]);
            }
            return shaped;
        }

        private int[] Morph(int[] from, int reach, bool erode)
        {
            var to = new int[from.Length];
            for (int i = 0; i < from.Length; i++)
            {
                int best = from[i];
                for (int n = 0, at = i; n < reach && (at = prev[at]) >= 0; n++)
                    best = erode ? Math.Min(best, from[at]) : Math.Max(best, from[at]);
                for (int n = 0, at = i; n < reach && (at = next[at]) >= 0; n++)
                    best = erode ? Math.Min(best, from[at]) : Math.Max(best, from[at]);
                to[i] = best;
            }
            return to;
        }

        private void Carve()
        {
            int[] allowed = Allowed();
            for (int i = 0; i < runs.Count; i++)
            {
                Run run = runs[i];
                // Grass that lined the old ceiling lines the new one too.
                ushort lining = Main.tile[run.X, run.Top - 1].TileType;
                ushort wall = Main.tile[run.X, run.Top].WallType;
                for (int y = run.Top - 1; y >= run.Top - allowed[i] && CanOpen(run.X, y, run.Cave); y--)
                {
                    Tile t = Main.tile[run.X, y];
                    t.HasTile = false;
                    if (t.WallType == WallID.None) t.WallType = wall;
                    carved.Add((run.X, y));
                    if (lining == TileID.JungleGrass || lining == TileID.MushroomGrass)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            Tile above = Main.tile[run.X + dx, y - 1];
                            if (above.HasTile && above.TileType == TileID.Mud) above.TileType = lining;
                        }
                }
            }
        }

        // Terrain that may be taken away: nothing built, framed or holding something up.
        private static bool Natural(Tile t)
            => t.HasTile && Main.tileSolid[t.TileType] && !Main.tileSolidTop[t.TileType]
                && !Main.tileFrameImportant[t.TileType] && !Main.tileDungeon[t.TileType]
                && t.TileType != TileID.LihzahrdBrick && t.TileType != TileID.Cloud
                && t.TileType != TileID.RainCloud && t.TileType != TileID.SnowCloud;

        private bool CanOpen(int x, int y, int cave)
        {
            if (!Inside(x, y) || !Natural(Main.tile[x, y])) return false;
            Tile over = Main.tile[x, y - 1];
            // Sand, silt and slush would fall in.
            if (over.HasTile && (TileID.Sets.Falling[over.TileType] || Main.tileFrameImportant[over.TileType]))
                return false;
            if (Framed(x - 1, y) || Framed(x + 1, y)) return false;
            // The floor of whatever is above stays.
            for (int dy = 1; dy <= keep; dy++)
                if (open[Index(x, y - dy)] && !Spare(x, y - dy)) return false;
            // So does the wall to another cave.
            for (int dx = -Wall; dx <= Wall; dx++)
                for (int dy = -Wall; dy <= Wall; dy++)
                {
                    int idx = Index(x + dx, y + dy);
                    if (open[idx] && label[idx] != cave && !Spare(x + dx, y + dy)) return false;
                }
            return true;

            static bool Framed(int fx, int fy)
                => Main.tile[fx, fy].HasTile && Main.tileFrameImportant[Main.tile[fx, fy].TileType];
        }

        // A speck, or a slit too low to walk in: nothing is lost by opening into it.
        private bool Spare(int x, int y)
        {
            int cave = label[Index(x, y)];
            if (cave != 0 && sizes[cave] < Pocket) return true;
            int tall = 1;
            for (int j = y - 1; tall < 3 && open[Index(x, j)]; j--) tall++;
            for (int j = y + 1; tall < 3 && open[Index(x, j)]; j++) tall++;
            return tall < 3;
        }

        // Raising columns one by one leaves slivers and loose lumps between them.
        private void Tidy()
        {
            const int Lump = 12;
            for (int pass = 0; pass < 3; pass++)
            {
                int count = carved.Count;
                for (int i = 0; i < count; i++)
                {
                    var (cx, cy) = carved[i];
                    ushort wall = Main.tile[cx, cy].WallType;
                    foreach (var (dx, dy) in Dir4)
                    {
                        int x = cx + dx, y = cy + dy;
                        // A tooth one wide: air on both sides, and not the floor of anything.
                        if (!Inside(x, y) || !Natural(Main.tile[x, y]) || Solid(x - 1, y) || Solid(x + 1, y)
                            || (!Solid(x, y - 1) && open[Index(x, y - 1)]) || Loose(x, y - 1))
                            continue;
                        Open(x, y, wall);
                    }
                }
            }
            var lump = new List<int>(Lump + 1);
            var seen = new HashSet<int>();
            var mine = new HashSet<int>();
            int made = carved.Count;
            for (int i = 0; i < made; i++)
            {
                var (cx, cy) = carved[i];
                ushort wall = Main.tile[cx, cy].WallType;
                for (int d = 0; d < 3; d++) // left, right, above
                {
                    int sx = cx + Dir4[d].dx, sy = cy + Dir4[d].dy;
                    int start = Index(sx, sy);
                    if (!Solid(sx, sy) || seen.Contains(start)) continue;
                    lump.Clear();
                    mine.Clear();
                    lump.Add(start);
                    mine.Add(start);
                    bool loose = true;
                    for (int n = 0; loose && n < lump.Count; n++)
                    {
                        int cur = lump[n], x = cur / height, y = cur % height;
                        if (!Inside(x, y) || !Natural(Main.tile[x, y])) loose = false;
                        foreach (var (dx, dy) in Dir4)
                        {
                            if (!loose) break;
                            int nx = x + dx, ny = y + dy, idx = Index(nx, ny);
                            if (!Solid(nx, ny) || !mine.Add(idx)) continue;
                            lump.Add(idx);
                            if (lump.Count > Lump || seen.Contains(idx)) loose = false;
                        }
                    }
                    seen.UnionWith(mine);
                    if (!loose) continue;
                    foreach (int idx in lump)
                        Open(idx / height, idx % height, wall);
                }
            }

            static bool Loose(int x, int y)
                => Main.tile[x, y].HasTile && (TileID.Sets.Falling[Main.tile[x, y].TileType]
                    || Main.tileFrameImportant[Main.tile[x, y].TileType]);

            void Open(int x, int y, ushort wall)
            {
                Tile t = Main.tile[x, y];
                t.HasTile = false;
                if (t.WallType == WallID.None) t.WallType = wall;
                carved.Add((x, y));
            }
        }

        // Smooth value noise in -1..1, the same for the same seed.
        private float Noise(int x, int y, int cell, int salt)
        {
            int gx = x / cell, gy = y / cell;
            float fx = (x % cell) / (float)cell, fy = (y % cell) / (float)cell;
            fx *= fx * (3 - 2 * fx);
            fy *= fy * (3 - 2 * fy);
            float a = Value(gx, gy), b = Value(gx + 1, gy), c = Value(gx, gy + 1), d = Value(gx + 1, gy + 1);
            return a + (b - a) * fx + (c - a + (a - b - c + d) * fx) * fy;

            float Value(int i, int j)
            {
                uint h = (uint)(i * 374761393 + j * 668265263 + seed * 1274126177 + salt * 92821);
                h = (h ^ (h >> 13)) * 1274126177u;
                return ((h ^ (h >> 16)) & 0xFFFF) / 32767.5f - 1f;
            }
        }
    }
}

public sealed class CaveHeight3DSystem : ModSystem
{
    public override void ModifyWorldGenTasks(List<GenPass> tasks, ref double totalWeight)
        => CaveHeight3D.AddPasses(tasks, ref totalWeight,
            TerrariumConfig.Instance?.CaveHeight ?? CaveHeight.Double,
            Main.ActiveWorldFileData?.Seed ?? 0);
}
