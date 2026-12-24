using System;
using System.Collections.Generic;
using System.Diagnostics;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.Graphics.Effects;
using Terraria.ModLoader;

namespace Terrarium3D;

// Vanilla's weather and sky events in the 3D world: how they tint the light, the moon and the
// overcast, and rain and snow falling in depth around the camera. Everything reads vanilla's state.
public static class Weather3D
{
    // ---- light ----

    internal static float Cloud => Math.Clamp(Main.cloudAlpha, 0f, 1f);
    internal static bool BloodNight => Main.bloodMoon && !Main.dayTime;

    /// <summary>1 under a clear sky, 0 under full overcast or a full eclipse.</summary>
    internal static float Clearness => 1f - Math.Clamp(Math.Max(Cloud, Main.eclipseLight), 0f, 1f);

    /// <summary>Multiplier for outdoor light: overcast, eclipse and Blood Moon.</summary>
    internal static Vector3 LightTint()
    {
        Vector3 tint = Vector3.One * (1f - 0.3f * Cloud);
        float eclipse = Math.Clamp(Main.eclipseLight, 0f, 1f);
        if (eclipse > 0f) // vanilla's sky turns orange-brown and drops blue first
            tint *= Vector3.Lerp(Vector3.One, new Vector3(0.74f, 0.44f, 0.24f), eclipse);
        if (BloodNight)
            tint *= new Vector3(1.18f, 0.55f, 0.5f);
        return tint;
    }

    internal static Color Tinted(Color color)
    {
        Vector3 value = color.ToVector3() * LightTint();
        return new Color(Vector3.Min(value, Vector3.One));
    }

    // Vanilla dims the sky to a tenth in a full storm and to near black in an eclipse. With depth that
    // swallows the mountains and trees, so by day the 3D sky, panorama and far fog read the same state
    // less darkly. Night, Blood Moon and snow keep vanilla's colour.
    private const float VanillaRainDim = 0.9f, RainDim = 0.55f;
    private static readonly Vector3 EclipseSky = new(104f, 66f, 46f);

    // 1 where rain falls, 0 in a snow biome.
    private static float Snowless => Math.Clamp((800 - (Main.SceneMetrics?.SnowTileCount ?? 0)) / 800f, 0f, 1f);

    internal static Color ViewSky(Color sky)
    {
        float rain = Cloud * Math.Clamp(Main.atmo, 0f, 1f), eclipse = Math.Clamp(Main.eclipseLight, 0f, 1f);
        if (!Main.dayTime || (rain <= 0f && eclipse <= 0f))
            return sky;
        float lift = (1f - MathHelper.Lerp(VanillaRainDim, RainDim, Snowless) * rain) / (1f - VanillaRainDim * rain);
        Vector3 value = Vector3.Max(new Vector3(sky.R, sky.G, sky.B) * lift, EclipseSky * eclipse);
        value = Vector3.Min(value, new Vector3(255f));
        return new Color((int)(value.X + 0.5f), (int)(value.Y + 0.5f), (int)(value.Z + 0.5f));
    }

    // Main.SetBackColor's moon colour: white, except over a Blood Moon night.
    internal static Color MoonColor()
    {
        if (!Main.bloodMoon || Main.dayTime)
            return Color.White;
        float amount = (float)(Main.time < 16200.0 ? 1.0 - Main.time / 16200.0 : (Main.time / 32400.0 - 0.5) * 2.0);
        amount = Math.Clamp(amount, 0f, 1f);
        return new Color((int)(amount * 10f + 205f), (int)(amount * 170f + 55f), (int)(amount * 200f + 55f));
    }

    // ---- rain and snow ----

    internal const int MaxRain = 1500, MaxSnow = 900;
    internal const float HalfSpan = 16f, Below = 9f, Above = 15f;
    private const float NearClip = 1.6f;    // a flake on the lens would fill the screen
    // Vanilla's drop is 2x40 px of a 2D screen; at that size in tiles the near ones read as poles,
    // so drops are thinner and shorter, and fade out before they reach the eye.
    private const float RainHalfWidth = 0.022f, RainHalfLength = 0.85f, RainNear = 2.5f, RainSolid = 5f;
    private const float PxTick = 3.75f;     // 1 px/tick in tiles/s
    private const int SnowDust = 76;

    internal struct Drop
    {
        public Vector3 Position;
        public float Scale, Phase;
        public byte Variant;
        public bool Visible;
    }

