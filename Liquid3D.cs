using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.Audio;
using Terraria.GameContent;
using Terraria.ID;

namespace Terrarium3D;

public static class Liquid3D
{
    private struct LitQuad
    {
        public short X, Y;
        public byte Type, Alpha;
        public ushort WarmZ2; // 0 = no WarmLive; else zMid = (WarmZ2 - 1) * 0.5f
    }

    private sealed class Mesh
    {
        public VertexPositionColorTexture[] Vertices = Array.Empty<VertexPositionColorTexture>();
        public LitQuad[] Lit = Array.Empty<LitQuad>();
        public int Count;
        // UVs are never rewritten, so the buffer is uploaded only after a rebuild.
        public DynamicVertexBuffer Buffer;
        public bool Dirty;

        public void Clear()
        {
            Count = 0;
            Dirty = true;
        }

        public void Quad(Vector3 origin, Vector3 across, Vector3 up, Color color)
        {
            // Premultiplied, as BasicEffect's fog expects: otherwise a fogged surface is scaled by alpha twice
            // and shows darker than the fog around it.
            color = Color.FromNonPremultiplied(color.R, color.G, color.B, color.A);
            if (Count + 6 > Vertices.Length)
                Array.Resize(ref Vertices, Math.Max(48, Vertices.Length * 2));

            Vector2 uv = new(across.X != 0 ? origin.X : origin.Z, up.Y != 0 ? origin.Y : origin.Z);
            uv *= 0.25f;
            Vector2 u = new(across.Length() * 0.25f, 0);
            Vector2 v = new(0, up.Length() * 0.25f);
            int i = Count;
            Vertices[i] = new(origin, color, uv);
            Vertices[i + 1] = new(origin + across, color, uv + u);
            Vertices[i + 2] = new(origin + across + up, color, uv + u + v);
            Vertices[i + 3] = Vertices[i];
            Vertices[i + 4] = Vertices[i + 2];
            Vertices[i + 5] = new(origin + up, color, uv + v);
            Count += 6;
        }

        public void QuadLit(Vector3 origin, Vector3 across, Vector3 up, Color color,
            int x, int y, int type, byte alpha, ushort warmZ2 = 0)
        {
            int q = Count / 6;
            Quad(origin, across, up, color);
            if (type != LiquidID.Lava)
            {
                if (q >= Lit.Length)
                    Array.Resize(ref Lit, Math.Max(8, Lit.Length * 2));
                Lit[q] = new LitQuad { X = (short)x, Y = (short)y, Type = (byte)type, Alpha = alpha, WarmZ2 = warmZ2 };
            }
        }

        public void Append(Mesh from)
        {
            if (from.Count == 0)
                return;
            if (Count + from.Count > Vertices.Length)
                Array.Resize(ref Vertices, Math.Max(Count + from.Count, Vertices.Length * 2));
            Array.Copy(from.Vertices, 0, Vertices, Count, from.Count);
            Count += from.Count;
        }
    }

    private static readonly Mesh Clear = new();
    private static readonly Mesh Molten = new();
    // The window is meshed in world-aligned ChunkSize x ChunkSize chunks, joined in order,
    // so walking, digging, and flowing water only redo the chunks they touched.
    private sealed class Chunk
    {
        public readonly Mesh Clear = new(), Molten = new();
        public int Gx = int.MinValue, Gy = int.MinValue;
        public int X0, X1, Y0, Y1, Depth, Pass, MeshEpoch, LightVersion;
        public bool Underground, Dirty, Fresh;
    }
    private const int ChunkSize = 16, ChunksWide = 32, ChunksHigh = 32;
    private static readonly Chunk[] _chunks = new Chunk[ChunksWide * ChunksHigh];
    private static Mesh _clear, _molten; // the chunk being meshed
    private static int _meshEpoch = 1;
    private static int _colX0 = 1, _colX1, _colY0 = 1, _colY1;
    private static int _fetchMinX, _fetchMaxX, _fetchMinY, _fetchMaxY;
    private static readonly List<Chunk> _dirtyChunks = new();
    private static readonly ulong[] _colHashes = new ulong[2 * LiquidRadiusX + 1];
    private static ulong _seenLiquidHash;
    private static bool _boxSkyIslands, _boxHives, _boxFlow, _boxOcean;
    private static int _boxBeach, _boxRockLayer;
    private static readonly bool[] _colSelf = new bool[128];
    private static readonly bool[] _colAbove = new bool[128];
    private static readonly bool[] _colBelow = new bool[128];
    private static readonly bool[] _colLeft = new bool[128];
    private static readonly bool[] _colRight = new bool[128];
    private static BasicEffect effect;
    private static Texture2D ripples, magma;
    private static Color[] ripplePixels, magmaPixels;
    private static readonly Color[] _shifted = new Color[32 * 32];
    private static int rippleScroll, magmaScroll;
    private static int centerX, centerY, version, cachedDepth, _flowVersion = -1, cachedLightVersion;
    private static ulong lastScan, lastLiquidHash, _flowMeshed;
    private static bool valid, wasWet, cachedUnderground;

    // Column solidity survives between rebuilds, so a rebuild only queries
    // tiles that are new or near a change. A column depends on tiles around it
    // (rim hills, cave mouths, arches); a sky island depends on its whole span.
    // EditMargin is how far outside an edited tile derived voxels can change.
    // Match Renderer3D.ViewRadiusX/Y: water must reach as far as terrain.
    internal const int LiquidRadiusX = 180, LiquidRadiusY = 112;
    private const int ColumnsWide = 512, ColumnsHigh = 256; // window 361x225 plus neighbours
    private const int SeenWide = 512, SeenHigh = 512;      // window plus dependency margin
    private const int FlowTicks = 3; // flowing water is redrawn 20 times a second
    private const int EditMargin = 12, WetReach = 2, SkyReach = 46;

    private struct Column
    {
        public int Key, Pass, Epoch;
        public bool Sky;
        public ulong Lo, Hi; // bit z set = open
    }

    private static readonly Column[] _columns = new Column[ColumnsWide * ColumnsHigh];
    private static readonly (int Key, int Pass, ulong State)[] _seen = new (int, int, ulong)[SeenWide * SeenHigh];
    private static readonly List<World3D.EditRegion> _edits = new();
    private static readonly List<(int X, int Y, byte Kind)> _changed = new(); // 0=tile/wall, 1=wetness flip, 2=amount/type only
    private static ushort[] _voxels = Array.Empty<ushort>();
    private static int _pass = 1, _epoch = 1, _cacheVersion, _skyColumns;
    private static (int, int, bool, int, int, int, int, double, int) _worldKey;

    public static bool TryGetLiquidAt(int tx, int ty, out int liquidType, out float fillHeight)
    {
        liquidType = LiquidID.Water;
        fillHeight = 0;
        if (tx < 0 || ty < 0 || tx >= Main.maxTilesX || ty >= Main.maxTilesY)
            return false;
        Tile tile = Main.tile[tx, ty];
        if (tile.LiquidAmount == 0)
            return false;
        liquidType = tile.LiquidType;
        fillHeight = tile.LiquidAmount / 255f;
        return true;
    }

    // A carved ocean dip: the 2D tile is dry sand, but World3D carved it
    // open at this z and water sits 1..3 rows above through open voxels.
    internal static bool TryGetOceanDipWater(int x, int y, int z, out float fillHeight)
    {
        fillHeight = 0;
        int depth = World3D.Depth;
        if (z < 1 || z > depth - 2 || !World3D.IsOceanBand(x, y)
            || x < 0 || x >= Main.maxTilesX || y < 0 || y >= Main.maxTilesY
            || Main.tile[x, y].LiquidAmount != 0 || World3D.IsSolid(x, y, z))
            return false;
        for (int dy = 1; dy <= 3; dy++)
        {
            if (y - dy < 0)
                break;
            if (World3D.IsSolid(x, y - dy, z))
                break;
            Tile above = Main.tile[x, y - dy];
            if (above.LiquidAmount > 0 && above.LiquidType == LiquidID.Water)
            {
                fillHeight = 1f;
                return true;
            }
        }
        return false;
    }

    public static bool IsPointSubmerged(Vector3 worldPos, out int liquidType)
    {
        int x = (int)MathF.Floor(worldPos.X);
        int y = (int)MathF.Floor(-worldPos.Y);
        int z = (int)MathF.Floor(worldPos.Z);
        return TryGetFill(x, y, z, out liquidType, out float fill) && worldPos.Y <= -y - 1f + fill;
    }

    // The liquid in one open voxel, whichever source it comes from.
    internal static bool TryGetFill(int x, int y, int z, out int liquidType, out float fill)
    {
        if (LiquidFlow3D.ColumnHasAnyOverride(x, y) && z != World3D.Home(x, y))
            return LiquidFlow3D.TryGet(x, y, z, out liquidType, out fill) && !World3D.IsSolid(x, y, z);
        if (SkyIsland3D.IsInsideIsland(x, y))
            return SkyIsland3D.TryGetWater(x, y, z, out liquidType, out fill) && !World3D.IsSolid(x, y, z);
        if (Beehive3D.TryQueryLiquid(x, y, z, out bool hasHoney, out liquidType, out fill))
            return hasHoney && !World3D.IsSolid(x, y, z);
        if (TryGetLiquidAt(x, y, out liquidType, out fill) && !World3D.IsSolid(x, y, z) && !Relief3D.Dry(x, y, z, World3D.Depth))
            return true;
        liquidType = LiquidID.Water;
        return TryGetOceanDipWater(x, y, z, out fill);
    }

