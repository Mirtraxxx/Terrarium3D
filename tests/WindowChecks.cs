using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Terraria;
using Terraria.UI;

namespace Terrarium3D.Tests;

public static class WindowChecks
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic
        | BindingFlags.Static | BindingFlags.Instance;

    // Same member names and visibility as Cheat Sheet 0.7.8.1.
    private class UIView { public bool Visible { get; set; } }
    private class UISlideWindow : UIView { internal bool hidden; internal bool selected; }
    private sealed class ItemBrowser : UISlideWindow { }
    // Cheat Sheet's Hotbar: public bool hidden, no selected, private slide
    // progress lerpAmount (0 = fully hidden). Position is set in a UI-scaled
    // layer, so fully hidden at 125% is Y = 1080 / 1.25, not Main.screenHeight.
    private sealed class Hotbar : UIView
    {
        public bool hidden;
        private float lerpAmount;
        public Vector2 Position { get; private set; }

        public void Slide(float lerp, float uiScale = 1f)
        {
            lerpAmount = lerp;
            float bottom = 1080f / uiScale;
            Position = new Vector2(500f, MathHelper.SmoothStep(bottom, bottom - 67f, lerpAmount));
        }
    }
    // A window whose selected flag is a property, not a field.
    private sealed class ExtendedCheatMenu : UIView
    {
        public bool hidden;
        public bool selected { get; set; }
    }
    // UIHotbar (paintToolsHotbar, quickTeleportHotbar, quickClearHotbar,
    // npcButchererHotbar): selected setter flips hidden and Visible.
    private sealed class UIHotbar : UIView
    {
        public bool hidden;
        private bool _selected;
        public bool selected
        {
            get => _selected;
            set
            {
                if (!value) hidden = true;
                else { hidden = false; Visible = true; }
                _selected = value;
            }
        }
    }
    private sealed class Sheet
    {
        internal ItemBrowser itemBrowser;
        internal ItemBrowser npcBrowser = new();
        internal Hotbar hotbar;
        internal ExtendedCheatMenu extendedCheatMenu;
        internal UIHotbar paintToolsHotbar;
        internal UIHotbar quickTeleportHotbar;
        internal UIHotbar quickClearHotbar;
        internal UIHotbar npcButchererHotbar;
        internal UIHotbar eventManagerHotbar;
    }

    public static void CheatSheet()
    {
        Headless.Init(); // Main's static constructor needs SavePath set first.
        var sheet = new Sheet();
        Checks.Assert(!ModWindows3D.AnyShown(sheet), "windows not created yet or never opened count as open");
        sheet.itemBrowser = new ItemBrowser { Visible = true };
        Checks.Assert(ModWindows3D.AnyShown(sheet), "the open item browser does not count as open");
        sheet.itemBrowser.hidden = true;
        Checks.Assert(!ModWindows3D.AnyShown(sheet), "the item browser still counts as open while it slides away");

        // Sliding in: still hidden, already selected.
        sheet.itemBrowser = new ItemBrowser { Visible = false, hidden = true, selected = true };
        Checks.Assert(ModWindows3D.AnyShown(sheet), "the item browser sliding in does not count as open");
        sheet.itemBrowser.selected = false;
        Checks.Assert(!ModWindows3D.AnyShown(sheet), "the item browser still counts as open after deselection");

        // selected as a property, not a field.
        sheet.extendedCheatMenu = new ExtendedCheatMenu { Visible = false, hidden = true, selected = true };
        Checks.Assert(ModWindows3D.AnyShown(sheet), "the extended cheat menu sliding in does not count as open");
        sheet.extendedCheatMenu.selected = false;
        Checks.Assert(!ModWindows3D.AnyShown(sheet), "the extended cheat menu still counts as open after deselection");

        // UIHotbar bottom bars: selected flips hidden/Visible.
        sheet.paintToolsHotbar = new UIHotbar { Visible = false, hidden = true };
        Checks.Assert(!ModWindows3D.AnyShown(sheet), "the hidden paint-tools bar counts as open");
        sheet.paintToolsHotbar.selected = true;
        Checks.Assert(ModWindows3D.AnyShown(sheet), "the selected paint-tools bar does not count as open");
        sheet.paintToolsHotbar.selected = false;
        Checks.Assert(!ModWindows3D.AnyShown(sheet), "the deselected paint-tools bar still counts as open");
        sheet.quickTeleportHotbar = new UIHotbar();
        sheet.quickTeleportHotbar.selected = true;
        Checks.Assert(ModWindows3D.AnyShown(sheet), "the selected quick-teleport bar does not count as open");
        sheet.quickTeleportHotbar.selected = false;
        sheet.quickClearHotbar = new UIHotbar();
        sheet.quickClearHotbar.selected = true;
        Checks.Assert(ModWindows3D.AnyShown(sheet), "the selected quick-clear bar does not count as open");
        sheet.quickClearHotbar.selected = false;
        sheet.npcButchererHotbar = new UIHotbar();
        sheet.npcButchererHotbar.selected = true;
        Checks.Assert(ModWindows3D.AnyShown(sheet), "the selected butcher bar does not count as open");
        sheet.npcButchererHotbar.selected = false;
        sheet.eventManagerHotbar = new UIHotbar();
        sheet.eventManagerHotbar.selected = true;
        Checks.Assert(ModWindows3D.AnyShown(sheet), "the selected event-manager bar does not count as open");

        HotbarAtAnyUiScale();
        PlayerBounds();
        CameraKeyWithoutCheatSheet();
        Standard2DLeavesLayersAlone();
    }

    // The expanded bar is the only way to reach the browsers. It slides over
    // ~13 frames: hidden flips immediately while the bar is still on screen.
    // Main.screenHeight is unscaled when the mod reads it, at every UI scale.
    private static void HotbarAtAnyUiScale()
    {
        int wasScreenHeight = Main.screenHeight;
        try
        {
            Main.screenHeight = 1080;
            foreach (float scale in new[] { 1f, 1.1f, 1.25f })
            {
                var sheet = new Sheet { hotbar = new Hotbar { Visible = true, hidden = true } };
                sheet.hotbar.Slide(0f, scale);
                Checks.Assert(!ModWindows3D.AnyShown(sheet), $"the collapsed hotbar counts as open at UI scale {scale}");
                sheet.hotbar.Slide(0.5f, scale);
                Checks.Assert(ModWindows3D.AnyShown(sheet), $"the hotbar sliding away does not keep the mouse free at UI scale {scale}");
                sheet.hotbar.hidden = false;
                sheet.hotbar.Slide(0f, scale);
                Checks.Assert(ModWindows3D.AnyShown(sheet), $"the hotbar starting to slide in does not count as open at UI scale {scale}");
                sheet.hotbar.Slide(1f, scale);
                Checks.Assert(ModWindows3D.AnyShown(sheet), $"the expanded hotbar does not count as open at UI scale {scale}");
                sheet.hotbar.Visible = false;
                sheet.hotbar.Slide(0f, scale);
                Checks.Assert(!ModWindows3D.AnyShown(sheet), $"the invisible hotbar counts as open at UI scale {scale}");
            }
        }
        finally
        {
            Main.screenHeight = wasScreenHeight;
        }
    }

    // Player3D.SyncToTerraria must never let vanilla Player.GetFloorTile
    // index Main.tile out of bounds, however far Position flies.
    private static void PlayerBounds()
    {
        int wasMaxTilesX = Main.maxTilesX, wasMaxTilesY = Main.maxTilesY;
        float wasLeftWorld = Main.leftWorld, wasRightWorld = Main.rightWorld;
        try
        {
            Main.maxTilesX = 480;
            Main.maxTilesY = 300;
            Main.leftWorld = 0;
            Main.rightWorld = 0;

            var player = new Player3D();
            var vanilla = new Player();

            // High into space: tile row -1000, far past the top border.
            player.Position = new Vector3(10f, 1000f, 1f);
            player.SyncToTerraria(vanilla);
            Checks.Assert(player.Position.X == 42f, $"sky position X not clamped to margin, got {player.Position.X}");
            Checks.Assert(player.Position.Y == -30f, $"sky position Y not clamped to top margin, got {player.Position.Y}");
            AssertFloorTileInBounds(vanilla);

            // Past the right/bottom edges.
            player.Position = new Vector3(10000f, -10000f, 1f);
            player.SyncToTerraria(vanilla);
            Checks.Assert(player.Position.X == 438f, $"edge position X not clamped, got {player.Position.X}");
            Checks.Assert(player.Position.Y == -270f, $"edge position Y not clamped, got {player.Position.Y}");
            AssertFloorTileInBounds(vanilla);

            // Playable world bounds (pixels) tighten the X margin.
            Main.leftWorld = 800; // 50 tiles
            Main.rightWorld = 7520; // 470 tiles
            player.Position = new Vector3(10f, -100f, 1f);
            player.SyncToTerraria(vanilla);
            Checks.Assert(player.Position.X == 50f, $"leftWorld not respected, got {player.Position.X}");
            AssertFloorTileInBounds(vanilla);
        }
        finally
        {
            Main.maxTilesX = wasMaxTilesX;
            Main.maxTilesY = wasMaxTilesY;
            Main.leftWorld = wasLeftWorld;
            Main.rightWorld = wasRightWorld;
        }
    }

    private static void AssertFloorTileInBounds(Player vanilla)
    {
        int tx = (int)Math.Floor(vanilla.Bottom.X / 16f);
        int ty = (int)Math.Floor(vanilla.Bottom.Y / 16f);
        Checks.Assert(tx >= 0 && tx < Main.maxTilesX && ty >= 0 && ty < Main.maxTilesY,
            $"GetFloorTile tile ({tx}, {ty}) outside [0, {Main.maxTilesX}) x [0, {Main.maxTilesY})");
        Checks.Assert(tx >= 2 && tx <= Main.maxTilesX - 3 && ty >= 4 && ty <= Main.maxTilesY - 4,
            $"GetFloorTile tile ({tx}, {ty}) not strictly inside safe bounds");
    }

    // Without Cheat Sheet loaded, K stays the camera key; with it loaded,
    // K toggles the hotbar (CheatSheetPlayer.ProcessTriggers) and the
    // camera moves to J. Headless has no mods loaded.
    private static void CameraKeyWithoutCheatSheet()
    {
        Keys key = (Keys)typeof(TerrariumSystem).GetMethod("CameraKey", Any).Invoke(null, null);
        Checks.Assert(key == Keys.K, $"camera key without Cheat Sheet is {key}, expected K");
    }

    private static void Standard2DLeavesLayersAlone()
    {
        bool wasActive3D = TerrariumSystem.Active3D;
        bool wasAutoBoss2D = TerrariumSystem.AutoBoss2D;
        try
        {
            SetMode("Active3D", false);
            SetMode("AutoBoss2D", false);
            var layers = new List<GameInterfaceLayer>
            {
                new LegacyGameInterfaceLayer("Vanilla: Cursor", () => true, InterfaceScaleType.UI),
                new LegacyGameInterfaceLayer("Vanilla: Mouse Text", () => true, InterfaceScaleType.UI),
                new LegacyGameInterfaceLayer("Vanilla: Mouse Over", () => true, InterfaceScaleType.UI),
                new LegacyGameInterfaceLayer("Vanilla: Interface Logic 1", () => true, InterfaceScaleType.UI),
            };
            new TerrariumSystem().ModifyInterfaceLayers(layers);
            Checks.Assert(layers.Count == 4, "standard 2D mode gained an interface layer");
            Checks.Assert(layers.All(l => l.Active), "standard 2D mode deactivated a vanilla layer");
            Checks.Assert(layers.All(l => l.Name != "Terrarium3D: Scene"), "standard 2D mode inserted Terrarium3D: Scene");
        }
        finally
        {
            SetMode("Active3D", wasActive3D);
            SetMode("AutoBoss2D", wasAutoBoss2D);
        }
    }

    private static void SetMode(string name, bool value)
        => typeof(TerrariumSystem).GetProperty(name, Any).SetValue(null, value);
}
