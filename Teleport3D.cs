using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace Terrarium3D;

// Vanilla teleports move only the hidden 2D player, which every tick is put back where the 3D
// one stands: bring the 3D one along. Mirrors and recall potions go through Spawn, the rest
// (teleporters, pylons, conches, potions, portals) through Teleport.
public sealed class Teleport3D : ModSystem
{
    public override void Load()
    {
        On_Player.Spawn += (orig, self, context) =>
        {
            orig(self, context);
            Arrive(self);
        };
        On_Player.Teleport += (orig, self, to, style, extra) =>
        {
            orig(self, to, style, extra);
            if (style != TeleportationStyleID.RodOfDiscord) // aims with the 2D cursor
                Arrive(self);
        };
    }

    private static void Arrive(Player self)
    {
        if (!TerrariumSystem.Active3D || Main.gameMenu || self.whoAmI != Main.myPlayer || self.dead)
            return;
        Player3D body = TerrariumSystem.Player;
        (float yaw, float facing, float pitch) = (body.Yaw, body.FacingYaw, body.Pitch);
        body.SyncFromTerraria(self);
        (body.Yaw, body.FacingYaw, body.Pitch) = (yaw, facing, pitch);
        Minecart3D.Reset();
    }
}
