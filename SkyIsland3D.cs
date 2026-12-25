using System;
using System.Collections.Generic;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader.IO;

namespace Terrarium3D;

// Round 3D sky islands, ported from the approved Island.cs prototype.
// Each discovered island snapshots its 2D slice once (bounding box, tile
// types, liquid) and builds a revolved heightmap purely from that snapshot,
// so later edits to Main.tile (digging, placing, liquid flow) never reshape
// the z != HomeZ layers. HomeZ itself is never overridden: World3D reads
// live Main.tile there.
public static class SkyIsland3D
{
    private const int Pad = 9;
    private const int HeaderLen = 14;

    private static readonly List<Island> _islands = new();
    internal static IReadOnlyList<Island> HorizonIslands => _islands;
    private static bool _built;
    private static int _keyWorldId, _keyMaxX, _keyMaxY, _keyDepth;

    public sealed class Island
    {
        public int X0, Y0, W, H, Home, Depth;
        public double Cx;
        public bool Lake;
        public int Level = -1;
        public byte Amount;
        public int ShoreL;
        public int WaterType;
        public bool Wet { get; private set; }

        // House bounds (tiles), from the snapshot at build time.
        public int HouseX0 = int.MaxValue, HouseX1 = -1, HouseY0 = int.MaxValue, HouseY1 = -1;

        private const short None = short.MaxValue;
        private short[] top, wat, bot, soil, rT, rB;
        private byte[] amt;
        private ushort grass, dirt, alt, body;
        private bool[,] solid;
        private ushort[,] kind;
        private bool[,] _liq;
        private byte[,] _liquidAmt;
        private readonly HashSet<(int, int)> _mine = new();

        public Island(int a, int b, int c, int d,
            bool[,] solid, ushort[,] kind, bool[,] liq, byte[,] liquidAmt,
            int waterType, int hx0, int hx1, int hy0, int hy1)
        {
            Depth = World3D.Depth;
            Home = World3D.HomeZ;
            X0 = a - Pad;
            W = b - a + 1 + 2 * Pad;
            Y0 = c;
            H = d - c + 1;
            this.solid = solid;
            this.kind = kind;
            _liq = liq;
            _liquidAmt = liquidAmt;
            WaterType = waterType;
            HouseX0 = hx0; HouseX1 = hx1; HouseY0 = hy0; HouseY1 = hy1;
            int n = b - a + 1;
            for (int x = 0; x < n; x++)
                for (int y = 0; y < H; y++)
                    if (solid[x, y] || liq[x, y])
                        _mine.Add((a + x, c + y));
            Wet = false;
            for (int x = 0; x < n; x++)
                for (int y = 0; y < H; y++)
                    Wet |= liq[x, y];

            // Lake: widest open water row.
            int s0 = 0, s1 = 0, best = 0;
            for (int y = 0; y < H; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    int e = x;
                    while (e < n && liq[e, y]) e++;
                    if (e - x > best) { best = e - x; s0 = x; s1 = e - 1; Level = y + c; }
                    if (e > x) x = e;
                }
            }
            Lake = best >= 16;
            if (!Lake) Level = -1;
            else
            {
                while (Level > c && liq[(s0 + s1) / 2, Level - c - 1]) Level--;
                Amount = _liquidAmt[(s0 + s1) / 2, Math.Clamp(Level - c, 0, H - 1)];
                s0 = s1 = (s0 + s1) / 2;
                while (s0 > 0 && liq[s0 - 1, Level - c]) s0--;
                while (s1 < n - 1 && liq[s1 + 1, Level - c]) s1++;
            }
            ShoreL = a + s0;

