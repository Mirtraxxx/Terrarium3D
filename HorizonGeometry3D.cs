using System;
using System.Buffers;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;

namespace Terrarium3D;

internal static class HorizonGeometry3D
{
    internal const int Width = 64, Radius = 864;
    // Renderer3D's chunk size: the unit detailed geometry appears in.
    internal const int CellWidth = 16, CellHeight = 32;
    private static readonly Color Underside = new(163, 177, 205);
    internal static readonly Color Blue = new(43, 111, 177);
    internal enum Layer { Ground, Water, Island, Lake }
    internal readonly record struct Strip(int Left, int Right, int Top, int Bottom, Layer Kind, int Start, int Count);
    internal readonly record struct Column(int Ground, ushort Material, float Water, bool Ocean,
        int Roof, int Deck, int Edge, int Lip, ushort Brick, Color Colour);
    internal readonly record struct Sky(int X, int Z, int Top, int Bottom, float Water, Color Colour, int House);

    // Grass takes the mean of its own near top, so the two cannot disagree; the rest
    // comes from Palette. Reads the game: main thread only.
    internal sealed class Colours
    {
        internal readonly GrassTop3D Grass = new();
        internal Func<ushort, Texture2D> Sheet = LoadSheet; // replaced where there is no GraphicsDevice
        private readonly Dictionary<(ushort Type, byte Paint), Color> known = new();
        private Color? unloaded;
        // Painted sheets asked for and not rendered yet.
        private readonly HashSet<(ushort Type, byte Paint)> awaited = new();

        internal Color Of(ushort type, byte paint = 0)
        {
            if (!GrassTop3D.IsGrass(type)) return Palette(type);
            if (known.TryGetValue((type, paint), out Color colour)) return colour;
            Texture2D sheet = Sheet(type), painted = null;
            // Not loaded: forest grass, the same mean for every type, and ask again next time.
            if (sheet == null) return unloaded ??= Grass.Mean(type, null);
            if (paint != 0 && (painted = Grass.PaintedSheet(type, paint)) == null)
            {
                awaited.Add((type, paint));
                return Of(type);
            }
            return known[(type, paint)] = Grass.Mean(type, sheet, paint, painted);
        }

        // Whether a painted sheet that was missing has arrived.
        internal bool Arrived() => awaited.Count > 0
            && awaited.RemoveWhere(wait => Grass.PaintedSheet(wait.Type, wait.Paint) != null) > 0;

        private static Texture2D LoadSheet(ushort type)
        {
            try
            {
                if (TextureAssets.Tile[type] == null)
                    return null;
                if (!TextureAssets.Tile[type].IsLoaded)
                    Main.instance?.LoadTiles(type);
                return TextureAssets.Tile[type].IsLoaded ? TextureAssets.Tile[type].Value : null;
            }
            catch
            {
                return null;
            }
        }
    }

    // Everything but grass.
    internal static Color Palette(ushort type) => type switch
    {
        TileID.SnowBlock or TileID.IceBlock => new(207, 230, 244),
        TileID.Sand or TileID.Sandstone => new(224, 200, 142),
        TileID.Ebonstone or TileID.Ebonsand => new(102, 79, 140),
        TileID.Crimstone or TileID.Crimsand => new(155, 62, 64),
        TileID.Pearlstone or TileID.Pearlsand => new(199, 160, 209),
        TileID.Stone or TileID.GrayBrick => new(119, 119, 126),
        TileID.BlueDungeonBrick => new(69, 83, 139),
        TileID.PinkDungeonBrick => new(157, 91, 119),
        TileID.GreenDungeonBrick => new(68, 124, 98),
        TileID.Cloud or TileID.SnowCloud or TileID.RainCloud => new(221, 227, 242),
        TileID.Sunplate => new(219, 170, 75),
        _ => new(133, 96, 74)
    };

    // Only this snapshot stage reads Terraria state. The extra endpoint belongs
    // to the next page and gives both meshes identical boundary vertices.
    internal sealed class Snapshot(int left, int right, int depth, int step, Colours colours = null) : IDisposable
    {
        private readonly Colours colours = colours ?? new();
        internal readonly int Left = left, Right = right, Depth = depth, Step = step;
        internal readonly Column[] Columns = ArrayPool<Column>.Shared.Rent(Width + 1);
        internal readonly int[] Heights = ArrayPool<int>.Shared.Rent((Width + 1) * depth);
        internal int HeightAt(int x, int z) => Heights[(x - Left) * Depth + Math.Min(z, Depth - 1)];
        internal readonly List<Sky> Islands = new();
        internal int Next = left;
        public void Dispose()
        {
            ArrayPool<Column>.Shared.Return(Columns);
            ArrayPool<int>.Shared.Return(Heights);
        }

