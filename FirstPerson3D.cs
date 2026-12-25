using System;
using System.Collections.Generic;
using System.Diagnostics;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.ModLoader;

namespace Terrarium3D;

// First-person feel: speed opens the view, landings and hits jolt it, and the liquid at the 3D eye
// tints it and shortens sight. Updated once per rendered frame. Nothing here moves the aim: the
// screen centre stays on whatever the unshaken eye points at.
public static class FirstPerson3D
{
    internal const float MaxExtraFov = 9f, MaxFov = 108f;
    private const float FastFrom = 12f, FastTo = 30f; // tiles/s; vanilla's bare run is 11.25
    private const float LandFrom = 16f, LandTo = 37.5f; // fall speed up to vanilla's terminal velocity
    internal const float MaxDip = 0.22f;               // tiles
    internal const float MaxRoll = 1.6f * MathF.PI / 180f;
    private const float JoltSeconds = 0.28f;
    private const float Hysteresis = 0.12f;            // tiles the eye must rise to count as surfaced

    internal static TerrariumConfig ConfigOverride; // headless checks
    internal static TerrariumConfig Config => ConfigOverride ?? TerrariumConfig.Instance;

    /// <summary>Seconds covered by the current frame; 0 while the game is paused.</summary>
    internal static float Dt { get; private set; }

    private static long _lastFrame;
    private static float _extraFov, _fallSpeed;
    private static bool _wasOnGround = true;
    private static float _joltTime, _joltDip, _joltRoll;

    internal static float ExtraFov => _extraFov;
    internal static float Dip => _joltDip * Envelope(_joltTime);
    internal static float Roll => _joltRoll * Envelope(_joltTime);

    internal static bool Submerged { get; private set; }
    internal static int LiquidType { get; private set; } = LiquidID.Water;
    internal static float Wet { get; private set; }

    internal static void Reset()
    {
        _lastFrame = 0;
        Dt = 0f;
        _extraFov = _fallSpeed = _joltDip = _joltRoll = 0f;
        _joltTime = JoltSeconds;
        _wasOnGround = true;
        Submerged = false;
        LiquidType = LiquidID.Water;
        Wet = 0f;
    }

    // Called by the renderer before it builds its matrices.
    internal static void Frame(Player3D player, Vector3 eye)
    {
        long now = Stopwatch.GetTimestamp();
        float dt = _lastFrame == 0 ? 0f : (float)((now - _lastFrame) / (double)Stopwatch.Frequency);
        _lastFrame = now;
        Update(Main.gamePaused ? 0f : Math.Clamp(dt, 0f, 0.1f), player, eye);
    }

    internal static void Update(float dt, Player3D player, Vector3 eye)
    {
        Dt = dt;
        TerrariumConfig config = Config;
        UpdateSpeed(dt, player.Velocity, config?.DynamicFieldOfView ?? true);
        UpdateJolt(dt, player, config?.CameraJolts ?? true);
        UpdateLiquid(dt, eye);
    }

    private static void UpdateSpeed(float dt, Vector3 velocity, bool enabled)
    {
        if (!enabled)
        {
            _extraFov = 0f;
            return;
        }
        float speed = MathF.Max(MathF.Sqrt(velocity.X * velocity.X + velocity.Z * velocity.Z),
            MathF.Abs(velocity.Y) * 0.8f);
        float target = Math.Clamp((speed - FastFrom) / (FastTo - FastFrom), 0f, 1f) * MaxExtraFov;
        float rate = target > _extraFov ? 6f : 3f;
        _extraFov += (target - _extraFov) * (1f - MathF.Exp(-rate * dt));
    }

    private static void UpdateJolt(float dt, Player3D player, bool enabled)
    {
        _joltTime = MathF.Min(JoltSeconds, _joltTime + dt);
        if (!player.OnGround)
            _fallSpeed = MathF.Max(0f, -player.Velocity.Y);
        else
        {
            if (!_wasOnGround && enabled && _fallSpeed > LandFrom)
            {
                float hard = Math.Clamp((_fallSpeed - LandFrom) / (LandTo - LandFrom), 0f, 1f);
                StartJolt(MathHelper.Lerp(0.05f, MaxDip, hard), 0f);
            }
            _fallSpeed = 0f;
        }
        _wasOnGround = player.OnGround;
        if (!enabled)
            _joltDip = _joltRoll = 0f;
    }

    // side: -1 the hit came from the left, 1 from the right.
    internal static void Hit(int damage, int lifeMax, int side)
    {
        if (!(Config?.CameraJolts ?? true) || damage <= 0)
            return;
        float hard = Math.Clamp(damage / (float)Math.Max(1, lifeMax) * 4f, 0.15f, 1f);
        StartJolt(0.1f * hard, MaxRoll * hard * (side < 0 ? 1f : -1f));
    }

    private static void StartJolt(float dip, float roll)
    {
        // A weaker jolt never cuts off a stronger one still playing.
        float left = Envelope(_joltTime);
        if (_joltDip * left > dip && MathF.Abs(_joltRoll * left) >= MathF.Abs(roll))
            return;
        _joltDip = dip;
        _joltRoll = roll;
        _joltTime = 0f;
    }

