using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace Terrarium3D;

// Underground lighting math and live settings for caves:
// - TorchStrength (1..3, default 2): 1 = old 10-tile quadratic falloff and raw vanilla 2D light;
//   higher values stretch both vanilla light sources (placed, held, natural) and 3D warm lights
//   across all three axes with a smooth falloff.
// - CaveBrightness (0..1, default 0.5): 0 = old near-black cave floor and black fog;
//   higher values raise unlit stone/walls/water/entities to a unified dim readable tone
//   and push/tint cave fog to match.
public static class CaveLight3D
{
    public const float OldTorchStrength = 1f;
    public const float DefaultTorchStrength = 2f;
    public const float MaxTorchStrength = 3f;

    public const float OldCaveBrightness = 0f;
    public const float DefaultCaveBrightness = 0.5f;
    public const float MaxCaveBrightness = 1f;

    internal const float OldBlockFloor = 0.03f;
    internal const float OldWallFloor = 0.02f;

    private static float _torchStrength = DefaultTorchStrength;
    private static float _caveBrightness = DefaultCaveBrightness;
    private static bool _hasOverride;
    private static int _settingsVersion = 1;

    // Live 3D light state published once per frame by Renderer3D for entities, water, waterfalls,
    // mounts, minecarts, hooks, and the first-person held item.
    private static bool _liveHolding;
    private static Vector3 _liveOrigin;
    private static IReadOnlyList<Vector3> _livePlaced = Array.Empty<Vector3>();
    private static VoxelLight3D.LightField _liveHeldField;
    private static VoxelLight3D.LightField _livePlacedField;
    private static bool _hasLiveHeld;
    private static bool _hasLivePlaced;
    private static int _liveVersion = 1;
    private static int _lastPlacedHash;

    public static float TorchStrength
    {
        get
        {
            SyncFromConfig();
            return _torchStrength;
        }
    }

    public static float CaveBrightness
    {
        get
        {
            SyncFromConfig();
            return _caveBrightness;
        }
    }

    internal static int SettingsVersion
    {
        get
        {
            SyncFromConfig();
            return _settingsVersion;
        }
    }

    // Increments whenever settings OR live underground 3D lights change meaningfully.
    internal static int LiveVersion
    {
        get
        {
            SyncFromConfig();
            return _liveVersion;
        }
    }

    internal static bool HasLiveLights => _liveHolding || (_livePlaced != null && _livePlaced.Count > 0);

    // Synchronizes from TerrariumConfig unless an explicit override (tests/tools) is active.
    internal static void SyncFromConfig()
    {
        if (_hasOverride)
            return;
        TerrariumConfig cfg = TerrariumConfig.Instance;
        if (cfg == null)
            return;
        SetValues(cfg.TorchStrength, cfg.CaveBrightness);
    }

    // Called from TerrariumConfig.OnChanged() so changes apply on the very next frame.
    internal static void Apply(float torchStrength, float caveBrightness)
    {
        _hasOverride = false;
        SetValues(torchStrength, caveBrightness);
    }

    // Used by headless tests and the render tool to test specific presets directly.
    internal static void SetOverride(float torchStrength, float caveBrightness)
    {
        _hasOverride = true;
        SetValues(torchStrength, caveBrightness);
    }

    internal static void ClearOverride()
    {
        _hasOverride = false;
        SetValues(DefaultTorchStrength, DefaultCaveBrightness);
        SyncFromConfig();
    }

    private static void SetValues(float torchStrength, float caveBrightness)
    {
        float ts = Math.Clamp(torchStrength, OldTorchStrength, MaxTorchStrength);
        float cb = Math.Clamp(caveBrightness, OldCaveBrightness, MaxCaveBrightness);
        if (MathF.Abs(ts - _torchStrength) < 1e-4f && MathF.Abs(cb - _caveBrightness) < 1e-4f)
            return;
        _torchStrength = ts;
        _caveBrightness = cb;
        _settingsVersion++;
        _liveVersion++;
    }

    internal static void SetLiveLights(bool holdingLight, Vector3 lightOrigin, IReadOnlyList<Vector3> placedLights)
    {
        int hash = placedLights?.Count ?? 0;
        if (placedLights != null)
        {
            for (int i = 0; i < placedLights.Count; i++)
            {
                Vector3 p = placedLights[i];
                hash = unchecked(hash * 397 ^ (int)MathF.Floor(p.X) * 73856093 ^ (int)MathF.Floor(p.Y) * 19349663 ^ (int)MathF.Floor(p.Z) * 83492791);
            }
        }
        bool changed = holdingLight != _liveHolding
            || (holdingLight && Vector3.DistanceSquared(lightOrigin, _liveOrigin) >= 12.25f)
            || hash != _lastPlacedHash;
        _liveHolding = holdingLight;
        _liveOrigin = lightOrigin;
        _livePlaced = placedLights ?? Array.Empty<Vector3>();
        _lastPlacedHash = hash;
        if (changed)
            _liveVersion++;
    }

