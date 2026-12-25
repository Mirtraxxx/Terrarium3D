using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.GameContent.Drawing;
using Terraria.ID;
using Terraria.ModLoader;

namespace Terrarium3D
{
    /// <summary>
    /// FNA 3D renderer for the Terrarium3D voxel bubble.
    /// Tile (tx, ty, z) occupies [tx, tx+1] x [-(ty+1), -ty] x [z, z+1] (+Y up).
    /// Quads are wound so (p1-p0) x (p2-p0) points inward, i.e. vertices are
    /// clockwise when viewed from outside, which is what
    /// RasterizerState.CullCounterClockwise keeps.
    /// </summary>
    public sealed partial class Renderer3D : IDisposable
    {
        private const float GlassTileRepeat = 8f; // glass texture covers 8 tiles
        // Long-range view: 360 tiles wide, 224 tall. X-strip chunks keep
        // distant terrain cached while only entering chunks are built.
        private const int ViewRadiusX = 180;
        private const int ViewRadiusY = 112;
        private const int ChunkWidth = 16;
        private const int ChunkHeight = 32;
        // Voxel grids carry one extra tile per side for face exposure and AO.
        internal const int GridWidth = ChunkWidth + 2;
        private const int GridHeight = ChunkHeight + 2;
        // Outdoor daylight goes this many tiles into blocks from open air. Its grid
        // carries that many extra tiles per side.
        private const int SunReach = 4;
        private const int SunWidth = ChunkWidth + 2 * SunReach;
        private const int SunHeight = ChunkHeight + 2 * SunReach;
        private const byte Unlit = SunReach + 1, Walled = 128, Closed = byte.MaxValue;
        private const int PointSize = 2 * SunReach + 1; // the same grid around a single tile
        private const int MaxWaterDepth = 32;           // deeper water is below the light floor anyway
        // Main-thread time per frame for reading tiles, emitting props and uploading.
        private const double StreamBudgetMs = 3;
        private const double HoleBudgetMs = 12; // while terrain near the player has no mesh yet
        private const int UrgentRange = 32;     // edits this close to the player show in the same frame
        private static readonly int MaxJobs = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);

        internal enum Layer : byte
        {
            Opaque, GrassTop, Models,           // BasicEffect
            BiomeBack, BiomeFront,              // BasicEffect, wrapped and two-sided
            BiomeBlendBack, BiomeBlendFront,    // BasicEffect, alpha-blended biome transition overlay
            WallBack, WallFront, Prop, Trunk, TreeTop, // AlphaTestEffect
            Web,                                // AlphaTestEffect, see-through
            Floor,                              // the same, seen from above only
            Count
        }

        internal readonly record struct DrawRange(Layer Layer, ushort Type, Texture2D Texture, int Start, int Count);

        private enum PartKind { Lid, Trunk, Crown }
        internal sealed class MovingPart
        {
            public Layer Layer;
            public bool Lid;
            public int X, Y, Z, Start, Count, Sign; // Start is relative to Bucket, after Pack to the layer
            public List<VertexPositionColorTexture> Bucket;
            public float Angle;
            public Vector3 Pivot;
        }

        private static void Capture(ChunkMesh chunk, List<VertexPositionColorTexture> mesh,
            int start, PartKind kind, int x, int y, Vector3 pivot = default, int sign = 0, int z = 0)
        {
            if (start == mesh.Count) return;
            chunk.Parts.Add(new MovingPart
            {
                X = x, Y = y, Z = z, Lid = kind == PartKind.Lid, Start = start, Count = mesh.Count - start, Bucket = mesh,
                Layer = kind switch { PartKind.Trunk => Layer.Trunk, PartKind.Crown => Layer.TreeTop, _ => Layer.Models },
                Pivot = pivot, Sign = sign
            });
        }

        // Keep lid progress across chunk replacements caused by lighting and tile edits.
        private readonly Dictionary<(int X, int Y, int Z), float> _lidAngles = new();
        private ulong _animationTick;
        private bool _partsMoving;
        private void AnimateProps()
        {
            int index = Main.LocalPlayer.chest;
            bool hasOpen = (uint)index < Main.chest.Length && Main.chest[index] != null;
            float step = Math.Min(1f, (Main.GameUpdateCount - _animationTick) / 13f);
            _animationTick = Main.GameUpdateCount;
            float timer = SandboxHooks.TreeShakeTimer;
            float wobble = MathF.Sin(timer * 74f) * Math.Clamp(timer * 4f, 0f, 1f) * 0.14f;
            if (!hasOpen && _lidAngles.Count == 0 && wobble == 0f && !_partsMoving)
                return;
            _partsMoving = false;
            foreach (var chunk in _chunks.Values)
            {
                bool moving = false;
                foreach (var part in chunk.Parts)
                {
                    float target = part.Lid
                        ? (hasOpen && Chest3D.IsOpenAt(part.X, part.Y, part.Z) ? 1f : 0f)
                        : (part.X == SandboxHooks.ShakingTreeTx && part.X >= 0 ? wobble : 0f);
                    if (part.Lid)
                    {
                        var key = (part.X, part.Y, part.Z);
                        _lidAngles.TryGetValue(key, out float previous);
                        target = previous + Math.Clamp(target - previous, -step, step);
                        if (target > 0) _lidAngles[key] = target;
                        else if (previous > 0) _lidAngles.Remove(key);
                    }
                    moving |= target != 0;
                    if (target == part.Angle) continue;
                    part.Angle = target;
                    var rest = chunk.Rest[(int)part.Layer];
                    var vertices = chunk.Live[(int)part.Layer] ??= (VertexPositionColorTexture[])rest.Clone();
                    Matrix transform = part.Lid
                        ? Matrix.CreateTranslation(-part.Pivot)
                            * Matrix.CreateRotationX(-part.Sign * MathHelper.ToRadians(58f)
                                * MathHelper.SmoothStep(0, 1, part.Angle))
                            * Matrix.CreateTranslation(part.Pivot)
                        : Matrix.CreateTranslation(target, 0, target * 0.35f);
                    for (int i = part.Start; i < part.Start + part.Count; i++)
                        vertices[i].Position = Vector3.Transform(rest[i].Position, transform);
                }
                _partsMoving |= moving;
                if (!moving)
                    Array.Clear(chunk.Live); // back at rest: the static buffer is right again
            }
        }

        // One cached piece of the world: its voxels, what is stale, and the mesh on screen.
        internal sealed class Chunk
        {
            public int ChunkX, YBand;
            public Rectangle Core, Padded;  // tiles
            public ushort[] Grid;           // World3D.FillVoxels cells for Padded
            public ulong[] SolidBits;       // 1-bit per voxel in Core for 3D light occlusion
            public bool SolidsDirty;
            public readonly uint[] TileMarks = new uint[GridWidth * GridHeight]; // Main.tile when Grid was read
            public Rectangle Stale;         // part of Grid to read again
            public Rectangle Urgent;
            public bool NeedsMesh = true, HasMesh, Evicted;
            public bool RelightAfterEdit;
            public bool HadHeldLight;
            public int HeldFieldVersion;
            // The layer each tree, plant and object of the core was last drawn on.
            public readonly List<(int Tx, int Ty, ushort Type, float Z)> Props = new();
            public ChunkMesh Job;

            // On screen. Kept until the replacement is uploaded.
            public int MeshSerial;
            public bool IsDistant;
            public VertexBuffer Buffer;
            public VertexPositionColorTexture[] CpuVertices; // only without a GraphicsDevice
            public VertexPositionColorTexture[] BaseVertices;
            public Color[] StaticColors;
            public Color[] LightScales;
            public uint[] TriCells;
            public int VertexCount;
            public DrawRange[] Ranges = Array.Empty<DrawRange>();
            public MovingPart[] Parts = Array.Empty<MovingPart>();
            public readonly VertexPositionColorTexture[][] Rest = new VertexPositionColorTexture[(int)Layer.Count][];
            public readonly VertexPositionColorTexture[][] Live = new VertexPositionColorTexture[(int)Layer.Count][];
            public BoundingBox Bounds;
            public Texture2D BiomeBg; // the UVs were computed for this
        }

        // Everything one mesh build reads and writes. The main thread fills it (tiles,
        // light, props); a worker then adds the voxel faces without touching the game.
        internal sealed partial class ChunkMesh
        {
            public Chunk Owner;
            public int Serial;
            public Task Task;
            public bool IsDistant;
            public Texture2D BiomeBg;
            public UndergroundBackgroundStyle UndergroundBg;
            public BiomeBackground3D.UndergroundSlice BiomeSlice;
            public int SurfaceY;

            public Rectangle Core, Padded;
            public int Depth;
            public int SealedTy;  // rows from here down never show the outer z faces
            public readonly byte[] SunSteps = new byte[SunWidth * SunHeight]; // see ReadSunSteps
            public readonly byte[] SunWater = new byte[SunWidth * SunHeight];
            public ushort[] Grid = Array.Empty<ushort>();
            public byte[] Occluders = Array.Empty<byte>();
            public readonly Color[] TileLight = new Color[GridWidth * GridHeight];
            public short[] SkyRow = Array.Empty<short>(); // per core column and layer, see Relief3D
            public readonly int[] HomeCell = new int[GridWidth * GridHeight]; // vanilla tile type + 1
            public readonly short[] HomeFrameY = new short[GridWidth * GridHeight];
            public readonly byte[] HomeLayer = new byte[GridWidth * GridHeight]; // World3D.Home(tx, ty)
            public readonly byte[] HomeShape = new byte[GridWidth * GridHeight]; // bits 0..2: shape (0..5), bit 7: actuated
            public readonly HashSet<long> ActuatedOffHome = new();
            public Color Daylight;
            public GrassStyle GrassLook;
            public PlatformStyle PlatformLook;
            public float RampDrop;            // 0: square ground
            public byte[] Ramps = Array.Empty<byte>(); // Ramps3D states, laid out like Occluders
            public readonly byte[] Air = new byte[GridWidth * GridHeight]; // the state of a tile's empty cells
            public readonly List<(int At, byte State)> RampMarks = new(); // what the voxels alone do not tell
            // Painted grass of a core column: its paint, top swatch and painted sheet.
            public readonly (byte Color, int Slot, Texture2D Sheet)[] Paint = new (byte, int, Texture2D)[GridWidth * GridHeight];
            public bool HoldingLight;
            public Vector3 LightOrigin;
            public readonly List<Vector3> PlacedLights = new();
            public VoxelLight3D.SolidWindow SolidWindow;
            public Rectangle PlacedBounds;
            public int PlacedZ0, PlacedZ1;
            public VoxelLight3D.LightField HeldField;
            public int HeldFieldVersion;
            public bool HadHeldLight;
            public CaveLight3D.WarmParams WarmParams;
            public CellInfo[] Cells; // by grid value; entries in use are complete before the worker starts

            public readonly List<MovingPart> Parts = new();
            public VertexPositionColorTexture[] Vertices = Array.Empty<VertexPositionColorTexture>();
            public Color[] StaticColors = Array.Empty<Color>();
            public Color[] LightScales = Array.Empty<Color>();
            public uint[] TriCells = Array.Empty<uint>();
            public int VertexCount;
            public readonly List<DrawRange> Ranges = new();
            public BoundingBox Bounds;

            internal sealed class BucketData
            {
                public Texture2D Texture;
                public readonly List<VertexPositionColorTexture> Faces = new();
                public readonly List<Color> Scales = new();
                public readonly List<uint> Cells = new();

                public void Clear()
                {
                    Texture = null;
                    Faces.Clear();
                    Scales.Clear();
                    Cells.Clear();
                }

                public void PadTo(int targetVerts)
                {
                    while (Scales.Count < targetVerts)
                        Scales.Add(Color.Transparent);
                    int targetTris = targetVerts / 3;
                    while (Cells.Count < targetTris)
                        Cells.Add(VoxelLight3D.NoCell);
                }

                public void AddQuadMeta(Color s0, Color s1, Color s2, Color s3, uint cell)
                {
                    int prevVerts = Faces.Count - 6;
                    if (Scales.Count < prevVerts)
                        PadTo(prevVerts);
                    Scales.Add(s0); Scales.Add(s1); Scales.Add(s2);
                    Scales.Add(s0); Scales.Add(s2); Scales.Add(s3);
                    Cells.Add(cell);
                    Cells.Add(cell);
                }

                // Same for a quad already in Faces, starting at `startVert`; call in order.
                public void AddQuadMeta(int startVert, Color scale, uint cell)
                {
                    PadTo(startVert);
                    for (int i = 0; i < 6; i++)
                        Scales.Add(scale);
                    Cells.Add(cell);
                    Cells.Add(cell);
                }

                public void AddTriMeta(Color s0, Color s1, Color s2, uint cell)
                {
                    int prevVerts = Faces.Count - 3;
                    if (Scales.Count < prevVerts)
                        PadTo(prevVerts);
                    Scales.Add(s0); Scales.Add(s1); Scales.Add(s2);
                    Cells.Add(cell);
                }

                public void TagUniform(int startVert, Color scale, uint cell)
                {
                    if (Scales.Count < startVert)
                        PadTo(startVert);
                    int count = Faces.Count - startVert;
                    for (int i = 0; i < count; i++)
                        Scales.Add(scale);
                    int tris = count / 3;
                    for (int i = 0; i < tris; i++)
                        Cells.Add(cell);
                }
            }

            private readonly SortedDictionary<long, BucketData> _buckets = new();
            private readonly Stack<BucketData> _spare = new();

            // `sheet` separates textures that share a tile type (tree crowns and
            // branches, painted grass).
            public BucketData BucketInfo(Layer layer, ushort type = 0, Texture2D texture = null, int sheet = 0)
            {
                long key = (long)layer << 32 | (long)sheet << 16 | type;
                if (!_buckets.TryGetValue(key, out var bucket))
                {
                    bucket = _spare.Count > 0 ? _spare.Pop() : new BucketData();
                    bucket.Texture = texture;
                    _buckets[key] = bucket;
                }
                return bucket;
            }

            public BucketData PropBucketInfo(ushort type)
                => BucketInfo(World3D.IsTree(type) ? Layer.Trunk : Layer.Prop, type);

            public List<VertexPositionColorTexture> Bucket(Layer layer, ushort type = 0, Texture2D texture = null, int sheet = 0)
                => BucketInfo(layer, type, texture, sheet).Faces;

            public List<VertexPositionColorTexture> PropBucket(ushort type)
                => PropBucketInfo(type).Faces;

            // Applies occluded placed-torch light to all tagged EmitColumn buckets (walls, props,
            // doors, models, tracks, ropes, trees) on the worker thread before voxel meshing.
            public void ApplyFieldToBuckets(VoxelLight3D.LightField field)
            {
                if (field == null || !field.HasAnyLight)
                    return;
                bool legacy = field.Params.LegacyAdditive;
                foreach (var bucket in _buckets.Values)
                {
                    int triCount = Math.Min(bucket.Cells.Count, bucket.Faces.Count / 3);
                    if (triCount == 0 || bucket.Scales.Count < triCount * 3)
                        continue;
                    var faces = bucket.Faces;
                    var scales = bucket.Scales;
                    var cells = bucket.Cells;
                    for (int tri = 0; tri < triCount; tri++)
                    {
                        uint packed = cells[tri];
                        if (packed == VoxelLight3D.NoCell)
                            continue;
                        VoxelLight3D.UnpackCell(packed, Core.Left, Core.Top, out int tx, out int ty, out int z);
                        float w = field.SampleWeight(tx, ty, z);
                        if (w <= 0f)
                            continue;
                        Vector3 warmRgb = field.WarmRgb(w);
                        int v0 = tri * 3;
                        for (int k = 0; k < 3; k++)
                        {
                            int vi = v0 + k;
                            Color scale = scales[vi];
                            if (scale.R == 0 && scale.G == 0 && scale.B == 0)
                                continue;
                            VertexPositionColorTexture v = faces[vi];
                            Vector3 bv = v.Color.ToVector3();
                            Vector3 sv = scale.ToVector3();
                            Vector3 rgb = legacy ? bv + warmRgb * sv : Vector3.Max(bv, warmRgb * sv);
                            v.Color = new Color(rgb.X, rgb.Y, rgb.Z, v.Color.A * (1f / 255f));
                            faces[vi] = v;
                        }
                    }
                }
            }

            public void Clear()
            {
                foreach (var bucket in _buckets.Values)
                {
                    bucket.Clear();
                    _spare.Push(bucket);
                }
                _buckets.Clear();
                Parts.Clear();
                PlacedLights.Clear();
                SolidWindow = null;
                HeldField = null;
                HadHeldLight = false;
                ActuatedOffHome.Clear();
                Ranges.Clear();
                VertexCount = 0;
                Owner = null;
                Task = null;
                BiomeBg = null;
            }

            // Lays every bucket out in one array, ordered by layer.
            public void Pack()
            {
                foreach (var bucket in _buckets.Values)
                    VertexCount += bucket.Faces.Count;
                if (Vertices.Length < VertexCount)
                    Vertices = new VertexPositionColorTexture[VertexCount + VertexCount / 4];
                bool keepMeta = !IsDistant && VertexCount > 0;
                int triTotal = VertexCount / 3;
                if (keepMeta)
                {
                    if (StaticColors.Length < VertexCount)
                        StaticColors = new Color[VertexCount + VertexCount / 4];
                    if (LightScales.Length < VertexCount)
                        LightScales = new Color[VertexCount + VertexCount / 4];
                    if (TriCells.Length < triTotal)
                        TriCells = new uint[triTotal + triTotal / 4];
                }
                int start = 0, layerStart = 0, layer = -1;
                foreach (var (key, bucket) in _buckets)
                {
                    int count = bucket.Faces.Count;
                    if (count == 0)
                        continue;
                    if (layer != (int)(key >> 32))
                        (layer, layerStart) = ((int)(key >> 32), start);
                    foreach (var part in Parts)
                        if (part.Bucket == bucket.Faces)
                        {
                            part.Start += start - layerStart;
                            part.Bucket = null;
                        }
                    bucket.Faces.CopyTo(Vertices, start);
                    if (keepMeta)
                    {
                        for (int i = 0; i < count; i++)
                            StaticColors[start + i] = Vertices[start + i].Color;
                        int scaled = Math.Min(bucket.Scales.Count, count);
                        if (scaled > 0)
                            bucket.Scales.CopyTo(0, LightScales, start, scaled);
                        if (scaled < count)
                            Array.Fill(LightScales, Color.Transparent, start + scaled, count - scaled);
                        int triStart = start / 3, tris = count / 3;
                        int celled = Math.Min(bucket.Cells.Count, tris);
                        if (celled > 0)
                            bucket.Cells.CopyTo(0, TriCells, triStart, celled);
                        if (celled < tris)
                            Array.Fill(TriCells, VoxelLight3D.NoCell, triStart + celled, tris - celled);
                    }
                    Ranges.Add(new DrawRange((Layer)(key >> 32), (ushort)key, bucket.Texture, start, count));
                    start += count;
                }
                Vector3 min = new(float.MaxValue), max = new(float.MinValue);
                for (int i = 0; i < VertexCount; i++)
                {
                    Vector3 p = Vertices[i].Position;
                    min = Vector3.Min(min, p);
                    max = Vector3.Max(max, p);
                }
                // Swinging lids and shaking trees leave their rest position.
                Vector3 slack = Parts.Count > 0 ? new Vector3(1.5f) : Vector3.Zero;
                Bounds = new BoundingBox(min - slack, max + slack);
            }
        }

        [Flags]
        internal enum CellFlags : byte
        {
            Occluder = 1, Solid = 2, Platform = 4, Cube = 8, Spikes = 16, Grass = 32, Cutout = 64, Clutter = 128
        }

        // What the mesher needs to know about one tile type.
        internal struct CellInfo
        {
            public CellFlags Flags;
            public bool Known, NoTexture, Mowed;
            public Texture2D Texture;
            public int Width, Height;
            public UVRect Rect, SideRect; // SideRect: the sides of grass drawn as Stripes
            public byte Occ;    // what a neighbour asks of it: hides faces (1), GrassTop3D's bits
            public int TopSlot; // grass: its slot in the GrassTops atlas
        }

        private readonly List<Chunk> _visibleChunks = new();
        private readonly Dictionary<(int ChunkX, int YBand), Chunk> _chunks = new();
        internal IReadOnlyCollection<Chunk> Chunks => _chunks.Values;
        private readonly List<Chunk> _work = new();
        private readonly List<ChunkMesh> _jobs = new();
        private readonly Stack<ChunkMesh> _idleMeshes = new();
        private readonly Stack<ushort[]> _idleGrids = new();
        private ushort[] _fill = Array.Empty<ushort>();
        private double _fillMsPerTile = 0.01;
        private int _meshSerial;
        private CellInfo[] _cells = Array.Empty<CellInfo>();
        private readonly BoundingFrustum _frustum = new(Matrix.Identity);
        private readonly Dictionary<ushort, Texture2D> _tileTextures = new Dictionary<ushort, Texture2D>();

        private bool _holdingLight;
        private Vector3 _lightOrigin;
        private readonly List<Vector3> _placedTorchLights = new();
        private readonly List<Vector3> _prevPlacedTorchLights = new();
        private readonly List<Vector3> _chunkLights = new();
        private int _lastLightSettingsVersion;
        private BasicEffect _effect;
        private AlphaTestEffect _propEffect;
        private Texture2D _whiteTexture;
        private Texture2D _glassTexture;
        internal readonly GrassTop3D GrassTops = new();
        internal readonly PropModels3D PropModels = new();
        internal Func<GrassStyle> WantedGrass = () => TerrariumConfig.Instance?.GrassStyle ?? GrassStyle.Skin;
        internal Func<BackgroundStyle> WantedSurfaceBackground = () => TerrariumConfig.Instance?.BackgroundMode ?? BackgroundStyle.TerracedBiomeRidges;
        internal Func<UndergroundBackgroundStyle> WantedUndergroundBackground = () => TerrariumConfig.Instance?.UndergroundBackgroundMode ?? UndergroundBackgroundStyle.ReliefRock;
        internal readonly BiomeBackground3D BiomeBackground = new();
        internal readonly Ridge3D Ridge = new();
        private UndergroundBackgroundStyle _lastUndergroundBg = UndergroundBackgroundStyle.ReliefRock;
        internal Func<WebStyle> WantedWebs = () => TerrariumConfig.Instance?.WebStyle ?? WebStyle.Tuft;
        private WebStyle _webStyle;
        internal Func<GroundShape> WantedGround = () => Ramps3D.Wanted();
        private GroundShape _groundShape;
        internal Func<PlatformStyle> WantedPlatforms = () => PlatformStyle.Today;
        private PlatformStyle _platformStyle;
        internal float PlatformFade = 1f; // 1: whole, lower while the player goes through one
        private Texture2D _webTexture;
        private readonly HashSet<(Chunk Chunk, ushort Type, byte Paint)> _awaitingPaint = new();
        private Texture2D _biomeBg;
        private VertexPositionColorTexture[] _skyDomeVerts;
        private Color _skyTint;
        private bool _skyDay;
        private Color _skyHorizon;
        private VertexPositionColorTexture[] _starVerts;

        private int _lastVersion = -1, _lastUrgent = -1;
        private readonly List<World3D.EditRegion> _edits = new();
        private readonly HashSet<(int, int)> _overrideColumns = new(); // may hold 3D-placed props
        private int _lastDepth;
        private Color _lastDaylight;
        private int _lastRoomDepth;
        private bool _underground;
        internal readonly HorizonLod3D Horizon = new();
        internal bool HorizonEnabled = true;
        private ulong _refreshLightAt;
        private float PropFloor => _underground ? CaveLight3D.OldBlockFloor : 0.35f;
        internal static float WallZ => World3D.Depth - 0.04f;

        public void Draw(GraphicsDevice gd, Player3D player, Raycast3D.HitResult? target)
        {
            if (gd == null || player == null)
                return;

            int depth = World3D.Depth;
            if (depth <= 0)
                return;
            EnsureTextures(gd);
            EnsureEffect(gd);
            CameraMode camMode = TerrariumSystem.CurrentCameraMode;
            bool diorama = camMode == CameraMode.Diorama25D;
            bool thirdPerson = camMode == CameraMode.ThirdPersonBehind;
            RebuildIfNeeded(gd, player);
            GrassTops.Upload(gd);

            Vector3 eye = player.Position + new Vector3(0f, Player3D.EyeHeight, 0f);
            Vector3 forward = new Vector3(
                -MathF.Sin(player.Yaw) * MathF.Cos(player.Pitch),
                MathF.Sin(player.Pitch),
                -MathF.Cos(player.Yaw) * MathF.Cos(player.Pitch));
            if (forward.LengthSquared() < 1e-12f)
                forward = new Vector3(0f, 0f, -1f);
            else
                forward.Normalize();

            if (thirdPerson)
            {
                TerrariumSystem.GetChaseCamera(player, out eye, out forward);
                if (forward.LengthSquared() < 1e-12f)
                    forward = new Vector3(0f, 0f, -1f);
                else
                    forward.Normalize();
            }
            else if (diorama)
            {
                TerrariumSystem.GetDioramaCamera(player, out eye, out forward);
            }

            BlendState savedBlend = gd.BlendState;
            DepthStencilState savedDepth = gd.DepthStencilState;
            RasterizerState savedRasterizer = gd.RasterizerState;
            SamplerState savedSampler = gd.SamplerStates[0];

            try
            {
                gd.SetVertexBuffer(null);
                _effect.World = Matrix.Identity;
                float fov = thirdPerson ? 66f : diorama ? 56f
                    : Math.Clamp(TerrariumConfig.Instance?.FieldOfView ?? 75f, 60f, 100f);
                bool firstPerson = !thirdPerson && !diorama;
                FirstPerson3D.Frame(player, eye);
                if (firstPerson)
                    fov = FirstPerson3D.FieldOfView(fov);
                Danger3D.SetCamera(eye, forward, fov, gd.Viewport.AspectRatio, player.Velocity, firstPerson);
                _effect.Projection = Matrix.CreatePerspectiveFieldOfView(
                    MathHelper.ToRadians(fov), gd.Viewport.AspectRatio, 0.1f, _underground ? 720f : 1200f);
                _effect.View = firstPerson
                    ? FirstPerson3D.View(eye, forward, target is { } aimed
                        ? Vector3.Distance(eye, new Vector3(aimed.Tx + 0.5f, -aimed.Ty - 0.5f, aimed.Z + 0.5f)) : 8f)
                    : Matrix.CreateLookAt(eye, eye + forward, Vector3.Up);
                FloatingHud3D.SetCamera(eye, _effect.View, _effect.Projection);

                // TerrariumSystem already drew the static real biome
                // background; clear only depth so it stays behind the glass.
                GetBiomeColors(out _, out Color fogColor, out _);
                gd.Clear(ClearOptions.DepthBuffer, Color.Transparent, 1f, 0);
                BackgroundStyle surfBgMode = WantedSurfaceBackground();
                UndergroundBackgroundStyle ugBgMode = WantedUndergroundBackground();
                if (!_underground)
                {
                    if (surfBgMode == BackgroundStyle.TerracedBiomeRidges)
                        BiomeBackground.UpdateSurface((int)MathF.Floor(player.Position.X), depth);
                    DrawSkyDome(gd, eye, player.Position.X, diorama);
                }
                else if (ugBgMode != UndergroundBackgroundStyle.Today)
                {
                    BiomeBackground.UpdateUnderground((int)MathF.Floor(player.Position.X), (int)MathF.Floor(-player.Position.Y));
                }

                // Surface fog follows contiguous committed pages during streaming.
                // Caves: fog distance and tone follow CaveLight3D settings.
                // Hell: volcanic dark-red fog pushed further out so the wide
                // cavern reads as vast instead of pitch black.
                bool inHell = Main.LocalPlayer?.ZoneUnderworldHeight == true;
                float fogStart, fogEnd;
                Vector3 fogVec;
                if (_underground && !inHell)
                {
                    CaveLight3D.UndergroundFog(out fogStart, out fogEnd, out fogVec);
                    BiomeBackground.GetUndergroundFog(ugBgMode, eye, forward, inHell, ref fogStart, ref fogEnd, ref fogVec);
                }
                else
                {
                    fogEnd = inHell ? 125f : Horizon.FogEnd;
                    fogStart = inHell ? 52f : fogEnd * (550f / 850f);
                    fogVec = fogColor.ToVector3();
                }
                FirstPerson3D.LiquidFog(ref fogStart, ref fogEnd, ref fogVec, _underground);

                _visibleChunks.Clear();
                _frustum.Matrix = _effect.View * _effect.Projection;
                foreach (Chunk chunk in _chunks.Values)
                    if (chunk.Buffer != null
                        && _frustum.Intersects(chunk.Bounds))
                        _visibleChunks.Add(chunk);
                AnimateProps();
                // Opaque tile buckets, per chunk.
                gd.BlendState = BlendState.Opaque;
                gd.DepthStencilState = DepthStencilState.Default;
                gd.RasterizerState = RasterizerState.CullCounterClockwise;
                gd.SamplerStates[0] = SamplerState.PointClamp;
                _effect.FogEnabled = true;
                _effect.FogStart = fogStart;
                _effect.FogEnd = fogEnd;
                _effect.FogColor = fogVec;

                if (!_underground && !inHell)
                {
                    Liquid3D.Prepare(player, diorama, false);
                    Horizon.Draw(gd, _effect, _frustum);
                    if (surfBgMode == BackgroundStyle.TerracedBiomeRidges)
                    {
                        Ridge.Draw(gd, _effect, _whiteTexture, _frustum, GrassTops,
                            type => TryGetTileTextureCached(type, out Texture2D sheet) ? sheet : null, SurfaceDaylight());
                    }
                }
                DrawLayers(gd, _effect, Layer.Opaque, Layer.Models);
                // Biome picture walls: wrapped UVs, visible from both sides.
                gd.SamplerStates[0] = SamplerState.PointWrap;
                gd.RasterizerState = RasterizerState.CullNone;
                DrawLayers(gd, _effect, Layer.BiomeBack, Layer.BiomeFront, diorama ? Layer.BiomeFront : null);
                if (ugBgMode == UndergroundBackgroundStyle.ReliefRock)
                {
                    gd.BlendState = BlendState.AlphaBlend;
                    gd.DepthStencilState = DepthStencilState.DepthRead;
                    DrawLayers(gd, _effect, Layer.BiomeBlendBack, Layer.BiomeBlendFront, diorama ? Layer.BiomeBlendFront : null);
                    gd.BlendState = BlendState.Opaque;
                    gd.DepthStencilState = DepthStencilState.Default;
                }
                gd.SamplerStates[0] = SamplerState.PointClamp;
                gd.RasterizerState = RasterizerState.CullCounterClockwise;
                _effect.Texture = _whiteTexture;
                if (Minecart3D.IsRiding)
                    DrawMinecart(gd, player, !thirdPerson && !diorama);

                // Pass-through cutout props (trees, plants, grass, ...).
                // Live entities also need current matrices when the prop mesh is empty.
                {
                    _propEffect.World = Matrix.Identity;
                    _propEffect.Projection = _effect.Projection;
                    _propEffect.View = _effect.View;
                    _propEffect.FogEnabled = true;
                    _propEffect.FogStart = fogStart;
                    _propEffect.FogEnd = fogEnd;
                    _propEffect.FogColor = fogVec;
                    gd.BlendState = BlendState.AlphaBlend;
                    gd.DepthStencilState = DepthStencilState.Default;
                    gd.RasterizerState = RasterizerState.CullNone;
                    gd.SamplerStates[0] = SamplerState.PointClamp;
                    DrawLayers(gd, _propEffect, Layer.WallBack, Layer.TreeTop, diorama ? Layer.WallFront : null);
                }

                DrawMiningCracks(gd);
                DrawFallingBlocks(gd);

                // Live NPCs & enemies as cutout 3D billboards.
                DrawNpcs(gd, player, forward);

                // Live dropped items as bobbing 3D billboards.
                DrawItems(gd, player, forward);

                // Live projectiles as 3D cutout billboards.
                DrawProjectiles(gd, player, forward);

                // The sprite or first-person overlay owns the held weapon. Keep world effects.
                Melee3D.DrawWorldEffects(gd, _effect.View, _effect.Projection, Main.LocalPlayer, player, drawCharacterWeapon: false);

                // 3D magic sparks, bolts, arrows, bullets, throwables, and explosions.
                RangedMagic3D.DrawWorldProjectiles(gd, _effect.View, _effect.Projection);
                WeaponVfx3D.Draw(gd, _effect.View, _effect.Projection, player);
                MobilityVfx3D.Draw(gd, _effect.View, _effect.Projection, player);
                Mount3D.Draw(gd, _effect.View, _effect.Projection, player, !thirdPerson && !diorama, diorama,
                    _effect.FogStart, _effect.FogEnd, _effect.FogColor);
                Grapple3D.Draw(gd, _effect.View, _effect.Projection, player, PropFloor, fogStart, fogEnd, fogVec, _underground);

                // See-through, so after everything solid that may hang or walk behind them.
                int cutoff = _propEffect.ReferenceAlpha;
                _propEffect.ReferenceAlpha = 0;
                gd.BlendState = BlendState.AlphaBlend;
                gd.DepthStencilState = DepthStencilState.DepthRead;
                gd.RasterizerState = RasterizerState.CullNone;
                gd.SamplerStates[0] = SamplerState.PointClamp;
                DrawLayers(gd, _propEffect, Layer.Web, Layer.Web);
                gd.RasterizerState = RasterizerState.CullCounterClockwise;
                gd.DepthStencilState = PlatformFade < 1f ? DepthStencilState.DepthRead : DepthStencilState.Default;
                _propEffect.Alpha = PlatformFade;
                DrawLayers(gd, _propEffect, Layer.Floor, Layer.Floor);
                _propEffect.Alpha = 1f;
                gd.RasterizerState = RasterizerState.CullNone;
                _propEffect.ReferenceAlpha = cutoff;
                gd.DepthStencilState = DepthStencilState.Default;

                // Crystal-clear 3D water, lava, honey, and shimmer volumes.
                if (_underground || inHell) Liquid3D.Prepare(player, diorama, _underground);
                Liquid3D.DrawPrepared(gd, _effect.View, _effect.Projection, player, diorama, _underground, fogStart, fogEnd, fogVec);
                Waterfall3D.Draw(gd, _effect.View, _effect.Projection, player.Position, _underground, fogStart, fogEnd, fogVec);
                Weather3D.Draw(gd, _effect, eye, firstPerson ? eye : player.Position + Vector3.Up * 2f, _underground);

                // Glass walls at z = 0 and z = Depth.
                if (TerrariumConfig.Instance?.ShowGlassWalls == true)
                {
                    _effect.FogEnabled = false;
                    gd.BlendState = BlendState.NonPremultiplied;
                    gd.DepthStencilState = DepthStencilState.DepthRead;
                    gd.RasterizerState = RasterizerState.CullNone;
                    gd.SamplerStates[0] = SamplerState.PointWrap;
                    _effect.Texture = _glassTexture;
                    DrawGlassWalls(gd, player);
                }

                // The drill's outline replaces the single-block wireframe.
                bool outlined = Mount3D.DrawOutline(gd, _effect, _whiteTexture);

                // Yellow wireframe around the targeted voxel (or Smart Cursor placement cell).
                if ((target.HasValue || SmartTools3D.PlaceTarget.HasValue) && !outlined)
                {
                    _effect.FogEnabled = false;
                    gd.BlendState = BlendState.Opaque;
                    gd.DepthStencilState = DepthStencilState.Default;
                    gd.RasterizerState = RasterizerState.CullNone;
                    gd.SamplerStates[0] = SamplerState.PointClamp;
                    _effect.Texture = _whiteTexture;
                    DrawTargetWireframe(gd, target);
                }

                // Over everything: the see-through drill with its rider, or the
                // clamp held in first person.
                if (Mount3D.Ghosted)
                    for (int pass = 0; pass < 2; pass++)
                    {
                        Mount3D.DrawGhost(gd, pass == 1);
                        DrawPlayerSprite(gd, player, Mount3D.Opacity);
                    }
                Mount3D.DrawClamp(gd);
            }
            finally
            {
                gd.SetVertexBuffer(null);
                gd.BlendState = savedBlend;
                gd.DepthStencilState = savedDepth;
                gd.RasterizerState = savedRasterizer;
                gd.SamplerStates[0] = savedSampler;
            }
        }