            // Profile of the slice: first solid row, underside, soil depth.
            var T = new float[n]; var B = new float[n]; var S = new float[n];
            var pud = new int[n];
            var counts = new Dictionary<ushort, int>();
            for (int x = 0; x < n; x++)
            {
                int t = -1, u = -1;
                bool under = a + x >= HouseX0 && a + x <= HouseX1;
                pud[x] = -1;
                for (int y = 0; y < H; y++)
                    if (solid[x, y] || liq[x, y])
                    {
                        if (under && c + y <= HouseY1) continue;
                        if (Lake && y + c >= Level && x >= s0 && x <= s1 && liq[x, y]) continue;
                        if (t < 0) { t = y; if (liq[x, y]) pud[x] = y + c; }
                        u = y;
                    }
                if (t < 0) { T[x] = float.NaN; continue; }
                T[x] = t + c; B[x] = u + c + 1;
                int s = t;
                while (s < H && (liq[x, s] || solid[x, s] && !IsCloud(kind[x, s]))) s++;
                bool any = false;
                for (int y = t; y < s; y++) any |= solid[x, y];
                S[x] = any && !liq[x, t] ? s - t : 0;
                if (under) { T[x] = float.NaN; S[x] = s - t; }
                for (int y = t; y <= u; y++)
                    if (solid[x, y]) counts[kind[x, y]] = counts.GetValueOrDefault(kind[x, y]) + 1;
            }
            for (int x = 0; x < n; x++)
                if (float.IsNaN(T[x]))
                {
                    int l = x - 1, r = x;
                    while (r < n && float.IsNaN(T[r])) r++;
                    if (l < 0 && r >= n) { T[x] = c; B[x] = c + 1; S[x] = 0; continue; }
                    float lv = l >= 0 ? T[l] : T[r], rv = r < n ? T[r] : lv;
                    for (int k = x; k < r; k++)
                    {
                        T[k] = lv + (rv - lv) * (k - l) / (float)(r - l);
                        if (B[k] == 0) B[k] = T[k] + 1;
                    }
                    x = r;
                }
            int Count(ushort k) => counts.GetValueOrDefault(k);
            body = TileID.Cloud;
            alt = Count(TileID.SnowCloud) > Count(TileID.RainCloud) ? TileID.SnowCloud : TileID.RainCloud;
            if (Count(alt) > Count(body)) body = alt;
            dirt = Count(TileID.SnowBlock) > 0 ? TileID.SnowBlock
                : Count(TileID.Sand) > 0 ? TileID.Sand : TileID.Dirt;
            grass = dirt == TileID.Dirt ? TileID.Grass : dirt;

            // Both halves in one normalised radius: shore at 1, outline at 2.
            Cx = Lake ? (s0 + s1 + 1) / 2.0 : n / 2.0;
            double shL = Lake ? Cx - s0 : 0, shR = Lake ? s1 + 1 - Cx : 0;
            double edL = Cx, edR = n - Cx, half = n / 2.0;
            double edZ = Math.Min(Home - 7, half * 0.86);
            double shZ = Lake ? edZ * Math.Clamp((shL + shR) / n, 0.45, 0.74) : 0;
            bool big = half >= 16;
            const int N = 256;
            float[][] Sample(float[] src, int sig)
            {
                var f = src;
                if (sig > 0)
                {
                    f = new float[n];
                    for (int x = 0; x < n; x++)
                    {
                        float w = 0, v = 0;
                        for (int k = -3 * sig; k <= 3 * sig; k++)
                        {
                            int j = x + k;
                            if (j < 0 || j >= n) continue;
                            if (Lake && (j >= s0 && j <= s1) != (x >= s0 && x <= s1)) continue;
                            float g = MathF.Exp(-k * k / (2f * sig * sig));
                            w += g; v += g * src[j];
                        }
                        f[x] = w > 0 ? v / w : src[x];
                    }
                }
                var o = new[] { new float[N + 1], new float[N + 1] };
                for (int side = 0; side < 2; side++)
                    for (int i = 0; i <= N; i++)
                    {
                        double r = 2.0 * i / N;
                        double sh = side == 0 ? shL : shR, ed = side == 0 ? edL : edR;
                        double dist = Lake ? (r <= 1 ? r * sh : sh + (r - 1) * (ed - sh)) : r / 2 * ed;
                        double px = side == 0 ? Cx - dist - 0.5 : Cx + dist - 0.5;
                        int j = Math.Clamp((int)Math.Floor(px), 0, n - 1), k = Math.Min(n - 1, j + 1);
                        float q = (float)Math.Clamp(px - j, 0, 1);
                        if (Lake && (j >= s0 && j <= s1) != (k >= s0 && k <= s1)) q = MathF.Round(q);
                        o[side][i] = f[j] + (f[k] - f[j]) * q;
                    }
                return o;
            }
            int sg = big ? 4 : 1;
            float[][] t0 = Sample(T, 0), t1 = Sample(T, sg), b0 = Sample(B, 0),
                b1 = Sample(B, big ? 6 : 1), g0 = Sample(S, 0), g1 = Sample(S, sg);
            if (Lake)
            {
                float deep = 0;
                for (int x = s0; x <= s1; x++) deep = Math.Max(deep, T[x] - Level);
                for (int side = 0; side < 2; side++)
                    for (int i = 0; i < N / 2; i++)
                    {
                        float r = 2f * i / N;
                        t1[side][i] = Math.Max(t1[side][i], Level + 1 + deep * 0.72f * (1 - r * r));
                    }
            }
            if (big)
                for (int side = 0; side < 2; side++)
                    for (int i = 0; i <= N; i++)
                    {
                        float r = 2f * i / N;
                        float e = Math.Clamp((r - 1.62f) / 0.38f, 0, 1);
                        if (e <= 0) continue;
                        float k = MathF.Sqrt(Math.Max(0, 1 - e * e));
                        int m = (int)(1.62f / 2 * N);
                        float mid = Math.Min(t1[side][m] + (b1[side][m] - t1[side][m]) * 0.45f, t1[side][m] + 7);
                        t1[side][i] = mid + (Math.Min(t1[side][i], t1[side][m] + 1) - mid) * k;
                        b1[side][i] = mid + (Math.Max(b1[side][i], b1[side][m] - 3) - mid) * k;
                    }

