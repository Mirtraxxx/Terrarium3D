using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;
using Vertex = Microsoft.Xna.Framework.Graphics.VertexPositionColorTexture;

namespace Terrarium3D;

public static class WeaponVfx3D
{
    private enum Kind { Wave, Slash, Arrow, Rift, Impact }
    private sealed class Fx
    {
        public Kind Type;
        public Vector3 Position, Direction;
        public float Age, Life, Speed, Roll;
        public int Sprite;
    }

    private struct Spark
    {
        public Vector3 Position, Velocity;
        public float Life, Size;
        public Color Tint;
    }

    private static readonly Spark[] Sparks = new Spark[256];
    private static int _nextSpark, _liveSparks;
    private static Texture2D _white;
    private static bool Original => TerrariumConfig.Instance?.WeaponVfxMode == WeaponVfxStyle.TerrariaOriginal3D;

    private static readonly List<Fx> Active = new();
    private static readonly Color[] Spectrum = [new(255, 36, 69), new(255, 128, 24), new(255, 232, 32),
        new(44, 255, 123), new(28, 209, 255), new(174, 66, 255)];
    private static readonly Color Gold = new(255, 184, 43), Mint = new(26, 255, 141), Ice = new(66, 208, 255);
    private static Vertex[] _vertices = new Vertex[16384];
    private static int _count;
    private static BasicEffect _effect;
    private static Vector3 _eye, _right, _up;
    private static float _time;
    private static bool _reverseWave;

    private static Vector3 Unit(Vector3 v, Vector3 fallback) =>
        v.LengthSquared() > 0.000001f ? Vector3.Normalize(v) : fallback;

    private static void Basis(Vector3 dir, out Vector3 u, out Vector3 v)
    {
        u = Vector3.Normalize(Vector3.Cross(dir, Math.Abs(dir.Y) > 0.96f ? Vector3.UnitX : Vector3.Up));
        v = Vector3.Cross(dir, u);
    }

    private static Vector3 Radial(Vector3 u, Vector3 v, float angle) =>
        u * MathF.Cos(angle) + v * MathF.Sin(angle);

    private static void Add(Fx fx)
    {
        if (Active.Count >= 192) Active.RemoveAt(0);
        Active.Add(fx);
    }

    public static void SpawnTerraWave(Vector3 origin, Vector3 dir, float speed)
    {
        speed = Math.Max(1, speed);
        Add(new Fx { Type = Kind.Wave, Position = origin, Direction = Unit(dir, Vector3.Forward),
            Roll = _reverseWave ? -0.28f : 0.28f,
            Speed = speed, Life = Math.Min(3f, 105f / speed), Sprite = ProjectileID.TerraBlade2Shot });
        if (Original)
        {
            dir = Unit(dir, Vector3.Forward);
            Add(new Fx { Type = Kind.Slash, Position = origin + dir * 1.1f, Direction = dir,
                Roll = _reverseWave ? -1f : 1f, Life = 0.22f, Sprite = ProjectileID.TerraBlade2Shot });
        }
        _reverseWave = !_reverseWave;
    }

    public static void SpawnDaedalusVolley(Vector3 skyOrigin, Vector3 targetPos, Vector3 dir, int arrowItemType)
    {
        int sprite = arrowItemType switch
        {
            ItemID.HolyArrow => ProjectileID.HolyArrow,
            ItemID.JestersArrow => ProjectileID.JestersArrow,
            _ => ProjectileID.WoodenArrowFriendly
        };
        Add(new Fx { Type = Kind.Rift, Position = skyOrigin, Life = 0.55f });
        for (int i = 0; i < 4; i++)
        {
            Vector3 spread = Radial(Vector3.UnitX, Vector3.UnitZ, i * 2.4f + _time) * (0.32f + i * 0.33f);
            Vector3 start = skyOrigin + spread;
            Vector3 travel = targetPos + spread * 0.65f - start;
            float speed = 44 + i * 2;
            Add(new Fx { Type = Kind.Arrow, Position = start, Direction = Unit(travel, Unit(dir, Vector3.Down)),
                Age = -0.042f * i, Life = travel.Length() / speed, Speed = speed, Sprite = sprite });
        }
    }

