using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.ID;

namespace Terrarium3D
{
    public sealed partial class Renderer3D
    {
        private int _heldSolidVersion = 1;
        private int _placedSolidVersion = 1;
        private Rectangle _heldSolidBounds;
        private Rectangle _placedSolidBounds;

        // Background held-torch BFS + vertex-color recolor state (zero main-thread chunk rebuilds).
        private Task _heldLightTask;
        private bool _heldDirty;
        private bool _heldBuiltOn;
        private Vector3 _heldBuiltOrigin;
        private int _heldBuiltSolidVersion;
        private int _heldBuiltSettingsVersion;
        private int _heldFieldVersion = 1;
        private VoxelLight3D.LightField _heldLightField;

        private readonly List<HeldRecolorJob> _heldJobs = new();
        private readonly List<HeldRecolorResult> _heldResults = new();
        private readonly Stack<VertexPositionColorTexture[]> _recolorPool = new();

        // Background live placed-torch BFS state for entities, water, waterfalls, mounts, and hands.
        private Task _livePlacedTask;
        private bool _livePlacedDirty;
        private int _placedBuiltHash;
        private int _placedBuiltSolidVersion;
        private int _placedBuiltSettingsVersion;
        private int _placedBuiltPx, _placedBuiltPy;
        private VoxelLight3D.LightField _livePlacedField;

        private readonly struct HeldRecolorJob
        {
            public readonly Chunk Chunk;
            public readonly int Serial;
            public readonly Rectangle Core;
            public readonly VertexPositionColorTexture[] SrcVerts;
            public readonly Color[] StaticColors;
            public readonly Color[] LightScales;
            public readonly uint[] TriCells;
            public readonly int VertexCount;
            public readonly bool WasLit;

            public HeldRecolorJob(Chunk chunk)
            {
                Chunk = chunk;
                Serial = chunk.MeshSerial;
                Core = chunk.Core;
                SrcVerts = chunk.BaseVertices;
                StaticColors = chunk.StaticColors;
                LightScales = chunk.LightScales;
                TriCells = chunk.TriCells;
                VertexCount = chunk.VertexCount;
                WasLit = chunk.HadHeldLight;
            }
        }

        private readonly struct HeldRecolorResult
        {
            public readonly Chunk Chunk;
            public readonly int Serial;
            public readonly VertexPositionColorTexture[] Vertices;
            public readonly int VertexCount;
            public readonly bool AnyHit;

            public HeldRecolorResult(Chunk chunk, int serial, VertexPositionColorTexture[] vertices, int count, bool anyHit)
            {
                Chunk = chunk;
                Serial = serial;
                Vertices = vertices;
                VertexCount = count;
                AnyHit = anyHit;
            }
        }

        private static bool BlocksLight(ushort cell)
        {
            if (cell == 0)
                return false;
            ushort type = (ushort)(cell - 1);
            if (type >= Main.tileSolid.Length || type >= Main.tileSolidTop.Length || type >= Main.tileBlockLight.Length)
                return false;
            if (type == TileID.ClosedDoor)
                return true;
            return !IsFurniture(type) && Main.tileSolid[type] && !Main.tileSolidTop[type] && Main.tileBlockLight[type]
                && type is not (TileID.Cobweb or TileID.Grate or TileID.GrateClosed);
        }