    internal static readonly Drop[] Rain = new Drop[MaxRain], Snow = new Drop[MaxSnow];
    internal static int RainCount { get; private set; }
    internal static int SnowCount { get; private set; }
    private static readonly VertexPositionColorTexture[] _vertices = new VertexPositionColorTexture[Math.Max(MaxRain, MaxSnow) * 6];
    private static bool _seeded;
    private static float _time;

    // vanilla: Rain.NewRain scales the drop count by cloudAlpha, the snow tiles around and altitude.
    internal static float RainAmount()
    {
        if (Main.atmo < 0.4f || Main.shimmerAlpha > 0f || Sandstorming())
            return 0f;
        return Cloud * Snowless * MathF.Pow(Math.Min(1f, Main.atmo), 9f);
    }

    // vanilla: Main.snowing falls in snow biomes whatever the weather, thicker in a storm.
    internal static float SnowAmount()
    {
        float share = Math.Clamp((Main.SceneMetrics?.SnowTileCount ?? 0) / (float)Math.Max(1, SceneMetrics.SnowTileMax), 0f, 1f);
        share *= share;
        share *= share;
        return share * MathHelper.Lerp(0.3f, 1f, Cloud);
    }

    private static bool Sandstorming()
    {
        try { return Filters.Scene?["Sandstorm"]?.IsActive() == true; }
        catch (Exception) { return false; }
    }

    internal static void Reset()
    {
        _seeded = false;
        _time = 0f;
        RainCount = SnowCount = 0;
        Array.Clear(_columns);
        _generation = 1;
        _anchorRow = int.MinValue;
        _worldVersion = -1;
    }

