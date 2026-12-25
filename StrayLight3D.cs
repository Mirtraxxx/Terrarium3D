using Terraria;
using Terraria.Graphics.Light;
using Terraria.ModLoader;

namespace Terrarium3D;

// Vanilla lights tiles in X and Y only, and the ground takes its light at every depth: a fallen
// star lit a stripe across the whole land, and left it there when it was picked up. Above ground,
// what moves about gives the tiles no light; its own sprite still glows.
internal sealed class StrayLight3D : ModSystem
{
    private static int _moving; // inside the update of something that moves about

    private static bool Drops(int y) => _moving > 0 && TerrariumSystem.Active3D && y < Main.worldSurface;

    public override void Load() => InstallHooks();

    internal static void InstallHooks()
    {
        On_LightingEngine.AddLight += (orig, self, x, y, color) => { if (!Drops(y)) orig(self, x, y, color); };
        On_LegacyLighting.AddLight += (orig, self, x, y, color) => { if (!Drops(y)) orig(self, x, y, color); };
        On_Item.UpdateItem += (orig, self, i) =>
        {
            _moving++;
            try { orig(self, i); }
            finally { _moving--; }
        };
        On_Projectile.Update += (orig, self, i) =>
        {
            _moving++;
            try { orig(self, i); }
            finally { _moving--; }
        };
        On_Dust.UpdateDust += orig =>
        {
            _moving++;
            try { orig(); }
            finally { _moving--; }
        };
    }
}
