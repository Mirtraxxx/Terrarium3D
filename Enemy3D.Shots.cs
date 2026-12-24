using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;

namespace Terrarium3D;

// What the later bosses shoot, drawn as large as it hits. Other shots are all drawn one size.
public static partial class Enemy3D
{
    internal static bool IsBossShot(int type) => type is ProjectileID.Sharknado or ProjectileID.SharknadoBolt or ProjectileID.Cthulunado
        or ProjectileID.QueenSlimeGelAttack or ProjectileID.QueenSlimeSmash
        or >= ProjectileID.CultistBossIceMist and <= ProjectileID.CultistBossFireBallClone or ProjectileID.CultistRitual
        or ProjectileID.AncientDoomProjectile
        or ProjectileID.SeedPlantera or ProjectileID.PoisonSeedPlantera or ProjectileID.ThornBall
        or ProjectileID.Fireball or ProjectileID.EyeBeam
        or >= ProjectileID.HallowBossLastingRainbow and <= ProjectileID.HallowBossDeathAurora or ProjectileID.FairyQueenLance or ProjectileID.FairyQueenSunDance
        or ProjectileID.PhantasmalEye or ProjectileID.PhantasmalSphere or ProjectileID.PhantasmalDeathray or ProjectileID.PhantasmalBolt or ProjectileID.MoonLeech;

    // How far a shot reaches in depth, px, where that is not the smaller of its sides.
    internal static float ShotDepth(Projectile p) => p.type switch
    {
        ProjectileID.Sharknado or ProjectileID.Cthulunado => p.width * 0.7f, // round, and drawn so
        ProjectileID.CultistBossIceMist when p.ai[1] != 1f => 30f, // a shard of it
        ProjectileID.FairyQueenSunDance => 40f * p.scale, // a ray is round
        ProjectileID.PhantasmalDeathray => 36f * p.scale,
        _ => Math.Min(p.width, p.height),
    };

    public static bool DrawBossShot(GraphicsDevice gd, AlphaTestEffect effect, Projectile p, Vector3 right, Color light)
    {
        if (!IsBossShot(p.type))
            return false;
        int cutoff = effect.ReferenceAlpha;
        DepthStencilState depth = gd.DepthStencilState;
        CompareFunction test = effect.AlphaFunction;
        effect.ReferenceAlpha = 0; // they fade in and out
        gd.DepthStencilState = DepthStencilState.DepthRead;
        effect.AlphaFunction = CompareFunction.Always; // what is only light adds up, and has no alpha
        bool drawn = DrawFigure(gd, effect, p, light);
        effect.AlphaFunction = test;
        if (!drawn && PictureOf(p) is { } tex)
        {
            Color shade = p.GetAlpha(light);
            if (shade.A == 255)
                gd.DepthStencilState = depth;
            ShotQuad(p, right, tex.Width, tex.Height, shade, Quads);
            Draw(gd, effect, tex, 6);
        }
        effect.ReferenceAlpha = cutoff;
        gd.DepthStencilState = depth;
        return true;
    }