        // True 3D world-locked sky dome: gradient sphere, stars, sun/moon.
        // World is only a translation to the eye, so the dome rotates with
        // the world under Yaw/Pitch and can never be walked out of.
        private void DrawSkyDome(GraphicsDevice gd, Vector3 eye, float playerX, bool diorama)
        {
            if (_effect == null || _whiteTexture == null)
                return;
            bool day = Main.dayTime;
            Color sky = Weather3D.ViewSky(Main.ColorOfTheSkies);
            // Keyed by both ends of the gradient: weather and events change the horizon alone too.
            Color horizon = SkyHorizon(sky);
            if (_skyDomeVerts == null || _skyTint != sky || _skyHorizon != horizon || _skyDay != day)
            {
                _skyDomeVerts = BuildSkyDome(sky, _skyDomeVerts);
                _skyTint = sky;
                _skyHorizon = horizon;
                _skyDay = day;
            }
            if (_starVerts == null)
                _starVerts = BuildStars();
            gd.BlendState = BlendState.Opaque;
            gd.DepthStencilState = DepthStencilState.None;
            gd.RasterizerState = RasterizerState.CullNone;
            // Under a liquid the dome fades into its colour. BasicEffect fogs by view depth, so a range far
            // longer than the dome keeps the veil the same in the middle of the screen and at its edges.
            const float veilRange = 100000f;
            float veil = FirstPerson3D.SkyVeil;
            _effect.FogEnabled = veil > 0f;
            if (veil > 0f)
            {
                _effect.FogColor = FirstPerson3D.LiquidSight(false).Color;
                _effect.FogStart = -veil * veilRange;
                _effect.FogEnd = _effect.FogStart + veilRange;
            }
            _effect.Texture = _whiteTexture;
            _effect.World = Matrix.CreateTranslation(eye);
            DrawBoxes(gd, _skyDomeVerts, _skyDomeVerts.Length);
            _effect.FogEnabled = false;
            bool clearView = veil <= 0.5f; // sun, clouds and mountains do not show through a liquid
            if (clearView && !day && Weather3D.Cloud < 0.35f)
                DrawBoxes(gd, _starVerts, _starVerts.Length);
            gd.BlendState = BlendState.AlphaBlend;
            gd.SamplerStates[0] = SamplerState.PointClamp;
            if (clearView)
            {
                DrawSunMoon(gd, day);
                Weather3D.DrawOvercast(gd, _effect, sky);
            }
            _effect.World = Matrix.Identity;
            if (clearView)
                DrawSurfaceSky(gd, eye, playerX, diorama);
            gd.BlendState = BlendState.Opaque;
            gd.DepthStencilState = DepthStencilState.Default;
            gd.RasterizerState = RasterizerState.CullCounterClockwise;
            gd.SamplerStates[0] = SamplerState.PointClamp;
        }
        // The blue haze of a clear day gives way to vanilla's sky colour in rain and eclipse.
        private static Color SkyHorizon(Color sky) => Main.dayTime
            ? Color.Lerp(sky, new Color(185, 224, 252), 0.78f * Weather3D.Clearness)
            : Color.Lerp(sky, Weather3D.BloodNight ? new Color(104, 30, 28) : new Color(42, 56, 86), 0.35f);

        private static VertexPositionColorTexture[] BuildSkyDome(Color zenith, VertexPositionColorTexture[] into)
        {
            const int longitudeSegments = 24;
            const int latitudeBands = 10;
            const float radius = 580f;
            Color horizon = SkyHorizon(zenith);
            if (Main.dayTime)
                zenith = Color.Lerp(zenith, new Color(74, 156, 238), 0.65f * Math.Min(zenith.R, zenith.G) / 255f);
            const float phiMax = MathHelper.Pi;
            var verts = into ?? new VertexPositionColorTexture[longitudeSegments * latitudeBands * 6];
            int count = 0;
            Vector3 Point(float phi, float theta)
            {
                float sinPhi = MathF.Sin(phi);
                return new Vector3(
                    radius * sinPhi * MathF.Cos(theta),
                    radius * MathF.Cos(phi),
                    radius * sinPhi * MathF.Sin(theta));
            }
            Color Shade(float phi) => Color.Lerp(horizon, zenith, Math.Clamp(MathF.Cos(phi), 0f, 1f));
            for (int band = 0; band < latitudeBands; band++)
            {
                float phi0 = phiMax * band / latitudeBands;
                float phi1 = phiMax * (band + 1) / latitudeBands;
                Color color0 = Shade(phi0);
                Color color1 = Shade(phi1);
                for (int lon = 0; lon < longitudeSegments; lon++)
                {
                    float theta0 = MathF.Tau * lon / longitudeSegments;
                    float theta1 = MathF.Tau * (lon + 1) / longitudeSegments;
                    Vector3 p00 = Point(phi0, theta0);
                    Vector3 p01 = Point(phi0, theta1);
                    Vector3 p10 = Point(phi1, theta0);
                    Vector3 p11 = Point(phi1, theta1);
                    verts[count++] = new VertexPositionColorTexture(p00, color0, Vector2.Zero);
                    verts[count++] = new VertexPositionColorTexture(p01, color0, Vector2.Zero);
                    verts[count++] = new VertexPositionColorTexture(p11, color1, Vector2.Zero);
                    verts[count++] = new VertexPositionColorTexture(p00, color0, Vector2.Zero);
                    verts[count++] = new VertexPositionColorTexture(p11, color1, Vector2.Zero);
                    verts[count++] = new VertexPositionColorTexture(p10, color1, Vector2.Zero);
                }
            }
            return verts;
        }

        private static VertexPositionColorTexture[] BuildStars()
        {
            const int count = 320;
            const float radius = 540f;
            const float goldenAngle = 2.399963f; // pi * (3 - sqrt(5))
            Color[] palette =
            {
                new Color(255, 255, 255),
                new Color(180, 210, 255),
                new Color(255, 230, 170),
            };
            var rng = new Random(173);
            var verts = new List<VertexPositionColorTexture>(count * 6);
            for (int i = 0; i < count; i++)
            {
                float yFactor = 0.04f + 0.96f * ((i + 0.5f) / count);
                float horiz = MathF.Sqrt(Math.Max(0f, 1f - yFactor * yFactor));
                float theta = i * goldenAngle;
                Vector3 dir = new Vector3(horiz * MathF.Cos(theta), yFactor, horiz * MathF.Sin(theta));
                Vector3 center = dir * radius;
                float size = 1.8f + rng.NextSingle() * 2.2f;
                float half = size * 0.5f;
                Color baseColor = palette[rng.Next(palette.Length)];
                float brightness = 0.4f + rng.NextSingle() * 0.6f;
                Color color = new Color(baseColor.ToVector3() * brightness);
                if (!TryBillboardBasis(dir, out Vector3 u, out Vector3 v))
                    continue;
                Vector3 a = center - u * half - v * half;
                Vector3 b = center + u * half - v * half;
                Vector3 c = center + u * half + v * half;
                Vector3 d = center - u * half + v * half;
                verts.Add(new VertexPositionColorTexture(a, color, Vector2.Zero));
                verts.Add(new VertexPositionColorTexture(b, color, Vector2.Zero));
                verts.Add(new VertexPositionColorTexture(c, color, Vector2.Zero));
                verts.Add(new VertexPositionColorTexture(a, color, Vector2.Zero));
                verts.Add(new VertexPositionColorTexture(c, color, Vector2.Zero));
                verts.Add(new VertexPositionColorTexture(d, color, Vector2.Zero));
            }
            return verts.ToArray();
        }

        private static bool TryBillboardBasis(Vector3 dir, out Vector3 u, out Vector3 v)
        {
            Vector3 reference = Math.Abs(dir.Y) > 0.99f ? Vector3.UnitX : Vector3.Up;
            u = Vector3.Cross(dir, reference);
            if (u.LengthSquared() < 1e-8f)
            {
                u = Vector3.Zero;
                v = Vector3.Zero;
                return false;
            }
            u.Normalize();
            v = Vector3.Cross(dir, u);
            if (v.LengthSquared() < 1e-8f)
            {
                v = Vector3.Zero;
                return false;
            }
            v.Normalize();
            return true;
        }

        private readonly VertexPositionColorTexture[] _skyQuad = new VertexPositionColorTexture[6];

        private void DrawSkyQuad(GraphicsDevice gd, Texture2D tex, Vector3 center,
            Vector3 right, Vector3 up, Color tint, float top = 0f, float bottom = 1f, float left = 0f, float end = 1f)
        {
            _skyQuad[0] = new(center - right + up, tint, new Vector2(left, top));
            _skyQuad[1] = new(center + right + up, tint, new Vector2(end, top));
            _skyQuad[2] = new(center + right - up, tint, new Vector2(end, bottom));
            _skyQuad[3] = _skyQuad[0];
            _skyQuad[4] = _skyQuad[2];
            _skyQuad[5] = new(center - right - up, tint, new Vector2(left, bottom));
            _effect.Texture = tex;
            DrawBoxes(gd, _skyQuad, 6);
        }

        private void DrawSunMoon(GraphicsDevice gd, bool day)
        {
            if (!day && TextureAssets.Moon is not { Length: > 0 })
                return;
            // Vanilla's choice of disc: the eclipse sun, the pumpkin and frost moons.
            var asset = day ? (Main.eclipse ? TextureAssets.Sun3 : TextureAssets.Sun)
                : Main.pumpkinMoon ? TextureAssets.PumpkinMoon : Main.snowMoon ? TextureAssets.SnowMoon
                : TextureAssets.Moon[Math.Clamp(Main.moonType, 0, TextureAssets.Moon.Length - 1)];
            if (asset?.IsLoaded != true || asset.Value is not { IsDisposed: false } tex)
                return;
            int frameH = day ? tex.Height : tex.Height / 8;
            Rectangle frame = new(0, day ? 0 : Main.moonPhase * frameH, tex.Width, frameH);
            // Clouds cover both, as in Main.DrawSunAndMoon.
            float clear = Math.Clamp(1f - Weather3D.Cloud * 1.5f, 0f, 1f);
            if (clear <= 0f)
                return;
            Color disc = (day ? (Main.eclipse ? new Color(255, 127, 67) : Color.White) : Weather3D.MoonColor()) * clear;
            float angle = (float)(Main.time / (day ? 54000.0 : 32400.0) * Math.PI);
            Vector3 center = new(-MathF.Cos(angle) * 500f, MathF.Sin(angle) * 420f + 35f, 190f);
            if (!TryBillboardBasis(Vector3.Normalize(center), out Vector3 right, out Vector3 down))
                return;
            float halfHeight = day ? 42f : 25f;
            DrawSkyQuad(gd, tex, center, right * (halfHeight * tex.Width / frameH),
                -down * halfHeight, disc, frame.Top / (float)tex.Height, frame.Bottom / (float)tex.Height);
        }

        // DrawSurfaceBG keeps mountain pairs separate from the foreground sets.
        private static (int Far, int Mid, int Near) SurfaceLayers()
        {
            static (int, int, int) Set(int[] layers, int far = -1, int mid = -1)
            {
                int last = layers[2] >= 0 ? layers[2] : layers[1];
                if (far < 0)
                    return (layers[0], layers[1], layers[2]);
                if (mid >= 0)
                    return (far, mid, last >= 0 ? last : layers[0]);
                return (far, layers[0], last);
            }

            return Main.GetPreferredBGStyleForPlayer() switch
            {
                1 => Set(Main.corruptBG, 24),
                2 or 5 => Set(Main.desertBG, WorldGen.desertBG == 4 ? -1 : 23),
                3 => Set(Main.jungleBG),
                4 => (Main.oceanBG, -1, -1),
                6 => Set(Main.hallowBG, WorldGen.hallowBG == 3 ? 246 : -1),
                7 => Set(Main.snowBG, Main.snowMntBG[0], Main.snowMntBG[1]),
                8 => Set(Main.crimsonBG, WorldGen.crimsonBG == 5 ? -1 : 24),
                10 => Set(Main.treeBGSet2, Main.treeMntBGSet2[0], Main.treeMntBGSet2[1]),
                11 => Set(Main.treeBGSet3, Main.treeMntBGSet3[0], Main.treeMntBGSet3[1]),
                12 => Set(Main.treeBGSet4, Main.treeMntBGSet4[0], Main.treeMntBGSet4[1]),
                _ => Set(Main.treeBGSet1, Main.treeMntBGSet1[0], Main.treeMntBGSet1[1])
            };
        }

        private VertexPositionColorTexture[] _horizon = new VertexPositionColorTexture[2048];

        private void DrawSurfaceSky(GraphicsDevice gd, Vector3 eye, float playerX, bool diorama)
        {
            Color sky = Weather3D.ViewSky(Main.ColorOfTheSkies);
            Color tint = new(Math.Max(34, (int)sky.R), Math.Max(34, (int)sky.G), Math.Max(48, (int)sky.B));
            BackgroundStyle mode = WantedSurfaceBackground();
            bool spatialSurface = mode == BackgroundStyle.TerracedBiomeRidges;
            bool curved = mode == BackgroundStyle.CurvedHorizonMist || spatialSurface;
            bool classic = mode == BackgroundStyle.ElevatedClassicParallax;
            bool oneSide = curved || (diorama && !classic);
            Color haze = SkyHorizon(sky);
            Color mountainTint = Main.dayTime ? Color.Lerp(tint, Color.White, 0.68f * Weather3D.Clearness) : tint;
            var layers = SurfaceLayers();
            for (int side = 1; side >= (oneSide ? 1 : -1); side -= 2)
            {
                Vector3 right = -side * Vector3.UnitX;
                if (TextureAssets.Cloud is { Length: > 0 } clouds)
                {
                    for (int i = 0; i < 8; i++)
                    {
                        var asset = clouds[(i * 3 + (side < 0 ? 1 : 0)) % clouds.Length];
                        if (asset?.IsLoaded != true || asset.Value is not { IsDisposed: false } cloud)
                            continue;
                        float drift = (float)(Main.GameUpdateCount * 0.008 % 760);
                        float x = (i * 95f + drift + 760f - playerX * 0.03f % 760f) % 760f - 380f;
                        float width = (36f + i % 3 * 12f) * 1.65f;
                        DrawSkyQuad(gd, cloud, eye + (curved
                            ? new Vector3(MathF.Cos(x / 760f * MathF.Tau) * 420f, (55f + i * 31 % 58) * (420f / 245f),
                                MathF.Sin(x / 760f * MathF.Tau) * 420f)
                            : new Vector3(x * 1.65f, (55f + i * 31 % 58) * (420f / 245f), side * 420f)),
                            (curved ? new Vector3(-MathF.Sin(x / 760f * MathF.Tau), 0, MathF.Cos(x / 760f * MathF.Tau)) : right)
                                * (width / 2), Vector3.Up * (width * cloud.Height / cloud.Width / 2), tint);
                    }
                }
                if (spatialSurface)
                {
                    BiomeBackground.DrawSurfaceAnchoredLayers(gd, _effect, _whiteTexture, eye, playerX,
                        World3D.Depth, tint, haze);
                    continue;
                }
                if (curved)
                {
                    DrawLayer(layers.Far, 310f, 0.06f, 255f, 0.34f);
                    DrawLayer(layers.Near >= 0 ? layers.Near : layers.Mid, 245f, 0.17f, 168f, layers.Near >= 0 ? 0.06f : 0.16f);
                }
                else
                {
                    DrawLayer(layers.Far, classic ? 320f : 270f, 0.06f, classic ? 192f : 276f, 0.34f);
                    DrawLayer(layers.Mid, classic ? 265f : 215f, 0.13f, classic ? 147f : 235f, 0.16f);
                    DrawLayer(layers.Near, classic ? 220f : 170f, 0.22f, classic ? 115f : 207f, 0.06f);
                }

                void DrawLayer(int id, float distance, float scroll, float height, float mist)
                {
                    if (id == 173) // Forest animation uses four separate textures.
                        id = 251 + (int)(Main.GameUpdateCount / 10 % 4);
                    if ((uint)id >= TextureAssets.Background.Length)
                        return;
                    var asset = TextureAssets.Background[id];
                    if (asset?.IsLoaded != true)
                    {
                        try { Main.instance?.LoadBackground(id); }
                        catch (Microsoft.Xna.Framework.Content.ContentLoadException) { return; }
                        asset = TextureAssets.Background[id];
                    }
                    if (asset?.IsLoaded != true || asset.Value is not { IsDisposed: false } tex)
                        return;

                    // Animated surface backgrounds use a 2x2 sheet (Main.GetBackgroundRect).
                    int ticks = id switch { 235 => 20, 219 or 220 or 221 or 271 or 272 or 273 => 15, 281 => 5, _ => 0 };
                    int frame = ticks == 0 ? 0 : (int)(Main.GameUpdateCount / ticks % 4);
                    float span = ticks == 0 ? 1f : 0.5f;
                    float u = (frame % 2) * span, v = (frame / 2) * span;
                    float width = height * (tex.Width / (float)tex.Height);
                    float bottom = eye.Y - distance * (classic ? 0.095f : curved ? 0.23f : 0.32f);
                    float extent = MathF.Sqrt(640f * 640f - distance * distance);
                    float repeats = curved ? Math.Max(1, MathF.Round(MathF.Tau * distance / width)) : 2 * extent / width;
                    float offset = (playerX * scroll / width) % 1f;
                    int count = 0;
                    const int panels = 24;
                    Vector3 Edge(int i)
                    {
                        float angle = i % panels * MathF.Tau / panels;
                        return curved ? new Vector3(eye.X + distance * MathF.Cos(angle), bottom,
                            eye.Z + distance * MathF.Sin(angle))
                            : new Vector3(eye.X, bottom, eye.Z + side * distance) + right * ((2f * i / panels - 1) * extent);
                    }
                    void Band(Vector3 a, Vector3 b, float y0, float y1, float s, float t,
                        float leftAlpha, float rightAlpha, float low, float high, Color color)
                    {
                        if (count + 6 > _horizon.Length) Array.Resize(ref _horizon, _horizon.Length * 2);
                        float v0 = v + span * Math.Clamp(1 - y0 / height, 0.005f, 0.995f);
                        float v1 = v + span * Math.Clamp(1 - y1 / height, 0.005f, 0.995f);
                        _horizon[count++] = new(a + Vector3.Up * y0, color * (leftAlpha * low), new(s, v0));
                        _horizon[count++] = new(b + Vector3.Up * y0, color * (rightAlpha * low), new(t, v0));
                        _horizon[count++] = new(b + Vector3.Up * y1, color * (rightAlpha * high), new(t, v1));
                        _horizon[count] = _horizon[count - 3]; count++;
                        _horizon[count] = _horizon[count - 2]; count++;
                        _horizon[count++] = new(a + Vector3.Up * y1, color * (leftAlpha * high), new(s, v1));
                    }
                    float Fade(float i) => curved ? 1 : MathHelper.SmoothStep(0, 1, Math.Min(i, panels - i) / 4f);
                    for (int i = 0; i < panels; i++)
                    {
                        Vector3 a = Edge(i), b = Edge(i + 1);
                        float start = offset + repeats * i / panels, end = offset + repeats * (i + 1) / panels;
                        // Split at atlas boundaries so even animated half-frames wrap cleanly.
                        for (float x = start; x < end;)
                        {
                            float cell = MathF.Floor(x), next = Math.Min(end, cell + 1);
                            float l = (x - start) / (end - start), h = (next - start) / (end - start);
                            Vector3 p = Vector3.Lerp(a, b, l), q = Vector3.Lerp(a, b, h);
                            float s = u + span * (x - cell), t = u + span * (next - cell);
                            float fade = distance * (classic ? 0.10f : 0.18f);
                            Band(p, q, 0, fade, s, t, Fade(i + l), Fade(i + h), 0, 1, mountainTint);
                            Band(p, q, fade, height, s, t, Fade(i + l), Fade(i + h), 1, 1, mountainTint);
                            x = next;
                        }
                    }
                    // A very broad fog range keeps the blend uniform across each panorama.
                    // BasicEffect applies fog to sampled RGB while respecting cutout alpha.
                    const float fogRange = 100000f;
                    _effect.FogColor = haze.ToVector3();
                    _effect.FogStart = -mist * fogRange;
                    _effect.FogEnd = _effect.FogStart + fogRange;
                    _effect.FogEnabled = true;
                    _effect.Texture = tex;
                    DrawBoxes(gd, _horizon, count);
                    _effect.FogEnabled = false;
                    count = 0;
                    for (int i = 0; i < panels; i++)
                    {
                        Vector3 a = Edge(i), b = Edge(i + 1);
                        float strength = curved ? 0.82f : 0.59f;
                        Band(a, b, -distance * 0.46f, 0, 0, 1, Fade(i), Fade(i + 1), 0, strength, haze);
                        Band(a, b, 0, distance * (curved ? 0.29f : 0.18f), 0, 1, Fade(i), Fade(i + 1), strength, 0, haze);
                    }
                    _effect.Texture = _whiteTexture;
                    DrawBoxes(gd, _horizon, count);
                }
            }
        }

        internal static bool IsUnderground(Player player)
        {
            if (player == null || Main.maxTilesX <= 0 || Main.maxTilesY <= 0)
                return false;
            int x = Math.Clamp((int)(player.Center.X / 16f), 0, Main.maxTilesX - 1);
            int y = Math.Clamp((int)(player.Center.Y / 16f), 0, Main.maxTilesY - 1);
            int surface = (int)Main.worldSurface;
            return player.ZoneDirtLayerHeight || player.ZoneRockLayerHeight || player.ZoneUnderworldHeight
                || player.ZoneGlowshroom || y >= surface + 4;
        }

        public static void GetBiomeColors(out Color topColor, out Color fogColor, out string biomeName)
        {
            Player player = Main.LocalPlayer;
            if (player == null)
            {
                topColor = Main.ColorOfTheSkies;
                fogColor = topColor;
                biomeName = "Superficie";
                return;
            }

            bool underground = IsUnderground(player);
            if (player.ZoneUnderworldHeight)
            {
                topColor = fogColor = new Color(55, 22, 18);
                biomeName = "Submundo";
            }
            else if (player.ZoneGlowshroom)
            {
                topColor = new Color(32, 62, 128);
                fogColor = new Color(20, 38, 86);
                biomeName = "Cogumelos";
            }
            else if (player.ZoneCorrupt)
            {
                topColor = fogColor = new Color(38, 22, 58);
                biomeName = "Corrupcao";
            }
            else if (player.ZoneCrimson)
            {
                topColor = fogColor = new Color(62, 18, 22);
                biomeName = "Carmesim";
            }
            else if (player.ZoneJungle)
            {
                topColor = fogColor = underground ? new Color(20, 48, 26) : new Color(96, 168, 120);
                biomeName = "Selva";
            }
            else if (player.ZoneSnow)
            {
                topColor = fogColor = underground ? new Color(26, 42, 62) : new Color(140, 180, 215);
                biomeName = "Neve";
            }
            else if (player.ZoneDesert)
            {
                topColor = fogColor = underground ? new Color(78, 56, 30) : new Color(200, 170, 115);
                biomeName = "Deserto";
            }
            else if (player.ZoneHallow)
            {
                topColor = fogColor = underground ? new Color(45, 30, 72) : new Color(165, 145, 210);
                biomeName = "Consagrado";
            }
            else if (player.ZoneRockLayerHeight)
            {
                topColor = new Color(6, 6, 10);
                fogColor = new Color(2, 2, 4);
                biomeName = "Cavernas";
            }
            else if (underground)
            {
                topColor = new Color(10, 7, 6);
                fogColor = new Color(3, 2, 2);
                biomeName = "Subterraneo";
            }
            else
            {
                topColor = Weather3D.ViewSky(Main.ColorOfTheSkies);
                if (!Main.dayTime)
                    topColor *= 0.65f;
                fogColor = topColor;
                biomeName = "Superficie";
            }
            if (underground)
                fogColor = Color.Lerp(Color.Black, fogColor, 0.45f);
            // The fixed biome colours follow the weather; the sky colours already do.
            else if (!player.ZoneUnderworldHeight && (player.ZoneGlowshroom || player.ZoneCorrupt || player.ZoneCrimson
                || player.ZoneJungle || player.ZoneSnow || player.ZoneDesert || player.ZoneHallow))
            {
                topColor = Weather3D.Tinted(topColor);
                fogColor = Weather3D.Tinted(fogColor);
            }
        }

        public void Dispose()
        {
            Horizon.Dispose();
            Ridge.Dispose();
            PlayerBillboard3D.Dispose();
            Waterfall3D.Dispose();
            foreach (var crack in _cracks) crack?.Dispose();
            Array.Clear(_cracks);
            _lidAngles.Clear();
            _effect?.Dispose();
            _effect = null;
            _propEffect?.Dispose();
            _propEffect = null;
            _whiteTexture?.Dispose();
            _whiteTexture = null;
            _glassTexture?.Dispose();
            _glassTexture = null;
            _webTexture?.Dispose();
            _webTexture = null;
            GrassTops.Dispose();
            PropModels.Dispose();
            Enemy3D.DisposeModels();
            Enemy3D.DisposeHeadLights();
            Enemy3D.DisposeMoonLord();
            ClearChunks();
            _tileTextures.Clear();
            _cells = Array.Empty<CellInfo>();
        }

        private void EnsureEffect(GraphicsDevice gd)
        {
            if (_effect == null)
            {
                _effect = new BasicEffect(gd)
                {
                    VertexColorEnabled = true,
                    LightingEnabled = false,
                    TextureEnabled = true,
                    FogColor = new Vector3(0.001f),
                    World = Matrix.Identity,
                };
            }

            if (_propEffect == null)
            {
                _propEffect = new AlphaTestEffect(gd)
                {
                    VertexColorEnabled = true,
                    ReferenceAlpha = 128,
                    AlphaFunction = CompareFunction.Greater,
                    FogEnabled = true,
                    World = Matrix.Identity,
                };
            }
        }

        private void EnsureTextures(GraphicsDevice gd)
        {
            if (_whiteTexture == null)
            {
                _whiteTexture = new Texture2D(gd, 1, 1);
                _whiteTexture.SetData(new[] { Color.White });
            }

            if (_webTexture == null && _webStyle == WebStyle.Round)
            {
                _webTexture = new Texture2D(gd, Cobweb3D.Size, Cobweb3D.Size);
                _webTexture.SetData(Cobweb3D.Paint());
            }
            if (_glassTexture == null && TerrariumConfig.Instance?.ShowGlassWalls == true)
            {
                const int size = 128;
                const int tilePx = size / 8; // 16 px per tile; texture spans 8 tiles
                Color[] pixels = new Color[size * size];
                for (int y = 0; y < size; y++)
                {
                    for (int x = 0; x < size; x++)
                    {
                        Color c;
                        if (x == 0 || y == 0)
                        {
                            c = new Color(210, 235, 255, 60); // subtle border every 8 tiles
                        }
                        else if (x % tilePx == 0 || y % tilePx == 0)
                        {
                            c = new Color(255, 255, 255, 24); // faint 1-tile grid
                        }
                        else
                        {
                            c = new Color(130, 200, 255, 10); // crystal-clear blue tint
                        }
                        pixels[y * size + x] = c;
                    }
                }
                _glassTexture = new Texture2D(gd, size, size);
                _glassTexture.SetData(pixels);
            }
        }

        private static int FloorDiv(int value, int divisor)
        {
            int q = value / divisor;
            if (value % divisor != 0 && ((value < 0) != (divisor < 0)))
                q--;
            return q;
        }

        // The part of the frame the chunk cache depends on.
        internal readonly record struct ChunkView(int Px, int Py, Vector3 LightOrigin, bool HoldingLight,
            bool Underground, Texture2D BiomeBg);

        private void RebuildIfNeeded(GraphicsDevice gd, Player3D player)
        {
            UpdateChunks(gd, new ChunkView(
                (int)MathF.Floor(player.Position.X), (int)MathF.Floor(-player.Position.Y),
                player.Position + Vector3.Up * Player3D.EyeHeight, TerrariumSystem.IsHoldingLightSource(),
                IsUnderground(Main.LocalPlayer),
                TerrariumSystem.GetUndergroundBiomeTexture(Main.LocalPlayer)));
        }

        private void ClearChunks()
        {
            WaitLightTasks();
            foreach (ChunkMesh job in _jobs)
            {
                // Workers run mod code, so none may outlive the renderer.
                try { job.Task.Wait(); }
                catch (AggregateException) { } // the result is being thrown away
            }
            _jobs.Clear();
            _visibleChunks.Clear();
            foreach (var chunk in _chunks.Values)
            {
                chunk.Evicted = true;
                chunk.Buffer?.Dispose();
            }
            _chunks.Clear();
            _prevPlacedTorchLights.Clear();
            _awaitingPaint.Clear();
            _surfaceBands.Clear();
            _idleMeshes.Clear();
            _idleGrids.Clear();
        }

        private void Evict(Chunk chunk)
        {
            _chunks.Remove((chunk.ChunkX, chunk.YBand));
            chunk.Evicted = true;
            chunk.Buffer?.Dispose();
            chunk.Buffer = null;
            chunk.SolidBits = null;
            chunk.BaseVertices = null;
            chunk.StaticColors = null;
            chunk.LightScales = null;
            chunk.TriCells = null;
            chunk.CpuVertices = null;
            chunk.VertexCount = 0;
            if (chunk.Grid != null)
                _idleGrids.Push(chunk.Grid);
            chunk.Grid = null;
        }

        // Without a GraphicsDevice the vertices stay in Chunk.CpuVertices, for headless checks.
        internal void UpdateChunks(GraphicsDevice gd, in ChunkView view)
        {
            int depth = World3D.Depth;
            if (depth <= 0 || Main.maxTilesX <= 0 || Main.maxTilesY <= 0)
            {
                ClearChunks();
                return;
            }
            var clock = Stopwatch.StartNew();
            if (depth != _lastDepth)
                ClearChunks(); // grids have another size
            GrassStyle grassStyle = WantedGrass();
            if (grassStyle != GrassTops.Style)
            {
                // Every mesh points into the old pictures.
                ClearChunks();
                GrassTops.Dispose();
                GrassTops.Style = grassStyle;
                Array.Clear(_cells);
            }
            if (_webStyle != WantedWebs())
            {
                ClearChunks();
                _webStyle = WantedWebs();
            }
            if (_groundShape != WantedGround())
            {
                ClearChunks();
                _groundShape = WantedGround();
            }
            if (_platformStyle != WantedPlatforms())
            {
                ClearChunks();
                _platformStyle = WantedPlatforms();
            }
            int px = view.Px, py = view.Py;
            UndergroundBackgroundStyle ugBg = WantedUndergroundBackground();
            bool ugBgChanged = ugBg != _lastUndergroundBg;
            _lastUndergroundBg = ugBg;
            int lightSettingsVersion = CaveLight3D.SettingsVersion;
            bool lightSettingsChanged = lightSettingsVersion != _lastLightSettingsVersion;
            _lastLightSettingsVersion = lightSettingsVersion;
            bool relit = view.Underground != _underground
                || (ugBg == UndergroundBackgroundStyle.Today && view.BiomeBg != _biomeBg)
                || ugBgChanged
                || ((view.Underground || !Main.dayTime) && lightSettingsChanged);
            bool reshaped = depth != _lastDepth || World3D.RoomDepth != _lastRoomDepth;
            Color daylight = SurfaceDaylight();
            // Any channel: an eclipse or a Blood Moon changes the hue more than the red.
            bool sunChanged = !view.Underground && Math.Max(Math.Abs(daylight.R - _lastDaylight.R),
                Math.Max(Math.Abs(daylight.G - _lastDaylight.G), Math.Abs(daylight.B - _lastDaylight.B))) >= 12;
            if (sunChanged) _lastDaylight = daylight;
            bool edited = World3D.Version != _lastVersion;
            // Terraria propagates light several ticks after a torch edit.
            // A conversion changes no light, so background edits schedule no relight.
            if (relit || reshaped || World3D.UrgentVersion != _lastUrgent)
                _refreshLightAt = Main.GameUpdateCount + 12;
            else if (_refreshLightAt != ulong.MaxValue && Main.GameUpdateCount >= _refreshLightAt)
            {
                _refreshLightAt = ulong.MaxValue;
                RelightNear(px, py);
            }

            _lastUrgent = World3D.UrgentVersion;
            _underground = view.Underground;
            _biomeBg = view.BiomeBg;
            _holdingLight = view.HoldingLight;
            _lightOrigin = view.LightOrigin;
            _lastDepth = depth;
            _lastRoomDepth = World3D.RoomDepth;
            // Vanilla's light of every torch on screen.
            _prevPlacedTorchLights.Clear();
            _prevPlacedTorchLights.AddRange(_placedTorchLights);
            _placedTorchLights.Clear();
            World3D.CollectNearbyLightProps(px, py, ViewRadiusX + 48, _placedTorchLights);
            CaveLight3D.SetLiveLights(_holdingLight, _lightOrigin, _placedTorchLights);

            // Any placed light added or removed marks chunks within its reach for rebuild.
            if (!CollectionsMarshal.AsSpan(_placedTorchLights).SequenceEqual(CollectionsMarshal.AsSpan(_prevPlacedTorchLights)))
            {
                float r = CaveLight3D.WarmRadius + 2f;
                void MarkLightDelta(List<Vector3> a, List<Vector3> b)
                {
                    for (int i = 0; i < a.Count; i++)
                    {
                        Vector3 l = a[i];
                        bool found = false;
                        for (int j = 0; j < b.Count; j++)
                            if (b[j] == l) { found = true; break; }
                        if (found)
                            continue;
                        int lx = (int)MathF.Floor(l.X), ly = (int)MathF.Floor(-l.Y);
                        int ir = (int)MathF.Ceiling(r);
                        Rectangle box = new(lx - ir, ly - ir, ir * 2 + 1, ir * 2 + 1);
                        foreach (var chunk in _chunks.Values)
                            if (!chunk.Core.IsEmpty && chunk.Core.Intersects(box))
                                chunk.NeedsMesh = true;
                    }
                }
                MarkLightDelta(_placedTorchLights, _prevPlacedTorchLights);
                MarkLightDelta(_prevPlacedTorchLights, _placedTorchLights);
            }

            int minChunkX = FloorDiv(px - ViewRadiusX, ChunkWidth);
            int maxChunkX = FloorDiv(px + ViewRadiusX, ChunkWidth);
            int minBand = FloorDiv(py - ViewRadiusY, ChunkHeight);
            int maxBand = FloorDiv(py + ViewRadiusY, ChunkHeight);
            _work.Clear();
            foreach (var chunk in _chunks.Values)
            {
                if (chunk.ChunkX < minChunkX - 1 || chunk.ChunkX > maxChunkX + 1
                    || chunk.YBand < minBand || chunk.YBand > maxBand)
                    _work.Add(chunk);
                else if (!chunk.Core.IsEmpty && (relit || reshaped || sunChanged && chunk.Core.Top <= Main.worldSurface + SunReach))
                {
                    chunk.NeedsMesh = true;
                    if (reshaped)
                        chunk.Stale = chunk.Padded;
                }
            }
            foreach (var chunk in _work)
                Evict(chunk);
            for (int chunkX = minChunkX; chunkX <= maxChunkX; chunkX++)
                for (int yBand = minBand; yBand <= maxBand; yBand++)
                    if (!_chunks.ContainsKey((chunkX, yBand)))
                        _chunks[(chunkX, yBand)] = NewChunk(chunkX, yBand);

            if (edited)
                ApplyEdits(gd, px, py);
            CheckAwaitedPaint();
            Stream(gd, px, py, clock);
            if (gd != null && !view.Underground && WantedSurfaceBackground() == BackgroundStyle.TerracedBiomeRidges)
            {
                BiomeBackground.UpdateSurface(px, depth);
                Ridge.Update(gd, px, depth, BiomeBackground, grassStyle);
            }
            UpdateDynamicLights(gd, px, py, depth, view.Underground, view.HoldingLight, view.LightOrigin, lightSettingsVersion);
            if (!view.Underground && HorizonEnabled && py < World3D.UnderworldY)
            {
                var window = CommittedWindow(px, minBand, maxBand);
                Horizon.Update(gd, px, depth, window, clock.Elapsed.TotalMilliseconds >= StreamBudgetMs);
                Horizon.Connect(_chunks);
            }
        }

        private readonly Dictionary<int, (int First, int Last)> _surfaceBands = new();

