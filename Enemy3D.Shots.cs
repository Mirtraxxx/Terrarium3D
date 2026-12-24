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
        or ProjectileID.Fireball or ProjectileID.EyeBeam;

    // How far a shot reaches in depth, px, where that is not the smaller of its sides.
    internal static float ShotDepth(Projectile p) => p.type switch
    {
        ProjectileID.Sharknado or ProjectileID.Cthulunado => p.width * 0.7f, // round, and drawn so
        ProjectileID.CultistBossIceMist when p.ai[1] != 1f => 30f, // a shard of it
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