        internal static (int Ground, ushort Material, float Water, int Roof, ushort Brick) Probe(int x, int depth)
        {
            int limit = Math.Clamp((int)Math.Max(Main.rockLayer, Main.worldSurface + 1), 1, Main.maxTilesY);
            int ground = limit, roof = 0;
            ushort material = TileID.Stone, brick = 0;
            float water = 0;
            var islands = SkyIsland3D.HorizonIslands;
            for (int y = 0; y < limit; y++)
            {
                Tile t = Main.tile[x, y];
                if (!t.HasTile && t.LiquidAmount == 0) continue;
                bool sky = false;
                for (int i = 0; i < islands.Count; i++)
                    if (islands[i].Has(x, y) && (islands[i].Has2(x, y) || islands[i].IsHouse(x, y, depth / 2)
                        || t.LiquidAmount > 0 && islands[i].Water(x, y, depth / 2) != 0))
                    { sky = true; break; }
                if (sky) continue;
                if (water == 0 && t.LiquidAmount > 0 && t.LiquidType == LiquidID.Water)
                    water = y + 1 - t.LiquidAmount / 255f;
                if (!t.HasTile || t.IsActuated || !Main.tileSolid[t.TileType] || Main.tileSolidTop[t.TileType]
                    || World3D.IsTree(t.TileType) || Decoration(t.TileType)) continue;
                if (World3D.IsStructuralTile(t.TileType) && !TileID.Sets.Ore[t.TileType])
                {
                    if (roof == 0) { roof = y; brick = t.TileType; }
                    continue;
                }
                // The island registry can miss isolated blocks or pieces added
                // after discovery. A sky cap over open air isn't a mountain.
                if (y < Math.Max(40, Main.spawnTileY - 55))
                {
                    int air = 0;
                    for (int k = y + 1; k < Math.Min(limit, y + 41); k++)
                    {
                        Tile below = Main.tile[x,k];
                        if (below.HasTile && !below.IsActuated && Main.tileSolid[below.TileType]) air = 0;
                        else if (++air == 12) { y = k; break; }
                    }
                    if (air == 12) continue;
                }
                ground = y; material = t.TileType; break;
            }
            return (ground, material, water, roof, brick);
        }

        // Living trunks must not become roofs either. Roof boxes extend to the ground.
        internal static bool Decoration(ushort type) => type is TileID.Cloud or TileID.RainCloud or TileID.SnowCloud
            or TileID.LeafBlock or TileID.LivingMahoganyLeaves or TileID.LivingWood or TileID.LivingMahogany
            or TileID.Hive or TileID.Cobweb or TileID.LivingFire;

        internal void Sample()
        {
            int x = Math.Min(Next, Main.maxTilesX - 1);
            var (ground, material, water, roof, brick) = Probe(x, Depth);
            var islands = SkyIsland3D.HorizonIslands;
            if (brick is TileID.BlueDungeonBrick or TileID.GreenDungeonBrick or TileID.PinkDungeonBrick)
                _ = DungeonEntrance3D.At(x, roof, Depth);
            var d = DungeonEntrance3D.Horizon(x, Depth);
            byte paint = GrassTop3D.IsGrass(material) ? Main.tile[x, ground].TileColor : (byte)0;
            // Detached construction (e.g. a sky bridge) has no continuous foundation.
            if (ground - roof > 32) roof = 0;
            bool ocean = Depth >= 60 && World3D.IsOceanBand(x, ground) &&
                material is TileID.Sand or TileID.Ebonsand or TileID.Crimsand or TileID.Pearlsand;
            Columns[Next - Left] = new(ground, material, water, ocean,
                d.Roof > 0 ? d.Roof : roof, d.Roof > 0 ? d.Deck : roof,
                d.Roof > 0 ? d.Edge : World3D.RoomDepth / 2, d.Lip, d.Roof > 0 ? d.Brick : brick,
                colours.Of(material, paint));
            for (int z = 0; z < Depth; z++)
                Heights[(Next-Left)*Depth+z] = Height(Columns[Next-Left],x,z,Depth);
            if (Next++ >= Right || Depth < 60) return;
            for (int i = 0; i < islands.Count; i++)
            {
                var island = islands[i];
                if (x < island.X0 || x >= island.X0 + island.W || island.Depth != Depth) continue;
                for (int z = 0; z < Depth; z += 4)
                {
                    var s = island.Horizon(x, z);
                    if (s.Bottom > s.Top)
                        Islands.Add(new(x, z, s.Top, s.Bottom, s.Water, colours.Of(s.Material),
                            island.IsHouse(x, island.HouseY0, z) ? island.HouseY0 : 0));
                }
            }
        }
    }