    // Those that are not one picture at one place.
    private static bool DrawFigure(GraphicsDevice gd, AlphaTestEffect effect, Projectile p, Color light)
    {
        switch (p.type)
        {
            case ProjectileID.QueenSlimeSmash:
                DrawShock(gd, effect, p, NPC.AI_121_QueenSlime_GetDustColor());
                return true;
            case ProjectileID.CultistRitual:
                DrawRitual(gd, effect, p, p.GetAlpha(light));
                return true;
            case ProjectileID.CultistBossIceMist when p.ai[1] != 1f:
                DrawShards(gd, effect, p, p.GetAlpha(light));
                return true;
            case ProjectileID.CultistBossLightningOrbArc:
                DrawBolt(gd, effect, p);
                return true;
            case ProjectileID.FairyQueenLance:
                DrawLance(gd, effect, p);
                return true;
            case ProjectileID.FairyQueenSunDance:
                DrawRay(gd, effect, p);
                return true;
            case ProjectileID.HallowBossLastingRainbow:
                DrawRibbon(gd, effect, p, p.AI_173_GetColor(), 0.55f);
                DrawStar(gd, effect, p);
                return true;
            case ProjectileID.HallowBossRainbowStreak:
                DrawRibbon(gd, effect, p, p.AI_171_GetColor() * Rise(0f, 20f, p.timeLeft), 0.35f);
                DrawSparkle(gd, effect, p);
                return true;
            case ProjectileID.PhantasmalDeathray:
                DrawDeathray(gd, effect, p);
                return true;
            case ProjectileID.PhantasmalSphere or ProjectileID.PhantasmalEye or ProjectileID.PhantasmalBolt:
                DrawPhantasm(gd, effect, p, p.GetAlpha(light));
                return true;
            case ProjectileID.MoonLeech:
                DrawTongue(gd, effect, p, light);
                return true;
            case ProjectileID.HallowBossDeathAurora:
                DrawAurora(gd, effect, p);
                return true;
        }
        return false;
    }

    // ---- the Cultist's (Main.DrawProj_Inner) ----

    // A picture lying in the plane of its shot, turned within it.
    private static void InPlane(Vector3 center, Vector3 heading, float turn, Rectangle frame, Texture2D tex, float scale, Color shade)
    {
        (float sin, float cos) = MathF.SinCos(turn);
        Picture(center, (heading * cos - Vector3.Up * sin) * (frame.Width * scale / 32f), (heading * sin + Vector3.Up * cos) * (frame.Height * scale / 32f),
            frame, tex.Width, tex.Height, shade, Quads);
    }

    private static Texture2D PictureOf(Projectile p)
    {
        if (!TextureAssets.Projectile[p.type].IsLoaded)
            Main.instance?.LoadProjectile(p.type);
        return TextureAssets.Projectile[p.type] is { IsLoaded: true, Value: { IsDisposed: false } tex } ? tex : null;
    }

    private static void DrawRitual(GraphicsDevice gd, AlphaTestEffect effect, Projectile p, Color shade)
    {
        if (PictureOf(p) is not { } ring || TextureAssets.Extra[ExtrasID.CultistRitual] is not { IsLoaded: true, Value: var star })
            return;
        Vector3 center = ShotCenter(p), heading = Projectile3D.Heading(p);
        for (int i = 0; i < 4; i++)
        {
            Texture2D tex = i % 2 == 0 ? ring : star;
            InPlane(center, heading, i % 2 == 0 ? p.rotation : -p.rotation, tex.Bounds, tex, i < 2 ? p.scale : p.scale * 0.42f, shade);
            Draw(gd, effect, tex, 6);
        }
    }

    private static void DrawShards(GraphicsDevice gd, AlphaTestEffect effect, Projectile p, Color shade)
    {
        if (TextureAssets.Extra[ExtrasID.CultistIceshard] is not { IsLoaded: true, Value: var tex })
            return;
        Vector3 center = ShotCenter(p), heading = Projectile3D.Heading(p), eye = Matrix.Invert(effect.View).Translation;
        float turn = MathF.Atan2(p.velocity.Y, p.velocity.X * heading.X + Projectile3D.GetVz(p) * heading.Z), far = p.ai[0] % 45f; // tiles
        int tall = tex.Height / 3;
        for (int i = 0; i < 6; i++)
        {
            (float sin, float cos) = MathF.SinCos(turn + i * MathHelper.TwoPi / 6f);
            Vector3 way = heading * sin + Vector3.Up * cos, at = center + way * far, across = Vector3.Cross(way, eye - at);
            across = across.LengthSquared() > 1e-4f ? Vector3.Normalize(across) : heading;
            Picture(at, across * (tex.Width * p.scale / 32f), way * (-tall * p.scale / 32f), new Rectangle(0, i % 3 * tall, tex.Width, tall), tex.Width, tex.Height, shade, Quads);
            Draw(gd, effect, tex, 6);
        }
    }

