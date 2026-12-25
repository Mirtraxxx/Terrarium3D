using System;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace Terrarium3D;

// Faster placing, each player's own setting. It is for building, not for walling off a fight: with a boss
// alive, or for a while after a hit either way, placing goes at the game's own speed.
public static class Building3D
{
    internal const uint Calm = 5 * 60; // ticks

    private static uint _foughtAt;
    private static bool _fought;

    internal static void Fought() => (_foughtAt, _fought) = (Main.GameUpdateCount, true);
    internal static void Reset() => _fought = false;

    internal static bool InCombat
    {
        get
        {
            if (_fought && Main.GameUpdateCount - _foughtAt < Calm)
                return true;
            foreach (NPC npc in Main.npc)
                if (npc is { active: true } && (npc.boss || Enemy3D.IsBossWorm(npc) || npc.type == NPCID.WallofFlesh))
                    return true;
            return false;
        }
    }

    internal static float Cooldown(float seconds, int times) => InCombat ? seconds : seconds / Math.Max(1, times);

    // Mining helps no fight, so it keeps its speed in one.
    internal static float MineCooldown(float seconds, int times) => MathF.Max(1f / 60f, seconds / Math.Max(1, times));
}

public sealed class Building3DPlayer : ModPlayer
{
    public override void PostHurt(Player.HurtInfo info)
    {
        // A fall or a cactus while building is no fight.
        if (Player.whoAmI == Main.myPlayer && info.DamageSource.TryGetCausingEntity(out _))
            Building3D.Fought();
    }

    public override void OnEnterWorld() => Building3D.Reset();
}

public sealed class Building3DNPC : GlobalNPC
{
    public override void HitEffect(NPC npc, NPC.HitInfo hit)
    {
        if (!npc.friendly && !npc.CountsAsACritter && npc.type != NPCID.TargetDummy && npc.playerInteraction[Main.myPlayer])
            Building3D.Fought();
    }
}
