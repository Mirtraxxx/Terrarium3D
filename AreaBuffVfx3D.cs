using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.ID;
using Vertex = Microsoft.Xna.Framework.Graphics.VertexPositionColor;

namespace Terrarium3D;

// Preview options for area-buff range visualization. Off by default until the user picks one.
public enum BuffRangeStyle : byte
{
    Off = 0,
    GroundFootprint = 1, // Soft glowing border ring where the active range meets the floor
    FloatingMotes = 2    // Faint vertical glowing border edges + drifting motes in each buff's colour
}

/// <summary>
/// Live ambient effects for area-buff objects (campfire embers & smoke, heart lantern pulse &
/// floating hearts, star in a bottle sparkles, candle flames) plus two optional range indicators
/// driven directly by Hazards3D.GetObjectBuffBounds so shown range == counted range.
/// Behind internal switches defaulted to Off until the user chooses a style from previews.
/// </summary>
public static class AreaBuffVfx3D
{
    internal static BuffRangeStyle RangeStyle { get; set; } = BuffRangeStyle.Off;
    internal static bool LivelyObjects { get; set; } = false;
    internal static bool ForceShowRange { get; set; } = false;
    // Optional deterministic clock (seconds) for screenshots; < 0 uses Main.GlobalTimeWrappedHourly.
    internal static float TimeOverride { get; set; } = -1f;

    private readonly record struct BuffProp(int Tx, int Ty, float Z, int Type, int Kind, bool Lit);

    private const int KindCampfire = 1;
    private const int KindFireplace = 2;
    private const int KindHeartLantern = 3;
    private const int KindStarBottle = 4;
    private const int KindWaterCandle = 5;
    private const int KindPeaceCandle = 6;
    private const int KindShadowCandle = 7;
    private const int KindSunflower = 8;
    private const int KindCatBast = 9;
    private const int KindGnome = 10;
    private const int KindBanner = 11;

    private static BasicEffect _effect;
    private static int _cacheX = int.MinValue, _cacheY = int.MinValue, _cacheVersion = -1;
    private static readonly List<BuffProp> Nearby = new(64);
    private static readonly Vertex[] AlphaVerts = new Vertex[24576];
    private static readonly Vertex[] AddVerts = new Vertex[24576];
    private static int _alphaCount, _addCount;
    private static Vector3 _camRight, _camUp, _camFwd;

    private static float Now => TimeOverride >= 0f ? TimeOverride : Main.GlobalTimeWrappedHourly;

    private static Color KindColor(int kind) => kind switch
    {
        KindCampfire => new Color(255, 160, 62),
        KindFireplace => new Color(255, 138, 48),
        KindHeartLantern => new Color(255, 86, 128),
        KindStarBottle => new Color(138, 212, 255),
        KindWaterCandle => new Color(56, 138, 255),
        KindPeaceCandle => new Color(238, 92, 204),
        KindShadowCandle => new Color(96, 148, 166),
        KindSunflower => new Color(245, 224, 88),
        KindCatBast => new Color(224, 188, 118),
        KindGnome => new Color(138, 218, 118),
        KindBanner => new Color(96, 232, 186),
        _ => Color.White
    };

    private static int ClassifyTile(int type, int tx, int ty, int z, bool isHome)
    {
        switch (type)
        {
            case TileID.Campfire: return KindCampfire;
            case TileID.Fireplace: return KindFireplace;
            case TileID.WaterCandle: return KindWaterCandle;
            case TileID.PeaceCandle: return KindPeaceCandle;
            case TileID.ShadowCandle: return KindShadowCandle;
            case TileID.Sunflower: return KindSunflower;
            case TileID.CatBast: return KindCatBast;
            case TileID.GardenGnome: return KindGnome;
            case TileID.Banners: return KindBanner;
            case TileID.HangingLanterns:
                if (isHome)
                {
                    int fy = Main.tile[tx, ty].TileFrameY;
                    if (fy >= 324 && fy <= 358) return KindHeartLantern;
                    if (fy >= 252 && fy <= 286) return KindStarBottle;
                    return 0;
                }
                int item = Placing3D.PlacedItem(tx, ty, z);
                if (item == ItemID.HeartLantern) return KindHeartLantern;
                if (item == ItemID.StarinaBottle) return KindStarBottle;
                return 0;
            default:
                return 0;
        }
    }