            int len = W * Depth;
            top = new short[len]; wat = new short[len]; bot = new short[len];
            soil = new short[len]; rT = new short[len]; rB = new short[len];
            amt = new byte[len];
            Array.Fill(top, None); Array.Fill(wat, None); Array.Fill(rT, None);
            double ox = a - X0 + Cx;
            var ft = new float[len]; var fb = new float[len]; var rad = new float[len];
            Array.Fill(ft, float.NaN);
            float Get(float[][] f, int side, double r)
            {
                double p = Math.Clamp(r / 2 * N, 0, N);
                int i = Math.Min(N - 1, (int)p);
                return f[side][i] + (f[side][i + 1] - f[side][i]) * (float)(p - i);
            }
            for (int x = 0; x < W; x++)
                for (int z = 0; z < Depth; z++)
                {
                    double dx = x + 0.5 - ox, dz = z - Home;
                    double dd = Math.Sqrt(dx * dx + dz * dz);
                    double cs = dd < 1e-6 ? 1 : dx / dd, sn = dd < 1e-6 ? 0 : dz / dd;
                    double Rad(double rx, double rz) => 1 / Math.Sqrt(cs * cs / (rx * rx) + sn * sn / (rz * rz));
                    double wob = 1 + (big ? 1 : 0.5) * sn * sn * 0.16 * (Noise(cs * 2.2 + 9, sn * 2.2 + 9, 71) - 0.5);
                    double wob2 = 1 + sn * sn * 0.14 * (Noise(cs * 1.7 + 5, sn * 1.7 + 5, 72) - 0.5);
                    double ed = Rad(cs < 0 ? edL : edR, edZ) * wob;
                    double sh = Lake ? Rad(cs < 0 ? shL : shR, shZ) * wob2 : 0;
                    double r = Lake ? (dd <= sh ? dd / sh : 1 + (dd - sh) / (ed - sh)) : 2 * dd / ed;
                    int id = x * Depth + z;
                    rad[id] = (float)r;
                    if (r > 2) continue;
                    float w = Smooth((float)(1 + cs) / 2), h = Smooth((float)Math.Abs(dz) / (big ? 8 : 3));
                    float Mix(float[][] raw, float[][] sm)
                    {
                        float L = Get(raw, 0, r), R = Get(raw, 1, r), v = L + (R - L) * w;
                        float l = Get(sm, 0, r), q = Get(sm, 1, r), u = l + (q - l) * w;
                        return v + (u - v) * h;
                    }
                    float t = Mix(t0, t1), bb = Mix(b0, b1);
                    float ripple = big ? h * (Noise(x * 0.13, z * 0.13, 73) - 0.5f) * (Lake && r < 1 ? 3f : 1.6f) : 0;
                    t += ripple;
                    bb = Math.Max(bb + h * (Noise(x * 0.16, z * 0.16, 74) - 0.5f) * (big ? 5 : 1), t + 1);
                    if (Lake)
                    {
                        if (r > 1 && r < 1.5) t = Math.Min(t, Level - 1);
                        else if (r <= 1) t = Math.Max(t, Level);
                        bb = Math.Max(bb, Math.Max(t, r < 1.3 ? Level : 0) + (r < 1.3 ? 4 : 1));
                    }
                    ft[id] = t; fb[id] = bb; soil[id] = (short)MathF.Round(Mix(g0, g1));
                }
            // Cloud puffs under and around, the game's own recipe.
            if (big)
                for (int gx = 0; gx <= W / 7; gx++)
                    for (int gz = 0; gz <= Depth / 7; gz++)
                    {
                        double px = gx * 7 + Hash(gx, gz, 81) * 7, pz = gz * 7 + Hash(gx, gz, 82) * 7;
                        int ix = (int)px, iz = (int)pz;
                        if (ix >= W || iz >= Depth) continue;
                        float r = rad[ix * Depth + iz];
                        if (r > 2.04f || r < 0.25f) continue;
                        float R = 4 + Hash(gx, gz, 83) * 4.5f;
                        R = Math.Min(R, (float)Math.Min(Math.Min(pz - 2, Depth - 3 - pz), Math.Min(px - 1, W - 2 - px)));
                        if (R < 2.5f || Math.Abs(pz - Home) - R < 1.5) continue;
                        int k = ix * Depth + iz;
                        bool rim = r > 1.75f;
                        float edge = float.IsNaN(ft[k]) ? float.NaN : (ft[k] + fb[k]) / 2;
                        if (float.IsNaN(edge))
                        {
                            for (int back = 1; back < 8 && float.IsNaN(edge); back++)
                            {
                                int qx = (int)(px + (ox - px) * back * 0.03), qz = (int)(pz + (Home - pz) * back * 0.03);
                                int m = qx * Depth + qz;
                                if (qx >= 0 && qx < W && qz >= 0 && qz < Depth && !float.IsNaN(ft[m]))
                                    edge = (ft[m] + fb[m]) / 2;
                            }
                            if (float.IsNaN(edge)) continue;
                        }
                        float cy = rim ? edge + (Hash(gx, gz, 84) - 0.4f) * 3 : fb[k] + (Hash(gx, gz, 84) - 0.75f) * 4;
                        bool dark = Hash(gx, gz, 85) < 0.2f;
                        for (int x = (int)(px - R); x <= px + R; x++)
                            for (int z = (int)(pz - R); z <= pz + R; z++)
                            {
                                double q = R * R - (x + 0.5 - px) * (x + 0.5 - px) - (z + 0.5 - pz) * (z + 0.5 - pz);
                                if (q <= 0) continue;
                                float hh = (float)Math.Sqrt(q) * 0.55f;
                                int m = x * Depth + z;
                                if (m < 0 || m >= len) continue;
                                float up = cy - hh, dn = cy + hh;
                                if (dn - up < 1) continue;
                                if (Lake && rad[m] <= 1.05f) up = Math.Max(up, ft[m]);
                                if (float.IsNaN(ft[m])) { ft[m] = up; fb[m] = dn; soil[m] = 0; }
                                else
                                {
                                    if (up > fb[m]) continue;
                                    if (rad[m] > 1.7f && up < ft[m]) ft[m] = up;
                                    fb[m] = Math.Max(fb[m], dn);
                                }
                                if (dark)
                                {
                                    short y0 = (short)MathF.Round(up), y1 = (short)MathF.Round(dn);
                                    if (rT[m] == None) { rT[m] = y0; rB[m] = y1; }
                                    else { rT[m] = Math.Min(rT[m], y0); rB[m] = Math.Max(rB[m], y1); }
                                }
                            }
                    }
            for (int i = 0; i < len; i++)
                if (!float.IsNaN(ft[i]))
                {
                    short t = (short)MathF.Round(ft[i]), bb = (short)MathF.Round(fb[i]);
                    if (bb <= t) bb = (short)(t + 1);
                    top[i] = t; bot[i] = bb;
                    if (Lake && rad[i] <= 1 && t > Level) { wat[i] = (short)Level; amt[i] = Amount; }
                }
            // Puddles: every wet row of the slice becomes a small disc.
            for (int x = 0; x < n; x++)
                if (pud[x] >= 0)
                {
                    int lv = pud[x], e = x;
                    while (e + 1 < n && pud[e + 1] == lv) e++;
                    Puddle(a, c, x, e, lv, liq, liquidAmt, n);
                    x = e;
                }
            // The layers touching the slice must hold the slice's own water.
            for (int x = 0; x < n; x++)
                for (int y = 0; y < H; y++)
                    foreach (int z in new[] { Home - 1, Home + 1 })
                    {
                        int i = At(a + x, z), ty = y + c;
                        if (liq[x, y])
                        {
                            if (Water(a + x, ty, z) > 0 || Solid(a + x, ty, z, out _)) continue;
                            if (top[i] == None) { top[i] = (short)ty; bot[i] = (short)(ty + 1); }
                            else if (ty < top[i]) { top[i] = (short)ty; wat[i] = None; }
                            else bot[i] = (short)(ty + 1);
                        }
                        else if (!solid[x, y] && Water(a + x, ty, z) > 0)
                        {
                            top[i] = wat[i]; wat[i] = None;
                        }
                    }
            // Every wet cell gets a rim at least as high as its water.
            for (int x = 1; x < W - 1; x++)
                for (int z = 1; z < Depth - 1; z++)
                {
                    int i = x * Depth + z;
                    if (wat[i] == None) continue;
                    if (bot[i] < top[i] + 2) bot[i] = (short)(top[i] + 2);
                    foreach (int j in new[] { i - 1, i + 1, i - Depth, i + Depth })
                    {
                        if (top[j] == None) { top[j] = wat[i]; bot[j] = (short)(top[i] + 1); }
                        if (wat[j] == None && top[j] > wat[i]) top[j] = wat[i];
                        if (bot[j] < top[i] + 1) bot[j] = (short)(top[i] + 1);
                    }
                }
            // Drop puffs that hang free of the island.
            var ok = new bool[len];
            var st = new Stack<int>();
            for (int x = 0; x < n; x++)
                for (int k = -1; k < 2; k++)
                    if (top[At(a + x, Home + k)] != None && !ok[At(a + x, Home + k)])
                    {
                        ok[At(a + x, Home + k)] = true;
                        st.Push(At(a + x, Home + k));
                    }
            while (st.Count > 0)
            {
                int i = st.Pop();
                foreach (int j in new[] { i - 1, i + 1, i - Depth, i + Depth })
                    if (j >= 0 && j < len && !ok[j] && top[j] != None && top[j] < bot[i] && top[i] < bot[j])
                    {
                        ok[j] = true;
                        st.Push(j);
                    }
            }
            for (int i = 0; i < len; i++)
                if (!ok[i]) { top[i] = None; wat[i] = None; }
        }