        // Rebuilds the 1-bit-per-voxel solidity table for chunk.Core from chunk.Grid (copy-on-write
        // so background light workers reading an older snapshot never race with ReadVoxels).
        private void UpdateSolidBit(Chunk chunk, int tx, int ty, int z, ushort cell)
        {
            if (chunk.SolidBits == null || z < 0 || z >= 128 || !chunk.Core.Contains(tx, ty))
                return;
            if (!chunk.SolidBitsCloned)
            {
                chunk.SolidBits = (ulong[])chunk.SolidBits.Clone();
                chunk.SolidBitsCloned = true;
                _clonedSolids.Add(chunk);
            }
            int lx = tx - chunk.Core.X, ly = ty - chunk.Core.Y;
            int word = (((ly << 4) | lx) << 1) + (z >> 6);
            ulong mask = 1UL << (z & 63);
            if (BlocksLight(cell))
                chunk.SolidBits[word] |= mask;
            else
                chunk.SolidBits[word] &= ~mask;
            if (_heldSolidBounds.IsEmpty || chunk.Core.Intersects(_heldSolidBounds))
                _heldSolidVersion++;
            if (_placedSolidBounds.IsEmpty || chunk.Core.Intersects(_placedSolidBounds))
                _placedSolidVersion++;
        }

        private void RebuildSolidBits(Chunk chunk)
        {
            int depth = World3D.Depth;
            ushort[] grid = chunk.Grid;
            if (grid == null || depth <= 0)
                return;
            int zLimit = Math.Min(depth, 128);
            var bits = new ulong[VoxelLight3D.SolidWordsPerChunk];
            for (int ly = 0; ly < ChunkHeight; ly++)
            {
                int gridRow = (ly + 1) * GridWidth + 1;
                int bitRow = ly << 4;
                for (int lx = 0; lx < ChunkWidth; lx++)
                {
                    int cellOff = (gridRow + lx) * depth;
                    ulong lo = 0, hi = 0;
                    int loEnd = Math.Min(zLimit, 64);
                    for (int z = 0; z < loEnd; z++)
                        if (BlocksLight(grid[cellOff + z]))
                            lo |= 1UL << z;
                    for (int z = 64; z < zLimit; z++)
                        if (BlocksLight(grid[cellOff + z]))
                            hi |= 1UL << (z - 64);
                    int word = (bitRow | lx) << 1;
                    bits[word] = lo;
                    bits[word + 1] = hi;
                }
            }
            chunk.SolidBits = bits;
            chunk.SolidsDirty = false;
            if (_heldSolidBounds.IsEmpty || chunk.Core.Intersects(_heldSolidBounds))
                _heldSolidVersion++;
            if (_placedSolidBounds.IsEmpty || chunk.Core.Intersects(_placedSolidBounds))
                _placedSolidVersion++;
        }

        private VoxelLight3D.SolidWindow SnapshotSolids(int minTx, int minTy, int maxTx, int maxTy, int depth)
        {
            int minCx = FloorDiv(minTx, ChunkWidth), maxCx = FloorDiv(maxTx, ChunkWidth);
            int minBy = FloorDiv(minTy, ChunkHeight), maxBy = FloorDiv(maxTy, ChunkHeight);
            int countX = maxCx - minCx + 1, countY = maxBy - minBy + 1;
            var chunks = new ulong[countX * countY][];
            for (int by = minBy; by <= maxBy; by++)
                for (int cx = minCx; cx <= maxCx; cx++)
                    if (_chunks.TryGetValue((cx, by), out Chunk c) && c.SolidBits != null)
                        chunks[(by - minBy) * countX + (cx - minCx)] = c.SolidBits;
            return new VoxelLight3D.SolidWindow(minCx, minBy, countX, countY, depth, chunks);
        }

        private bool HasPlacedLightNear(Rectangle core, float reach)
        {
            if (_placedTorchLights.Count == 0)
                return false;
            float left = core.Left - reach, right = core.Right + reach;
            float top = -core.Bottom - reach, bottom = -core.Top + reach;
            for (int i = 0; i < _placedTorchLights.Count; i++)
            {
                Vector3 l = _placedTorchLights[i];
                if (l.X >= left && l.X <= right && l.Y >= top && l.Y <= bottom)
                    return true;
            }
            return false;
        }