    internal static void SetLiveHeldField(VoxelLight3D.LightField field)
    {
        bool changed = !ReferenceEquals(_liveHeldField, field) || !_hasLiveHeld;
        _liveHeldField = field;
        _hasLiveHeld = true;
        if (changed)
            _liveVersion++;
    }

    internal static void SetLivePlacedField(VoxelLight3D.LightField field)
    {
        bool changed = !ReferenceEquals(_livePlacedField, field) || !_hasLivePlaced;
        _livePlacedField = field;
        _hasLivePlaced = true;
        if (changed)
            _liveVersion++;
    }

    internal static void ResetLiveFields()
    {
        _liveHeldField = null;
        _livePlacedField = null;
        _hasLiveHeld = false;
        _hasLivePlaced = false;
        _liveVersion++;
    }

    // Normalized 0..1 torch strength (0 = Old, 0.5 = Default, 1 = Strongest).
    private static float TorchT(float torchStrength)
        => Math.Clamp((torchStrength - OldTorchStrength) * 0.5f, 0f, 1f);

    // 3D Warm() light radius in tiles (10 at Old, 26 at Default, 42 at Strongest).
    internal static float WarmRadius => WarmRadiusFor(TorchStrength);

    internal static float WarmRadiusFor(float torchStrength)
        => 10f + 32f * TorchT(torchStrength);

    // Ambient unlit cave tone in linear 0..1 RGB.
    // Old (0): neutral 0.03; Default (0.5): dim cool slate ~0.20; Strongest (1.0): ~0.38.
    internal static Vector3 CaveAmbientColor => CaveAmbientFor(CaveBrightness);

    internal static Vector3 CaveAmbientFor(float caveBrightness)
    {
        float b = Math.Clamp(caveBrightness, 0f, 1f);
        if (b <= 0f)
            return new Vector3(OldBlockFloor);
        float level = OldBlockFloor + b * (0.33f + 0.02f * b); // 0.03 -> 0.20 -> 0.38
        float tintMix = MathF.Min(1f, b * 2f);
        Vector3 cool = Vector3.Lerp(Vector3.One, new Vector3(0.90f, 0.95f, 1.08f), tintMix);
        return cool * level;
    }

    // Applies cave light boost and ambient brightness floor to vanilla Lighting.GetColor(tx, ty).
    // Preserves hue of colored torches, glowing mushrooms, lava, heart crystals, and spells.
    // Smooth toe at vanilla's 0.0185 LightMap cutoff avoids any hard ring or 8-bit banding.
    internal static Color ApplyUndergroundLight(Color vanillaLight, float minBrightness = OldBlockFloor)
    {
        SyncFromConfig();
        float r = vanillaLight.R * (1f / 255f);
        float g = vanillaLight.G * (1f / 255f);
        float b = vanillaLight.B * (1f / 255f);
        float lum = MathF.Max(r, MathF.Max(g, b));

        float t = TorchT(_torchStrength);
        if (t > 0f && lum > 0.018f)
        {
            // Rational shoulder boost: finite derivative at cutoff (zero banding),
            // stretches vanilla's 0.91^d air decay smoothly across wide & tall 3D halls.
            float k = t * (3.5f + 4.0f * t); // 0 at Old, 2.75 at Default, 7.5 at Strongest
            float u = Math.Clamp((lum - 0.018f) * (1f / 0.982f), 0f, 1f);
            float boosted = (1f + k) * u / (1f + k * u);
            float scale = boosted / lum;
            r = MathF.Min(1f, r * scale);
            g = MathF.Min(1f, g * scale);
            b = MathF.Min(1f, b * scale);
            lum = MathF.Min(1f, boosted);
        }

        if (_caveBrightness <= 0f)
        {
            byte floor = (byte)Math.Clamp(minBrightness * 255f, 0f, 255f);
            byte cr = (byte)Math.Clamp(MathF.Round(r * 255f), 0f, 255f);
            byte cg = (byte)Math.Clamp(MathF.Round(g * 255f), 0f, 255f);
            byte cb = (byte)Math.Clamp(MathF.Round(b * 255f), 0f, 255f);
            return new Color(Math.Max(cr, floor), Math.Max(cg, floor), Math.Max(cb, floor), vanillaLight.A);
        }

        Vector3 ambient = CaveAmbientFor(_caveBrightness);
        float shadow = 1f - lum;
        r = MathF.Min(1f, r + ambient.X * shadow);
        g = MathF.Min(1f, g + ambient.Y * shadow);
        b = MathF.Min(1f, b + ambient.Z * shadow);
        if (minBrightness > OldBlockFloor)
        {
            // Respect high visibility floors (e.g. 0.6f for bosses).
            r = MathF.Max(r, minBrightness);
            g = MathF.Max(g, minBrightness);
            b = MathF.Max(b, minBrightness);
        }
        return new Color(r, g, b, vanillaLight.A * (1f / 255f));
    }

