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

        private static readonly string[] WindowFields =
            { "itemBrowser", "npcBrowser", "recipeBrowser", "extendedCheatMenu", "paintToolsUI" };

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

        // A window sliding away is still Visible but already hidden.
        private static bool IsShown(object window)
        {
            if (window == null)
                return false;
            Type type = window.GetType();
            return type.GetProperty("Visible", Any)?.GetValue(window) is true
                && type.GetField("hidden", Any)?.GetValue(window) is false;
        }
    }
}