    public static bool IsPlayerInLiquid(Player3D player, out int liquidType)
    {
        Vector3 p = player.Position;
        const float r = Player3D.HalfWidth - 0.001f;
        int x0 = (int)MathF.Floor(p.X - r);
        int x1 = (int)MathF.Floor(p.X + r);
        int z0 = (int)MathF.Floor(p.Z - r);
        int z1 = (int)MathF.Floor(p.Z + r);
        for (int y = (int)MathF.Floor(-p.Y - 0.001f); y >= MathF.Floor(-p.Y - Player3D.Height + 0.001f); y--)
        for (int x = x0; x <= x1; x++)
        for (int z = z0; z <= z1; z++)
            if (TryGetFill(x, y, z, out liquidType, out float fill) && p.Y < -y - 1f + fill)
                return true;
        liquidType = LiquidID.Water;
        return false;
    }

    // Head/eye at the player's actual 3D position, not the hidden HomeZ slice.
    public static bool IsHeadSubmerged(Player3D player, out int liquidType)
        => IsPointSubmerged(player.Position + new Vector3(0f, Player3D.EyeHeight, 0f), out liquidType);

    // Vanilla checks only Main.tile[x, y] on HomeZ, so it drains breath in
    // mid-air when HomeZ holds water and misses off-HomeZ water. When Player.Update
    // already ran vanilla CheckDrowning through Hazards3D's 3D DrownCollision hook,
    // leave breath/drowning damage to vanilla; otherwise drive breath directly.
    public static void UpdatePlayerBreath(Player local, Player3D player)
    {
        if (SandboxHooks.GodMode)
        {
            local.breath = local.breathMax;
            return;
        }
        if (Hazards3D.ConsumeVanillaBreathHandled(local, player))
            return;
        bool bodyInLiquid = IsPlayerInLiquid(player, out int bodyType);
        local.wet = bodyInLiquid && bodyType != LiquidID.Lava;
        bool headSubmerged = IsHeadSubmerged(player, out int headType);
        if (!headSubmerged || headType == LiquidID.Lava || headType == LiquidID.Shimmer || local.gills || local.accMerman)
        {
            // Dry 3D air (even if HomeZ has water): recover at vanilla cadence.
            local.breathCD = 0;
            if (local.breath < local.breathMax)
                local.breath = Math.Min(local.breathMax, local.breath + 3);
        }
        else if (local.breathCD > 0)
        {
            local.breathCD--;
        }
        else
        {
            // Drain -1 every 7 ticks; vanilla drowning damage applies at 0.
            local.breathCD = 6;
            if (local.breath > 0)
                local.breath--;
        }
        local.breath = Math.Clamp(local.breath, 0, local.breathMax);
    }

    // Call after movement. Terraria remains responsible for breath and environmental damage.
    public static void UpdatePlayerLiquid(float dt, Player3D player, bool jumpHeld)
    {
        bool wet = IsPlayerInLiquid(player, out int type);
        if (wet != wasWet)
        {
            wasWet = wet;
            try { SoundEngine.PlaySound(SoundID.Splash); }
            catch (Exception) { /* Audio may be unavailable during world transitions. */ }
        }
        if (!wet)
            return;
        player.ResetFallPeak();
        if (type == LiquidID.Lava)
            return;

        Player local = Main.player != null && Main.myPlayer >= 0 && Main.myPlayer < Main.player.Length
            ? Main.player[Main.myPlayer] : null;
        if (local is { shimmering: true })
            return;

        dt = Math.Clamp(dt, 0f, 0.05f);
        ref float speed = ref player.Velocity.Y;

        bool ignoreWater = local is { ignoreWater: true } || local is { merman: true };
        float sinkLimit = type == LiquidID.Honey && !ignoreWater ? -1.8f : -3f;
        if (!ignoreWater && speed < sinkLimit)
            speed = MathHelper.Lerp(speed, sinkLimit, 1f - MathF.Exp(-16f * dt));

        bool canSwim = local != null && (local.accFlipper || local.merman);
        bool floats = local is { ShouldFloatInWater: true } && type != LiquidID.Shimmer;

        if (canSwim && jumpHeld)
        {
            bool atSurface = !IsHeadSubmerged(player, out _);
            float swimCap = type == LiquidID.Honey && !ignoreWater ? 4.2f : atSurface ? 12.5f : 6.8f;
            if (speed < swimCap)
                speed = Math.Min(swimCap, speed + 65f * dt);
        }
        else if (floats && IsPointSubmerged(player.Position + new Vector3(0f, Player3D.Height * 0.5f, 0f), out _))
        {
            float floatCap = type == LiquidID.Honey ? 3.5f : 6.0f;
            if (speed < floatCap)
                speed = Math.Min(floatCap, speed + 45f * dt);
        }
    }

    internal static Color WaterColor(Player player)
    {
        if (player.ZoneBeach) return new Color(37, 232, 226);
        if (player.ZoneSnow) return new Color(145, 224, 255);
        if (player.ZoneJungle) return new Color(46, 214, 156);
        if (player.ZoneCorrupt) return new Color(149, 111, 250);
        if (player.ZoneCrimson) return new Color(235, 76, 103);
        return new Color(58, 181, 255);
    }

    internal static Color Tint(int type, Color water) => type switch
    {
        LiquidID.Lava => new Color(255, 155, 40),
        LiquidID.Honey => new Color(255, 188, 53),
        LiquidID.Shimmer => new Color(197, 180, 255),
        _ => water
    };

    private static ulong ColumnLiquidHash(int x, int y0, int y1)
    {
        ulong hash = 0;
        for (int y = y0; y <= y1; y++)
        {
            Tile t = Main.tile[x, y];
            if (t.LiquidAmount == 0)
                continue;
            unchecked
            {
                hash = (hash * 1099511628211UL) ^ (ulong)((uint)(x * 7349 + y * 9173 + t.LiquidType * 256 + t.LiquidAmount + 1));
            }
        }
        return hash;
    }

    private static ulong FoldColumnHashes(int count)
    {
        ulong hash = 0;
        for (int i = 0; i < count; i++)
        {
            ulong h = _colHashes[i];
            if (h != 0)
                hash = unchecked((hash * 1099511628211UL) ^ h);
        }
        return hash;
    }

    private static ulong LiquidHash(int cx, int cy)
    {
        int x0 = Math.Max(0, cx - LiquidRadiusX), x1 = Math.Min(Main.maxTilesX - 1, cx + LiquidRadiusX);
        int y0 = Math.Max(0, cy - LiquidRadiusY), y1 = Math.Min(Main.maxTilesY - 1, cy + LiquidRadiusY);
        int count = x1 - x0 + 1;
        if (count <= 0 || y0 > y1)
            return 0;
        for (int x = x0; x <= x1; x++)
            _colHashes[x - x0] = ColumnLiquidHash(x, y0, y1);
        return FoldColumnHashes(count);
    }

    private static bool InWorld(int x, int y) => x >= 0 && x < Main.maxTilesX && y >= 0 && y < Main.maxTilesY;

    private static void UpdateBoxFlags(int minX, int minY, int maxX, int maxY, int depth)
    {
        int x0 = Math.Max(0, minX - 1), y0 = Math.Max(0, minY - 1);
        int x1 = Math.Min(Main.maxTilesX, maxX + 2), y1 = Math.Min(Main.maxTilesY, maxY + 2);
        _boxSkyIslands = depth >= 60 && x0 < x1 && y0 < y1 && SkyIsland3D.OverlapsBox(x0, y0, x1, y1);
        _boxHives = depth >= 60 && x0 < x1 && y0 < y1 && Beehive3D.OverlapsBox(x0, y0, x1, y1, depth);
        _boxFlow = LiquidFlow3D.OverrideCount > 0;
        _boxBeach = Math.Min(380, Main.maxTilesX / 6);
        int surface = (int)Main.worldSurface, rock = (int)Main.rockLayer;
        _boxRockLayer = rock > surface ? rock : surface + 40;
        _boxOcean = y0 < _boxRockLayer && y1 > 40 && (x0 < _boxBeach || x1 > Main.maxTilesX - _boxBeach);
    }

    private static bool InOceanBandFast(int x, int y)
        => _boxOcean && (x < _boxBeach || x >= Main.maxTilesX - _boxBeach) && y >= 40 && y < _boxRockLayer;

    private static bool HasOceanWaterAbove(int x, int y, out int waterDy)
    {
        for (int dy = 1; dy <= 3 && y - dy >= 0; dy++)
        {
            Tile above = Main.tile[x, y - dy];
            if (above.LiquidAmount > 0 && above.LiquidType == LiquidID.Water)
            {
                waterDy = dy;
                return true;
            }
        }
        waterDy = 0;
        return false;
    }

    private static void DirtyTiles(int x0, int y0, int x1, int y1)
    {
        int gx0 = Math.Max(0, x0) >> 4, gx1 = Math.Min(Main.maxTilesX - 1, x1) >> 4;
        int gy0 = Math.Max(0, y0) >> 4, gy1 = Math.Min(Main.maxTilesY - 1, y1) >> 4;
        for (int gy = gy0; gy <= gy1; gy++)
        {
            int row = (gy & (ChunksHigh - 1)) * ChunksWide;
            for (int gx = gx0; gx <= gx1; gx++)
            {
                Chunk ch = _chunks[row + (gx & (ChunksWide - 1))];
                if (ch != null && ch.Gx == gx && ch.Gy == gy)
                    ch.Dirty = true;
            }
        }
    }

    private static ref Column Slot(int x, int y)
        => ref _columns[(y & (ColumnsHigh - 1)) * ColumnsWide + (x & (ColumnsWide - 1))];

    // Out of the world is solid on every layer, like World3D.IsSolid.
    private static void ReadColumn(int x, int y, Span<bool> open, int depth)
    {
        ulong lo = 0, hi = 0;
        if (InWorld(x, y))
        {
            ref Column c = ref Slot(x, y);
            lo = c.Lo;
            hi = c.Hi;
        }
        for (int z = 0; z < depth; z++)
            open[z] = (((z < 64 ? lo >> z : hi >> (z - 64))) & 1) != 0;
    }