    public static void Update(float dt)
    {
        if (dt <= 0) return;
        _time = (_time + dt) % 3600f;
        bool original = Original;
        if (_liveSparks > 0)
        {
            _liveSparks = 0;
            foreach (ref Spark spark in Sparks.AsSpan())
            {
                if (spark.Life <= 0) continue;
                spark.Life -= dt;
                spark.Position += spark.Velocity * dt;
                if (spark.Life > 0) _liveSparks++;
            }
        }
        for (int i = Active.Count - 1; i >= 0; i--)
        {
            Fx fx = Active[i];
            fx.Age += dt;
            if (fx.Age < 0) continue;
            float distance = fx.Speed * Math.Max(0, Math.Min(fx.Age, fx.Life) - Math.Max(0, fx.Age - dt));
            // Sub-tile steps prevent fast arrows passing through thin roofs.
            while (distance > 0)
            {
                float step = Math.Min(distance, 0.35f);
                Vector3 p = fx.Position + fx.Direction * step;
                int x = (int)MathF.Floor(p.X), y = (int)MathF.Floor(-p.Y), z = (int)MathF.Floor(p.Z);
                if (World3D.InBounds(x, y, z) && World3D.IsSolid(x, y, z))
                {
                    fx.Age = fx.Life;
                    break;
                }
                fx.Position = p;
                distance -= step;
            }
            if (original && fx.Type is Kind.Wave or Kind.Slash)
            {
                Vector3 p = fx.Position;
                if (fx.Type == Kind.Wave)
                    Lighting.AddLight((int)MathF.Floor(p.X), (int)MathF.Floor(-p.Y), 0.25f, 0.95f, 0.45f);
                EmitSparks(fx, dt);
            }
            if (fx.Age < fx.Life) continue;
            if (fx.Type == Kind.Arrow)
            {
                fx.Type = Kind.Impact;
                fx.Age = 0;
                fx.Life = 0.38f;
                fx.Speed = 0;
            }
            else Active.RemoveAt(i);
        }
    }

    public static void Reset()
    {
        Active.Clear();
        Array.Clear(Sparks, 0, Sparks.Length);
        _nextSpark = _liveSparks = 0;
        _reverseWave = false;
        _count = 0;
        _time = 0;
    }

    public static void Dispose()
    {
        Reset();
        _effect?.Dispose();
        _effect = null;
        _white?.Dispose();
        _white = null;
    }