    // ---- the Empress's (Main.DrawProj_Inner, DrawProj_FairyQueenLance, DrawMurderAurora) ----

    // The way a shot that lies in its plane points.
    private static Vector3 Points(Projectile p)
    {
        (float sin, float cos) = MathF.SinCos(p.rotation);
        return Projectile3D.Heading(p) * cos - Vector3.Up * sin;
    }

    // A picture whose left end is at `from`, along `way`, turned to the eye about that; px.
    private static void Along(GraphicsDevice gd, AlphaTestEffect effect, Vector3 from, Vector3 way, Vector3 eye, Texture2D tex, Rectangle frame,
        float length, float wide, Color color)
    {
        Vector3 up = Vector3.Cross(way, eye - from), half = way * (length / 32f);
        up = up.LengthSquared() > 1e-4f ? Vector3.Normalize(up) : Vector3.Up;
        float past = Vector3.Distance(eye, from + way * Math.Clamp(Vector3.Dot(eye - from, way), 0f, length / 16f));
        color *= Math.Clamp(past - 0.5f, 0f, 1f); // through the camera it would fill the screen
        Picture(from + half, half, up * (wide / 32f), frame, tex.Width, tex.Height, color, Quads);
        Draw(gd, effect, tex, 6);
    }

    private static void DrawLance(GraphicsDevice gd, AlphaTestEffect effect, Projectile p)
    {
        if (PictureOf(p) is not { } tex)
            return;
        Vector3 eye = Matrix.Invert(effect.View).Translation, center = ShotCenter(p), way = Points(p);
        float t = p.localAI[0], strong = Rise(10f, 60f, t), size = MathHelper.Lerp(0.7f, 1f, Rise(55f, 60f, t));
        Color light = p.AI_171_GetColor(), solid = light;
        light.A = 0;
        solid.A /= 2;
        if (Layer(ExtrasID.FairyQueenLance) is { } line) // where it will go
        {
            Color warns = light * (Rise(60f, 55f, t) * Rise(0f, 10f, t));
            Along(gd, effect, center, way, eye, line, line.Bounds, 1800f, 4f, warns);
            Along(gd, effect, center, way, eye, line, line.Bounds, 3600f, 4f, warns * 0.3f);
        }
        void Put(float behind, float scale, Color color)
            => Along(gd, effect, center - way * ((behind + tex.Width * scale / 2f) / 16f), way, eye, tex, tex.Bounds, tex.Width * scale, tex.Height * scale, color);
        if (t >= 60f)
            for (int i = 6; i > 0; i--)
                Put(20f * i, size, light * (strong * (1f - i / 6f)));
        Put(0f, size * 1.2f, solid * strong);
        Color white = Color.White * Rise(0f, 20f, t);
        white.A /= 2;
        Put(0f, size, white);
    }

    private static void DrawRay(GraphicsDevice gd, AlphaTestEffect effect, Projectile p)
    {
        if (PictureOf(p) is not { } tex)
            return;
        Vector3 eye = Matrix.Invert(effect.View).Translation, center = ShotCenter(p), way = Points(p);
        float t = p.localAI[0], hue = p.ai[0] / MathHelper.TwoPi + t / 180f, strong = Rise(0f, 30f, t) * Rise(180f, 150f, t), opens = Rise(40f, 60f, t);
        Rectangle edge = Strip(tex, 2, 0), glow = Strip(tex, 2, 1);
        Color Hue(float more, float light)
        {
            Color color = NPC.ShouldEmpressBeEnraged() ? Main.OurFavoriteColor * strong : Main.hslToRgb((hue + more) % 1f, 1f, light) * strong;
            color = Color.Lerp(color, Color.White, 0.1f);
            color.A /= 2;
            return color;
        }
        void Put(Rectangle part, float scale, Color color)
            => Along(gd, effect, center - way * (part.Width * 0.03f * scale * p.scale / 16f), way, eye, tex, part, part.Width * scale * p.scale,
                part.Height * MathHelper.Lerp(0.25f, 0.7f, opens) * scale * p.scale, color);
        Put(glow, 1.2f, Hue(0.3f, MathHelper.Lerp(0.3f, 0.66f, opens)));
        Put(glow, 1.1f, Hue(0.15f, MathHelper.Lerp(0.3f, 0.5f, opens)));
        Put(edge, 1f, Color.White * (strong * 0.5f));
        Put(glow, 1f, Color.White * (strong * opens));
    }