    // Marks a column as needed by this pass; leaving columns are evicted on window shift.
    private static void Want(int x, int y)
    {
        if (!InWorld(x, y))
            return;
        int key = y * Main.maxTilesX + x;
        ref Column c = ref Slot(x, y);
        if (c.Key != key)
        {
            if (c.Sky)
                _skyColumns--;
            c = default;
            c.Key = key;
        }
        c.Pass = _pass;
        if (c.Epoch != _epoch)
        {
            if (x < _fetchMinX) _fetchMinX = x;
            if (x > _fetchMaxX) _fetchMaxX = x;
            if (y < _fetchMinY) _fetchMinY = y;
            if (y > _fetchMaxY) _fetchMaxY = y;
        }
    }

    private static void EvictRect(int x0, int y0, int x1, int y1)
    {
        for (int y = y0; y <= y1; y++)
        for (int x = x0; x <= x1; x++)
        {
            ref Column c = ref Slot(x, y);
            if (c.Key == y * Main.maxTilesX + x)
            {
                if (c.Sky) { _skyColumns--; c.Sky = false; }
                c.Epoch = 0;
            }
        }
    }

    private static bool NeedsFetch(int x, int y)
    {
        if (!InWorld(x, y))
            return false;
        ref Column c = ref Slot(x, y);
        return c.Key == y * Main.maxTilesX + x && c.Pass == _pass && c.Epoch != _epoch;
    }

    private static void Invalidate(int x, int y, bool skyOnly)
    {
        if (!InWorld(x, y))
            return;
        ref Column c = ref Slot(x, y);
        if (c.Key == y * Main.maxTilesX + x && (!skyOnly || c.Sky))
            c.Epoch = 0;
    }

    // Drops the cached columns an edit of these tiles can have changed.
    private static void InvalidateAround(int cx, int cy, int minTx, int minTy, int maxTx, int maxTy)
    {
        int x0 = Math.Max(minTx - World3D.InfluenceX, cx - (LiquidRadiusX + 1));
        int x1 = Math.Min(maxTx + World3D.InfluenceX, cx + (LiquidRadiusX + 1));
        int y0 = Math.Max(minTy - World3D.InfluenceUp, cy - (LiquidRadiusY + 3));
        int y1 = Math.Min(maxTy + World3D.InfluenceDown, cy + (LiquidRadiusY + 3));
        for (int y = y0; y <= y1; y++)
        for (int x = x0; x <= x1; x++)
            Invalidate(x, y, false);
        if (x0 <= x1 && y0 <= y1)
            DirtyTiles(x0 - 1, y0 - 1, x1 + 1, y1 + 3);
        InvalidateSky(minTx, minTy, maxTx, maxTy);
    }

    private static void InvalidateSky(int minTx, int minTy, int maxTx, int maxTy)
    {
        if (_skyColumns == 0)
            return;
        int x0 = minTx - SkyReach, x1 = maxTx + SkyReach;
        int y0 = minTy - EditMargin, y1 = maxTy + EditMargin;
        for (int y = y0; y <= y1; y++)
        for (int x = x0; x <= x1; x++)
            Invalidate(x, y, true);
        DirtyTiles(x0 - 1, y0 - 1, x1 + 1, y1 + 1);
    }

    private static void RefreshColumns(int cx, int cy, int depth)
    {
        _pass++;
        var worldKey = (depth, World3D.RoomDepth, TerrariumConfig.Instance?.OrganicDepth ?? true,
            Main.worldID, Main.maxTilesX, Main.maxTilesY, Main.spawnTileY, Main.worldSurface, World3D.UnderworldY);
        if (worldKey != _worldKey)
        {
            _worldKey = worldKey;
            _epoch++;
            _meshEpoch++;
        }

        // Evict only the columns leaving the watched window instead of re-stamping every column.
        int maxW = Main.maxTilesX, maxH = Main.maxTilesY;
        int newX0 = Math.Max(0, cx - (LiquidRadiusX + 1)), newX1 = Math.Min(maxW - 1, cx + LiquidRadiusX + 1);
        int newY0 = Math.Max(0, cy - (LiquidRadiusY + 3)), newY1 = Math.Min(maxH - 1, cy + LiquidRadiusY + 3);
        if (_colX0 <= _colX1)
        {
            if (newX0 > _colX1 || newX1 < _colX0 || newY0 > _colY1 || newY1 < _colY0)
            {
                _epoch++;
                _meshEpoch++;
                _skyColumns = 0;
            }
            else if (newX0 != _colX0 || newX1 != _colX1 || newY0 != _colY0 || newY1 != _colY1)
            {
                if (_colX0 < newX0) EvictRect(_colX0, _colY0, newX0 - 1, _colY1);
                if (newX1 < _colX1) EvictRect(newX1 + 1, _colY0, _colX1, _colY1);
                int ix0 = Math.Max(_colX0, newX0), ix1 = Math.Min(_colX1, newX1);
                if (ix0 <= ix1)
                {
                    if (_colY0 < newY0) EvictRect(ix0, _colY0, ix1, newY0 - 1);
                    if (newY1 < _colY1) EvictRect(ix0, newY1 + 1, ix1, _colY1);
                }
            }
        }
        (_colX0, _colX1, _colY0, _colY1) = (newX0, newX1, newY0, newY1);

        // Logged edits, which include voxel overrides that leave Main.tile alone.
        _edits.Clear();
        if (!World3D.TryGetEditsSince(_cacheVersion, _edits))
        {
            _epoch++;
            _meshEpoch++;
        }
        _cacheVersion = World3D.Version;
        foreach (World3D.EditRegion r in _edits)
            if (!r.Background) // a conversion moves no liquid and no ground
                InvalidateAround(cx, cy, r.MinTx, r.MinTy, r.MaxTx, r.MaxTy);

        // Terraria changes tiles without logging them (liquid, grass, doors), so
        // compare everything a cached column can depend on with the last rebuild,
        // and compute each column's LiquidHash in the same column-major pass.
        _changed.Clear();
        int skyRows = Math.Max(Math.Max(40, Main.spawnTileY - 55), (int)Main.worldSurface - 25);
        bool watchSky = _skyColumns > 0 || cy - (LiquidRadiusY + 1 + EditMargin) < skyRows;
        int spanX = LiquidRadiusX + 1 + (watchSky ? SkyReach : EditMargin), spanY = LiquidRadiusY + 1 + EditMargin;
        int sx0 = Math.Max(0, cx - spanX), sx1 = Math.Min(maxW - 1, cx + spanX);
        int sy0 = Math.Max(0, cy - spanY), sy1 = Math.Min(maxH - 1, cy + spanY);
        int minX = Math.Max(0, cx - LiquidRadiusX), maxX = Math.Min(maxW - 1, cx + LiquidRadiusX);
        int minY = Math.Max(0, cy - LiquidRadiusY), maxY = Math.Min(maxH - 1, cy + LiquidRadiusY);
        int pass = _pass;
        int totalCols = sx1 - sx0 + 1;
        int workers = Math.Clamp(Environment.ProcessorCount, 1, 8);
        if (totalCols < 64) workers = 1;
        void ScanStripe(int wx0, int wx1)
        {
            for (int x = wx0; x <= wx1; x++)
            {
                int xSlot = x & (SeenWide - 1);
                bool hashCol = x >= minX && x <= maxX;
                ulong colHash = 0;
                for (int y = sy0; y <= sy1; y++)
                {
                    Tile t = Main.tile[x, y];
                    byte amt = t.LiquidAmount;
                    ulong state = (t.HasTile ? 1UL | (ulong)t.TileType << 8 : 0) |
                        (amt > 0 ? 2UL : 0) | (ulong)t.WallType << 24 |
                        (ulong)amt << 40 | (ulong)t.LiquidType << 48;
                    int key = y * maxW + x;
                    ref var seen = ref _seen[(y & (SeenHigh - 1)) * SeenWide + xSlot];
                    if (seen.Key == key && seen.Pass == pass - 1 && seen.State != state)
                    {
                        ulong diff = seen.State ^ state;
                        byte kind = (diff & 0x0000_00FF_FFFF_FFFFUL) == 0 ? (byte)2
                            : (diff & 0x0000_00FF_FFFF_FFFDUL) == 0 ? (byte)1 : (byte)0;
                        lock (_changed)
                            _changed.Add((x, y, kind));
                    }
                    seen = (key, pass, state);
                    if (hashCol && amt > 0 && y >= minY && y <= maxY)
                        colHash = unchecked((colHash * 1099511628211UL) ^ (ulong)((uint)(x * 7349 + y * 9173 + t.LiquidType * 256 + amt + 1)));
                }
                if (hashCol)
                    _colHashes[x - minX] = colHash;
            }
        }
        if (workers <= 1)
            ScanStripe(sx0, sx1);
        else
            Parallel.For(0, workers, w =>
            {
                int wx0 = sx0 + w * totalCols / workers;
                int wx1 = sx0 + (w + 1) * totalCols / workers - 1;
                if (wx0 <= wx1) ScanStripe(wx0, wx1);
            });
        _seenLiquidHash = minX <= maxX && minY <= maxY ? FoldColumnHashes(maxX - minX + 1) : 0;

        foreach (var (x, y, kind) in _changed)
        {
            if (kind == 2)
            {
                DirtyTiles(x - 1, y - 1, x + 1, y + 3);
                continue;
            }
            if (kind == 0)
            {
                InvalidateAround(cx, cy, x, y, x, y);
                continue;
            }
            // Liquid appearing or leaving only reaches its neighbours, except on
            // a sky island, whose shape depends on holding any liquid at all.
            for (int dy = -World3D.InfluenceUp; dy <= 4; dy++)
            for (int dx = -World3D.InfluenceX; dx <= World3D.InfluenceX; dx++)
                Invalidate(x + dx, y + dy, false);
            DirtyTiles(x - World3D.InfluenceX - 1, y - World3D.InfluenceUp - 1, x + World3D.InfluenceX + 1, y + 7);
            InvalidateSky(x, y, x, y);
        }

        UpdateBoxFlags(minX, minY, maxX, maxY, depth);
    }