    private static bool IsHoldingBuffItem(Player local)
    {
        Item held = local?.HeldItem;
        if (held == null || held.IsAir)
            return false;
        return held.createTile >= TileID.Dirt && Hazards3D.IsBuffPropTile(held.createTile);
    }

    private static bool IsTopLeftTile(int tx, int ty, ushort type)
    {
        Tile t = Main.tile[tx, ty];
        if (!t.HasTile || t.TileType != type)
            return false;
        var data = Terraria.ObjectData.TileObjectData.GetTileData(t);
        if (data == null || (data.Width <= 1 && data.Height <= 1))
            return true;
        return t.TileFrameX % data.CoordinateFullWidth == 0
            && t.TileFrameY % data.CoordinateFullHeight == 0;
    }

    private static void GatherNearby(Vector3 eye)
    {
        int bx = (int)MathF.Floor(eye.X), by = (int)MathF.Floor(-eye.Y);
        int rx = Math.Max(48, Main.buffScanAreaWidth / 2 + 16);
        int ry = Math.Max(44, Main.buffScanAreaHeight / 2 + 16);
        if (_cacheVersion == World3D.Version && Math.Abs(bx - _cacheX) < 4 && Math.Abs(by - _cacheY) < 4)
            return;
        _cacheVersion = World3D.Version;
        _cacheX = bx;
        _cacheY = by;

        Nearby.Clear();
        int x0 = Math.Max(0, bx - rx), x1 = Math.Min(Main.maxTilesX - 1, bx + rx);
        int y0 = Math.Max(0, by - ry), y1 = Math.Min(Main.maxTilesY - 1, by + ry);

        for (int tx = x0; tx <= x1; tx++)
        for (int ty = y0; ty <= y1; ty++)
        {
            Tile t = Main.tile[tx, ty];
            if (!t.HasTile || !Hazards3D.IsBuffPropTile(t.TileType))
                continue;
            if (!IsTopLeftTile(tx, ty, t.TileType))
                continue;
            int kind = ClassifyTile(t.TileType, tx, ty, World3D.HomeOf(tx, ty), isHome: true);
            if (kind == 0)
                continue;
            float pz = World3D.GetPropZ(tx, ty, t.TileType);
            Nearby.Add(new BuffProp(tx, ty, pz, t.TileType, kind, Hazards3D.IsHomeTileBuffActive(tx, ty, t)));
        }

        IReadOnlyList<(int Tx, int Ty, int Z, int Type)> offHome = Hazards3D.GetCachedBuffProps();
        for (int i = 0; i < offHome.Count; i++)
        {
            var (tx, ty, z, type) = offHome[i];
            if (tx < x0 || tx > x1 || ty < y0 || ty > y1)
                continue;
            if (z == World3D.HomeOf(tx, ty) && Main.tile[tx, ty].HasTile && Main.tile[tx, ty].TileType == type)
                continue;
            int kind = ClassifyTile(type, tx, ty, z, isHome: false);
            if (kind == 0)
                continue;
            float pz = z + 0.5f;
            bool lit = !Hazards3D.IsToggleableBuffProp(type) || Hazards3D.IsOffHomePropLit(tx, ty, z);
            Nearby.Add(new BuffProp(tx, ty, pz, type, kind, lit));
        }
    }

    private static bool IsLookingAt(Vector3 eye, Vector3 fwd, in BuffProp prop, out float dist)
    {
        Vector3 center = PropCenter(prop);
        Vector3 delta = center - eye;
        dist = delta.Length();
        if (dist > 16f || dist < 0.01f)
            return false;
        return Vector3.Dot(delta / dist, fwd) > 0.94f;
    }

    private static Vector3 PropCenter(in BuffProp p) => p.Kind switch
    {
        KindCampfire or KindFireplace => new Vector3(p.Tx + 1.5f, -(p.Ty + 1.0f), p.Z),
        KindHeartLantern or KindStarBottle => new Vector3(p.Tx + 0.5f, -(p.Ty + 1.0f), p.Z),
        _ => new Vector3(p.Tx + 0.5f, -(p.Ty + 0.5f), p.Z)
    };

    private static float PropFloorY(in BuffProp p) => p.Kind switch
    {
        KindCampfire or KindFireplace => -(p.Ty + 2f),
        KindHeartLantern or KindStarBottle => -(p.Ty + 2f),
        _ => -(p.Ty + 1f)
    };

