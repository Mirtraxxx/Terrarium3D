using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;

namespace Terrarium3D;

// Duke Fishron: vanilla's AI, swung (Enemy3D.Swung.cs). His sharks and bubbles only ever mean
// "toward the player" too (Enemy3D.Ranged.cs); his tornadoes are in Enemy3D.Shots.cs.
public static partial class Enemy3D
{
    internal static bool IsFishron(NPC npc) => npc.type is NPCID.DukeFishron or NPCID.Sharkron or NPCID.Sharkron2;

    // `from` turned part of the way to `to`; right around, it goes about `about`.
    internal static Vector3 TurnTo(Vector3 from, Vector3 to, Vector3 about, float part)
    {
        if (from.LengthSquared() < 0.01f)
            return to;
        Vector3 axis = Vector3.Cross(from, to);
        float angle = MathF.Atan2(axis.Length(), Vector3.Dot(from, to));
        axis = axis.LengthSquared() > 1e-4f ? Vector3.Normalize(axis) : about;
        return Vector3.Normalize(Vector3.TransformNormal(from, Matrix.CreateFromAxisAngle(axis, angle * part)));
    }

    // A picture of its side, turned as vanilla has it in the plane it flies in: there it can be on
    // its back, or go round in a loop. Coming straight at the eye it keeps some of its side to it,
    // the side it last showed. `looksRight`: how the picture is drawn.
    internal static int SideQuad(NPC npc, bool looksRight, Vector3 eye, Rectangle frame, int width, int height, Color shade,
        VertexPositionColorTexture[] into)
    {
        ref MobState s = ref States[npc.whoAmI];
        (float sin, float cos) = MathF.SinCos(npc.rotation);
        Vector3 heading = s.HeadingX == 0f && s.HeadingZ == 0f ? Vector3.UnitX : new(s.HeadingX, 0f, s.HeadingZ);
        Vector3 nose = (heading * cos - Vector3.Up * sin) * (npc.spriteDirection == 1 == looksRight ? -1f : 1f);
        Vector3 up = heading * sin + Vector3.Up * cos;
        nose = Gaze[npc.whoAmI] = TurnTo(Gaze[npc.whoAmI], nose, up, 0.3f);
        up -= nose * Vector3.Dot(up, nose);
        up = up.LengthSquared() > 1e-3f ? Vector3.Normalize(up) : Vector3.Up;
        Vector3 center = GetWorldCenter(npc), shown = Vector3.Cross(nose, up), to = eye - center;
        to -= up * Vector3.Dot(to, up);
        if (to.LengthSquared() > 1e-3f)
        {
            ref bool other = ref LooksRight[npc.whoAmI];
            float facing = Vector3.Dot(shown, to) / to.Length();
            if (MathF.Abs(facing) > 0.25f)
                other = facing < 0f;
            shown = other ? -shown : shown;
            float angle = MathF.Atan2(Vector3.Dot(Vector3.Cross(to, shown), up), Vector3.Dot(to, shown));
            nose = Vector3.TransformNormal(nose, Matrix.CreateFromAxisAngle(up, Math.Clamp(angle, -MaxTurn, MaxTurn) - angle));
        }
        float scale = npc.scale / 32f;
        Picture(center, nose * ((looksRight ? frame.Width : -frame.Width) * scale), up * (frame.Height * scale), frame,
            width, height, shade, into);
        return 6;
    }

    public static void DrawFishron(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, Texture2D tex, Rectangle frame, Color light)
    {
        float phase = npc.ai[0];
        Vector3 eye = Matrix.Invert(effect.View).Translation;
        if (npc.type != NPCID.DukeFishron)
        {
            SideQuad(npc, false, eye, frame, tex.Width, tex.Height, npc.GetAlpha(light), Quads);
            DrawSolid(gd, effect, tex, 6);
            return;
        }
        // He darkens with each phase, and his eyes light up. In the last they are all there is to
        // see of him between charges. How far into the change he is:
        float turning = phase == 4f ? MathHelper.Clamp((npc.ai[2] - 120f) / 60f, 0f, 1f) : phase > 4f ? 1f : 0f;
        Vector3 tone = phase > 9f ? new(0.4f, 0.8f, 0.4f) : Vector3.Lerp(Vector3.One, new(0.5f, 0.7f, 0.5f), turning);
        float eyes = phase == 12f ? MathF.Abs(1f - npc.ai[2] / 15f) : turning; // shut while he moves unseen
        SideQuad(npc, true, eye, frame, tex.Width, tex.Height, npc.GetAlpha(new Color(light.ToVector3() * tone)), Quads);
        DrawSolid(gd, effect, tex, 6, glow: turning > 0f ? TextureAssets.DukeFishron : null,
            shine: Color.Lerp(Color.White, Color.Yellow, 0.5f) * MathHelper.Clamp(eyes, 0f, 1f));
    }
}
