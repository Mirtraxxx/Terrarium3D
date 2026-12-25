using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using static Terrarium3D.HorizonGeometry3D;

namespace Terrarium3D;

internal sealed class HorizonLod3D : IDisposable
{
    internal readonly record struct Window(int Left, int Right, int Top, int Bottom)
    {
        // Judged by the strip's first column and row, which for water is its surface:
        // Liquid3D draws a surface only when its own rows include it, so a lake deeper
        // than the window's edge must not yield to a window that only reaches its bed.
        internal bool Outside(Strip s) => s.Left < Left || s.Left >= Right ||
            s.Top < Top || s.Top >= Bottom;
    }

    private sealed class Page(int x, int end) : IDisposable
    {
        internal readonly int X = x, End = end;
        internal int Generation, Step;
        internal Mesh Mesh;
        internal VertexBuffer VB;
        internal IndexBuffer IB;
        internal bool Dirty = true;

        internal void Release()
        {
            VB?.Dispose(); IB?.Dispose();
            VB = null; IB = null;
        }
        internal void Upload(GraphicsDevice gd)
        {
            if (gd == null) return;
            Release();
            VB = new(gd, VertexPositionColorTexture.VertexDeclaration, Mesh.V, BufferUsage.WriteOnly);
            IB = new(gd, IndexElementSize.ThirtyTwoBits, Mesh.I, BufferUsage.WriteOnly);
            VB.SetData(Mesh.Vertices, 0, Mesh.V);
            IB.SetData(Mesh.Indices, 0, Mesh.I);
        }
        public void Dispose()
        {
            Generation++;
            Release();
            Mesh?.Dispose();
            Mesh = null;
        }
    }

    private readonly Dictionary<int, Page> pages = new();
    private readonly Join west = new(), east = new();
    internal readonly Colours Colours = new();

    // Match the staircase along the committed voxel edge, including relief
    // that the coarse surface sampler deliberately omits. No horizontal overlap.
    private sealed class Join
    {
        private readonly VertexPositionColorTexture[] vertices = new VertexPositionColorTexture[120 * 6];
        private int count, boundary, serial;
        private Mesh source;

        internal void Connect(Page p, int x, int tile, int d, Window near,
            Dictionary<(int,int), Renderer3D.Chunk> chunks, Colours colours)
        {
            int stamp = 0, outside = tile == x ? x/16-1 : x/16;
            for (int y = near.Top; y < near.Bottom; y += 32)
            {
                if (chunks.TryGetValue((tile/16,y/32),out var c))
                    stamp = unchecked(stamp * 31 + c.MeshSerial);
                if (chunks.TryGetValue((outside,y/32),out var o))
                    stamp = unchecked(stamp * 31 + o.MeshSerial);
            }
            if (source == p?.Mesh && boundary == x && serial == stamp) return;
            boundary = x; serial = stamp; source = p?.Mesh; count = 0;
            if (source == null) return;
            int offset = (x-p.X)/16*(d+1);
            for (int z = 0; z < d; z++)
            {
                float a = source.Edges[offset+z], b = source.Edges[offset+z+1];
                int target = (int)MathF.Round(-(a+b)/2);
                for (int delta = 0; delta <= 64; delta++)
                {
                    int y = target + (delta % 2 == 0 ? delta/2 : -(delta+1)/2);
                    if (y < 0 || !chunks.TryGetValue((tile/16,y/32),out var chunk) || chunk.Grid == null) continue;
                    int i = ((y-chunk.Padded.Y)*chunk.Padded.Width + tile-chunk.Padded.X)*d+z;
                    if (chunk.Grid[i] == 0 || chunk.Grid[i-chunk.Padded.Width*d] != 0) continue;
                    // Detail on both sides of the border needs no skirt.
                    if ((a != -y || b != -y) && !(chunks.TryGetValue((outside,y/32),out var far) && far.HasMesh))
                    {
                        ushort type = (ushort)(chunk.Grid[i]-1);
                        if (Snapshot.Decoration(type) || World3D.IsTree(type)) continue;
                        var color = new Color(colours.Of(type).ToVector3() * .72f);
                        // If the slope crosses the voxel top, split at the
                        // intersection instead of folding a quad over itself.
                        bool crosses = (a+y)*(b+y) < 0;
                        Vector3 split = crosses ? new(x,-y,z+(-y-a)/(b-a)) : new(x,a,z);
                        vertices[count++] = new(split,color,default);
                        vertices[count++] = new(new(x,b,z+1),color,default);
                        vertices[count++] = new(new(x,-y,z+1),color,default);
                        vertices[count++] = new(split,color,default);
                        vertices[count++] = new(crosses ? new(x,a,z) : new(x,-y,z+1),color,default);
                        vertices[count++] = new(new(x,-y,z),color,default);
                    }
                    break;
                }
            }
        }