        internal void AppendSaveData(int n, List<int> kinds, List<byte> liqs, List<byte> amts)
        {
            for (int y = 0; y < H; y++)
                for (int x = 0; x < n; x++)
                {
                    kinds.Add(solid[x, y] ? (int)kind[x, y] + 1 : 0);
                    liqs.Add(_liq[x, y] ? (byte)1 : (byte)0);
                    amts.Add(_liquidAmt[x, y]);
                }
        }

        private void Puddle(int a, int c, int x0, int x1, int lv, bool[,] liq, byte[,] liquidAmt, int n)
        {
            double mid = (x0 + x1 + 1) / 2.0;
            int max = (x1 - x0 + 1) / 2;
            byte am = liquidAmt[Math.Clamp((x0 + x1) / 2, 0, n - 1), Math.Clamp(lv - c, 0, H - 1)];
            for (int dz = -max; dz <= max; dz++)
                if (dz != 0)
                    for (int x = x0; x <= x1; x++)
                    {
                        int bed = lv;
                        for (int y = lv; y - c < H; y++)
                        {
                            int l = (int)mid, r = (int)mid;
                            if (!liq[l, y - c]) break;
                            while (l > 0 && liq[l - 1, y - c]) l--;
                            while (r < n - 1 && liq[r + 1, y - c]) r++;
                            l = Math.Max(l, x0); r = Math.Min(r, x1);
                            double m = (l + r + 1) / 2.0, hw = (r - l + 1) / 2.0, q = hw * hw - dz * dz;
                            if (q <= 0 || Math.Abs(x + 0.5 - m) > Math.Sqrt(q)) break;
                            bed = y + 1;
                        }
                        if (bed > lv)
                        {
                            int i = At(a + x, Home + dz);
                            if (top[i] == None || wat[i] != None) continue;
                            top[i] = (short)bed; wat[i] = (short)lv; amt[i] = am; soil[i] = 0;
                        }
                    }
        }