    private static readonly VertexPositionColorTexture[] Ribbon = new VertexPositionColorTexture[80 * 6];

    private static void DrawRibbon(GraphicsDevice gd, AlphaTestEffect effect, Projectile p, Color color, float half)
    {
        effect.Texture = TextureAssets.MagicPixel.Value;
        Vector3 eye = Matrix.Invert(effect.View).Translation;
        color.A = 0;
        for (int layer = 0; layer < 3; layer++)
        {
            Color head = layer == 2 ? Color.Lerp(color, new Color(255, 255, 255, 0) * p.Opacity, 0.6f) : color * (0.3f + 0.3f * layer);
            int count = TrailQuads(p, eye, half * (1f - 0.38f * layer), head, color * 0f, Ribbon);
            if (count > 0)
                foreach (EffectPass pass in effect.CurrentTechnique.Passes)
                {
                    pass.Apply();
                    gd.DrawUserPrimitives(PrimitiveType.TriangleList, Ribbon, 0, count / 3);
                }
        }
    }

    // At the head of a ribbon.
    private static void DrawStar(GraphicsDevice gd, AlphaTestEffect effect, Projectile p)
    {
        if (PictureOf(p) is not { } tex)
            return;
        Vector3 eye = Matrix.Invert(effect.View).Translation, center = ShotCenter(p), look = Vector3.Normalize(center - eye);
        // It trails off behind it, as far as one sees that from here.
        Vector3 way = new Vector3(p.velocity.X, -p.velocity.Y, Projectile3D.GetVz(p)), up = way - look * Vector3.Dot(way, look);
        float seen = up.Length() / MathF.Max(way.Length(), 0.01f), scale = p.scale * 0.9f / 32f;
        up = seen > 0.01f ? Vector3.Normalize(up) : Vector3.Normalize(Vector3.Cross(look, Vector3.UnitX));
        var star = new Rectangle(0, 0, tex.Width / 2, tex.Height);
        Picture(center, Vector3.Cross(look, up) * (star.Width * scale), up * (star.Height * scale * MathF.Max(seen, 0.2f)), star, tex.Width, tex.Height,
            new Color(255, 255, 255, 0) * p.Opacity, Quads);
        Draw(gd, effect, tex, 6);
    }

    private static void DrawSparkle(GraphicsDevice gd, AlphaTestEffect effect, Projectile p)
    {
        if (PictureOf(p) is not { } tex || Layer(ExtrasID.SharpTears) is not { } beam)
            return;
        Vector3 eye = Matrix.Invert(effect.View).Translation, center = ShotCenter(p), right = Vector3.Cross(center - eye, Vector3.Up);
        right = right.LengthSquared() > 1e-4f ? Vector3.Normalize(right) : Vector3.UnitX;
        Vector3 up = Vector3.Normalize(Vector3.Cross(right, center - eye));
        Color white = Color.White * p.Opacity, color = p.AI_171_GetColor() * 0.5f;
        white.A /= 2;
        color.A = 0;
        Upright(center, right, eye, tex.Bounds, tex.Width, tex.Height, p.scale / 32f, 0f, white, Quads);
        Draw(gd, effect, tex, 6);
        float size = Rise(15f, 30f, p.timeLeft) * Rise(240f, 200f, p.timeLeft) * 0.8f * (1f + 0.2f * MathF.Cos(Main.GlobalTimeWrappedHourly * 6f * MathHelper.TwoPi));
        for (int i = 0; i < 2; i++) // a cross of light, wider than it is high
        {
            (Vector3 x, Vector3 y, float length) = i == 0 ? (up, right, 5f) : (right, up, 2f);
            Picture(center, x * (beam.Width * 0.5f * size / 32f), y * (beam.Height * length * size / 32f), beam.Bounds, beam.Width, beam.Height, color * size, Quads);
            Draw(gd, effect, beam, 6);
        }
    }