    internal static void Draw(GraphicsDevice gd, Matrix view, Matrix projection, Player3D player,
        Vector3 eye, Vector3 forward, Player local)
    {
        BuffRangeStyle style = RangeStyle;
        bool lively = LivelyObjects;
        if (style == BuffRangeStyle.Off && !lively)
            return;
        if (gd == null || player == null)
            return;

        GatherNearby(eye);
        if (Nearby.Count == 0)
            return;

        Matrix invView = Matrix.Invert(view);
        _camRight = invView.Right;
        _camUp = invView.Up;
        _camFwd = forward;
        _alphaCount = 0;
        _addCount = 0;

        float t = Now;
        bool holding = IsHoldingBuffItem(local);
        bool showAllRanges = ForceShowRange || holding;
        const float lifeDistSq = 44f * 44f;

        for (int i = 0; i < Nearby.Count; i++)
        {
            BuffProp prop = Nearby[i];
            if (!prop.Lit)
                continue;

            if (lively && Vector3.DistanceSquared(PropCenter(prop), eye) <= lifeDistSq)
                EmitPropLife(prop, t);

            if (style != BuffRangeStyle.Off)
            {
                bool showThis = showAllRanges || IsLookingAt(eye, forward, prop, out _);
                if (showThis)
                {
                    if (style == BuffRangeStyle.GroundFootprint)
                        EmitGroundFootprint(prop, player.Position.Y, t);
                    else if (style == BuffRangeStyle.FloatingMotes)
                        EmitFloatingMotes(prop, player.Position.Y, t);
                }
            }
        }

        if (_alphaCount == 0 && _addCount == 0)
            return;

        if (_effect == null || _effect.IsDisposed || _effect.GraphicsDevice != gd)
        {
            _effect?.Dispose();
            _effect = new BasicEffect(gd) { VertexColorEnabled = true, LightingEnabled = false, TextureEnabled = false };
        }
        _effect.World = Matrix.Identity;
        _effect.View = view;
        _effect.Projection = projection;
        _effect.FogEnabled = false;

        var savedBlend = gd.BlendState;
        var savedDepth = gd.DepthStencilState;
        var savedRaster = gd.RasterizerState;
        try
        {
            gd.DepthStencilState = DepthStencilState.DepthRead;
            gd.RasterizerState = RasterizerState.CullNone;

            if (_alphaCount >= 3)
            {
                gd.BlendState = BlendState.NonPremultiplied;
                foreach (EffectPass pass in _effect.CurrentTechnique.Passes)
                {
                    pass.Apply();
                    gd.DrawUserPrimitives(PrimitiveType.TriangleList, AlphaVerts, 0, _alphaCount / 3);
                }
            }
            if (_addCount >= 3)
            {
                gd.BlendState = BlendState.Additive;
                foreach (EffectPass pass in _effect.CurrentTechnique.Passes)
                {
                    pass.Apply();
                    gd.DrawUserPrimitives(PrimitiveType.TriangleList, AddVerts, 0, _addCount / 3);
                }
            }
        }
        finally
        {
            gd.BlendState = savedBlend;
            gd.DepthStencilState = savedDepth;
            gd.RasterizerState = savedRaster;
        }
    }

    internal static void InvalidateCache()
    {
        _cacheVersion = -1;
        Nearby.Clear();
    }

    internal static void Dispose()
    {
        _effect?.Dispose();
        _effect = null;
        InvalidateCache();
    }

    // ------------------------------------------------------------------
    // Low-level quad emitters (zero heap allocation)
    // ------------------------------------------------------------------

    private static void AddTri(bool add, Vector3 a, Vector3 b, Vector3 c, Color ca, Color cb, Color cc)
    {
        if (add)
        {
            if (_addCount + 3 > AddVerts.Length) return;
            AddVerts[_addCount++] = new Vertex(a, ca);
            AddVerts[_addCount++] = new Vertex(b, cb);
            AddVerts[_addCount++] = new Vertex(c, cc);
        }
        else
        {
            if (_alphaCount + 3 > AlphaVerts.Length) return;
            AlphaVerts[_alphaCount++] = new Vertex(a, ca);
            AlphaVerts[_alphaCount++] = new Vertex(b, cb);
            AlphaVerts[_alphaCount++] = new Vertex(c, cc);
        }
    }

