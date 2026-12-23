using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Vertex = Microsoft.Xna.Framework.Graphics.VertexPositionColor;

namespace Terrarium3D;

public enum MobilityJumpKind
{
    Cloud,
    Blizzard,
    Sandstorm,
    Fart,
    Tsunami,
    Other
}

public static class MobilityVfx3D
{
    private enum Shape { Puff, Streak, Star, Drop }

    private struct Particle
    {
        public Vector3 Pos, Velocity, Center;
        public Color Tint;
        public Shape Shape;
        public float Size, Life, Age, Gravity, Spin;
    }

    private struct Ring
    {
        public Vector3 Pos, U, V, Axis;
        public Color Tint;
        public float Radius, Width, Age, Life, Sweep, Pitch, Phase;
    }

    private const int Segments = 32;
    private static readonly Particle[] Particles = new Particle[256];
    private static readonly Ring[] Rings = new Ring[24];
    // Eight triangles per puff, two per ribbon segment.
    private static readonly Vertex[] Vertices = new Vertex[Particles.Length * 24 + Rings.Length * Segments * 6];
    private static int _particle, _ring, _count;
    private static float _wingBeat;
    private static BasicEffect _effect;
    private static Vector3 _eye, _right, _up;
    private static readonly Color Ice = new(114, 229, 255), Gold = new(255, 192, 48);

    private static float Rand(float min, float max) => min + Random.Shared.NextSingle() * (max - min);
    private static Vector3 Unit(Vector3 v, Vector3 fallback) =>
        v.LengthSquared() > 0.00001f ? Vector3.Normalize(v) : fallback;

    private static Vector3 Side(Vector3 axis) =>
        Vector3.Normalize(Vector3.Cross(axis, MathF.Abs(axis.Y) > .95f ? Vector3.UnitX : Vector3.Up));

    private static Vector3 Radial(Vector3 u, Vector3 v, float angle) =>
        u * MathF.Cos(angle) + v * MathF.Sin(angle);

    private static void Emit(Vector3 pos, Vector3 velocity, Color tint, Shape shape, float size,
        float life, float gravity = 0, float spin = 0, Vector3 center = default)
    {
        Particles[_particle] = new Particle { Pos = pos, Velocity = velocity, Tint = tint,
            Shape = shape, Size = size, Life = life, Gravity = gravity, Spin = spin, Center = center };
        _particle = (_particle + 1) % Particles.Length;
    }

    private static void Arc(Vector3 pos, Vector3 axis, Color tint, float radius, float width,
        float life, float sweep = MathF.Tau, float pitch = 0, float phase = 0)
    {
        Vector3 u = Side(axis);
        Rings[_ring] = new Ring { Pos = pos, Axis = axis, U = u, V = Vector3.Cross(axis, u),
            Tint = tint, Radius = radius, Width = width, Life = life, Sweep = sweep, Pitch = pitch, Phase = phase };
        _ring = (_ring + 1) % Rings.Length;
    }