    // One half wave: out and back, never an oscillation.
    private static float Envelope(float time)
        => time >= JoltSeconds ? 0f : MathF.Sin(MathF.PI * time / JoltSeconds);

    internal static float FieldOfView(float baseFov)
        => MathF.Min(baseFov + _extraFov, MathF.Max(baseFov, MaxFov));

    // The shaken camera still looks at the point aimDistance along the true view ray.
    internal static Matrix View(Vector3 eye, Vector3 forward, float aimDistance)
    {
        float dip = Dip, roll = Roll;
        if (dip == 0f && roll == 0f)
            return Matrix.CreateLookAt(eye, eye + forward, Vector3.Up);
        Vector3 from = eye - Vector3.Up * dip;
        Vector3 to = eye + forward * MathF.Max(1.5f, aimDistance);
        Vector3 up = Vector3.Up;
        if (roll != 0f)
            up = Vector3.Transform(up, Matrix.CreateFromAxisAngle(Vector3.Normalize(to - from), roll));
        return Matrix.CreateLookAt(from, to, up);
    }

    // ---- the liquid at the eye ----

    private static void UpdateLiquid(float dt, Vector3 eye)
    {
        Vector3 probe = Submerged ? eye - new Vector3(0f, Hysteresis, 0f) : eye;
        Submerged = Liquid3D.IsPointSubmerged(probe, out int type);
        if (Submerged)
            LiquidType = type;
        Wet = Submerged ? MathF.Min(1f, Wet + dt * 12f) : MathF.Max(0f, Wet - dt * 8f);
    }

    /// <summary>How much of the sky the liquid hides, 0..1.</summary>
    internal static float SkyVeil => Wet * (LiquidType is LiquidID.Lava or LiquidID.Honey ? 1f : 0.95f);

    // Fog distances and colour inside the liquid: how far one sees in each.
    internal static (float Start, float End, Vector3 Color) LiquidSight(bool underground)
    {
        float light = underground ? 0.4f : Math.Clamp(Renderer3D.SurfaceDaylight().G / 255f, 0.25f, 1f);
        return LiquidType switch
        {
            LiquidID.Lava => (0.2f, 7f, new Vector3(0.72f, 0.22f, 0.02f)),
            LiquidID.Honey => (0.5f, 12f, new Vector3(0.66f, 0.45f, 0.07f) * MathF.Max(0.6f, light)),
            LiquidID.Shimmer => (3f, 28f, new Vector3(0.55f, 0.47f, 0.78f)),
            // Paler than the water itself: everything beyond the fog has this colour, and full blue
            // swallowed the shapes in front of it.
            _ => (6f, 55f, Vector3.Lerp(WaterColor().ToVector3(), new Vector3(0.45f, 0.75f, 0.85f), 0.35f) * (0.7f * light))
        };
    }

    internal static void LiquidFog(ref float start, ref float end, ref Vector3 color, bool underground)
    {
        if (Wet <= 0f)
            return;
        (float liquidStart, float liquidEnd, Vector3 liquidColor) = LiquidSight(underground);
        start = MathHelper.Lerp(start, liquidStart, Wet);
        end = MathHelper.Lerp(end, liquidEnd, Wet);
        color = Vector3.Lerp(color, liquidColor, Wet);
    }

    private static readonly Dictionary<int, Color> _waterColors = new();

    // The colour of vanilla's water sheet for the current water style, so each biome (and a water
    // fountain or modded style) tints the screen with its own water.
    internal static Color WaterColor()
    {
        int style = Main.waterStyle;
        if (_waterColors.TryGetValue(style, out Color cached))
            return cached;
        Color fallback = new(20, 100, 220);
        var sheets = TextureAssets.Liquid;
        if (sheets == null || (uint)style >= sheets.Length || sheets[style] is not { IsLoaded: true } asset
            || asset.Value is not { IsDisposed: false } texture)
            return fallback; // not loaded yet: ask again next frame
        try
        {
            var pixels = new Color[texture.Width * texture.Height];
            texture.GetData(pixels);
            long r = 0, g = 0, b = 0, a = 0;
            foreach (Color pixel in pixels)
            {
                r += pixel.R; g += pixel.G; b += pixel.B; a += pixel.A;
            }
            // Premultiplied alpha: the sum of colour over the sum of alpha is the straight colour.
            Color color = a == 0 ? fallback : new Color((int)Math.Min(255, r * 255 / a),
                (int)Math.Min(255, g * 255 / a), (int)Math.Min(255, b * 255 / a));
            return _waterColors[style] = color;
        }
        catch (Exception)
        {
            return _waterColors[style] = fallback; // unreadable texture format
        }
    }
}

public sealed class FirstPersonSystem : ModSystem
{
    public override void OnWorldLoad() => ResetAll();
    public override void OnWorldUnload() => ResetAll();

    private static void ResetAll()
    {
        FirstPerson3D.Reset();
        Danger3D.Reset();
        Weather3D.Reset();
    }
}