    private static void AddQuad(bool add, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color col)
    {
        AddTri(add, a, b, c, col, col, col);
        AddTri(add, a, c, d, col, col, col);
    }

    private static void AddQuadGrad(bool add, Vector3 a, Vector3 b, Vector3 c, Vector3 d,
        Color ca, Color cb, Color cc, Color cd)
    {
        AddTri(add, a, b, c, ca, cb, cc);
        AddTri(add, a, c, d, ca, cc, cd);
    }

    private static void AddBillboard(bool add, Vector3 center, float halfW, float halfH, Color col)
    {
        Vector3 r = _camRight * halfW;
        Vector3 u = _camUp * halfH;
        AddQuad(add, center - r - u, center + r - u, center + r + u, center - r + u, col);
    }

    private static void AddGlowDisc(Vector3 center, float radius, Color inner, Color outer, int segs = 20)
    {
        for (int i = 0; i < segs; i++)
        {
            float a0 = MathHelper.TwoPi * i / segs;
            float a1 = MathHelper.TwoPi * (i + 1) / segs;
            Vector3 p0 = center + new Vector3(MathF.Cos(a0) * radius, 0f, MathF.Sin(a0) * radius);
            Vector3 p1 = center + new Vector3(MathF.Cos(a1) * radius, 0f, MathF.Sin(a1) * radius);
            AddTri(true, center, p0, p1, inner, outer, outer);
        }
    }

    private static void AddSoftHaloBillboard(Vector3 center, float radius, Color inner, Color outer, int segs = 14)
    {
        for (int i = 0; i < segs; i++)
        {
            float a0 = MathHelper.TwoPi * i / segs;
            float a1 = MathHelper.TwoPi * (i + 1) / segs;
            Vector3 p0 = center + _camRight * (MathF.Cos(a0) * radius) + _camUp * (MathF.Sin(a0) * radius);
            Vector3 p1 = center + _camRight * (MathF.Cos(a1) * radius) + _camUp * (MathF.Sin(a1) * radius);
            AddTri(true, center, p0, p1, inner, outer, outer);
        }
    }

    private static void AddHeartBillboard(Vector3 center, float size, Color color)
    {
        // Compact 2-lobe heart shape facing camera.
        Vector3 r = _camRight * size;
        Vector3 u = _camUp * size;
        Vector3 bot = center - u * 0.95f;
        Vector3 mid = center + u * 0.25f;
        Vector3 leftLobe = center - r * 0.55f + u * 0.45f;
        Vector3 rightLobe = center + r * 0.55f + u * 0.45f;
        Vector3 leftWing = center - r * 0.95f + u * 0.05f;
        Vector3 rightWing = center + r * 0.95f + u * 0.05f;
        Vector3 leftTop = center - r * 0.45f + u * 0.85f;
        Vector3 rightTop = center + r * 0.45f + u * 0.85f;

        AddTri(true, bot, leftWing, mid, color, color, color);
        AddTri(true, bot, mid, rightWing, color, color, color);
        AddTri(true, leftWing, leftTop, mid, color, color, color);
        AddTri(true, mid, rightTop, rightWing, color, color, color);
        AddTri(true, leftWing, leftLobe, leftTop, color, color, color);
        AddTri(true, rightWing, rightTop, rightLobe, color, color, color);
    }

    private static void AddStarSparkle(Vector3 center, float size, Color core, Color tip)
    {
        // Crisp 4-point star sparkle.
        Vector3 rx = _camRight * size, ry = _camUp * (size * 0.22f);
        Vector3 ux = _camRight * (size * 0.22f), uy = _camUp * size;
        AddTri(true, center + rx, center + ry, center - ry, tip, core, core);
        AddTri(true, center - rx, center - ry, center + ry, tip, core, core);
        AddTri(true, center + uy, center + ux, center - ux, tip, core, core);
        AddTri(true, center - uy, center - ux, center + ux, tip, core, core);
    }

    private static float Hash(int seed, int k)
    {
        unchecked
        {
            uint h = (uint)(seed * 73856093 ^ k * 19349663);
            h = (h ^ (h >> 13)) * 1274126177u;
            return (h & 0x00FFFFFF) / 16777216f;
        }
    }

    // ------------------------------------------------------------------
    // Livelier objects (matching vanilla dust, light and animation)
    // ------------------------------------------------------------------