    public static void SpawnDoubleJump(Vector3 feetPos, MobilityJumpKind kind)
    {
        Vector3 p = feetPos + Vector3.Up * .08f;
        Color tint = kind switch
        {
            MobilityJumpKind.Cloud => new Color(210, 235, 255),
            MobilityJumpKind.Blizzard => Ice,
            MobilityJumpKind.Sandstorm => new Color(241, 163, 52),
            MobilityJumpKind.Fart => new Color(146, 235, 31),
            MobilityJumpKind.Tsunami => new Color(35, 192, 255),
            _ => new Color(185, 255, 227)
        };
        int n = 10;
        if (kind == MobilityJumpKind.Sandstorm)
        {
            n = 16;
            Arc(p, Vector3.Up, tint, 1.05f, .14f, .54f, MathF.Tau, .65f);
            Arc(p + Vector3.Up * .55f, Vector3.Up, Gold, 1.65f, .11f, .6f, MathF.Tau, .8f, MathF.PI);
        }
        else if (kind == MobilityJumpKind.Blizzard)
        {
            n = 14;
            Arc(p, Vector3.Up, tint, 1.55f, .09f, .43f, 5.9f, .28f);
        }
        else
        {
            if (kind == MobilityJumpKind.Tsunami) n = 14;
            Arc(p, Vector3.Up, tint, 1.35f, kind == MobilityJumpKind.Cloud ? .22f : .1f, .39f);
        }

        for (int i = 0; i < n; i++)
        {
            Vector3 d = Radial(Vector3.UnitX, Vector3.UnitZ, MathF.Tau * i / n);
            Vector3 start = p + d * Rand(.18f, .36f);
            Vector3 drift = d * Rand(1.3f, 3f);
            float life = Rand(.38f, .64f);
            Color light = i % 2 == 0 ? tint : Color.White;
            switch (kind)
            {
                case MobilityJumpKind.Cloud:
                    Emit(start, drift + Vector3.Up * Rand(.35f, 1.5f), light, Shape.Puff, Rand(.26f, .43f), life);
                    break;
                case MobilityJumpKind.Blizzard:
                    Emit(start + Vector3.Up * .32f, drift + Vector3.Down * Rand(.1f, .65f),
                        light, Shape.Star, .12f, life, .7f, 5f, p);
                    break;
                case MobilityJumpKind.Sandstorm:
                    Emit(start, drift + Vector3.Up * Rand(1, 3.4f), i % 2 == 0 ? tint : new Color(255, 221, 151),
                        Shape.Streak, .32f, life, 2f, 9f, p);
                    break;
                case MobilityJumpKind.Fart:
                    Emit(start, drift * .72f + Vector3.Up * Rand(.3f, 1.8f), i % 2 == 0 ? tint : new Color(178, 190, 23),
                        Shape.Puff, Rand(.31f, .54f), life + .15f);
                    Emit(start, drift + Vector3.Up * Rand(1, 2.4f), new Color(220, 255, 53), Shape.Puff, .1f, life);
                    break;
                case MobilityJumpKind.Tsunami:
                    Emit(start, drift + Vector3.Up * Rand(2, 5), tint, Shape.Drop, .14f, life, 12f);
                    Emit(start, drift * .7f + Vector3.Up * Rand(1, 3), light, Shape.Puff, .085f, life);
                    break;
                default:
                    Emit(start, drift + Vector3.Up, light, Shape.Star, .1f, life);
                    break;
            }
        }
    }

    public static void SpawnFlightTrail(Vector3 pos, Vector3 vel, bool isWings, bool isRocket)
    {
        Vector3 back = Unit(new Vector3(-vel.X, 0, -vel.Z), Vector3.Backward);
        Vector3 side = Side(back);
        Vector3 p = pos + Vector3.Down * .4f;
        for (int i = -1; i <= 1; i += 2)
        {
            if (isWings)
            {
                Vector3 wing = p + back * .42f + side * (i * Rand(.38f, .92f));
                Emit(wing, back * 1.6f + Vector3.Down * Rand(.7f, 2), i < 0 ? Ice : new Color(255, 244, 198),
                    Shape.Streak, .21f, .34f);
            }
            if (isRocket)
            {
                Vector3 boot = p + side * (i * .18f);
                Emit(boot, Vector3.Down * Rand(4, 7), new Color(255, 104, 20), Shape.Streak, .34f, .19f);
                Emit(boot, Vector3.Down * 3, new Color(255, 247, 156), Shape.Streak, .19f, .13f);
                Emit(boot + Vector3.Down * .35f, side * (i * Rand(.3f, 1.4f)) + Vector3.Up * Rand(.4f, 1.7f),
                    Gold, Shape.Star, .055f, .33f);
            }
        }
        if (isWings && _wingBeat <= 0)
        {
            float phase = MathF.Atan2(-back.X, -back.Z) - 1.25f;
            Arc(p, Vector3.Up, Ice * .55f, 1.45f, .06f, .32f, 2.5f, 0, phase);
            _wingBeat = .16f;
        }
    }

    private static Color DashColor(int type) => type switch
    {
        1 => new Color(185, 233, 255),
        2 => new Color(255, 36, 60),
        3 => new Color(255, 103, 15),
        5 => new Color(255, 63, 217),
        _ => new Color(117, 179, 255)
    };