    private static void DrawAurora(GraphicsDevice gd, AlphaTestEffect effect, Projectile p)
    {
        if (PictureOf(p) is not { } tex)
            return;
        Vector3 eye = Matrix.Invert(effect.View).Translation, center = ShotCenter(p), right = Vector3.Cross(center - eye, Vector3.Up);
        right = right.LengthSquared() > 1e-4f ? Vector3.Normalize(right) : Vector3.UnitX;
        float time = Main.GlobalTimeWrappedHourly / 10f % 1f, strong = Rise(0f, 60f, p.timeLeft) * Rise(210f, 150f, p.timeLeft);
        strong *= MathHelper.Lerp(0.2f, 0.5f, Rise(0f, 60f, p.timeLeft) * Rise(210f, 90f, p.timeLeft));
        for (int i = 0; i < 15; i++)
        {
            float sway = MathF.Sin(time * MathHelper.TwoPi + MathHelper.PiOver2 + i / 2f);
            float down = MathF.Sin(time * 2f * MathHelper.TwoPi + MathHelper.Pi / 3f + i) * 30f - i * 3f, size = 0.3f * (0.8f + (i + 1f) / 75f) * 800f / tex.Width;
            Color color = Main.hslToRgb((sway * 0.3f + 0.3f + time) % 1f, 1f, 0.5f) * strong;
            color.A /= 4;
            Vector3 at = center + right * (sway * (300f - i * 3f) / 16f) - Vector3.Up * (down / 16f);
            (float sin, float cos) = MathF.SinCos(MathHelper.PiOver2 - sway * MathHelper.PiOver4 * 0.3f + MathF.PI * i);
            Picture(at, (right * cos - Vector3.Up * sin) * (tex.Width * size * 3f / 32f), (right * sin + Vector3.Up * cos) * (tex.Height * size * 6f / 32f),
                tex.Bounds, tex.Width, tex.Height, color, Quads);
            Draw(gd, effect, tex, 6);
        }
    }

    private static void DrawBolt(GraphicsDevice gd, AlphaTestEffect effect, Projectile p)
    {
        effect.Texture = TextureAssets.MagicPixel.Value;
        Vector3 eye = Matrix.Invert(effect.View).Translation;
        for (int layer = 0; layer < 3; layer++)
        {
            Color color = (layer switch { 0 => new Color(115, 204, 219, 0), 1 => new Color(113, 251, 255, 0), _ => new Color(255, 255, 255, 0) }) * 0.5f;
            int count = TrailQuads(p, eye, (0.6f - 0.2f * layer) * p.scale * 5f / 16f, color, color, Shock);
            if (count > 0)
                foreach (EffectPass pass in effect.CurrentTechnique.Passes)
                {
                    pass.Apply();
                    gd.DrawUserPrimitives(PrimitiveType.TriangleList, Shock, 0, count / 3);
                }
        }
    }