        internal HorizonLod3D.Window CommittedWindow(int px, int minBand, int maxBand)
        {
            var detailed = Horizon.Detailed;
            detailed.Clear();
            int center = FloorDiv(px, ChunkWidth);
            int reach = ViewRadiusX / ChunkWidth + 2;
            for (int x = Math.Max(0, center-reach); x <= center+reach && x*ChunkWidth < Main.maxTilesX; x++)
            {
                if (!_surfaceBands.TryGetValue(x, out var bands))
                {
                    int first = Main.maxTilesY, last = 0;
                    for (int tx = x*ChunkWidth; tx < Math.Min((x+1)*ChunkWidth, Main.maxTilesX); tx++)
                    {
                        int ground = HorizonGeometry3D.Snapshot.Probe(tx, World3D.Depth).Ground;
                        first = Math.Min(first, ground);
                        last = Math.Max(last, ground);
                    }
                    _surfaceBands[x] = bands = (first/ChunkHeight, last/ChunkHeight);
                }
                bool ready = bands.First >= minBand && bands.Last <= maxBand;
                for (int y = bands.First; ready && y <= bands.Last; y++)
                    ready = _chunks.TryGetValue((x,y), out var chunk) && chunk.HasMesh;
                if (ready) detailed.Add(x*ChunkWidth);
            }
            int left = center, right = center;
            if (detailed.Contains(center*ChunkWidth))
            {
                while (detailed.Contains((left-1)*ChunkWidth)) left--;
                while (detailed.Contains(right*ChunkWidth)) right++;
            }
            return new(Math.Max(0,left*ChunkWidth), Math.Min(Main.maxTilesX,right*ChunkWidth),
                minBand*ChunkHeight, (maxBand+1)*ChunkHeight);
        }

        private static Chunk NewChunk(int chunkX, int yBand)
        {
            Rectangle tiles = new(chunkX * ChunkWidth, yBand * ChunkHeight, ChunkWidth, ChunkHeight);
            var chunk = new Chunk
            {
                ChunkX = chunkX, YBand = yBand,
                Core = Rectangle.Intersect(tiles, new Rectangle(0, 0, Main.maxTilesX, Main.maxTilesY)),
                Padded = new Rectangle(tiles.X - 1, tiles.Y - 1, GridWidth, GridHeight)
            };
            if (chunk.Core.IsEmpty)
                chunk.NeedsMesh = false; // outside the world
            else
                chunk.Stale = chunk.Padded;
            return chunk;
        }

        // Marks chunks within vanilla's torch reach for a 2D light refresh after an edit.
        // Their mesh stays on screen until the new one is ready, so nothing flickers.
        private void RelightNear(int px, int py)
        {
            foreach (var chunk in _chunks.Values)
            {
                if (TilesBetween(chunk.Core, px, py) <= 14 || chunk.RelightAfterEdit)
                    chunk.NeedsMesh = !chunk.Core.IsEmpty;
                chunk.RelightAfterEdit = false;
            }
        }

        private static int TilesBetween(Rectangle r, int x, int y) => Math.Max(
            Math.Max(r.Left - x, x - (r.Right - 1)), Math.Max(r.Top - y, y - (r.Bottom - 1)));

        private static Rectangle Join(Rectangle a, Rectangle b)
            => a.IsEmpty ? b : b.IsEmpty ? a : Rectangle.Union(a, b);

        // The voxels an edit can change: World3D's Influence margins around it.
        private static Rectangle Inflate(World3D.EditRegion r, int side, int up, int down)
            => new(r.MinTx - side, r.MinTy - up, r.MaxTx - r.MinTx + 1 + 2 * side, r.MaxTy - r.MinTy + 1 + up + down);

        private static Rectangle Influence(World3D.EditRegion region)
        {
            Rectangle near = Inflate(region, World3D.InfluenceX, World3D.InfluenceUp, World3D.InfluenceDown);
            Rectangle sky = Inflate(region, World3D.SkyInfluenceX, World3D.SkyInfluenceUp, World3D.SkyInfluenceDown);
            int skyRows = Math.Max(Math.Max(40, Main.spawnTileY - 55), (int)Main.worldSurface - 25);
            return sky.Top < skyRows ? Join(near, sky) : near;
        }

        // A tree or plant stands where its foot allows, however far below (or, for
        // a vine, above) the rows that draw it: an edit there can move all of it.
        private static bool PropMoved(Chunk chunk, Rectangle footing)
        {
            const int Arms = 2; // branches and cactus arms beside the root column
            if (chunk.Core.Left >= footing.Right + Arms || chunk.Core.Right <= footing.Left - Arms)
                return false;
            foreach (var (tx, ty, type, z) in chunk.Props)
                if (tx >= footing.Left - Arms && tx < footing.Right + Arms
                    && (!Main.tile[tx, ty].HasTile || Main.tile[tx, ty].TileType != type
                        || World3D.GetPropZ(tx, ty, type) != z))
                    return true;
            return false;
        }

        private void MarkEdited(World3D.EditRegion region, bool urgent)
        {
            Rectangle near = Inflate(region, World3D.InfluenceX, World3D.InfluenceUp, World3D.InfluenceDown);
            Rectangle all = Influence(region);
            Rectangle touching = Inflate(region, 2, 2, 2); // props, doors and tracks look at their neighbours
            // Opening or closing a tile also changes the daylight this far around it.
            Rectangle sunlit = !_underground && !region.Background && region.MinTy <= Main.worldSurface + 2 * SunReach
                ? Inflate(region, SunReach, SunReach, SunReach) : Rectangle.Empty;
            // Placing/removing a light prop or editing a wall near one changes occluded 3D light.
            Rectangle placedLit = Rectangle.Empty;
            if (!region.Background && (World3D.HasLightProps || _placedTorchLights.Count > 0))
            {
                int r = (int)MathF.Ceiling(CaveLight3D.WarmRadius) + 2;
                Rectangle editRect = Inflate(region, 0, 0, 0);
                if (HasPlacedLightNear(editRect, r))
                    placedLit = Inflate(region, r, r, r);
            }
            // Sky islands answer to edits much farther away.
            Rectangle footing = region.MinTy < Math.Max(40, Main.spawnTileY - 55) ? all : near;
            foreach (var chunk in _chunks.Values)
            {
                if (chunk.Core.IsEmpty)
                    continue;
                if (!chunk.NeedsMesh && PropMoved(chunk, footing))
                    chunk.NeedsMesh = chunk.RelightAfterEdit = true;
                if (!placedLit.IsEmpty && chunk.Core.Intersects(placedLit))
                    chunk.NeedsMesh = true;
                if (!chunk.Padded.Intersects(all))
                    continue;
                chunk.Stale = Join(chunk.Stale, Rectangle.Intersect(chunk.Padded, all));
                if (urgent)
                    chunk.Urgent = Join(chunk.Urgent, Rectangle.Intersect(chunk.Padded, near));
                if (chunk.Core.Intersects(touching))
                    chunk.NeedsMesh = chunk.RelightAfterEdit = true;
                else if (chunk.Core.Intersects(sunlit))
                {
                    // Only its light changed: the relight a few ticks from now does it.
                    // Unreported edits schedule none, so those rebuild now.
                    if (urgent) chunk.RelightAfterEdit = true;
                    else chunk.NeedsMesh = true;
                }
            }
        }

        private void ApplyEdits(GraphicsDevice gd, int px, int py)
        {
            _edits.Clear();
            bool known = World3D.TryGetEditsSince(_lastVersion, _edits);
            _lastVersion = World3D.Version;
            if (!known)
            {
                _surfaceBands.Clear();
                _overrideColumns.Clear();
                World3D.ExportOverrides(out var xs, out var ys, out _, out _);
                for (int i = 0; i < xs.Length; i++)
                    _overrideColumns.Add((xs[i], ys[i]));
                foreach (var chunk in _chunks.Values)
                    if (!chunk.Core.IsEmpty)
                    {
                        chunk.Stale = chunk.Padded;
                        chunk.NeedsMesh = true;
                    }
                return;
            }
            foreach (var edit in _edits)
            {
                for (int x = edit.MinTx/ChunkWidth; x <= edit.MaxTx/ChunkWidth; x++)
                    _surfaceBands.Remove(x);
                MarkEdited(edit, !edit.Background);
                if (edit.Background)
                    continue; // nothing was placed, and it can cover half the world
                for (int ty = edit.MinTy; ty <= edit.MaxTy; ty++)
                    for (int tx = edit.MinTx; tx <= edit.MaxTx; tx++)
                        _overrideColumns.Add((tx, ty));
            }

            // Edits near the player are read and meshed now, together, so no frame
            // shows a seam. Everything else goes through the frame budget.
            _work.Clear();
            foreach (var chunk in _chunks.Values)
            {
                Rectangle urgent = chunk.Urgent;
                chunk.Urgent = Rectangle.Empty;
                if (urgent.IsEmpty || !chunk.HasMesh || TilesBetween(chunk.Core, px, py) > UrgentRange)
                    continue;
                ReadVoxels(chunk, urgent);
                if (urgent.Contains(chunk.Stale))
                    chunk.Stale = Rectangle.Empty;
                if (chunk.SolidsDirty || chunk.SolidBits == null)
                    RebuildSolidBits(chunk);
                if (chunk.NeedsMesh)
                    _work.Add(chunk);
            }
            if (_work.Count == 0)
                return;
            var meshes = new ChunkMesh[_work.Count];
            for (int i = 0; i < meshes.Length; i++)
                meshes[i] = BeginMesh(_work[i], px, py);
            if (meshes.Length == 1)
                BuildVoxels(meshes[0]);
            else
                Parallel.ForEach(meshes, BuildVoxels);
            foreach (var mesh in meshes)
                Install(gd, mesh);
        }

        internal int PendingChunks
        {
            get
            {
                int pending = _jobs.Count;
                if (_heldLightTask != null || _heldDirty)
                    pending++;
                if (_livePlacedTask != null || _livePlacedDirty)
                    pending++;
                foreach (var chunk in _chunks.Values)
                    if (chunk.NeedsMesh || !chunk.Stale.IsEmpty)
                        pending++;
                return pending;
            }
        }

        // Advances the cache within the frame budget, nearest chunk first:
        // upload finished meshes, read stale voxels, hand meshes to the workers.
        private void Stream(GraphicsDevice gd, int px, int py, Stopwatch clock)
        {
            int DistanceSquared(Chunk chunk)
            {
                int dx = chunk.ChunkX * ChunkWidth + ChunkWidth / 2 - px;
                int dy = chunk.YBand * ChunkHeight + ChunkHeight / 2 - py;
                return dx * dx + dy * dy;
            }

            double budget = StreamBudgetMs;
            _work.Clear();
            foreach (var chunk in _chunks.Values)
            {
                if (chunk.HasMesh && chunk.IsDistant && chunk.Job == null && DistanceSquared(chunk) <= 84 * 84)
                    chunk.NeedsMesh = true;
                if (!chunk.NeedsMesh && chunk.Stale.IsEmpty)
                    continue;
                _work.Add(chunk);
                if (!chunk.HasMesh && DistanceSquared(chunk) <= 48 * 48)
                    budget = HoleBudgetMs;
            }

            for (int i = 0; i < _jobs.Count;)
            {
                ChunkMesh job = _jobs[i];
                if (!job.Task.IsCompleted)
                {
                    i++;
                    continue;
                }
                _jobs.RemoveAt(i);
                if (job.Owner.Job == job)
                    job.Owner.Job = null;
                job.Task.GetAwaiter().GetResult(); // a failed build surfaces here
                Install(gd, job);
                if (clock.Elapsed.TotalMilliseconds >= budget)
                    return;
            }

            _work.Sort((a, b) => DistanceSquared(a).CompareTo(DistanceSquared(b)));
            foreach (var chunk in _work)
            {
                while (true)
                {
                    while (!chunk.Stale.IsEmpty)
                    {
                        double left = budget - clock.Elapsed.TotalMilliseconds;
                        if (left <= 0)
                            return;
                        Rectangle strip = chunk.Stale;
                        strip.Height = (int)Math.Clamp(left / (_fillMsPerTile * strip.Width), 1, strip.Height);
                        double start = clock.Elapsed.TotalMilliseconds;
                        ReadVoxels(chunk, strip);
                        double perTile = (clock.Elapsed.TotalMilliseconds - start) / (strip.Width * strip.Height);
                        _fillMsPerTile = MathHelper.Lerp((float)_fillMsPerTile, (float)perTile, 0.25f);
                        chunk.Stale = strip.Height == chunk.Stale.Height ? Rectangle.Empty
                            : new Rectangle(strip.X, strip.Bottom, strip.Width, chunk.Stale.Bottom - strip.Bottom);
                    }
                    if (chunk.Stale.IsEmpty && (chunk.SolidsDirty || chunk.SolidBits == null))
                        RebuildSolidBits(chunk);
                    if (!chunk.NeedsMesh || chunk.Job != null || _jobs.Count >= MaxJobs)
                        break;
                    if (clock.Elapsed.TotalMilliseconds >= budget)
                        return;
                    // Grass, falling sand and liquids change tiles without telling World3D.
                    if (FindUnreportedEdit(chunk, out var region))
                    {
                        MarkEdited(region, false);
                        continue;
                    }
                    if ((World3D.HasLightProps || _placedTorchLights.Count > 0)
                        && HasPlacedLightNear(chunk.Core, CaveLight3D.WarmRadius)
                        && !SolidsReadyForLights(chunk.Core, CaveLight3D.WarmRadius))
                        break;
                    ChunkMesh job = BeginMesh(chunk, px, py);
                    chunk.Job = job;
                    job.Task = Task.Run(() => BuildVoxels(job));
                    _jobs.Add(job);
                    break;
                }
            }
        }

        private static uint TileMark(int tx, int ty)
        {
            if ((uint)tx >= Main.maxTilesX || (uint)ty >= Main.maxTilesY)
                return 0;
            Tile t = Main.tile[tx, ty];
            uint mark = (t.HasTile ? t.TileType + 1u : 0u) | (uint)(t.WallType & 0x7FFF) << 16 | (t.LiquidAmount > 0 ? 1u << 31 : 0u);
            if (!t.HasTile)
                return mark;
            uint meta = t.TileColor | (uint)t.Slope << 8 | (t.IsHalfBlock ? 1u << 11 : 0u) | (t.IsActuated ? 1u << 12 : 0u);
            return mark ^ meta * 0x9E3779B1u; // painting, sloping and actuation change the mesh too
        }

        private static bool FindUnreportedEdit(Chunk chunk, out World3D.EditRegion region)
        {
            int minTx = int.MaxValue, minTy = int.MaxValue, maxTx = int.MinValue, maxTy = int.MinValue, i = 0;
            for (int ty = chunk.Padded.Top; ty < chunk.Padded.Bottom; ty++)
                for (int tx = chunk.Padded.Left; tx < chunk.Padded.Right; tx++)
                    if (TileMark(tx, ty) != chunk.TileMarks[i++])
                    {
                        minTx = Math.Min(minTx, tx);
                        maxTx = Math.Max(maxTx, tx);
                        minTy = Math.Min(minTy, ty);
                        maxTy = Math.Max(maxTy, ty);
                    }
            region = new(minTx, minTy, maxTx, maxTy);
            return maxTx != int.MinValue;
        }

        // Reads part of a chunk's voxels again. Unchanged voxels need no new mesh.
        private void ReadVoxels(Chunk chunk, Rectangle tiles)
        {
            int depth = World3D.Depth, size = tiles.Width * tiles.Height * depth;
            chunk.Grid ??= _idleGrids.Count > 0 ? _idleGrids.Pop() : new ushort[GridWidth * GridHeight * depth];
            if (_fill.Length < size)
                _fill = new ushort[Math.Max(size, GridWidth * GridHeight * depth)];
            World3D.FillVoxels(tiles.X, tiles.Y, tiles.Width, tiles.Height, _fill);
            for (int y = 0; y < tiles.Height; y++)
            {
                int row = (tiles.Y + y - chunk.Padded.Y) * GridWidth + tiles.X - chunk.Padded.X;
                var fresh = _fill.AsSpan(y * tiles.Width * depth, tiles.Width * depth);
                var cached = chunk.Grid.AsSpan(row * depth, tiles.Width * depth);
                if (!fresh.SequenceEqual(cached))
                {
                    fresh.CopyTo(cached);
                    chunk.NeedsMesh = true;
                    chunk.SolidsDirty = true;
                }
                for (int x = 0; x < tiles.Width; x++)
                    chunk.TileMarks[row + x] = TileMark(tiles.X + x, tiles.Y + y);
            }
            if (chunk.SolidBits == null)
                chunk.SolidsDirty = true;
        }

        // Puts a finished mesh on screen in place of the previous one.
        private void Install(GraphicsDevice gd, ChunkMesh mesh)
        {
            Chunk chunk = mesh.Owner;
            // An edit may have shown a newer mesh while this one was building.
            if (!chunk.Evicted && mesh.Serial > chunk.MeshSerial)
            {
                VertexBuffer buffer = null;
                if (gd == null)
                    chunk.CpuVertices = mesh.Vertices.AsSpan(0, mesh.VertexCount).ToArray();
                else if (mesh.VertexCount > 0)
                {
                    if (!mesh.IsDistant)
                    {
                        var dyn = new DynamicVertexBuffer(gd, typeof(VertexPositionColorTexture), mesh.VertexCount, BufferUsage.WriteOnly);
                        dyn.SetData(mesh.Vertices, 0, mesh.VertexCount, SetDataOptions.Discard);
                        buffer = dyn;
                    }
                    else
                    {
                        buffer = new VertexBuffer(gd, typeof(VertexPositionColorTexture), mesh.VertexCount, BufferUsage.WriteOnly);
                        buffer.SetData(mesh.Vertices, 0, mesh.VertexCount);
                    }
                }
                chunk.Buffer?.Dispose();
                chunk.Buffer = buffer;
                chunk.HasMesh = true;
                chunk.MeshSerial = mesh.Serial;
                chunk.IsDistant = mesh.IsDistant;
                chunk.VertexCount = mesh.VertexCount;
                chunk.HadHeldLight = mesh.HadHeldLight;
                chunk.HeldFieldVersion = mesh.HeldFieldVersion;
                if (!mesh.IsDistant && mesh.VertexCount > 0)
                {
                    int vc = mesh.VertexCount, tc = vc / 3;
                    chunk.BaseVertices = mesh.Vertices.AsSpan(0, vc).ToArray();
                    chunk.StaticColors = mesh.StaticColors.AsSpan(0, vc).ToArray();
                    chunk.LightScales = mesh.LightScales.AsSpan(0, vc).ToArray();
                    chunk.TriCells = mesh.TriCells.AsSpan(0, tc).ToArray();
                    if (chunk.HeldFieldVersion != _heldFieldVersion
                        && ((_heldLightField != null && _heldLightField.Overlaps(chunk.Core)) || chunk.HadHeldLight))
                        _heldDirty = true;
                }
                else
                {
                    chunk.BaseVertices = null;
                    chunk.StaticColors = null;
                    chunk.LightScales = null;
                    chunk.TriCells = null;
                }
                chunk.Ranges = mesh.Ranges.ToArray();
                chunk.Parts = mesh.Parts.ToArray();
                chunk.Bounds = mesh.Bounds;
                chunk.BiomeBg = mesh.BiomeBg;
                Array.Clear(chunk.Live);
                Array.Clear(chunk.Rest);
                foreach (var part in chunk.Parts)
                    if (chunk.Rest[(int)part.Layer] == null)
                    {
                        var ranges = Array.FindAll(chunk.Ranges, r => r.Layer == part.Layer);
                        chunk.Rest[(int)part.Layer] = mesh.Vertices.AsSpan(ranges[0].Start,
                            ranges[^1].Start + ranges[^1].Count - ranges[0].Start).ToArray();
                    }
            }
            mesh.Clear();
            _idleMeshes.Push(mesh);
        }

        private static bool IsDistantClutter(ushort type) => type is TileID.Plants or TileID.Plants2
            or TileID.JunglePlants or TileID.JunglePlants2 or TileID.CorruptPlants or TileID.CrimsonPlants
            or TileID.HallowedPlants or TileID.HallowedPlants2 or TileID.DyePlants or TileID.Cobweb or TileID.Pots;

        // Resolves a grid value's texture and drawing rules once, on the main thread.
        private void LearnCell(ushort cell)
        {
            CellInfo known = _cells[cell];
            if (known.Known && !known.NoTexture && known.Texture is not { IsDisposed: true })
                return;
            ushort type = (ushort)(cell - 1);
            CellInfo learned = new() { Known = true };
            bool furniture = IsFurniture(type), platform = TileID.Sets.Platforms[type];
            if (!furniture && !Main.tileSolidTop[type]) learned.Flags |= CellFlags.Occluder;
            if (Main.tileSolid[type] && !Main.tileSolidTop[type]) learned.Flags |= CellFlags.Solid;
            if (GrassTop3D.IsGrass(type)) learned.Flags |= CellFlags.Grass;
            learned.Mowed = TileID.Sets.Conversion.GolfGrass[type];
            if (IsDistantClutter(type)) learned.Flags |= CellFlags.Clutter;
            if (type is TileID.Cobweb or TileID.Grate or TileID.GrateClosed) learned.Flags |= CellFlags.Cutout;
            if ((learned.Flags & CellFlags.Occluder) != 0)
                learned.Occ = (byte)CellFlags.Occluder;
            // Grass runs along whatever is not solid and opaque: air, props, glass, webs.
            if ((learned.Flags & (CellFlags.Occluder | CellFlags.Solid | CellFlags.Cutout))
                == (CellFlags.Occluder | CellFlags.Solid) && Main.tileBlockLight[type])
                learned.Occ |= (learned.Flags & CellFlags.Grass) != 0
                    ? (byte)(GrassTop3D.Cover | GrassTop3D.Grassy) : GrassTop3D.Cover;
            bool drawn = type != TileID.MinecartTrack && (platform || !Main.tileSolidTop[type] && !furniture);
            if (drawn && type is TileID.Spikes or TileID.WoodenSpikes)
                learned.Flags |= CellFlags.Spikes;
            else if (drawn && !TryGetTileTextureCached(type, out Texture2D tex))
            {
                learned.NoTexture = true; // try again next build
                if (known.NoTexture)
                    return;
            }
            else if (drawn)
            {
                tex = _tileTextures[type];
                learned.Texture = tex;
                learned.Width = tex.Width;
                learned.Height = tex.Height;
                learned.Rect = learned.SideRect = ComputeTileRect(tex);
                if ((learned.Flags & CellFlags.Grass) != 0)
                {
                    learned.TopSlot = GrassTops.Slot(type, tex);
                    if (tex.Width >= 34 && tex.Height >= 16)
                        learned.SideRect = FrameUv(tex, new Rectangle(18, 2, 16, 14));
                }
                learned.Flags |= platform ? CellFlags.Platform : CellFlags.Cube;
            }
            if (known.Known)
                _cells = (CellInfo[])_cells.Clone(); // workers may be reading the old entry
            _cells[cell] = learned;
        }

        internal static Color SurfaceDaylight()
        {
            Color sky = Main.ColorOfTheSkies;
            float brightness = Math.Max(sky.R, Math.Max(sky.G, sky.B)) / 255f;
            return Weather3D.Tinted(Color.Lerp(new Color(44, 51, 76), Color.White,
                Main.dayTime ? Math.Max(.85f, brightness) : Math.Min(.32f, brightness)));
        }

        // 0 for the air that vanilla treats as a source of sunlight whatever is above
        // it (TileLightScanner.ApplySurfaceLight; water counts as open here and dims
        // by its depth instead, see WaterDepth). Closed for walled air.
        private static byte SunStep(int tx, int ty)
        {
            if ((uint)tx >= Main.maxTilesX || (uint)ty >= Main.maxTilesY)
                return Closed;
            Tile t = Main.tile[tx, ty];
            if (!Main.wallLight[t.WallType] && t.WallType is not (73 or 227))
                return t.HasTile && Main.tileSolid[t.TileType] && !Main.tileSolidTop[t.TileType] ? Unlit : Closed;
            return ty <= (int)Main.worldSurface
                && (!t.HasTile || !Main.tileNoSunLight[t.TileType] || t.IsHalfBlock || t.Slope != 0) ? (byte)0 : Unlit;
        }

        private static bool Submerged(int tx, int ty)
        {
            if ((uint)tx >= Main.maxTilesX || (uint)ty >= Main.maxTilesY)
                return false;
            Tile t = Main.tile[tx, ty];
            return t.LiquidAmount > 128 && t.LiquidType == LiquidID.Water;
        }

        // How many tiles of water lie above a point, its own tile included.
        private static byte WaterDepth(int tx, int ty)
        {
            int depth = 0;
            while (depth < MaxWaterDepth && Submerged(tx, ty - depth))
                depth++;
            return (byte)depth;
        }