        // True when every loaded chunk overlapping the exact placed-light BFS volume for `core`
        // has SolidBits ready, ensuring deterministic lighting without waiting on distant chunks ahead.
        private bool SolidsReadyForLights(Rectangle core, float reach)
        {
            int pad = Math.Min(48, (int)MathF.Ceiling(reach) + 1);
            int minLx = int.MaxValue, maxLx = int.MinValue;
            int minLy = int.MaxValue, maxLy = int.MinValue;
            float left = core.Left - reach, right = core.Right + reach;
            float top = -core.Bottom - reach, bottom = -core.Top + reach;
            for (int i = 0; i < _placedTorchLights.Count; i++)
            {
                Vector3 l = _placedTorchLights[i];
                if (l.X < left || l.X > right || l.Y < top || l.Y > bottom)
                    continue;
                int lx = (int)MathF.Floor(l.X), ly = (int)MathF.Floor(-l.Y);
                if (lx < minLx) minLx = lx;
                if (lx > maxLx) maxLx = lx;
                if (ly < minLy) minLy = ly;
                if (ly > maxLy) maxLy = ly;
            }
            if (minLx > maxLx)
                return true;
            int bx0 = Math.Max(core.Left - pad, minLx - pad);
            int bx1 = Math.Min(core.Right - 1 + pad, maxLx + pad);
            int by0 = Math.Max(core.Top - pad, minLy - pad);
            int by1 = Math.Min(core.Bottom - 1 + pad, maxLy + pad);
            int minCx = FloorDiv(bx0, ChunkWidth), maxCx = FloorDiv(bx1, ChunkWidth);
            int minBy = FloorDiv(by0, ChunkHeight), maxBy = FloorDiv(by1, ChunkHeight);
            for (int by = minBy; by <= maxBy; by++)
                for (int cx = minCx; cx <= maxCx; cx++)
                    if (_chunks.TryGetValue((cx, by), out Chunk c) && !c.Core.IsEmpty && c.SolidBits == null)
                        return false;
            return true;
        }

        private void WaitLightTasks()
        {
            if (_heldLightTask != null)
            {
                try { _heldLightTask.Wait(); } catch (AggregateException) { }
                _heldLightTask = null;
            }
            if (_livePlacedTask != null)
            {
                try { _livePlacedTask.Wait(); } catch (AggregateException) { }
                _livePlacedTask = null;
            }
            _heldResults.Clear();
            _heldJobs.Clear();
            _recolorPool.Clear();
            _heldLightField = null;
            _livePlacedField = null;
            _heldBuiltOn = false;
            _heldDirty = false;
            _livePlacedDirty = false;
            _placedBuiltHash = 0;
            _heldSolidBounds = Rectangle.Empty;
            _placedSolidBounds = Rectangle.Empty;
            CaveLight3D.ResetLiveFields();
        }

        private void ApplyHeldResults(GraphicsDevice gd)
        {
            if (_heldLightTask == null || !_heldLightTask.IsCompleted)
                return;
            Task done = _heldLightTask;
            _heldLightTask = null;
            done.GetAwaiter().GetResult();

            _heldFieldVersion++;
            CaveLight3D.SetLiveHeldField(_heldLightField);
            foreach (var res in _heldResults)
            {
                Chunk chunk = res.Chunk;
                if (chunk.Evicted || chunk.MeshSerial != res.Serial || chunk.VertexCount != res.VertexCount)
                {
                    if (res.Vertices != null)
                        _recolorPool.Push(res.Vertices);
                    if (!chunk.Evicted && chunk.HasMesh && chunk.HeldFieldVersion != _heldFieldVersion)
                        _heldDirty = true;
                    continue;
                }
                if (gd == null)
                {
                    chunk.CpuVertices = res.Vertices.AsSpan(0, res.VertexCount).ToArray();
                }
                else
                {
                    if (chunk.Buffer is DynamicVertexBuffer dyn && !dyn.IsDisposed && res.VertexCount > 0)
                        dyn.SetData(res.Vertices, 0, res.VertexCount, SetDataOptions.Discard);
                    else if (chunk.Buffer != null && !chunk.Buffer.IsDisposed && res.VertexCount > 0)
                        chunk.Buffer.SetData(res.Vertices, 0, res.VertexCount);
                }
                chunk.HadHeldLight = res.AnyHit;
                chunk.HeldFieldVersion = _heldFieldVersion;
                if (chunk.Floor.Length > 0)
                    res.Vertices.AsSpan(chunk.FloorStart, chunk.Floor.Length).CopyTo(chunk.Floor);
                if (chunk.Parts.Length > 0 && res.Vertices != null)
                {
                    Array.Clear(chunk.Live);
                    foreach (var part in chunk.Parts)
                    {
                        var ranges = Array.FindAll(chunk.Ranges, r => r.Layer == part.Layer);
                        if (ranges.Length > 0)
                        {
                            int len = ranges[^1].Start + ranges[^1].Count - ranges[0].Start;
                            chunk.Rest[(int)part.Layer] = res.Vertices.AsSpan(ranges[0].Start, len).ToArray();
                        }
                    }
                }
                if (res.Vertices != null)
                    _recolorPool.Push(res.Vertices);
            }
            _heldResults.Clear();
        }

