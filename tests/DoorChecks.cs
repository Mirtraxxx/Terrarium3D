using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ObjectData;

namespace Terrarium3D.Tests;

// Doors and tall gates for mobs moved in 3D: the real NPC.UpdateNPC and Enemy3D.Update.
public static class DoorChecks
{
    private const int FloorY = 150; // MovementChecks.Flat
    private const int Door = 160;
    private static float Home => World3D.HomeZ + 0.5f;

    // A closed door (or tall gate) in the 2D map (so in the doorway layers), walled above and beside
    // so that the way through it is the only one.
    private static void Build(float playerZ, int playerX, bool gate = false)
    {
        int height = gate ? 5 : 3;
        if (gate && typeof(TileObjectData).GetField("_data", BindingFlags.NonPublic | BindingFlags.Static)
            .GetValue(null) == null)
            TileObjectData.Initialize(); // the game has it loaded; gates need it
        RangedChecks.Setup();
        World3D.Reset(); // drop the open air: the door is a voxel there
        for (int y = FloorY - 20; y < FloorY - height; y++)
            SyntheticWorld.Set(Door, y, TileID.Stone);
        for (int row = 0; row < height; row++)
            SyntheticWorld.Set(Door, FloorY - height + row, gate ? TileID.TallGateClosed : TileID.ClosedDoor,
                0, gate && row > 0 ? row * 18 + 2 : row * 18);
        for (int z = World3D.HomeZ - 12; z <= World3D.HomeZ + 12; z++)
            if (Math.Abs(z - World3D.HomeZ) > 1)
                for (int y = FloorY - height; y < FloorY; y++)
                    World3D.PlaceBlock(Door, y, z, TileID.Stone);
        RangedChecks.Stand(playerX, playerZ);
    }

    private static ushort DoorTile => Main.tile[Door, FloorY - 2].TileType;
    private static bool Open => DoorTile is TileID.OpenDoor or TileID.TallGateOpen;

    internal static bool Until(Func<bool> done, int ticks, NPC npc)
    {
        for (int t = 0; t < ticks && !done(); t++)
        {
            npc.life = npc.lifeMax;
            RangedChecks.Tick();
        }
        return done();
    }

    // Vanilla's rules for the mobs 3D steers itself: fighters and townsfolk.
    public static void Steered()
        => Run(check =>
        {
            foreach (bool bloodMoon in new[] { true, false })
            {
                Build(Home, Door + 2); // close enough that nobody flanks
                Main.bloodMoon = bloodMoon;
                NPC zombie = RangedChecks.Spawn(NPCID.Zombie, Door - 2, Home);
                bool opened = Until(() => Open, 1200, zombie);
                check(opened == bloodMoon, bloodMoon ? "blood moon zombie never opened the door"
                    : "a zombie opened a door outside a blood moon");
            }

            Build(Home, Door + 2, gate: true);
            Main.bloodMoon = true;
            NPC at = RangedChecks.Spawn(NPCID.Zombie, Door - 2, Home);
            check(Until(() => Open, 1200, at), "blood moon zombie never opened the tall gate");
            Main.bloodMoon = false;

            Build(Home, Door - 12);
            Main.dayTime = false;
            NPC guide = RangedChecks.Spawn(NPCID.Zombie, Door - 4, Home); // NewNPC names townsfolk
            Vector2 stood = guide.Bottom;
            guide.SetDefaults(NPCID.Guide);
            guide.active = true;
            guide.Bottom = stood;
            guide.homeless = false;
            (guide.homeTileX, guide.homeTileY) = (Door + 30, FloorY);
            check(Until(() => Open, 1500, guide), "a townsperson going home at night never opened the door");
            check(Until(() => DoorTile == TileID.ClosedDoor && Enemy3D.GetWorldBottom(guide).X > Door + 1, 1500, guide),
                "the townsperson did not shut the door behind them");
        });

    // Ranged walkers run vanilla's own door code.
    public static void Ranged()
        => Run(check =>
        {
            Build(Home, Door + 6);
            NPC nailhead = RangedChecks.Spawn(NPCID.Nailhead, Door - 5, Home);
            check(Until(() => Open, 1200, nailhead), "a Nailhead never opened the door to the player");

            Build(Home, Door + 6, gate: true);
            NPC other = RangedChecks.Spawn(NPCID.Nailhead, Door - 5, Home);
            check(Until(() => Open, 1200, other), "a Nailhead never opened the tall gate to the player");

            // The door is the 2D map's: a walker 10 layers away is not standing at it, even
            // when something on its own layer holds it at that very X.
            RangedChecks.Setup(); // open air off HomeZ
            for (int row = 0; row < 3; row++)
                SyntheticWorld.Set(Door, FloorY - 3 + row, TileID.ClosedDoor, 0, row * 18);
            RangedChecks.Stand(Door + 6, Home + 10f);
            World3D.PlaceBlock(Door, FloorY - 3, World3D.HomeZ + 10, TileID.Stone); // head height: no jump
            NPC away = RangedChecks.Spawn(NPCID.Nailhead, Door - 1, Home + 10f);
            check(!Until(() => Open, 600, away), "a walker on another layer opened the door");
        });

    internal static void Run(Action<Action<bool, string>> run)
    {
        var failures = new List<string>();
        try
        {
            RangedChecks.Mode(true);
            run((ok, what) => { if (!ok) failures.Add(what); });
        }
        finally
        {
            Main.bloodMoon = false;
            RangedChecks.Mode(false);
            foreach (NPC n in Main.npc)
                n.active = false;
            foreach (Projectile p in Main.projectile)
                p.active = false;
            Enemy3D.Reset();
            World3D.Reset();
        }
        Checks.Assert(failures.Count == 0, string.Join("\n  ", failures));
    }
}