    private static void Seed()
    {
        var random = new Random(7151);
        void Fill(Drop[] drops)
        {
            for (int i = 0; i < drops.Length; i++)
                drops[i] = new Drop
                {
                    Position = new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle())
                        * new Vector3(2 * HalfSpan, Below + Above, 2 * HalfSpan),
                    Scale = 0.8f + 0.4f * random.NextSingle(), // vanilla's 0.8..1.2
                    Phase = random.NextSingle() * MathF.Tau,
                    Variant = (byte)random.Next(3)
                };
        }
        Fill(Rain);
        Fill(Snow);
        _seeded = true;
    }

    private static float Wrap(float value, float low, float span)
    {
        float offset = value - low;
        if ((uint)BitConverter.SingleToInt32Bits(offset) < (uint)BitConverter.SingleToInt32Bits(span))
            return value; // still inside: almost every drop, almost every frame
        offset %= span;
        return low + (offset < 0f ? offset + span : offset);
    }

    internal static Vector3 RainVelocity(float wind) => new(wind * 18f * PxTick, -14f * PxTick, 0f);

    private static Vector3 SnowVelocity(float wind, float cloud, float phase)
    {
        float fall = (4.5f + MathF.Sin(phase * 3f)) * PxTick * (1f + 0.3f * cloud);
        float drift = wind * 16f;
        if (Main.raining)
        {
            drift = MathF.Sqrt(MathF.Abs(wind)) * MathF.Sign(wind) * (cloud + 0.5f) * 10f;
            fall *= 0.5f;
        }
        return new Vector3(drift * PxTick + MathF.Sin(_time * 1.7f + phase) * 1.5f, -fall,
            MathF.Cos(_time * 1.3f + phase) * 1.5f);
    }

    // Moves the drops and finds which are under open sky. Returns false when nothing falls.
    internal static bool Update(float dt, Vector3 center, bool underground)
    {
        float rain = underground ? 0f : RainAmount(), snow = underground ? 0f : SnowAmount();
        RainCount = (int)(rain * MaxRain);
        SnowCount = (int)(snow * MaxSnow);
        if (RainCount == 0 && SnowCount == 0)
            return false;
        if (!_seeded)
            Seed();
        _time += dt;
        BeginColumns(center, dt);

        float wind = Main.windSpeedCurrent, cloud = Cloud;
        float depth = _depth;
        float zLow = Math.Clamp(center.Z - HalfSpan, 0f, depth), zHigh = Math.Clamp(center.Z + HalfSpan, 0f, depth);
        Vector3 rainStep = RainVelocity(wind) * dt;
        for (int i = 0; i < RainCount; i++)
        {
            ref Drop drop = ref Rain[i];
            drop.Position += rainStep * drop.Scale;
            Keep(ref drop, center, zLow, zHigh);
        }
        for (int i = 0; i < SnowCount; i++)
        {
            ref Drop drop = ref Snow[i];
            drop.Position += SnowVelocity(wind, cloud, drop.Phase) * (dt * drop.Scale);
            Keep(ref drop, center, zLow, zHigh);
        }
        return true;
    }

    // The box follows the camera: a drop leaving one side comes back on the other.
    private static void Keep(ref Drop drop, Vector3 center, float zLow, float zHigh)
    {
        drop.Position.X = Wrap(drop.Position.X, center.X - HalfSpan, 2 * HalfSpan);
        drop.Position.Y = Wrap(drop.Position.Y, center.Y - Below, Above + Below);
        if (zHigh - zLow > 0.5f)
            drop.Position.Z = Wrap(drop.Position.Z, zLow, zHigh - zLow);
        drop.Visible = Exposed(drop.Position);
    }

    // ---- what is under open sky ----

    // The first row, from the top, that stops rain in one (x, z) column.
    private struct Column
    {
        public int Key, Roof, Generation;
    }

    private const int RoofReach = 90, FloorReach = 30;
    private const double ColumnBudgetMs = 0.05;
    private static readonly Column[] _columns = new Column[64 * 64];
    private static int _generation = 1, _anchorRow = int.MinValue, _worldVersion = -1, _depth;
    private static float _age;
    private static long _deadline;

    internal static void BeginColumns(Vector3 center, float dt, double budgetMs = ColumnBudgetMs)
    {
        int row = (int)MathF.Floor(-center.Y);
        _depth = World3D.Depth; // reads the mod config: once per frame, not once per drop
        _age += dt;
        // Old answers stay in use until recomputed, so a refresh never blinks.
        if (World3D.Version != _worldVersion || Math.Abs(row - _anchorRow) > 12 || _age > 2f)
        {
            _worldVersion = World3D.Version;
            _anchorRow = row;
            _age = 0f;
            _generation++;
        }
        _deadline = Stopwatch.GetTimestamp() + (long)(budgetMs * Stopwatch.Frequency / 1000.0);
    }

    internal static bool Exposed(Vector3 position)
    {
        // Truncation is floor here: a negative x or z is rejected either way.
        int x = (int)position.X, z = (int)position.Z, ty = (int)-position.Y;
        if (position.X < 0f || x >= Main.maxTilesX || position.Z < 0f || z >= _depth)
            return false;
        ref Column column = ref _columns[(x & 63) + 64 * (z & 63)];
        int key = x * 128 + z + 1;
        if (column.Key == key && column.Generation == _generation)
            return ty < column.Roof;
        if (Stopwatch.GetTimestamp() < _deadline)
        {
            column.Key = key;
            column.Generation = _generation;
            column.Roof = FindRoof(x, z);
        }
        return column.Key == key && ty < column.Roof; // not yet known: no rain
    }

    private static int FindRoof(int x, int z)
    {
        int top = Math.Max(0, _anchorRow - RoofReach);
        // Nothing falls below the surface: caves stay dry.
        int bottom = Math.Min(Math.Min(Main.maxTilesY - 1, _anchorRow + FloorReach), (int)Main.worldSurface + 4);
        for (int ty = top; ty <= bottom; ty++)
            if (World3D.IsSolid(x, ty, z) || Main.tile[x, ty].LiquidAmount > 0)
                return ty;
        return Math.Max(top, bottom + 1);
    }

    // ---- drawing ----

    // The effect already holds the camera and fog. No depth writes: drops never hide each other.
    internal static void Draw(GraphicsDevice gd, BasicEffect effect, Vector3 eye, Vector3 center, bool underground)
    {
        if (!Update(FirstPerson3D.Dt, center, underground))
            return;
        BlendState blend = gd.BlendState;
        DepthStencilState depth = gd.DepthStencilState;
        RasterizerState rasterizer = gd.RasterizerState;
        SamplerState sampler = gd.SamplerStates[0];
        try
        {
            gd.BlendState = BlendState.AlphaBlend;
            gd.DepthStencilState = DepthStencilState.DepthRead;
            gd.RasterizerState = RasterizerState.CullNone;
            gd.SamplerStates[0] = SamplerState.PointClamp;
            effect.World = Matrix.Identity;
            Color light = Renderer3D.SurfaceDaylight();
            if (RainCount > 0 && RainTexture(out Texture2D rain, out int firstType))
                DrawDrops(gd, effect, rain, BuildRain(eye, rain.Width, rain.Height, firstType, light * 0.85f));
            if (SnowCount > 0 && TextureAssets.Dust is { IsLoaded: true, Value: { IsDisposed: false } dust })
                DrawDrops(gd, effect, dust, BuildSnow(eye, dust.Width, dust.Height, Color.Lerp(light, Color.White, 0.25f)));
        }
        finally
        {
            gd.BlendState = blend;
            gd.DepthStencilState = depth;
            gd.RasterizerState = rasterizer;
            gd.SamplerStates[0] = sampler;
        }
    }

    // vanilla: each water style has three 2x40 drops side by side in Rain.png, or its own texture.
    private static bool RainTexture(out Texture2D texture, out int firstType)
    {
        texture = null;
        int style = Main.waterStyle;
        firstType = style * 3;
        if (style >= 15)
        {
            var modded = LoaderManager.Get<WaterStylesLoader>().Get(style);
            texture = modded?.GetRainTexture()?.Value;
            firstType = modded?.GetRainVariant() ?? 0;
        }
        if (texture == null && TextureAssets.Rain is { IsLoaded: true })
            texture = TextureAssets.Rain.Value;
        return texture is { IsDisposed: false };
    }

    internal static int BuildRain(Vector3 eye, int width, int height, int firstType, Color color)
    {
        Vector3 along = Vector3.Normalize(RainVelocity(Main.windSpeedCurrent));
        int count = 0;
        float perTexel = 1f / width, v1 = Math.Min(1f, 40f / height);
        float ax = along.X * -RainHalfLength, ay = along.Y * -RainHalfLength; // RainVelocity has no depth component
        const float near2 = RainNear * RainNear, solid2 = RainSolid * RainSolid;
        for (int i = 0; i < RainCount; i++)
        {
            ref readonly Drop drop = ref Rain[i];
            if (!drop.Visible)
                continue;
            float ex = eye.X - drop.Position.X, ey = eye.Y - drop.Position.Y, ez = eye.Z - drop.Position.Z;
            // Nearest point of the streak, not its middle: a long drop can pass the eye with its middle far off.
            float reach = RainHalfLength * drop.Scale;
            float t = Math.Clamp(ex * along.X + ey * along.Y, -reach, reach);
            float nx = ex - along.X * t, ny = ey - along.Y * t;
            float distance2 = nx * nx + ny * ny + ez * ez;
            if (distance2 < near2)
                continue;
            Color shade = distance2 < solid2 ? color * ((distance2 - near2) / (solid2 - near2)) : color;
            // side = along x toEye, along.Z being 0
            float sx = along.Y * ez, sy = -along.X * ez, sz = along.X * ey - along.Y * ex;
            float length = sx * sx + sy * sy + sz * sz;
            if (length < 1e-6f)
                continue;
            float half = RainHalfWidth * drop.Scale / MathF.Sqrt(length);
            sx *= half; sy *= half; sz *= half;
            float upX = ax * drop.Scale, upY = ay * drop.Scale;
            int left = (firstType + drop.Variant) * 4;
            if (left + 2 > width)
                left = drop.Variant * 4;
            float u0 = left * perTexel, u1 = (left + 2) * perTexel;
            // 2x40 px at vanilla's 16 px per tile, the streak along the fall.
            float x = drop.Position.X, y = drop.Position.Y, z = drop.Position.Z;
            Corner(count, x + upX - sx, y + upY - sy, z - sz, shade, u0, 0f);
            Corner(count + 1, x + upX + sx, y + upY + sy, z + sz, shade, u1, 0f);
            Corner(count + 2, x - upX + sx, y - upY + sy, z + sz, shade, u1, v1);
            _vertices[count + 3] = _vertices[count];
            _vertices[count + 4] = _vertices[count + 2];
            Corner(count + 5, x - upX - sx, y - upY - sy, z - sz, shade, u0, v1);
            count += 6;
        }
        return count;
    }

    private static void Corner(int at, float x, float y, float z, Color color, float u, float v)
    {
        ref VertexPositionColorTexture vertex = ref _vertices[at];
        vertex.Position.X = x;
        vertex.Position.Y = y;
        vertex.Position.Z = z;
        vertex.Color = color;
        vertex.TextureCoordinate.X = u;
        vertex.TextureCoordinate.Y = v;
    }

    internal static int BuildSnow(Vector3 eye, int width, int height, Color color)
    {
        int count = 0;
        for (int i = 0; i < SnowCount; i++)
        {
            ref readonly Drop drop = ref Snow[i];
            Vector3 toEye = eye - drop.Position;
            if (!drop.Visible || toEye.LengthSquared() < NearClip * NearClip * 2f)
                continue;
            Vector3 side = Vector3.Cross(Vector3.Up, toEye);
            if (side.LengthSquared() < 1e-6f)
                continue;
            side.Normalize();
            Vector3 up = Vector3.Normalize(Vector3.Cross(toEye, side));
            // Dust 76: an 8x8 flake in column 76 of the dust sheet, three variants down.
            const int left = SnowDust * 10;
            int top = drop.Variant * 10;
            float half = 0.14f * drop.Scale;
            Quad(count, drop.Position, up * half, side * half, color,
                left / (float)width, top / (float)height, (left + 8) / (float)width, (top + 8) / (float)height);
            count += 6;
        }
        return count;
    }

    private static void Quad(int at, Vector3 center, Vector3 up, Vector3 side, Color color, float u0, float v0, float u1, float v1)
    {
        _vertices[at] = new(center + up - side, color, new Vector2(u0, v0));
        _vertices[at + 1] = new(center + up + side, color, new Vector2(u1, v0));
        _vertices[at + 2] = new(center - up + side, color, new Vector2(u1, v1));
        _vertices[at + 3] = _vertices[at];
        _vertices[at + 4] = _vertices[at + 2];
        _vertices[at + 5] = new(center - up - side, color, new Vector2(u0, v1));
    }

    private static void DrawDrops(GraphicsDevice gd, BasicEffect effect, Texture2D texture, int count)
    {
        if (count == 0)
            return;
        effect.Texture = texture;
        foreach (EffectPass pass in effect.CurrentTechnique.Passes)
        {
            pass.Apply();
            gd.DrawUserPrimitives(PrimitiveType.TriangleList, _vertices, 0, count / 3);
        }
    }

    // ---- overcast ----

    // Vanilla's rain clouds (cloud types 18-21) filling the dome as the storm builds.
    internal const int MaxOvercast = 34;

    // effect.World is the eye: the clouds sit on the sky dome.
    internal static void DrawOvercast(GraphicsDevice gd, BasicEffect effect, Color sky)
    {
        float cloud = Cloud;
        int count = (int)MathF.Ceiling(cloud * MaxOvercast);
        if (count == 0 || TextureAssets.Cloud is not { Length: > 21 } clouds)
            return;
        // Grey of the sky's brightness, red under a Blood Moon, lit enough to read as cloud.
        float light = Math.Max(sky.R, Math.Max(sky.G, sky.B)) / 255f;
        Vector3 shade = Vector3.Lerp(new Vector3(0.12f, 0.13f, 0.17f), new Vector3(0.62f, 0.66f, 0.72f), light);
        if (BloodNight)
            shade *= new Vector3(1.5f, 0.55f, 0.5f);
        float alpha = Math.Min(1f, cloud * 1.6f);
        var color = new Color(Vector3.Min(shade, Vector3.One) * alpha) { A = (byte)(255 * alpha) };
        for (int i = 0; i < count; i++)
        {
            var asset = clouds[18 + i % 4];
            if (asset?.IsLoaded != true || asset.Value is not { IsDisposed: false } texture)
                continue;
            float azimuth = i * 2.399963f + (float)(Main.GameUpdateCount * (double)Main.windSpeedCurrent * 0.0008);
            float elevation = 0.12f + 0.95f * ((i * 0.618034f) % 1f);
            float radius = 400f - i;
            var direction = new Vector3(MathF.Cos(elevation) * MathF.Cos(azimuth), MathF.Sin(elevation),
                MathF.Cos(elevation) * MathF.Sin(azimuth));
            Vector3 right = Vector3.Normalize(Vector3.Cross(direction, Vector3.Up));
            Vector3 up = Vector3.Normalize(Vector3.Cross(right, direction));
            float half = 105f + 55f * ((i * 0.381966f) % 1f);
            Quad(0, direction * radius, up * (half * texture.Height / texture.Width), right * half, color, 0f, 0f, 1f, 1f);
            effect.Texture = texture;
            foreach (EffectPass pass in effect.CurrentTechnique.Passes)
            {
                pass.Apply();
                gd.DrawUserPrimitives(PrimitiveType.TriangleList, _vertices, 0, 2);
            }
        }
    }
}