    private static void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color start, Color end, float v0 = 0f, float v1 = 1f)
    {
        if (_count + 6 > _vertices.Length) Array.Resize(ref _vertices, _vertices.Length * 2);
        _vertices[_count++] = new(a, start, new Vector2(0, v0));
        _vertices[_count++] = new(b, start, new Vector2(1, v0));
        _vertices[_count++] = new(c, end, new Vector2(1, v1));
        _vertices[_count] = _vertices[_count - 3]; _count++;
        _vertices[_count] = _vertices[_count - 2]; _count++;
        _vertices[_count++] = new(d, end, new Vector2(0, v1));
    }

    private static void Flush(GraphicsDevice gd, Texture2D texture = null)
    {
        if (_count == 0) return;
        _effect.Texture = texture ?? _white;
        var passes = _effect.CurrentTechnique.Passes;
        for (int i = 0; i < passes.Count; i++)
        {
            passes[i].Apply();
            gd.DrawUserPrimitives(PrimitiveType.TriangleList, _vertices, 0, _count / 3);
        }
        _count = 0;
    }

    private static void Streak(Vector3 a, Vector3 b, float width, Color start, Color end)
    {
        Vector3 side = Unit(Vector3.Cross(b - a, _eye - a), _right) * width;
        Quad(a - side, a + side, b + side, b - side, start, end);
    }

    private static void Tube(Vector3 a, Vector3 b, float radius, Color start, Color end, int sides = 6)
    {
        Basis(Unit(b - a, Vector3.Up), out var u, out var v);
        Vector3 last = u * radius;
        for (int i = 1; i <= sides; i++)
        {
            Vector3 next = Radial(u, v, i * MathF.Tau / sides) * radius;
            Quad(a + last, a + next, b + next, b + last, start, end);
            last = next;
        }
    }

    private static void Ring(Vector3 center, Vector3 normal, float radius, float width, Color color, int segments = 32)
    {
        Basis(Unit(normal, Vector3.Up), out var u, out var v);
        Vector3 a = center + u * radius;
        for (int i = 1; i <= segments; i++)
        {
            Vector3 b = center + Radial(u, v, i * MathF.Tau / segments) * radius;
            Streak(a, b, width, color, color);
            a = b;
        }
    }

    private static void Star(Vector3 center, float size, Color color)
    {
        for (int i = 0; i < 8; i++)
        {
            float angle = i * MathHelper.PiOver4;
            Vector3 ray = Radial(_right, _up, angle) * size * (i % 2 == 0 ? 1 : 0.46f);
            Vector3 wing = Radial(_right, _up, angle + MathHelper.PiOver2) * size * 0.11f;
            Quad(center - wing, center + wing, center + ray, center + ray, color, Color.Transparent);
        }
    }

    // Shared by the texture strips, rim flares and world-space dust.
    private static void TerraPose(Fx fx, out Vector3 center, out Vector3 lead, out Vector3 span, out float radius)
    {
        Vector3 dir = fx.Direction;
        Basis(dir, out var right, out var v);
        Vector3 up = v.Y < 0f ? -v : v;
        if (fx.Type == Kind.Slash)
        {
            float angle = MathHelper.SmoothStep(1.396f, -1.396f, fx.Age / fx.Life) * fx.Roll;
            lead = Radial(right, up, angle) * 0.96f + dir * 0.28f;
            span = Radial(right, up, angle + MathHelper.PiOver2);
            radius = 0.94f;
            center = fx.Position + lead * 0.16f;
            return;
        }

        span = Radial(up, right, fx.Roll);
        Vector3 side = Vector3.Cross(span, dir);
        lead = dir * 0.82f + side * (0.57f * MathF.Sign(fx.Roll));
        float launch = MathHelper.SmoothStep(0f, 1f, fx.Age / 0.07f);
        radius = 2.48f * MathHelper.Lerp(0.55f, 1f, launch);
        // The nose of frame 3 is at pixel 165 of the 170-pixel mask.
        center = fx.Position - lead * (radius * 80f / 85f);
    }

    private static Vector3 Bow(Vector3 lead, Vector3 span) =>
        Vector3.Cross(lead, span) * 0.16f - lead * 0.055f;

    private static Vector3 Rim(Vector3 center, Vector3 lead, Vector3 span, float radius, float angle)
    {
        float y = MathF.Sin(angle) * (80f / 85f);
        return center + (Radial(lead, span, angle) * (80f / 85f) + Bow(lead, span) * (y * y)) * radius;
    }

    private static void EmitSparks(Fx fx, float dt)
    {
        bool slash = fx.Type == Kind.Slash;
        float rate = slash ? 144f : 90f;
        int count = Math.Min(12, (int)(fx.Age * rate) - (int)(Math.Max(0, fx.Age - dt) * rate));
        TerraPose(fx, out var center, out var lead, out var span, out float radius);
        for (int i = 0; i < count; i++)
        {
            ref Spark spark = ref Sparks[_nextSpark];
            _nextSpark = (_nextSpark + 1) % Sparks.Length;
            if (spark.Life <= 0) _liveSparks++;
            float angle = Random.Shared.NextSingle() * 2.5f - 1.25f;
            float scatter = Random.Shared.NextSingle();
            spark.Position = Rim(center, lead, span, radius, angle) - lead * (radius * scatter * 0.29f);
            spark.Velocity = span * angle * 0.8f + Vector3.Up * scatter - fx.Direction * 0.48f;
            spark.Life = 0.22f + Random.Shared.NextSingle() * 0.26f;
            spark.Size = (slash ? 0.022f : 0.052f) * (0.6f + Random.Shared.NextSingle());
            spark.Tint = Color.Lerp(new Color(65, 255, 90), new Color(247, 255, 70), scatter);
        }
    }

    private static void DrawSparks()
    {
        foreach (ref readonly Spark spark in Sparks.AsSpan())
        {
            if (spark.Life <= 0) continue;
            float fade = Math.Min(1f, spark.Life * 6f);
            Vector3 p = spark.Position;
            Vector3 x = _right * spark.Size * fade, y = _up * spark.Size * fade;
            Color glow = spark.Tint * (0.42f * fade);
            Quad(p - x * 2, p + y * 2, p + x * 2, p - y * 2, glow, glow);
            Color core = spark.Tint * fade;
            Quad(p - x, p + y, p + x, p - y, core, core);
        }
    }

    private static void TerraFlare(Vector3 p, float size, float fade, float rotation)
    {
        Color green = new(55, 255, 117);
        for (int i = 0; i < 16; i++)
        {
            Vector3 a = Radial(_right, _up, i * MathHelper.Pi / 8) * (size * 0.62f);
            Vector3 b = Radial(_right, _up, (i + 1) * MathHelper.Pi / 8) * (size * 0.62f);
            Quad(p, p, p + a, p + b, green * (0.78f * fade), Color.Transparent);
        }
        for (int i = 0; i < 8; i++)
        {
            float angle = rotation + i * MathHelper.PiOver4;
            Vector3 ray = Radial(_right, _up, angle) * (size * (i % 2 == 0 ? 1f : 0.53f));
            Vector3 wing = Radial(_right, _up, angle + MathHelper.PiOver2) * (size * 0.074f);
            Quad(p - wing, p + wing, p + ray, p + ray, green * fade, Color.Transparent);
            wing *= 0.44f;
            ray *= 0.78f;
            Quad(p - wing, p + wing, p + ray, p + ray, Color.White * fade, Color.Transparent);
        }
    }

    private static void Sprite(GraphicsDevice gd, Fx fx)
    {
        var asset = TextureAssets.Projectile[fx.Sprite];
        if (asset?.IsLoaded != true)
        {
            try { Main.instance?.LoadProjectile(fx.Sprite); }
            catch (Microsoft.Xna.Framework.Content.ContentLoadException) { /* Use procedural geometry below. */ }
            asset = TextureAssets.Projectile[fx.Sprite];
        }
        Texture2D tex = asset?.IsLoaded == true ? asset.Value : null;
        if (tex?.IsDisposed == true) tex = null;
        Vector3 p = fx.Position, dir = fx.Direction;
        Vector3 across = Unit(Vector3.Cross(dir, _eye - p), _right);
        if (fx.Type == Kind.Arrow)
        {
            if (fx.Sprite is ProjectileID.HolyArrow or ProjectileID.JestersArrow)
            {
                Vector3 tail = p - dir * Math.Min(3f, fx.Age * fx.Speed);
                Streak(p, tail, 0.065f, new Color(255, 149, 183) * 0.72f, Color.Transparent);
                Streak(p, tail, 0.028f, Gold, Color.Transparent);
            }
            if (tex == null)
            {
                Storm(fx, true);
                return;
            }
            Flush(gd);
            Vector3 side = across * (tex.Width / 22f), along = dir * (tex.Height / 22f);
            Quad(p + along - side, p + along + side, p - along + side, p - along - side, Color.White, Color.White);
        }
        else
        {
            if (tex == null)
            {
                Crescent(fx);
                return;
            }
            Flush(gd);
            TerraPose(fx, out var center, out var lead, out var span, out float radius);
            bool slash = fx.Type == Kind.Slash;
            float fade = slash
                ? MathHelper.SmoothStep(0f, 1f, fx.Age / 0.035f) * MathHelper.SmoothStep(0f, 1f, (fx.Life - fx.Age) / 0.075f)
                : MathHelper.SmoothStep(0f, 1f, Vector3.Distance(_eye, p) / 1.6f)
                    * MathHelper.SmoothStep(0f, 1f, (fx.Life - fx.Age) / 0.25f);
            Vector3 bow = Bow(lead, span) * radius;

            void Layer(int frame, float scale, float offset, Color tint)
            {
                Vector3 mid = center + lead * (offset * radius);
                Vector3 x = lead * (radius * scale), y = span * (radius * scale);
                Vector3 previous = mid + y + bow;
                for (int i = 1; i <= 8; i++)
                {
                    float t = 1f - i * 0.25f;
                    Vector3 next = mid + y * t + bow * (t * t);
                    Quad(previous - x, previous + x, next + x, next - x, tint, tint,
                        (frame + (i - 1) / 8f) / 4f, (frame + i / 8f) / 4f);
                    previous = next;
                }
            }

            // Additive uses SourceAlpha, so scale only alpha for these passes.
            Color Glow(Color color, float strength)
            {
                color.A = (byte)(255f * strength * fade);
                return color;
            }

            gd.SamplerStates[0] = SamplerState.LinearClamp;
            gd.BlendState = BlendState.AlphaBlend;
            Layer(0, 1.035f, -0.11f, new Color(18, 120, 238) * (0.48f * fade));
            Layer(0, 1f, -0.016f, new Color(38, 225, 95) * (0.58f * fade));
            Flush(gd, tex);
            gd.BlendState = BlendState.Additive;
            Layer(1, 0.98f, -0.04f + 0.023f * MathF.Sin(fx.Age * 16f), Glow(new Color(135, 255, 76), 0.42f));
            Layer(3, 1.016f, 0f, Glow(new Color(60, 255, 130), 0.65f));
            Layer(3, 1f, 0f, Glow(new Color(235, 255, 245), 1f));
            Flush(gd, tex);
            gd.SamplerStates[0] = SamplerState.PointClamp;

            for (int i = 0; i < 4; i++)
            {
                float angle = i switch { 0 => 0f, 1 => 0.48f, 2 => -0.42f, _ => -0.84f };
                float pulse = 0.5f + 0.5f * MathF.Sin(fx.Age * 18f + i * 2.4f);
                float size = (i == 0 ? 0.55f + 0.4f * pulse : 0.3f + 0.25f * pulse) * radius / 2.48f;
                TerraFlare(Rim(center, lead, span, radius, angle), size, fade, fx.Age * 1.3f + i * 0.15f);
            }
            return;
        }
        Flush(gd, tex);
    }

    private static void Crescent(Fx fx)
    {
        Vector3 p = fx.Position, d = fx.Direction;
        Basis(d, out var u, out var v);
        Vector3 sweep = Radial(u, v, 1.15f + 0.38f * MathF.Sin(fx.Age * 5));
        Vector3 normal = Vector3.Cross(d, sweep);
        Vector3 Arc(float t) => p + sweep * (2.7f * t) - d * (1.85f * t * t)
            + normal * (0.38f * MathF.Sin(t * 3));
        for (int i = 0; i < 28; i++)
        {
            float t = i / 14f - 1, next = t + 1 / 14f;
            Vector3 a = Arc(t), b = Arc(next);
            float wa = 1 - t * t, wb = 1 - next * next;
            Quad(a, a - d * wa * 1.15f, b - d * wb * 1.15f, b, Mint * 0.46f, Mint * 0.46f);
            float w = Math.Max(0.012f, (wa + wb) * 0.5f);
            Tube(a, b, 0.25f * w, Mint * 0.31f, Mint * 0.31f);
            Tube(a, b, 0.086f * w, new Color(255, 232, 127), Gold);
            Streak(a, b, 0.033f, Color.White, Color.White);
        }
        for (int i = 0; i < 19; i++)
        {
            float f = (i / 19f + fx.Age * 1.9f) % 1;
            Vector3 a = p + Radial(u, v, i * 2.4f + f * 5) * (0.35f + f * 1.85f) - d * (f * 3.7f);
            Streak(a, a - d * 0.39f, 0.045f, Mint * (1 - f), Color.Transparent);
        }
        float pulse = fx.Age * 3 % 1;
        Ring(p - d * pulse, d, 0.35f + pulse * 1.75f, 0.04f, Gold * (1 - pulse));
    }

    private static void Storm(Fx fx, bool creative)
    {
        float t = Math.Clamp(fx.Age / fx.Life, 0, 1);
        Vector3 p = fx.Position;
        if (fx.Type == Kind.Rift)
        {
            if (!creative) return;
            float glow = MathF.Sin(t * MathHelper.Pi);
            Ring(p, Vector3.Up, 1.6f + t * 0.36f, 0.08f, Gold * glow);
            Ring(p, Vector3.Up, 1.45f, 0.032f, Color.White * glow);
            for (int i = 0; i < 12; i++)
                Star(p + Radial(Vector3.UnitX, Vector3.UnitZ, i * MathF.Tau / 12 + t) * 1.6f, 0.26f, Gold * glow);
        }
        else if (fx.Type == Kind.Arrow)
        {
            Vector3 tail = p - fx.Direction * Math.Min(5, fx.Age * fx.Speed);
            Tube(p, tail, 0.15f, Ice * 0.59f, Color.Transparent);
            Streak(p, tail, 0.053f, Gold, Color.Transparent);
            Tube(p, p - fx.Direction * 1.1f, 0.038f, Color.White, Gold);
            Star(p, 0.34f, Color.White);
        }
        else
        {
            Star(p, 0.82f * (1 - t), Color.White);
            if (creative)
                Ring(p + Vector3.Up * 0.06f, Vector3.Up, 0.12f + 1.85f * t, 0.067f * (1 - t), Gold * (1 - t));
            for (int i = 0; i < 7; i++)
            {
                Vector3 offset = Radial(Vector3.UnitX, Vector3.UnitZ, i * 2.4f) * t
                    + Vector3.Up * (t * (1.1f + i % 3 * 0.55f) - t * t);
                Star(p + offset, 0.19f * (1 - t), creative && i % 2 == 0 ? Ice : Gold);
            }
        }
    }

    private static void Prism(bool creative)
    {
        float length = SandboxHooks.LastPrismLength;
        if (length <= 0) return;
        float charge = Math.Clamp(SandboxHooks.LastPrismCharge, 0, 1);
        Vector3 start = SandboxHooks.LastPrismOrigin, dir = Unit(SandboxHooks.LastPrismDir, Vector3.Forward);
        Vector3 end = start + dir * length;
        if (Vector3.DistanceSquared(_eye, start) < 4.5f)
        {
            start += dir * 1.15f + _right * 0.42f - _up * 0.24f;
            dir = Unit(end - start, dir);
            length = Vector3.Distance(start, end);
        }
        float focusDistance = MathF.Min(length, 2.2f);
        Basis(dir, out var u, out var v);
        float phase = _time * 5;
        if (creative)
        {
            for (int i = 0; i < 6; i++)
            {
                Vector3 a = start + Radial(u, v, phase + i * MathF.Tau / 6) * 0.22f;
                Vector3 b = start + Radial(u, v, phase + (i + 1) * MathF.Tau / 6) * 0.22f;
                Quad(a, b, start + dir * 0.61f, start + dir * 0.61f, Spectrum[i], Color.White);
                Quad(b, a, start - dir * 0.38f, start - dir * 0.38f, Spectrum[i], Spectrum[i] * 0.52f);
                float offset = 0.45f + i * 1.15f;
                if (offset <= length)
                    Ring(start + dir * offset, dir + Radial(u, v, phase + i * MathF.Tau / 6) * 0.12f,
                        0.38f + i * 0.14f, 0.016f, Spectrum[i] * 0.75f, segments: 18);
            }
        }
        float focus = MathHelper.SmoothStep(0, 1, (charge - 0.6f) / 0.4f);
        if (!creative)
        {
            Vector3 convergence = start + dir * focusDistance;
            for (int i = 0; i < 6; i++)
            {
                Vector3 source = start + Radial(u, v, phase + i * MathF.Tau / 6) * 0.23f;
                Color color = Spectrum[i];
                Streak(source, convergence, 0.095f, color * 0.38f, color * 0.38f);
                Streak(source, convergence, 0.045f, color, color);
            }
            Star(convergence, 0.32f, Color.White);
            if (length > focusDistance)
            {
                Tube(convergence, end, 0.035f + 0.019f * focus, Color.White, Color.White, 8);
                Star(end - dir * 0.05f, 0.45f + 0.2f * focus, Color.White);
            }
            return;
        }
        int segments = Math.Clamp((int)(length * 0.65f), 10, 28);
        for (int i = 0; i < 6; i++)
        {
            float angle = phase + i * MathF.Tau / 6;
            Vector3 Point(float f)
            {
                float radius = (1 - charge) * (0.23f + f * length * 0.082f)
                    + 0.22f * charge;
                float twist = f * length * (0.87f - charge * 0.68f);
                return start + dir * (f * length) + Radial(u, v, angle - twist) * radius;
            }
            Color color = Spectrum[i];
            Color glow = color * 0.38f;
            Vector3 a = Point(0);
            for (int j = 1; j <= segments; j++)
            {
                Vector3 b = Point((float)j / segments);
                Streak(a, b, 0.21f, glow, glow);
                Streak(a, b, 0.08f, color, color);
                a = b;
            }
        }
        if (focus > 0)
        {
            float coreRadius = 0.31f * focus * Math.Clamp(length / 8f, 0.35f, 1f);
            Tube(start, end, coreRadius, Color.White * focus, Color.White * focus, sides: 8);
            Star(end - dir * 0.05f, 2.4f * focus, Color.White);
            for (int i = 0; i < 12; i++)
                Streak(end - dir * 0.1f, end + Radial(u, v, i * MathF.Tau / 12 + phase)
                    * (focus * (1.5f + i % 2)) - dir * 0.63f, 0.071f, Spectrum[i % 6], Color.Transparent);
        }
    }

    public static void Draw(GraphicsDevice gd, Matrix view, Matrix projection, Player3D player)
    {
        if (Active.Count == 0 && _liveSparks == 0 && !SandboxHooks.LastPrismActive) return;
        WeaponVfxStyle style = TerrariumConfig.Instance?.WeaponVfxMode ?? WeaponVfxStyle.AstraCreative3D;
        bool creative = style == WeaponVfxStyle.AstraCreative3D;
        var blend = gd.BlendState;
        var depth = gd.DepthStencilState;
        var raster = gd.RasterizerState;
        var sampler = gd.SamplerStates[0];
        var texture = gd.Textures[0];
        try
        {
            if (_effect == null || _effect.IsDisposed || _effect.GraphicsDevice != gd)
            {
                _effect?.Dispose();
                _effect = new BasicEffect(gd) { VertexColorEnabled = true, TextureEnabled = true };
                // Keep the same vertex declaration for textured and solid geometry.
                _white?.Dispose();
                _white = new Texture2D(gd, 1, 1);
                _white.SetData(new[] { Color.White });
            }
            _effect.View = view;
            _effect.Projection = projection;
            Matrix camera = Matrix.Invert(view);
            _eye = camera.Translation;
            _right = camera.Right;
            _up = camera.Up;
            gd.BlendState = BlendState.Additive;
            gd.DepthStencilState = DepthStencilState.DepthRead;
            gd.RasterizerState = RasterizerState.CullNone;
            gd.SamplerStates[0] = SamplerState.PointClamp;
            foreach (Fx fx in Active)
            {
                if (fx.Age < 0) continue;
                if (creative && fx.Type == Kind.Slash) continue;
                if (!creative && fx.Type is Kind.Wave or Kind.Slash or Kind.Arrow)
                    Sprite(gd, fx);
                else if (fx.Type == Kind.Wave)
                    Crescent(fx);
                else
                    Storm(fx, creative);
            }
            if (!creative && _liveSparks > 0) DrawSparks();
            if (SandboxHooks.LastPrismActive) Prism(creative);
            Flush(gd);
        }
        finally
        {
            _count = 0;
            gd.BlendState = blend;
            gd.DepthStencilState = depth;
            gd.RasterizerState = raster;
            gd.SamplerStates[0] = sampler;
            gd.Textures[0] = texture;
        }
    }
}