        internal IEnumerable<Vector3> Positions => vertices.Take(count).Select(v => v.Position);

        internal void Draw(GraphicsDevice gd)
        {
            if (count > 0) gd.DrawUserPrimitives(PrimitiveType.TriangleList,vertices,0,count/3);
        }
    }

    // Columns whose surface bands are all meshed. Their contiguous run around the
    // player is where the joins sit and where fog coverage is measured from.
    internal readonly HashSet<int> Detailed = new();

    private Dictionary<(int,int), Renderer3D.Chunk> detail;

    internal void Connect(Dictionary<(int,int), Renderer3D.Chunk> chunks)
    {
        detail = chunks;
        if (Near.Right <= Near.Left) return;
        pages.TryGetValue(Align(Near.Left-1),out var l);
        pages.TryGetValue(Align(Near.Right),out var r);
        west.Connect(Near.Left > 0 && Ready(Align(Near.Left-1),device) ? l : null,
            Near.Left,Near.Left,depth,Near,chunks,Colours);
        east.Connect(Near.Right < width && Ready(Align(Near.Right),device) ? r : null,
            Near.Right,Near.Right-1,depth,Near,chunks,Colours);
    }
    private readonly List<int> evict = new();
    private readonly List<World3D.EditRegion> edits = new();
    private int world, width, height, depth, lastX, version, generation;
    private Page building;
    private Task<Mesh> job;
    private Snapshot snapshot;
    private GraphicsDevice device;
    private bool disposed;
    internal Window Near { get; private set; }
    internal float FogEnd { get; private set; }
    internal int Installed { get; private set; }
    internal int Rejected { get; private set; }
    internal int Samples { get; private set; }
    internal bool Idle { get; private set; }
    internal (int Vertices, int Triangles) Counts
    {
        get
        {
            int v = 0, t = 0;
            foreach (var p in pages.Values)
                if (p.Mesh != null) { v += p.Mesh.V; t += p.Mesh.I / 3; }
            return (v,t);
        }
    }

    internal static int Align(int x) => Math.Max(0,x) / Width * Width;
    internal static int Tier(int x, int px) => Math.Abs(x + Width/2 - px) < 384 ? 4 : 8;
    private void ResetDevice(object sender, EventArgs args)
    {
        foreach (var p in pages.Values) p.Release();
    }

    private void Clear()
    {
        foreach (var p in pages.Values) p.Dispose();
        pages.Clear();
        FogEnd = 0;
    }

    private void Finish(GraphicsDevice gd)
    {
        try
        {
            Mesh result = job?.GetAwaiter().GetResult();
            if (disposed || generation != building.Generation)
            {
                result?.Dispose();
                Rejected++;
            }
            else if (result != null)
            {
                building.Mesh?.Dispose();
                building.Mesh = result;
                building.Step = snapshot.Step;
                building.Dirty = false;
                building.Upload(gd);
                Installed++;
            }
        }
        finally
        {
            snapshot.Dispose();
            building = null; snapshot = null; job = null;
        }
    }