    private static void EmitPropLife(in BuffProp p, float t)
    {
        int seed = p.Tx * 397 ^ p.Ty * 97 ^ (int)MathF.Floor(p.Z) * 19;
        float phase = Hash(seed, 1) * MathHelper.TwoPi;
        switch (p.Kind)
        {
            case KindCampfire:
            {
                Vector3 basePos = new(p.Tx + 1.5f, -(p.Ty + 1.65f), p.Z);
                float flicker = 0.88f + 0.12f * MathF.Sin(t * 14f + phase) * MathF.Cos(t * 7.3f + phase);

                // Warm ground glow under logs.
                AddGlowDisc(new Vector3(basePos.X, -(p.Ty + 1.94f), basePos.Z),
                    3.1f * flicker, new Color(255, 130, 35, 95), new Color(255, 80, 10, 0));

                // Soft flickering fire aura around the existing flame blocks.
                AddSoftHaloBillboard(basePos + Vector3.Up * 0.55f, 1.45f * flicker,
                    new Color(255, 145, 40, 105), new Color(255, 70, 10, 0));

                // Rising flames positioned slightly around/above the blocky flame core so they stay visible.
                Vector3 flameTop = new(basePos.X, -(p.Ty + 1.05f), p.Z);
                for (int i = 0; i < 5; i++)
                {
                    float ox = (i - 2f) * 0.24f + MathF.Sin(t * 9f + phase + i * 1.7f) * 0.08f;
                    float oz = (i % 2 == 0 ? -0.44f : 0.44f) + (Hash(seed, 10 + i) - 0.5f) * 0.14f;
                    float h = (0.50f + 0.22f * Hash(seed, 20 + i)) * (0.85f + 0.22f * MathF.Sin(t * 12f + i * 2.1f + phase));
                    Vector3 fBase = flameTop + new Vector3(ox, -0.15f, oz);
                    Vector3 fTip = fBase + new Vector3(MathF.Sin(t * 7f + i) * 0.14f, h, 0f);
                    Vector3 side = _camRight * 0.20f;
                    AddTri(true, fBase - side, fBase + side, fTip,
                        new Color(255, 118, 22, 165), new Color(255, 118, 22, 165), new Color(255, 225, 90, 0));
                    Vector3 innerSide = _camRight * 0.10f;
                    AddTri(true, fBase - innerSide, fBase + innerSide, fTip * 0.72f + fBase * 0.28f,
                        new Color(255, 240, 150, 185), new Color(255, 240, 150, 185), new Color(255, 255, 210, 0));
                }

                // Rising embers (warm bright sparks curling upward clear of the solid block).
                for (int i = 0; i < 11; i++)
                {
                    float age = (t * 0.72f + Hash(seed, 30 + i)) % 1f;
                    float driftX = MathF.Sin(age * 6f + i * 2.3f + phase) * 0.50f + (Hash(seed, 40 + i) - 0.5f) * 1.05f;
                    float driftZ = (Hash(seed, 50 + i) - 0.5f) * 0.95f;
                    Vector3 ep = basePos + new Vector3(driftX, 0.55f + age * 2.9f, driftZ);
                    byte a = (byte)(245 * (1f - age) * MathF.Min(1f, age * 5f));
                    Color col = i % 2 == 0 ? new Color((byte)255, (byte)215, (byte)105, a) : new Color((byte)255, (byte)130, (byte)36, a);
                    AddBillboard(true, ep, 0.06f + 0.025f * (1f - age), 0.06f + 0.025f * (1f - age), col);
                }

                // Soft rising smoke puffs (vanilla dust 31).
                for (int i = 0; i < 5; i++)
                {
                    float age = (t * 0.30f + Hash(seed, 60 + i)) % 1f;
                    float driftX = MathF.Sin(age * 4f + i * 1.9f + phase) * 0.35f + age * 0.30f;
                    float driftZ = (Hash(seed, 70 + i) - 0.5f) * 0.45f;
                    Vector3 sp = basePos + new Vector3(driftX, 1.5f + age * 3.0f, driftZ);
                    float sz = 0.24f + age * 0.36f;
                    byte a = (byte)(78 * (1f - age) * MathF.Min(1f, age * 4f));
                    AddBillboard(false, sp, sz, sz, new Color((byte)115, (byte)108, (byte)104, a));
                }
                break;
            }
            case KindFireplace:
            {
                Vector3 basePos = new(p.Tx + 1.5f, -(p.Ty + 1.5f), p.Z);
                float flicker = 0.9f + 0.1f * MathF.Sin(t * 13f + phase);
                AddSoftHaloBillboard(basePos + Vector3.Up * 0.25f, 1.6f * flicker,
                    new Color(255, 130, 35, 95), new Color(255, 70, 10, 0));
                for (int i = 0; i < 6; i++)
                {
                    float age = (t * 0.85f + Hash(seed, 80 + i)) % 1f;
                    Vector3 ep = basePos + new Vector3((Hash(seed, 90 + i) - 0.5f) * 1.1f, age * 1.7f, (Hash(seed, 100 + i) - 0.5f) * 0.4f);
                    byte a = (byte)(220 * (1f - age));
                    AddBillboard(true, ep, 0.05f, 0.05f, new Color((byte)255, (byte)165, (byte)60, a));
                }
                break;
            }
            case KindHeartLantern:
            {
                // Vanilla TileLightScanner case 42/9: warm pinkish-red pulsing glow.
                Vector3 center = new(p.Tx + 0.5f, -(p.Ty + 1.15f), p.Z);
                float pulse = 0.82f + 0.18f * MathF.Sin(t * 2.8f + phase);
                AddSoftHaloBillboard(center, 1.65f * pulse,
                    new Color(255, 68, 118, (byte)(125 * pulse)), new Color(220, 20, 70, 0));
                AddSoftHaloBillboard(center, 0.72f * pulse,
                    new Color(255, 175, 195, (byte)(145 * pulse)), new Color(255, 70, 110, 0));

                // Soft pulsing mini-hearts orbiting around the lantern body (kept clear of ceiling beam).
                for (int i = 0; i < 5; i++)
                {
                    float age = (t * 0.38f + Hash(seed, 110 + i)) % 1f;
                    float ang = Hash(seed, 120 + i) * MathHelper.TwoPi + age * 1.4f + t * 0.25f;
                    float rad = 0.62f + age * 0.42f;
                    Vector3 hp = center + new Vector3(MathF.Cos(ang) * rad, -0.55f + age * 1.15f, MathF.Sin(ang) * rad);
                    byte a = (byte)(235 * (1f - age) * MathF.Min(1f, age * 4f));
                    AddHeartBillboard(hp, 0.16f + 0.04f * MathF.Sin(t * 4f + i), new Color((byte)255, (byte)92, (byte)138, a));
                }
                break;
            }
            case KindStarBottle:
            {
                // Vanilla TileLightScanner case 42/7 + dust 58 (Magic Mirror/Mana sparkle) + gore 16/17.
                Vector3 center = new(p.Tx + 0.5f, -(p.Ty + 1.15f), p.Z);
                float pulse = 0.85f + 0.15f * MathF.Sin(t * 3.4f + phase);
                AddSoftHaloBillboard(center, 1.55f * pulse,
                    new Color(120, 195, 255, (byte)(118 * pulse)), new Color(60, 110, 230, 0));
                AddSoftHaloBillboard(center, 0.65f * pulse,
                    new Color(235, 245, 255, (byte)(140 * pulse)), new Color(130, 200, 255, 0));

                // Twinkling blue-white 4-point star sparkles drifting around the bottle (clear of ceiling beam).
                for (int i = 0; i < 6; i++)
                {
                    float age = (t * 0.44f + Hash(seed, 130 + i)) % 1f;
                    float ang = Hash(seed, 140 + i) * MathHelper.TwoPi + t * 0.55f;
                    float rad = 0.58f + age * 0.45f;
                    Vector3 sp = center + new Vector3(MathF.Cos(ang) * rad, -0.50f + age * 1.15f, MathF.Sin(ang) * rad);
                    float twinkle = 0.65f + 0.35f * MathF.Sin(t * 10f + i * 2.7f + phase);
                    byte a = (byte)(245 * (1f - age) * MathF.Min(1f, age * 4f) * twinkle);
                    AddStarSparkle(sp, 0.18f + 0.08f * twinkle,
                        new Color((byte)235, (byte)248, (byte)255, a), new Color((byte)110, (byte)195, (byte)255, (byte)(a / 3)));
                }
                break;
            }
            case KindWaterCandle:
            case KindPeaceCandle:
            case KindShadowCandle:
            {
                Vector3 tip = new(p.Tx + 0.5f, -(p.Ty + 0.2f), p.Z);
                Color col = KindColor(p.Kind);
                float flicker = 0.85f + 0.15f * MathF.Sin(t * 11f + phase);
                AddSoftHaloBillboard(tip, 0.85f * flicker,
                    new Color(col.R, col.G, col.B, (byte)115), new Color(col.R, col.G, col.B, (byte)0));
                for (int i = 0; i < 4; i++)
                {
                    float age = (t * 0.7f + Hash(seed, 150 + i)) % 1f;
                    Vector3 wp = tip + new Vector3(MathF.Sin(age * 6f + i) * 0.12f, age * 1.15f, (Hash(seed, 160 + i) - 0.5f) * 0.14f);
                    byte a = (byte)(200 * (1f - age));
                    AddBillboard(true, wp, 0.045f, 0.07f, new Color(col.R, col.G, col.B, a));
                }
                break;
            }
            case KindSunflower:
            case KindCatBast:
            case KindGnome:
            case KindBanner:
            {
                // Very quiet ambient speck matching each buff's colour so non-flame props feel alive without clutter.
                Vector3 center = PropCenter(p);
                Color col = KindColor(p.Kind);
                for (int i = 0; i < 3; i++)
                {
                    float age = (t * 0.28f + Hash(seed, 170 + i)) % 1f;
                    float ang = Hash(seed, 180 + i) * MathHelper.TwoPi + t * 0.2f;
                    float rad = 0.35f + age * 0.35f;
                    Vector3 mp = center + new Vector3(MathF.Cos(ang) * rad, -0.2f + age * 0.9f, MathF.Sin(ang) * rad);
                    byte a = (byte)(145 * (1f - age) * MathF.Min(1f, age * 4f));
                    AddBillboard(true, mp, 0.055f, 0.055f, new Color(col.R, col.G, col.B, a));
                }
                break;
            }
        }
    }