    // The columns meshing this one reads.
    private static void WantFor(int x, int y)
    {
        Tile t = Main.tile[x, y];
        if (_boxFlow && LiquidFlow3D.ColumnHasOverride(x, y))
        {
            // Newly wet (dry in 2D) or drained columns and their face neighbours.
            Want(x, y);
            Want(x - 1, y);
            Want(x + 1, y);
            Want(x, y - 1);
            Want(x, y + 1);
        }
        bool skyWater = (_boxSkyIslands && SkyIsland3D.ColumnHasWater(x, y))
            || (_boxHives && Beehive3D.ColumnHasHoney(x, y));
        if (t.LiquidAmount == 0 && !skyWater)
        {
            // Ocean dip columns are dry in 2D but carved open in 3D, with water 1..3 rows above.
            // Their face masks read the neighbours and the open columns up to that water.
            if (InOceanBandFast(x, y) && HasOceanWaterAbove(x, y, out int waterDy))
            {
                Want(x, y);
                Want(x - 1, y);
                Want(x + 1, y);
                Want(x, y + 1);
                for (int dy = 1; dy <= waterDy; dy++)
                    Want(x, y - dy);
            }
            return;
        }
        Want(x, y);
        if (t.LiquidAmount / 255f >= 0.98f && y > 0 && Main.tile[x, y - 1].LiquidAmount / 255f >= 0.98f)
            Want(x, y - 1);
        if (y + 1 < Main.maxTilesY && Main.tile[x, y + 1].LiquidAmount == 0
            && (!_boxSkyIslands || !SkyIsland3D.ColumnHasWater(x, y + 1))
            && (!_boxHives || !Beehive3D.ColumnHasHoney(x, y + 1)))
            Want(x, y + 1);
        if (x > 0 && Main.tile[x - 1, y].LiquidAmount == 0
            && (!_boxSkyIslands || !SkyIsland3D.ColumnHasWater(x - 1, y))
            && (!_boxHives || !Beehive3D.ColumnHasHoney(x - 1, y)))
            Want(x - 1, y);
        if (x + 1 < Main.maxTilesX && Main.tile[x + 1, y].LiquidAmount == 0
            && (!_boxSkyIslands || !SkyIsland3D.ColumnHasWater(x + 1, y))
            && (!_boxHives || !Beehive3D.ColumnHasHoney(x + 1, y)))
            Want(x + 1, y);
        // Carved dips sit 1..3 rows below ocean water.
        if (t.LiquidType == LiquidID.Water && InOceanBandFast(x, y))
            for (int dy = 1; dy <= 3; dy++)
                Want(x, y + dy);
    }

    private static void FetchWanted(int minX, int minY, int maxX, int maxY, int depth)
    {
        // Fetch the stale columns as rectangles.
        int x0 = Math.Max(0, minX), x1 = Math.Min(Main.maxTilesX - 1, maxX);
        int y0 = Math.Max(0, minY), y1 = Math.Min(Main.maxTilesY - 1, maxY);
        for (int y = y0; y <= y1; y++)
        for (int x = x0; x <= x1; x++)
        {
            if (!NeedsFetch(x, y))
                continue;
            int width = 1, height = 1;
            while (x + width <= x1 && NeedsFetch(x + width, y))
                width++;
            for (bool whole = true; whole && y + height <= y1;)
            {
                for (int i = 0; i < width && whole; i++)
                    whole = NeedsFetch(x + i, y + height);
                if (whole)
                    height++;
            }
            Fetch(x, y, width, height, depth);
        }
    }

    private static void Fetch(int minX, int minY, int width, int height, int depth)
    {
        int size = width * height * depth;
        if (_voxels.Length < size)
            _voxels = new ushort[Math.Max(size, _voxels.Length * 2)];
        World3D.FillSolidityVoxels(minX, minY, width, height, _voxels);
        int i = 0;
        for (int y = minY; y < minY + height; y++)
        for (int x = minX; x < minX + width; x++)
        {
            ref Column c = ref Slot(x, y);
            ulong lo = 0, hi = 0;
            bool wet = Main.tile[x, y].LiquidAmount > 0;
            for (int z = 0; z < depth; z++)
            {
                int type = _voxels[i++] - 1;
                if (type >= 0 && type < Main.tileSolid.Length && type < Main.tileSolidTop.Length
                    && Main.tileSolid[type] && !Main.tileSolidTop[type] || wet && Relief3D.Dry(x, y, z, depth))
                    continue;
                if (z < 64) lo |= 1UL << z;
                else hi |= 1UL << (z - 64);
            }
            c.Lo = lo;
            c.Hi = hi;
            c.Epoch = _epoch;
            Tile t = Main.tile[x, y];
            bool sky = (depth >= 60 && Natural3D.AboveGround(x, y)) ||
                (y < (int)Main.worldSurface - 25 && t.HasTile &&
                    t.TileType is TileID.Cloud or TileID.RainCloud or TileID.SnowCloud or TileID.Sunplate);
            if (sky != c.Sky)
                _skyColumns += sky ? 1 : -1;
            c.Sky = sky;
        }
    }

    private static bool ColumnMayHaveLiquid(int x, int y)
    {
        if (!InWorld(x, y))
            return false;
        return Main.tile[x, y].LiquidAmount > 0
            || LiquidFlow3D.ColumnHasOverride(x, y)
            || SkyIsland3D.ColumnHasWater(x, y)
            || Beehive3D.ColumnHasHoney(x, y)
            || World3D.IsOceanBand(x, y);
    }

    // Incrementally applies off-HomeZ override edits without scanning Main.tile or
    // rebuilding unaffected liquid pieces. Returns false when a full Rebuild is needed.
    private static bool ApplyOverrideEdits(out bool anyDirty)
    {
        anyDirty = false;
        _edits.Clear();
        if (!World3D.TryGetEditsSince(version, _edits) || World3D.Version - version != _edits.Count)
            return false;
        int left = centerX - LiquidRadiusX, top = centerY - LiquidRadiusY;
        int maxX = Math.Min(Main.maxTilesX - 1, centerX + LiquidRadiusX);
        int maxY = Math.Min(Main.maxTilesY - 1, centerY + LiquidRadiusY);
        foreach (World3D.EditRegion r in _edits)
        {
            if (r.Background)
                continue;
            if (!r.OverrideOnly)
                return false;
            int x0 = Math.Max(0, r.MinTx), x1 = Math.Min(Main.maxTilesX - 1, r.MaxTx);
            int y0 = Math.Max(0, r.MinTy), y1 = Math.Min(Main.maxTilesY - 1, r.MaxTy);
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                    Invalidate(x, y, false);
            int px0 = Math.Max(left, x0 - 1), px1 = Math.Min(maxX, x1 + 1);
            int py0 = Math.Max(top, y0 - 1), py1 = Math.Min(maxY, y1 + 3);
            for (int y = py0; y <= py1; y++)
                for (int x = px0; x <= px1; x++)
                {
                    int gx = x >> 4, gy = y >> 4;
                    int idx = (gy & (ChunksHigh - 1)) * ChunksWide + (gx & (ChunksWide - 1));
                    Chunk ch = _chunks[idx];
                    if (ch != null && ch.Gx == gx && ch.Gy == gy && ch.Dirty)
                        continue;
                    bool occupied = ch != null && ch.Gx == gx && ch.Gy == gy && (ch.Clear.Count > 0 || ch.Molten.Count > 0);
                    if (occupied || ColumnMayHaveLiquid(x, y))
                    {
                        if (ch == null || ch.Gx != gx || ch.Gy != gy)
                            _chunks[idx] = ch = new Chunk { Gx = gx, Gy = gy };
                        ch.Dirty = anyDirty = true;
                    }
                }
        }
        return true;
    }

    // True when an edit since the given version may have changed visible liquid.
    private static bool EditsTouchLiquid(int since)
    {
        _edits.Clear();
        // Version bumps without a logged region have no known location.
        if (!World3D.TryGetEditsSince(since, _edits) || World3D.Version - since != _edits.Count)
            return true;
        int skyRows = Math.Max(Math.Max(40, Main.spawnTileY - 55), (int)Main.worldSurface - 25);
        foreach (World3D.EditRegion r in _edits)
        {
            if (r.Background)
                continue;
            // A sky island can change from much farther than EditMargin.
            if (!r.OverrideOnly && _skyColumns > 0 && r.MinTy - EditMargin < skyRows)
                return true;
            int reach = r.OverrideOnly ? 1 : EditMargin + 1; // a face also reads the next column
            if ((long)(r.MaxTx - r.MinTx + 2 * reach) * (r.MaxTy - r.MinTy + 2 * reach) > 4096)
                return true;
            for (int y = Math.Max(0, r.MinTy - reach); y <= Math.Min(Main.maxTilesY - 1, r.MaxTy + reach); y++)
            for (int x = Math.Max(0, r.MinTx - reach); x <= Math.Min(Main.maxTilesX - 1, r.MaxTx + reach); x++)
                if (Main.tile[x, y].LiquidAmount > 0 || (r.OverrideOnly && ColumnMayHaveLiquid(x, y)))
                    return true;
        }
        return false;
    }

    private static Color BaseTint(int type, Color water, int x, int y)
    {
        Color tint = Tint(type, water);
        if (type == LiquidID.Shimmer)
            tint = Color.Lerp(tint, new Color(98, 242, 255), 0.45f + 0.4f * MathF.Sin(x * 0.8f + y));
        return tint;
    }

    private static Color LitColor(int type, Color baseTint, Color tileLight, int x, int y, ushort warmZ2)
    {
        if (type == LiquidID.Lava)
            return baseTint;
        Color light = warmZ2 != 0
            ? CaveLight3D.WarmLive(tileLight, x + 0.5f, -y - 0.5f, (warmZ2 - 1) * 0.5f)
            : tileLight;
        return new Color(baseTint.ToVector3() * light.ToVector3());
    }