    public static void SpawnDashBurst(Vector3 pos, Vector3 dashDir, int dashType)
    {
        Vector3 dir = Unit(dashDir, Vector3.Forward);
        Vector3 u = Side(dir), v = Vector3.Cross(dir, u);
        Color tint = DashColor(dashType);
        Color accent = dashType switch { 2 => new Color(255, 247, 216), 3 => Gold, 5 => Ice, _ => Color.White };
        Arc(pos + dir * .32f, Unit(dir + Vector3.Up * .13f, dir), tint, 1.35f, .085f, .26f);
        if (dashType == 2)
            Arc(pos + dir * .86f, dir, accent, 1.05f, .19f, .22f, 3.5f, 0, -3.32f);
        for (int i = 0; i < 18; i++)
        {
            Vector3 d = Radial(u, v, i * MathF.Tau / 18);
            Vector3 start = pos + d * Rand(.32f, .85f);
            Emit(start, d * .8f - dir * Rand(4, 11), i % 3 == 0 ? accent : tint,
                Shape.Streak, Rand(.39f, .9f), Rand(.16f, .29f));
            if (dashType == 1 && i % 3 == 0)
                Emit(start, d - dir, Color.LightGray, Shape.Puff, .29f, .36f);
            if (dashType == 5)
                Emit(start, d * 3 - dir * 2, i % 2 == 0 ? Ice : tint, Shape.Star, .13f, .37f);
        }
    }

    public static void SpawnBashImpact(Vector3 pos, int dashType)
    {
        Color tint = DashColor(dashType);
        Arc(pos, Vector3.Up, tint, 2.3f, .2f, .32f);
        Arc(pos, Vector3.Forward, Gold, 1.68f, .12f, .24f);
        for (int i = 0; i < 32; i++)
        {
            float y = (i + .5f) / 16 - 1;
            Vector3 dir = Radial(Vector3.UnitX, Vector3.UnitZ, i * 2.4f) * MathF.Sqrt(1 - y * y) + Vector3.Up * y;
            Emit(pos, dir * Rand(5, 12), i % 4 == 0 ? Color.White : i % 2 == 0 ? Gold : tint,
                Shape.Streak, Rand(.18f, .47f), Rand(.18f, .39f), 7);
        }
    }

    public static void Update(float dt)
    {
        if (dt <= 0) return;
        _wingBeat = MathF.Max(0, _wingBeat - dt);
        foreach (ref Particle p in Particles.AsSpan())
        {
            if (p.Age >= p.Life) continue;
            p.Age += dt;
            p.Velocity.Y -= p.Gravity * dt;
            p.Pos += p.Velocity * dt;
            if (p.Spin != 0)
            {
                Matrix rotation = Matrix.CreateRotationY(p.Spin * dt);
                p.Pos = p.Center + Vector3.Transform(p.Pos - p.Center, rotation);
                p.Velocity = Vector3.Transform(p.Velocity, rotation);
            }
        }
        foreach (ref Ring r in Rings.AsSpan())
            if (r.Age < r.Life) r.Age += dt;
    }

    private static float Visibility(Vector3 pos) =>
        MathHelper.SmoothStep(0, 1, Math.Clamp((Vector3.Distance(pos, _eye) - .45f) / .65f, 0, 1));

    private static void Triangle(Vector3 a, Color ca, Vector3 b, Color cb, Vector3 c, Color cc)
    {
        Vertices[_count++] = new Vertex(a, ca);
        Vertices[_count++] = new Vertex(b, cb);
        Vertices[_count++] = new Vertex(c, cc);
    }

    private static void Diamond(Vector3 pos, Vector3 axis, Vector3 width, Color tint)
    {
        Vector3 a = pos - width, b = pos + width;
        Triangle(a, tint, b, tint, pos + axis, Color.Transparent);
        Triangle(a, tint, b, tint, pos - axis, Color.Transparent);
    }