        private int At(int x, int z) => (x - X0) * Depth + z;

        private static bool IsCloud(ushort t) => t is TileID.Cloud or TileID.RainCloud or TileID.SnowCloud;

        private static float Hash(int x, int z, int s)
        {
            uint h = unchecked((uint)x * 73856093u ^ (uint)z * 83492791u ^ (uint)s * 19349663u ^ (uint)Main.worldID);
            h ^= h >> 13; h *= 0x5bd1e995; h ^= h >> 15;
            return (h & 0xFFFFFF) / 16777216f;
        }
        private static float Smooth(float t) { t = Math.Clamp(t, 0, 1); return t * t * (3 - 2 * t); }
        private static float Noise(double x, double z, int s)
        {
            int i = (int)Math.Floor(x), k = (int)Math.Floor(z);
            float u = Smooth((float)(x - i)), v = Smooth((float)(z - k));
            float L(float a, float b, float t) => a + (b - a) * t;
            return L(L(Hash(i, k, s), Hash(i + 1, k, s), u), L(Hash(i, k + 1, s), Hash(i + 1, k + 1, s), u), v);
        }

        public bool Has(int tx, int ty) => tx >= X0 && tx < X0 + W && ty >= Y0 - 16 && ty < Y0 + H + 16;
        public bool Has2(int x, int y) => _mine.Contains((x, y));

        public bool IsHouse(int tx, int ty, int z)
            => HouseX1 >= 0 && tx >= HouseX0 && tx <= HouseX1 && ty >= HouseY0 && ty <= HouseY1
               && Math.Abs(z - Home) <= 6;
        public bool IsHouseCell(int tx, int ty, int z) => IsHouse(tx, ty, z);