    private static void RelightChunk(Chunk ch, Color water, bool underground)
    {
        Mesh mesh = ch.Clear;
        int quads = mesh.Count / 6;
        if (quads == 0)
            return;
        float floor = underground ? CaveLight3D.OldBlockFloor : 0.5f;
        LitQuad[] lit = mesh.Lit;
        VertexPositionColorTexture[] verts = mesh.Vertices;
        int lastX = int.MinValue, lastY = int.MinValue;
        Color tileLight = default;
        for (int q = 0; q < quads; q++)
        {
            ref readonly LitQuad lq = ref lit[q];
            if (lq.X != lastX || lq.Y != lastY)
            {
                lastX = lq.X;
                lastY = lq.Y;
                tileLight = World3D.GetTileLight(lastX, lastY, floor, underground);
            }
            Color litC = LitColor(lq.Type, BaseTint(lq.Type, water, lastX, lastY), tileLight, lastX, lastY, lq.WarmZ2);
            Color c = Color.FromNonPremultiplied(litC.R, litC.G, litC.B, lq.Alpha);
            int v = q * 6;
            if (verts[v].Color != c)
            {
                verts[v].Color = c;
                verts[v + 1].Color = c;
                verts[v + 2].Color = c;
                verts[v + 3].Color = c;
                verts[v + 4].Color = c;
                verts[v + 5].Color = c;
            }
        }
    }

    // Flow-override column: per-z liquid from LiquidFlow3D.TryGet, grouping
    // consecutive z with matching (type, quantized fill, face mask).
    private static (Mesh Mesh, Color Tint, Color Side, Color Edge) FlowColors(int type, Color water, bool underground, int x, int y, ushort warmZ2)
    {
        Mesh mesh = type == LiquidID.Lava ? _molten : _clear;
        Color tileLight = type == LiquidID.Lava
            ? Color.White
            : World3D.GetTileLight(x, y, underground ? CaveLight3D.OldBlockFloor : 0.5f, underground);
        Color tint = LitColor(type, BaseTint(type, water, x, y), tileLight, x, y, warmZ2);
        tint.A = type switch
        {
            LiquidID.Lava => 199,
            LiquidID.Honey => 140,
            LiquidID.Shimmer => 122,
            _ => 107
        };
        Color side = tint;
        if (type == LiquidID.Water)
            side.A = 64;
        Color edge = side;
        edge.A = (byte)(side.A * 0.72f);
        return (mesh, tint, side, edge);
    }

    private static void RebuildFlowColumn(int x, int y, int zLimit, bool underground, Color water)
    {
        float bottom = -y - 1f;
        bool belowDry = y + 1 >= Main.maxTilesY
            || (Main.tile[x, y + 1].LiquidAmount == 0 && !SkyIsland3D.ColumnHasWater(x, y + 1) && !Beehive3D.ColumnHasHoney(x, y + 1) && !LiquidFlow3D.ColumnHasLiquid(x, y + 1));
        bool leftDry = x <= 0
            || (Main.tile[x - 1, y].LiquidAmount == 0 && !SkyIsland3D.ColumnHasWater(x - 1, y) && !Beehive3D.ColumnHasHoney(x - 1, y) && !LiquidFlow3D.ColumnHasLiquid(x - 1, y));
        bool rightDry = x + 1 >= Main.maxTilesX
            || (Main.tile[x + 1, y].LiquidAmount == 0 && !SkyIsland3D.ColumnHasWater(x + 1, y) && !Beehive3D.ColumnHasHoney(x + 1, y) && !LiquidFlow3D.ColumnHasLiquid(x + 1, y));
        bool aboveDry = y <= 0
            || (Main.tile[x, y - 1].LiquidAmount == 0 && !SkyIsland3D.ColumnHasWater(x, y - 1) && !Beehive3D.ColumnHasHoney(x, y - 1) && !LiquidFlow3D.ColumnHasLiquid(x, y - 1));
        Span<bool> open = _colSelf;
        ReadColumn(x, y, open, zLimit);
        Span<bool> aboveOpen = _colAbove;
        ReadColumn(x, y - 1, aboveOpen, zLimit);
        Span<bool> belowOpen = _colBelow;
        if (belowDry) ReadColumn(x, y + 1, belowOpen, zLimit);
        Span<bool> leftOpen = _colLeft;
        if (leftDry) ReadColumn(x - 1, y, leftOpen, zLimit);
        Span<bool> rightOpen = _colRight;
        if (rightDry) ReadColumn(x + 1, y, rightOpen, zLimit);

        int runStart = 0, prevMask = 0, prevType = -1;
        float prevFill = 0;
        for (int z = 0; z <= zLimit; z++)
        {
            int curType = -1, curMask = 0;
            float curFill = 0;
            if (z < zLimit && open[z] && LiquidFlow3D.TryGet(x, y, z, out int zt, out float zf))
            {
                curType = zt;
                curFill = zf;
                bool topZ = zf < 0.98f || aboveDry
                    || (y > 0 && Main.tile[x, y - 1].LiquidAmount / 255f < 0.98f);
                if (topZ || !aboveOpen[z]) curMask |= 1;
                if (belowDry && belowOpen[z]) curMask |= 2;
                if (leftDry && leftOpen[z]) curMask |= 4;
                if (rightDry && rightOpen[z]) curMask |= 8;
                if (z == 0 || z == zLimit - 1)
                {
                    ushort wz = underground ? (ushort)(1 + 2 * z + 1) : (ushort)0;
                    var (mesh, _, _, edge) = FlowColors(zt, water, underground, x, y, wz);
                    mesh.QuadLit(new Vector3(x, bottom, z == 0 ? 0 : zLimit), Vector3.UnitX, Vector3.UnitY * zf, edge, x, y, zt, edge.A, wz);
                }
            }
            if (curType == prevType && curMask == prevMask
                && (curType == -1 || (int)MathF.Round(curFill * 255f) == (int)MathF.Round(prevFill * 255f)))
                continue;
            if (prevType != -1)
            {
                ushort wz = underground ? (ushort)(1 + runStart + z) : (ushort)0;
                var (mesh, tint, side, _) = FlowColors(prevType, water, underground, x, y, wz);
                Vector3 p = new(x, bottom, runStart);
                Vector3 span = Vector3.UnitZ * (z - runStart);
                Vector3 rise = Vector3.UnitY * prevFill;
                if ((prevMask & 1) != 0) mesh.QuadLit(p + rise, Vector3.UnitX, span, tint, x, y, prevType, tint.A, wz);
                if ((prevMask & 2) != 0) mesh.QuadLit(p, Vector3.UnitX, span, side, x, y, prevType, side.A, wz);
                if ((prevMask & 4) != 0) mesh.QuadLit(p, span, rise, side, x, y, prevType, side.A, wz);
                if ((prevMask & 8) != 0) mesh.QuadLit(p + Vector3.UnitX, span, rise, side, x, y, prevType, side.A, wz);
            }
            runStart = z;
            prevType = curType;
            prevFill = curFill;
            prevMask = curMask;
        }
    }

    private static void RebuildHiveColumn(int x, int y, int zLimit, bool underground, Color water)
    {
        float bottom = -y - 1f;
        Span<bool> open = _colSelf;
        ReadColumn(x, y, open, zLimit);
        int runStart = 0, prevMask = 0, prevType = -1;
        float prevFill = 0;
        for (int z = 0; z <= zLimit; z++)
        {
            int curType = -1, curMask = 0;
            float curFill = 0;
            if (z < zLimit && open[z] && TryGetFill(x, y, z, out int zt, out float zf))
            {
                curType = zt;
                curFill = zf;
                if (zf < 0.98f || !TryGetFill(x, y - 1, z, out _, out float af) || af < 0.98f) curMask |= 1;
                if (!TryGetFill(x, y + 1, z, out _, out _) && !World3D.IsSolid(x, y + 1, z)) curMask |= 2;
                if (!TryGetFill(x - 1, y, z, out _, out _) && !World3D.IsSolid(x - 1, y, z)) curMask |= 4;
                if (!TryGetFill(x + 1, y, z, out _, out _) && !World3D.IsSolid(x + 1, y, z)) curMask |= 8;
                if (z == 0 || z == zLimit - 1)
                {
                    ushort wz = underground ? (ushort)(1 + 2 * z + 1) : (ushort)0;
                    var (mesh, _, _, edge) = FlowColors(zt, water, underground, x, y, wz);
                    mesh.QuadLit(new Vector3(x, bottom, z == 0 ? 0 : zLimit), Vector3.UnitX, Vector3.UnitY * zf, edge, x, y, zt, edge.A, wz);
                }
            }
            if (curType == prevType && curMask == prevMask
                && (curType == -1 || (int)MathF.Round(curFill * 255f) == (int)MathF.Round(prevFill * 255f)))
                continue;
            if (prevType != -1)
            {
                ushort wz = underground ? (ushort)(1 + runStart + z) : (ushort)0;
                var (mesh, tint, side, _) = FlowColors(prevType, water, underground, x, y, wz);
                Vector3 p = new(x, bottom, runStart);
                Vector3 span = Vector3.UnitZ * (z - runStart);
                Vector3 rise = Vector3.UnitY * prevFill;
                if ((prevMask & 1) != 0) mesh.QuadLit(p + rise, Vector3.UnitX, span, tint, x, y, prevType, tint.A, wz);
                if ((prevMask & 2) != 0) mesh.QuadLit(p, Vector3.UnitX, span, side, x, y, prevType, side.A, wz);
                if ((prevMask & 4) != 0) mesh.QuadLit(p, span, rise, side, x, y, prevType, side.A, wz);
                if ((prevMask & 8) != 0) mesh.QuadLit(p + Vector3.UnitX, span, rise, side, x, y, prevType, side.A, wz);
            }
            runStart = z;
            prevType = curType;
            prevFill = curFill;
            prevMask = curMask;
        }
    }

