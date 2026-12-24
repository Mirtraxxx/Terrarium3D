using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameContent;
using Terraria.ID;

namespace Terrarium3D;

// Queen Slime: vanilla's AI, swung (Enemy3D.Swung.cs), on the voxels' ground. Only the spot she
// teleports to is chosen here, since vanilla looks for it on the 2D map.
public static partial class Enemy3D
{
    private static void SwingQueenSlime(On_NPC.orig_VanillaAI orig, NPC npc)
    {
        ref MobState s = ref States[npc.whoAmI];
        bool sinking = npc.ai[0] == 2f;
        SwingBoss(orig, npc);
        if (sinking && npc.ai[0] == 1f) // there
        {
            s.Pos = s.Spot;
            s.Vel = Vector3.Zero;
        }
        else if (!sinking && npc.ai[0] == 2f)
        {
            Vector2 tile = default;
            s.Spot = Vector3.Zero;
            // With no room anywhere near she lands on the player, as in vanilla.
            if (!TeleportAround(npc, ref tile, 10, 7, 3, false))
                s.Spot = TerrariumSystem.Player.Position;
        }
    }

    // ---- drawing: vanilla's layers (Main.DrawNPCDirect_Inner) ----

    private const int QueenPoses = 16; // down one column of her sheet; there are two

    internal static Rectangle QueenFrame(NPC npc, int width, int height, out int pose)
    {
        int tall = height / QueenPoses;
        pose = Math.Clamp(npc.frame.Y / tall, 0, 2 * QueenPoses - 1);
        return new Rectangle(pose / QueenPoses * (width / 2), pose % QueenPoses * tall + 2, width / 2, tall - 4);
    }

    // How far the jelly's middle, and what is in it and on it, sinks in each pose, px.
    private static float QueenSinks(int pose, bool crown) => pose switch
    {
        1 => -10f,
        6 => crown ? 10f : -10f,
        3 or 5 => 10f,
        4 or >= 12 and <= 15 => 18f,
        7 or 8 or 20 => -14f,
        9 => -16f,
        10 or 21 or 23 => -18f,
        11 => 20f,
        22 => -22f,
        _ => 0f,
    };

    public static void DrawQueenSlime(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, Texture2D tex, Vector3 right, Color light)
    {
        if (npc.hide) // on her way through the ground
            return;
        ref MobState s = ref States[npc.whoAmI];
        Vector3 eye = Matrix.Invert(effect.View).Translation, feet = GetWorldBottom(npc);
        Color shade = Color.Lerp(Color.White, light, 0.5f);
        Rectangle frame = QueenFrame(npc, tex.Width, tex.Height, out int pose);
        float tilt = npc.rotation * (s.HeadingX * right.X + s.HeadingZ * right.Z);
        (float sin, float cos) = MathF.SinCos(tilt);
        Vector3 axis = right * sin + Vector3.Up * cos; // she tilts about her feet
        void Put(Texture2D sheet, float above, float scale, Color color, Func<Dots, Part[]> shape = null, Texture2D skin = null)
        {
            Rectangle part = sheet == tex ? frame : sheet.Bounds;
            Vector3 middle = feet + axis * (above / 16f);
            Upright(middle, right, eye with { Y = middle.Y }, part, sheet.Width, sheet.Height, scale / 32f, tilt, color, Quads);
            TurnQuads(Quads, 6, middle, Outward(Quads, eye), Ahead(npc));
            DrawSolid(gd, effect, sheet, 6, shape, skin: skin);
        }
        if (npc.life <= npc.lifeMax / 2 && TextureAssets.Extra[ExtrasID.QueenSlimeWing] is { IsLoaded: true } wing)
        {
            Rectangle part = StripWing(wing.Value, (int)npc.localAI[3] / 6);
            float flap = MathHelper.Clamp(npc.velocity.Y, -6f, 6f) * -0.1f;
            Vector3 root = feet + axis * (npc.height / 32f), aside = Side(s.Yaw), back = -Ahead(npc);
            for (int side = -1; side <= 1; side += 2)
            {
                (float down, float level) = MathF.SinCos(-flap);
                Vector3 reach = Vector3.Normalize(aside * side + back * 0.45f);
                Vector3 across = reach * level - Vector3.Up * down, up = reach * down + Vector3.Up * level;
                Vector3 half = across * (part.Width * 0.8f / 32f);
                Picture(root + half, -half, up * (part.Height * 0.8f / 32f), part, wing.Value.Width, wing.Value.Height, shade, Quads);
                DrawSolid(gd, effect, wing.Value, 6, Thin);
            }
        }
        if (TextureAssets.Extra[ExtrasID.QueenSlimeCrystalCore] is { IsLoaded: true } core)
            Put(core.Value, npc.height / 2f - QueenSinks(pose, false), 1f, shade);
        if (TextureAssets.Extra[ExtrasID.QueenSlimeCrown] is { IsLoaded: true } crown)
            Put(crown.Value, npc.height + crown.Value.Height - 44f - QueenSinks(pose, true), 1f, shade, Crown);
        // Last, for one sees through her; a touch of transparency has only her near side drawn.
        if (SkinOf(tex) is { } skin)
            Put(tex, frame.Height * npc.scale / 2f - 2f, npc.scale, npc.GetAlpha(shade) * 0.99f, Jelly, skin);
    }

    private static Rectangle StripWing(Texture2D wing, int pose)
        => new(0, Math.Clamp(pose, 0, 3) * (wing.Height / 4), wing.Width, wing.Height / 4);
}