    internal sealed class Mesh : IDisposable
    {
        internal VertexPositionColorTexture[] Vertices = ArrayPool<VertexPositionColorTexture>.Shared.Rent(4096);
        internal int[] Indices = ArrayPool<int>.Shared.Rent(6144);
        internal int V, I;
        internal readonly List<Strip> Strips = new();
        private readonly List<(int Band, int A, int B, int C)> cells = new();
        // Five possible 16-tile handoffs per page. Interpolate the actual
        // triangle edge at each voxel boundary for the two live seam strips.
        internal readonly float[] Edges = ArrayPool<float>.Shared.Rent(5 * 121);
        public void Dispose()
        {
            ArrayPool<VertexPositionColorTexture>.Shared.Return(Vertices);
            ArrayPool<int>.Shared.Return(Indices);
            ArrayPool<float>.Shared.Return(Edges);
        }
        static void Grow<T>(ref T[] a)
        {
            var b = ArrayPool<T>.Shared.Rent(a.Length * 2);
            a.CopyTo(b, 0);
            ArrayPool<T>.Shared.Return(a);
            a = b;
        }
        internal void Triangle(Vector3 a, Vector3 b, Vector3 c, Color color)
        {
            if (V + 3 > Vertices.Length) Grow(ref Vertices);
            if (I + 3 > Indices.Length) Grow(ref Indices);
            Indices[I++] = V; Indices[I++] = V + 1; Indices[I++] = V + 2;
            Vertices[V++] = new(a, color, default);
            Vertices[V++] = new(b, color, default);
            Vertices[V++] = new(c, color, default);
        }
        internal void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color color)
        {
            if (V + 4 > Vertices.Length) Grow(ref Vertices);
            if (I + 6 > Indices.Length) Grow(ref Indices);
            Indices[I++] = V; Indices[I++] = V + 1; Indices[I++] = V + 2;
            Indices[I++] = V; Indices[I++] = V + 2; Indices[I++] = V + 3;
            Vertices[V++] = new(a, color, default); Vertices[V++] = new(b, color, default);
            Vertices[V++] = new(c, color, default); Vertices[V++] = new(d, color, default);
        }
        internal void End(int start, int x, int end, Layer layer, int top = 0, int bottom = 0)
        {
            if (I > start) Strips.Add(new(x, end, top, bottom, layer, start, I - start));
        }
        // One strip per chunk cell, so Draw can yield each to the detailed chunk there.
        internal void EndCells(int start, int x, int end, Layer layer)
        {
            if (I == start) return;
            cells.Clear();
            for (int i = start; i < I; i += 3)
            {
                int a = Indices[i], b = Indices[i+1], c = Indices[i+2];
                float ya = Vertices[a].Position.Y, yb = Vertices[b].Position.Y, yc = Vertices[c].Position.Y;
                float top = -Math.Max(ya, Math.Max(yb, yc)), bottom = -Math.Min(ya, Math.Min(yb, yc));
                // A flat face on a border goes with its solid: below it, or above an underside.
                int first = (int)MathF.Floor((top == bottom && Vertices[a].Color == Underside ? top - .5f : top) / CellHeight);
                int last = Math.Max(first, (int)MathF.Ceiling(bottom / CellHeight) - 1);
                if (first == last) cells.Add((first, a, b, c));
                else for (int band = first; band <= last; band++) Clip(a, b, c, band);
            }
            cells.Sort(static (a, b) => a.Band.CompareTo(b.Band));
            I = start;
            if (cells.Count == 0) return; // only slivers without area
            int from = start, current = cells[0].Band;
            foreach (var t in cells)
            {
                if (t.Band != current)
                {
                    End(from, x, end, layer, current * CellHeight, (current + 1) * CellHeight);
                    from = I; current = t.Band;
                }
                if (I + 3 > Indices.Length) Grow(ref Indices);
                Indices[I++] = t.A; Indices[I++] = t.B; Indices[I++] = t.C;
            }
            End(from, x, end, layer, current * CellHeight, (current + 1) * CellHeight);
        }