    public void Dispose()
    {
        disposed = true;
        if (device != null) device.DeviceResetting -= ResetDevice;
        device = null;
        grain?.Dispose();
        grain = null;
        Clear();
        if (building != null) Finish(null);
    }

    internal void Update(GraphicsDevice gd, int px, int d, Window near, bool urgent = false)
    {
        if (disposed) return;
        long begin = Stopwatch.GetTimestamp();
        Near = near;
        if (device != gd)
        {
            if (device != null) device.DeviceResetting -= ResetDevice;
            ResetDevice(null,null);
            device = gd;
            if (gd != null) gd.DeviceResetting += ResetDevice;
        }
        edits.Clear();
        if (world != Main.worldID || width != Main.maxTilesX || height != Main.maxTilesY ||
            depth != d || Math.Abs(lastX - px) > 256 ||
            version != World3D.Version && !World3D.TryGetEditsSince(version, edits))
            Clear();
        world = Main.worldID; width = Main.maxTilesX; height = Main.maxTilesY;
        depth = d; lastX = px; version = World3D.Version;
        int first = Align(px - Radius), end = Math.Min(width, px + Radius + 1);
        evict.Clear();
        bool repaint = Colours.Arrived();
        foreach (var p in pages.Values)
        {
            if (p.X < first || p.X >= end) { evict.Add(p.X); continue; }
            if (repaint) { p.Generation++; p.Dirty = true; }
            foreach (var edit in edits)
                if (edit.MinTx <= p.End && edit.MaxTx >= p.X)
                {
                    p.Generation++; p.Dirty = true;
                    break;
                }
        }
        foreach (int key in evict) { pages[key].Dispose(); pages.Remove(key); }
        for (int x = first; x < end; x += Width)
            if (!pages.ContainsKey(x)) pages.Add(x,new Page(x,Math.Min(x+Width,width)));

        if (!urgent) Pump(gd, px, begin);
        int left = near.Left, right = near.Right;
        while (left > 0 && Ready(Align(left-1),gd)) left = Align(left-1);
        while (right < width && Ready(Align(right),gd)) right = Math.Min(width, Align(right)+Width);
        int coverage = Math.Min(left == 0 ? 851 : px-left, right == width ? 851 : right-px);
        FogEnd = Math.Clamp(Math.Clamp(coverage - 1, FogEnd - 12, FogEnd + 12), 1, 850);
    }

    private bool Ready(int x, GraphicsDevice gd) => pages.TryGetValue(x,out var page) &&
        page.Mesh != null && (gd == null || page.VB != null);

    private void Pump(GraphicsDevice gd, int px, long begin)
    {
        Idle = false;
        if (building != null)
        {
            if (job != null && !job.IsCompleted) return;
            if (job != null || generation != building.Generation)
            {
                Finish(gd);
                return;
            }
        }
        if (building == null)
        {
            int best = int.MaxValue;
            foreach (var p in pages.Values)
            {
                if (gd != null && p.Mesh != null && (p.VB == null || p.VB.IsDisposed || p.IB.IsDisposed))
                { p.Upload(gd); return; }
                if (!p.Dirty && p.Step == Tier(p.X,px)) continue;
                int distance = Math.Abs(p.X + Width/2 - px);
                int score = p.Mesh != null ? 2000 + distance : distance < 128 ? 1000 + distance : distance;
                if (score < best) { best = score; building = p; }
            }
            if (building == null) { Idle = true; return; }
            generation = building.Generation;
            snapshot = new(building.X,building.End,depth,Tier(building.X,px),Colours);
        }
        // Leave headroom for dispatch and coverage accounting.
        while (snapshot.Next <= snapshot.Right)
        {
            if (Stopwatch.GetElapsedTime(begin).TotalMilliseconds >= .36) return;
            snapshot.Sample();
            Samples++;
        }
        job = Dispatch(snapshot);
    }

