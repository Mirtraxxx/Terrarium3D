using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameContent;
using Terraria.Graphics.Shaders;
using Terraria.ID;
using Terraria.ModLoader;

namespace Terrarium3D;

// Queen Slime's jelly and the Empress of Light's wings are masks that shaders of vanilla's own colour
// in. Those run here, before the scene is drawn, into a sheet laid out as theirs is.
public static partial class Enemy3D
{
    private static RenderTarget2D _skin;
    private static Texture2D _skinOf; // whose sheet it holds this frame
    private static bool _skinFailed;

    private static Texture2D SkinOf(Texture2D sheet) => _skinOf == sheet ? _skin : null;

    internal static void PaintSkins(GraphicsDevice gd)
    {
        _skinOf = null;
        if (Main.gameMenu || !TerrariumSystem.Active3D || _skinFailed)
            return;
        int i = NPC.FindFirstNPC(NPCID.QueenSlimeBoss);
        bool wings = i < 0;
        if (wings)
            i = NPC.FindFirstNPC(NPCID.HallowBoss);
        if (i < 0 || (wings ? TextureAssets.Extra[ExtrasID.HallowBossWings] : TextureAssets.Npc[NPCID.QueenSlimeBoss])
            is not { IsLoaded: true, Value: { IsDisposed: false } sheet })
            return;
        try
        {
            if (wings)
                PaintSkin(gd, sheet, Strip(sheet, 11, WingPose(Main.npc[i])), "HallowBoss");
            else
                PaintSkin(gd, sheet, QueenFrame(Main.npc[i], sheet.Width, sheet.Height, out _), "QueenSlime");
            _skinOf = sheet;
        }
        catch (Exception e)
        {
            _skinFailed = true;
            ModContent.GetInstance<TerrariumSystem>()?.Mod?.Logger.Warn("A boss's colours could not be painted", e);
        }
    }

    private static void PaintSkin(GraphicsDevice gd, Texture2D sheet, Rectangle frame, string shader)
    {
        if (_skin == null || _skin.IsDisposed || _skin.GraphicsDevice != gd || _skin.Width != sheet.Width || _skin.Height != sheet.Height)
        {
            _skin?.Dispose();
            _skin = new RenderTarget2D(gd, sheet.Width, sheet.Height, false, SurfaceFormat.Color, DepthFormat.None);
        }
        RenderTargetBinding[] before = gd.GetRenderTargets();
        try
        {
            gd.SetRenderTarget(_skin);
            gd.Clear(Color.Transparent);
            Main.spriteBatch.Begin(SpriteSortMode.Immediate, BlendState.AlphaBlend, SamplerState.PointClamp,
                DepthStencilState.None, RasterizerState.CullNone, null, Matrix.Identity);
            try
            {
                var picture = new DrawData(sheet, new Vector2(frame.X, frame.Y), frame, Color.White);
                GameShaders.Misc[shader].Apply(picture);
                picture.Draw(Main.spriteBatch);
            }
            finally { Main.spriteBatch.End(); }
        }
        finally { gd.SetRenderTargets(before); }
    }

    internal static void DisposeSkins()
    {
        _skin?.Dispose();
        _skin = null;
        _skinOf = null;
        _skinFailed = false;
    }
}
