using System;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReLogic.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.ModLoader;

namespace Terrarium3D;

// Damage and heal numbers, pickup names and enemy life bars over the 3D view. Vanilla makes and moves the
// texts; it draws them (and its bars) at 2D screen places, under the 3D scene or anywhere on top of it.
public static class FloatingHud3D
{
    private struct Anchor
    {
        public Vector3 At;     // where in the world the number came from
        public Vector2 From;   // the same place in vanilla's 2D pixels
        public bool OnPlayer;
    }

    private const float TextRange = 80f, BarRange = 60f; // tiles

    private static readonly Anchor[] Anchors = new Anchor[Main.maxCombatText];
    private static readonly Action<float> DrawPickups = typeof(Main)
        .GetMethod("DrawItemTextPopups", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
        ?.CreateDelegate<Action<float>>();
    private static Matrix _viewProjection = Matrix.Identity;
    private static Vector3 _eye;
    private static float _focal = 1.3f; // 1 / tan(half the vertical field of view)

    // Vanilla layers that mark places in the 2D world, wrong anywhere on a 3D view.
    internal static bool Marks2DWorld(string layer)
        => layer is "Vanilla: Entity Health Bars" or "Vanilla: MP Player Names" or "Vanilla: Emote Bubbles"
            or "Vanilla: Entity Markers" or "Vanilla: Smart Cursor Targets" or "Vanilla: Laser Ruler" or "Vanilla: Ruler"
            or "Vanilla: Gamepad Lock On" or "Vanilla: Tile Grid Option" or "Vanilla: Town NPC House Banners";

    internal static void SetCamera(Vector3 eye, Matrix view, Matrix projection)
    {
        _eye = eye;
        _viewProjection = view * projection;
        _focal = projection.M22;
    }

    // `scale` is for vanilla's pixels: smaller far away, but always readable.
    internal static bool Project(Vector3 at, int width, int height, out Vector2 screen, out float scale)
    {
        Vector4 clip = Vector4.Transform(new Vector4(at, 1f), _viewProjection);
        screen = default;
        scale = 1f;
        if (clip.W < 0.3f)
            return false;
        screen = new Vector2((clip.X / clip.W * 0.5f + 0.5f) * width, (0.5f - clip.Y / clip.W * 0.5f) * height);
        float tile = height * 0.5f * _focal / clip.W;
        scale = Math.Clamp(0.4f * tile / 16f, 0.9f, 1.9f) * height / 1080f;
        return true;
    }

    // A number was made for the body in this box. During a shot or a swing the box stands in
    // the attack's 2D plane, not where the enemy is.
    internal static void Spawned(Rectangle box, int slot)
    {
        if ((uint)slot >= Anchors.Length)
            return;
        var from = new Vector2(box.X + box.Width / 2f, box.Y + box.Height / 2f);
        Player player = Main.LocalPlayer;
        Anchor anchor = new() { From = from };
        if (player != null && Same(box, player))
        {
            anchor.OnPlayer = true;
            Anchors[slot] = anchor;
            return;
        }
        anchor.At = new Vector3(from.X / 16f, -from.Y / 16f, World3D.HomeZAt(from));
        foreach (NPC npc in Main.npc)
            if (npc is { active: true } && Same(box, npc))
            {
                anchor.At = Enemy3D.GetWorldCenter(npc);
                break;
            }
        Anchors[slot] = anchor;
    }

    private static bool Same(Rectangle box, Entity body)
        => box.Width == body.width && box.Height == body.height
            && box.X == (int)body.position.X && box.Y == (int)body.position.Y;

    // Where the middle of this number belongs on screen; false when it is out of sight.
    internal static bool Place(int slot, Vector2 middle, int width, int height, out Vector2 screen, out float scale)
    {
        Anchor anchor = Anchors[slot];
        if (anchor.OnPlayer && TerrariumSystem.CurrentCameraMode == CameraMode.FirstPerson)
        {
            scale = 1.2f * height / 1080f;
            screen = new Vector2(width * 0.5f, height * 0.66f);
        }
        else
        {
            Vector3 at = anchor.OnPlayer ? TerrariumSystem.Player.Position + Vector3.Up * 1.5f : anchor.At;
            if (!Project(at, width, height, out screen, out scale) || Vector3.DistanceSquared(at, _eye) > TextRange * TextRange)
                return false;
        }
        screen += (middle - anchor.From) * scale;
        return true;
    }

    // Vanilla's choice of who gets a bar; a long worm has one, on its head.
    internal static bool HasBar(NPC npc)
    {
        if (npc is not { active: true } || npc.type <= NPCID.None || npc.shimmerTransparency != 0f
            || npc.life <= 0 || npc.life == npc.lifeMax || npc.dontTakeDamage)
            return false;
        if (npc.type == NPCID.BrainofCthulhu && Main.expertMode
            || npc.type is NPCID.CultistBoss or NPCID.CultistBossClone && npc.ai[0] == 5f)
            return false; // it would tell the real one from its copies
        return npc.realLife < 0 || npc.realLife == npc.whoAmI || npc.type is NPCID.WallofFleshEye;
    }

    // The point a bar stands on: above the head. The Destroyer's is over its nearest part, its head is often far off.
    internal static Vector3 BarPoint(NPC npc)
    {
        NPC body = npc;
        if (npc.type == NPCID.TheDestroyer)
        {
            float nearest = float.MaxValue;
            foreach (NPC part in Main.npc)
            {
                if (part is not { active: true } || part.whoAmI != npc.whoAmI && part.realLife != npc.whoAmI)
                    continue;
                float distance = Vector3.DistanceSquared(Enemy3D.GetWorldCenter(part), _eye);
                if (distance < nearest && Enemy3D.InSight(_eye, Enemy3D.GetWorldCenter(part)))
                    (nearest, body) = (distance, part);
            }
        }
        return Enemy3D.GetWorldBottom(body) + Vector3.Up * ((body.height + 16f + Main.NPCAddHeight(body) / 2f) / 16f);
    }

    internal static void Draw(SpriteBatch spriteBatch)
    {
        if (Main.hideUI)
            return;
        if (Main.HealthBarDrawSettings != 0)
            DrawBars(spriteBatch);
        spriteBatch.End();
        spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.LinearClamp,
            DepthStencilState.None, RasterizerState.CullCounterClockwise, null, Matrix.Identity);
        try
        {
            DrawNumbers(spriteBatch);
            DrawPickupNames();
        }
        finally
        {
            spriteBatch.End();
            spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.PointClamp,
                DepthStencilState.None, RasterizerState.CullCounterClockwise, null, Matrix.Identity);
        }
    }

    private static void DrawBars(SpriteBatch spriteBatch)
    {
        foreach (NPC npc in Main.npc)
        {
            if (!HasBar(npc))
                continue;
            float size = npc.boss || npc.type is NPCID.WallofFleshEye or NPCID.SkeletronHand ? 1.5f : 1f;
            if (!NPCLoader.DrawHealthBar(npc, ref size))
                continue;
            Vector3 at = BarPoint(npc);
            if (Vector3.DistanceSquared(at, _eye) > BarRange * BarRange * (npc.boss ? 4f : 1f)
                || !Project(at, Main.screenWidth, Main.screenHeight, out Vector2 screen, out float scale)
                || !Enemy3D.InSight(_eye, Enemy3D.GetWorldCenter(npc)) && !Enemy3D.InSight(_eye, at))
                continue;
            // DrawHealthBar takes 2D world pixels and centres the bar on X.
            Vector2 world = screen + Main.screenPosition;
            Main.instance.DrawHealthBar(world.X, world.Y - 12f * size * scale, npc.life, npc.lifeMax, 1f, size * scale, noFlip: true);
        }
    }

    // As Main.DoDraw: four dark copies around the coloured one.
    private static void DrawNumbers(SpriteBatch spriteBatch)
    {
        for (int i = 0; i < Main.maxCombatText; i++)
        {
            CombatText text = Main.combatText[i];
            if (text is not { active: true })
                continue;
            DynamicSpriteFont font = FontAssets.CombatText[text.crit ? 1 : 0].Value;
            Vector2 half = font.MeasureString(text.text) * 0.5f;
            if (!Place(i, text.position + half, Main.screenWidth, Main.screenHeight, out Vector2 at, out float scale))
                continue;
            float fade = text.scale / CombatText.TargetScale * text.alpha;
            Color ink = text.color * fade, dark = new((int)(ink.R * 0.3f), (int)(ink.G * 0.3f), (int)(ink.B * 0.3f), (int)ink.A);
            for (int side = 0; side < 5; side++)
            {
                Vector2 shift = side switch { 0 => -Vector2.UnitX, 1 => Vector2.UnitX, 2 => -Vector2.UnitY, 3 => Vector2.UnitY, _ => Vector2.Zero };
                spriteBatch.DrawString(font, text.text, at + shift * scale, side < 4 ? dark : ink,
                    text.rotation, half, text.scale * scale, SpriteEffects.None, 0f);
            }
        }
    }

    // Vanilla lays these out around the player, who stands in the middle of its screen: only clear of the crosshair here.
    private static void DrawPickupNames()
    {
        if (DrawPickups == null || Main.LocalPlayer is not { } player)
            return;
        Vector2 screen = Main.screenPosition;
        try
        {
            Main.screenPosition = player.Center - new Vector2(Main.screenWidth * 0.5f, Main.screenHeight * 0.72f);
            DrawPickups(PopupText.TargetScale == 0f ? 1f : PopupText.TargetScale);
        }
        finally { Main.screenPosition = screen; }
    }
}

public sealed class FloatingHudSystem : ModSystem
{
    public override void Load()
        => On_CombatText.NewText_Rectangle_Color_string_bool_bool += (orig, box, color, text, dramatic, dot) =>
        {
            int slot = orig(box, color, text, dramatic, dot);
            FloatingHud3D.Spawned(box, slot);
            return slot;
        };
}
