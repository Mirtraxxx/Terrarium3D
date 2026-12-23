using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.Audio;
using Terraria.GameContent;
using Terraria.ID;

namespace Terrarium3D;

public static class Liquid3D
{
    private sealed class Mesh
    {
        public VertexPositionColorTexture[] Vertices = Array.Empty<VertexPositionColorTexture>();
        public int Count;
        private Vector2 scroll;

        public void Clear()
        {
            Count = 0;
            scroll = Vector2.Zero;
        }

        public void Quad(Vector3 origin, Vector3 across, Vector3 up, Color color)
        {
            if (Count + 6 > Vertices.Length)
                Array.Resize(ref Vertices, Math.Max(1536, Vertices.Length * 2));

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

        public void Scroll(float time)
        {
            Vector2 next = new(MathF.Floor(time * 3) % 32, MathF.Floor(time * 2) % 32);
            next /= 32f;
            if (next == scroll)
                return;
            for (int i = 0; i < Count; i++)
                Vertices[i].TextureCoordinate += next - scroll;
            scroll = next;
        }
    }

    private static readonly Mesh Clear = new();
    private static readonly Mesh Molten = new();
    private static readonly bool[] _colSelf = new bool[128];
    private static readonly bool[] _colAbove = new bool[128];
    private static readonly bool[] _colBelow = new bool[128];
    private static readonly bool[] _colLeft = new bool[128];
    private static readonly bool[] _colRight = new bool[128];
    private static BasicEffect effect;
    private static Texture2D ripples, magma;
    private static int centerX, centerY, version, cachedDepth;
    private static ulong lastScan, lastLiquidHash;
    private static bool valid, wasWet, cachedDiorama, cachedUnderground;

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

    public static bool IsPointSubmerged(Vector3 worldPos, out int liquidType)
    {
        int x = (int)MathF.Floor(worldPos.X);
        int y = (int)MathF.Floor(-worldPos.Y);
        int z = (int)MathF.Floor(worldPos.Z);
        return TryGetLiquidAt(x, y, out liquidType, out float fill)
            && worldPos.Y <= -y - 1f + fill && !World3D.IsSolid(x, y, z);
    }

    public static bool IsPlayerInLiquid(Player3D player, out int liquidType)
    {
        Vector3 p = player.Position;
        const float r = Player3D.HalfWidth - 0.001f;
        for (int y = (int)MathF.Floor(-p.Y - 0.001f); y >= MathF.Floor(-p.Y - Player3D.Height + 0.001f); y--)
        for (int x = (int)MathF.Floor(p.X - r); x <= MathF.Floor(p.X + r); x++)
        {
            if (!TryGetLiquidAt(x, y, out liquidType, out float fill) || p.Y >= -y - 1f + fill)
                continue;
            for (int z = (int)MathF.Floor(p.Z - r); z <= MathF.Floor(p.Z + r); z++)
                if (!World3D.IsSolid(x, y, z))
                    return true;
        }
        liquidType = LiquidID.Water;
        return false;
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
        if (!wet || type == LiquidID.Lava)
            return;

        dt = Math.Clamp(dt, 0f, 0.05f);
        ref float speed = ref player.Velocity.Y;
        if (speed < -3f)
            speed = MathHelper.Lerp(speed, -3f, 1f - MathF.Exp(-16f * dt));
        if (jumpHeld && speed < 6.8f)
            speed = Math.Min(6.8f, speed + 65f * dt);
    }

    private static Color WaterColor(Player player)
    {
        if (player.ZoneBeach) return new Color(37, 232, 226);
        if (player.ZoneSnow) return new Color(145, 224, 255);
        if (player.ZoneJungle) return new Color(46, 214, 156);
        if (player.ZoneCorrupt) return new Color(149, 111, 250);
        if (player.ZoneCrimson) return new Color(235, 76, 103);
        return new Color(58, 181, 255);
    }