    // A ribbon along where a shot has been, turned to the eye. `half`: how wide at its head, tiles.
    internal static int TrailQuads(Projectile p, Vector3 eye, float half, Color head, Color tail, VertexPositionColorTexture[] into)
    {
        int n = 0, length = Math.Min(p.oldPos.Length, into.Length / 6);
        Vector3 from = ShotCenter(p);
        for (int i = 0; i < length && Projectile3D.Was(p, i, out Vector3 to); i++)
        {
            Vector3 across = Vector3.Cross(to - from, eye - from);
            if (across.LengthSquared() > 1e-6f && Vector3.DistanceSquared(from, eye) > 2f) // nearer it would fill the screen
            {
                across = Vector3.Normalize(across) * half;
                Color a = Color.Lerp(head, tail, i / (float)length), b = Color.Lerp(head, tail, (i + 1f) / length);
                into[n++] = new(from - across, a, Vector2.Zero);
                into[n++] = new(from + across, a, Vector2.UnitX);
                into[n++] = new(to + across, b, Vector2.One);
                into[n++] = into[n - 4];
                into[n++] = into[n - 3];
                into[n++] = new(to - across, b, Vector2.UnitY);
            }
            from = to;
        }
        return n;
    }

    private static Vector3 ShotCenter(Projectile p) => new(p.Center.X / 16f, -p.Center.Y / 16f, Projectile3D.GetZ(p));

    // Its picture, life size, facing the camera and pointing the way it flies.
    internal static int ShotQuad(Projectile p, Vector3 right, int width, int height, Color shade, VertexPositionColorTexture[] into)
    {
        int count = Math.Max(1, Main.projFrames[p.type]), tall = height / count;
        var frame = new Rectangle(0, Math.Clamp(p.frame, 0, count - 1) * tall, width, tall);
        Projectile3D.GetSpritePose(p, right, out float angle, out bool flip);
        (float sin, float cos) = MathF.SinCos(angle);
        float scale = p.scale / 32f;
        Picture(ShotCenter(p), (right * cos - Vector3.Up * sin) * ((flip ? -frame.Width : frame.Width) * scale),
            (right * sin + Vector3.Up * cos) * (frame.Height * scale), frame, width, height, shade, into);
        return 6;
    }

    private const int ShockSides = 24;
    private static readonly VertexPositionColorTexture[] Shock = new VertexPositionColorTexture[ShockSides * 6];

    // A wave running out over the ground.
    internal static int ShockQuads(Vector3 center, float radius, Color color, VertexPositionColorTexture[] into)
    {
        int n = 0;
        Color faint = color * 0f;
        for (int i = 0; i < ShockSides; i++)
        {
            (float s0, float c0) = MathF.SinCos(i * MathHelper.TwoPi / ShockSides);
            (float s1, float c1) = MathF.SinCos((i + 1) * MathHelper.TwoPi / ShockSides);
            Vector3 a = center + new Vector3(c0, 0f, s0) * radius, b = center + new Vector3(c1, 0f, s1) * radius, up = Vector3.Up * MathF.Min(1.5f, radius * 0.25f);
            into[n++] = new(a, color, Vector2.Zero);
            into[n++] = new(b, color, Vector2.Zero);
            into[n++] = new(b + up, faint, Vector2.Zero);
            into[n++] = new(a, color, Vector2.Zero);
            into[n++] = new(b + up, faint, Vector2.Zero);
            into[n++] = new(a + up, faint, Vector2.Zero);
        }
        return n;
    }

    private static void DrawShock(GraphicsDevice gd, AlphaTestEffect effect, Projectile p, Color color)
    {
        effect.Texture = TextureAssets.MagicPixel.Value;
        Vector3 center = ShotCenter(p) + Vector3.Up * 0.05f;
        for (int ring = 0; ring < 3; ring++)
        {
            int count = ShockQuads(center, p.width / 32f * (1f - ring * 0.2f), color * (0.8f - ring * 0.25f), Shock);
            foreach (EffectPass pass in effect.CurrentTechnique.Passes)
            {
                pass.Apply();
                gd.DrawUserPrimitives(PrimitiveType.TriangleList, Shock, 0, count / 3);
            }
        }
    }
}
