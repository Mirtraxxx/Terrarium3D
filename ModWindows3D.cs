using System;
using System.Reflection;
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
        private static readonly string[] WindowFields =
            { "hotbar", "itemBrowser", "npcBrowser", "recipeBrowser", "extendedCheatMenu", "paintToolsUI" };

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
                if (IsShown(cheatSheet.GetType().GetField(name, Any)?.GetValue(cheatSheet)))
                    return true;
            return false;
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