    private static void Rebuild(int cx, int cy, int depth, bool underground)
    {
        bool wasValid = valid;
        RefreshColumns(cx, cy, depth);
        centerX = cx;
        centerY = cy;
        cachedDepth = depth;
        cachedUnderground = underground;
        version = World3D.Version;
        lastScan = Main.GameUpdateCount;
        lastLiquidHash = _seenLiquidHash;
        valid = true;
        MeshPieces(all: !wasValid, fetched: false);
    }

    // Meshes only chunks that are new, clipped by the window edge, or touched by edits/flow,
    // batching column fetches once across all dirty chunks, then joins chunks in (gy, gx) order.
    private static void MeshPieces(bool all, bool fetched = false)
    {
        int left = Math.Max(0, centerX - LiquidRadiusX), top = Math.Max(0, centerY - LiquidRadiusY);
        int maxX = Math.Min(Main.maxTilesX - 1, centerX + LiquidRadiusX), maxY = Math.Min(Main.maxTilesY - 1, centerY + LiquidRadiusY);
        all |= LiquidFlow3D.AllChanged;
        if (!all)
            foreach (var (x, y) in LiquidFlow3D.Changed)
                DirtyTiles(x - 1, y - 1, x + 1, y + 1);
        LiquidFlow3D.ClearChanged();
        _flowVersion = LiquidFlow3D.Version;
        int lightVer = CaveLight3D.LiveVersion;
        cachedLightVersion = lightVer;
        _flowMeshed = Main.GameUpdateCount;
        if (left > maxX || top > maxY)
        {
            Clear.Clear();
            Molten.Clear();
            return;
        }

        if (!fetched)
            UpdateBoxFlags(left, top, maxX, maxY, cachedDepth);
        Color water = WaterColor(Main.LocalPlayer);
        int zLimit = Math.Min(cachedDepth, 128);
        int gx0 = left >> 4, gx1 = maxX >> 4, gy0 = top >> 4, gy1 = maxY >> 4;

        // Pass 1: find all stale chunks and batch-fetch their stale solidity columns once.
        _dirtyChunks.Clear();
        _fetchMinX = _fetchMinY = int.MaxValue;
        _fetchMaxX = _fetchMaxY = int.MinValue;
        for (int gy = gy0; gy <= gy1; gy++)
        {
            int row = (gy & (ChunksHigh - 1)) * ChunksWide;
            int cy0 = Math.Max(top, gy * ChunkSize);
            int cy1 = Math.Min(maxY, gy * ChunkSize + ChunkSize - 1);
            for (int gx = gx0; gx <= gx1; gx++)
            {
                int slot = row + (gx & (ChunksWide - 1));
                Chunk ch = _chunks[slot] ??= new Chunk();
                int cx0 = Math.Max(left, gx * ChunkSize);
                int cx1 = Math.Min(maxX, gx * ChunkSize + ChunkSize - 1);
                bool stale = all || ch.Dirty || ch.MeshEpoch != _meshEpoch || ch.Pass < _pass - 1
                    || ch.Gx != gx || ch.Gy != gy || ch.X0 != cx0 || ch.X1 != cx1 || ch.Y0 != cy0 || ch.Y1 != cy1
                    || ch.Depth != cachedDepth || ch.Underground != cachedUnderground
                    || (cachedUnderground && ch.LightVersion != lightVer);
                ch.Fresh = stale;
                if (stale)
                {
                    ch.Gx = gx; ch.Gy = gy; ch.X0 = cx0; ch.X1 = cx1; ch.Y0 = cy0; ch.Y1 = cy1;
                    ch.Depth = cachedDepth; ch.Underground = cachedUnderground;
                    ch.LightVersion = lightVer; ch.MeshEpoch = _meshEpoch;
                    ch.Dirty = false;
                    _dirtyChunks.Add(ch);
                    for (int x = cx0; x <= cx1; x++)
                    for (int y = cy0; y <= cy1; y++)
                        WantFor(x, y);
                }
                ch.Pass = _pass;
            }
        }
        if (_fetchMinX <= _fetchMaxX)
            FetchWanted(_fetchMinX, _fetchMinY, _fetchMaxX, _fetchMaxY, cachedDepth);

        // Pass 2: mesh only the dirty chunks, relight reused clear-liquid chunks in place,
        // and compose the window in deterministic (gy, gx) order.
        for (int i = 0; i < _dirtyChunks.Count; i++)
        {
            Chunk ch = _dirtyChunks[i];
            ch.Clear.Count = ch.Molten.Count = 0;
            (_clear, _molten) = (ch.Clear, ch.Molten);
            for (int y = ch.Y0; y <= ch.Y1; y++)
            for (int x = ch.X0; x <= ch.X1; x++)
                MeshColumn(x, y, cachedDepth, zLimit, cachedUnderground, water);
        }

        Clear.Clear();
        Molten.Clear();
        for (int gy = gy0; gy <= gy1; gy++)
        {
            int row = (gy & (ChunksHigh - 1)) * ChunksWide;
            for (int gx = gx0; gx <= gx1; gx++)
            {
                Chunk ch = _chunks[row + (gx & (ChunksWide - 1))];
                if (!ch.Fresh && ch.Clear.Count > 0)
                    RelightChunk(ch, water, cachedUnderground);
                Clear.Append(ch.Clear);
                Molten.Append(ch.Molten);
            }
        }
    }