    private static void DrawParticle(in Particle p)
    {
        float t = p.Age / p.Life;
        float alpha = (1 - t * t) * Visibility(p.Pos);
        if (alpha <= 0) return;
        Color tint = p.Tint * alpha;
        float size = p.Size * (1 - .4f * t);
        if (p.Shape == Shape.Puff)
        {
            float radius = p.Size * (.8f + t);
            Vector3 prev = p.Pos + _right * radius;
            for (int i = 1; i <= 8; i++)
            {
                Vector3 next = p.Pos + Radial(_right, _up, i * MathF.Tau / 8) * radius;
                Triangle(p.Pos, tint * .8f, prev, Color.Transparent, next, Color.Transparent);
                prev = next;
            }
        }
        else if (p.Shape == Shape.Star)
        {
            float angle = 6 * p.Age + .4f;
            size *= .8f + .3f * MathF.Cos(32 * p.Age + p.Life * 41);
            Vector3 x = Radial(_right, _up, angle) * size;
            Vector3 y = Radial(_up, -_right, angle) * size;
            Diamond(p.Pos, x, y * .19f, tint);
            Diamond(p.Pos, y, x * .19f, tint);
        }
        else
        {
            Vector3 velocity = p.Velocity + Vector3.Cross(Vector3.Up, p.Pos - p.Center) * p.Spin;
            Vector3 dir = Unit(velocity, _up);
            Vector3 width = Unit(Vector3.Cross(dir, _eye - p.Pos), _right);
            Diamond(p.Pos, dir * size, width * (size * (p.Shape == Shape.Drop ? .44f : .115f)), tint);
        }
    }

    private static void DrawRing(in Ring r)
    {
        float t = r.Age / r.Life;
        float radius = r.Radius * (1 - .76f * (1 - t) * (1 - t));
        float phase = r.Phase + (r.Pitch == 0 ? 0 : t * 5);
        Vector3 prevA = default, prevB = default;
        Color prevColor = default;
        for (int i = 0; i <= Segments; i++)
        {
            float f = (float)i / Segments;
            Vector3 d = Radial(r.U, r.V, phase + r.Sweep * f);
            Vector3 point = r.Pos + d * radius + r.Axis * (r.Pitch * f);
            float taper = r.Sweep < MathF.Tau || r.Pitch != 0 ? MathF.Sin(MathF.PI * f) : 1;
            Vector3 offset = Unit(Vector3.Cross(Vector3.Cross(r.Axis, d), _eye - point), d)
                * (r.Width * taper * (1 - t * .6f));
            Vector3 a = point - offset, b = point + offset;
            Color color = r.Tint * ((1 - t) * Visibility(point) * taper);
            if (i > 0)
            {
                Triangle(prevA, prevColor, prevB, prevColor, a, color);
                Triangle(prevB, prevColor, a, color, b, color);
            }
            prevA = a;
            prevB = b;
            prevColor = color;
        }
    }

    public static void Draw(GraphicsDevice gd, Matrix view, Matrix projection, Player3D player)
    {
        Matrix camera = Matrix.Invert(view);
        _eye = camera.Translation;
        _right = camera.Right;
        _up = camera.Up;
        _count = 0;
        foreach (ref Ring r in Rings.AsSpan())
            if (r.Age < r.Life) DrawRing(r);
        foreach (ref Particle p in Particles.AsSpan())
            if (p.Age < p.Life) DrawParticle(p);
        if (_count == 0) return;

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
                _effect = new BasicEffect(gd) { VertexColorEnabled = true, TextureEnabled = false };
            }
            _effect.View = view;
            _effect.Projection = projection;
            gd.BlendState = BlendState.AlphaBlend;
            gd.DepthStencilState = DepthStencilState.DepthRead;
            gd.RasterizerState = RasterizerState.CullNone;
            _effect.CurrentTechnique.Passes[0].Apply();
            gd.DrawUserPrimitives(PrimitiveType.TriangleList, Vertices, 0, _count / 3);
        }
        finally
        {
            gd.BlendState = blend;
            gd.DepthStencilState = depth;
            gd.RasterizerState = raster;
            gd.SamplerStates[0] = sampler;
            gd.Textures[0] = texture;
        }
    }

    public static void Reset()
    {
        Array.Clear(Particles, 0, Particles.Length);
        Array.Clear(Rings, 0, Rings.Length);
        _particle = _ring = _count = 0;
        _wingBeat = 0;
    }

    public static void Dispose()
    {
        Reset();
        _effect?.Dispose();
        _effect = null;
    }
}