    // Keep the captured state out of Pump's stationary fast path.
    private static Task<Mesh> Dispatch(Snapshot frozen) => Task.Run(() => Build(frozen));

    // Liquid3D owns the water inside its window. Everything solid yields, cell by
    // cell, to the detailed chunk meshed there, wherever the player is.
    internal bool Shows(Strip strip, Window liquid) => strip.Kind is Layer.Water or Layer.Lake
        ? liquid.Outside(strip)
        : !(detail != null && detail.TryGetValue((strip.Left/CellWidth,strip.Top/CellHeight),out var chunk) && chunk.HasMesh);

    internal IEnumerable<Mesh> Meshes
    {
        get { foreach (var p in pages.Values) if (p.Mesh != null) yield return p.Mesh; }
    }

    internal IEnumerable<Vector3> JoinVertices => Near.Left < Near.Right
        ? west.Positions.Concat(east.Positions) : Enumerable.Empty<Vector3>();

    // Speckle in the steps of a block's pixels, 4 blocks wide. Its first pixel is its mean, for plain faces.
    private const float GrainMean = 0.86f;
    private Texture2D grain;

    private static Texture2D Grain(GraphicsDevice gd)
    {
        var random = new Random(5);
        var pixels = new Color[64 * 64];
        for (int i = 0; i < pixels.Length; i++)
            pixels[i] = new Color(Vector3.One * (GrainMean + (i == 0 ? 0f : (random.Next(5) - 2) * 0.07f)));
        var texture = new Texture2D(gd, 64, 64);
        texture.SetData(pixels);
        return texture;
    }

    internal void Draw(GraphicsDevice gd, BasicEffect effect, BoundingFrustum frustum)
    {
        var (l,r) = Liquid3D.CommittedX;
        int y = Liquid3D.CommittedY;
        Window liquid = new(l,r,y-Liquid3D.LiquidRadiusY,y+Liquid3D.LiquidRadiusY+1);
        var previous = gd.Indices;
        var texture = effect.Texture;
        var diffuse = effect.DiffuseColor;
        var rasterizer = gd.RasterizerState;
        var sampler = gd.SamplerStates[0];
        try
        {
            gd.RasterizerState = RasterizerState.CullNone;
            effect.Texture = grain ??= Grain(gd);
            effect.DiffuseColor = Renderer3D.SurfaceDaylight().ToVector3() / GrainMean;
            effect.CurrentTechnique.Passes[0].Apply();
            gd.SamplerStates[0] = SamplerState.PointWrap;
            if (Near.Left < Near.Right)
            {
                gd.SetVertexBuffer(null);
                west.Draw(gd); east.Draw(gd);
            }
            foreach (var p in pages.Values)
            {
                if (p.VB == null || !frustum.Intersects(new BoundingBox(new(p.X,-height,0),new(p.End,0,depth)))) continue;
                int start = -1, count = 0;
                foreach (var strip in p.Mesh.Strips)
                {
                    if (!Shows(strip,liquid)) continue;
                    if (count == 0)
                    {
                        gd.SetVertexBuffer(p.VB); gd.Indices = p.IB;
                        start = strip.Start;
                    }
                    else if (start + count != strip.Start)
                    {
                        gd.DrawIndexedPrimitives(PrimitiveType.TriangleList,0,0,p.Mesh.V,start,count/3);
                        start = strip.Start; count = 0;
                    }
                    count += strip.Count;
                }
                if (count > 0) gd.DrawIndexedPrimitives(PrimitiveType.TriangleList,0,0,p.Mesh.V,start,count/3);
            }
        }
        finally
        {
            gd.SetVertexBuffer(null); gd.Indices = previous;
            gd.RasterizerState = rasterizer; gd.SamplerStates[0] = sampler; effect.Texture = texture;
            effect.DiffuseColor = diffuse;
        }
    }
}
