using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace Terrarium3D.Tests;

public static class TownChecks
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private const int FloorY = 150; // MovementChecks.Flat
    private const int DoorX = 130;

    // The Old Man must be at the dungeon door when the player gets there, whatever
    // happened to him before, and vanilla must still be able to remove him.
    public static void OldMan()
    {
        typeof(MovementChecks).GetMethod("Flat", Any).Invoke(null, null);
        typeof(TerrariumSystem).GetProperty("Active3D", Any).SetValue(null, true);
        Main.rand ??= new Terraria.Utilities.UnifiedRandom(1);
        Main.dungeonX = DoorX;
        Main.dungeonY = FloorY;
        // The dungeon shaft, right beside the door.
        for (int x = DoorX + 4; x < DoorX + 10; x++)
            for (int y = FloorY; y < FloorY + 40; y++)
                SyntheticWorld.Clear(x, y);
        World3D.Reset();
        // Bricks in front of and behind the door, close to the vanilla slice.
        var xs = new List<int>(); var ys = new List<int>(); var zs = new List<int>();
        for (int x = DoorX - 20; x < DoorX + 4; x++)
            for (int y = FloorY - 6; y < FloorY; y++)
                for (int z = 0; z < World3D.Depth; z++)
                    if (Math.Abs(z - World3D.HomeZ) > 3)
                    {
                        xs.Add(x); ys.Add(y); zs.Add(z);
                    }
        var bricks = new ushort[xs.Count];
        Array.Fill(bricks, (ushort)(TileID.BlueDungeonBrick + 1));
        World3D.ImportOverrides(xs.ToArray(), ys.ToArray(), zs.ToArray(), bricks);
        Simulate(DoorX + 7);

        // Keep the same flat surrounding grade so walking outside cannot
        // be mistaken for falling down the adjacent shaft.
        DungeonEntranceChecks.Build(flat: true);
        Checks.Assert(World3D.IsSolid(DoorX + 2, FloorY - 3, World3D.HomeZ - 37), "missing colonnade pillar");
        Simulate(DoorX - 35);
    }

    private static void Simulate(int shaftX)
    {
        Player3D player = TerrariumSystem.Player;
        bool downed = NPC.downedBoss3;
        NPC.downedBoss3 = false;
        int lost = 0, buried = 0, fallen = 0;
        string first = "";
        for (int who = 0; who < 40; who++)
        {
            foreach (NPC other in Main.npc) other.active = false;
            Enemy3D.Reset();
            var npc = new NPC { whoAmI = who, active = true, type = NPCID.OldMan, townNPC = true, friendly = true,
                aiStyle = NPCAIStyleID.Passive, width = 18, height = 40, damage = 10, life = 250, lifeMax = 250 };
            Main.npc[who] = npc;
            npc.Bottom = new Vector2(DoorX * 16 + 8, FloorY * 16);

            // Five minutes of wandering in view, then the player leaves and comes back.
            player.Position = new Vector3(DoorX - 15, -FloorY, World3D.HomeZ + 0.5f);
            for (int t = 0; t < 5 * 60 * 60; t++)
            {
                Enemy3D.Update(1f / 60f, player);
                if (t == 60 && Buried(npc)) buried++;
            }
            if (npc.Bottom.Y > (FloorY + 1) * 16) fallen++;
            // Lost down the shaft, as in worlds already played with the bug.
            Enemy3D.Reset();
            npc.Bottom = new Vector2(shaftX * 16, (FloorY + 40) * 16);
            player.Position.X = DoorX - 100;
            for (int t = 0; t < 120; t++) Enemy3D.Update(1f / 60f, player);
            player.Position.X = DoorX - 15;
            for (int t = 0; t < 120; t++) Enemy3D.Update(1f / 60f, player);
            if (Math.Abs(npc.Bottom.X / 16f - DoorX) > 13f || npc.Bottom.Y > (FloorY + 1) * 16 || Buried(npc))
            {
                lost++;
                first = $"{npc.Bottom / 16f}, z {Enemy3D.GetZ(npc)}";
            }
        }
        var gone = Main.npc[39];
        bool before = Enemy3D.IsControlling(gone);
        gone.ai[3] = 1f; // NPC.SpawnSkeletron
        bool cursed = Enemy3D.IsControlling(gone);
        gone.ai[3] = 0f;
        NPC.downedBoss3 = true;
        bool beaten = Enemy3D.IsControlling(gone);
        NPC.downedBoss3 = downed;
        gone.active = false;
        Enemy3D.Reset();
        World3D.Reset();
        Checks.Assert(buried == 0 && fallen == 0 && lost == 0,
            $"of 40: {buried} inside bricks, {fallen} fell down the shaft, {lost} not at the door on return ({first})");
        Checks.Assert(before && !cursed && !beaten, $"controlled: {before}, after the curse {cursed}, after Skeletron {beaten}");
    }

    private static bool Buried(NPC npc)
    {
        Vector3 p = Enemy3D.GetWorldBottom(npc);
        for (int dy = 0; dy < 2; dy++)
            if (World3D.IsSolid((int)MathF.Floor(p.X), (int)MathF.Floor(-p.Y - 0.05f) - dy, (int)MathF.Floor(p.Z)))
                return true;
        return false;
    }
}
