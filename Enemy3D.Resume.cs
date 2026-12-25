using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace Terrarium3D;

public static partial class Enemy3D
{
    // Bosses, and what fights with them, that go through a switch between 2D and 3D.
    private static bool Switches(NPC npc)
        => npc.type is NPCID.KingSlime or NPCID.EyeofCthulhu or NPCID.ServantofCthulhu or NPCID.QueenBee or NPCID.Deerclops
            || IsSkeletron(npc) || IsBrain(npc) || IsBossWorm(npc) || IsSwungBoss(npc) || IsWallPart(npc);

    // Going to 2D, which has no depth: a boss beside the player in depth would land on top of
    // them. It comes around to their side instead, as far away as it was. A worm keeps its line,
    // and the Wall of Flesh has none.
    public static void Flatten()
    {
        Vector3 player = TerrariumSystem.Player.Position;
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC npc = Main.npc[i];
            ref MobState s = ref States[i];
            if (!s.Active || !npc.active || !Switches(npc) || IsBossWorm(npc) || IsWallPart(npc))
                continue;
            float dx = s.Pos.X - player.X, dz = s.Pos.Z - player.Z;
            float x = player.X + (dx < 0f ? -1f : 1f) * MathF.Sqrt(dx * dx + dz * dz);
            x = Math.Clamp(x, 42f, Math.Max(42f, Main.maxTilesX - 42f)); // vanilla's border
            var place = new Vector2(x * 16f - npc.width / 2f, npc.position.Y);
            if (npc.noTileCollide || !Collision.SolidCollision(place, npc.width, npc.height))
                npc.position = place;
            s.Pos.Z = World3D.HomeZAt(npc.Center); // where the player comes back, too
        }
    }

    // Back in 3D after a while in 2D, where vanilla moved them: take the fight up where
    // it is now, not where 3D was left.
    public static void Resume()
    {
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC npc = Main.npc[i];
            ref MobState s = ref States[i];
            if (!s.Active || !npc.active || !Switches(npc))
                continue;
            s.Pos.X = npc.Center.X / 16f;
            s.Pos.Y = -npc.Bottom.Y / 16f;
            s.Vel = new Vector3(npc.velocity.X, -npc.velocity.Y, 0f) * PxTick;
        }
    }
}