    // ------------------------------------------------------------------
    // Range Option 1: Quiet soft ground border ring
    // ------------------------------------------------------------------

    private static void EmitGroundFootprint(in BuffProp prop, float playerY, float t)
    {
        Hazards3D.GetObjectBuffBounds(prop.Tx, prop.Ty, prop.Z, out Vector3 bMin, out Vector3 bMax);
        Color col = KindColor(prop.Kind);
        float y = MathF.Min(PropFloorY(prop), playerY) + 0.06f;
        float pulse = 0.88f + 0.12f * MathF.Sin(t * 1.8f + prop.Tx * 0.2f);
        byte edgeA = (byte)(96 * pulse);
        byte coreA = (byte)(128 * pulse);
        float ribbon = 1.45f;

        Color edgeCol = new(col.R, col.G, col.B, edgeA);
        Color coreCol = new(col.R, col.G, col.B, coreA);
        Color zeroCol = new(col.R, col.G, col.B, (byte)0);

        // Subtle floor halo directly beneath the object so the player sees where the buff comes from.
        Vector3 objBase = new(PropCenter(prop).X, y + 0.005f, prop.Z);
        AddGlowDisc(objBase, 2.2f * pulse, new Color(col.R, col.G, col.B, (byte)(46 * pulse)), zeroCol, 20);

        // Exact bMin..bMax border perimeter ribbon fading gently inward (non-premultiplied so overlapping buffs stay calm).
        AddQuadGrad(false,
            new(bMin.X, y, bMin.Z), new(bMax.X, y, bMin.Z),
            new(bMax.X, y, bMin.Z + ribbon), new(bMin.X, y, bMin.Z + ribbon),
            edgeCol, edgeCol, zeroCol, zeroCol);
        AddQuadGrad(false,
            new(bMin.X, y, bMax.Z), new(bMax.X, y, bMax.Z),
            new(bMax.X, y, bMax.Z - ribbon), new(bMin.X, y, bMax.Z - ribbon),
            edgeCol, edgeCol, zeroCol, zeroCol);
        AddQuadGrad(false,
            new(bMin.X, y, bMin.Z), new(bMin.X, y, bMax.Z),
            new(bMin.X + ribbon, y, bMax.Z), new(bMin.X + ribbon, y, bMin.Z),
            edgeCol, edgeCol, zeroCol, zeroCol);
        AddQuadGrad(false,
            new(bMax.X, y, bMin.Z), new(bMax.X, y, bMax.Z),
            new(bMax.X - ribbon, y, bMax.Z), new(bMax.X - ribbon, y, bMin.Z),
            edgeCol, edgeCol, zeroCol, zeroCol);

        // Quiet thin hairline directly on the exact counted border (non-premultiplied, readable without neon glare).
        float line = 0.11f;
        float ly = y + 0.008f;
        AddQuad(false, new(bMin.X, ly, bMin.Z), new(bMax.X, ly, bMin.Z),
            new(bMax.X, ly, bMin.Z + line), new(bMin.X, ly, bMin.Z + line), coreCol);
        AddQuad(false, new(bMin.X, ly, bMax.Z - line), new(bMax.X, ly, bMax.Z - line),
            new(bMax.X, ly, bMax.Z), new(bMin.X, ly, bMax.Z), coreCol);
        AddQuad(false, new(bMin.X, ly, bMin.Z), new(bMin.X + line, ly, bMin.Z),
            new(bMin.X + line, ly, bMax.Z), new(bMin.X, ly, bMax.Z), coreCol);
        AddQuad(false, new(bMax.X - line, ly, bMin.Z), new(bMax.X, ly, bMin.Z),
            new(bMax.X, ly, bMax.Z), new(bMax.X - line, ly, bMax.Z), coreCol);
    }