        public bool Solid(int tx, int ty, int z, out ushort type)
        {
            type = 0;
            if (tx < X0 || tx >= X0 + W || z < 0 || z >= Depth) return false;
            int i = At(tx, z);
            if (top[i] == None || ty < top[i] || ty >= bot[i]) return false;
            int d = ty - top[i];
            if (d < soil[i]) type = d == 0 && wat[i] == None ? grass : dirt;
            else
            {
                type = rT[i] != None && ty >= rT[i] && ty < rB[i] ? alt : body;
                if (Math.Abs(z - Home) <= 3)
                {
                    int x = tx - X0 - Pad, y = ty - Y0;
                    if (x >= 0 && x < solid.GetLength(0) && y >= 0 && y < H && solid[x, y] && IsCloud(kind[x, y]))
                        type = kind[x, y];
                }
            }
            return true;
        }

        public byte Water(int tx, int ty, int z)
        {
            if (tx < X0 || tx >= X0 + W || z < 0 || z >= Depth) return 0;
            int i = At(tx, z);
            return wat[i] == None || ty < wat[i] || ty >= top[i] ? (byte)0 : ty == wat[i] ? amt[i] : (byte)255;
        }

        internal (int Top, int Bottom, float Water, ushort Material) Horizon(int x, int z)
        {
            int i = At(x, z);
            if (top[i] == None) return default;
            return (top[i], bot[i], wat[i] == None ? 0 : wat[i] + 1 - amt[i] / 255f,
                soil[i] > 0 ? grass : body);
        }