    // Precomputed constants for zero-allocation hot-loop 3D point lighting in BuildVoxels.
    internal readonly struct WarmParams
    {
        public readonly float Radius;
        public readonly float RadiusSq;
        public readonly float InvRadius;
        public readonly float CurveBoost;
        public readonly bool LegacyAdditive;
        public readonly Vector3 HeldTint;
        public readonly Vector3 PlacedTint;
        public readonly Vector3 Ambient;

        public WarmParams(float torchStrength, float caveBrightness)
        {
            float t = TorchT(torchStrength);
            Radius = 10f + 32f * t;
            RadiusSq = Radius * Radius;
            InvRadius = 1f / Radius;
            LegacyAdditive = t <= 0f;
            // Blends from old quadratic u^2 (at t=0) to smooth u^2*(2.6 - 1.6*u) by Default (t=0.5).
            CurveBoost = 1.6f * MathF.Min(1f, t * 2f);
            HeldTint = new Vector3(1f, 195f / 255f, 115f / 255f) * (1f + 0.05f * t);
            Vector3 oldPlaced = new Vector3(1f, 140f / 255f, 60f / 255f) * 0.85f;
            Vector3 warmPlaced = new Vector3(1f, 196f / 255f, 112f / 255f) * (0.98f + 0.06f * t);
            PlacedTint = Vector3.Lerp(oldPlaced, warmPlaced, MathF.Min(1f, t * 2f));
            Ambient = CaveAmbientFor(caveBrightness);
        }
    }

    internal static WarmParams CurrentWarm => new(TorchStrength, CaveBrightness);

    // 3D spherical light from held portable lights and placed 3D torches/campfires/candles.
    // At Old (TorchStrength == 1), preserves exact legacy additive falloff.
    // Above Old, uses component-wise max (like vanilla LightMap) over ambient shadow so
    // overlapping 2D+3D light keeps warm golden torch color instead of clamping to flat white.
    internal static Color Warm(Color shade, float wx, float wy, float wz,
        bool holdingLight, Vector3 lightOrigin, IReadOnlyList<Vector3> placedLights, in WarmParams p)
    {
        if (!holdingLight && (placedLights == null || placedLights.Count == 0))
            return shade;
        Vector3 total = shade.ToVector3();
        if (p.LegacyAdditive)
        {
            if (holdingLight)
            {
                float dx = lightOrigin.X - wx, dy = lightOrigin.Y - wy, dz = lightOrigin.Z - wz;
                float d2 = dx * dx + dy * dy + dz * dz;
                if (d2 < p.RadiusSq)
                {
                    float u = 1f - MathF.Sqrt(d2) * p.InvRadius;
                    total += p.HeldTint * (u * u);
                }
            }
            if (placedLights != null)
            {
                for (int i = 0; i < placedLights.Count; i++)
                {
                    Vector3 light = placedLights[i];
                    float dx = light.X - wx, dy = light.Y - wy, dz = light.Z - wz;
                    float d2 = dx * dx + dy * dy + dz * dz;
                    if (d2 >= p.RadiusSq)
                        continue;
                    float u = 1f - MathF.Sqrt(d2) * p.InvRadius;
                    total += p.PlacedTint * (u * u);
                }
            }
            return new Color(total.X, total.Y, total.Z, shade.A * (1f / 255f));
        }

        Vector3 warm = Vector3.Zero;
        if (holdingLight)
        {
            float dx = lightOrigin.X - wx, dy = lightOrigin.Y - wy, dz = lightOrigin.Z - wz;
            float d2 = dx * dx + dy * dy + dz * dz;
            if (d2 < p.RadiusSq)
            {
                float u = 1f - MathF.Sqrt(d2) * p.InvRadius;
                float w = u * u * (1f + p.CurveBoost * (1f - u));
                warm = Vector3.Max(warm, p.HeldTint * w);
            }
        }
        if (placedLights != null)
        {
            for (int i = 0; i < placedLights.Count; i++)
            {
                Vector3 light = placedLights[i];
                float dx = light.X - wx, dy = light.Y - wy, dz = light.Z - wz;
                float d2 = dx * dx + dy * dy + dz * dz;
                if (d2 >= p.RadiusSq)
                    continue;
                float u = 1f - MathF.Sqrt(d2) * p.InvRadius;
                float w = u * u * (1f + p.CurveBoost * (1f - u));
                warm = Vector3.Max(warm, p.PlacedTint * w);
            }
        }
        float warmLum = MathF.Max(warm.X, MathF.Max(warm.Y, warm.Z));
        if (warmLum > 0f)
        {
            // Blend smoothly over ambient cave tone, then max with vanilla 2D lighting.
            Vector3 lifted = warm + p.Ambient * MathF.Max(0f, 1f - warmLum);
            total = Vector3.Max(total, lifted);
        }
        return new Color(total.X, total.Y, total.Z, shade.A * (1f / 255f));
    }