    private static void MeshColumn(int x, int y, int depth, int zLimit, bool underground, Color water)
    {
        Tile t = Main.tile[x, y];
        if (t.LiquidAmount == 0 && !_boxFlow && !_boxSkyIslands && !_boxHives && !_boxOcean)
            return;
        bool island = _boxSkyIslands && SkyIsland3D.IsInsideIsland(x, y);
        bool skyWater = island && SkyIsland3D.ColumnHasWater(x, y);
        if (_boxFlow && LiquidFlow3D.ColumnHasOverride(x, y))
        {
            RebuildFlowColumn(x, y, zLimit, underground, water);
            return;
        }
        if (_boxHives && (Beehive3D.ColumnHasHoney(x, y) || (t.LiquidAmount > 0 && Beehive3D.IsInsideHive(x, y))))
        {
            RebuildHiveColumn(x, y, zLimit, underground, water);
            return;
        }
        if (t.LiquidAmount == 0 && !skyWater)
        {
            // Carved ocean dip: dry sand in 2D, open water in 3D at
            // the z bits unblocked from water 1..3 rows above.
            if (!InOceanBandFast(x, y) || !HasOceanWaterAbove(x, y, out int waterDy))
                return;
            ref Column selfCol = ref Slot(x, y);
            ulong innerLo = zLimit >= 64 ? ~1UL : ((1UL << Math.Max(1, zLimit - 1)) - 1UL) & ~1UL;
            ulong innerHi = zLimit <= 64 ? 0UL : zLimit >= 128 ? (~0UL >> 1) : ((1UL << (zLimit - 65)) - 1UL);
            ulong passLo = selfCol.Lo & innerLo, passHi = selfCol.Hi & innerHi;
            if ((passLo | passHi) == 0)
                return;
            ulong dipLo = 0, dipHi = 0;
            if (Relief3D.Shape == LandShape.Stretched || depth < 60)
            {
                for (int dy = 1; dy <= waterDy; dy++)
                {
                    ref Column ab = ref Slot(x, y - dy);
                    passLo &= ab.Lo;
                    passHi &= ab.Hi;
                }
                dipLo = passLo;
                dipHi = passHi;
            }
            else
            {
                for (int z = 1; z < zLimit - 1; z++)
                {
                    bool openZ = (((z < 64 ? passLo >> z : passHi >> (z - 64))) & 1UL) != 0;
                    if (openZ && TryGetOceanDipWater(x, y, z, out _))
                    {
                        if (z < 64) dipLo |= 1UL << z;
                        else dipHi |= 1UL << (z - 64);
                    }
                }
            }
            if ((dipLo | dipHi) == 0)
                return;
            int dipType = LiquidID.Water;
            float dipFill = 1f;
            Color light = World3D.GetTileLight(x, y, underground ? CaveLight3D.OldBlockFloor : 0.5f, underground);
            Color dipTint = LitColor(dipType, BaseTint(dipType, water, x, y), light, x, y, 0);
            dipTint.A = 107;
            Color dipSide = dipTint;
            dipSide.A = 64;
            Color dipEdge = dipSide;
            dipEdge.A = (byte)(dipSide.A * 0.72f);
            float dipBottom = -y - 1f;
            Vector3 dipRise = Vector3.UnitY * dipFill;
            bool dipBelowDry = y + 1 >= Main.maxTilesY || Main.tile[x, y + 1].LiquidAmount == 0;
            bool dipLeftDry = x <= 0 || Main.tile[x - 1, y].LiquidAmount == 0;
            bool dipRightDry = x + 1 >= Main.maxTilesX || Main.tile[x + 1, y].LiquidAmount == 0;
            Span<bool> dipAbove = _colAbove;
            ReadColumn(x, y - 1, dipAbove, zLimit);
            Span<bool> dipBelow = _colBelow;
            if (dipBelowDry)
                ReadColumn(x, y + 1, dipBelow, zLimit);
            Span<bool> dipLeft = _colLeft;
            if (dipLeftDry)
                ReadColumn(x - 1, y, dipLeft, zLimit);
            Span<bool> dipRight = _colRight;
            if (dipRightDry)
                ReadColumn(x + 1, y, dipRight, zLimit);
            int dipStart = 0, dipPrevious = 0;
            for (int z = 0; z <= zLimit; z++)
            {
                int mask = 0;
                if (z < zLimit && (((z < 64 ? dipLo >> z : dipHi >> (z - 64))) & 1UL) != 0)
                {
                    if (!dipAbove[z]) mask |= 1;
                    if (dipBelowDry && dipBelow[z]) mask |= 2;
                    if (dipLeftDry && dipLeft[z]) mask |= 4;
                    if (dipRightDry && dipRight[z]) mask |= 8;
                    if (z == 0 || z == zLimit - 1)
                        _clear.QuadLit(new Vector3(x, dipBottom, z == 0 ? 0 : zLimit),
                            Vector3.UnitX, dipRise, dipEdge, x, y, dipType, dipEdge.A);
                }
                if (mask == dipPrevious)
                    continue;
                Vector3 p = new(x, dipBottom, dipStart);
                Vector3 span = Vector3.UnitZ * (z - dipStart);
                if ((dipPrevious & 1) != 0) _clear.QuadLit(p + dipRise, Vector3.UnitX, span, dipTint, x, y, dipType, dipTint.A);
                if ((dipPrevious & 2) != 0) _clear.QuadLit(p, Vector3.UnitX, span, dipSide, x, y, dipType, dipSide.A);
                if ((dipPrevious & 4) != 0) _clear.QuadLit(p, span, dipRise, dipSide, x, y, dipType, dipSide.A);
                if ((dipPrevious & 8) != 0) _clear.QuadLit(p + Vector3.UnitX, span, dipRise, dipSide, x, y, dipType, dipSide.A);
                dipStart = z;
                dipPrevious = mask;
            }
            return;
        }
        int type = t.LiquidType;
        float fill = t.LiquidAmount / 255f;
        if (t.LiquidAmount == 0)
        {
            // Dry on HomeZ but wet off HomeZ: use the first wet layer.
            bool found = false;
            for (int z = 0; z < World3D.Depth; z++)
                if (SkyIsland3D.TryGetWater(x, y, z, out type, out fill)) { found = true; break; }
            if (!found) return;
        }

        Mesh mesh = type == LiquidID.Lava ? _molten : _clear;
        Color baseTint = BaseTint(type, water, x, y);
        Color tileLight = type == LiquidID.Lava
            ? Color.White
            : World3D.GetTileLight(x, y, underground ? CaveLight3D.OldBlockFloor : 0.5f, underground);
        bool warmZ = underground && type != LiquidID.Lava && CaveLight3D.AnyLiveLightNearColumn(x, y);
        byte topAlpha = type switch
        {
            LiquidID.Lava => 199,
            LiquidID.Honey => 140,
            LiquidID.Shimmer => 122,
            _ => 107
        };
        Color tint = LitColor(type, baseTint, tileLight, x, y, 0);
        tint.A = topAlpha;
        Color side = tint;
        if (type == LiquidID.Water)
            side.A = 64;
        Color edge = side;
        edge.A = (byte)(side.A * 0.72f);

        float bottom = -y - 1f;
        Vector3 rise = Vector3.UnitY * fill;
        bool top = fill < 0.98f;
        if (!top && (y <= 0 || Main.tile[x, y - 1].LiquidAmount == 0))
            top = true;
        else if (!top && Main.tile[x, y - 1].LiquidAmount / 255f < 0.98f)
            top = true;
        bool belowDry = y + 1 >= Main.maxTilesY || (Main.tile[x, y + 1].LiquidAmount == 0
            && (!_boxSkyIslands || !SkyIsland3D.ColumnHasWater(x, y + 1))
            && (!_boxHives || !Beehive3D.ColumnHasHoney(x, y + 1)));
        bool leftDry = x <= 0 || (Main.tile[x - 1, y].LiquidAmount == 0
            && (!_boxSkyIslands || !SkyIsland3D.ColumnHasWater(x - 1, y))
            && (!_boxHives || !Beehive3D.ColumnHasHoney(x - 1, y)));
        bool rightDry = x + 1 >= Main.maxTilesX || (Main.tile[x + 1, y].LiquidAmount == 0
            && (!_boxSkyIslands || !SkyIsland3D.ColumnHasWater(x + 1, y))
            && (!_boxHives || !Beehive3D.ColumnHasHoney(x + 1, y)));

        // Above column only matters when !top: the top face then appears
        // exactly where the tile above is solid. When top, mask bit 1 is
        // set unconditionally, so no above scan is needed at all.
        // World3D.Depth is clamped to 18..120, so 128 column slots suffice.
        Span<bool> aboveOpen = _colAbove;
        if (!top)
        {
            ulong allLo = zLimit >= 64 ? ~0UL : (1UL << zLimit) - 1UL;
            ulong allHi = zLimit <= 64 ? 0UL : zLimit >= 128 ? ~0UL : (1UL << (zLimit - 64)) - 1UL;
            bool aboveAllOpen = false;
            if (InWorld(x, y - 1))
            {
                ref Column ab = ref Slot(x, y - 1);
                aboveAllOpen = (ab.Lo & allLo) == allLo && (ab.Hi & allHi) == allHi;
            }
            if (!island && !belowDry && !leftDry && !rightDry && aboveAllOpen)
            {
                // Interior pool tile: mask is always 0, so only the
                // front/back edge quads at z=0 / z=depth-1 can appear.
                ref Column self = ref Slot(x, y);
                if ((self.Lo & 1UL) != 0)
                    mesh.QuadLit(new Vector3(x, bottom, 0), Vector3.UnitX, rise, edge, x, y, type, edge.A);
                if (depth > 1 && (((depth - 1 < 64 ? self.Lo >> (depth - 1) : self.Hi >> (depth - 65))) & 1UL) != 0)
                    mesh.QuadLit(new Vector3(x, bottom, depth), Vector3.UnitX, rise, edge, x, y, type, edge.A);
                return;
            }
            ReadColumn(x, y - 1, aboveOpen, zLimit);
        }

        Span<bool> open = _colSelf;
        ReadColumn(x, y, open, zLimit);
        Span<bool> belowOpen = _colBelow;
        if (belowDry)
            ReadColumn(x, y + 1, belowOpen, zLimit);
        Span<bool> leftOpen = _colLeft;
        if (leftDry)
            ReadColumn(x - 1, y, leftOpen, zLimit);
        Span<bool> rightOpen = _colRight;
        if (rightDry)
            ReadColumn(x + 1, y, rightOpen, zLimit);

        // Merge consecutive z with the same exposed-face mask into one
        // quad per face: one top / side quad per run, never one per slice,
        // and no face between two liquid voxels or two open voxels.
        int start = 0, previous = 0;
        for (int z = 0; z <= zLimit; z++)
        {
            int mask = 0;
            if (z < zLimit && open[z] && (!island || SkyIsland3D.TryGetWater(x, y, z, out _, out _)))
            {
                if (top || !aboveOpen[z]) mask |= 1;
                if (belowDry && belowOpen[z]) mask |= 2;
                if (leftDry && leftOpen[z]) mask |= 4;
                if (rightDry && rightOpen[z]) mask |= 8;
                if (z == 0 || z == zLimit - 1)
                    mesh.QuadLit(new Vector3(x, bottom, z == 0 ? 0 : zLimit), Vector3.UnitX, rise, edge, x, y, type, edge.A);
            }
            if (mask == previous && (!warmZ || previous == 0 || z - start < 4))
                continue;
            Vector3 p = new(x, bottom, start);
            Vector3 span = Vector3.UnitZ * (z - start);
            Color runTint = tint, runSide = side;
            ushort runWarmZ2 = warmZ && previous != 0 ? (ushort)(1 + start + z) : (ushort)0;
            if (runWarmZ2 != 0)
            {
                runTint = LitColor(type, baseTint, tileLight, x, y, runWarmZ2);
                runTint.A = topAlpha;
                runSide = runTint;
                if (type == LiquidID.Water)
                    runSide.A = 64;
            }
            if ((previous & 1) != 0) mesh.QuadLit(p + rise, Vector3.UnitX, span, runTint, x, y, type, runTint.A, runWarmZ2);
            if ((previous & 2) != 0) mesh.QuadLit(p, Vector3.UnitX, span, runSide, x, y, type, runSide.A, runWarmZ2);
            if ((previous & 4) != 0) mesh.QuadLit(p, span, rise, runSide, x, y, type, runSide.A, runWarmZ2);
            if ((previous & 8) != 0) mesh.QuadLit(p + Vector3.UnitX, span, rise, runSide, x, y, type, runSide.A, runWarmZ2);
            start = z;
            previous = mask;
        }
    }

    private static Texture2D MakeTexture(GraphicsDevice gd, bool lava, out Color[] pixels)
    {
        pixels = new Color[32 * 32];
        for (int y = 0; y < 32; y++)
        for (int x = 0; x < 32; x++)
        {
            float u = x * MathF.Tau / 32f;
            float v = y * MathF.Tau / 32f;
            float wave = MathF.Sin(3 * v + MathF.Sin(2 * u + v)) + 0.65f * MathF.Cos(2 * u - v)
                + 0.32f * MathF.Sin(4 * u + 2 * v);
            float ridge = MathF.Abs(wave);
            pixels[y * 32 + x] = lava
                ? ridge < 0.24f ? Color.White : ridge < 0.55f ? new Color(255, 184, 91) : new Color(222, 83, 37)
                : ridge < 0.13f ? Color.White : ridge < 0.27f ? new Color(218, 242, 255, 250)
                : wave > 0 ? new Color(167, 213, 246, 230) : new Color(180, 224, 255, 238);
        }
        for (int i = 0; i < pixels.Length; i++)
            pixels[i] = Color.FromNonPremultiplied(pixels[i].R, pixels[i].G, pixels[i].B, pixels[i].A);
        Texture2D texture = new(gd, 32, 32);
        texture.SetData(pixels);
        return texture;
    }

    public static void DrawWorldLiquids(GraphicsDevice gd, Matrix view, Matrix projection, Player3D player, bool underground, float fogStart, float fogEnd, Vector3 fogColor)
    {
        Prepare(player, underground);
        DrawPrepared(gd, view, projection, player, underground, fogStart, fogEnd, fogColor);
    }

    internal static (int Left, int Right) CommittedX =>
        (Math.Max(0, centerX - LiquidRadiusX), Math.Min(Main.maxTilesX, centerX + LiquidRadiusX + 1));
    internal static int CommittedY => centerY;