        public (int top, int wat) Column(int tx, int z)
        {
            if (tx < X0 || tx >= X0 + W || z < 0 || z >= Depth) return (None, None);
            int i = At(tx, z);
            return (top[i], wat[i]);
        }
    }

    private static bool IsCloud(ushort t) => t is TileID.Cloud or TileID.RainCloud or TileID.SnowCloud;
    private static bool Natural(ushort t)
        => IsCloud(t) || t is TileID.Dirt or TileID.Grass or TileID.SnowBlock or TileID.IceBlock or TileID.Sand;
    private static bool InBounds(int x, int y) => x >= 0 && x < Main.maxTilesX && y >= 0 && y < Main.maxTilesY;
    private static bool Mass(int x, int y) => InBounds(x, y) && Natural3D.At(x, y).HasTile && Natural(Natural3D.At(x, y).TileType);
    private static bool LiquidCell(int x, int y) => InBounds(x, y) && Natural3D.At(x, y).LiquidAmount > 0 && !Natural3D.At(x, y).HasTile;

    public static void Reset()
    {
        _islands.Clear();
        _built = false;
    }

    public static void EnsureBuilt()
    {
        if (_built && _keyWorldId == Main.worldID && _keyMaxX == Main.maxTilesX
            && _keyMaxY == Main.maxTilesY && _keyDepth == World3D.Depth)
            return;
        if (Main.maxTilesX <= 0 || Main.maxTilesY <= 0) return;
        _islands.Clear();
        int groundCutoff = Math.Max(40, (int)Main.worldSurface - 10);
        int limit = Math.Min(groundCutoff, Math.Max(Math.Max(40, Main.spawnTileY - 55), (int)Main.worldSurface - 25));
        if (limit > 0)
        {
            var visited = new bool[Main.maxTilesX * Main.maxTilesY];
            for (int sy = 0; sy < Math.Min(limit, Main.maxTilesY); sy++)
                for (int sx = 0; sx < Main.maxTilesX; sx++)
                {
                    NaturalTile seed = Natural3D.At(sx, sy);
                    if (visited[sy * Main.maxTilesX + sx] || !seed.HasTile || !IsCloud(seed.TileType)) continue;
                    var cells = new HashSet<(int, int)>();
                    var q = new Queue<(int, int)>();
                    q.Enqueue((sx, sy)); cells.Add((sx, sy)); visited[sy * Main.maxTilesX + sx] = true;
                    int a = sx, b = sx, c = sy, d = sy, cloudCount = 0;
                    bool grounded = false;
                    while (q.Count > 0)
                    {
                        var (x, y) = q.Dequeue();
                        a = Math.Min(a, x); b = Math.Max(b, x); c = Math.Min(c, y); d = Math.Max(d, y);
                        if (Natural3D.At(x, y).HasTile && IsCloud(Natural3D.At(x, y).TileType)) cloudCount++;
                        if (y >= groundCutoff || b - a + 1 > 180 || d - c + 1 > 80)
                        {
                            grounded = true;
                            break;
                        }
                        for (int i = -2; i < 3; i++)
                            for (int j = -1; j < 2; j++)
                            {
                                var nn = (x + i, y + j);
                                if (cells.Contains(nn) || !InBounds(nn.Item1, nn.Item2)) continue;
                                if (Mass(nn.Item1, nn.Item2) || LiquidCell(nn.Item1, nn.Item2))
                                {
                                    cells.Add(nn);
                                    visited[nn.Item2 * Main.maxTilesX + nn.Item1] = true;
                                    q.Enqueue(nn);
                                }
                            }
                    }
                    if (grounded || cloudCount < 8)
                        continue;
                    int n = b - a + 1, h = d - c + 1;
                    var solid = new bool[n, h];
                    var kind = new ushort[n, h];
                    var liq = new bool[n, h];
                    var liquidAmt = new byte[n, h];
                    var liquidTypeArr = new byte[n, h];
                    int waterType = LiquidID.Water;
                    bool hasLake = false, hasGrass = false, hasChest = false;
                    foreach (var (x, y) in cells)
                    {
                        NaturalTile t = Natural3D.At(x, y);
                        if (t.HasTile)
                        {
                            solid[x - a, y - c] = true;
                            kind[x - a, y - c] = t.TileType;
                            if (t.TileType == TileID.Grass) hasGrass = true;
                            if (t.TileType == TileID.Containers) hasChest = true;
                        }
                        else if (t.LiquidAmount > 0)
                        {
                            liq[x - a, y - c] = true;
                            hasLake = true;
                            liquidAmt[x - a, y - c] = t.LiquidAmount;
                            liquidTypeArr[x - a, y - c] = (byte)t.LiquidType;
                        }
                    }
                    // House bounds from a scan above the island top.
                    int hx0 = int.MaxValue, hx1 = -1, hy0 = int.MaxValue, hy1 = -1;
                    bool hasDoor = false;
                    for (int x = a; x <= b; x++)
                        for (int y = Math.Max(0, c - 14); y <= Math.Min(d, Main.maxTilesY - 1); y++)
                        {
                            NaturalTile t = Natural3D.At(x, y);
                            if (!t.HasTile) continue;
                            if (t.TileType == TileID.Sunplate)
                            {
                                hx0 = Math.Min(hx0, x); hx1 = Math.Max(hx1, x);
                                hy0 = Math.Min(hy0, y); hy1 = Math.Max(hy1, y);
                            }
                            if (t.TileType is TileID.ClosedDoor or TileID.OpenDoor) hasDoor = true;
                        }
                    if (hx1 >= 0)
                        for (int x = hx0 - 1; x <= hx1 + 1; x++)
                            for (int y = hy0; y <= hy1; y++)
                                if (InBounds(x, y) && Natural3D.At(x, y).HasTile && Natural3D.At(x, y).TileType == TileID.ClosedDoor)
                                {
                                    hx0 = Math.Min(hx0, x); hx1 = Math.Max(hx1, x);
                                }
                    // Small dry clouds stay with the existing World3D rules.
                    double halfW = n / 2.0;
                    if (halfW <= 8 && !hasLake && !hasGrass && hx1 < 0 && !hasDoor && !hasChest)
                        continue;
                    _islands.Add(new Island(a, b, c, d, solid, kind, liq, liquidAmt,
                        waterType, hx0, hx1, hy0, hy1));
                }
        }
        _built = true;
        _keyWorldId = Main.worldID; _keyMaxX = Main.maxTilesX;
        _keyMaxY = Main.maxTilesY; _keyDepth = World3D.Depth;
    }

    internal static IReadOnlyList<Island> All()
    {
        EnsureBuilt();
        return _islands;
    }

    internal static bool OverlapsBox(int x0, int y0, int x1, int y1)
    {
        EnsureBuilt();
        for (int i = 0; i < _islands.Count; i++)
        {
            Island isl = _islands[i];
            if (x1 > isl.X0 && x0 < isl.X0 + isl.W && y1 > isl.Y0 - 16 && y0 < isl.Y0 + isl.H + 16)
                return true;
        }
        return false;
    }

    internal static bool TryFindBuilt(int tx, int ty, out Island island)
    {
        for (int i = 0; i < _islands.Count; i++)
        {
            Island isl = _islands[i];
            if (tx >= isl.X0 && tx < isl.X0 + isl.W && ty >= isl.Y0 - 16 && ty < isl.Y0 + isl.H + 16)
            {
                if (ty >= Natural3D.GroundTop(tx))
                    break; // a hill reaching up under the island
                island = isl;
                return true;
            }
        }
        island = null;
        return false;
    }

    public static bool TryFind(int tx, int ty, out Island island)
    {
        EnsureBuilt();
        return TryFindBuilt(tx, ty, out island);
    }

    public static bool IsInsideIsland(int x, int y) => TryFind(x, y, out _);

    public static bool TryGetSolid(int tx, int ty, int z, out ushort tileType)
    {
        tileType = 0;
        if (!TryFind(tx, ty, out var island) || z == World3D.HomeZ) return false;
        if (island.IsHouseCell(tx, ty, z)) return false;
        return island.Solid(tx, ty, z, out tileType);
    }

    public static bool HasSkyWater(int tx, int ty)
    {
        if (!TryFind(tx, ty, out var island)) return false;
        for (int z = 0; z < island.Depth; z++)
            if (island.Water(tx, ty, z) > 0) return true;
        return false;
    }

    public static bool ColumnHasWater(int tx, int ty) => HasSkyWater(tx, ty);

    public static bool TryGetWater(int tx, int ty, int z, out int liquidType, out float fillHeight)
    {
        liquidType = LiquidID.Water; fillHeight = 0;
        if (!TryFind(tx, ty, out var island) || z < 0 || z >= island.Depth) return false;
        if (z == World3D.HomeZ)
        {
            if (!InBounds(tx, ty)) return false;
            Tile t = Main.tile[tx, ty];
            if (t.LiquidAmount == 0) return false;
            liquidType = t.LiquidType;
            fillHeight = t.LiquidAmount / 255f;
            return true;
        }
        byte amt = island.Water(tx, ty, z);
        if (amt == 0) return false;
        liquidType = island.WaterType;
        fillHeight = amt >= 255 ? 1f : amt / 255f;
        return true;
    }

    public static void SaveWorldData(TagCompound tag)
    {
        EnsureBuilt();
        if (_islands.Count == 0) return;
        var headers = new List<int>();
        var kinds = new List<int>();
        var liqs = new List<byte>();
        var amts = new List<byte>();
        foreach (var isl in _islands)
        {
            headers.AddRange(new[] { isl.X0, isl.Y0, isl.W, isl.H, isl.Home, isl.Depth,
                isl.HouseX0, isl.HouseX1, isl.HouseY0, isl.HouseY1, isl.WaterType,
                isl.Level, isl.Amount, isl.ShoreL });
            int n = isl.W - 2 * Pad;
            // Rebuild slice arrays from the stored snapshot fields via reflection-free
            // access: solid/kind are private, so use the island's own accessors below.
            isl.AppendSaveData(n, kinds, liqs, amts);
        }
        tag["skyHeaders2"] = headers.ToArray();
        tag["skyKind2"] = kinds.ToArray();
        tag["skyLiq2"] = liqs.ToArray();
        tag["skyAmt2"] = amts.ToArray();
    }

    public static void LoadWorldData(TagCompound tag)
    {
        if (!tag.ContainsKey("skyHeaders2")) { _built = false; return; }
        int[] headers = tag.GetIntArray("skyHeaders2");
        int[] kinds = tag.GetIntArray("skyKind2");
        byte[] liqs = tag.GetByteArray("skyLiq2");
        byte[] amts = tag.GetByteArray("skyAmt2");
        if (headers.Length % HeaderLen != 0) return;
        _islands.Clear();
        int ki = 0, li = 0, ai = 0;
        for (int h = 0; h < headers.Length; h += HeaderLen)
        {
            int x0 = headers[h], y0 = headers[h + 1], w = headers[h + 2], hh = headers[h + 3];
            int home = headers[h + 4], depth = headers[h + 5];
            int hx0 = headers[h + 6], hx1 = headers[h + 7], hy0 = headers[h + 8], hy1 = headers[h + 9];
            int waterType = headers[h + 10];
            int n = w - 2 * Pad;
            if (n <= 0 || hh <= 0 || ki + n * hh > kinds.Length || li + n * hh > liqs.Length || ai + n * hh > amts.Length)
                continue;
            var solid = new bool[n, hh];
            var kind = new ushort[n, hh];
            var liq = new bool[n, hh];
            var liquidAmt = new byte[n, hh];
            for (int y = 0; y < hh; y++)
                for (int x = 0; x < n; x++)
                {
                    if (kinds[ki++] != 0) { solid[x, y] = true; kind[x, y] = (ushort)(kinds[ki - 1] - 1); }
                    liq[x, y] = liqs[li++] != 0;
                    liquidAmt[x, y] = amts[ai++];
                }
            // Island constructor derives a/b/c from X0/Y0/W/H; rebuild them.
            int a = x0 + Pad, b = x0 + w - Pad - 1, c = y0;
            var isl = new Island(a, b, c, c + hh - 1, solid, kind, liq, liquidAmt,
                waterType, hx0, hx1, hy0, hy1);
            _islands.Add(isl);
            _ = home; _ = depth; // Home/Depth come from World3D; saved values match.
        }
        _built = true;
        _keyWorldId = Main.worldID; _keyMaxX = Main.maxTilesX;
        _keyMaxY = Main.maxTilesY; _keyDepth = World3D.Depth;
    }
}