        // Keeps the part of a triangle inside one band of tiles.
        private void Clip(int a, int b, int c, int band)
        {
            Span<Vector3> source = stackalloc Vector3[] { Vertices[a].Position, Vertices[b].Position, Vertices[c].Position };
            Span<Vector3> upper = stackalloc Vector3[4], both = stackalloc Vector3[5];
            int n = Half(source, upper, -band * CellHeight, true);
            n = Half(upper[..n], both, -(band + 1) * CellHeight, false);
            if (n < 3) return;
            Color color = Vertices[a].Color;
            while (V + n > Vertices.Length) Grow(ref Vertices);
            int first = V;
            for (int i = 0; i < n; i++) Vertices[V++] = new(both[i], color, default);
            for (int i = 1; i + 1 < n; i++)
                if (Vector3.Cross(both[i] - both[0], both[i+1] - both[0]).LengthSquared() > 1e-6f)
                    cells.Add((band, first, first + i, first + i + 1));
        }

        private static int Half(ReadOnlySpan<Vector3> from, Span<Vector3> to, float y, bool below)
        {
            int n = 0;
            for (int i = 0; i < from.Length; i++)
            {
                Vector3 p = from[i], q = from[(i + 1) % from.Length];
                bool keep = below ? p.Y <= y : p.Y >= y, next = below ? q.Y <= y : q.Y >= y;
                if (keep) to[n++] = p;
                if (keep != next && p.Y != y && q.Y != y)
                    to[n++] = Vector3.Lerp(p, q, (y - p.Y) / (q.Y - p.Y)) with { Y = y };
            }
            return n;
        }
        internal void Box(int x, int end, int z, int back, float top, float bottom, Color color,
            bool underside = false, bool left = true, bool right = true)
        {
            Vector3 a = new(x,-top,z), b = new(end,-top,z), c = new(end,-top,back), d = new(x,-top,back);
            Quad(a,b,c,d,color);
            if (bottom <= top) return;
            var h = Vector3.Down * (bottom - top);
            Vector3 rgb = color.ToVector3();
            Quad(a,b,b+h,a+h,new Color(rgb * .72f)); Quad(c,d,d+h,c+h,new Color(rgb * .62f));
            if (right) Quad(b,c,c+h,b+h,new Color(rgb * .80f));
            if (left) Quad(d,a,a+h,d+h,new Color(rgb * .66f));
            if (underside) Quad(a+h,b+h,c+h,d+h,Underside);
        }
    }

    internal static int Height(Column c, int x, int z, int depth)
    {
        z = Math.Min(z, depth - 1);
        int round = c.Ocean ? -1 : Relief3D.GroundRow(x, z, depth);
        return round >= 0 ? round : c.Ground - (c.Ocean ? World3D.OceanDeltaValue(x, z, depth / 2) : World3D.ValleyRimRaise(depth, x, z));
    }

    internal static Mesh Build(Snapshot s)
    {
        var m = new Mesh();
        int depth = s.Depth;
        Column At(int x) => s.Columns[x - s.Left];
        Vector3 Point(int x, int z) => new(x, -s.HeightAt(x,z), z);
        for (int a = s.Left; a < s.Right; a += 16)
        {
            int b = Math.Min(a + 16, s.Right), start = m.I;
            for (int x = a; x < b; x += s.Step)
            {
                int r = Math.Min(b, x + s.Step);
                for (int z = 0; z < depth; z += s.Step)
                {
                    int t = Math.Min(depth, z + s.Step);
                    // Shade steep terrain like a side face. Use world coordinates so
                    // rebuilding a page never changes the grain.
                    float dx = (s.HeightAt(r,z)-s.HeightAt(x,z))/(float)(r-x);
                    float dz = (s.HeightAt(x,t)-s.HeightAt(x,z))/(float)(t-z);
                    float up = 1f / MathF.Sqrt(1 + dx*dx + dz*dz);
                    float grain = ((x*73 ^ z*151 ^ x*z*13) & 31) * .002f - .031f;
                    // Flat ground averages 1, like a near top: no step where they meet.
                    float shade = .64f + (.36f + .06f*dx - .04f*dz)*up + grain;
                    Color color = new(At(x).Colour.ToVector3() * shade);
                    // Terminate the extra page-edge vertex inside this cell.
                    // Its opposite edge is one segment, like the next coarse cell.
                    if (t - z > 4 && (x == s.Left || r == s.Right))
                    {
                        int outer = x == s.Left ? x : r, inner = outer == x ? r : x;
                        var mid = Point(outer,z+4);
                        m.Triangle(Point(outer,z),Point(inner,z),mid,color);
                        m.Triangle(mid,Point(inner,z),Point(inner,t),color);
                        m.Triangle(mid,Point(inner,t),Point(outer,t),color);
                    }
                    else m.Quad(Point(x,z),Point(r,z),Point(r,t),Point(x,t),color);
                }
                for (int z = 0; z <= depth; z += depth)
                {
                    var p = Point(x,z); var q = Point(r,z);
                    m.Quad(p,q,q+Vector3.Down*64,p+Vector3.Down*64,new Color(106,78,63));
                }
            }
            for (int x = a; x < b;)
            {
                Column c = At(x);
                int r = x + 1;
                while (r < b && At(r) == c) r++;
                if (c.Roof > 0)
                {
                    int l = Math.Max(0, depth/2-c.Edge), h = Math.Min(depth,depth/2+c.Edge+1);
                    Color color = Palette(c.Brick);
                    m.Box(x,r,l,h,Math.Max(c.Roof,c.Deck),c.Ground+8,color);
                    if (c.Roof < c.Deck)
                    {
                        m.Box(x,r,l,l+c.Lip+1,c.Roof,c.Deck,color);
                        m.Box(x,r,h-c.Lip-1,h,c.Roof,c.Deck,color);
                    }
                }
                x = r;
            }
            m.EndCells(start,a,b,Layer.Ground);
        }
        // Grain for the land; what comes after it (water, islands) stays plain.
        for (int i = 0; i < m.V; i++)
            m.Vertices[i].TextureCoordinate = new(m.Vertices[i].Position.X / 4f, m.Vertices[i].Position.Z / 4f);
        for (int x = s.Left; x <= s.Right; x += 16)
        {
            int stride = x == s.Left || x == s.Right ? 4 : s.Step;
            int offset = (x-s.Left)/16 * (depth+1);
            for (int z = 0; z < depth; z += stride)
            {
                int end = Math.Min(z+stride,depth);
                float a = Point(x,z).Y, b = Point(x,end).Y;
                for (int k = z; k <= end; k++)
                    m.Edges[offset+k] = MathHelper.Lerp(a,b,(k-z)/(float)(end-z));
            }
        }
        for (int x = s.Left; x < s.Right; x++)
        {
            Column c = At(x);
            if (c.Water <= 0) continue;
            int start = m.I, run = -1;
            for (int z = 0; z <= depth; z++)
            {
                bool wet = z < depth && s.HeightAt(x,z) > c.Water;
                if (wet && run < 0) run = z;
                if (!wet && run >= 0)
                {
                    m.Box(x,x+1,run,z,c.Water,c.Water+1,Blue,
                        left: x == 0 || x > s.Left && At(x-1).Water != c.Water,
                        right: At(x+1).Water != c.Water);
                    run = -1;
                }
            }
            m.End(start,x,x+1,Layer.Water,(int)c.Water,(int)c.Water+1);
        }
        // Keep lake indices contiguous and independently selectable from
        // the shell. Liquid bounds can shift one tile at a time.
        foreach (var p in s.Islands)
        {
            if (p.X % 4 != 0) continue;
            int start = m.I, back = Math.Min(p.Z+4,depth);
            int end = Math.Min(p.X+4,s.Right);
            m.Box(p.X,end,p.Z,back,p.Top,p.Bottom,p.Colour,true);
            if (p.House > 0) m.Box(p.X,end,p.Z,back,p.House,p.Top,Palette(TileID.Sunplate));
            m.EndCells(start,p.X,end,Layer.Island);
        }
        foreach (var p in s.Islands)
        {
            if (p.Water <= 0) continue;
            int start = m.I;
            m.Box(p.X,p.X+1,p.Z,Math.Min(p.Z+4,depth),p.Water,p.Top,Blue,left:false,right:false);
            m.End(start,p.X,p.X+1,Layer.Lake,(int)p.Water,p.Top);
        }
        return m;
    }
}
