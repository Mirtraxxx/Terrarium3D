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
    private enum Kind { Wave, Slash, Arrow, Impact }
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
    private static Texture2D _beamTex;

    private static Texture2D GetBeamTex(GraphicsDevice gd)
    {
        if (_beamTex == null || _beamTex.IsDisposed || _beamTex.GraphicsDevice != gd)
        {
            _beamTex?.Dispose();
            const int w = 64, h = 1;
            var px = new Color[w * h];
            for (int x = 0; x < w; x++)
            {
                float u = (x + 0.5f) / w * 2f - 1f; // -1..1 across beam width
                float edge = MathF.Max(0f, 1f - MathF.Abs(u));
                float soft = edge * edge * (3f - 2f * edge);
                byte a = (byte)(255f * soft);
                px[x] = new Color(a, a, a, a);
            }
            _beamTex = new Texture2D(gd, w, h);
            _beamTex.SetData(px);
        }
        return _beamTex;
    }
    private static readonly List<Fx> Active = new();
    private static readonly Color[] Spectrum = [new(255, 73, 211), new(255, 102, 92), new(255, 229, 93),
        new(78, 255, 163), new(58, 224, 255), new(143, 123, 255)];
    private static readonly Color Gold = new(255, 184, 43), Mint = new(26, 255, 141);
    private static Vertex[] _vertices = new Vertex[16384];
    private static int _count;
    private static BasicEffect _effect;
    private static Vector3 _eye, _right, _up;
    private static float _time, _prismSpin;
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
        dir = Unit(dir, Vector3.Forward);
        Add(new Fx { Type = Kind.Slash, Position = origin + dir * 1.1f, Direction = dir,
            Roll = _reverseWave ? -1f : 1f, Life = 0.22f, Sprite = ProjectileID.TerraBlade2Shot });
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
        // Integrate angular velocity so a late cast cannot inherit hours of phase acceleration.
        if (SandboxHooks.LastPrismActive)
        {
            float conv = Math.Clamp(SandboxHooks.LastPrismCharge / 0.85f, 0f, 1f);
            _prismSpin = (_prismSpin + dt * (1.8f + conv * 5.5f)) % MathF.Tau;
        }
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
            if (fx.Type is Kind.Wave or Kind.Slash)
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
        _time = _prismSpin = 0;
    }

    public static void Dispose()
    {
        Reset();
        _effect?.Dispose();
        _effect = null;
        _white?.Dispose();
        _white = null;
        _beamTex?.Dispose();
        _beamTex = null;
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
                Streak(p, p - dir * 1.1f, 0.038f, Color.White, Gold);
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
    }

    private static void StormImpact(Fx fx)
    {
        float t = Math.Clamp(fx.Age / fx.Life, 0, 1);
        Star(fx.Position, 0.82f * (1 - t), Color.White);
        for (int i = 0; i < 7; i++)
        {
            Vector3 offset = Radial(Vector3.UnitX, Vector3.UnitZ, i * 2.4f) * t
                + Vector3.Up * (t * (1.1f + i % 3 * 0.55f) - t * t);
            Star(fx.Position + offset, 0.19f * (1 - t), Gold);
        }
    }

    private static void Triangle(Vector3 a, Vector3 b, Vector3 c, Color ca, Color cb, Color cc)
    {
        if (_count + 3 > _vertices.Length) Array.Resize(ref _vertices, _vertices.Length * 2);
        _vertices[_count++] = new(a, ca, Vector2.Zero);
        _vertices[_count++] = new(b, cb, Vector2.Zero);
        _vertices[_count++] = new(c, cc, Vector2.Zero);
    }

    private static Color Opacity(Color tint, float alpha)
    {
        tint.A = (byte)(255f * Math.Clamp(alpha, 0f, 1f));
        return tint;
    }

    private static void Prism()
    {
        float length = SandboxHooks.LastPrismLength;
        if (length <= 0) return;
        float charge = Math.Clamp(SandboxHooks.LastPrismCharge, 0, 1);
        float ticks = charge * 180f;
        float spreadFrac = 1f - charge; // 1 -> 0 over 180 ticks (exact vanilla Projectile.cs:35990)
        float spinPeriod = ticks < 120f
            ? 20f - 4f * (ticks / 120f)
            : ticks < 180f
                ? 16f - 10f * ((ticks - 120f) / 60f)
                : 1.75f;
        float beamOpacity = ticks < 120f
            ? Math.Max(0.42f, ticks / 120f * 0.72f)
            : ticks < 180f
                ? 0.72f + (ticks - 120f) / 60f * 0.28f
                : 1f;

        Vector3 aimDir = Unit(SandboxHooks.LastPrismDir, Vector3.Forward);
        Vector3 worldStart = SandboxHooks.LastPrismOrigin;
        Vector3 targetPoint = worldStart + aimDir * length;
        bool firstPerson = Vector3.DistanceSquared(_eye, worldStart) < 4.5f;
        // Anchor small prism crystal low-right in first-person so beams never cover the crosshair
        Vector3 start = firstPerson
            ? _eye + aimDir * 1.45f + _right * 0.36f - _up * 0.24f
            : worldStart;
        Vector3 dir = Unit(targetPoint - start, aimDir);
        float distToTarget = Vector3.Distance(start, targetPoint);
        if (distToTarget < 0.05f) return;
        Basis(dir, out var u, out var v);
        Vector3 sideAxis = Unit(Vector3.Cross(dir, _eye - start), _right);
        bool focused = charge >= 0.995f;
        float hueCycle = (_time * 0.45f) % 1f;
        Color mPink = new(255, 70, 210);
        Color mCyan = new(60, 230, 255);

        // Soft glowing beams use _beamTex (smooth 0->1->0 cross-section, zero hard polygon edges)
        Flush(_activeGd);
        _activeGd.SamplerStates[0] = SamplerState.LinearClamp;

        if (!focused)
        {
            float coneAngle = (MathF.PI / 6f) * spreadFrac;
            float cosC = MathF.Cos(coneAngle), sinC = MathF.Sin(coneAngle);
            float outerW = MathHelper.Lerp(0.11f, 0.18f, charge) * (firstPerson ? 0.72f : 1f);
            float innerW = outerW * 0.38f;
            float reach = MathF.Max(length, 48f);

            for (int i = 0; i < 6; i++)
            {
                float num700 = i - 2.5f;
                float theta = (ticks + num700 * spinPeriod) / (spinPeriod * 6f) * MathF.Tau;
                Vector3 radial = Radial(u, v, theta);
                Vector3 bDir = Unit(dir * cosC + radial * sinC, dir);
                float bLen = reach;
                for (float d = 1.5f; d < reach; d += 0.75f)
                {
                    Vector3 sample = start + bDir * d;
                    int tx = (int)MathF.Floor(sample.X), ty = (int)MathF.Floor(-sample.Y), tz = (int)MathF.Floor(sample.Z);
                    if (World3D.InBounds(tx, ty, tz) && World3D.IsSolid(tx, ty, tz)) { bLen = d; break; }
                }
                Vector3 bEnd = start + bDir * bLen;
                float hue = (i / 6f + hueCycle) % 1f;
                int idx = (int)(hue * 6f) % 6;
                float frac = hue * 6f - (int)(hue * 6f);
                Color tint = Color.Lerp(Spectrum[idx], Spectrum[(idx + 1) % 6], frac);
                // Taper slightly narrower right at the crystal so it exits cleanly
                Streak(start, bEnd, outerW, Opacity(tint, beamOpacity * 0.65f), Opacity(tint, beamOpacity * 0.55f));
                Streak(start, bEnd, innerW, Opacity(Color.White, beamOpacity * 0.80f), Opacity(Color.White, beamOpacity * 0.70f));
            }
            Flush(_activeGd, GetBeamTex(_activeGd));
        }
        else
        {
            float beamEndLen = MathF.Max(distToTarget, 48f);
            for (float d = 1.5f; d < beamEndLen; d += 0.6f)
            {
                Vector3 sample = start + dir * d;
                int tx = (int)MathF.Floor(sample.X), ty = (int)MathF.Floor(-sample.Y), tz = (int)MathF.Floor(sample.Z);
                if (World3D.InBounds(tx, ty, tz) && World3D.IsSolid(tx, ty, tz)) { beamEndLen = d; break; }
            }
            Vector3 end = start + dir * beamEndLen;
            float pulse = 0.5f + 0.5f * MathF.Sin(_time * 8f);
            // Smooth cylindrical beam: slightly wider away from the eye so it reads as a beam, never a paper plane
            float wStart = (firstPerson ? 0.14f : 0.42f) * (0.96f + 0.06f * pulse);
            float wEnd = (firstPerson ? 0.40f : 0.42f) * (0.96f + 0.06f * pulse);

            // Soft outer magenta & cyan glow ribbons shifted gently perpendicular to view
            Vector3 offS = sideAxis * (wStart * 0.62f);
            Vector3 offE = sideAxis * (wEnd * 0.62f);
            Streak(start + offS, end + offE, wStart * 1.15f, Opacity(mPink, 0.85f), Opacity(mPink, 0.72f));
            Streak(start - offS, end - offE, wStart * 1.15f, Opacity(mCyan, 0.85f), Opacity(mCyan, 0.72f));
            // Smooth blended white beam core
            Streak(start, end, wStart * 0.85f, Opacity(Color.White, 0.92f), Opacity(Color.White, 0.92f));
            // Second crossed ribbon (perpendicular along view-up) keeps the beam soft and rounded
            Vector3 upBeam = Unit(Vector3.Cross(sideAxis, dir), _up);
            Vector3 uOffS = upBeam * (wStart * 0.55f);
            Vector3 uOffE = upBeam * (wEnd * 0.55f);
            Streak(start + uOffS, end + uOffE, wStart * 0.95f, Opacity(mPink, 0.55f), Opacity(mPink, 0.45f));
            Streak(start - uOffS, end - uOffE, wStart * 0.95f, Opacity(mCyan, 0.55f), Opacity(mCyan, 0.45f));
            Flush(_activeGd, GetBeamTex(_activeGd));

            // Crisp impact flare at the end of the focused beam
            Vector3 hit = end - dir * MathF.Min(0.08f, beamEndLen);
            Star(hit, 0.78f + 0.16f * pulse, Opacity(Color.White, 0.95f));
            Star(hit + sideAxis * 0.22f, 0.46f, Opacity(mPink, 0.75f));
            Star(hit - sideAxis * 0.22f, 0.46f, Opacity(mCyan, 0.75f));
            Flush(_activeGd);
            Lighting.AddLight((int)MathF.Floor(hit.X), (int)MathF.Floor(-hit.Y), 0.95f, 0.88f, 1.15f);
        }

        // Draw the real Last Prism crystal sprite (single frame from the 5-frame vertical sheet!)
        // positioned right behind the beam start so the beam emerges cleanly from its tip.
        _activeGd.SamplerStates[0] = SamplerState.PointClamp;
        _activeGd.BlendState = BlendState.AlphaBlend;
        var prismAsset = TextureAssets.Projectile[ProjectileID.LastPrism];
        Texture2D prismTex = prismAsset?.IsLoaded == true && !prismAsset.Value.IsDisposed ? prismAsset.Value : null;
        if (prismTex != null)
        {
            int frames = Main.projFrames != null && ProjectileID.LastPrism < Main.projFrames.Length && Main.projFrames[ProjectileID.LastPrism] > 0
                ? Main.projFrames[ProjectileID.LastPrism]
                : Math.Max(1, prismTex.Height / Math.Max(1, prismTex.Width));
            int frame = Math.Abs((int)(_prismSpin * 3f)) % frames;
            float fv0 = frame / (float)frames;
            float fv1 = (frame + 1) / (float)frames;
            float frameH = prismTex.Height / (float)frames;
            float cSize = firstPerson ? 0.14f : 0.30f;
            float aspect = frameH / Math.Max(1f, prismTex.Width);
            Vector3 cx = sideAxis * cSize;
            Vector3 cy = Unit(Vector3.Cross(sideAxis, _eye - start), _up) * (cSize * aspect);
            // Offset crystal slightly toward the eye/hand so the beam emerges visibly from the front tip
            Vector3 crystalPos = start - dir * (firstPerson ? 0.18f : 0.24f);
            Color glowTint = Color.Lerp(mCyan, mPink, 0.5f + 0.5f * MathF.Sin(_time * 4f));
            glowTint = new Color((byte)(glowTint.R * 0.65f), (byte)(glowTint.G * 0.65f), (byte)(glowTint.B * 0.65f), (byte)110);
            float shift = cSize * 0.16f;
            for (int k = 0; k < 4; k++)
            {
                float ang = k * MathHelper.PiOver2;
                Vector3 o = sideAxis * (MathF.Cos(ang) * shift) + cy * (MathF.Sin(ang) * 0.16f);
                Quad(crystalPos + o - cx + cy, crystalPos + o + cx + cy, crystalPos + o + cx - cy, crystalPos + o - cx - cy, glowTint, glowTint, fv0, fv1);
            }
            Flush(_activeGd, prismTex);
            Quad(crystalPos - cx + cy, crystalPos + cx + cy, crystalPos + cx - cy, crystalPos - cx - cy, Color.White, Color.White, fv0, fv1);
            Flush(_activeGd, prismTex);
        }
        else
        {
            // Faceted coloured crystal fallback when texture isn't loaded (headless)
            float r = firstPerson ? 0.15f : 0.24f;
            Vector3 mid = start - dir * (r * 0.9f);
            Vector3 back = start - dir * (r * 1.9f);
            for (int i = 0; i < 6; i++)
            {
                float a0 = _prismSpin + i * MathF.Tau / 6f, a1 = a0 + MathF.Tau / 6f;
                Vector3 p0 = mid + Radial(u, v, a0) * (r * 0.65f);
                Vector3 p1 = mid + Radial(u, v, a1) * (r * 0.65f);
                Color tint = Spectrum[i];
                Triangle(p0, p1, start, Opacity(tint, 0.9f), Opacity(tint, 0.9f), Opacity(Color.Lerp(tint, Color.White, 0.45f), 0.95f));
                Triangle(p1, p0, back, Opacity(tint, 0.75f), Opacity(tint, 0.75f), Opacity(tint, 0.55f));
            }
            Flush(_activeGd);
        }
        _activeGd.BlendState = BlendState.Additive;
    }

    private static GraphicsDevice _activeGd;

    public static void Draw(GraphicsDevice gd, Matrix view, Matrix projection, Player3D player)
    {
        if (Active.Count == 0 && _liveSparks == 0 && !SandboxHooks.LastPrismActive) return;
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
                if (fx.Type is Kind.Wave or Kind.Slash or Kind.Arrow)
                    Sprite(gd, fx);
                else
                    StormImpact(fx);
            }
            if (_liveSparks > 0) DrawSparks();
            if (SandboxHooks.LastPrismActive) { _activeGd = gd; Prism(); _activeGd = null; }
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