        // For a grid of tiles: the steps from each one to the nearest open air, in any
        // direction, never through walled air, and the water above that air. Walled
        // tiles then count their steps across the wall, marked Walled so that only the
        // wall takes that light, never what stands in front of it.
        private static void ReadSunSteps(int left, int top, int width, int height, byte[] steps, byte[] water)
        {
            bool wet = false;
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int i = y * width + x, tx = left + x, ty = top + y;
                    steps[i] = SunStep(tx, ty);
                    bool under = Submerged(tx, ty);
                    water[i] = !under ? (byte)0 : y == 0 ? WaterDepth(tx, ty)
                        : (byte)Math.Min(water[i - width] + 1, MaxWaterDepth);
                    wet |= under;
                }
            bool spread = true;
            // A step grows only from the one before, so a pass that finds nothing ends it.
            for (int step = 1; step <= SunReach && spread; step++)
            {
                spread = false;
                int open = step - 1, wall = step == 1 ? 0 : Walled | open;
                for (int y = 1; y < height - 1; y++)
                    for (int x = 1; x < width - 1; x++)
                    {
                        int i = y * width + x, at = steps[i];
                        if (at != Unlit && at != Closed)
                            continue;
                        int from = at == Unlit ? open : wall;
                        if (steps[i - 1] != from && steps[i + 1] != from
                            && steps[i - width] != from && steps[i + width] != from)
                            continue;
                        if (wet && water[i] == 0)
                        {
                            int least = MaxWaterDepth; // the brightest way in
                            if (steps[i - 1] == from) least = Math.Min(least, water[i - 1]);
                            if (steps[i + 1] == from) least = Math.Min(least, water[i + 1]);
                            if (steps[i - width] == from) least = Math.Min(least, water[i - width]);
                            if (steps[i + width] == from) least = Math.Min(least, water[i + width]);
                            water[i] = (byte)least;
                        }
                        steps[i] = (byte)(at == Unlit ? step : Walled | step);
                        spread = true;
                    }
            }
        }

        // What each depth of water lets through: LightingEngine's forest water.
        private static readonly Vector3[] WaterDim = BuildWaterDim();

        private static Vector3[] BuildWaterDim()
        {
            var dim = new Vector3[MaxWaterDepth + 1];
            for (int d = 0; d < dim.Length; d++)
                dim[d] = new Vector3(MathF.Pow(0.8008f, d), MathF.Pow(0.8736f, d), MathF.Pow(0.9237f, d));
            return dim;
        }

        // Full daylight on open air and the first block, fading to the fourth, and
        // dimmed by the water above.
        private static Color SurfaceLight(Color local, Color daylight, int steps, int water)
        {
            if (steps > SunReach) return local;
            float exposure = 1f - Math.Max(0, steps - 1) / (float)SunReach;
            // Weather tints the tile's own light too, or its grey floor would hide a red moon.
            Vector3 tinted = local.ToVector3() * Vector3.Lerp(Vector3.One, Weather3D.LightTint(), exposure);
            return new Color(Vector3.Max(tinted, daylight.ToVector3() * exposure * WaterDim[water]));
        }

        // local plus the daylight its tile gets in this mesh. A wall, and the blocks of
        // a walled tile, also take the light that only travels along walls.
        private static Color Daylit(ChunkMesh chunk, bool underground, int tx, int ty, Color local, bool wall = false)
        {
            if (underground || ty > Main.worldSurface + SunReach)
                return local;
            int i = Math.Clamp(ty - chunk.Core.Y + SunReach, 0, SunHeight - 1) * SunWidth
                + Math.Clamp(tx - chunk.Core.X + SunReach, 0, SunWidth - 1);
            int steps = chunk.SunSteps[i];
            return SurfaceLight(local, chunk.Daylight, wall ? steps & ~Walled : steps, chunk.SunWater[i]);
        }

        private Color PropLight(ChunkMesh chunk, int tx, int ty)
            => Daylit(chunk, _underground, tx, ty, World3D.GetTileLight(tx, ty, PropFloor, _underground));

        private readonly byte[] _pointSteps = new byte[PointSize * PointSize], _pointWater = new byte[PointSize * PointSize];

        // The light of something drawn every frame in tile tx,ty: what a mesh there gets.
        private Color EntityLight(int tx, int ty, float floor, float z)
        {
            Color local = World3D.GetTileLight(tx, ty, floor, _underground);
            if (_underground || ty > Main.worldSurface + SunReach)
                return local;
            if (ty < Relief3D.SkyRow(tx, (int)z, World3D.Depth))
                return SurfaceLight(local, SurfaceDaylight(), 0, 0);
            int steps = SunStep(tx, ty), water;
            if (steps == Closed)
                return local;
            if (steps == 0)
                water = WaterDepth(tx, ty); // in the open: the usual case, one tile read
            else
            {
                ReadSunSteps(tx - SunReach, ty - SunReach, PointSize, PointSize, _pointSteps, _pointWater);
                steps = _pointSteps[_pointSteps.Length / 2];
                water = _pointWater[_pointWater.Length / 2];
            }
            return SurfaceLight(local, SurfaceDaylight(), steps, water);
        }

        // Same as EntityLight plus 3D warm light from held and placed torches at depth z.
        private Color SpriteLight(int tx, int ty, float z, float floor)
            => CaveLight3D.WarmLive(EntityLight(tx, ty, floor, z), tx + 0.5f, -ty - 0.5f, z);

        // Light at the player's hands in first person so the held item agrees with the cave or daylight.
        internal Color SampleHandLight(Player3D player)
        {
            if (player == null)
                return Color.White;
            Vector3 eye = player.Position + new Vector3(0f, Player3D.EyeHeight, 0f);
            return SpriteLight((int)MathF.Floor(eye.X), (int)MathF.Floor(-eye.Y), eye.Z, PropFloor);
        }

        // Main-thread half of a build: copies what the worker reads and emits
        // everything that needs the game (walls, props, doors, trees).
        private ChunkMesh BeginMesh(Chunk chunk, int px, int py)
        {
            ChunkMesh mesh = _idleMeshes.Count > 0 ? _idleMeshes.Pop() : new ChunkMesh();
            chunk.NeedsMesh = false;
            chunk.Props.Clear();
            int depth = World3D.Depth;
            int fromX = chunk.ChunkX * ChunkWidth + ChunkWidth / 2 - px, fromY = chunk.YBand * ChunkHeight + ChunkHeight / 2 - py;
            bool distant = fromX * fromX + fromY * fromY > 104 * 104;
            bool underground = _underground;
            Texture2D biomeBg = _biomeBg;
            mesh.Owner = chunk;
            mesh.Serial = ++_meshSerial;
            mesh.IsDistant = distant;
            mesh.BiomeBg = biomeBg;
            mesh.Core = chunk.Core;
            mesh.Padded = chunk.Padded;
            mesh.Depth = depth;
            mesh.SealedTy = depth > 40 ? (int)Main.worldSurface + 4 : int.MaxValue;
            mesh.Daylight = SurfaceDaylight();
            mesh.GrassLook = GrassTops.Style;
            mesh.PlatformLook = _platformStyle;
            mesh.UndergroundBg = _lastUndergroundBg;
            mesh.SurfaceY = (int)Main.worldSurface;
            if (mesh.UndergroundBg == UndergroundBackgroundStyle.ReliefRock && chunk.Core.Bottom > mesh.SurfaceY)
                mesh.BiomeSlice = BiomeBackground.CaptureUndergroundSlice(chunk.Core, mesh.BiomeSlice);
            else
                mesh.BiomeSlice = null;
            if (mesh.SkyRow.Length != chunk.Core.Width * depth)
                mesh.SkyRow = new short[chunk.Core.Width * depth];
            for (int x = 0; x < chunk.Core.Width; x++)
                for (int z = 0; z < depth; z++)
                    mesh.SkyRow[x * depth + z] = (short)(underground ? -1 : Relief3D.SkyRow(chunk.Core.X + x, z, depth));
            if (!underground && chunk.Core.Top <= Main.worldSurface + SunReach)
                ReadSunSteps(chunk.Core.X - SunReach, chunk.Core.Y - SunReach, SunWidth, SunHeight,
                    mesh.SunSteps, mesh.SunWater);

            mesh.WarmParams = CaveLight3D.CurrentWarm;
            float reach = mesh.WarmParams.Radius;
            BoundingBox box = new(new Vector3(chunk.Core.Left - reach, -chunk.Core.Bottom - reach, -reach),
                new Vector3(chunk.Core.Right + reach, -chunk.Core.Top + reach, depth + reach));
            mesh.LightOrigin = _lightOrigin;
            mesh.HoldingLight = false;
            mesh.HeldField = _heldLightField;
            mesh.HeldFieldVersion = _heldFieldVersion;
            // Around the chunk, not around the player: a mesh built from afar is kept on arrival.
            _chunkLights.Clear();
            World3D.CollectNearbyLightProps(chunk.Core.Center.X, chunk.Core.Center.Y,
                chunk.Core.Width + chunk.Core.Height + (int)MathF.Ceiling(reach), _chunkLights, addVanillaLight: false);
            _chunkLights.RemoveAll(light => box.Contains(light) == ContainmentType.Disjoint);
            mesh.PlacedLights.AddRange(_chunkLights);
            if (mesh.PlacedLights.Count > 0)
            {
                int pad = (int)MathF.Ceiling(reach) + 1;
                int minLx = int.MaxValue, maxLx = int.MinValue;
                int minLy = int.MaxValue, maxLy = int.MinValue;
                int minLz = int.MaxValue, maxLz = int.MinValue;
                for (int li = 0; li < mesh.PlacedLights.Count; li++)
                {
                    Vector3 lp = mesh.PlacedLights[li];
                    int lx = (int)MathF.Floor(lp.X), ly = (int)MathF.Floor(-lp.Y), lz = (int)MathF.Floor(lp.Z);
                    if (lx < minLx) minLx = lx;
                    if (lx > maxLx) maxLx = lx;
                    if (ly < minLy) minLy = ly;
                    if (ly > maxLy) maxLy = ly;
                    if (lz < minLz) minLz = lz;
                    if (lz > maxLz) maxLz = lz;
                }
                int bx0 = Math.Max(chunk.Core.Left - pad, minLx - pad);
                int bx1 = Math.Min(chunk.Core.Right - 1 + pad, maxLx + pad);
                int by0 = Math.Max(chunk.Core.Top - pad, minLy - pad);
                int by1 = Math.Min(chunk.Core.Bottom - 1 + pad, maxLy + pad);
                mesh.PlacedBounds = new Rectangle(bx0, by0, bx1 - bx0 + 1, by1 - by0 + 1);
                mesh.PlacedZ0 = Math.Max(0, minLz - pad);
                mesh.PlacedZ1 = Math.Min(depth - 1, maxLz + pad);
                mesh.SolidWindow = SnapshotSolids(bx0, by0, bx1, by1, depth);
            }

            if (mesh.Grid.Length != chunk.Grid.Length)
                mesh.Grid = new ushort[chunk.Grid.Length];
            chunk.Grid.CopyTo(mesh.Grid, 0);
            if (_cells.Length == 0)
                _cells = new CellInfo[Main.tileSolid.Length + 1];
            ushort last = 0;
            foreach (ushort cell in mesh.Grid)
                if (cell != last)
                {
                    last = cell;
                    if (cell != 0)
                        LearnCell(cell);
                }
            mesh.Cells = _cells;
            ReadTrees(mesh);
            for (int ty = chunk.Padded.Top; ty < chunk.Padded.Bottom; ty++)
                for (int tx = chunk.Padded.Left; tx < chunk.Padded.Right; tx++)
                {
                    int pt = (ty - chunk.Padded.Y) * GridWidth + tx - chunk.Padded.X;
                    if ((uint)tx < Main.maxTilesX && (uint)ty < Main.maxTilesY)
                    {
                        Tile ptile = Main.tile[tx, ty];
                        mesh.HomeLayer[pt] = (byte)Math.Clamp(World3D.Home(tx, ty), 0, depth - 1);
                        mesh.HomeShape[pt] = !ptile.HasTile ? (byte)0
                            : (byte)((ptile.IsHalfBlock ? 5 : (int)ptile.Slope) | (ptile.IsActuated ? 0x80 : 0));
                    }
                    else
                    {
                        mesh.HomeLayer[pt] = (byte)(depth / 2);
                        mesh.HomeShape[pt] = 0;
                    }
                }
            mesh.RampDrop = Ramps3D.DropOf(_groundShape);
            if (mesh.RampDrop > 0f)
                ReadRamps(mesh);
            if (World3D.HasActuatedOffHome)
                World3D.CopyActuatedOffHome(chunk.Core.Left, chunk.Core.Top, chunk.Core.Right - 1, chunk.Core.Bottom - 1, mesh.ActuatedOffHome);
            else
                mesh.ActuatedOffHome.Clear();

            for (int ty = chunk.Core.Top; ty < chunk.Core.Bottom; ty++)
                for (int tx = chunk.Core.Left; tx < chunk.Core.Right; tx++)
                    EmitColumn(mesh, tx, ty, distant, underground, biomeBg);
            return mesh;
        }

        // Where natural ground must stay square: under props, by water and where blocks were placed.
        private static void ReadRamps(ChunkMesh mesh)
        {
            int depth = mesh.Depth, stepX = depth + 2;
            mesh.RampMarks.Clear();
            Array.Clear(mesh.Air);
            bool actuated = World3D.HasActuatedOffHome;
            for (int tile = 0; tile < GridWidth * GridHeight; tile++)
            {
                int tx = mesh.Padded.X + tile % GridWidth, ty = mesh.Padded.Y + tile / GridWidth, row = tile * stepX + 1;
                if ((uint)tx >= Main.maxTilesX || (uint)ty >= Main.maxTilesY)
                    continue;
                int home = mesh.HomeLayer[tile];
                ushort cell = mesh.Grid[tile * depth + home];
                if (cell != 0 && (mesh.HomeShape[tile] & 0x80 | (World3D.IsPlaced(tx, ty, home) ? 1 : 0)) != 0)
                    mesh.RampMarks.Add((row + home, Ramps3D.Rigid));
                else if (cell != 0 && Ramps3D.StateOf((ushort)(cell - 1)) == Ramps3D.Ground)
                    mesh.HomeShape[tile] = 0; // the 2D slope gives way to the 3D one
                mesh.Air[tile] = Ramps3D.WetColumn(tx, ty) ? Ramps3D.Wet : Ramps3D.Open;
                int prop = Ramps3D.PropLayer(tx, ty);
                if (prop >= 0 && prop < depth)
                    mesh.RampMarks.Add((row + prop, Ramps3D.Prop));
                bool edited = World3D.ColumnEdited(tx, ty), island = SkyIsland3D.IsInsideIsland(tx, ty), hive = Beehive3D.ColumnHasHoney(tx, ty);
                if (!edited && !island && !hive && !actuated)
                    continue;
                for (int z = 0; z < depth; z++)
                    if (edited && World3D.HasPlacedProp(tx, ty, z))
                        mesh.RampMarks.Add((row + z, Ramps3D.Prop));
                    else if (island && SkyIsland3D.TryGetWater(tx, ty, z, out _, out _))
                        mesh.RampMarks.Add((row + z, Ramps3D.Wet));
                    else if (hive && Beehive3D.TryQueryLiquid(tx, ty, z, out bool hasHoney, out _, out _) && hasHoney)
                        mesh.RampMarks.Add((row + z, Ramps3D.Wet));
                    else if (edited && z != home && World3D.IsPlaced(tx, ty, z) || actuated && World3D.IsActuated(tx, ty, z))
                        mesh.RampMarks.Add((row + z, Ramps3D.Rigid));
            }
        }

        // Everything in one tile column except its voxels.
        private void EmitColumn(ChunkMesh chunk, int tx, int ty, bool distant, bool underground, Texture2D biomeBg)
        {
            int depth = chunk.Depth;
            int tile = (ty - chunk.Padded.Y) * GridWidth + tx - chunk.Padded.X;
            CellInfo[] cells = chunk.Cells;
            ushort[] grid = chunk.Grid;
            bool IsSolid(int z) => (cells[grid[tile * depth + z]].Flags & CellFlags.Solid) != 0;
            // Out-of-world rows are empty cells and count as exposed.
            bool IsExposedBelow(int z) => (cells[grid[(tile + GridWidth) * depth + z]].Flags & CellFlags.Occluder) == 0;

            Tile t = Main.tile[tx, ty];
            bool overridden = _overrideColumns.Contains((tx, ty));
            bool flatBiome = chunk.UndergroundBg == UndergroundBackgroundStyle.Today;
            bool biome = flatBiome && biomeBg is { IsDisposed: false, Width: > 0, Height: > 0 } && ty >= (int)Main.worldSurface;
            bool reliefLit = chunk.UndergroundBg == UndergroundBackgroundStyle.ReliefRock && ty >= chunk.SurfaceY;
            chunk.HomeCell[tile] = t.HasTile ? t.TileType + 1 : 0;
            chunk.HomeFrameY[tile] = t.TileFrameY;
            chunk.Paint[tile] = t.HasTile && t.TileColor != 0 && GrassTop3D.IsGrass(t.TileType)
                ? PaintedGrass(chunk.Owner, t.TileType, t.TileColor) : default;
            if (!t.HasTile && t.WallType == WallID.None && !overridden && !biome && !reliefLit
                && grid.AsSpan(tile * depth, depth).IndexOfAnyExcept((ushort)0) < 0)
                return; // open sky

            Color local = World3D.GetTileLight(tx, ty, underground ? CaveLight3D.OldBlockFloor : 0.35f, underground);
            // Blocks in walled air are what the wall looks like in 3D, so they take its
            // light; doors and tracks stand in front of it, like the other props.
            chunk.TileLight[tile] = Daylit(chunk, underground, tx, ty, local, wall: true);
            Color tileLight = Daylit(chunk, underground, tx, ty, local);
            if (biome)
            {
                // World-locked 16px-per-tile UVs; PointWrap tiles seamlessly.
                UVRect biomeUv = new(
                    tx * 16f / biomeBg.Width, ty * 16f / biomeBg.Height,
                    (tx + 1) * 16f / biomeBg.Width, (ty + 1) * 16f / biomeBg.Height);
                // On the glass, behind every block: caves reach any depth.
                float zBackBiome = depth + 0.03f;
                if (!IsSolid(depth - 1))
                {
                    Color shade = World3D.GetTileLight(tx, ty, underground ? 0.02f : 0.25f) * 0.48f;
                    shade.A = 255;
                    EmitLitQuad(chunk.BucketInfo(Layer.BiomeBack), new(tx, -ty - 1, zBackBiome), new(tx + 1, -ty - 1, zBackBiome),
                        new(tx + 1, -ty, zBackBiome), new(tx, -ty, zBackBiome),
                        Vector2.UnitY, Vector2.One, Vector2.UnitX, Vector2.Zero, shade,
                        new Color(new Vector3(0.48f)), VoxelLight3D.PackCell(tx - chunk.Core.Left, ty - chunk.Core.Top, depth - 1), biomeUv);
                }
                const float zFrontBiome = -0.03f;
                if (!IsSolid(0))
                {
                    Color shade = World3D.GetTileLight(tx, ty, underground ? 0.02f : 0.25f) * 0.48f;
                    shade.A = 255;
                    EmitLitQuad(chunk.BucketInfo(Layer.BiomeFront), new(tx + 1, -ty - 1, zFrontBiome), new(tx, -ty - 1, zFrontBiome),
                        new(tx, -ty, zFrontBiome), new(tx + 1, -ty, zFrontBiome),
                        Vector2.One, Vector2.UnitY, Vector2.Zero, Vector2.UnitX, shade,
                        new Color(new Vector3(0.48f)), VoxelLight3D.PackCell(tx - chunk.Core.Left, ty - chunk.Core.Top, 0), biomeUv);
                }
            }
            // DiscWall: the real Sunplate shell at HomeZ ± 6 encloses the house;
            // generic RoomZMin/RoomZMax quads would float inside it.
            if (t.WallType != WallID.None && t.WallType != WallID.DiscWall && !DungeonEntrance3D.At(tx, ty, World3D.Depth).Owned)
            {
                // Suppress floating sky ribbons: Living walls above the
                // surface with no solid LivingWood enclosure on >=2 sides.
                bool skyRibbon = ty < (int)Main.worldSurface
                    && t.WallType is WallID.LivingLeaf or WallID.LivingWood or WallID.LivingWoodUnsafe
                    && CountSolidLivingNeighbors(tx, ty) < 2;
                // Nor the walls inside a sky island's cloud: the island is round, far from the glass.
                skyRibbon |= t.WallType == WallID.Cloud && ty < (int)Main.worldSurface
                    && Natural3D.At(tx, ty).WallType == WallID.Cloud;
                Texture2D wall = skyRibbon ? null : LoadWallTexture(t.WallType);
                if (wall != null)
                {
                    Rectangle crop = new(t.WallFrameX + 8, t.WallFrameY + 8, 16, 16);
                    if (!Fits(wall, crop))
                        crop = new Rectangle(0, 0, 16, 16);
                    UVRect wallUv = FrameUv(wall, crop);
                    Color wallLight = Daylit(chunk, underground, tx, ty,
                        World3D.GetTileLight(tx, ty, underground ? CaveLight3D.OldWallFloor : 0.35f, underground), wall: true) * 0.72f;
                    bool isRoom = World3D.IsRoomWallTile(tx, ty);
                    float zFront, zBack;
                    int frontVoxel, backVoxel;
                    if (isRoom)
                    {
                        // Flush inside the cozy room, not 18 apart.
                        int off = World3D.Home(tx, ty) - World3D.HomeZ;
                        frontVoxel = Math.Max(0, World3D.RoomZMin + off - 1);
                        backVoxel = Math.Min(depth - 1, World3D.RoomZMax + off + 1);
                        zFront = frontVoxel + 1.04f;
                        zBack = backVoxel - 0.04f;
                    }
                    else
                    {
                        zFront = 0.04f;
                        zBack = WallZ;
                        frontVoxel = 0;
                        backVoxel = depth - 1;
                    }
                    // No wall stands on the glass above land that slopes down to it.
                    Color wallScale = new(0.72f, 0.72f, 0.72f);
                    if (!IsSolid(backVoxel) && (isRoom || !Relief3D.Uncovered(tx, ty, backVoxel, depth)))
                    {
                        Color shade = wallLight;
                        shade.A = 255;
                        bool contactBack = !IsExposedBelow(backVoxel);
                        uint cell = VoxelLight3D.PackCell(tx - chunk.Core.Left, ty - chunk.Core.Top, backVoxel);
                        EmitLitQuad(chunk.BucketInfo(Layer.WallBack, t.WallType, wall), new(tx, -ty - 1, zBack), new(tx + 1, -ty - 1, zBack),
                            new(tx + 1, -ty, zBack), new(tx, -ty, zBack),
                            Vector2.UnitY, Vector2.One, Vector2.UnitX, Vector2.Zero, shade, wallScale, cell, wallUv, contactBack);
                    }
                    if (!IsSolid(frontVoxel) && (isRoom || !Relief3D.Uncovered(tx, ty, frontVoxel, depth)))
                    {
                        Color shade = wallLight;
                        shade.A = 255;
                        bool contactFront = !IsExposedBelow(frontVoxel);
                        uint cell = VoxelLight3D.PackCell(tx - chunk.Core.Left, ty - chunk.Core.Top, frontVoxel);
                        EmitLitQuad(chunk.BucketInfo(Layer.WallFront, t.WallType, wall), new(tx + 1, -ty - 1, zFront), new(tx, -ty - 1, zFront),
                            new(tx, -ty, zFront), new(tx + 1, -ty, zFront),
                            Vector2.One, Vector2.UnitY, Vector2.Zero, Vector2.UnitX, shade, wallScale, cell, wallUv, contactFront);
                    }
                }
            }

            var models = chunk.BucketInfo(Layer.Models);
            // 3D placed props on any Z layer (PlaceProp overrides).
            // HomeZ vanilla tiles are drawn below; skip only the exact
            // duplicate when the vanilla tile is the same prop.
            for (int oz = 0; overridden && oz < depth; oz++)
            {
                if (!World3D.TryGetOverride(tx, ty, oz, out ushort propType))
                    continue;
                if (propType == TileID.MinecartTrack || (distant && IsDistantClutter(propType)))
                    continue;
                if (propType is TileID.ClosedDoor or TileID.OpenDoor)
                {
                    if (oz != World3D.HomeOf(tx, ty) || !t.HasTile || t.TileType is not (TileID.ClosedDoor or TileID.OpenDoor))
                    {
                        bool below = World3D.TryGetOverride(tx, ty + 1, oz, out ushort belowType) && belowType == propType;
                        if (!below)
                        {
                            int doorStyle = 0, doorFrameX = 0;
                            if (Door3D.TryFindAt(tx, ty, oz, out var door3D))
                            {
                                doorStyle = door3D.Style;
                                doorFrameX = door3D.SwingDir < 0 ? 36 : 0;
                            }
                            EmitDoorModel(chunk, models, tx, ty, oz, propType == TileID.OpenDoor, doorFrameX, doorStyle, tileLight, widthZ: 1f);
                        }
                    }
                    continue;
                }
                if (propType is TileID.TallGateClosed or TileID.TallGateOpen)
                {
                    if (oz != World3D.HomeOf(tx, ty) || !t.HasTile || t.TileType is not (TileID.TallGateClosed or TileID.TallGateOpen))
                    {
                        bool below = World3D.TryGetOverride(tx, ty + 1, oz, out ushort belowType) && belowType == propType;
                        if (!below)
                            EmitTallGateModel(chunk, tx, ty, oz, propType == TileID.TallGateOpen, tileLight, widthZ: 1f);
                    }
                    continue;
                }
                if (propType < Main.tileSolid.Length && propType < Main.tileSolidTop.Length
                    && Main.tileSolid[propType] && !Main.tileSolidTop[propType])
                    continue; // solid cube, drawn with the voxels
                if (propType < TileID.Sets.Platforms.Length && TileID.Sets.Platforms[propType])
                    continue; // platform, drawn with the voxels
                if (oz == World3D.HomeOf(tx, ty) && t.HasTile && t.TileType == propType)
                    continue;
                int modelFx = Chest3D.TryGetPlaced(tx, ty, oz, out var placedChest) ? placedChest.Style * 36 : 0;
                int modelFy = propType == TileID.Torches ? 22 * SmartTools3D.TorchStyle(tx, ty, oz) : 0;
                if (EmitModelAt(chunk, models, propType, modelFx, modelFy, tx, ty, oz + 0.5f, 0))
                    continue;
                if (!TryGetTileTextureCached(propType, out Texture2D overrideTex))
                    continue;
                int frameSize = propType is TileID.Torches or TileID.Trees ? 20 : 16;
                var overrideBucket = chunk.PropBucketInfo(propType);
                // A recorded station is one override for its whole footprint.
                Point size = new(1, 1), frame = Point.Zero;
                Terraria.ObjectData.TileObjectData layout = null;
                if (Crafting3D.TryGetPlaced(tx, ty, oz, out var station) && station.Type == propType)
                {
                    size = new(station.Width, station.Height);
                    layout = Terraria.ObjectData.TileObjectData.GetTileData(propType, station.Style);
                    frame = StyleFrame(layout, station.Style);
                }
                else if (placedChest != null && placedChest.Type == propType)
                {
                    size = new(placedChest.Width, placedChest.Height);
                    layout = Terraria.ObjectData.TileObjectData.GetTileData(propType, placedChest.Style);
                    frame = StyleFrame(layout, placedChest.Style);
                }
                for (int row = 0, frameY = frame.Y; row < size.Y; frameY += RowHeight(layout, row), row++)
                    for (int column = 0; column < size.X; column++)
                    {
                        int cx = tx + column, cy = ty + row;
                        Rectangle source = new(frame.X + column * ColumnWidth(layout), frameY, frameSize, frameSize);
                        if (!Fits(overrideTex, source))
                            continue;
                        UVRect overrideRect = FrameUv(overrideTex, source);
                        Color overrideLight = PropLight(chunk, cx, cy);
                        uint cell = VoxelLight3D.PackCell(cx - chunk.Core.Left, cy - chunk.Core.Top, oz);
                        int start = overrideBucket.Faces.Count;
                        if (IsFurniture(propType))
                        {
                            float fz = oz + 0.5f;
                            EmitQuad(overrideBucket.Faces,
                                new Vector3(cx, -(cy + 1), fz), new Vector3(cx + 1f, -(cy + 1), fz),
                                new Vector3(cx + 1f, -cy, fz), new Vector3(cx, -cy, fz),
                                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f), new Vector2(0f, 0f),
                                overrideLight, overrideRect);
                        }
                        else
                        {
                            EmitCrossedProp(overrideBucket.Faces, cx, cy, oz + 0.5f, overrideRect, overrideLight, propType == TileID.Trees);
                        }
                        overrideBucket.TagUniform(start, Color.White, cell);
                    }
            }

            if (t.HasTile && t.TileType is TileID.ClosedDoor or TileID.OpenDoor)
            {
                bool open = t.TileType == TileID.OpenDoor;
                bool below = ty + 1 < Main.maxTilesY && Main.tile[tx, ty + 1].HasTile
                    && Main.tile[tx, ty + 1].TileType == t.TileType;
                bool left = open && tx > 0 && Main.tile[tx - 1, ty].HasTile
                    && Main.tile[tx - 1, ty].TileType == TileID.OpenDoor;
                if (!below && !left)
                {
                    // A door that opens left has its hinge in the right column.
                    int style = open
                        ? t.TileFrameY / 54 + (t.TileFrameX / 72) * 36
                        : t.TileFrameY / 54 + (t.TileFrameX / 54) * 36;
                    int frameX = open ? t.TileFrameX % 72 : t.TileFrameX % 54;
                    EmitDoorModel(chunk, models, open && frameX >= 36 ? tx + 1 : tx, ty, World3D.HomeOf(tx, ty),
                        open, frameX, style, tileLight);
                }
                return;
            }
            if (t.HasTile && t.TileType is TileID.TallGateClosed or TileID.TallGateOpen)
            {
                bool below = ty + 1 < Main.maxTilesY && Main.tile[tx, ty + 1].HasTile
                    && Main.tile[tx, ty + 1].TileType == t.TileType;
                if (!below)
                    EmitTallGateModel(chunk, tx, ty, World3D.HomeOf(tx, ty), t.TileType == TileID.TallGateOpen, tileLight);
                return;
            }

            if (t.HasTile && t.TileType == TileID.MinecartTrack)
            {
                EmitTrack(chunk, models, tx, ty, tileLight);
                return;
            }

            if (!t.HasTile || TileID.Sets.Platforms[t.TileType] || (distant && IsDistantClutter(t.TileType)))
                return;
            bool furniture = IsFurniture(t.TileType)
                || (!World3D.IsTree(t.TileType) && Main.tileFrameImportant[t.TileType]
                    && Terraria.ObjectData.TileObjectData.GetTileData(t) is { } data
                    && (data.Width > 1 || data.Height > 1));
            if (Main.tileSolid[t.TileType] && !Main.tileSolidTop[t.TileType] && !furniture)
                return;

            float zCenter = World3D.GetPropZ(tx, ty, t.TileType, out int facingSign);
            chunk.Owner.Props.Add((tx, ty, t.TileType, zCenter));
            if (t.TileType == TileID.Cobweb)
            {
                EmitWeb(chunk, tx, ty);
                return;
            }
            if (EmitModelAt(chunk, models, t.TileType, t.TileFrameX, t.TileFrameY, tx, ty, zCenter, facingSign))
                return;

            if (TryGetTileTextureCached(t.TileType, out Texture2D propTex)
                && ComputeFrameRect(propTex, t, tx, ty, out UVRect propRect))
            {
                var propBucket = chunk.PropBucketInfo(t.TileType);
                bool selfLit = t.TileType is TileID.MushroomPlants or TileID.ManaCrystal;
                Color propLight = t.TileType == TileID.MushroomPlants ? new Color(140, 195, 255)
                    : t.TileType == TileID.ManaCrystal ? Color.White
                    : PropLight(chunk, tx, ty);
                uint propCell = selfLit ? VoxelLight3D.NoCell
                    : VoxelLight3D.PackCell(tx - chunk.Core.Left, ty - chunk.Core.Top, (int)MathF.Floor(zCenter));
                if (t.TileType != TileID.Trees && World3D.IsTree(t.TileType))
                {
                    EmitTree(chunk, propBucket, t, tx, ty, zCenter, propRect, propLight, propCell);
                    return;
                }
                int start = propBucket.Faces.Count;
                if (furniture)
                {
                    float fz = zCenter;
                    EmitQuad(propBucket.Faces,
                        new Vector3(tx, -(ty + 1), fz), new Vector3(tx + 1f, -(ty + 1), fz),
                        new Vector3(tx + 1f, -ty, fz), new Vector3(tx, -ty, fz),
                        new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f), new Vector2(0f, 0f),
                        propLight, propRect);
                }
                else
                {
                    EmitCrossedProp(propBucket.Faces, tx, ty, zCenter, propRect, propLight, t.TileType == TileID.Trees);
                    if (t.TileType == TileID.Trees)
                        Capture(chunk, propBucket.Faces, start, PartKind.Trunk, tx, ty);
                }
                if (!selfLit)
                    propBucket.TagUniform(start, Color.White, propCell);

                if (t.TileType == TileID.Trees)
                    EmitFoliage(chunk, t, tx, ty, propLight, propCell);
            }
        }

        // A web is meshed once, by the tile its hub is on.
        private void EmitWeb(ChunkMesh chunk, int tx, int ty)
        {
            Cobweb3D.Web web = Cobweb3D.Find(tx, ty);
            if (web.HubX != tx || web.HubY != ty)
                return;
            Color shade = PropLight(chunk, tx, ty);
            Color Light(Vector3 at) => shade;
            var info = chunk.BucketInfo(Layer.Web, TileID.Cobweb);
            var bucket = info.Faces;
            int start = bucket.Count;
            if (_webStyle == WebStyle.Round)
                Cobweb3D.EmitRound(bucket, web, Light);
            else if (TryGetTileTextureCached(TileID.Cobweb, out Texture2D sheet))
                Cobweb3D.EmitTuft(bucket, web, (x, y) => ComputeFrameRect(sheet, Main.tile[x, y], x, y, out UVRect rect) ? rect : default, Light);
            // Torches light it patch by patch; what hangs past the chunk takes the light at the edge.
            Color scale = _webStyle == WebStyle.Round ? Color.White : Color.White * 0.5f;
            for (int i = start; i + 6 <= bucket.Count; i += 6)
            {
                Vector3 mid = (bucket[i].Position + bucket[i + 2].Position) * 0.5f;
                info.AddQuadMeta(i, scale, VoxelLight3D.PackCell(
                    Math.Clamp((int)MathF.Floor(mid.X) - chunk.Core.Left, -1, ChunkWidth),
                    Math.Clamp((int)MathF.Floor(-mid.Y) - chunk.Core.Top, -1, ChunkHeight),
                    Math.Clamp((int)mid.Z, 0, chunk.Depth - 1)));
            }
        }

        // Vanilla renders painted sheets a frame or more after they are first asked
        // for. Until then the grass is drawn unpainted, and the chunk waits.
        private (byte Color, int Slot, Texture2D Sheet) PaintedGrass(Chunk chunk, ushort type, byte paint)
        {
            if (!TryGetTileTextureCached(type, out Texture2D plain))
                return default;
            Texture2D painted = GrassTops.PaintedSheet(type, paint);
            if (painted == null)
            {
                _awaitingPaint.Add((chunk, type, paint));
                return default;
            }
            return (paint, GrassTops.Slot(type, plain, paint, painted), painted);
        }

        private void CheckAwaitedPaint()
        {
            if (_awaitingPaint.Count == 0)
                return;
            _awaitingPaint.RemoveWhere(wait =>
            {
                if (wait.Chunk.Evicted)
                    return true;
                if (GrassTops.PaintedSheet(wait.Type, wait.Paint) == null)
                    return false;
                return wait.Chunk.NeedsMesh = true;
            });
        }

        // Worker half of a build: the faces of every visible voxel, then the final
        // vertex array. Reads only `mesh`; never Main, World3D or a GraphicsDevice.
        private static void BuildVoxels(ChunkMesh mesh)
        {
            // Occluders has one empty layer on each side in z, so neighbours are
            // plain index steps: 1 in z, stepX in tx, stepY in ty.
            int depth = mesh.Depth, stepX = depth + 2, stepY = GridWidth * stepX;
            CellInfo[] cells = mesh.Cells;
            ushort[] grid = mesh.Grid;
            if (mesh.Occluders.Length != GridHeight * stepY)
                mesh.Occluders = new byte[GridHeight * stepY];
            byte[] occ = mesh.Occluders;
            for (int tile = 0; tile < GridWidth * GridHeight; tile++)
            {
                for (int z = 0, from = tile * depth, to = tile * stepX + 1; z < depth; z++)
                    occ[to + z] = cells[grid[from + z]].Occ;
                int tileHome = mesh.HomeLayer[tile];
                if (tileHome < depth && (mesh.HomeShape[tile] & 0x7F) != 0)
                    occ[tile * stepX + 1 + tileHome] = 0;
            }
            byte[] ramps = null;
            if (mesh.RampDrop > 0f)
            {
                if (mesh.Ramps.Length != occ.Length)
                    mesh.Ramps = new byte[occ.Length];
                ramps = mesh.Ramps;
                for (int tile = 0; tile < GridWidth * GridHeight; tile++)
                {
                    byte air = mesh.Air[tile];
                    for (int z = 0, from = tile * depth, to = tile * stepX + 1; z < depth; z++)
                    {
                        ushort cell = grid[from + z];
                        byte state = cell == 0 ? Ramps3D.Open : Ramps3D.StateOf((ushort)(cell - 1));
                        ramps[to + z] = state == Ramps3D.Open ? air : state;
                    }
                }
                foreach (var (at, state) in mesh.RampMarks)
                    if (state == Ramps3D.Rigid ? ramps[at] == Ramps3D.Ground : ramps[at] == Ramps3D.Open)
                        ramps[at] = state;
            }

            if (mesh.UndergroundBg == UndergroundBackgroundStyle.ReliefRock && mesh.BiomeSlice != null)
                BiomeBackground3D.EmitReliefChunk(mesh, mesh.BiomeSlice, mesh.SurfaceY);

            VoxelLight3D.LightField placedField = null;
            if (mesh.PlacedLights.Count > 0 && mesh.SolidWindow != null)
            {
                Rectangle pb = mesh.PlacedBounds;
                placedField = VoxelLight3D.Propagate(mesh.SolidWindow, pb.Left, pb.Top, mesh.PlacedZ0,
                    pb.Right - 1, pb.Bottom - 1, mesh.PlacedZ1,
                    CollectionsMarshal.AsSpan(mesh.PlacedLights), in mesh.WarmParams, isHeld: false, copyOutput: false);
                if (!placedField.HasAnyLight)
                    placedField = null;
                else
                    mesh.ApplyFieldToBuckets(placedField);
            }

            var grassTops = mesh.BucketInfo(Layer.GrassTop);
            ChunkMesh.BucketData bucket = null;
            ushort bucketCell = 0;
            byte bucketPaint = 0;
            for (int ty = mesh.Core.Top; ty < mesh.Core.Bottom; ty++)
            {
                for (int tx = mesh.Core.Left; tx < mesh.Core.Right; tx++)
                {
                    int tile = (ty - mesh.Padded.Y) * GridWidth + tx - mesh.Padded.X;
                    var column = grid.AsSpan(tile * depth, depth);
                    int first = column.IndexOfAnyExcept((ushort)0);
                    if (first < 0)
                        continue;
                    Color tileLight = mesh.TileLight[tile];
                    bool isSealed = ty >= mesh.SealedTy;
                    for (int z = first; z < depth; z++)
                    {
                        ushort cell = column[z];
                        if (cell == 0)
                            continue;
                        ref readonly CellInfo info = ref cells[cell];
                        CellFlags flags = info.Flags;
                        if ((flags & (CellFlags.Cube | CellFlags.Platform | CellFlags.Spikes)) == 0
                            || (mesh.IsDistant && (flags & CellFlags.Clutter) != 0))
                            continue;
                        int i = tile * stepX + z + 1;
                        if ((flags & CellFlags.Platform) == 0
                            && (occ[i - 1] & occ[i + 1] & occ[i - stepX] & occ[i + stepX] & occ[i - stepY] & occ[i + stepY]) != 0)
                            continue; // buried
                        // Land that slopes away from the middle has its own sky, unlike its 2D tile.
                        Color own = tileLight;
                        int sky = mesh.SkyRow[(tx - mesh.Core.Left) * depth + z];
                        if (sky >= 0 && ty - sky < SunReach)
                            own = new Color(Vector3.Max(tileLight.ToVector3(),
                                SurfaceLight(tileLight, mesh.Daylight, ty - sky + 1, 0).ToVector3()));
                        ushort type = (ushort)(cell - 1);
                        float lightScale = 1f;
                        if (mesh.Trees != null)
                            own = TreeVoxel(mesh, own, type, tx, ty, z, occ, i, stepX, stepY, placedField, out lightScale);
                        int tileHome = mesh.HomeLayer[tile];
                        byte homeMeta = z == tileHome && mesh.HomeCell[tile] == cell ? mesh.HomeShape[tile] : (byte)0;
                        bool actuated = (homeMeta & 0x80) != 0
                            || (z != tileHome && mesh.ActuatedOffHome.Count != 0 && mesh.ActuatedOffHome.Contains(World3D.VoxelKey(tx, ty, z)));
                        if (actuated)
                        {
                            own = new Color((byte)(own.R * 0.4f), (byte)(own.G * 0.4f), (byte)(own.B * 0.4f), own.A);
                            lightScale *= 0.4f;
                        }
                        if ((flags & CellFlags.Spikes) != 0)
                        {
                            float w = placedField != null ? placedField.SampleWeight(tx, ty, z) : 0f;
                            Color lit = w > 0f ? placedField.ApplyTo(own, w) : own;
                            uint packed = VoxelLight3D.PackCell(tx - mesh.Core.Left, ty - mesh.Core.Top, z);
                            EmitSpikes(mesh.BucketInfo(Layer.Models), tx, ty, z, type == TileID.WoodenSpikes, lit, packed,
                                occ[i - stepY] == 0, occ[i + stepY] == 0, occ[i - stepX] == 0, occ[i + stepX] == 0,
                                occ[i + 1] == 0, occ[i - 1] == 0);
                            continue;
                        }
                        // Paint belongs to the 2D tile and follows it through the depth.
                        byte paint = (flags & CellFlags.Grass) != 0 && mesh.HomeCell[tile] == cell ? mesh.Paint[tile].Color : (byte)0;
                        if (cell != bucketCell || paint != bucketPaint)
                        {
                            (bucketCell, bucketPaint) = (cell, paint);
                            bucket = (flags & (CellFlags.Platform | CellFlags.Cutout)) != 0 ? mesh.PropBucketInfo(type)
                                : mesh.BucketInfo(Layer.Opaque, type, paint == 0 ? null : mesh.Paint[tile].Sheet, paint);
                        }
                        if ((flags & CellFlags.Platform) != 0)
                        {
                            int row = mesh.HomeCell[tile] == cell ? mesh.HomeFrameY[tile] : 0;
                            if (row < 0 || row + 8 > info.Height)
                                row = 0;
                            if (info.Width >= 16 && info.Height >= 8)
                            {
                                float w = placedField != null ? placedField.SampleWeight(tx, ty, z) : 0f;
                                Color lit = w > 0f ? placedField.ApplyTo(own, w) : own;
                                uint packed = VoxelLight3D.PackCell(tx - mesh.Core.Left, ty - mesh.Core.Top, z);
                                EmitPlatformSlab(bucket, mesh.BucketInfo(Layer.Models, type, info.Texture), mesh.BucketInfo(Layer.Floor, type), tx, ty, z, row, info.Width, info.Height, lit, packed,
                                    mesh.PlatformLook, grid, cells, tile, depth);
                            }
                            continue;
                        }
                        // Sealed rock is solid out to the glass. Nothing inside can see
                        // its outermost faces, and they would block the diorama camera.
                        byte shape = (byte)(homeMeta & 0x7F);
                        if (shape != 0)
                            EmitShapedVoxelFaces(bucket, tx, ty, z, shape, info, own,
                                isSealed && z == 0, isSealed && z == depth - 1, placedField, mesh.Core, lightScale);
                        else if (ramps != null && ramps[i] == Ramps3D.Ground && EmitRamp(bucket, grassTops, tx, ty, z, info, own,
                            paint == 0 ? info.TopSlot : mesh.Paint[tile].Slot, mesh.GrassLook, occ, ramps, mesh.RampDrop, i, stepX, stepY,
                            placedField, mesh.Core, lightScale, isSealed && z == 0, isSealed && z == depth - 1))
                            continue;
                        else
                            EmitVoxelFaces(bucket.Faces, tx, ty, z, info, own, grassTops.Faces,
                                paint == 0 ? info.TopSlot : mesh.Paint[tile].Slot, mesh.GrassLook, occ, i, stepX, stepY,
                                isSealed && z == 0, isSealed && z == depth - 1,
                                bucket, grassTops, placedField, mesh.Core, lightScale);
                    }
                }
            }
            mesh.Pack();
            if (!mesh.IsDistant && mesh.VertexCount > 0 && mesh.HeldField != null && mesh.HeldField.Overlaps(mesh.Core))
                mesh.HadHeldLight = VoxelLight3D.RecolorVertices(mesh.Vertices, mesh.StaticColors,
                    mesh.LightScales, mesh.TriCells, mesh.VertexCount, mesh.Core, mesh.HeldField, mesh.Vertices);
        }

        private Texture2D TextureOf(Chunk chunk, in DrawRange range)
        {
            switch (range.Layer)
            {
                case Layer.GrassTop: return GrassTops.Texture;
                case Layer.Models: return range.Texture ?? _whiteTexture;
                case Layer.BiomeBack or Layer.BiomeFront or Layer.BiomeBlendBack or Layer.BiomeBlendFront:
                    return range.Texture ?? chunk.BiomeBg;
                case Layer.WallBack or Layer.WallFront: return range.Texture;
                case Layer.TreeTop: return range.Texture;
                case Layer.Web when _webStyle == WebStyle.Round: return _webTexture;
                default: // painted grass brings its own sheet
                    if (range.Texture is { IsDisposed: false } painted)
                        return painted;
                    return _tileTextures.TryGetValue(range.Type, out Texture2D tex) ? tex : null;
            }
        }

        // Draws layers first..last of every visible chunk with the current device state.
        private void DrawLayers(GraphicsDevice gd, Effect effect, Layer first, Layer last, Layer? skip = null)
        {
            foreach (Chunk chunk in _visibleChunks)
            {
                bool bound = false;
                Layer? layer = null;
                int layerStart = 0;
                foreach (ref readonly DrawRange range in chunk.Ranges.AsSpan())
                {
                    if (layer != range.Layer)
                        (layer, layerStart) = (range.Layer, range.Start);
                    if (range.Layer < first || range.Layer > last || range.Layer == skip
                        || TextureOf(chunk, range) is not { IsDisposed: false } texture)
                        continue;
                    if (effect == _effect) _effect.Texture = texture;
                    else _propEffect.Texture = texture;
                    var live = chunk.Live[(int)range.Layer];
                    if (live != null)
                        gd.SetVertexBuffer(null);
                    else if (!bound)
                        gd.SetVertexBuffer(chunk.Buffer);
                    bound = live == null;
                    foreach (EffectPass pass in effect.CurrentTechnique.Passes)
                    {
                        pass.Apply();
                        if (live != null)
                            gd.DrawUserPrimitives(PrimitiveType.TriangleList, live, range.Start - layerStart, range.Count / 3);
                        else
                            gd.DrawPrimitives(PrimitiveType.TriangleList, range.Start, range.Count / 3);
                    }
                }
            }
            // A buffer left bound breaks the next DrawUserPrimitives (D3D11 input layout).
            gd.SetVertexBuffer(null);
        }

        private void DrawBoxes(GraphicsDevice gd, VertexPositionColorTexture[] vertices, int count)
        {
            if (count == 0)
                return;
            foreach (EffectPass pass in _effect.CurrentTechnique.Passes)
            {
                pass.Apply();
                gd.DrawUserPrimitives(PrimitiveType.TriangleList, vertices, 0, count / 3);
            }
        }

        private static void Box(List<VertexPositionColorTexture> mesh, Vector3 origin,
            float x, float y, float z, float width, float height, float depth, Color color,
            float lean = 0f, bool glowing = false, float rise = 0f, float sideShade = 1f)
        {
            Vector3 a = origin + new Vector3(x - width / 2, y, z - depth / 2);
            Vector3 b = a + new Vector3(width, rise, 0f);
            Vector3 d = a + Vector3.UnitZ * depth;
            Vector3 c = d + new Vector3(width, rise, 0f);
            Vector3 up = new(lean, height, 0f);
            void Face(Vector3 p, Vector3 q, Vector3 r, Vector3 s, float brightness)
            {
                Color tint = glowing ? color : new Color(color.ToVector3() * brightness);
                EmitQuad(mesh, p, q, r, s, Vector2.Zero, Vector2.Zero, Vector2.Zero, Vector2.Zero, tint, default);
            }
            Face(a + up, b + up, c + up, d + up, 1f);
            Face(d, c, b, a, 0.48f);
            Face(a, b, b + up, a + up, 0.88f * sideShade);
            Face(d, d + up, c + up, c, 0.81f * sideShade);
            Face(a, a + up, d + up, d, 0.68f);
            Face(b, c, c + up, b + up, 0.74f);
        }

        private static void LitBox(ChunkMesh.BucketData bucket, Vector3 origin,
            float x, float y, float z, float width, float height, float depth,
            Color material, Vector3 light, uint cell,
            float lean = 0f, float rise = 0f, float sideShade = 1f)
        {
            Vector3 mat = material.ToVector3();
            Vector3 a = origin + new Vector3(x - width / 2, y, z - depth / 2);
            Vector3 b = a + new Vector3(width, rise, 0f);
            Vector3 d = a + Vector3.UnitZ * depth;
            Vector3 c = d + new Vector3(width, rise, 0f);
            Vector3 up = new(lean, height, 0f);
            void Face(Vector3 p, Vector3 q, Vector3 r, Vector3 s, float brightness)
            {
                Vector3 sv = mat * brightness;
                Color tint = new Color(sv * light);
                Color sc = new Color(sv);
                EmitQuad(bucket.Faces, p, q, r, s, Vector2.Zero, Vector2.Zero, Vector2.Zero, Vector2.Zero, tint, default);
                bucket.AddQuadMeta(sc, sc, sc, sc, cell);
            }
            Face(a + up, b + up, c + up, d + up, 1f);
            Face(d, c, b, a, 0.48f);
            Face(a, b, b + up, a + up, 0.88f * sideShade);
            Face(d, d + up, c + up, c, 0.81f * sideShade);
            Face(a, a + up, d + up, d, 0.68f);
            Face(b, c, c + up, b + up, 0.74f);
        }

        private static void EmitSpikes(ChunkMesh.BucketData bucket, int tx, int ty, int z, bool wooden, Color lit, uint cell,
            bool up, bool down, bool left, bool right, bool front, bool back)
        {
            if (!(up || down || left || right || front || back))
                return;

            var mesh = bucket.Faces;
            Vector3 center = new(tx + 0.5f, -ty - 0.5f, z + 0.5f);
            Vector3 light = lit.ToVector3();
            Vector3 rootMat = (wooden ? new Color(148, 102, 58) : new Color(72, 78, 86)).ToVector3();
            Vector3 tipMat = (wooden ? new Color(228, 189, 128) : new Color(175, 185, 195)).ToVector3();
            Vector3 root = rootMat * light;
            Vector3 tip = tipMat * light;

            void Prong(Vector3 foot, Vector3 normal, Vector3 u, Vector3 v, float height)
            {
                Vector3 point = foot + normal * height;
                // Clockwise when viewed from outside, matching Box.
                void Facet(Vector3 a, Vector3 b, float shade)
                {
                    Color tint = new(root * shade);
                    mesh.Add(new(a, tint, Vector2.Zero));
                    mesh.Add(new(b, tint, Vector2.Zero));
                    mesh.Add(new(point, new Color(tip * shade), Vector2.Zero));
                    Color rs = new(rootMat * shade), ts = new(tipMat * shade);
                    bucket.AddTriMeta(rs, rs, ts, cell);
                }
                Facet(foot - u - v, foot + u - v, 1f);
                Facet(foot + u - v, foot + u + v, 0.78f);
                Facet(foot + u + v, foot - u + v, 0.91f);
                Facet(foot - u + v, foot - u - v, 0.68f);
            }

            // A single exposed side gets a plate anchored against the supporting tile.
            Vector3 axis = new((right ? 1 : 0) - (left ? 1 : 0), (up ? 1 : 0) - (down ? 1 : 0),
                (front ? 1 : 0) - (back ? 1 : 0));
            Color metalOrWoodMat = new(rootMat * 0.76f);
            if (axis.LengthSquared() == 1f && !(left && right || up && down || front && back))
            {
                Vector3 size = Vector3.One * 0.88f - axis * axis * 0.66f;
                LitBox(bucket, center - axis * 0.39f, 0, -size.Y / 2, 0, size.X, size.Y, size.Z, metalOrWoodMat, light, cell);
                Vector3 u = axis.X == 0 ? Vector3.UnitX : Vector3.UnitY;
                Vector3 v = Vector3.Cross(u, axis);
                for (int i = 0; i < 4; i++)
                {
                    Vector3 foot = center - axis * 0.28f + u * ((i & 1) == 0 ? -0.21f : 0.21f)
                        + v * ((i & 2) == 0 ? -0.21f : 0.21f);
                    Prong(foot, axis, u * 0.16f, v * 0.16f, 0.76f);
                }
                return;
            }

            LitBox(bucket, center, 0, -0.275f, 0, 0.55f, 0.55f, 0.55f, metalOrWoodMat, light, cell);
            void PointOut(Vector3 normal)
            {
                Vector3 u = (normal.X == 0 ? Vector3.UnitX : Vector3.UnitY) * 0.20f;
                Prong(center + normal * 0.275f, normal, u, Vector3.Cross(u, normal), 0.22f);
            }
            if (up) PointOut(Vector3.UnitY);
            if (down) PointOut(-Vector3.UnitY);
            if (left) PointOut(-Vector3.UnitX);
            if (right) PointOut(Vector3.UnitX);
            if (front) PointOut(Vector3.UnitZ);
            if (back) PointOut(-Vector3.UnitZ);
        }

        private void EmitDoorModel(ChunkMesh chunk, ChunkMesh.BucketData fallbackBucket, int tx, int ty, int z,
            bool open, int frameX, int style, Color tileLight, float widthZ = 3f)
        {
            // Local Z starts at the outer edge of the hinge jamb.
            Vector3 root = new(tx + 0.5f, -(ty + 1), widthZ > 1.5f ? z - 1f : z);
            Vector3 light = tileLight.ToVector3();
            uint centerCell = VoxelLight3D.PackCell(tx - chunk.Core.Left, ty - chunk.Core.Top, z);
            uint leftCell = open ? centerCell : VoxelLight3D.PackCell(tx - 1 - chunk.Core.Left, ty - chunk.Core.Top, z);
            uint rightCell = open ? centerCell : VoxelLight3D.PackCell(tx + 1 - chunk.Core.Left, ty - chunk.Core.Top, z);
            if (TryGetTileTextureCached(TileID.OpenDoor, out Texture2D openDoorTex)
                && PropModels.EmitDoor(chunk.BucketInfo(Layer.Prop, TileID.OpenDoor, openDoorTex), openDoorTex,
                    root, open, frameX, style, light, centerCell, leftCell, rightCell, widthZ))
                return;

            // Compact fallback when texture or pixels are unavailable.
            Color wood = new(186, 113, 56);
            Color timber = new(wood.ToVector3() * 0.61f);
            float jamb = widthZ > 1.5f ? 0.22f : 0.12f;
            float span = widthZ <= 1.5f ? (open ? 0.85f : 0.8f) : (open ? widthZ - 0.6f : widthZ - 0.4f);
            float swing = frameX >= 36 ? -1f : 1f;
            LitBox(fallbackBucket, root, 0, 0, jamb * 0.5f, 0.48f, 2.78f, jamb, timber, light, centerCell);
            LitBox(fallbackBucket, root, 0, 0, widthZ - jamb * 0.5f, 0.48f, 2.78f, jamb, timber, light, centerCell);
            LitBox(fallbackBucket, root, 0, 2.78f, widthZ * 0.5f, 0.48f, 0.22f, widthZ, timber, light, centerCell);
            if (open)
                LitBox(fallbackBucket, root, swing * span / 2, 0, jamb, span, 2.8f, 0.22f, wood, light, centerCell);
            else
                LitBox(fallbackBucket, root, 0, 0, jamb + span / 2, 0.24f, 2.8f, span, wood, light, centerCell);
        }

        private void EmitTallGateModel(ChunkMesh chunk, int tx, int ty, int z,
            bool open, Color tileLight, float widthZ = 3f)
        {
            ushort gateType = open ? TileID.TallGateOpen : TileID.TallGateClosed;
            Vector3 root = new(tx + 0.5f, -(ty + 1), widthZ > 1.5f ? z - 1f : z);
            uint centerCell = VoxelLight3D.PackCell(tx - chunk.Core.Left, ty - chunk.Core.Top, z);
            if (TryGetTileTextureCached(gateType, out Texture2D gateTex))
                PropModels.EmitTallGate(chunk.BucketInfo(Layer.Prop, gateType, gateTex), gateTex,
                    root, open, tileLight.ToVector3(), centerCell, widthZ);
        }

        private bool EmitModelAt(ChunkMesh chunk, ChunkMesh.BucketData bucket, ushort type, int fx, int fy, int tx, int ty, float zCenter, int facingSign)
        {
            var mesh = bucket.Faces;
            int iz = (int)MathF.Floor(zCenter);
            uint cell = VoxelLight3D.PackCell(tx - chunk.Core.Left, ty - chunk.Core.Top, iz);
            if (type is TileID.Rope or TileID.SilkRope or TileID.WebRope or TileID.VineRope)
            {
                Vector3 axis = new(tx + 0.5f, -ty - 1, zCenter);
                Color fiber = type switch
                {
                    TileID.VineRope => new(102, 166, 65), TileID.SilkRope => new(241, 220, 182),
                    TileID.WebRope => new(200, 210, 226), _ => new(194, 139, 75)
                };
                Vector3 ropeLight = PropLight(chunk, tx, ty).ToVector3();
                Color brightStrand = new(fiber.ToVector3() * 1.12f);
                Color dimStrand = new(fiber.ToVector3() * 0.72f);
                for (int i = 0; i < 8; i++)
                {
                    float phase = i * MathHelper.PiOver2;
                    for (int strand = -1; strand <= 1; strand += 2)
                        LitBox(bucket, axis, strand * 0.045f * MathF.Cos(phase), i / 8f,
                            strand * 0.045f * MathF.Sin(phase), 0.13f, 0.125f, 0.13f,
                            strand > 0 ? brightStrand : dimStrand, ropeLight, cell);
                }
                return true;
            }
            (int width, int height) = type switch
            {
                TileID.Containers or TileID.Containers2 or TileID.Pots or TileID.Heart => (2, 2),
                TileID.WorkBenches or TileID.Anvils => (2, 1),
                TileID.Tables or TileID.Furnaces or TileID.Campfire => (3, 2),
                TileID.Chairs => (1, 2),
                TileID.Torches => (1, 1),
                _ => (0, 0)
            };
            if (width == 0)
                return false;
            // Chair styles include extra padding below the seat.
            int frameHeight = type == TileID.Chairs
                ? Terraria.ObjectData.TileObjectData.GetTileData(type, 0)?.CoordinateFullHeight ?? 40
                : 18 * height;
            if (type != TileID.Torches && (fx % (18 * width) != 0 || fy % frameHeight != 0))
                return true;
            if (fy != 0 && type is (TileID.Containers or TileID.Containers2 or TileID.WorkBenches or TileID.Tables))
                return true;

            Vector3 root = new(tx + width * 0.5f, -ty - height, zCenter);
            Vector3 light = PropLight(chunk, tx, ty).ToVector3();
            void Part(float x, float y, float z, float w, float h, float d, Color color, float lean = 0f) =>
                LitBox(bucket, root, x, y, z, w, h, d, color, light, cell, lean);
            void Glow(float x, float y, float z, float w, float h, float d, Color color) =>
                Box(mesh, root, x, y, z, w, h, d, color, glowing: true);
            Color wood = new(180, 106, 53), bark = new(98, 51, 32);
            Color orange = new(255, 106, 22), yellow = new(255, 235, 122);
            switch (type)
            {
                case TileID.Containers:
                case TileID.Containers2:
                    if (TryGetTileTextureCached(type, out Texture2D chestTex))
                    {
                        var chestBucket = chunk.BucketInfo(Layer.Models, type, chestTex);
                        if (PropModels.EmitChest(chestBucket, chestTex, fx, fy, root, light, cell, facingSign,
                            out int cLidStart, out Vector3 cPivot, out int cFront))
                        {
                            Capture(chunk, chestBucket.Faces, cLidStart, PartKind.Lid, tx, ty, cPivot, cFront, (int)MathF.Floor(zCenter));
                            break;
                        }
                    }
                    // Compact fallback when texture or pixels are unavailable.
                    Color body = (fx / 36) switch
                    {
                        1 or 2 => new(235, 161, 35),
                        3 or 4 => new(102, 63, 157),
                        11 => new(107, 202, 243),
                        _ => wood
                    };
                    Part(0, 0, 0, 1.8f, 0.89f, 1.2f, body);
                    int lidStart = mesh.Count;
                    Part(0, 0.89f, 0, 1.82f, 0.41f, 1.22f, Color.Lerp(body, Color.White, 0.1f));
                    int front = facingSign == 0 ? -1 : facingSign;
                    Capture(chunk, mesh, lidStart, PartKind.Lid, tx, ty, root + new Vector3(0, 0.89f, -front * 0.61f), front, (int)MathF.Floor(zCenter));
                    break;
                case TileID.Tables:
                    Part(0, 1.72f, 0, 3, 0.28f, 1.42f, wood);
                    Part(0, 1.5f, 0, 2.65f, 0.22f, 1.12f, bark);
                    for (int i = -1; i <= 1; i += 2)
                        Part(i * 1.07f, 0, 0, 0.31f, 1.5f, 0.97f, wood);
                    break;
                case TileID.WorkBenches:
                case TileID.Chairs:
                    bool chair = type == TileID.Chairs;
                    Part(0, 0.75f, 0, width, 0.25f, 1, wood);
                    for (int i = -1; i <= 1; i += 2)
                        for (int j = -1; j <= 1; j += 2)
                            Part(i * (width * 0.5f - 0.17f), 0, j * 0.33f, 0.21f, 0.75f, 0.21f, bark);
                    if (chair)
                        Part(fx % 36 == 0 ? 0.4f : -0.4f, 1, 0, 0.2f, 1, 1, wood);
                    else if (facingSign != 0)
                        Part(0, 0.58f, facingSign * 0.42f, 1.5f, 0.17f, 0.12f, wood);
                    break;
                case TileID.Torches:
                    // Upright on a floor; lean toward a neighbouring solid wall
                    // on this Z layer (X lean is what Box() can tilt), else keep
                    // the vanilla frame lean.
                    int z = (int)MathF.Floor(zCenter);
                    float tilt = fx % 66 == 44 ? -0.18f : 0.18f;
                    if (World3D.IsSolid(tx + 1, ty, z))
                        tilt = 0.18f;
                    else if (World3D.IsSolid(tx - 1, ty, z))
                        tilt = -0.18f;
                    Part(-tilt, 0, 0, 0.13f, 0.7f, 0.13f, wood, tilt);
                    Part(0, 0.64f, 0, 0.22f, 0.13f, 0.22f, bark);
                    if (fx < 66)
                    {
                        if (fy >= 22)
                        {
                            // Ice, cursed, demon, gem and biome torches burn in their own colour.
                            TorchID.TorchColor(fy / 22, out float r, out float g, out float b);
                            Vector3 flame = new Vector3(r, g, b) / Math.Max(1f, Math.Max(r, Math.Max(g, b)));
                            orange = new Color(flame);
                            yellow = Color.Lerp(orange, Color.White, 0.6f);
                        }
                        Glow(0, 0.77f, 0, 0.27f, 0.2f, 0.27f, orange);
                        Glow(0, 0.92f, 0, 0.16f, 0.2f, 0.16f, yellow);
                    }
                    break;
                case TileID.Campfire:
                    Part(0, 0, 0, 2.2f, 0.3f, 0.42f, bark);
                    Part(0, 0.24f, 0, 0.46f, 0.3f, 1.7f, wood);
                    if (fy == 0)
                    {
                        Glow(0, 0.42f, 0, 1.35f, 0.48f, 0.85f, orange);
                        Glow(0, 0.85f, 0, 0.72f, 0.49f, 0.64f, yellow);
                        Glow(-0.12f, 1.34f, 0, 0.32f, 0.4f, 0.35f, orange);
                        Glow(0.52f, 0.9f, 0, 0.22f, 0.32f, 0.27f, yellow);
                    }
                    break;
                case TileID.Heart:
                    // Counter-clockwise outline, with two asymmetric cut faces.
                    ReadOnlySpan<Vector2> rim = [new(0, 0.04f), new(0.91f, 1.02f), new(0.86f, 1.56f),
                        new(0.56f, 1.86f), new(0.24f, 1.8f), new(0, 1.53f), new(-0.24f, 1.8f),
                        new(-0.56f, 1.86f), new(-0.86f, 1.56f), new(-0.91f, 1.02f)];
                    for (int side = -1; side <= 1; side += 2)
                    for (int i = 0; i < rim.Length; i++)
                    {
                        Vector3 a = root + new Vector3(rim[i], 0);
                        Vector3 b = root + new Vector3(rim[(i + 1) % rim.Length], 0);
                        Vector3 tip = root + new Vector3(-0.09f, 1.07f, side * 0.62f);
                        Color ruby = i switch
                        {
                            7 => new(255, 211, 220), 2 or 6 => new(255, 107, 147),
                            0 or 9 => new(193, 8, 52), 4 or 8 => new(255, 24, 63), _ => new(241, 47, 99)
                        };
                        mesh.Add(new(side > 0 ? b : a, ruby, Vector2.Zero));
                        mesh.Add(new(side > 0 ? a : b, ruby, Vector2.Zero));
                        mesh.Add(new(tip, Color.Lerp(ruby, Color.White, 0.36f), Vector2.Zero));
                    }
                    break;
                case TileID.Pots:
                    if (TryGetTileTextureCached(TileID.Pots, out Texture2D potTex)
                        && PropModels.EmitPot(chunk.BucketInfo(Layer.Models, TileID.Pots, potTex), potTex, fx, fy, root, light, cell))
                        break;
                    Color clay = new(198, 98, 64);
                    Part(0, 0, 0, 0.95f, 0.25f, 0.95f, bark);
                    Part(0, 0.25f, 0, 1.48f, 0.76f, 1.48f, clay);
                    Part(0, 1.01f, 0, 1.18f, 0.28f, 1.18f, clay);
                    Part(0, 1.29f, 0, 0.8f, 0.22f, 0.8f, bark);
                    Part(0, 1.51f, 0, 1.03f, 0.16f, 1.03f, clay);
                    Part(0, 1.67f, 0, 0.72f, 0.02f, 0.72f, new(57, 31, 28));
                    break;
                case TileID.Furnaces:
                    Color stone = new(125, 122, 132);
                    Part(0, 0, 0, 2.9f, 0.3f, 1.6f, stone);
                    for (int i = -1; i <= 1; i += 2)
                        Part(i * 1.05f, 0.3f, 0, 0.72f, 1, 1.5f, stone);
                    Part(0, 0.3f, 0, 1.38f, 1, 0.84f, new(52, 36, 36));
                    if (facingSign != 0)
                        Part(0, 0.3f, -facingSign * 0.6f, 1.38f, 1, 0.3f, stone);
                    Glow(0, 0.31f, facingSign * 0.3f, 1.25f, 0.35f, facingSign == 0 ? 1.3f : 0.7f, orange);
                    Glow(0, 0.66f, facingSign * 0.3f, 0.69f, 0.22f, facingSign == 0 ? 1.1f : 0.5f, yellow);
                    Part(0, 1.3f, 0, 2.59f, 0.38f, 1.48f, stone);
                    Part(0, 1.68f, 0, 1.87f, 0.32f, 1.3f, stone);
                    break;
                case TileID.Anvils:
                    Color iron = new(88, 97, 115);
                    Part(0, 0, 0, 1.44f, 0.23f, 0.9f, iron);
                    Part(0, 0.23f, 0, 0.75f, 0.39f, 0.6f, iron);
                    Part(0, 0.62f, 0, 1.54f, 0.27f, 0.77f, iron);
                    Part(0.1f, 0.89f, 0, 1.82f, 0.11f, 0.77f, new(158, 172, 192));
                    break;
            }
            return true;
        }

        private static void EmitTrack(ChunkMesh chunk, ChunkMesh.BucketData bucket, int tx, int ty, Color tileLight)
        {
            var mesh = bucket.Faces;
            int z = World3D.Home(tx, ty), first = mesh.Count;
            uint cell = VoxelLight3D.PackCell(tx - chunk.Core.Left, ty - chunk.Core.Top, z);
            Minecart3D.RailEdges(tx, ty, out float leftY, out float rightY, out bool left, out bool right);
            float slope = rightY - leftY;
            Vector3 origin = new(tx, leftY, z + 0.5f);
            Vector3 light = tileLight.ToVector3();
            Vector3 steelLight = Vector3.Max(light, new Vector3(0.36f));
            Color steelMat = new(231, 240, 249);
            Color timberMat = new(161, 103, 60);
            Color darkMat = new(99, 62, 40);
            void Beam(float x, float y, float depth, float width, float height, float span, Color mat, Vector3 lit, float shade = 1f)
                => LitBox(bucket, origin, x, y + slope * (x - width / 2), depth, width, height, span,
                    mat, lit, cell, rise: slope * width, sideShade: shade);

            bool bridge = !World3D.IsSolid(tx, ty + 1, z);
            for (int side = -1; side <= 1; side += 2)
            {
                float rail = side * 0.28f;
                Beam(0.5f, -0.11f, rail, 1f, 0.11f, 0.09f, steelMat, steelLight, 0.57f);
                if (bridge)
                {
                    Beam(0.5f, -0.35f, rail, 1f, 0.15f, 0.16f, darkMat, light);
                    float bottom = -ty - (World3D.IsSolid(tx, ty + 2, z) ? 2f : 3f);
                    float top = leftY + slope * 0.5f - 0.27f;
                    LitBox(bucket, origin, 0.5f, Math.Max(bottom, top - 2f) - leftY, rail, 0.14f,
                        Math.Min(2f, top - bottom), 0.14f, darkMat, light, cell);
                }
                if (side < 0 ? !left : !right)
                {
                    float end = 0.5f + side * 0.42f;
                    Beam(end, -0.11f, 0, 0.16f, 0.39f, 0.72f, darkMat, light);
                    Beam(end, 0.28f, 0, 0.16f, 0.07f, 0.76f, steelMat, steelLight, 0.52f);
                }
            }
            for (int i = -1; i <= 1; i++)
                Beam(0.5f + 0.33f * i, -0.2f, 0, 0.15f, 0.09f, 0.8f, timberMat, light);
            for (int i = first; i < mesh.Count; i++)
            {
                VertexPositionColorTexture v = mesh[i];
                v.Position.Z += Minecart3D.RailZ(tx, ty, v.Position.X - tx) - origin.Z;
                mesh[i] = v;
            }
        }

        private static readonly VertexPositionColorTexture[] CartMesh = BuildCart();

        private static VertexPositionColorTexture[] BuildCart()
        {
            var mesh = new List<VertexPositionColorTexture>(1920);
            Color iron = new(76, 82, 94), rim = new(178, 187, 197);
            Color oak = new(161, 95, 48), plank = new(190, 126, 70);
            void Part(float x, float y, float z, float w, float h, float d, Color tint)
                => Box(mesh, Vector3.Zero, x, y, z, w, h, d, tint);

            // Local origin is the wheel contact point on the track centerline.
            Part(0, 0.32f, 0, 1.5f, 0.09f, 0.85f, iron);
            Part(0, 0.41f, 0, 1.34f, 0.04f, 0.69f, oak);
            for (int side = -1; side <= 1; side += 2)
            {
                for (int row = 0; row < 3; row++)
                {
                    float y = 0.41f + row * 0.18f;
                    Color wood = row == 1 ? oak : plank;
                    Part(0, y, side * 0.385f, 1.5f, 0.18f, 0.08f, wood);
                    Part(side * 0.71f, y, 0, 0.08f, 0.18f, 0.69f, wood);
                }
                Part(0, 0.95f, side * 0.38f, 1.5f, 0.09f, 0.09f, rim);
                Part(side * 0.705f, 0.95f, 0, 0.09f, 0.09f, 0.67f, rim);
                Part(side * 0.49f, 0.135f, 0, 0.09f, 0.185f, 0.49f, iron);
                for (int end = -1; end <= 1; end += 2)
                {
                    Part(end * 0.696f, 0.41f, side * 0.38f, 0.12f, 0.54f, 0.104f, iron);
                    Part(end * 0.696f, 0.82f, side * 0.435f, 0.05f, 0.05f, 0.025f, rim);
                    float x = end * 0.49f, z = side * 0.28f;
                    Vector3 near = new(x, 0.16f, z - 0.065f);
                    Vector3 far = new(x, 0.16f, z + 0.065f);
                    Vector3 a = new(0.16f, 0, 0);
                    for (int i = 1; i <= 12; i++)
                    {
                        float angle = MathHelper.TwoPi * i / 12f;
                        Vector3 b = new(0.16f * MathF.Cos(angle), 0.16f * MathF.Sin(angle), 0);
                        Face(near, near + a, near + b, near, iron);
                        Face(far, far + b, far + a, far, iron);
                        Face(near + a, far + a, far + b, near + b, rim);
                        a = b;
                    }
                    Part(x, 0.1f, z, 0.12f, 0.12f, 0.17f, rim);
                }
            }
            return mesh.ToArray();

            void Face(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color tint)
                => EmitQuad(mesh, a, b, c, d, Vector2.Zero, Vector2.Zero, Vector2.Zero, Vector2.Zero, tint, default);
        }

        private void DrawMinecart(GraphicsDevice gd, Player3D player, bool firstPerson)
        {
            Vector3 origin = player.Position;
            float pitch = Minecart3D.SlopePitch;
            // Keep the camera and aiming ray unchanged. Lift the first-person
            // model so its highest lip stays just below the horizontal sightline.
            if (firstPerson)
            {
                origin.X += 1.04f * MathF.Sin(pitch);
                origin.Y = player.Position.Y + Player3D.EyeHeight - 0.22f
                    - 1.04f * MathF.Cos(pitch) - 0.75f * MathF.Abs(MathF.Sin(pitch));
            }

            _effect.Texture = _whiteTexture;
            _effect.DiffuseColor = SpriteLight((int)MathF.Floor(player.Position.X), (int)MathF.Floor(-player.Position.Y - 0.5f),
                player.Position.Z, PropFloor).ToVector3();
            _effect.World = Matrix.CreateRotationZ(pitch) * Matrix.CreateTranslation(origin);
            DrawBoxes(gd, CartMesh, CartMesh.Length);
            _effect.World = Matrix.Identity;
            _effect.DiffuseColor = Vector3.One;
        }

        private static Texture2D LoadWallTexture(ushort type)
        {
            try
            {
                if (type >= TextureAssets.Wall.Length || TextureAssets.Wall[type] == null)
                    return null;
                if (!TextureAssets.Wall[type].IsLoaded)
                    Main.instance?.LoadWall(type);
                Texture2D tex = TextureAssets.Wall[type].Value;
                return tex is { IsDisposed: false, Width: >= 16, Height: >= 16 } ? tex : null;
            }
            catch { return null; }
        }

        // Solid LivingWood/LivingMahogany among the 4 cardinal 2D neighbours.
        private static int CountSolidLivingNeighbors(int tx, int ty)
        {
            int count = 0;
            foreach (var (nx, ny) in new[] { (tx + 1, ty), (tx - 1, ty), (tx, ty + 1), (tx, ty - 1) })
            {
                if (nx < 0 || nx >= Main.maxTilesX || ny < 0 || ny >= Main.maxTilesY)
                    continue;
                Tile n = Main.tile[nx, ny];
                if (n.HasTile && n.TileType is TileID.LivingWood or TileID.LivingMahogany)
                    count++;
            }
            return count;
        }

        private static void EmitVoxelFaces(
            List<VertexPositionColorTexture> bucket, int tx, int ty, int z, in CellInfo info, Color tileLight,
            List<VertexPositionColorTexture> grassVerts, int slot, GrassStyle look,
            byte[] occ, int i, int stepX, int stepY, bool hideFront, bool hideBack,
            ChunkMesh.BucketData bucketMeta = null, ChunkMesh.BucketData grassMeta = null,
            VoxelLight3D.LightField placedField = null, Rectangle core = default, float lightScale = 1f)
        {
            float x0 = tx;
            float x1 = tx + 1f;
            float yBot = -(ty + 1);
            float yTop = -ty;
            float z0 = z;
            float z1 = z + 1f;

            // Corners (inward-facing winding, see class summary).
            Vector3 a = new Vector3(x0, yBot, z0);
            Vector3 b = new Vector3(x1, yBot, z0);
            Vector3 c = new Vector3(x1, yBot, z1);
            Vector3 d = new Vector3(x0, yBot, z1);
            Vector3 e = new Vector3(x0, yTop, z0);
            Vector3 f = new Vector3(x1, yTop, z0);
            Vector3 g = new Vector3(x1, yTop, z1);
            Vector3 h = new Vector3(x0, yTop, z1);

            bool grass = (info.Flags & CellFlags.Grass) != 0;
            bool wild = grass && look == GrassStyle.Wild;
            float soilFactor = wild ? 0.84f + 0.32f * World3D.SmoothNoise(tx * 0.11f, ty * 0.16f, z * 0.11f) : 1f;
            Vector3 topTint = wild ? GrassTop3D.Tint(Color.White, tx, ty, z).ToVector3() : Vector3.One;
            Color topScale = new(topTint * lightScale);
            Color xSideScale = new(Vector3.One * (soilFactor * 0.85f * lightScale));
            Color zSideScale = new(Vector3.One * (soilFactor * 0.66f * lightScale));
            Color bottomScale = new(Vector3.One * (0.57f * lightScale));
            UVRect rect = info.Rect;
            // Every face of grass comes from the grass atlas, its picture chosen by what
            // is round it: n points out of the face, du and dv along its texture's u and v.
            // As Stripes only the top does, and the rest is the tile's own sheet.
            bool joined = grass && look != GrassStyle.Stripes;
            var faces = joined ? grassVerts : bucket;
            var facesMeta = joined ? grassMeta : bucketMeta;
            var topFaces = grass ? grassVerts : bucket;
            var topMeta = grass ? grassMeta : bucketMeta;
            UVRect sideRect = info.SideRect;
            UVRect Face(int n, int du, int dv, in UVRect plain)
                => joined ? GrassTop3D.Face(look, occ, i, n, du, dv, slot, tx, ty, z) : plain;

            Color FaceLight(int nx, int ny, int nz)
            {
                if (placedField == null)
                    return tileLight;
                float w = placedField.SampleWeight(tx + nx, ty + ny, z + nz);
                if (w <= 0f)
                    return tileLight;
                Color warmed = placedField.ApplyTo(tileLight, w);
                return lightScale < 1f ? new Color(Vector3.Max(tileLight.ToVector3(), warmed.ToVector3() * lightScale)) : warmed;
            }

            void EmitFaceQuad(List<VertexPositionColorTexture> target, ChunkMesh.BucketData meta,
                Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3,
                Vector2 uv0, Vector2 uv1, Vector2 uv2, Vector2 uv3,
                Color shade, Color scale, int nx, int ny, int nz, UVRect uvRect, bool contact,
                float ao0, float ao1, float ao2, float ao3)
            {
                if (meta != null)
                {
                    uint packed = VoxelLight3D.PackCell(tx + nx - core.Left, ty + ny - core.Top, z + nz);
                    EmitLitQuad(meta, p0, p1, p2, p3, uv0, uv1, uv2, uv3, shade, scale, packed, uvRect, contact, ao0, ao1, ao2, ao3);
                }
                else
                {
                    EmitQuad(target, p0, p1, p2, p3, uv0, uv1, uv2, uv3, shade, uvRect, contact, ao0, ao1, ao2, ao3);
                }
            }

            // The cell outside each face; its in-plane neighbours give the corner AO.
            // Terraria +ty is DOWN, so stepY leads to yBot.
            int up = i - stepY, down = i + stepY, front = i - 1, back = i + 1, west = i - stepX, east = i + stepX;
            // Top (+Y): E,F,G,H.
            if (occ[up] == 0)
            {
                Color upLight = FaceLight(0, -1, 0);
                if (wild) upLight = new Color(upLight.ToVector3() * topTint);
                EmitFaceQuad(topFaces, topMeta, e, f, g, h,
                    new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f),
                    upLight, topScale, 0, -1, 0, wild ? GrassTop3D.WildTop(slot, tx, ty, z, info.Mowed)
                        : grass && look != GrassStyle.Skin ? GrassTop3D.Uv(slot, tx, ty, z)
                        : Face(-stepY, stepX, 1, rect), false,
                    CornerAo(occ, up, -stepX, -1), CornerAo(occ, up, stepX, -1),
                    CornerAo(occ, up, stepX, 1), CornerAo(occ, up, -stepX, 1));
                if (wild && !info.Mowed)
                {
                    uint upCell = grassMeta != null ? VoxelLight3D.PackCell(tx - core.Left, ty - 1 - core.Top, z) : VoxelLight3D.NoCell;
                    EmitBlades(grassVerts, tx, ty, z, slot, upLight, grassMeta, topTint * lightScale, upCell);
                }
            }
            // Bottom (-Y): D,C,B,A.
            if (occ[down] == 0)
            {
                Color downLight = new Color(FaceLight(0, 1, 0).ToVector3() * 0.57f);
                EmitFaceQuad(faces, facesMeta, d, c, b, a,
                    Vector2.Zero, Vector2.UnitX, Vector2.One, Vector2.UnitY,
                    downLight, bottomScale, 0, 1, 0, Face(stepY, stepX, -1, rect), false,
                    CornerAo(occ, down, -stepX, 1), CornerAo(occ, down, stepX, 1),
                    CornerAo(occ, down, stepX, -1), CornerAo(occ, down, -stepX, -1));
            }
            // z = z0 (-Z): A,B,F,E.
            if (occ[front] == 0 && !hideFront)
            {
                Color frontLight = new Color(FaceLight(0, 0, -1).ToVector3() * (soilFactor * 0.66f));
                EmitFaceQuad(faces, facesMeta, a, b, f, e,
                    Vector2.One, Vector2.UnitY, Vector2.Zero, Vector2.UnitX,
                    frontLight, zSideScale, 0, 0, -1, Face(-1, -stepX, stepY, sideRect), occ[front + stepY] != 0,
                    CornerAo(occ, front, -stepX, stepY), CornerAo(occ, front, stepX, stepY),
                    CornerAo(occ, front, stepX, -stepY), CornerAo(occ, front, -stepX, -stepY));
            }
            // z = z1 (+Z): D,H,G,C.
            if (occ[back] == 0 && !hideBack)
            {
                Color backLight = new Color(FaceLight(0, 0, 1).ToVector3() * (soilFactor * 0.66f));
                EmitFaceQuad(faces, facesMeta, d, h, g, c,
                    new Vector2(0f, 1f), new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f),
                    backLight, zSideScale, 0, 0, 1, Face(1, stepX, stepY, sideRect), occ[back + stepY] != 0,
                    CornerAo(occ, back, -stepX, stepY), CornerAo(occ, back, -stepX, -stepY),
                    CornerAo(occ, back, stepX, -stepY), CornerAo(occ, back, stepX, stepY));
            }
            // West (-X): A,E,H,D.
            if (occ[west] == 0)
            {
                Color westLight = new Color(FaceLight(-1, 0, 0).ToVector3() * (soilFactor * 0.85f));
                EmitFaceQuad(faces, facesMeta, a, e, h, d,
                    new Vector2(0f, 1f), new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f),
                    westLight, xSideScale, -1, 0, 0, Face(-stepX, 1, stepY, sideRect), occ[west + stepY] != 0,
                    CornerAo(occ, west, stepY, -1), CornerAo(occ, west, -stepY, -1),
                    CornerAo(occ, west, -stepY, 1), CornerAo(occ, west, stepY, 1));
            }
            // East (+X): B,C,G,F.
            if (occ[east] == 0)
            {
                Color eastLight = new Color(FaceLight(1, 0, 0).ToVector3() * (soilFactor * 0.85f));
                EmitFaceQuad(faces, facesMeta, b, c, g, f,
                    Vector2.One, Vector2.UnitY, Vector2.Zero, Vector2.UnitX,
                    eastLight, xSideScale, 1, 0, 0, Face(stepX, -1, stepY, sideRect), occ[east + stepY] != 0,
                    CornerAo(occ, east, stepY, -1), CornerAo(occ, east, stepY, 1),
                    CornerAo(occ, east, -stepY, 1), CornerAo(occ, east, -stepY, -1));
            }
        }

        // Natural ground with an edge in the open. False when all its corners stay square.
        private static bool EmitRamp(ChunkMesh.BucketData bucket, ChunkMesh.BucketData grassTops, int tx, int ty, int z,
            in CellInfo info, Color light, int slot, GrassStyle look, byte[] occ, byte[] ramps, float drop, int i, int stepX, int stepY,
            VoxelLight3D.LightField field, Rectangle core, float lightScale, bool hideFront, bool hideBack)
        {
            Span<byte> around = stackalloc byte[27];
            for (int k = 0; k < 27; k++)
                around[k] = ramps[i + (k / 9 - 1) * stepY + (k / 3 % 3 - 1) * stepX + k % 3 - 1];
            Ramps3D.Shape shape = Ramps3D.Build(around, drop);
            if (shape.Flat)
                return false;
            Span<int> xs = stackalloc int[] { -1, 1, 1, -1 }, zs = stackalloc int[] { -1, -1, 1, 1 };
            float yt = -ty, yb = -ty - 1;
            Span<Vector3> top = stackalloc Vector3[]
            {
                new(tx, yt - shape.T0, z), new(tx + 1, yt - shape.T1, z), new(tx + 1, yt - shape.T2, z + 1), new(tx, yt - shape.T3, z + 1),
                new(tx + 0.5f, yt - shape.T4, z + 0.5f)
            };
            Span<Vector3> bot = stackalloc Vector3[]
            {
                new(tx, yb + shape.B0, z), new(tx + 1, yb + shape.B1, z), new(tx + 1, yb + shape.B2, z + 1), new(tx, yb + shape.B3, z + 1),
                new(tx + 0.5f, yb + shape.B4, z + 0.5f)
            };

            bool grass = (info.Flags & CellFlags.Grass) != 0, wild = grass && look == GrassStyle.Wild, joined = grass && look != GrassStyle.Stripes;
            Vector3 tint = wild ? GrassTop3D.Tint(Color.White, tx, ty, z).ToVector3() : Vector3.One;
            var sides = joined ? grassTops : bucket;
            var tops = grass ? grassTops : bucket;
            UVRect rect = info.Rect, sideRect = info.SideRect;
            bool mowed = info.Mowed;
            UVRect Face(int n, int du, int dv, UVRect plain) => joined ? GrassTop3D.Face(look, occ, i, n, du, dv, slot, tx, ty, z) : plain;

            void Tri(ChunkMesh.BucketData to, Vector3 p, Vector3 q, Vector3 r, Vector2 up0, Vector2 uq, Vector2 ur, UVRect uv, Vector3 tone,
                int nx, int ny, int nz, float ap = 1f, float aq = 1f, float ar = 1f)
            {
                Vector3 n = Vector3.Cross(q - p, r - p);
                if (n.LengthSquared() < 1e-6f)
                    return;
                n.Normalize();
                // The same tones as a cube's faces, blended by how the slope lies.
                Vector3 s = tone * (lightScale * (n.X * n.X * 0.85f + n.Z * n.Z * 0.66f + n.Y * n.Y * (ny > 0 ? 0.57f : 1f)));
                float w = field?.SampleWeight(tx + nx, ty + ny, z + nz) ?? 0f;
                Vector3 own = light.ToVector3();
                if (w > 0f) own = Vector3.Max(own, field.ApplyTo(light, w).ToVector3());
                VertexPositionColorTexture V(Vector3 at, Vector2 u, float ao) => new(at, new Color(own * s * ao), MapUv(u, uv));
                to.Faces.Add(V(p, up0, ap)); to.Faces.Add(V(q, uq, aq)); to.Faces.Add(V(r, ur, ar));
                to.AddTriMeta(new Color(s * ap), new Color(s * aq), new Color(s * ar), VoxelLight3D.PackCell(tx + nx - core.Left, ty + ny - core.Top, z + nz));
            }

            Vector2 P(Vector3 v) => new(v.X - tx, v.Z - z);
            if (occ[i - stepY] == 0)
            {
                UVRect uv = wild ? GrassTop3D.WildTop(slot, tx, ty, z, mowed) : grass && look != GrassStyle.Skin ? GrassTop3D.Uv(slot, tx, ty, z) : Face(-stepY, stepX, 1, rect);
                Span<float> ao = stackalloc float[4];
                for (int k = 0; k < 4; k++) ao[k] = (shape.Ups >> k & 1) != 0 ? 1f : CornerAo(occ, i - stepY, xs[k] * stepX, zs[k]);
                if (shape.Ups == 15)
                    for (int k = 0; k < 4; k++)
                        Tri(tops, top[k], top[(k + 1) % 4], top[4], P(top[k]), P(top[(k + 1) % 4]), P(top[4]), uv, tint, 0, -1, 0);
                else
                {
                    int s = Ramps3D.Shape.Seam02(shape.Ups) ? 0 : 1;
                    for (int k = s; k < s + 4; k += 2)
                    {
                        int p = k % 4, q = (k + 1) % 4, r = (k + 2) % 4;
                        Tri(tops, top[p], top[q], top[r], P(top[p]), P(top[q]), P(top[r]), uv, tint, 0, -1, 0, ao[p], ao[q], ao[r]);
                    }
                }
                if (wild && !mowed)
                    EmitBlades(grassTops.Faces, tx, ty, z, slot, new Color(light.ToVector3() * tint), grassTops, tint * lightScale,
                        VoxelLight3D.PackCell(tx - core.Left, ty - 1 - core.Top, z), shape);
            }
            if (occ[i + stepY] == 0)
            {
                UVRect uv = Face(stepY, stepX, -1, rect);
                Vector2 Q(Vector3 v) => new(v.X - tx, 1f - (v.Z - z));
                if (shape.Downs == 15)
                    for (int k = 0; k < 4; k++)
                        Tri(sides, bot[(k + 1) % 4], bot[k], bot[4], Q(bot[(k + 1) % 4]), Q(bot[k]), Q(bot[4]), uv, Vector3.One, 0, 1, 0);
                else
                {
                    int s = Ramps3D.Shape.Seam02(shape.Downs) ? 0 : 1;
                    for (int k = s; k < s + 4; k += 2)
                    {
                        int p = k % 4, q = (k + 1) % 4, r = (k + 2) % 4;
                        Tri(sides, bot[r], bot[q], bot[p], Q(bot[r]), Q(bot[q]), Q(bot[p]), uv, Vector3.One, 0, 1, 0);
                    }
                }
            }
            // What is left of the upright faces, between the two edges.
            UVRect lawn = wild ? GrassTop3D.WildTop(slot, tx, ty, z, true) : grass && look != GrassStyle.Skin ? GrassTop3D.Uv(slot, tx, ty, z) : rect;
            void Side(int k0, int k1, int nx, int nz, UVRect uv, Span<Vector3> tp, Span<Vector3> bt)
            {
                // The sliver beside a slope belongs to the slope.
                Vector3 tone = Vector3.One;
                if (grass && tp[k0].Y != tp[k1].Y)
                    (uv, tone) = (lawn, tint);
                Vector3 b0 = bt[k0], b1 = bt[k1], t0 = tp[k0], t1 = tp[k1];
                Vector2 U(Vector3 v, float u) => new(u, -ty - v.Y);
                Tri(sides, b0, b1, t1, U(b0, 1), U(b1, 0), U(t1, 0), uv, tone, nx, 0, nz);
                Tri(sides, b0, t1, t0, U(b0, 1), U(t1, 0), U(t0, 1), uv, tone, nx, 0, nz);
            }
            if (!hideFront && occ[i - 1] == 0) Side(0, 1, 0, -1, Face(-1, -stepX, stepY, sideRect), top, bot);
            if (!hideBack && occ[i + 1] == 0) Side(2, 3, 0, 1, Face(1, stepX, stepY, sideRect), top, bot);
            if (occ[i - stepX] == 0) Side(3, 0, -1, 0, Face(-stepX, 1, stepY, sideRect), top, bot);
            if (occ[i + stepX] == 0) Side(1, 2, 1, 0, Face(stepX, -1, stepY, sideRect), top, bot);
            return true;
        }

        // Half-blocks (shape 5) and sloped wedges (SlopeType 1..4) on the vanilla 2D layer.
        private static void EmitShapedVoxelFaces(
            ChunkMesh.BucketData bucket, int tx, int ty, int z, byte shape,
            in CellInfo info, Color tileLight, bool hideFront, bool hideBack,
            VoxelLight3D.LightField placedField, Rectangle core, float lightScale)
        {
            float x0 = tx, x1 = tx + 1f;
            float yBot = -(ty + 1), yTop = shape == 5 ? yBot + 0.5f : -ty;
            float z0 = z, z1 = z + 1f;
            Vector3 a = new(x0, yBot, z0), b = new(x1, yBot, z0), c = new(x1, yBot, z1), d = new(x0, yBot, z1);
            Vector3 e = new(x0, yTop, z0), f = new(x1, yTop, z0), g = new(x1, yTop, z1), h = new(x0, yTop, z1);
            // Each face takes the light of the air it looks at; a slope, that of the cell above or below it.
            Side(0, -1, 0, 1f, out var top); Side(0, 1, 0, 0.57f, out var bottom);
            Side(0, 0, -1, 0.66f, out var front); Side(0, 0, 1, 0.66f, out var back);
            Side(-1, 0, 0, 0.85f, out var west); Side(1, 0, 0, 0.85f, out var east);
            Side(0, shape is (byte)SlopeType.SlopeUpLeft or (byte)SlopeType.SlopeUpRight ? 1 : -1, 0, 0.92f, out var diag);
            UVRect rect = info.Rect;
            UVRect sideRect = info.SideRect;

            void Side(int nx, int ny, int nz, float bright, out (Color Shade, Color Scale, uint Cell) face)
            {
                float w = placedField?.SampleWeight(tx + nx, ty + ny, z + nz) ?? 0f;
                Vector3 lit = tileLight.ToVector3();
                if (w > 0f)
                    lit = Vector3.Max(lit, placedField.ApplyTo(tileLight, w).ToVector3() * lightScale);
                face = (new Color(lit * bright), new Color(Vector3.One * (bright * lightScale)),
                    VoxelLight3D.PackCell(tx + nx - core.Left, ty + ny - core.Top, z + nz));
            }

            void Quad(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Vector2 uv0, Vector2 uv1, Vector2 uv2, Vector2 uv3,
                in (Color Shade, Color Scale, uint Cell) face, in UVRect r)
                => EmitLitQuad(bucket, p0, p1, p2, p3, uv0, uv1, uv2, uv3, face.Shade, face.Scale, face.Cell, r);

            void Tri(Vector3 p0, Vector3 p1, Vector3 p2, Vector2 uv0, Vector2 uv1, Vector2 uv2,
                in (Color Shade, Color Scale, uint Cell) face, in UVRect r)
            {
                bucket.Faces.Add(new VertexPositionColorTexture(p0, face.Shade, MapUv(uv0, r)));
                bucket.Faces.Add(new VertexPositionColorTexture(p1, face.Shade, MapUv(uv1, r)));
                bucket.Faces.Add(new VertexPositionColorTexture(p2, face.Shade, MapUv(uv2, r)));
                bucket.AddTriMeta(face.Scale, face.Scale, face.Scale, face.Cell);
            }

            if (shape == 5)
            {
                Quad(e, f, g, h, Vector2.Zero, Vector2.UnitX, Vector2.One, Vector2.UnitY, top, rect);
                Quad(d, c, b, a, Vector2.Zero, Vector2.UnitX, Vector2.One, Vector2.UnitY, bottom, rect);
                if (!hideFront)
                    Quad(a, b, f, e, Vector2.One, Vector2.UnitY, new(0f, 0.5f), new(1f, 0.5f), front, sideRect);
                if (!hideBack)
                    Quad(d, h, g, c, Vector2.UnitY, new(0f, 0.5f), new(1f, 0.5f), Vector2.One, back, sideRect);
                Quad(a, e, h, d, Vector2.UnitY, new(0f, 0.5f), new(1f, 0.5f), Vector2.One, west, sideRect);
                Quad(b, c, g, f, Vector2.One, Vector2.UnitY, new(0f, 0.5f), new(1f, 0.5f), east, sideRect);
                return;
            }

            switch ((SlopeType)shape)
            {
                case SlopeType.SlopeDownLeft: // solid bottom + west
                    Quad(d, c, b, a, Vector2.Zero, Vector2.UnitX, Vector2.One, Vector2.UnitY, bottom, rect);
                    Quad(a, e, h, d, Vector2.UnitY, Vector2.Zero, Vector2.UnitX, Vector2.One, west, sideRect);
                    Quad(e, b, c, h, Vector2.Zero, Vector2.UnitX, Vector2.One, Vector2.UnitY, diag, rect);
                    if (!hideFront) Tri(a, b, e, Vector2.UnitY, Vector2.One, Vector2.Zero, front, sideRect);
                    if (!hideBack) Tri(d, h, c, Vector2.UnitY, Vector2.Zero, Vector2.One, back, sideRect);
                    break;
                case SlopeType.SlopeDownRight: // solid bottom + east
                    Quad(d, c, b, a, Vector2.Zero, Vector2.UnitX, Vector2.One, Vector2.UnitY, bottom, rect);
                    Quad(b, c, g, f, Vector2.One, Vector2.UnitY, Vector2.Zero, Vector2.UnitX, east, sideRect);
                    Quad(a, f, g, d, Vector2.Zero, Vector2.UnitX, Vector2.One, Vector2.UnitY, diag, rect);
                    if (!hideFront) Tri(a, b, f, Vector2.UnitY, Vector2.One, Vector2.UnitX, front, sideRect);
                    if (!hideBack) Tri(d, g, c, Vector2.UnitY, Vector2.UnitX, Vector2.One, back, sideRect);
                    break;
                case SlopeType.SlopeUpLeft: // solid top + west
                    Quad(e, f, g, h, Vector2.Zero, Vector2.UnitX, Vector2.One, Vector2.UnitY, top, rect);
                    Quad(a, e, h, d, Vector2.UnitY, Vector2.Zero, Vector2.UnitX, Vector2.One, west, sideRect);
                    Quad(d, g, f, a, Vector2.Zero, Vector2.UnitX, Vector2.One, Vector2.UnitY, diag, rect);
                    if (!hideFront) Tri(a, f, e, Vector2.UnitY, Vector2.UnitX, Vector2.Zero, front, sideRect);
                    if (!hideBack) Tri(d, h, g, Vector2.UnitY, Vector2.Zero, Vector2.UnitX, back, sideRect);
                    break;
                case SlopeType.SlopeUpRight: // solid top + east
                    Quad(e, f, g, h, Vector2.Zero, Vector2.UnitX, Vector2.One, Vector2.UnitY, top, rect);
                    Quad(b, c, g, f, Vector2.One, Vector2.UnitY, Vector2.Zero, Vector2.UnitX, east, sideRect);
                    Quad(c, b, e, h, Vector2.Zero, Vector2.UnitX, Vector2.One, Vector2.UnitY, diag, rect);
                    if (!hideFront) Tri(b, f, e, Vector2.One, Vector2.UnitX, Vector2.Zero, front, sideRect);
                    if (!hideBack) Tri(c, h, g, Vector2.One, Vector2.Zero, Vector2.UnitX, back, sideRect);
                    break;
            }
        }

        // Blades of wild grass on top of a block: a triangle each, seen from both sides.
        private static void EmitBlades(List<VertexPositionColorTexture> verts, int tx, int ty, int z, int slot, Color light,
            ChunkMesh.BucketData meta = null, Vector3 baseScale = default, uint cell = VoxelLight3D.NoCell, Ramps3D.Shape ground = default)
        {
            int count = GrassTop3D.Blades(tx, z);
            if (count == 0) return;
            UVRect lawn = GrassTop3D.WildTop(slot, tx, ty, z, true);
            for (int k = 0; k < count; k++)
            {
                uint h = TreeHash(tx, ty, z, 40 + k);
                float tall = 0.16f + (h >> 16 & 63) / 63f * 0.3f, bright = 0.92f + (h >> 12 & 15) * 0.02f;
                var (sin, cos) = MathF.SinCos((h >> 22) * 0.0123f);
                Vector3 foot = new(tx + (h & 255) / 255f, -ty - 0.02f, z + (h >> 8 & 255) / 255f);
                foot.Y -= 1f - ground.Top(foot.X - tx, foot.Z - z);
                Vector3 wide = new Vector3(cos, 0, sin) * 0.075f;
                Color low = new(light.ToVector3() * bright * 0.75f), high = new(light.ToVector3() * bright * 1.2f);
                VertexPositionColorTexture a = new(foot - wide, low, MapUv(Vector2.Zero, lawn)),
                    b = new(foot + wide, low, MapUv(Vector2.UnitX, lawn)),
                    tip = new(foot + new Vector3(sin * 0.12f, tall, cos * 0.12f), high, MapUv(new Vector2(0.5f, 1f), lawn));
                verts.Add(a); verts.Add(b); verts.Add(tip);
                verts.Add(b); verts.Add(a); verts.Add(tip);
                if (meta != null)
                {
                    Color lowS = new(baseScale * (bright * 0.75f));
                    Color highS = new(baseScale * MathF.Min(1f, bright * 1.2f));
                    meta.AddTriMeta(lowS, lowS, highS, cell);
                    meta.AddTriMeta(lowS, lowS, highS, cell);
                }
            }
        }

        // Classic voxel corner AO: side1/side2/corner occluders in the plane one
        // step outside the face. Both sides solid -> darkest; two of three ->
        // dark; one -> slight; none -> full light.
        private static float CornerAo(byte[] occ, int outside, int u, int v)
        {
            int s1 = occ[outside + u] & 1, s2 = occ[outside + v] & 1, c = occ[outside + u + v] & 1;
            int sum = s1 + s2 + c;
            return (s1 & s2) != 0 ? 0.68f : sum >= 2 ? 0.80f : sum == 1 ? 0.90f : 1f;
        }

        private static void EmitLitQuad(
            ChunkMesh.BucketData bucket,
            Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3,
            Vector2 uv0, Vector2 uv1, Vector2 uv2, Vector2 uv3,
            Color shade, Color scale, uint cell, UVRect rect, bool contact = false,
            float ao0 = 1f, float ao1 = 1f, float ao2 = 1f, float ao3 = 1f)
        {
            EmitQuad(bucket.Faces, p0, p1, p2, p3, uv0, uv1, uv2, uv3, shade, rect, contact, ao0, ao1, ao2, ao3);
            Vector3 sv = scale.ToVector3();
            Color s0 = new Color(sv * ((contact ? 0.82f : 1f) * ao0));
            Color s1 = contact && p1.Y == p0.Y ? s0 : new Color(sv * ao1);
            Color s2 = new Color(sv * ao2);
            Color s3 = contact && p3.Y == p0.Y ? s0 : new Color(sv * ao3);
            bucket.AddQuadMeta(s0, s1, s2, s3, cell);
        }

        private static void EmitQuad(
            List<VertexPositionColorTexture> bucket,
            Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3,
            Vector2 uv0, Vector2 uv1, Vector2 uv2, Vector2 uv3,
            Color shade, UVRect rect, bool contact = false,
            float ao0 = 1f, float ao1 = 1f, float ao2 = 1f, float ao3 = 1f)
        {
            Color lower = new Color(shade.ToVector3() * (contact ? 0.82f : 1f) * ao0);
            Color second = contact && p1.Y == p0.Y ? lower : new Color(shade.ToVector3() * ao1);
            Color third = new Color(shade.ToVector3() * ao2);
            Color fourth = contact && p3.Y == p0.Y ? lower : new Color(shade.ToVector3() * ao3);
            bucket.Add(new VertexPositionColorTexture(p0, lower, MapUv(uv0, rect)));
            bucket.Add(new VertexPositionColorTexture(p1, second, MapUv(uv1, rect)));
            bucket.Add(new VertexPositionColorTexture(p2, third, MapUv(uv2, rect)));
            bucket.Add(new VertexPositionColorTexture(p0, lower, MapUv(uv0, rect)));
            bucket.Add(new VertexPositionColorTexture(p2, third, MapUv(uv2, rect)));
            bucket.Add(new VertexPositionColorTexture(p3, fourth, MapUv(uv3, rect)));
        }

        private static Vector2 MapUv(Vector2 uv, UVRect rect)
        {
            return new Vector2(
                rect.U0 + uv.X * (rect.U1 - rect.U0),
                rect.V0 + uv.Y * (rect.V1 - rect.V0));
        }

        private static Texture2D GetTileTexture(ushort tileType)
        {
            try
            {
                if (tileType >= TextureAssets.Tile.Length)
                    return null;
                if (TextureAssets.Tile[tileType] == null)
                    return null;
                if (!TextureAssets.Tile[tileType].IsLoaded)
                    Main.instance?.LoadTiles(tileType);
                return TextureAssets.Tile[tileType]?.IsLoaded == true ? TextureAssets.Tile[tileType].Value : null;
            }
            catch
            {
                return null;
            }
        }

        private bool TryGetTileTextureCached(ushort tileType, out Texture2D tex)
        {
            if (!_tileTextures.TryGetValue(tileType, out tex) || tex == null)
            {
                tex = GetTileTexture(tileType);
                if (tex != null)
                    _tileTextures[tileType] = tex;
            }
            return tex != null && !tex.IsDisposed;
        }

        private static bool IsFurniture(ushort type) => type switch
        {
            TileID.Trees or TileID.Torches or TileID.Campfire or TileID.MushroomPlants
                or TileID.Plants or TileID.Plants2 => false,
            TileID.Sunflower or TileID.Cactus or TileID.Statues or TileID.Tombstones
                or TileID.LargePiles or TileID.LargePiles2 or TileID.Saplings or TileID.Banners
                or TileID.Rope or TileID.SilkRope or TileID.WebRope or TileID.VineRope => true,
            TileID.Containers or TileID.Containers2 or TileID.WorkBenches or TileID.Furnaces
                or TileID.Anvils or TileID.Tables or TileID.Chairs or TileID.ClosedDoor
                or TileID.OpenDoor or TileID.Beds or TileID.Loom or TileID.AlchemyTable
                or TileID.Bottles or TileID.Signs or TileID.Pots or TileID.Heart
                or TileID.ShadowOrbs or TileID.DemonAltar or TileID.ManaCrystal => true,
            _ => Main.tileSolidTop[type] || (Main.tileFrameImportant[type]
                && Terraria.ObjectData.TileObjectData.GetTileData(type, 0) is { } data
                && (data.Width > 1 || data.Height > 1))
        };

        // Top-left texture pixel of a placed object, as vanilla TileObject.Place computes it.
        private static Point StyleFrame(Terraria.ObjectData.TileObjectData data, int style)
        {
            if (data == null)
                return Point.Zero;
            int index = data.CalculatePlacementStyle(style, 0, -1), line = 0;
            if (data.StyleWrapLimit > 0)
            {
                line = index / data.StyleWrapLimit * data.StyleLineSkip;
                index %= data.StyleWrapLimit;
            }
            return data.StyleHorizontal
                ? new(data.CoordinateFullWidth * index, data.CoordinateFullHeight * line)
                : new(data.CoordinateFullWidth * line, data.CoordinateFullHeight * index);
        }

        private static int ColumnWidth(Terraria.ObjectData.TileObjectData data)
            => data == null ? 18 : data.CoordinateWidth + data.CoordinatePadding;

        private static int RowHeight(Terraria.ObjectData.TileObjectData data, int row)
            => data == null || row >= data.CoordinateHeights.Length ? 18 : data.CoordinateHeights[row] + data.CoordinatePadding;

        private static bool Fits(Texture2D tex, Rectangle r) =>
            r.Width > 0 && r.Height > 0 && r.X >= 0 && r.Y >= 0
            && r.X <= tex.Width - r.Width && r.Y <= tex.Height - r.Height;

        private static UVRect FrameUv(Texture2D tex, Rectangle r) => FrameUv(tex.Width, tex.Height, r);

        private static UVRect FrameUv(int width, int height, Rectangle r) => new UVRect(
            (r.X + 0.5f) / width, (r.Y + 0.5f) / height,
            (r.Right - 0.5f) / width, (r.Bottom - 0.5f) / height);

        // Vanilla's palm sheet row: beach palms 0-3 by the sand they grow on, oasis palms 4-7.
        private static int PalmStyle(int tx, int ty)
        {
            while (ty < Main.maxTilesY - 1 && Main.tile[tx, ty].HasTile && Main.tile[tx, ty].TileType == TileID.PalmTree)
                ty++;
            int sand = Main.tile[tx, ty].TileType switch
            {
                TileID.Crimsand => 1, TileID.Pearlsand => 2, TileID.Ebonsand => 3, _ => 0
            };
            return WorldGen.IsPalmOasisTree(tx) ? sand + 4 : sand;
        }

        private static bool ComputeFrameRect(Texture2D tex, Tile tile, int tx, int ty, out UVRect rect)
        {
            Rectangle frame = new Rectangle(tile.TileFrameX, tile.TileFrameY, 16, 16);
            if (tile.TileType == TileID.PalmTree)
                frame = new Rectangle(tile.TileFrameX, 22 * PalmStyle(tx, ty), 20, 16);
            else if (tile.TileType == TileID.Torches
                || (World3D.IsTree(tile.TileType) && tile.TileType is not (TileID.MushroomTrees or TileID.Cactus)))
                frame.Width = frame.Height = 20;
            if (tile.TileType == TileID.Trees)
                frame.X += TrunkSheet(tx, ty);
            rect = default;
            if (!Fits(tex, frame))
                return false;
            rect = FrameUv(tex, frame);
            return true;
        }

        // Vanilla keeps each biome's trunk beside the forest one in Tiles_5, 176 pixels
        // apart, chosen by the ground under the tree (TileDrawing.GetTreeBiome).
        private static int TrunkSheet(int tx, int ty)
        {
            int x = World3D.TreeColumn(tx, ty);
            while (ty < Main.maxTilesY - 1 && Main.tile[x, ty].HasTile && Main.tile[x, ty].TileType == TileID.Trees)
                ty++;
            int biome = TileDrawing.GetTreeVariant(x, ty);
            return biome < 7 ? 176 * (biome + 1) : 0;
        }

        private static void EmitCrossedProp(
            List<VertexPositionColorTexture> bucket, int tx, int ty, float zCenter, UVRect rect, Color shade, bool tree)
        {
            float x0 = tx;
            float x1 = tx + 1f;
            // Preserve the 20px tree frame on a 16px grid without sampling atlas gutters.
            float overlap = tree ? 2f / 16f : 0f;
            float yBot = -(ty + 1) - overlap;
            float yTop = -ty + overlap;
            float z0 = zCenter - 0.5f;
            float z1 = zCenter + 0.5f;
            // UV: u along the diagonal, v = 1 at bottom, v = 0 at top.
            Vector2 bot0 = new Vector2(0f, 1f);
            Vector2 bot1 = new Vector2(1f, 1f);
            Vector2 top1 = new Vector2(1f, 0f);
            Vector2 top0 = new Vector2(0f, 0f);
            EmitQuad(bucket,
                new Vector3(x0, yBot, z0), new Vector3(x1, yBot, z1),
                new Vector3(x1, yTop, z1), new Vector3(x0, yTop, z0),
                bot0, bot1, top1, top0, shade, rect);
            EmitQuad(bucket,
                new Vector3(x1, yBot, z0), new Vector3(x0, yBot, z1),
                new Vector3(x0, yTop, z1), new Vector3(x1, yTop, z0),
                bot0, bot1, top1, top0, shade, rect);
        }

        private static UVRect ComputeTileRect(Texture2D tex)
        {
            if (tex == null)
                return new UVRect(0f, 0f, 1f, 1f);

            Rectangle crop;
            if (tex.Width >= 34 && tex.Height >= 34)
                crop = new Rectangle(18, 18, 16, 16);
            else
                crop = new Rectangle(0, 0, Math.Min(16, tex.Width), Math.Min(16, tex.Height));

            // Tiny inset so PointClamp never samples adjacent sprite-sheet padding.
            return FrameUv(tex, crop);
        }

        // Every tree except the common one: trunk tile, then the leaves vanilla draws with it.
        private static void EmitTree(ChunkMesh chunk, ChunkMesh.BucketData trunk, Tile t,
            int tx, int ty, float z, UVRect rect, Color light, uint cell)
        {
            bool palm = t.TileType == TileID.PalmTree;
            if (!(palm && t.TileFrameX is >= 88 and <= 132)) // the palm crown brings its own piece of trunk
            {
                float x = tx + 0.5f + World3D.TreeLean(tx, ty);
                int start = trunk.Faces.Count;
                float overlap = palm || t.TileType is TileID.MushroomTrees or TileID.Cactus ? 0f : 2f / 16f;
                EmitCrossedSprite(trunk.Faces, x, -ty - 1 - overlap, z, palm ? 20f / 16f : 1f, 1f + 2f * overlap,
                    2, t.TileType == TileID.Cactus ? 0f : MathHelper.PiOver4, rect, light);
                trunk.TagUniform(start, Color.White, cell);
                Capture(chunk, trunk.Faces, start, PartKind.Trunk, tx, ty);
            }
            EmitFoliage(chunk, t, tx, ty, light, cell);
        }

        // The crown or branch vanilla draws over this tile (TileDrawing.DrawTrees), if any.
        // Only vanilla's pixels: without the sheet there are no leaves.
        private static void EmitFoliage(ChunkMesh chunk, Tile t, int tx, int ty, Color light, uint cell)
        {
            int frameX = t.TileFrameX, frameY = t.TileFrameY;
            // A branch belongs to the trunk next to it: it takes that trunk's depth and shake.
            int trunk = tx, style, frame, width, height;
            float bottom = -ty - 1, x = tx + 0.5f, leaves = 0.8f; // share of the sprite above its trunk stub
            bool branch = false;
            Texture2D tex;
            if (t.TileType == TileID.PalmTree)
            {
                if (frameX is < 88 or > 132)
                    return;
                int palm = PalmStyle(tx, ty);
                bool oasis = palm >= 4;
                (style, width, height, frame) = (oasis ? 21 : 15, oasis ? 114 : 80, oasis ? 98 : 80, (frameX - 88) / 22);
                tex = FoliageTexture(style, false);
                (x, leaves) = (x + World3D.TreeLean(tx, ty), 0.7f);
                bottom -= oasis ? 2f / 16f : 0f;
                EmitCrown(chunk, tex, new Rectangle(frame * (width + 2), oasis ? (palm - 4) * height : palm * 82, width, height),
                    style, t.TileType, x, bottom, World3D.GetPropZ(tx, ty, t.TileType), leaves, trunk, ty, light, cell);
                return;
            }
            if (t.TileType == TileID.MushroomTrees)
            {
                if (frameX < 36 || TextureAssets.ShroomCap is not { IsLoaded: true, Value: { IsDisposed: false } cap })
                    return;
                frame = frameY / 18 * 62;
                EmitCrown(chunk, cap, new Rectangle(frame, 0, 60, 42), 0, t.TileType, x, bottom,
                    World3D.GetPropZ(tx, ty, t.TileType), 0.7f, trunk, ty, light, cell, new Rectangle(frame, 28, 60, 14));
                return;
            }
            if (frameY is < 198 or > 242 || frameX is not (22 or 44 or 66))
                return;
            branch = frameX != 22;
            trunk += frameX == 44 ? 1 : frameX == 66 ? -1 : 0;
            (style, frame, width, height) = (0, WorldGen.GetTreeFrame(t), 0, 0);
            bool grows = t.TileType switch
            {
                TileID.Trees => WorldGen.GetCommonTreeFoliageData(tx, ty, trunk - tx, ref frame, ref style, out _, out width, out height),
                >= TileID.TreeTopaz and <= TileID.TreeAmber =>
                    WorldGen.GetGemTreeFoliageData(tx, ty, trunk - tx, ref frame, ref style, out _, out width, out height),
                TileID.VanityTreeSakura or TileID.VanityTreeYellowWillow =>
                    WorldGen.GetVanityTreeFoliageData(tx, ty, trunk - tx, ref frame, ref style, out _, out width, out height),
                TileID.TreeAsh => WorldGen.GetAshTreeFoliageData(tx, ty, trunk - tx, ref frame, ref style, out _, out width, out height),
                _ => false
            };
            if (!grows || (tex = FoliageTexture(style, branch)) == null)
                return;
            float z = World3D.GetPropZ(trunk, ty, t.TileType);
            if (branch)
                EmitBranch(chunk, tex, frame, frameX == 44, style, t.TileType, tx, ty, z, trunk, light, cell);
            else
            {
                leaves = style is 2 or 11 or 13 ? 0.65f : style == 29 ? 0.75f : leaves; // jungle and sakura bare more wood
                int left = frame * (width + 2);
                EmitCrown(chunk, tex, new Rectangle(left, 0, width, height), style, t.TileType, x, bottom, z, leaves,
                    trunk, ty, light, cell, style == 14 ? new Rectangle(left, 56, width, 21) : null); // mushroom gills
            }
        }

        private static Texture2D FoliageTexture(int style, bool branch)
        {
            var sheets = branch ? TextureAssets.TreeBranch : TextureAssets.TreeTop;
            var asset = style >= 100 // a mod's tree brings its own sheets
                ? PlantLoader.Get<ModTree>(TileID.Trees, style - 100) is { } tree
                    ? branch ? tree.GetBranchTextures() : tree.GetTopTextures() : null
                : style >= 0 && style < sheets.Length ? sheets[style] : null;
            return asset?.IsLoaded == true && asset.Value is { IsDisposed: false } tex ? tex : null;
        }

        // A crown sprite as a volume: upright copies for the sides, and the top of the
        // crown laid nearly level, a third of a turn apart, for the views from above and
        // below. A mushroom cap is domed instead, with its `underside` flat across the rim.
        private static void EmitCrown(ChunkMesh chunk, Texture2D tex, Rectangle source, int sheet, ushort type,
            float x, float bottom, float z, float leaves, int trunkX, int ty, Color light, uint cell, Rectangle? underside = null)
        {
            if (tex == null || !Fits(tex, source))
                return;
            var info = chunk.BucketInfo(Layer.TreeTop, type, tex, sheet);
            var bucket = info.Faces;
            int start = bucket.Count;
            float width = source.Width / 16f, height = source.Height / 16f;
            UVRect whole = FrameUv(tex, source);
            EmitCrossedSprite(bucket, x, bottom, z, width, height, 3, 0f, whole, light);
            float room = Math.Min(z, World3D.Depth - z) - 0.1f;
            float span = height * leaves, low = bottom + height - span;
            if (underside is { } gills)
            {
                EmitFoldedLayer(bucket, x, bottom + height * 0.25f, z, width * 0.46f, room, 0f, 1f, 0f,
                    FrameUv(tex, gills), new Color(light.ToVector3() * 0.75f));
                EmitFoldedLayer(bucket, x, bottom + height * 0.45f, z, width * 0.46f, room, height * 0.45f, 0f, 0.8f,
                    FrameUv(tex, new Rectangle(source.X, source.Y, source.Width, (int)(source.Height * leaves))), light);
            }
            else
            {
                float fold = leaves * 0.6f; // about the crown's widest row
                for (int i = 0; i < 3; i++) // kept inside the crown, narrowest on top
                {
                    float radius = width * (i == 2 ? 0.28f : 0.4f);
                    EmitLevelLeaves(bucket, new(x, low + span * (0.18f + 0.21f * i), z), radius,
                        radius * 2f * fold * height / width, room, 0.5f + i * MathHelper.TwoPi / 3, fold, whole, light);
                }
            }
            info.TagUniform(start, Color.White, cell);
            Capture(chunk, bucket, start, PartKind.Crown, trunkX, ty);
        }

        // The sprite's rows down to `fold`, mirrored about that row and lying almost flat:
        // a round head of leaves bordered by its own ragged outline, without the wood below.
        // Turned `turn` about the vertical and tipped a little, so it keeps some height
        // when seen from the side.
        private static void EmitLevelLeaves(List<VertexPositionColorTexture> bucket, Vector3 centre, float radius,
            float depth, float room, float turn, float fold, UVRect rect, Color shade)
        {
            (float sin, float cos) = MathF.SinCos(turn);
            Vector3 across = new Vector3(cos, 0f, sin) * radius;
            Vector3 along = new Vector3(-sin, 0.22f, cos) * depth;
            Vector3 Point(int i, int j)
            {
                Vector3 p = centre + across * i + along * j;
                p.Z = Math.Clamp(p.Z, centre.Z - room, centre.Z + room);
                return p;
            }
            EmitQuad(bucket, Point(-1, -1), Point(1, -1), Point(1, 0), Point(-1, 0),
                Vector2.Zero, Vector2.UnitX, new(1f, fold), new(0f, fold), shade, rect);
            EmitQuad(bucket, Point(-1, 0), Point(1, 0), Point(1, 1), Point(-1, 1),
                new(0f, fold), new(1f, fold), Vector2.UnitX, Vector2.Zero, shade, rect);
        }

        // A level sheet folded along its middle line, its centre `bulge` above its corners.
        // Both halves run from the sprite's `rim` row at the edge to its `fold` row in the
        // middle (shares of `rect`), which rounds a mushroom cap and its gills.
        private static void EmitFoldedLayer(List<VertexPositionColorTexture> bucket, float x, float y, float z,
            float radius, float room, float bulge, float rim, float fold, UVRect rect, Color shade)
        {
            Vector3 Point(int i, int j) =>
                new(x + i * radius, y + bulge * (1f - (i * i + j * j) * 0.5f), z + Math.Clamp(j * radius, -room, room));
            Vector2 Map(int i, int j) => new((i + 1) * 0.5f, j == 0 ? fold : rim);
            for (int i = -1; i < 1; i++)
                for (int j = -1; j < 1; j++)
                    EmitQuad(bucket, Point(i, j), Point(i + 1, j), Point(i + 1, j + 1), Point(i, j + 1),
                        Map(i, j), Map(i + 1, j), Map(i + 1, j + 1), Map(i, j + 1), shade, rect);
        }

        // Vanilla's 40x40 branch, where vanilla puts it, also turned about its own wood;
        // its leaf end is crossed so it keeps a body when seen along the branch.
        private static void EmitBranch(ChunkMesh chunk, Texture2D tex, int frame, bool left, int style, ushort type,
            int tx, int ty, float z, int trunkX, Color light, uint cell)
        {
            const float Size = 40f / 16f, Leaves = 24f / 16f;
            var source = new Rectangle(left ? 0 : 42, frame * 42, 40, 40);
            if (!Fits(tex, source))
                return;
            var info = chunk.BucketInfo(Layer.TreeTop, type, tex, 1000 + style);
            var bucket = info.Faces;
            int start = bucket.Count;
            float x0 = left ? tx + 1 - Size : tx, x1 = x0 + Size;
            float top = -ty + 12f / 16f, bottom = top - Size, wood = top - 27f / 16f;
            UVRect rect = FrameUv(tex, source);
            for (int plane = -1; plane <= 1; plane++)
            {
                (float sin, float cos) = MathF.SinCos(plane * MathHelper.Pi / 3);
                Vector3 Point(float x, float y) => new(x, wood + (y - wood) * cos, z + (y - wood) * sin);
                EmitQuad(bucket, Point(x0, bottom), Point(x1, bottom), Point(x1, top), Point(x0, top),
                    Vector2.UnitY, Vector2.One, Vector2.UnitX, Vector2.Zero, light, rect);
            }
            float end = left ? x0 + Leaves / 2 : x1 - Leaves / 2;
            EmitQuad(bucket, new(end, bottom, z - Leaves / 2), new(end, bottom, z + Leaves / 2),
                new(end, top, z + Leaves / 2), new(end, top, z - Leaves / 2),
                Vector2.UnitY, Vector2.One, Vector2.UnitX, Vector2.Zero, light,
                FrameUv(tex, new Rectangle(left ? 0 : source.Right - 24, source.Y, 24, 40)));
            info.TagUniform(start, Color.White, cell);
            Capture(chunk, bucket, start, PartKind.Crown, trunkX, ty);
        }

        // Upright copies of one sprite turned evenly about the vertical axis through (x, z).
        private static void EmitCrossedSprite(List<VertexPositionColorTexture> bucket, float x, float bottom, float z,
            float width, float height, int planes, float turn, UVRect rect, Color shade)
        {
            float room = Math.Min(z, World3D.Depth - z) - 0.1f;
            for (int i = 0; i < planes; i++)
            {
                (float sin, float cos) = MathF.SinCos(turn + MathHelper.Pi * i / planes);
                float dx = cos * width / 2, dz = Math.Clamp(sin * width / 2, -room, room);
                EmitQuad(bucket, new(x - dx, bottom, z - dz), new(x + dx, bottom, z + dz),
                    new(x + dx, bottom + height, z + dz), new(x - dx, bottom + height, z - dz),
                    Vector2.UnitY, Vector2.One, Vector2.UnitX, Vector2.Zero, shade, rect);
            }
        }

        // See-through slatted platform: two parallel wooden slats with a clear
        // open gap (z+0.38..z+0.62) and thin seam gaps at both ends, so looking
        // straight down a shaft shows through. Top stays at -ty (feet on planks).
        private static void EmitPlatformSlab(
            ChunkMesh.BucketData bucket, ChunkMesh.BucketData topOnly, ChunkMesh.BucketData clear, int tx, int ty, int z, int row, int texW, int texH,
            Color tileLight, uint cell, PlatformStyle style, ushort[] grid, CellInfo[] cells, int tile, int depth)
        {
            if (style == PlatformStyle.Today)
            {
                UVRect rect = FrameUv(texW, texH, new Rectangle(0, row, 16, 8));
                EmitPlatformSlat(bucket, tx, ty, z, z + 0.08f, z + 0.38f, rect, tileLight, cell);
                EmitPlatformSlat(bucket, tx, ty, z, z + 0.62f, z + 0.92f, rect, tileLight, cell);
                return;
            }
            byte FlagsAt(int t, int lz)
            {
                if ((uint)lz >= (uint)depth || (uint)t >= GridWidth * GridHeight) return 0;
                ushort nc = grid[t * depth + lz];
                return nc == 0 ? (byte)0 : (byte)cells[nc].Flags;
            }
            byte fNegX = FlagsAt(tile - 1, z);
            byte fPosX = FlagsAt(tile + 1, z);
            byte fNegZ = FlagsAt(tile, z - 1);
            byte fPosZ = FlagsAt(tile, z + 1);
            bool pNX = (fNegX & (byte)CellFlags.Platform) != 0, sNX = (fNegX & (byte)CellFlags.Solid) != 0;
            bool pPX = (fPosX & (byte)CellFlags.Platform) != 0, sPX = (fPosX & (byte)CellFlags.Solid) != 0;
            bool pNZ = (fNegZ & (byte)CellFlags.Platform) != 0, sNZ = (fNegZ & (byte)CellFlags.Solid) != 0;
            bool pPZ = (fPosZ & (byte)CellFlags.Platform) != 0, sPZ = (fPosZ & (byte)CellFlags.Solid) != 0;

            bool cNX = pNX || sNX, cPX = pPX || sPX, cNZ = pNZ || sNZ, cPZ = pPZ || sPZ;
            Color top = tileLight, bottom = tileLight * 0.57f, side = tileLight * 0.72f;
            Color botScale = new(0.57f, 0.57f, 0.57f), sideScale = new(0.72f, 0.72f, 0.72f);

            int PickCol(bool lPlat, bool lWall, bool rPlat, bool rWall)
            {
                if (texW < 108) return 0;
                if (lPlat && rPlat) return 0;
                if (!lPlat && rPlat) return lWall ? 3 : 2;
                if (lPlat && !rPlat) return rWall ? 4 : 1;
                if (lWall) return 3;
                if (rWall) return 4;
                return 5;
            }
            UVRect SpriteUv(int col, int px, int py, int pw, int ph)
                => FrameUv(texW, texH, new Rectangle(col * 18 + px, row + py, pw, ph));

            void EmitSideFace(float x0, float x1, float z0, float z1, float yTop, int heightPx,
                int face, bool lPlat, bool lWall, bool rPlat, bool rWall, bool allowBracket)
            {
                int col = PickCol(lPlat, lWall, rPlat, rWall);
                bool bracket = allowBracket && (col == 3 || col == 4) && row + 16 <= texH;
                int hPx = bracket ? 16 : heightPx;
                float yBot = yTop - hPx / 16f;
                UVRect uv = SpriteUv(col, 0, 0, 16, hPx);
                switch (face)
                {
                    case 0: // -Z
                        EmitLitQuad(bucket, new(x0, yBot, z0), new(x1, yBot, z0), new(x1, yTop, z0), new(x0, yTop, z0),
                            new(1f, 1f), new(0f, 1f), new(0f, 0f), new(1f, 0f), side, sideScale, cell, uv);
                        break;
                    case 1: // +Z
                        EmitLitQuad(bucket, new(x0, yBot, z1), new(x0, yTop, z1), new(x1, yTop, z1), new(x1, yBot, z1),
                            new(0f, 1f), new(0f, 0f), new(1f, 0f), new(1f, 1f), side, sideScale, cell, uv);
                        break;
                    case 2: // -X
                        EmitLitQuad(bucket, new(x0, yBot, z0), new(x0, yTop, z0), new(x0, yTop, z1), new(x0, yBot, z1),
                            new(0f, 1f), new(0f, 0f), new(1f, 0f), new(1f, 1f), side, sideScale, cell, uv);
                        break;
                    case 3: // +X
                        EmitLitQuad(bucket, new(x1, yBot, z0), new(x1, yBot, z1), new(x1, yTop, z1), new(x1, yTop, z0),
                            new(1f, 1f), new(0f, 1f), new(0f, 0f), new(1f, 0f), side, sideScale, cell, uv);
                        break;
                }
            }

            void EmitBox(float x0, float x1, float z0, float z1, float yBot, float yTop,
                bool drawNX, bool drawPX, bool drawNZ, bool drawPZ, int grainRow,
                int sideH, int endColZ, int endColX, bool topTrimNX, bool topTrimPX, bool topTrimNZ, bool topTrimPZ)
            {
                float tx0 = topTrimNX ? x0 + 2f / 16f : x0;
                float tx1 = topTrimPX ? x1 - 2f / 16f : x1;
                float tz0 = topTrimNZ ? z0 + 2f / 16f : z0;
                float tz1 = topTrimPZ ? z1 - 2f / 16f : z1;
                int pwX = Math.Max(1, (int)MathF.Round((tx1 - tx0) * 16f));
                int pwZ = Math.Max(1, (int)MathF.Round((tz1 - tz0) * 16f));
                int u0 = topTrimNX ? 2 : 0;
                // Top/bottom: exact 1:1 pixel scale (tile in bands of <= 8 rows so nothing stretches).
                float curZ = tz0;
                int remZ = pwZ;
                while (remZ > 0)
                {
                    int band = Math.Min(8, remZ);
                    float nextZ = curZ + band / 16f;
                    int sy = Math.Clamp(grainRow, 0, Math.Max(0, 8 - band));
                    UVRect uv = SpriteUv(0, Math.Min(u0, 16 - pwX), sy, pwX, band);
                    EmitLitQuad(bucket, new(tx0, yTop, curZ), new(tx1, yTop, curZ), new(tx1, yTop, nextZ), new(tx0, yTop, nextZ),
                        new(0f, 0f), new(1f, 0f), new(1f, 1f), new(0f, 1f), top, Color.White, cell, uv);
                    EmitLitQuad(bucket, new(tx0, yBot, nextZ), new(tx1, yBot, nextZ), new(tx1, yBot, curZ), new(tx0, yBot, curZ),
                        new(0f, 0f), new(1f, 0f), new(1f, 1f), new(0f, 1f), bottom, botScale, cell, uv);
                    curZ = nextZ;
                    remZ -= band;
                }
                int fxPx = Math.Max(1, (int)MathF.Round((x1 - x0) * 16f));
                int fzPx = Math.Max(1, (int)MathF.Round((z1 - z0) * 16f));
                if (drawNZ)
                {
                    UVRect uv = SpriteUv(endColZ, 0, 0, fxPx, sideH);
                    EmitLitQuad(bucket, new(x0, yBot, z0), new(x1, yBot, z0), new(x1, yTop, z0), new(x0, yTop, z0),
                        new(1f, 1f), new(0f, 1f), new(0f, 0f), new(1f, 0f), side, sideScale, cell, uv);
                }
                if (drawPZ)
                {
                    UVRect uv = SpriteUv(endColZ, 0, 0, fxPx, sideH);
                    EmitLitQuad(bucket, new(x0, yBot, z1), new(x0, yTop, z1), new(x1, yTop, z1), new(x1, yBot, z1),
                        new(0f, 1f), new(0f, 0f), new(1f, 0f), new(1f, 1f), side, sideScale, cell, uv);
                }
                if (drawNX)
                {
                    UVRect uv = SpriteUv(endColX, 0, 0, fzPx, sideH);
                    EmitLitQuad(bucket, new(x0, yBot, z0), new(x0, yTop, z0), new(x0, yTop, z1), new(x0, yBot, z1),
                        new(0f, 1f), new(0f, 0f), new(1f, 0f), new(1f, 1f), side, sideScale, cell, uv);
                }
                if (drawPX)
                {
                    UVRect uv = SpriteUv(endColX, 0, 0, fzPx, sideH);
                    EmitLitQuad(bucket, new(x1, yBot, z0), new(x1, yBot, z1), new(x1, yTop, z1), new(x1, yTop, z0),
                        new(1f, 1f), new(0f, 1f), new(0f, 0f), new(1f, 0f), side, sideScale, cell, uv);
                }
            }

            // A box in tile pixels whose sprite grain runs along X or Z. Every face keeps the sheet's pixel size.
            void Beam(int x0, int x1, int z0, int z1, int down, int tall, bool grainX, int grain, float shade, bool ends)
            {
                float ax = tx + x0 / 16f, bx = tx + x1 / 16f, az = z + z0 / 16f, bz = z + z1 / 16f;
                float hi = -ty - down / 16f, lo = hi - tall / 16f;
                int lx = x1 - x0, lz = z1 - z0;
                Color Shade(float k) => new(k * shade, k * shade, k * shade);
                Color t = Shade(1f), bo = Shade(0.57f), si = Shade(0.72f);
                UVRect flat = grainX ? SpriteUv(0, x0, grain, lx, Math.Min(8 - grain, lz)) : SpriteUv(0, z0, grain, lz, Math.Min(8 - grain, lx));
                Vector2 c0 = Vector2.Zero, c1 = grainX ? Vector2.UnitX : Vector2.UnitY, c2 = Vector2.One, c3 = grainX ? Vector2.UnitY : Vector2.UnitX;
                EmitLitQuad(bucket, new(ax, hi, az), new(bx, hi, az), new(bx, hi, bz), new(ax, hi, bz), c0, c1, c2, c3, tileLight * shade, t, cell, flat);
                EmitLitQuad(bucket, new(ax, lo, bz), new(bx, lo, bz), new(bx, lo, az), new(ax, lo, az), c3, c2, c1, c0, tileLight * (0.57f * shade), bo, cell, flat);
                Color lit = tileLight * (0.72f * shade);
                int tallRow = tall >= 6 ? 0 : Math.Min(grain, 8 - tall); // a rail shows the sprite from its top row
                if (grainX || ends)
                {
                    UVRect uv = SpriteUv(0, x0, tallRow, lx, tall);
                    EmitLitQuad(bucket, new(ax, lo, az), new(bx, lo, az), new(bx, hi, az), new(ax, hi, az), new(1f, 1f), new(0f, 1f), new(0f, 0f), new(1f, 0f), lit, si, cell, uv);
                    EmitLitQuad(bucket, new(ax, lo, bz), new(ax, hi, bz), new(bx, hi, bz), new(bx, lo, bz), new(0f, 1f), new(0f, 0f), new(1f, 0f), new(1f, 1f), lit, si, cell, uv);
                }
                if (!grainX || ends)
                {
                    UVRect uv = SpriteUv(0, z0, tallRow, lz, tall);
                    EmitLitQuad(bucket, new(ax, lo, az), new(ax, hi, az), new(ax, hi, bz), new(ax, lo, bz), new(0f, 1f), new(0f, 0f), new(1f, 0f), new(1f, 1f), lit, si, cell, uv);
                    EmitLitQuad(bucket, new(bx, lo, az), new(bx, lo, bz), new(bx, hi, bz), new(bx, hi, az), new(1f, 1f), new(0f, 1f), new(0f, 0f), new(1f, 0f), lit, si, cell, uv);
                }
            }

            if (style is PlatformStyle.Calm or PlatformStyle.CalmClear)
            {
                // One quiet surface with a thin edge around the whole floor; from below only a faint tint.
                bool alongX = pNX || pPX || !(pNZ || pPZ) && !(sNZ || sPZ);
                void Sheet(bool up, float a)
                {
                    float fy = -ty - (up ? 0f : 2f / 16f);
                    UVRect uv = SpriteUv(0, 0, 3, 16, 1);
                    Vector2 c1 = alongX ? Vector2.UnitX : Vector2.UnitY, c3 = alongX ? Vector2.UnitY : Vector2.UnitX;
                    if (up)
                    {
                        for (int half = 0; half < 2; half++) // two boards a block, barely apart in tone
                        {
                            float t = a * (half == 0 ? 1f : 0.93f), s0 = half * 0.5f, s1 = s0 + 0.5f;
                            float ax = tx + (alongX ? 0f : s0), bx = tx + (alongX ? 1f : s1), az = z + (alongX ? s0 : 0f), bz = z + (alongX ? s1 : 1f);
                            EmitLitQuad(clear, new(ax, fy, az), new(bx, fy, az), new(bx, fy, bz), new(ax, fy, bz), Vector2.Zero, c1, Vector2.One, c3, tileLight * t, Color.White * t, cell, uv);
                            foreach (ref var v in CollectionsMarshal.AsSpan(clear.Faces)[^6..])
                                v.Color.A = (byte)(255 * a);
                        }
                        return;
                    }
                    EmitLitQuad(clear, new(tx, fy, z + 1), new(tx + 1, fy, z + 1), new(tx + 1, fy, z), new(tx, fy, z), c3, Vector2.One, c1, Vector2.Zero, tileLight * a, Color.White * a, cell, uv);
                    foreach (ref var v in CollectionsMarshal.AsSpan(clear.Faces)[^6..])
                        v.Color.A = (byte)(255 * a);
                }
                Sheet(true, style == PlatformStyle.Calm ? 1f : 0.6f);
                Sheet(false, 0.2f);
                if (!pNX) Beam(0, 1, 0, 16, 0, 2, false, 2, 1f, true);
                if (!pPX) Beam(15, 16, 0, 16, 0, 2, false, 2, 1f, true);
                if (!pNZ) Beam(0, 16, 0, 1, 0, 2, true, 2, 1f, true);
                if (!pPZ) Beam(0, 16, 15, 16, 0, 2, true, 2, 1f, true);
                return;
            }

            if (style is PlatformStyle.Merged or PlatformStyle.MergedClear)
            {
                // One frame around the whole floor and one lengthwise line inside it per row, evenly spread:
                // each row laid beside the others moves the edge out and adds a line.
                bool runX = pNX || pPX || !(pNZ || pPZ) && !(sNZ || sPZ);
                int before = 0, after = 0;
                if (runX)
                {
                    while ((FlagsAt(tile, z - before - 1) & (byte)CellFlags.Platform) != 0) before++;
                    while ((FlagsAt(tile, z + after + 1) & (byte)CellFlags.Platform) != 0) after++;
                }
                int rows = before + after + 1, cellAt = before * 16;
                void Line(int from, int to)
                {
                    int a = Math.Max(from - cellAt, 0), e = Math.Min(to - cellAt, 16);
                    if (a >= e) return;
                    if (runX) Beam(0, 16, a, e, 0, 3, true, 2, 1f, true); else Beam(a, e, 0, 16, 0, 3, false, 2, 1f, true);
                }
                // The floor between the lines, a pixel lower and only there from above.
                float alpha = style == PlatformStyle.MergedClear ? 0.5f : 1f;
                var under = alpha < 1f ? clear : topOnly;
                for (int s = 0; s < 16; s += 4)
                {
                    float fy = -ty - 1f / 16f;
                    float ax = tx + (runX ? 0 : s) / 16f, bx = tx + (runX ? 16 : s + 4) / 16f, az = z + (runX ? s : 0) / 16f, bz = z + (runX ? s + 4 : 16) / 16f;
                    UVRect uv = SpriteUv(0, 0, 2, 16, 4);
                    float tone = alpha < 1f ? alpha : (s & 4) == 0 ? 0.8f : 0.7f;
                    Vector2 c1 = runX ? Vector2.UnitX : Vector2.UnitY, c3 = runX ? Vector2.UnitY : Vector2.UnitX;
                    EmitLitQuad(under, new(ax, fy, az), new(bx, fy, az), new(bx, fy, bz), new(ax, fy, bz), Vector2.Zero, c1, Vector2.One, c3,
                        tileLight * tone, Color.White * tone, cell, uv);
                    if (alpha < 1f)
                        foreach (ref var v in CollectionsMarshal.AsSpan(under.Faces)[^6..])
                            v.Color.A = (byte)(255 * alpha);
                }
                Line(0, 2);
                Line(rows * 16 - 2, rows * 16);
                for (int k = 1; k <= rows; k++)
                {
                    int at = (rows * 16 * k + (rows + 1) / 2) / (rows + 1);
                    Line(at - 1, at + 1);
                }
                bool endLo = runX ? !cNX : !cNZ, endHi = runX ? !cPX : !cPZ;
                if (endLo) { if (runX) Beam(0, 2, 0, 16, 0, 3, false, 2, 1f, true); else Beam(0, 16, 0, 2, 0, 3, true, 2, 1f, true); }
                if (endHi) { if (runX) Beam(14, 16, 0, 16, 0, 3, false, 2, 1f, true); else Beam(0, 16, 14, 16, 0, 3, true, 2, 1f, true); }
                return;
            }

            if (style is PlatformStyle.Airy or PlatformStyle.OneWay)
            {
                bool runX = cNX || cPX || !(cNZ || cPZ);
                bool oneWay = style == PlatformStyle.OneWay;
                bool openLo = runX ? !cNZ : !cNX, openHi = runX ? !cPZ : !cPX;
                int lo = openLo ? 1 : 0, hi = openHi ? 15 : 16;
                int wide = oneWay ? 5 : 3;
                for (int i = 0; i < 2; i++)
                {
                    int a = i * 8 + (8 - wide) / 2, e = a + wide;
                    if (oneWay)
                    {
                        float ax = tx + (runX ? a : lo) / 16f, bx = tx + (runX ? e : hi) / 16f, az = z + (runX ? lo : a) / 16f, bz = z + (runX ? hi : e) / 16f;
                        UVRect uv = SpriteUv(0, lo, 1, hi - lo, wide);
                        Vector2 c1 = runX ? Vector2.UnitY : Vector2.UnitX, c3 = runX ? Vector2.UnitX : Vector2.UnitY;
                        EmitLitQuad(topOnly, new(ax, -ty, az), new(bx, -ty, az), new(bx, -ty, bz), new(ax, -ty, bz), Vector2.Zero, c1, Vector2.One, c3, tileLight, Color.White, cell, uv);
                    }
                    else if (runX) Beam(a, e, lo, hi, 0, 2, false, 2, 1f, true);
                    else Beam(lo, hi, a, e, 0, 2, true, 2, 1f, true);
                }
                if (oneWay) { if (runX) Beam(7, 8, lo, hi, 1, 1, false, 2, 1f, true); else Beam(lo, hi, 7, 8, 1, 1, true, 2, 1f, true); }
                if (openLo) { if (runX) Beam(0, 16, 0, 1, 0, 3, true, 2, 1f, true); else Beam(0, 1, 0, 16, 0, 3, false, 2, 1f, true); }
                if (openHi) { if (runX) Beam(0, 16, 15, 16, 0, 3, true, 2, 1f, true); else Beam(15, 16, 0, 16, 0, 3, false, 2, 1f, true); }
                bool endLo = runX ? !cNX : !cNZ, endHi = runX ? !cPX : !cPZ;
                if (endLo) { if (runX) Beam(0, 1, 0, 16, 0, 3, false, 2, 1f, true); else Beam(0, 16, 0, 1, 0, 3, true, 2, 1f, true); }
                if (endHi) { if (runX) Beam(15, 16, 0, 16, 0, 3, false, 2, 1f, true); else Beam(0, 16, 15, 16, 0, 3, true, 2, 1f, true); }
                return;
            }

            if (style is PlatformStyle.Planks or PlatformStyle.Framed)
            {
                // The row runs along Z only when nothing continues it along X.
                bool runX = cNX || cPX || !(cNZ || cPZ);
                bool framed = style == PlatformStyle.Framed;
                // Across the run: the frame closes only the open sides, so a wide floor has no seams.
                bool openLo = runX ? !cNZ : !cNX, openHi = runX ? !cPZ : !cPX;
                int lo = framed && openLo ? 2 : 0, hi = framed && openHi ? 14 : 16;
                for (int i = 0; i < 2; i++)
                {
                    int a = i * 8 + 1, e = a + 6;
                    float shade = ((runX ? tx : z) * 2 + i & 1) == 0 ? 1f : 0.88f;
                    if (runX) Beam(a, e, lo, hi, 0, 3, false, 0, shade, true);
                    else Beam(lo, hi, a, e, 0, 3, true, 0, shade, true);
                }
                if (framed)
                {
                    if (openLo) { if (runX) Beam(0, 16, 0, 2, 0, 6, true, 2, 1f, true); else Beam(0, 2, 0, 16, 0, 6, false, 2, 1f, true); }
                    if (openHi) { if (runX) Beam(0, 16, 14, 16, 0, 6, true, 2, 1f, true); else Beam(14, 16, 0, 16, 0, 6, false, 2, 1f, true); }
                }
                else if (runX) { Beam(0, 16, 2, 4, 3, 3, true, 3, 0.85f, true); Beam(0, 16, 12, 14, 3, 3, true, 3, 0.85f, true); }
                else { Beam(2, 4, 0, 16, 3, 3, false, 3, 0.85f, true); Beam(12, 14, 0, 16, 3, 3, false, 3, 0.85f, true); }
                return;
            }

            float yt = -ty;
            if (style == PlatformStyle.Deck)
            {
                float yb = yt - 0.50f;
                // Trim top/bottom 2px at completely open outer ends to match the sprite's bevel.
                bool trimNX = !cNX && !pNZ && !pPZ;
                bool trimPX = !cPX && !pNZ && !pPZ;
                bool trimNZ = !cNZ && !pNX && !pPX;
                bool trimPZ = !cPZ && !pNX && !pPX;
                float tx0 = tx + (trimNX ? 0.125f : 0f), tx1 = tx + 1f - (trimPX ? 0.125f : 0f);
                float tz0 = z + (trimNZ ? 0.125f : 0f), tz1 = z + 1f - (trimPZ ? 0.125f : 0f);
                int pwX = Math.Max(1, (int)MathF.Round((tx1 - tx0) * 16f));
                int u0 = trimNX ? 2 : 0;
                // Top & bottom: exact 1:1 pixel scale (tile in bands of <= 8 rows so nothing stretches).
                float zMid = z + 0.5f;
                int pz0 = Math.Max(1, (int)MathF.Round((zMid - tz0) * 16f));
                int pz1 = Math.Max(1, (int)MathF.Round((tz1 - zMid) * 16f));
                UVRect uvTop0 = SpriteUv(0, Math.Min(u0, 16 - pwX), 8 - pz0, pwX, pz0);
                UVRect uvTop1 = SpriteUv(0, Math.Min(u0, 16 - pwX), 8 - pz1, pwX, pz1);
                EmitLitQuad(bucket, new(tx0, yt, tz0), new(tx1, yt, tz0), new(tx1, yt, zMid), new(tx0, yt, zMid),
                    new(0f, 0f), new(1f, 0f), new(1f, 1f), new(0f, 1f), top, Color.White, cell, uvTop0);
                EmitLitQuad(bucket, new(tx0, yt, zMid), new(tx1, yt, zMid), new(tx1, yt, tz1), new(tx0, yt, tz1),
                    new(0f, 1f), new(1f, 1f), new(1f, 0f), new(0f, 0f), top, Color.White, cell, uvTop1);
                EmitLitQuad(bucket, new(tx0, yb, zMid), new(tx1, yb, zMid), new(tx1, yb, tz0), new(tx0, yb, tz0),
                    new(0f, 0f), new(1f, 0f), new(1f, 1f), new(0f, 1f), bottom, botScale, cell, uvTop0);
                EmitLitQuad(bucket, new(tx0, yb, tz1), new(tx1, yb, tz1), new(tx1, yb, zMid), new(tx0, yb, zMid),
                    new(0f, 1f), new(1f, 1f), new(1f, 0f), new(0f, 0f), bottom, botScale, cell, uvTop1);
                // Side faces: real neighbor-aware 2D frames including rounded ends and wall brackets.
                if (!cNZ) EmitSideFace(tx, tx + 1f, z, z + 1f, yt, 8, 0, pPX, sPX, pNX, sNX, allowBracket: true);
                if (!cPZ) EmitSideFace(tx, tx + 1f, z, z + 1f, yt, 8, 1, pNX, sNX, pPX, sPX, allowBracket: true);
                if (!cNX) EmitSideFace(tx, tx + 1f, z, z + 1f, yt, 8, 2, pNZ, sNZ, pPZ, sPZ, allowBracket: true);
                if (!cPX) EmitSideFace(tx, tx + 1f, z, z + 1f, yt, 8, 3, pPZ, sPZ, pNZ, sNZ, allowBracket: true);
                return;
            }
            if (style == PlatformStyle.Twin)
            {
                // Two continuous 5px-wide, 4px-tall rails along X with a 6px (37.5%) open center slot.
                // Adjacent Z neighbors fuse seamlessly into 10px planks with zero seam gaps.
                float yb = yt - 0.25f;
                int colNZ = PickCol(pPX, sPX, pNX, sNX);
                int colPZ = PickCol(pNX, sNX, pPX, sPX);
                // North rail: z .. z + 5/16 (use solid center grain on the narrow 5px end caps).
                EmitBox(tx, tx + 1f, z, z + 5f / 16f, yb, yt,
                    !cNX, !cPX, !cNZ, true, 1, 4, colNZ, 0, false, false, false, false);
                // South rail: z + 11/16 .. z + 1
                EmitBox(tx, tx + 1f, z + 11f / 16f, z + 1f, yb, yt,
                    !cNX, !cPX, true, !cPZ, 2, 4, colPZ, 0, false, false, false, false);
                return;
            }
            if (style == PlatformStyle.Grate)
            {
                // Continuous open-window deck: 2px rim on all sides (fuses to 4px shared joists between neighbors)
                // leaving a crisp 12x12px (56.25%) open window straight through every tile.
                const float r = 2f / 16f;
                float yb = yt - 0.375f;
                float x0 = tx, x1 = tx + 1f, z0 = z, z1 = z + 1f;
                int colNZ = PickCol(pPX, sPX, pNX, sNX);
                int colPZ = PickCol(pNX, sNX, pPX, sPX);
                int colNX = PickCol(pNZ, sNZ, pPZ, sPZ);
                int colPX = PickCol(pPZ, sPZ, pNZ, sNZ);
                // Outer 8px height on the exposed outer perimeter for real end-cap framing? Keep uniform crisp 6px body
                // with real end-cap pixels (rows 0..5).
                // North bar (full X): z0 .. z0+r (narrow 2px end uses solid grain col 0)
                EmitBox(x0, x1, z0, z0 + r, yb, yt, !cNX, !cPX, !cNZ, true, 1, 6, colNZ, 0, false, false, false, false);
                // South bar (full X): z1-r .. z1
                EmitBox(x0, x1, z1 - r, z1, yb, yt, !cNX, !cPX, true, !cPZ, 1, 6, colPZ, 0, false, false, false, false);
                // West inner bar: x0 .. x0+r, z0+r .. z1-r
                EmitBox(x0, x0 + r, z0 + r, z1 - r, yb, yt, !cNX, true, false, false, 2, 6, 0, colNX, false, false, false, false);
                // East inner bar: x1-r .. x1, z0+r .. z1-r
                EmitBox(x1 - r, x1, z0 + r, z1 - r, yb, yt, true, !cPX, false, false, 2, 6, 0, colPX, false, false, false, false);
            }
        }

        private static void EmitPlatformSlat(
            ChunkMesh.BucketData bucket, int tx, int ty, int z,
            float zStart, float zEnd, UVRect rect, Color tileLight, uint cell)
        {
            float x0 = tx;
            float x1 = tx + 1f;
            float yTop = -ty;
            float yBot = yTop - 0.22f;

            Vector3 a = new Vector3(x0, yBot, zStart);
            Vector3 b = new Vector3(x1, yBot, zStart);
            Vector3 c = new Vector3(x1, yBot, zEnd);
            Vector3 d = new Vector3(x0, yBot, zEnd);
            Vector3 e = new Vector3(x0, yTop, zStart);
            Vector3 f = new Vector3(x1, yTop, zStart);
            Vector3 g = new Vector3(x1, yTop, zEnd);
            Vector3 h = new Vector3(x0, yTop, zEnd);

            Color top = tileLight;
            Color bottom = tileLight * 0.57f;
            Color side = tileLight * 0.72f;
            Color bottomScale = new(0.57f, 0.57f, 0.57f);
            Color sideScale = new(0.72f, 0.72f, 0.72f);

            // Same outward winding as EmitVoxelFaces / the old slab.
            EmitLitQuad(bucket, e, f, g, h,
                Vector2.Zero, Vector2.UnitX, Vector2.One, Vector2.UnitY, top, Color.White, cell, rect);
            EmitLitQuad(bucket, d, c, b, a,
                Vector2.Zero, Vector2.UnitX, Vector2.One, Vector2.UnitY, bottom, bottomScale, cell, rect);
            // Front (-Z): A,B,F,E
            EmitLitQuad(bucket, a, b, f, e,
                Vector2.One, Vector2.UnitY, Vector2.Zero, Vector2.UnitX,
                side, sideScale, cell, rect);
            // Back (+Z): D,H,G,C
            EmitLitQuad(bucket, d, h, g, c,
                new Vector2(0f, 1f), new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f),
                side, sideScale, cell, rect);
            // West (-X): A,E,H,D
            EmitLitQuad(bucket, a, e, h, d, Vector2.UnitY, Vector2.Zero, Vector2.UnitX, Vector2.One, side, sideScale, cell, rect);
            // East (+X): B,C,G,F
            EmitLitQuad(bucket, b, c, g, f, Vector2.One, Vector2.UnitY, Vector2.Zero, Vector2.UnitX, side, sideScale, cell, rect);
        }

        internal static Rectangle ItemFrame(int type, Texture2D tex)
        {
            if (Main.itemAnimations != null && (uint)type < Main.itemAnimations.Length
                && Main.itemAnimations[type] is { } animation)
            {
                Rectangle frame = animation.GetFrame(tex);
                if (Fits(tex, frame))
                    return frame;
                return StripFrame(tex, animation.FrameCount, 0);
            }
            return tex.Bounds;
        }

        private static Rectangle StripFrame(Texture2D tex, int count, int index)
        {
            count = Math.Clamp(count, 1, tex.Height);
            int height = tex.Height / count;
            return new Rectangle(0, Math.Clamp(index, 0, count - 1) * height, tex.Width, height);
        }

        private readonly VertexPositionColorTexture[] _sprite = new VertexPositionColorTexture[6];

        private void DrawSprite(GraphicsDevice gd, Texture2D tex, Rectangle frame, Vector3 right,
            float x, float bottom, float scale, Color shade, bool flip = false, float? zPos = null)
        {
            UVRect uv = FrameUv(tex, frame);
            float left = flip ? uv.U1 : uv.U0;
            float rightU = flip ? uv.U0 : uv.U1;
            Vector3 origin = new Vector3(x, bottom, zPos ?? World3D.HomeZAt(new Vector2(x, -bottom) * 16f));
            Vector3 half = right * (frame.Width * scale * 0.5f);
            Vector3 up = Vector3.Up * (frame.Height * scale);
            _sprite[0] = _sprite[3] = new(origin - half, shade, new Vector2(left, uv.V1));
            _sprite[1] = new(origin + half, shade, new Vector2(rightU, uv.V1));
            _sprite[2] = _sprite[4] = new(origin + half + up, shade, new Vector2(rightU, uv.V0));
            _sprite[5] = new(origin - half + up, shade, new Vector2(left, uv.V0));
            _propEffect.Texture = tex;
            foreach (EffectPass pass in _propEffect.CurrentTechnique.Passes)
            {
                pass.Apply();
                gd.DrawUserPrimitives(PrimitiveType.TriangleList, _sprite, 0, 2);
            }
        }

        internal static Vector3 BillboardRight(Vector3 forward)
        {
            Vector3 right = Vector3.Cross(forward, Vector3.UnitY);
            return right.LengthSquared() < 1e-12f ? Vector3.UnitX : Vector3.Normalize(right);
        }

        private void DrawNpcs(GraphicsDevice gd, Player3D player, Vector3 forward)
        {
            if (_propEffect == null)
                return;

            // Keep translucent jelly pixels. Discard only zero alpha before depth writes.
            int cutoff = _propEffect.ReferenceAlpha;
            Texture2D texture = _propEffect.Texture;
            float fogStart = _propEffect.FogStart, fogEnd = _propEffect.FogEnd;
            BlendState blend = gd.BlendState;
            DepthStencilState depth = gd.DepthStencilState;
            try
            {
                _propEffect.ReferenceAlpha = 0;
                gd.BlendState = BlendState.AlphaBlend;
                Vector3 right = BillboardRight(forward);
                DrawNpcSprites(gd, player, right);
                if (!Mount3D.Ghosted) // drawn with the drill, at the end
                {
                    gd.DepthStencilState = DepthStencilState.Default;
                    DrawPlayerSprite(gd, player, 1f);
                }
            }
            finally
            {
                _propEffect.ReferenceAlpha = cutoff;
                _propEffect.Texture = texture;
                _propEffect.FogStart = fogStart;
                _propEffect.FogEnd = fogEnd;
                gd.BlendState = blend;
                gd.DepthStencilState = depth;
            }
        }

        // Blend and depth states are the caller's.
        private void DrawPlayerSprite(GraphicsDevice gd, Player3D player, float opacity)
        {
            if (TerrariumSystem.CurrentCameraMode == CameraMode.FirstPerson || PlayerBillboard3D.Frame is not { } frame)
                return;
            Vector3 feet = player.Position;
            Matrix world = _propEffect.World;
            int cutoff = _propEffect.ReferenceAlpha;
            try
            {
                _propEffect.ReferenceAlpha = 0;
                _propEffect.Alpha = opacity;
                _propEffect.World = Minecart3D.IsRiding
                    ? PlayerBillboard3D.CartWorld(feet, player.Position, Minecart3D.SlopePitch)
                    : Mount3D.BillboardWorld(player);
                DrawSprite(gd, frame, frame.Bounds, PlayerBillboard3D.Right, feet.X, feet.Y - PlayerBillboard3D.BottomOffset,
                    PlayerBillboard3D.Scale, SpriteLight((int)feet.X, (int)-(feet.Y + 0.5f), feet.Z, PropFloor), false, feet.Z);
            }
            finally
            {
                _propEffect.World = world;
                _propEffect.Alpha = 1f;
                _propEffect.ReferenceAlpha = cutoff;
            }
        }

        private readonly List<VertexPositionColorTexture> _bossMesh = new(256);
        private readonly VertexPositionColorTexture[] _bossVertices = new VertexPositionColorTexture[256];

        private void DrawBossMesh(GraphicsDevice gd)
        {
            if (_bossMesh.Count == 0)
                return;
            _bossMesh.CopyTo(_bossVertices);
            _propEffect.Texture = _whiteTexture;
            foreach (EffectPass pass in _propEffect.CurrentTechnique.Passes)
            {
                pass.Apply();
                gd.DrawUserPrimitives(PrimitiveType.TriangleList, _bossVertices, 0, _bossMesh.Count / 3);
            }
        }

        private void DrawBossEffects(GraphicsDevice gd, NPC npc, Vector3 pos, Vector3 right, float spriteHeight)
        {
            _bossMesh.Clear();
            int gx = (int)MathF.Floor(pos.X), gz = (int)MathF.Floor(pos.Z);
            int start = (int)MathF.Floor(-pos.Y);
            for (int gy = Math.Max(0, start); gy <= start + 32; gy++)
            {
                if (!World3D.InBounds(gx, gy, gz) || !World3D.IsSolid(gx, gy, gz))
                    continue;
                float groundY = -gy;
                float heightAbove = Math.Max(0f, pos.Y - groundY);
                float alpha = Math.Clamp(0.55f - heightAbove * 0.015f, 0.14f, 0.55f);
                float radius = Math.Max(0.45f, npc.width / 32f) / (1f + heightAbove * 0.025f);
                Vector3 center = new(pos.X, groundY + 0.04f, pos.Z);
                // Interpolate to a transparent edge without writing a disk into the depth buffer.
                for (int j = 0; j < 8; j++)
                {
                    float a = j * MathHelper.PiOver4, b = a + MathHelper.PiOver4;
                    _bossMesh.Add(new(center, Color.Black * alpha, Vector2.Zero));
                    _bossMesh.Add(new(center + new Vector3(MathF.Cos(a), 0, MathF.Sin(a)) * radius, Color.Transparent, Vector2.Zero));
                    _bossMesh.Add(new(center + new Vector3(MathF.Cos(b), 0, MathF.Sin(b)) * radius, Color.Transparent, Vector2.Zero));
                }
                break;
            }

            if (npc.type == NPCID.EyeofCthulhu && npc.velocity.LengthSquared() > 16f)
            {
                Vector3 center = pos + Vector3.Up * (spriteHeight * 0.5f);
                float radius = npc.width / 32f * (1.1f + 0.04f * MathF.Sin(Main.GameUpdateCount * 0.3f));
                Color ember = new Color(255, 61, 18) * 0.36f;
                for (int j = 0; j < 24; j++)
                {
                    float a = j * MathHelper.TwoPi / 24, b = (j + 1) * MathHelper.TwoPi / 24;
                    Vector3 u = (right * MathF.Cos(a) + Vector3.Up * MathF.Sin(a)) * radius;
                    Vector3 v = (right * MathF.Cos(b) + Vector3.Up * MathF.Sin(b)) * radius;
                    VertexPositionColorTexture p = new(center + u, ember, Vector2.Zero);
                    VertexPositionColorTexture q = new(center + v, ember, Vector2.Zero);
                    VertexPositionColorTexture r = new(center + v * 1.18f, Color.Transparent, Vector2.Zero);
                    VertexPositionColorTexture s = new(center + u * 1.18f, Color.Transparent, Vector2.Zero);
                    _bossMesh.Add(p); _bossMesh.Add(q); _bossMesh.Add(r);
                    _bossMesh.Add(p); _bossMesh.Add(r); _bossMesh.Add(s);
                }
            }
            DepthStencilState depth = gd.DepthStencilState;
            gd.DepthStencilState = DepthStencilState.DepthRead;
            DrawBossMesh(gd);
            gd.DepthStencilState = depth;
        }

        private void DrawNpcSprites(GraphicsDevice gd, Player3D player, Vector3 right)
        {
            float px = player.Position.X;
            float py = player.Position.Y;

            for (int order = 0; order <= Main.maxNPCs; order++)
            {
                int i = Enemy3D.DrawSlot(order);
                if (i < 0)
                    continue;
                NPC npc = Main.npc[i];
                if (!npc.active)
                    continue;

                Vector3 pos = Enemy3D.GetWorldBottom(npc);
                float nx = pos.X;
                float ny = pos.Y;
                float nz = pos.Z;

                float dx = nx - px;
                float dy = ny - py;
                bool boss = npc.boss || Enemy3D.IsBossWorm(npc) || Enemy3D.IsWallPart(npc); // vanilla marks only its last segment
                float maxRange = boss ? 140f : ViewRadiusX;
                if (dx * dx + dy * dy > maxRange * maxRange)
                    continue;

                if (npc.type <= NPCID.None || npc.type >= TextureAssets.Npc.Length)
                    continue;
                var npcAsset = TextureAssets.Npc[npc.type];
                if (npcAsset == null)
                    continue;
                if (!npcAsset.IsLoaded)
                    try { Main.instance?.LoadNPC(npc.type); } catch { }
                if (!npcAsset.IsLoaded || npcAsset.Value is not { IsDisposed: false } tex)
                    continue;

                // FindFrame still runs under Enemy3D. Keep its pose whenever available.
                Rectangle frame = npc.frame;
                if (!Fits(tex, frame))
                {
                    int count = npc.type < Main.npcFrameCount.Length ? Main.npcFrameCount[npc.type] : 1;
                    int index = npc.aiStyle == NPCAIStyleID.Slime && count == 2
                        ? (int)(Main.GameUpdateCount / 8 % 2) : 0;
                    frame = StripFrame(tex, count, index);
                }
                // Half a tile above the feet: at the feet it is the floor block's light.
                Color shade = SpriteLight((int)nx, (int)-(ny + 0.5f), nz, Enemy3D.IsBossPart(npc) ? MathF.Max(PropFloor, 0.6f) : PropFloor);
                bool flip = Enemy3D.GetSpriteFlip(npc, right);
                float scale = npc.scale / 16f;
                float fogStart = _propEffect.FogStart, fogEnd = _propEffect.FogEnd;
                if (boss)
                {
                    // Keep distant charges legible beyond the terrain fog cutoff.
                    _propEffect.FogStart = 112f;
                    _propEffect.FogEnd = 190f;
                    if (!Enemy3D.HidesShadow(npc))
                        DrawBossEffects(gd, npc, pos, right, frame.Height * scale);
                }
                // Keep the lit base and Terraria's color overlay separate for highlights.
                if (Enemy3D.IsSkeletron(npc))
                {
                    if (!npc.boss) DrawBossEffects(gd, npc, pos, right, frame.Height * scale); // hands cast a shadow too
                    Enemy3D.DrawSkeletron(gd, _propEffect, npc, tex, frame, right, npc.GetAlpha(shade));
                }
                else if (Enemy3D.IsWallPart(npc))
                    Enemy3D.DrawWallPart(gd, _propEffect, npc, tex, frame, right, npc.GetAlpha(shade));
                else if (Enemy3D.IsTwin(npc))
                    Enemy3D.DrawTwin(gd, _propEffect, npc, tex, frame, right, npc.GetAlpha(shade));
                else if (npc.type == NPCID.SkeletronPrime || Enemy3D.IsPrimeArm(npc))
                {
                    if (!npc.boss) DrawBossEffects(gd, npc, pos, right, frame.Height * scale);
                    Enemy3D.DrawPrime(gd, _propEffect, npc, tex, frame, right, npc.GetAlpha(shade));
                }
                else if (Enemy3D.IsBrain(npc))
                    Enemy3D.DrawBrain(gd, _propEffect, npc, tex, frame, right, npc.GetAlpha(shade));
                else if (Enemy3D.IsEaterOfWorlds(npc) || npc.type is NPCID.VileSpit or NPCID.VileSpitEaterOfWorlds)
                    Enemy3D.DrawEater(gd, _propEffect, npc, tex, frame, right, npc.GetAlpha(shade));
                else if (Enemy3D.IsFishron(npc))
                    Enemy3D.DrawFishron(gd, _propEffect, npc, tex, frame, shade);
                else if (Enemy3D.IsPlanteraPart(npc))
                    Enemy3D.DrawPlantera(gd, _propEffect, npc, tex, frame, npc.GetAlpha(shade));
                else if (Enemy3D.IsGolemPart(npc))
                {
                    if (!npc.boss) DrawBossEffects(gd, npc, pos, right, frame.Height * scale);
                    Enemy3D.DrawGolem(gd, _propEffect, npc, tex, frame, right, npc.GetAlpha(shade));
                }
                else if (Enemy3D.IsDragon(npc))
                    Enemy3D.DrawDragon(gd, _propEffect, npc, tex, frame, right, npc.GetAlpha(shade));
                else if (Enemy3D.IsCultistPart(npc))
                    Enemy3D.DrawCultist(gd, _propEffect, npc, tex, frame, right, shade);
                else if (Enemy3D.IsMoonPart(npc))
                    Enemy3D.DrawMoonLord(gd, _propEffect, npc, tex, frame, right, shade);
                else if (npc.type == NPCID.HallowBoss)
                    Enemy3D.DrawEmpress(gd, _propEffect, npc, tex, frame, right, shade);
                else if (npc.type == NPCID.QueenSlimeBoss)
                    Enemy3D.DrawQueenSlime(gd, _propEffect, npc, tex, right, shade);
                else if (Enemy3D.IsDestroyer(npc))
                    Enemy3D.DrawDestroyer(gd, _propEffect, npc, tex, frame, right, npc.GetAlpha(shade));
                else if (Enemy3D.IsRegularWorm(npc))
                    Enemy3D.DrawRegularWorm(gd, _propEffect, npc, tex, frame, right, npc.GetAlpha(shade));
                else if (npc.type == NPCID.Deerclops)
                    Enemy3D.DrawDeerclops(gd, _propEffect, npc, tex, right, shade);
                else if (Enemy3D.IsHive(npc))
                    Enemy3D.DrawHive(gd, _propEffect, npc, tex, frame, right, npc.GetAlpha(shade));
                else if (npc.type is NPCID.EyeofCthulhu or NPCID.ServantofCthulhu)
                    Enemy3D.DrawEye(gd, _propEffect, npc, tex, frame, right, npc.GetAlpha(shade));
                else if (npc.type == NPCID.KingSlime)
                    Enemy3D.DrawKingSlime(gd, _propEffect, npc, tex, frame, right, shade);
                else
                    DrawSprite(gd, tex, frame, right, nx, ny, scale, npc.GetAlpha(shade), flip, nz);
                if (npc.color != default && npc.type != NPCID.KingSlime)
                    DrawSprite(gd, tex, frame, right, nx, ny, scale, npc.GetColor(shade), flip, nz);
                if (boss)
                {
                    _propEffect.FogStart = fogStart;
                    _propEffect.FogEnd = fogEnd;
                }
            }
        }

        private void DrawItems(GraphicsDevice gd, Player3D player, Vector3 forward)
        {
            if (_propEffect == null)
                return;

            float px = player.Position.X;
            float py = player.Position.Y;
            Vector3 right = BillboardRight(forward);

            for (int i = 0; i < Main.maxItems; i++)
            {
                Item item = Main.item[i];
                if (item == null || !item.active || item.type <= ItemID.None || item.stack <= 0)
                    continue;

                float ix = item.Center.X / 16f;
                float iy = -item.Bottom.Y / 16f + 0.35f + MathF.Sin(Main.GlobalTimeWrappedHourly * 4f + i) * 0.08f;

                float dx = ix - px;
                float dy = iy - py;
                if (dx * dx + dy * dy > (float)ViewRadiusX * ViewRadiusX)
                    continue;

                if (item.type >= TextureAssets.Item.Length)
                    continue;
                var asset = TextureAssets.Item[item.type];
                if (asset == null)
                    continue;
                if (!asset.IsLoaded)
                    try { Main.instance?.LoadItem(item.type); } catch { }
                if (!asset.IsLoaded || asset.Value == null)
                    continue;
                Texture2D tex = asset.Value;

                Rectangle frame = ItemFrame(item.type, tex);
                float scale = 0.85f / Math.Max(frame.Width, frame.Height);
                float iz = Item3D.GetZ(item);
                iy += Item3D.Settled(item);
                Color shade = SpriteLight((int)ix, (int)-iy, iz, PropFloor);
                DrawSprite(gd, tex, frame, right, ix, iy, scale, shade, zPos: iz);
            }
        }

        private void DrawProjectiles(GraphicsDevice gd, Player3D player, Vector3 forward)
        {
            if (_propEffect == null)
                return;

            float px = player.Position.X;
            float py = player.Position.Y;
            Vector3 right = BillboardRight(forward);

            for (int i = 0; i < Main.maxProjectiles; i++)
            {
                Projectile proj = Main.projectile[i];
                if (proj == null || !proj.active || proj.type < ProjectileID.None || proj.type >= TextureAssets.Projectile.Length)
                    continue;
                if (proj.aiStyle == ProjAIStyleID.Hook)
                    continue; // Grapple3D draws hooks, at their own depth

                float ix = proj.Center.X / 16f;
                float iy = -proj.Center.Y / 16f;

                float dx = ix - px;
                float dy = iy - py;
                if (dx * dx + dy * dy > (float)ViewRadiusX * ViewRadiusX)
                    continue;

                float pz = Projectile3D.GetZ(proj);
                if (Enemy3D.DrawDeerclopsShot(gd, _propEffect, proj, right, SpriteLight((int)ix, (int)-iy, pz, PropFloor))
                    || Enemy3D.DrawBossShot(gd, _propEffect, proj, right, SpriteLight((int)ix, (int)-iy, pz, MathF.Max(PropFloor, 0.6f))))
                    continue;

                if (proj.alpha >= 255 && proj.GetAlpha(Color.White).PackedValue == 0)
                    continue; // hitboxes without a picture, like explosion bursts

                var asset = TextureAssets.Projectile[proj.type];
                if (asset == null)
                    continue;
                if (!asset.IsLoaded)
                    try { Main.instance?.LoadProjectile(proj.type); } catch { }
                if (!asset.IsLoaded || asset.Value == null || asset.Value.IsDisposed)
                    continue;
                Texture2D tex = asset.Value;

                int count = proj.type < Main.projFrames.Length ? Main.projFrames[proj.type] : 1;
                Rectangle frame = StripFrame(tex, count, proj.frame);
                float scale = 1.2f / Math.Max(frame.Width, frame.Height);
                Color shade = SpriteLight((int)ix, (int)-iy, pz, PropFloor);
                Projectile3D.GetSpritePose(proj, right, out float angle, out bool flip);
                (float sin, float cos) = MathF.SinCos(angle);
                Vector3 across = (right * cos - Vector3.Up * sin) * (frame.Width * scale * 0.5f);
                Vector3 up = (right * sin + Vector3.Up * cos) * (frame.Height * scale * 0.5f);
                Vector3 center = new(ix, iy, pz);
                UVRect uv = FrameUv(tex, frame);
                float left = flip ? uv.U1 : uv.U0, rightU = flip ? uv.U0 : uv.U1;
                _sprite[0] = _sprite[3] = new(center - across - up, shade, new Vector2(left, uv.V1));
                _sprite[1] = new(center + across - up, shade, new Vector2(rightU, uv.V1));
                _sprite[2] = _sprite[4] = new(center + across + up, shade, new Vector2(rightU, uv.V0));
                _sprite[5] = new(center - across + up, shade, new Vector2(left, uv.V0));
                _propEffect.Texture = tex;
                foreach (EffectPass pass in _propEffect.CurrentTechnique.Passes)
                {
                    pass.Apply();
                    gd.DrawUserPrimitives(PrimitiveType.TriangleList, _sprite, 0, 2);
                }
            }
        }

        private void DrawGlassWalls(GraphicsDevice gd, Player3D player)
        {
            int px = (int)MathF.Floor(player.Position.X);
            int py = (int)MathF.Floor(-player.Position.Y);

            float x0 = px - ViewRadiusX;
            float x1 = px + ViewRadiusX + 1f;
            float yBot = -(py + ViewRadiusY + 1);
            float yTop = -py + ViewRadiusY;

            DrawGlassQuad(gd, x0, x1, yBot, yTop, 0f);
            DrawGlassQuad(gd, x0, x1, yBot, yTop, World3D.Depth);
        }

        private void DrawGlassQuad(GraphicsDevice gd, float x0, float x1, float yBot, float yTop, float z)
        {
            Color glassTint = _underground ? new Color(38, 48, 64) : Color.White;
            // UV repeats once per 8 world units, so the glass texture's
            // 1-tile grid lines up with voxel faces and its border lands
            // on every 8th tile.
            VertexPositionColorTexture[] verts =
            {
                new VertexPositionColorTexture(new Vector3(x0, yBot, z), glassTint, new Vector2(x0 / GlassTileRepeat, yBot / GlassTileRepeat)),
                new VertexPositionColorTexture(new Vector3(x1, yBot, z), glassTint, new Vector2(x1 / GlassTileRepeat, yBot / GlassTileRepeat)),
                new VertexPositionColorTexture(new Vector3(x1, yTop, z), glassTint, new Vector2(x1 / GlassTileRepeat, yTop / GlassTileRepeat)),
                new VertexPositionColorTexture(new Vector3(x0, yBot, z), glassTint, new Vector2(x0 / GlassTileRepeat, yBot / GlassTileRepeat)),
                new VertexPositionColorTexture(new Vector3(x1, yTop, z), glassTint, new Vector2(x1 / GlassTileRepeat, yTop / GlassTileRepeat)),
                new VertexPositionColorTexture(new Vector3(x0, yTop, z), glassTint, new Vector2(x0 / GlassTileRepeat, yTop / GlassTileRepeat)),
            };

            foreach (EffectPass pass in _effect.CurrentTechnique.Passes)
            {
                pass.Apply();
                gd.DrawUserPrimitives(PrimitiveType.TriangleList, verts, 0, 2);
            }
        }

        private readonly Texture2D[] _cracks = new Texture2D[4];
        private readonly VertexPositionColorTexture[] _crackFaces = new VertexPositionColorTexture[36];

        private void DrawMiningCracks(GraphicsDevice gd)
        {
            if (!SandboxHooks.HasMiningTarget || SandboxHooks.MiningProgress <= 0.02f) return;
            if (_cracks[0] == null)
            {
                var pixels = new Color[256];
                for (int stage = 0; stage < 4; stage++)
                {
                    void Line(int x, int y, int endX, int endY)
                    {
                        int n = Math.Max(Math.Abs(endX - x), Math.Abs(endY - y));
                        for (int i = 0; i <= n; i++)
                        {
                            int px = x + (endX - x) * i / n, py = y + (endY - y) * i / n;
                            int index = px + py * 16;
                            pixels[index] = new Color(22, 12, 18, 156 + 33 * stage);
                            if (stage == 3 && px > 0 && i % 3 != 0) pixels[index - 1] = pixels[index];
                        }
                    }
                    Line(5, 5, 8, 8); Line(8, 8, 7, 11); Line(8, 8, 11, 7);
                    if (stage >= 1) { Line(5, 5, 6, 2); Line(7, 11, 3, 13); Line(11, 7, 13, 4); }
                    if (stage >= 2)
                    {
                        Line(6, 2, 3, 0); Line(3, 13, 2, 15); Line(13, 4, 15, 3);
                        Line(8, 8, 12, 11); Line(12, 11, 11, 15); Line(5, 5, 0, 7);
                    }
                    if (stage == 3)
                    {
                        Line(12, 11, 15, 10); Line(11, 7, 9, 0); Line(7, 11, 2, 9);
                        Line(2, 9, 0, 12); Line(5, 5, 1, 2); Line(12, 11, 15, 14);
                    }
                    _cracks[stage] = new Texture2D(gd, 16, 16);
                    _cracks[stage].SetData(pixels);
                }
            }
            Vector3 center = new(SandboxHooks.MiningTx + 0.5f, -SandboxHooks.MiningTy - 0.5f, SandboxHooks.MiningZ + 0.5f);
            float swell = MiningSwell(Main.GameUpdateCount - SandboxHooks.MiningHitTick, SandboxHooks.MiningProgress);
            if (swell > 1f)
                DrawSwollenBlock(gd, SandboxHooks.MiningTx, SandboxHooks.MiningTy, SandboxHooks.MiningZ, swell);
            float half = 0.508f * swell;
            int count = 0;
            void Face(Vector3 normal, Vector3 u, Vector3 v)
            {
                Vector3 p = center + normal * half;
                u *= half; v *= half;
                _crackFaces[count++] = new(p - u - v, Color.White, Vector2.Zero);
                _crackFaces[count++] = new(p + u - v, Color.White, Vector2.UnitX);
                _crackFaces[count++] = new(p + u + v, Color.White, Vector2.One);
                _crackFaces[count] = _crackFaces[count - 3]; count++;
                _crackFaces[count] = _crackFaces[count - 2]; count++;
                _crackFaces[count++] = new(p - u + v, Color.White, Vector2.UnitY);
            }
            for (int sign = -1; sign <= 1; sign += 2)
            {
                Face(Vector3.UnitX * sign, Vector3.UnitY, Vector3.UnitZ);
                Face(Vector3.UnitY * sign, Vector3.UnitX, Vector3.UnitZ);
                Face(Vector3.UnitZ * sign, Vector3.UnitX, Vector3.UnitY);
            }
            var blend = gd.BlendState;
            var depth = gd.DepthStencilState;
            gd.BlendState = BlendState.NonPremultiplied;
            gd.DepthStencilState = DepthStencilState.DepthRead;
            _effect.Texture = _cracks[Math.Clamp((int)(SandboxHooks.MiningProgress * 4), 0, 3)];
            DrawBoxes(gd, _crackFaces, count);
            gd.DepthStencilState = depth;
            gd.BlendState = blend;
        }

        private readonly VertexPositionColorTexture[] _fallingVerts = new VertexPositionColorTexture[36];

        private void DrawFallingBlocks(GraphicsDevice gd)
        {
            if (FallingBlocks3D.ActiveCount == 0)
                return;
            var blocks = FallingBlocks3D.Active;
            for (int i = 0; i < blocks.Count; i++)
            {
                FallingBlocks3D.Block b = blocks[i];
                if (!TryGetTileTextureCached(b.TileType, out Texture2D tex))
                    continue;
                UVRect rect = ComputeTileRect(tex);
                float x0 = b.Tx, x1 = b.Tx + 1f;
                float cy = -b.Y / 16f, yBot = cy - 0.5f, yTop = cy + 0.5f;
                float z0 = b.Z, z1 = b.Z + 1f;
                Color light = EntityLight(b.Tx, Math.Clamp((int)(b.Y / 16f), 0, Main.maxTilesY - 1), PropFloor, b.Z + 0.5f);
                Color xSide = light * 0.85f, zSide = light * 0.66f, bottom = light * 0.57f;
                Vector3 a = new(x0, yBot, z0), c0 = new(x1, yBot, z0), c1 = new(x1, yBot, z1), d = new(x0, yBot, z1);
                Vector3 e = new(x0, yTop, z0), f = new(x1, yTop, z0), g = new(x1, yTop, z1), h = new(x0, yTop, z1);
                int n = 0;
                void Quad(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Color shade)
                {
                    _fallingVerts[n++] = new(p0, shade, MapUv(Vector2.Zero, rect));
                    _fallingVerts[n++] = new(p1, shade, MapUv(Vector2.UnitX, rect));
                    _fallingVerts[n++] = new(p2, shade, MapUv(Vector2.One, rect));
                    _fallingVerts[n++] = new(p0, shade, MapUv(Vector2.Zero, rect));
                    _fallingVerts[n++] = new(p2, shade, MapUv(Vector2.One, rect));
                    _fallingVerts[n++] = new(p3, shade, MapUv(Vector2.UnitY, rect));
                }
                Quad(e, f, g, h, light);
                Quad(d, c1, c0, a, bottom);
                Quad(a, c0, f, e, zSide);
                Quad(d, h, g, c1, zSide);
                Quad(a, e, h, d, xSide);
                Quad(c0, c1, g, f, xSide);
                _effect.Texture = tex;
                DrawBoxes(gd, _fallingVerts, n);
            }
        }

        // HitTile.DrawFreshAnimations: for 10 ticks after a hit that leaves the block at
        // least a fifth broken, it swells to 1.2 and back.
        internal static float MiningSwell(uint ticks, float progress)
        {
            if (ticks >= 10 || progress < 0.2f || !Main.SettingsEnabled_MinersWobble)
                return 1f;
            float t = ticks / 5f;
            return 1f + 0.2f * (t < 1f ? t : 2f - t);
        }

        private readonly List<VertexPositionColorTexture> _swollenPlain = new(), _swollenGrass = new();
        private readonly byte[] _swollenOcc = new byte[27];
        private VertexPositionColorTexture[] _swollenVerts = new VertexPositionColorTexture[36];

        private void DrawSwollenBlock(GraphicsDevice gd, int tx, int ty, int z, float scale)
        {
            Texture2D sheet = SwollenBlock(tx, ty, z, scale, _swollenPlain, _swollenGrass);
            if (sheet == null)
                return;
            GrassTops.Upload(gd);
            foreach (var (faces, texture) in new[] { (_swollenPlain, sheet), (_swollenGrass, GrassTops.Texture) })
            {
                if (faces.Count == 0 || texture == null)
                    continue;
                faces.CopyTo(_swollenVerts);
                _effect.Texture = texture;
                DrawBoxes(gd, _swollenVerts, faces.Count);
            }
        }

        // The six faces of a block as its chunk draws them, scaled about its middle and
        // darkened as vanilla does. The tile sheet of the plain ones, null if it is no block.
        internal Texture2D SwollenBlock(int tx, int ty, int z, float scale,
            List<VertexPositionColorTexture> plain, List<VertexPositionColorTexture> grass)
        {
            plain.Clear();
            grass.Clear();
            const int stepX = 9, stepY = 3, at = 13;
            if (_cells.Length == 0 || !World3D.TryGetTileType(tx, ty, z, out ushort type))
                return null;
            byte[] occ = _swollenOcc;
            for (int i = 0; i < occ.Length; i++)
            {
                occ[i] = 0;
                if (World3D.TryGetTileType(tx + i / stepX - 1, ty + i / stepY % 3 - 1, z + i % 3 - 1, out ushort beside))
                {
                    LearnCell((ushort)(beside + 1));
                    occ[i] = _cells[beside + 1].Occ;
                }
            }
            CellInfo info = _cells[type + 1];
            if ((info.Flags & CellFlags.Cube) == 0 || info.Texture is not { IsDisposed: false })
                return null;
            Texture2D sheet = info.Texture;
            int slot = info.TopSlot;
            Tile tile = Main.tile[tx, ty];
            if ((info.Flags & CellFlags.Grass) != 0 && tile.HasTile && tile.TileType == type && tile.TileColor != 0
                && GrassTops.PaintedSheet(type, tile.TileColor) is { } painted)
            {
                slot = GrassTops.Slot(type, sheet, tile.TileColor, painted);
                sheet = painted;
            }
            Color light = CaveLight3D.WarmLive(EntityLight(tx, ty, _underground ? CaveLight3D.OldBlockFloor : 0.35f, z + 0.5f),
                tx + 0.5f, -ty - 0.5f, z + 0.5f, allowAdjacent: true);
            light = new Color(light.ToVector3() * 0.8f);
            void Emit() => EmitVoxelFaces(plain, tx, ty, z, info, light, grass, slot, GrassTops.Style,
                occ, at, stepX, stepY, false, false);
            Emit();
            // Then the faces its neighbours hide, one at a time: they show round the edge.
            ReadOnlySpan<int> sides = stackalloc int[] { -1, 1, -stepY, stepY, -stepX, stepX };
            Span<byte> around = stackalloc byte[6];
            for (int k = 0; k < 6; k++)
                around[k] = occ[at + sides[k]];
            for (int k = 0; k < 6; k++)
            {
                if (around[k] == 0)
                    continue;
                for (int j = 0; j < 6; j++)
                    occ[at + sides[j]] = j == k ? (byte)0 : (byte)(around[j] | 1);
                Emit();
            }
            Vector3 middle = new(tx + 0.5f, -ty - 0.5f, z + 0.5f);
            foreach (var faces in new[] { plain, grass })
                for (int i = 0; i < faces.Count; i++)
                    faces[i] = new(middle + (faces[i].Position - middle) * scale, faces[i].Color, faces[i].TextureCoordinate);
            return sheet;
        }

        private readonly List<VertexPositionColorTexture> _targetLines = new(), _targetFaces = new();

        // The block under the crosshair. With the Smart Cursor digging, its next block glows and the ones
        // after it are outlined, so the tunnel can be seen before it is dug.
        private void DrawTargetWireframe(GraphicsDevice gd, Raycast3D.HitResult? target)
        {
            _targetLines.Clear();
            _targetFaces.Clear();
            bool smart = SmartTools3D.Tunnel.Count > 0;
            bool smartPlace = !smart && SmartTools3D.PlaceTarget.HasValue;
            if (!smart && !smartPlace && target is { } hit)
                Box(hit.Tx, hit.Ty, hit.Z, hit.Z == World3D.Home(hit.Tx, hit.Ty) ? Color.Cyan : Color.Yellow);
            if (smartPlace && SmartTools3D.PlaceTarget is { } place)
                Glow(place, 0.014f, 0.075f, SmartTools3D.Yellow, SmartTools3D.Yellow * (0.28f + 0.1f * MathF.Sin(Main.GlobalTimeWrappedHourly * 6f)));
            for (int i = SmartTools3D.Tunnel.Count - 1; i >= 0; i--)
            {
                SmartTools3D.Point3 cell = SmartTools3D.Tunnel[i];
                if (i > 0)
                    Glow(cell, 0.008f, 0.035f, SmartTools3D.Yellow * 0.6f, SmartTools3D.Yellow * 0.08f);
                else
                    Glow(cell, 0.014f, 0.075f, SmartTools3D.Yellow, SmartTools3D.Yellow * (0.38f + 0.12f * MathF.Sin(Main.GlobalTimeWrappedHourly * 6f)));
            }
            if (smart || smartPlace)
            {
                gd.BlendState = BlendState.AlphaBlend;
                gd.DepthStencilState = DepthStencilState.DepthRead;
            }
            Draw(PrimitiveType.TriangleList, _targetFaces, 3);
            Draw(PrimitiveType.LineList, _targetLines, 2);

            void Draw(PrimitiveType kind, List<VertexPositionColorTexture> vertices, int each)
            {
                if (vertices.Count == 0)
                    return;
                VertexPositionColorTexture[] all = vertices.ToArray();
                foreach (EffectPass pass in _effect.CurrentTechnique.Passes)
                {
                    pass.Apply();
                    gd.DrawUserPrimitives(kind, all, 0, all.Length / each);
                }
            }

            static Vector3 Corner(int tx, int ty, int z, float pad, int i) => new((i & 1) == 0 ? tx - pad : tx + 1f + pad,
                (i & 2) == 0 ? -(ty + 1) - pad : -ty + pad, (i & 4) == 0 ? z - pad : z + 1f + pad);

            void Box(int tx, int ty, int z, Color line)
            {
                for (int a = 0; a < 8; a++)
                    for (int axis = 1; axis < 8; axis <<= 1)
                    {
                        if ((a & axis) != 0)
                            continue;
                        _targetLines.Add(new(Corner(tx, ty, z, 0.008f, a), line, Vector2.Zero));
                        _targetLines.Add(new(Corner(tx, ty, z, 0.008f, a | axis), line, Vector2.Zero));
                    }
            }

            // Each face: a frame `wide` tiles wide round a fill.
            void Glow(SmartTools3D.Point3 at, float pad, float wide, Color frame, Color fill)
            {
                for (int axis = 1; axis < 8; axis <<= 1)
                    for (int side = 0; side <= axis; side += axis)
                    {
                        Vector3 a = Corner(at.X, at.Y, at.Z, pad, side), u = Corner(at.X, at.Y, at.Z, pad, side | (axis == 1 ? 2 : 1)) - a,
                            v = Corner(at.X, at.Y, at.Z, pad, side | (axis == 4 ? 2 : 4)) - a;
                        Quad(0f, 0f, 1f, wide, frame);
                        Quad(0f, 1f - wide, 1f, 1f, frame);
                        Quad(0f, wide, wide, 1f - wide, frame);
                        Quad(1f - wide, wide, 1f, 1f - wide, frame);
                        Quad(wide, wide, 1f - wide, 1f - wide, fill);

                        void Quad(float u0, float v0, float u1, float v1, Color color)
                        {
                            VertexPositionColorTexture p = new(a + u * u0 + v * v0, color, Vector2.Zero), q = new(a + u * u1 + v * v0, color, Vector2.Zero),
                                r = new(a + u * u1 + v * v1, color, Vector2.Zero), t = new(a + u * u0 + v * v1, color, Vector2.Zero);
                            _targetFaces.Add(p); _targetFaces.Add(q); _targetFaces.Add(r);
                            _targetFaces.Add(p); _targetFaces.Add(r); _targetFaces.Add(t);
                        }
                    }
            }
        }

        internal readonly struct UVRect
        {
            public readonly float U0;
            public readonly float V0;
            public readonly float U1;
            public readonly float V1;

            public UVRect(float u0, float v0, float u1, float v1)
            {
                U0 = u0;
                V0 = v0;
                U1 = u1;
                V1 = v1;
            }
        }
    }
}
