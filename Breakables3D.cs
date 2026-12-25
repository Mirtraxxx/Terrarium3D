using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Enums;
using Terraria.ModLoader;

namespace Terrarium3D;

// Pots, cobwebs, grass, vines and the rest of vanilla's tileCut break under any swing, tool or shot
// that reaches where they stand in depth.
public static class Breakables3D
{
    private const int PerSwing = 4;

    // The shot whose CutTiles is running.
    private static Projectile _cutter;

    internal static bool IsBreakable(int tx, int ty)
    {
        Tile tile = Main.tile[tx, ty];
        return tile.HasTile && tile.TileType < Main.tileCut.Length && Main.tileCut[tile.TileType];
    }

    private static void Break(int tx, int ty) => World3D.EditTiles(tx, ty, () => WorldGen.KillTile(tx, ty));

    // In the arc in front, or anywhere very close. How many broke.
    internal static int Swing(Vector3 origin, Vector3 aim, float reach, Action<Vector3> broke = null)
    {
        float maxReach = MathF.Max(reach + 1.2f, 4.5f);
        int cx = (int)MathF.Floor(origin.X), cy = (int)MathF.Floor(-origin.Y), r = (int)MathF.Ceiling(maxReach);
        int smashed = 0;
        for (int tx = Math.Max(1, cx - r); tx <= Math.Min(Main.maxTilesX - 2, cx + r); tx++)
        for (int ty = Math.Max(1, cy - r); ty <= Math.Min(Main.maxTilesY - 2, cy + r) && smashed < PerSwing; ty++)
        {
            if (!IsBreakable(tx, ty))
                continue;
            Vector3 at = new(tx + 0.5f, -(ty + 0.5f), World3D.GetPropZ(tx, ty, Main.tile[tx, ty].TileType)), to = at - origin;
            float distance = to.Length();
            if (distance > maxReach || distance < 0.01f || distance > 2.2f && Vector3.Dot(to / distance, aim) < 0.55f)
                continue;
            Break(tx, ty);
            broke?.Invoke(at);
            smashed++;
        }
        return smashed;
    }

    // Vanilla picks the tiles in X and Y; the shot must be at their depth too.
    internal static bool Reaches(Projectile shot, int tx, int ty)
    {
        float z = Projectile3D.GetZ(shot);
        if (Projectile3D.FriendlyPlanar(shot))
        {
            // A blade or beam runs along its plane from its centre.
            Vector3 heading = Projectile3D.Heading(shot);
            if (MathF.Abs(heading.X) > 0.1f)
                z += (tx + 0.5f - shot.Center.X / 16f) * heading.Z / heading.X;
        }
        return MathF.Abs(World3D.GetPropZ(tx, ty, Main.tile[tx, ty].TileType) - z) <= 1f + Enemy3D.ShotDepth(shot) / 32f;
    }

    internal static void InstallHooks()
    {
        On_Projectile.CutTiles += (orig, self) =>
        {
            Projectile outer = _cutter;
            _cutter = TerrariumSystem.Active3D ? self : null;
            try { orig(self); }
            finally { _cutter = outer; }
        };
        On_WorldGen.CanCutTile += (orig, x, y, context) =>
        {
            if (!orig(x, y, context))
                return false;
            if (_cutter == null || context != TileCuttingContext.AttackProjectile)
                return true;
            if (Reaches(_cutter, x, y))
                Break(x, y); // here and not in vanilla's loop, so the 3D world hears of it
            return false;
        };
    }
}

public sealed class Breakables3DSystem : ModSystem
{
    public override void Load() => Breakables3D.InstallHooks();
}