    internal static void Prepare(Player3D player, bool underground)
    {
        int x = (int)MathF.Floor(player.Position.X);
        int y = (int)MathF.Floor(-player.Position.Y);
        int depth = World3D.Depth;
        bool needRebuild = !valid || Math.Abs(x - centerX) >= 8 || Math.Abs(y - centerY) >= 8 ||
            depth != cachedDepth || underground != cachedUnderground;
        bool flowed = _flowVersion != LiquidFlow3D.Version;
        bool relit = underground && cachedLightVersion != CaveLight3D.LiveVersion;
        bool editedDirty = false;
        if (version != World3D.Version)
        {
            if (!needRebuild && _cacheVersion == version && ApplyOverrideEdits(out editedDirty))
            {
                version = World3D.Version;
                _cacheVersion = World3D.Version;
            }
            else if (flowed || EditsTouchLiquid(version))
                needRebuild = true;
            else
                version = World3D.Version;
        }
        if (needRebuild)
            Rebuild(x, y, depth, underground);
        else if (relit || editedDirty || flowed && Main.GameUpdateCount - _flowMeshed >= FlowTicks)
        {
            if (_cacheVersion != World3D.Version)
                Rebuild(x, y, depth, underground); // dug dry ground may lie where the water goes now
            else
                MeshPieces(all: relit);
        }
        else if (Main.GameUpdateCount - lastScan >= 90)
        {
            // 1.5s: cheap integer hash of LiquidAmount/Type only (zero
            // World3D.IsSolid calls). Rebuild only when liquid actually flowed.
            if (LiquidHash(centerX, centerY) != lastLiquidHash)
                Rebuild(x, y, depth, underground);
            else
                lastScan = Main.GameUpdateCount;
        }
    }

    internal static void DrawPrepared(GraphicsDevice gd, Matrix view, Matrix projection, Player3D player, bool underground, float fogStart, float fogEnd, Vector3 fogColor)
    {
        if (Clear.Count + Molten.Count == 0)
            return;

        if (effect == null || effect.IsDisposed || effect.GraphicsDevice != gd ||
            ripples == null || ripples.IsDisposed || magma == null || magma.IsDisposed)
        {
            ReleaseGraphics();
            effect = new BasicEffect(gd) { TextureEnabled = true, VertexColorEnabled = true, World = Matrix.Identity };
            ripples = MakeTexture(gd, false, out ripplePixels);
            magma = MakeTexture(gd, true, out magmaPixels);
        }

        BlendState blend = gd.BlendState;
        DepthStencilState depthState = gd.DepthStencilState;
        RasterizerState rasterizer = gd.RasterizerState;
        SamplerState sampler = gd.SamplerStates[0];
        Texture texture = gd.Textures[0];
        try
        {
            gd.BlendState = BlendState.AlphaBlend;
            gd.DepthStencilState = DepthStencilState.DepthRead;
            gd.RasterizerState = RasterizerState.CullNone;
            gd.SamplerStates[0] = SamplerState.PointWrap;
            effect.View = view;
            effect.Projection = projection;
            effect.FogEnabled = true;
            effect.FogStart = fogStart;
            effect.FogEnd = fogEnd;
            effect.FogColor = fogColor;
            float time = Main.GlobalTimeWrappedHourly;
            gd.Textures[0] = null; // SetData must not hit a bound texture
            Scroll(magma, magmaPixels, ref magmaScroll, time * 0.6f);
            Scroll(ripples, ripplePixels, ref rippleScroll, time);
            DrawMesh(gd, Molten, magma);
            DrawMesh(gd, Clear, ripples);
        }
        finally
        {
            gd.SetVertexBuffer(null);
            gd.Textures[0] = texture;
            gd.SamplerStates[0] = sampler;
            gd.RasterizerState = rasterizer;
            gd.DepthStencilState = depthState;
            gd.BlendState = blend;
        }
    }

    // Scrolls by whole texels: shifting the 32x32 texture samples exactly what
    // offsetting every vertex UV by n/32 did, without touching the vertices.
    private static void Scroll(Texture2D texture, Color[] pixels, ref int current, float time)
    {
        int sx = (int)(MathF.Floor(time * 3) % 32), sy = (int)(MathF.Floor(time * 2) % 32);
        int next = sy * 32 + sx;
        if (next == current)
            return;
        current = next;
        for (int y = 0; y < 32; y++)
        for (int x = 0; x < 32; x++)
            _shifted[y * 32 + x] = pixels[((y + sy) & 31) * 32 + ((x + sx) & 31)];
        texture.SetData(_shifted);
    }

    private static void DrawMesh(GraphicsDevice gd, Mesh mesh, Texture2D texture)
    {
        if (mesh.Count == 0)
            return;
        if (mesh.Buffer == null || mesh.Buffer.IsDisposed || mesh.Buffer.GraphicsDevice != gd ||
            mesh.Buffer.VertexCount < mesh.Count)
        {
            mesh.Buffer?.Dispose();
            mesh.Buffer = new DynamicVertexBuffer(gd, typeof(VertexPositionColorTexture),
                mesh.Vertices.Length, BufferUsage.WriteOnly);
            mesh.Dirty = true;
        }
        if (mesh.Dirty || mesh.Buffer.IsContentLost)
        {
            gd.SetVertexBuffer(null);
            mesh.Buffer.SetData(mesh.Vertices, 0, mesh.Count, SetDataOptions.Discard);
            mesh.Dirty = false;
        }
        gd.SetVertexBuffer(mesh.Buffer);
        effect.Texture = texture;
        foreach (EffectPass pass in effect.CurrentTechnique.Passes)
        {
            pass.Apply();
            for (int i = 0; i < mesh.Count; i += 60000)
                gd.DrawPrimitives(PrimitiveType.TriangleList, i, Math.Min(60000, mesh.Count - i) / 3);
        }
    }

    // Draw in the caller's active screen-space AlphaBlend batch, before the HUD.
    public static void DrawUnderwaterOverlay(SpriteBatch spriteBatch, Player3D player, Vector3 eye)
    {
        // FirstPerson3D watches the eye: hysteresis and a short fade instead of a cut at the surface.
        float wet = FirstPerson3D.Wet;
        if (wet <= 0f)
            return;
        int type = FirstPerson3D.LiquidType;

        Texture2D pixel = TextureAssets.MagicPixel.Value;
        int w = Main.screenWidth, h = Main.screenHeight;
        float time = Main.GlobalTimeWrappedHourly;
        Color tint = (type == LiquidID.Lava ? new Color(255, 74, 16) : Tint(type, FirstPerson3D.WaterColor())) * wet;
        spriteBatch.Draw(pixel, new Rectangle(0, 0, w, h), tint * 0.14f);
        int border = Math.Min(w, h) / 7;
        for (int i = 0; i < 8; i++)
        {
            int a = border * i / 8;
            int b = border * (i + 1) / 8;
            if (a == b) continue;
            float fade = 1f - i / 8f;
            Color glow = tint * (0.28f * fade * fade);
            spriteBatch.Draw(pixel, new Rectangle(a, a, w - 2 * a, b - a), glow);
            spriteBatch.Draw(pixel, new Rectangle(a, h - b, w - 2 * a, b - a), glow);
            spriteBatch.Draw(pixel, new Rectangle(a, b, b - a, h - 2 * b), glow);
            spriteBatch.Draw(pixel, new Rectangle(w - b, b, b - a, h - 2 * b), glow);
        }

        int unit = Math.Max(1, h / 480);
        Color highlight = Color.Lerp(tint, Color.White * wet, 0.72f);
        for (int i = 0; i < 12; i++)
        {
            float phase = i * 2.4f;
            int x = (int)(w * ((i * 0.618034f) % 1f) + 8 * unit * MathF.Sin(time + phase));
            int y = (int)(h * (1f - (i * 0.381966f + time * (0.045f + i % 5 * 0.009f)) % 1f));
            int size = unit * (2 + i % 3);
            Color bubble = highlight * (0.15f + 0.06f * MathF.Sin(phase + time));
            spriteBatch.Draw(pixel, new Rectangle(x, y, size, unit), bubble * 1.6f);
            spriteBatch.Draw(pixel, new Rectangle(x - unit, y + unit, unit, size), bubble);
            spriteBatch.Draw(pixel, new Rectangle(x + size, y + unit, unit, size), bubble);
            spriteBatch.Draw(pixel, new Rectangle(x, y + size + unit, size, unit), bubble);
        }
        for (int band = 0; band < 2; band++)
        for (int x = 0; x < w; x += 24 * unit)
        {
            float phase = x * 0.018f / unit + time * 0.9f + band * 2.2f;
            float strength = MathF.Max(0, MathF.Cos(phase * 0.57f + band));
            if (strength <= 0) continue;
            int y = (int)(h * (0.035f + band * 0.044f) + unit * (6 * MathF.Sin(phase) + 3 * MathF.Sin(phase * 1.7f)));
            spriteBatch.Draw(pixel, new Rectangle(x, y, 24 * unit, 2 * unit), highlight * (0.11f * strength));
        }
    }

    public static void Reset()
    {
        valid = wasWet = false;
        _flowVersion = -1;
        lastLiquidHash = 0;
        _pass += 2; // forget cached columns and the tile snapshot
        _meshEpoch++;
        _colX0 = 1; _colX1 = 0; _colY0 = 1; _colY1 = 0;
        _skyColumns = 0;
        Array.Clear(_columns);
        Clear.Clear();
        Molten.Clear();
    }

    private static void ReleaseGraphics()
    {
        effect?.Dispose();
        ripples?.Dispose();
        magma?.Dispose();
        Clear.Buffer?.Dispose();
        Molten.Buffer?.Dispose();
        Clear.Buffer = Molten.Buffer = null;
        rippleScroll = magmaScroll = 0;
        effect = null;
        ripples = magma = null;
    }

    public static void Dispose()
    {
        Reset();
        ReleaseGraphics();
        Clear.Vertices = Molten.Vertices = Array.Empty<VertexPositionColorTexture>();
        _voxels = Array.Empty<ushort>();
    }
}