    internal static Color WarmLive(Color shade, float wx, float wy, float wz, bool allowAdjacent = false)
    {
        if (!HasLiveLights)
            return shade;
        Color c = shade;
        int tx = (int)MathF.Floor(wx), ty = (int)MathF.Floor(-wy), z = (int)MathF.Floor(wz);
        if (_hasLivePlaced)
        {
            VoxelLight3D.LightField placed = _livePlacedField;
            if (placed != null && placed.HasAnyLight)
            {
                float w = allowAdjacent ? placed.SampleWeightOrAdjacent(tx, ty, z) : placed.SampleWeight(tx, ty, z);
                if (w > 0f)
                    c = placed.ApplyTo(c, w);
            }
        }
        else if (_livePlaced != null && _livePlaced.Count > 0)
        {
            WarmParams p = CurrentWarm;
            c = Warm(c, wx, wy, wz, false, default, _livePlaced, in p);
        }

        if (_hasLiveHeld)
        {
            VoxelLight3D.LightField held = _liveHeldField;
            if (held != null && held.HasAnyLight)
            {
                float w = allowAdjacent ? held.SampleWeightOrAdjacent(tx, ty, z) : held.SampleWeight(tx, ty, z);
                if (w > 0f)
                    c = held.ApplyTo(c, w);
            }
        }
        else if (_liveHolding)
        {
            WarmParams p = CurrentWarm;
            c = Warm(c, wx, wy, wz, true, _liveOrigin, null, in p);
        }
        return c;
    }

    // Fast 2D column check so Liquid3D only splits Z-runs for columns within reach of a 3D light.
    internal static bool AnyLiveLightNearColumn(int tx, int ty)
    {
        if (!HasLiveLights)
            return false;
        if (_hasLivePlaced && _hasLiveHeld)
        {
            VoxelLight3D.LightField placed = _livePlacedField;
            if (placed != null && placed.HasAnyLight
                && tx >= placed.MinLitX && tx <= placed.MaxLitX && ty >= placed.MinLitY && ty <= placed.MaxLitY)
                return true;
            VoxelLight3D.LightField held = _liveHeldField;
            if (held != null && held.HasAnyLight
                && tx >= held.MinLitX && tx <= held.MaxLitX && ty >= held.MinLitY && ty <= held.MaxLitY)
                return true;
            return false;
        }
        float r2 = WarmRadius;
        r2 *= r2;
        float wx = tx + 0.5f, wy = -ty - 0.5f;
        if (_hasLiveHeld)
        {
            VoxelLight3D.LightField held = _liveHeldField;
            if (held != null && held.HasAnyLight
                && tx >= held.MinLitX && tx <= held.MaxLitX && ty >= held.MinLitY && ty <= held.MaxLitY)
                return true;
        }
        else if (_liveHolding)
        {
            float dx = _liveOrigin.X - wx, dy = _liveOrigin.Y - wy;
            if (dx * dx + dy * dy < r2)
                return true;
        }
        if (_hasLivePlaced)
        {
            VoxelLight3D.LightField placed = _livePlacedField;
            if (placed != null && placed.HasAnyLight
                && tx >= placed.MinLitX && tx <= placed.MaxLitX && ty >= placed.MinLitY && ty <= placed.MaxLitY)
                return true;
        }
        else if (_livePlaced != null)
        {
            for (int i = 0; i < _livePlaced.Count; i++)
            {
                Vector3 l = _livePlaced[i];
                float dx = l.X - wx, dy = l.Y - wy;
                if (dx * dx + dy * dy < r2)
                    return true;
            }
        }
        return false;
    }

    // Cave fog parameters: old look keeps pure black fog at 38..74 tiles;
    // brighter settings push fog out across wide/tall halls and tint it to the dim cave tone.
    internal static void UndergroundFog(out float start, out float end, out Vector3 color)
    {
        SyncFromConfig();
        float b = Math.Clamp(_caveBrightness, 0f, 1f);
        float t = TorchT(_torchStrength);
        float reach = MathF.Max(b, t * 0.75f);
        start = MathHelper.Lerp(38f, 68f, reach);
        end = MathHelper.Lerp(74f, 130f, reach);
        color = b <= 0f ? Vector3.Zero : CaveAmbientFor(b) * 0.28f;
    }
}
