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
        or ProjectileID.QueenSlimeGelAttack or ProjectileID.QueenSlimeSmash;

    // How far a shot reaches in depth, px, where that is not the smaller of its sides.
    internal static float ShotDepth(Projectile p) => p.type switch
    {
        ProjectileID.Sharknado or ProjectileID.Cthulunado => p.width * 0.7f, // round, and drawn so
        _ => Math.Min(p.width, p.height),
    };

    public static bool DrawBossShot(GraphicsDevice gd, AlphaTestEffect effect, Projectile p, Vector3 right, Color light)
    {
        if (!IsBossShot(p.type))
            return false;
        int cutoff = effect.ReferenceAlpha;
        DepthStencilState depth = gd.DepthStencilState;
        effect.ReferenceAlpha = 0; // they fade in and out
        if (p.type == ProjectileID.QueenSlimeSmash)
        {
            gd.DepthStencilState = DepthStencilState.DepthRead;
            DrawShock(gd, effect, p, NPC.AI_121_QueenSlime_GetDustColor());
        }
        else
        {
            if (!TextureAssets.Projectile[p.type].IsLoaded)
                Main.instance?.LoadProjectile(p.type);
            if (TextureAssets.Projectile[p.type] is { IsLoaded: true, Value: { IsDisposed: false } tex })
            {
                Color shade = p.GetAlpha(light);
                if (shade.A < 255)
                    gd.DepthStencilState = DepthStencilState.DepthRead;
                ShotQuad(p, right, tex.Width, tex.Height, shade, Quads);
                Draw(gd, effect, tex, 6);
            }
        }
        effect.ReferenceAlpha = cutoff;
        gd.DepthStencilState = depth;
        return true;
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
