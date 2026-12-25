using System;
using Microsoft.Xna.Framework;
using Terraria;

namespace Terrarium3D.Tests;

// One click with a gun, bow or spell and the flight of what it fired, for tests
// that do not run the game's own player and projectile loops.
public static class WeaponShots
{
    public static bool Use(Player player, Player3D body, Vector3 eye, Vector3 aim)
    {
        if (RangedMagic3D.IsCustom3D(player.HeldItem))
            return RangedMagic3D.TryUse(player, body, eye, aim, out _);
        if (Melee3D.HandlesExclusively(player.HeldItem))
            return false;
        body.SyncToTerraria(player);
        player.itemAnimation = player.itemTime = player.reuseDelay = 0;
        player.controlUseItem = player.releaseUseItem = true;
        int spawned = Projectile3D.RunItemCheckIn3D(static p => p.ItemCheck(), player, eye, aim);
        player.controlUseItem = false;
        return spawned > 0;
    }

    public static void Tick(Player player, Player3D body)
    {
        RangedMagic3D.Update(1f / 60f, player, body);
        for (int i = 0; i < Main.maxProjectiles; i++)
            if (Main.projectile[i].active && Main.projectile[i].friendly)
                Main.projectile[i].Update(i);
    }
}