    // ------------------------------------------------------------------
    // Range Option 2: Quiet edge-only drifting motes + whisper-thin base fade
    // ------------------------------------------------------------------

    private static void EmitFloatingMotes(in BuffProp prop, float playerY, float t)
    {
        Hazards3D.GetObjectBuffBounds(prop.Tx, prop.Ty, prop.Z, out Vector3 bMin, out Vector3 bMax);
        Color col = KindColor(prop.Kind);
        float y = MathF.Min(PropFloorY(prop), playerY) + 0.05f;
        float wallH = 0.85f;
        Color botCol = new(col.R, col.G, col.B, (byte)46);
        Color topCol = new(col.R, col.G, col.B, (byte)0);

        // Whisper-thin upward-fading edge shimmer along the exact active border (never blocks fights).
        void EdgeWall(Vector3 a, Vector3 b) =>
            AddQuadGrad(false, a, b, b + Vector3.Up * wallH, a + Vector3.Up * wallH,
                botCol, botCol, topCol, topCol);

        EdgeWall(new(bMin.X, y, bMin.Z), new(bMax.X, y, bMin.Z));
        EdgeWall(new(bMin.X, y, bMax.Z), new(bMax.X, y, bMax.Z));
        EdgeWall(new(bMin.X, y, bMin.Z), new(bMin.X, y, bMax.Z));
        EdgeWall(new(bMax.X, y, bMin.Z), new(bMax.X, y, bMax.Z));

        // Gentle drifting motes strictly along the 4 exact border edges (keeping the fight space clean).
        int seed = prop.Tx * 73 ^ prop.Ty * 31 ^ (int)MathF.Floor(prop.Z) * 13;
        float spanX = bMax.X - bMin.X;
        float spanZ = bMax.Z - bMin.Z;
        for (int i = 0; i < 48; i++)
        {
            float age = (t * 0.22f + Hash(seed, 200 + i)) % 1f;
            float u = Hash(seed, 230 + i);
            int side = i & 3;
            Vector3 mp = side switch
            {
                0 => new(bMin.X + u * spanX, y + 0.12f + age * 1.65f, bMin.Z),
                1 => new(bMin.X + u * spanX, y + 0.12f + age * 1.65f, bMax.Z),
                2 => new(bMin.X, y + 0.12f + age * 1.65f, bMin.Z + u * spanZ),
                _ => new(bMax.X, y + 0.12f + age * 1.65f, bMin.Z + u * spanZ),
            };
            float twinkle = 0.72f + 0.28f * MathF.Sin(t * 4.5f + i * 1.9f);
            byte a = (byte)(210 * (1f - age) * MathF.Min(1f, age * 4f) * twinkle);
            AddStarSparkle(mp, 0.23f, new Color(col.R, col.G, col.B, a), new Color(col.R, col.G, col.B, (byte)(a / 3)));
        }
    }
}
