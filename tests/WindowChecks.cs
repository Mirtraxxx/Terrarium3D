using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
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
    // Cheat Sheet's Hotbar: public bool hidden, Visible property.
    private sealed class Hotbar : UIView { public bool hidden; }
    // A window whose selected flag is a property, not a field.
    private sealed class ExtendedCheatMenu : UIView
    {
        public bool hidden;
        public bool selected { get; set; }
    }
    private sealed class Sheet
    {
        internal ItemBrowser itemBrowser;
        internal ItemBrowser npcBrowser = new();
        internal Hotbar hotbar;
        internal ExtendedCheatMenu extendedCheatMenu;
    }

    public static void CheatSheet()
    {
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

        // Expanded hotbar is the only way to reach the browsers.
        sheet.hotbar = new Hotbar { Visible = true, hidden = false };
        Checks.Assert(ModWindows3D.AnyShown(sheet), "the expanded hotbar does not count as open");
        sheet.hotbar.hidden = true;
        Checks.Assert(!ModWindows3D.AnyShown(sheet), "the collapsed hotbar still counts as open");
        sheet.hotbar.hidden = false;
        sheet.hotbar.Visible = false;
        Checks.Assert(!ModWindows3D.AnyShown(sheet), "the invisible hotbar still counts as open");

        // selected as a property, not a field.
        sheet.extendedCheatMenu = new ExtendedCheatMenu { Visible = false, hidden = true, selected = true };
        Checks.Assert(ModWindows3D.AnyShown(sheet), "the extended cheat menu sliding in does not count as open");
        sheet.extendedCheatMenu.selected = false;
        Checks.Assert(!ModWindows3D.AnyShown(sheet), "the extended cheat menu still counts as open after deselection");

        Standard2DLeavesLayersAlone();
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