        private void ApplyLivePlacedResult()
        {
            if (_livePlacedTask == null || !_livePlacedTask.IsCompleted)
                return;
            Task done = _livePlacedTask;
            _livePlacedTask = null;
            done.GetAwaiter().GetResult();
            CaveLight3D.SetLivePlacedField(_livePlacedField);
        }

        private void UpdateDynamicLights(GraphicsDevice gd, int px, int py, int depth, bool underground,
            bool holdingLight, Vector3 lightOrigin, int lightSettingsVersion)
        {
            ApplyHeldResults(gd);
            ApplyLivePlacedResult();

            // 1. Live placed-torch 3D BFS for entities, water, waterfalls, mounts, and hands.
            int placedHash = _placedTorchLights.Count;
            for (int i = 0; i < _placedTorchLights.Count; i++)
            {
                Vector3 p = _placedTorchLights[i];
                placedHash = unchecked(placedHash * 397 ^ (int)MathF.Floor(p.X) * 73856093
                    ^ (int)MathF.Floor(p.Y) * 19349663 ^ (int)MathF.Floor(p.Z) * 83492791);
            }
            bool needPlaced = placedHash != _placedBuiltHash
                || (_placedTorchLights.Count > 0 && (
                    _placedSolidVersion != _placedBuiltSolidVersion
                    || lightSettingsVersion != _placedBuiltSettingsVersion
                    || Math.Abs(px - _placedBuiltPx) >= 16 || Math.Abs(py - _placedBuiltPy) >= 16));
            if (needPlaced)
                _livePlacedDirty = true;
            if (_livePlacedDirty && _livePlacedTask == null)
            {
                _livePlacedDirty = false;
                _placedBuiltHash = placedHash;
                _placedBuiltSolidVersion = _placedSolidVersion;
                _placedBuiltSettingsVersion = lightSettingsVersion;
                _placedBuiltPx = px;
                _placedBuiltPy = py;
                if (_placedTorchLights.Count == 0)
                {
                    _placedSolidBounds = Rectangle.Empty;
                    _livePlacedField = null;
                    CaveLight3D.SetLivePlacedField(null);
                }
                else
                {
                    CaveLight3D.WarmParams wp = CaveLight3D.CurrentWarm;
                    int reach = (int)MathF.Ceiling(wp.Radius) + 2;
                    int half = Math.Max(48, reach + 16);
                    int x0 = px - half, x1 = px + half, y0 = py - half, y1 = py + half;
                    _placedSolidBounds = new Rectangle(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
                    var solids = SnapshotSolids(x0, y0, x1, y1, depth);
                    var sources = _placedTorchLights.ToArray();
                    _livePlacedTask = Task.Run(() =>
                    {
                        _livePlacedField = VoxelLight3D.Propagate(solids, x0, y0, 0, x1, y1, depth - 1,
                            sources, in wp, isHeld: false, copyOutput: true);
                    });
                }
            }

            // 2. Held-torch 3D BFS + fast vertex-color recolor (no chunk geometry rebuilds).
            bool allowHeld = underground || !Main.dayTime;
            bool wantHeld = allowHeld && holdingLight;
            CaveLight3D.WarmParams hwp = CaveLight3D.CurrentWarm;
            int r = (int)MathF.Ceiling(hwp.Radius) + 1;
            int ox = (int)MathF.Floor(lightOrigin.X);
            int oy = (int)MathF.Floor(-lightOrigin.Y);
            int oz = (int)MathF.Floor(lightOrigin.Z);
            Rectangle reachRect = wantHeld ? new Rectangle(ox - r, oy - r, r * 2 + 1, r * 2 + 1) : Rectangle.Empty;

            bool needHeld = wantHeld != _heldBuiltOn
                || (wantHeld && (
                    Vector3.DistanceSquared(lightOrigin, _heldBuiltOrigin) >= 9f
                    || _heldSolidVersion != _heldBuiltSolidVersion
                    || lightSettingsVersion != _heldBuiltSettingsVersion));
            if (needHeld)
                _heldDirty = true;
            if (_heldDirty && _heldLightTask == null)
            {
                _heldDirty = false;
                _heldBuiltOn = wantHeld;
                _heldBuiltOrigin = lightOrigin;
                _heldBuiltSolidVersion = _heldSolidVersion;
                _heldBuiltSettingsVersion = lightSettingsVersion;
                _heldSolidBounds = reachRect;

                _heldJobs.Clear();
                foreach (Chunk chunk in _chunks.Values)
                {
                    if (!chunk.HasMesh || chunk.StaticColors == null || chunk.VertexCount == 0)
                        continue;
                    if (chunk.HadHeldLight || (wantHeld && chunk.Core.Intersects(reachRect)))
                        _heldJobs.Add(new HeldRecolorJob(chunk));
                }

                if (!wantHeld && _heldJobs.Count == 0)
                {
                    _heldLightField = null;
                    _heldFieldVersion++;
                    CaveLight3D.SetLiveHeldField(null);
                    return;
                }

                var solids = wantHeld ? SnapshotSolids(ox - r, oy - r, ox + r, oy + r, depth) : null;
                var jobs = _heldJobs.ToArray();
                _heldResults.Clear();
                Vector3 originCopy = lightOrigin;
                _heldLightTask = Task.Run(() =>
                {
                    VoxelLight3D.LightField field = null;
                    if (wantHeld)
                    {
                        ReadOnlySpan<Vector3> single = stackalloc Vector3[] { originCopy };
                        field = VoxelLight3D.Propagate(solids, ox - r, oy - r, oz - r, ox + r, oy + r, oz + r,
                            single, in hwp, isHeld: true, copyOutput: true);
                    }
                    _heldLightField = field;
                    for (int i = 0; i < jobs.Length; i++)
                    {
                        ref readonly HeldRecolorJob job = ref jobs[i];
                        bool overlaps = field != null && field.Overlaps(job.Core);
                        if (!overlaps && !job.WasLit)
                            continue;
                        VertexPositionColorTexture[] dst = null;
                        while (_recolorPool.Count > 0)
                        {
                            var candidate = _recolorPool.Pop();
                            if (candidate.Length >= job.VertexCount)
                            {
                                dst = candidate;
                                break;
                            }
                        }
                        dst ??= new VertexPositionColorTexture[job.VertexCount];
                        bool anyHit = VoxelLight3D.RecolorVertices(job.SrcVerts, job.StaticColors,
                            job.LightScales, job.TriCells, job.VertexCount, job.Core, field, dst);
                        _heldResults.Add(new HeldRecolorResult(job.Chunk, job.Serial, dst, job.VertexCount, anyHit));
                    }
                });
            }
        }
    }
}
