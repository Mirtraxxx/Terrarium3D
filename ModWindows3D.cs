using System;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ModLoader;

namespace Terrarium3D
{
    /// <summary>
    /// Cheat Sheet draws its own windows, which no vanilla flag reports. While one is
    /// open the 3D view must give the mouse back, or clicks never reach the window.
    /// Its types are internal, so they are read by name.
    /// </summary>
    internal static class ModWindows3D
    {
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static
            | BindingFlags.Public | BindingFlags.NonPublic;

        // "hotbar" is the entry point: its buttons open every browser below,
        // so it counts as UI while expanded, not only while a browser is open.
        // The UIHotbar fields (paintToolsHotbar, quickTeleportHotbar,
        // quickClearHotbar, npcButchererHotbar, eventManagerHotbar) are
        // bottom bars like Hotbar, but with a `selected` property whose
        // setter flips `hidden`; they must count too, or the mouse is
        // recentered while one is open and its buttons never fire.
        private static readonly string[] WindowFields =
            { "hotbar", "itemBrowser", "npcBrowser", "recipeBrowser", "extendedCheatMenu", "paintToolsUI",
              "paintToolsHotbar", "quickTeleportHotbar", "quickClearHotbar", "npcButchererHotbar", "eventManagerHotbar" };

        internal static bool AnyOpen()
        {
            if (!ModLoader.TryGetMod("CheatSheet", out Mod mod))
                return false;
            object config = mod.GetType().Assembly.GetType("CheatSheet.Menus.ConfigurationTool")
                ?.GetField("configurationWindow", Any)?.GetValue(null);
            return IsShown(config) || AnyShown(mod);
        }

        internal static bool AnyShown(object cheatSheet)
        {
            foreach (string name in WindowFields)
            {
                object window = cheatSheet.GetType().GetField(name, Any)?.GetValue(cheatSheet);
                if (window != null && name == "hotbar" && HotbarOnScreen(window))
                    return true;
                if (IsShown(window))
                    return true;
            }
            return false;
        }

        // Hotbar has no `selected`: only `public bool hidden` and the
        // UIView `Visible` property. `hidden` flips the moment Hide()/Show()
        // is called, but its Position slides over ~13 frames (lerpAmount),
        // and its button/arrow children have UpdateWhenOutOfBounds=true and
        // sit at Y = Position.Y - button.Height, so they stay hit-testable
        // while sliding. Counting the bar as open only when `hidden` is
        // false let the mouse recenter mid-slide, so a single click could
        // toggle it twice (down at the strip, up at the recentered centre).
        // On screen means Position.Y < Main.screenHeight: fully hidden is
        // exactly Main.screenHeight, expanded is screenHeight-Height-12.
        private static bool HotbarOnScreen(object window)
        {
            if (Main.screenHeight <= 0)
                return false;
            return window.GetType().GetProperty("Position", Any)?.GetValue(window) is Vector2 pos
                && pos.Y < Main.screenHeight - 0.5f;
        }

        // A window sliding away is still Visible but already hidden; one
        // sliding in is still hidden but already selected. Either state
        // means the mouse must stay free, so selected wins over hidden.
        private static bool IsShown(object window)
        {
            if (window == null)
                return false;
            Type type = window.GetType();
            if (BoolMember(type, window, "selected") is true)
                return true;
            if (BoolMember(type, window, "Visible") is not true)
                return false;
            return BoolMember(type, window, "hidden") is not true;
        }

        // Field or property, either visibility; null when the member is absent.
        private static bool? BoolMember(Type type, object target, string name)
        {
            object value = type.GetField(name, Any)?.GetValue(target)
                ?? type.GetProperty(name, Any)?.GetValue(target);
            return value as bool?;
        }
    }
}