    private static Color Tint(int type, Color water) => type switch
    {
        LiquidID.Lava => new Color(255, 155, 40),
        LiquidID.Honey => new Color(255, 188, 53),
        LiquidID.Shimmer => new Color(197, 180, 255),
        _ => water
    };

    private static ulong LiquidHash(int cx, int cy)
    {
        ulong hash = 0;
        for (int y = Math.Max(0, cy - 30); y <= Math.Min(Main.maxTilesY - 1, cy + 30); y++)
        for (int x = Math.Max(0, cx - 56); x <= Math.Min(Main.maxTilesX - 1, cx + 56); x++)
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

    private static bool HasLiquidNear(int tx, int ty)
    {
        for (int dy = -2; dy <= 2; dy++)
        for (int dx = -2; dx <= 2; dx++)
        {
            int nx = tx + dx, ny = ty + dy;
            if (nx < 0 || nx >= Main.maxTilesX || ny < 0 || ny >= Main.maxTilesY)
                continue;
            if (Main.tile[nx, ny].LiquidAmount > 0)
                return true;
        }
        return false;
    }

    private static void Rebuild(int cx, int cy, int depth, bool diorama, bool underground)
    {
        int zLimit = Math.Min(depth, 128);
        Clear.Clear();
        Molten.Clear();
        Color water = WaterColor(Main.LocalPlayer);
        ulong hash = 0;
        for (int y = Math.Max(0, cy - 30); y <= Math.Min(Main.maxTilesY - 1, cy + 30); y++)
        for (int x = Math.Max(0, cx - 56); x <= Math.Min(Main.maxTilesX - 1, cx + 56); x++)
        {
            Tile t = Main.tile[x, y];
            if (t.LiquidAmount == 0)
                continue;
            int type = t.LiquidType;
            float fill = t.LiquidAmount / 255f;
            unchecked
            {
                hash = (hash * 1099511628211UL) ^ (ulong)((uint)(x * 7349 + y * 9173 + type * 256 + t.LiquidAmount + 1));
            }

            Mesh mesh = type == LiquidID.Lava ? Molten : Clear;
            Color tint = Tint(type, water);
            if (type == LiquidID.Shimmer)
                tint = Color.Lerp(tint, new Color(98, 242, 255), 0.45f + 0.4f * MathF.Sin(x * 0.8f + y));
            if (type != LiquidID.Lava)
            {
                Color light = World3D.GetTileLight(x, y, underground ? 0.32f : 0.5f);
                tint = new Color(tint.ToVector3() * light.ToVector3());
            }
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
            edge.A = (byte)(side.A * (diorama ? 0.48f : 0.72f));

            float bottom = -y - 1f;
            Vector3 rise = Vector3.UnitY * fill;
            bool top = fill < 0.98f;
            if (!top && (y <= 0 || Main.tile[x, y - 1].LiquidAmount == 0))
                top = true;
            else if (!top && Main.tile[x, y - 1].LiquidAmount / 255f < 0.98f)
                top = true;
            bool belowDry = y + 1 >= Main.maxTilesY || Main.tile[x, y + 1].LiquidAmount == 0;
            bool leftDry = x <= 0 || Main.tile[x - 1, y].LiquidAmount == 0;
            bool rightDry = x + 1 >= Main.maxTilesX || Main.tile[x + 1, y].LiquidAmount == 0;

            // Above column only matters when !top: the top face then appears
            // exactly where the tile above is solid. When top, mask bit 1 is
            // set unconditionally, so no above scan is needed at all.
            // World3D.Depth is clamped to 18..120, so 128 column slots suffice.
            Span<bool> aboveOpen = _colAbove;
            bool aboveAllOpen = true;
            if (!top)
            {
                for (int z = 0; z < zLimit; z++)
                {
                    aboveOpen[z] = !World3D.IsSolid(x, y - 1, z);
                    if (!aboveOpen[z])
                        aboveAllOpen = false;
                }
                if (!belowDry && !leftDry && !rightDry && aboveAllOpen)
                {
                    // Interior pool tile: mask is always 0, so only the
                    // front/back edge quads at z=0 / z=depth-1 can appear.
                    // Skips the whole self-column scan for most pool tiles.
                    if (!World3D.IsSolid(x, y, 0))
                        mesh.Quad(new Vector3(x, bottom, 0), Vector3.UnitX, rise, edge);
                    if (depth > 1 && !World3D.IsSolid(x, y, depth - 1))
                        mesh.Quad(new Vector3(x, bottom, depth), Vector3.UnitX, rise, edge);
                    continue;
                }
            }

            Span<bool> open = _colSelf;
            for (int z = 0; z < zLimit; z++)
                open[z] = !World3D.IsSolid(x, y, z);
            Span<bool> belowOpen = _colBelow;
            if (belowDry)
                for (int z = 0; z < zLimit; z++)
                    belowOpen[z] = !World3D.IsSolid(x, y + 1, z);
            Span<bool> leftOpen = _colLeft;
            if (leftDry)
                for (int z = 0; z < zLimit; z++)
                    leftOpen[z] = !World3D.IsSolid(x - 1, y, z);
            Span<bool> rightOpen = _colRight;
            if (rightDry)
                for (int z = 0; z < zLimit; z++)
                    rightOpen[z] = !World3D.IsSolid(x + 1, y, z);

            // Merge consecutive z with the same exposed-face mask into one
            // quad per face: one top / side quad per run, never one per slice,
            // and no face between two liquid voxels or two open voxels.
            int start = 0, previous = 0;
            for (int z = 0; z <= zLimit; z++)
            {
                int mask = 0;
                if (z < zLimit && open[z])
                {
                    if (top || !aboveOpen[z]) mask |= 1;
                    if (belowDry && belowOpen[z]) mask |= 2;
                    if (leftDry && leftOpen[z]) mask |= 4;
                    if (rightDry && rightOpen[z]) mask |= 8;
                    if (z == 0 || z == zLimit - 1)
                        mesh.Quad(new Vector3(x, bottom, z == 0 ? 0 : zLimit), Vector3.UnitX, rise, edge);
                }
                if (mask == previous)
                    continue;
                Vector3 p = new(x, bottom, start);
                Vector3 span = Vector3.UnitZ * (z - start);
                if ((previous & 1) != 0) mesh.Quad(p + rise, Vector3.UnitX, span, tint);
                if ((previous & 2) != 0) mesh.Quad(p, Vector3.UnitX, span, side);
                if ((previous & 4) != 0) mesh.Quad(p, span, rise, side);
                if ((previous & 8) != 0) mesh.Quad(p + Vector3.UnitX, span, rise, side);
                start = z;
                previous = mask;
            }
        }
        centerX = cx;
        centerY = cy;
        cachedDepth = depth;
        cachedDiorama = diorama;
        cachedUnderground = underground;
        version = World3D.Version;
        lastScan = Main.GameUpdateCount;
        lastLiquidHash = hash;
        valid = true;
    }

    private static Texture2D MakeTexture(GraphicsDevice gd, bool lava)
    {
        Color[] pixels = new Color[32 * 32];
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
        Texture2D texture = new(gd, 32, 32);
        texture.SetData(pixels);
        return texture;
    }

    public static void DrawWorldLiquids(GraphicsDevice gd, Matrix view, Matrix projection, Player3D player, bool diorama, bool underground)
    {
        int x = (int)MathF.Floor(player.Position.X);
        int y = (int)MathF.Floor(-player.Position.Y);
        int depth = World3D.Depth;
        bool needRebuild = !valid || Math.Abs(x - centerX) >= 8 || Math.Abs(y - centerY) >= 8 ||
            depth != cachedDepth || diorama != cachedDiorama || underground != cachedUnderground;
        if (version != World3D.Version)
        {
            if (World3D.LastEditSingleTile && !HasLiquidNear(World3D.LastEditTx, World3D.LastEditTy))
                version = World3D.Version;
            else
                needRebuild = true;
        }
        if (needRebuild)
            Rebuild(x, y, depth, diorama, underground);
        else if (Main.GameUpdateCount - lastScan >= 90)
        {
            // 1.5s: cheap integer hash of LiquidAmount/Type only (zero
            // World3D.IsSolid calls). Rebuild only when liquid actually flowed.
            if (LiquidHash(centerX, centerY) != lastLiquidHash)
                Rebuild(x, y, depth, diorama, underground);
            else
                lastScan = Main.GameUpdateCount;
        }
        if (Clear.Count + Molten.Count == 0)
            return;

        if (effect == null || effect.IsDisposed || effect.GraphicsDevice != gd ||
            ripples == null || ripples.IsDisposed || magma == null || magma.IsDisposed)
        {
            ReleaseGraphics();
            effect = new BasicEffect(gd) { TextureEnabled = true, VertexColorEnabled = true, World = Matrix.Identity };
            ripples = MakeTexture(gd, false);
            magma = MakeTexture(gd, true);
        }

        BlendState blend = gd.BlendState;
        DepthStencilState depthState = gd.DepthStencilState;
        RasterizerState rasterizer = gd.RasterizerState;
        SamplerState sampler = gd.SamplerStates[0];
        Texture texture = gd.Textures[0];
        try
        {
            gd.BlendState = BlendState.NonPremultiplied;
            gd.DepthStencilState = DepthStencilState.DepthRead;
            gd.RasterizerState = RasterizerState.CullNone;
            gd.SamplerStates[0] = SamplerState.PointWrap;
            effect.View = view;
            effect.Projection = projection;
            float time = Main.GlobalTimeWrappedHourly;
            DrawMesh(gd, Molten, magma, time * 0.6f);
            DrawMesh(gd, Clear, ripples, time);
        }
        finally
        {
            gd.Textures[0] = texture;
            gd.SamplerStates[0] = sampler;
            gd.RasterizerState = rasterizer;
            gd.DepthStencilState = depthState;
            gd.BlendState = blend;
        }
    }

    private static void DrawMesh(GraphicsDevice gd, Mesh mesh, Texture2D texture, float time)
    {
        if (mesh.Count == 0)
            return;
        mesh.Scroll(time);
        effect.Texture = texture;
        foreach (EffectPass pass in effect.CurrentTechnique.Passes)
        {
            pass.Apply();
            for (int i = 0; i < mesh.Count; i += 60000)
                gd.DrawUserPrimitives(PrimitiveType.TriangleList, mesh.Vertices, i, Math.Min(60000, mesh.Count - i) / 3);
        }
    }

    // Draw in the caller's active screen-space AlphaBlend batch, before the HUD.
    public static void DrawUnderwaterOverlay(SpriteBatch spriteBatch, Player3D player, Vector3 eye)
    {
        if (!IsPointSubmerged(eye, out int type))
            return;

        Texture2D pixel = TextureAssets.MagicPixel.Value;
        int w = Main.screenWidth, h = Main.screenHeight;
        float time = Main.GlobalTimeWrappedHourly;
        Color tint = type == LiquidID.Lava ? new Color(255, 74, 16) : Tint(type, WaterColor(Main.LocalPlayer));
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
        Color highlight = Color.Lerp(tint, Color.White, 0.72f);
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
        lastLiquidHash = 0;
        Clear.Clear();
        Molten.Clear();
    }

    private static void ReleaseGraphics()
    {
        effect?.Dispose();
        ripples?.Dispose();
        magma?.Dispose();
        effect = null;
        ripples = magma = null;
    }

    public static void Dispose()
    {
        Reset();
        ReleaseGraphics();
        Clear.Vertices = Molten.Vertices = Array.Empty<VertexPositionColorTexture>();
    }
}
