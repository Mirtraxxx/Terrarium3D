using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;
using Terraria.ObjectData;

namespace Terrarium3D.Tests;

// Doors placed off HomeZ: placement, right-click open/close, player blocking/passage,
// steered/ranged door-opening enemies on that layer, reload, and mining.
internal static class Door3DChecks
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic
        | BindingFlags.Static | BindingFlags.Instance;
    private const int FloorY = 150; // MovementChecks.Flat
    private const int DoorX = 160;

    private static void BuildWallWithDoorway(int z, int playerX, bool placeDoor = true, int doorSpan = 1)
    {
        if (typeof(TileObjectData).GetField("_data", Any).GetValue(null) == null)
            TileObjectData.Initialize();
        RangedChecks.Setup();
        World3D.Reset();
        Placing3D.Reset();
        Crafting3D.Reset();
        Chest3D.Reset();
        typeof(World3D).Assembly.GetType("Terrarium3D.Door3D")?.GetMethod("Reset", Any)?.Invoke(null, null);

        // Open corridor along z +/- 6 around the off-HomeZ layer, with a flat floor at FloorY.
        var xs = new List<int>();
        var ys = new List<int>();
        var zs = new List<int>();
        var vals = new List<ushort>();
        for (int x = DoorX - 25; x <= DoorX + 25; x++)
            for (int lz = z - 6; lz <= z + 6; lz++)
                for (int y = FloorY - 12; y <= FloorY; y++)
                {
                    if (lz == World3D.HomeZ)
                        continue;
                    bool isFloor = y == FloorY;
                    bool inDoorway = lz >= z && lz < z + doorSpan && y >= FloorY - 3 && y < FloorY;
                    bool isWall = x == DoorX && !inDoorway;
                    xs.Add(x);
                    ys.Add(y);
                    zs.Add(lz);
                    vals.Add((ushort)(isFloor || isWall ? TileID.Stone + 1 : 0));
                }
        World3D.ImportOverrides(xs.ToArray(), ys.ToArray(), zs.ToArray(), vals.ToArray());

        RangedChecks.Stand(playerX, z + doorSpan * 0.5f);
        TerrariumSystem.Player.SyncFromTerraria(Main.LocalPlayer);
        TerrariumSystem.Player.Position = new Vector3(playerX + 0.5f, -FloorY, z + doorSpan * 0.5f);
        TerrariumSystem.Player.SyncToTerraria(Main.LocalPlayer);

        if (placeDoor)
        {
            Player p = Main.LocalPlayer;
            var doorItem = new Item
            {
                type = ItemID.WoodenDoor,
                netID = ItemID.WoodenDoor,
                createTile = TileID.ClosedDoor,
                placeStyle = 0,
                stack = doorSpan + 1,
                maxStack = 9999,
                consumable = true
            };
            p.inventory[0] = doorItem;
            for (int dz = 0; dz < doorSpan; dz++)
                Checks.Assert(Placing3D.Place(p, doorItem, DoorX, FloorY - 1, z + dz), $"off-HomeZ door at z={z + dz} failed to place");
            Checks.Assert(doorItem.stack == 1, "placing off-HomeZ door did not consume item");
        }
    }

    private static bool DoorClosed(int z)
        => World3D.IsSolid(DoorX, FloorY - 1, z)
            && World3D.IsSolid(DoorX, FloorY - 2, z)
            && World3D.IsSolid(DoorX, FloorY - 3, z);

    private static bool DoorOpen(int z)
        => !World3D.IsSolid(DoorX, FloorY - 1, z)
            && !World3D.IsSolid(DoorX, FloorY - 2, z)
            && !World3D.IsSolid(DoorX, FloorY - 3, z);

    private static bool Until(Func<bool> done, int ticks, NPC npc)
    {
        for (int t = 0; t < ticks && !done(); t++)
        {
            npc.life = npc.lifeMax;
            Main.LocalPlayer.statLife = Main.LocalPlayer.statLifeMax2;
            RangedChecks.Tick();
        }
        return done();
    }

    public static void Run()
    {
        int z = World3D.HomeZ + 12;
        var interact = typeof(TerrariumSystem).GetMethod("TryInteractNearbyChestOrDoor", Any);
        var sys = new TerrariumSystem();
        var doorSysType = typeof(World3D).Assembly.GetType("Terrarium3D.Door3DSystem");
        var doorSys = doorSysType != null ? (ModSystem)Activator.CreateInstance(doorSysType) : null;

        try
        {
            RangedChecks.Mode(true);

            // 1. Placed off-HomeZ door blocks the player, opens on right-click to let the player
            //    through, refuses closing on top of the player, and closes again once clear.
            BuildWallWithDoorway(z, DoorX - 2);
            Checks.Assert(!Main.tile[DoorX, FloorY - 1].HasTile, "off-HomeZ door leaked into Main.tile on HomeZ");
            Checks.Assert(DoorClosed(z), "newly placed off-HomeZ door is not solid across all 3 tiles");

            // Walking east into closed door is blocked.
            Player3D body = TerrariumSystem.Player;
            for (int t = 0; t < 40; t++)
                body.UpdateDiorama(1f / 60f, 1f, 0f, false, false, false, Main.LocalPlayer);
            Checks.Assert(body.Position.X < DoorX, $"closed off-HomeZ door did not block player (X={body.Position.X:F2})");

            // Right-click opens it.
            bool ClickDoor(int standX)
            {
                RangedChecks.Stand(standX, z + 0.5f);
                Vector3 eye = body.Position + new Vector3(0f, Player3D.EyeHeight, 0f);
                Vector3 target = new(DoorX + 0.5f, -(FloorY - 1.5f), z + 0.5f);
                return (bool)interact.Invoke(sys, new object[] { Main.LocalPlayer, eye, Vector3.Normalize(target - eye) });
            }

            Checks.Assert(ClickDoor(DoorX - 2), "right-click did not interact with closed off-HomeZ door");
            Checks.Assert(DoorOpen(z), "off-HomeZ door did not open after right-click");

            // Walking east passes through the open door.
            for (int t = 0; t < 60; t++)
                body.UpdateDiorama(1f / 60f, 1f, 0f, false, false, false, Main.LocalPlayer);
            Checks.Assert(body.Position.X > DoorX + 1.5f, $"player could not walk through open off-HomeZ door (X={body.Position.X:F2})");

            // Standing inside the doorway blocks closing.
            RangedChecks.Stand(DoorX, z + 0.5f);
            Vector3 insideEye = body.Position + new Vector3(0f, Player3D.EyeHeight, 0f);
            interact.Invoke(sys, new object[] { Main.LocalPlayer, insideEye, -Vector3.UnitY });
            Checks.Assert(DoorOpen(z), "off-HomeZ door closed on top of the player");

            // Standing clear -> right-click closes it again.
            Checks.Assert(ClickDoor(DoorX + 2), "right-click did not interact with open off-HomeZ door");
            Checks.Assert(DoorClosed(z), "off-HomeZ door did not close after right-click");

            // 2. Save/load keeps the door openable on that layer, and mining removes all 3 cells + drops 1 door.
            var worldTag = new TagCompound();
            var doorTag = new TagCompound();
            sys.SaveWorldData(worldTag);
            doorSys?.SaveWorldData(doorTag);
            World3D.Reset();
            typeof(World3D).Assembly.GetType("Terrarium3D.Door3D")?.GetMethod("Reset", Any)?.Invoke(null, null);
            sys.LoadWorldData(worldTag);
            doorSys?.LoadWorldData(doorTag);
            Checks.Assert(DoorClosed(z), "off-HomeZ door lost solid state after reload");
            Checks.Assert(ClickDoor(DoorX - 2) && DoorOpen(z), "off-HomeZ door could not open after reload");
            Checks.Assert(ClickDoor(DoorX - 2) && DoorClosed(z), "off-HomeZ door could not close after reload");

            for (int i = 0; i < Main.item.Length; i++)
                Main.item[i] = new Item();
            Checks.Assert(World3D.MineBlock(DoorX, FloorY - 2, z), "off-HomeZ door could not be mined");
            Checks.Assert(DoorOpen(z) && !World3D.TryGetOverride(DoorX, FloorY - 1, z, out _)
                && !World3D.TryGetOverride(DoorX, FloorY - 3, z, out _), "mining one cell did not clear the whole door");
            Checks.Assert(Main.item.Count(i => i.active && i.type == ItemID.WoodenDoor) == 1,
                "mining off-HomeZ door did not drop exactly one Wooden Door");

            // 3. Door-opening enemies on that off-HomeZ layer:
            //    a) Zombie opens during Blood Moon, only knocks otherwise.
            foreach (bool bloodMoon in new[] { true, false })
            {
                BuildWallWithDoorway(z, DoorX + 2);
                Main.bloodMoon = bloodMoon;
                NPC zombie = RangedChecks.Spawn(NPCID.Zombie, DoorX - 2, z + 0.5f);
                bool opened = Until(() => DoorOpen(z), 1200, zombie);
                Checks.Assert(opened == bloodMoon, bloodMoon
                    ? "blood moon zombie never opened the off-HomeZ door"
                    : "a zombie opened an off-HomeZ door outside a blood moon");
            }
            Main.bloodMoon = false;

            //    b) Guide (width 1.125 tiles) opens a 2-wide off-HomeZ doorway at night, passes through, and shuts it behind them.
            BuildWallWithDoorway(z, DoorX - 12, doorSpan: 2);
            Main.dayTime = false;
            NPC guide = RangedChecks.Spawn(NPCID.Zombie, DoorX - 4, z + 1f);
            Vector2 stood = guide.Bottom;
            guide.SetDefaults(NPCID.Guide);
            guide.active = true;
            guide.Bottom = stood;
            guide.homeless = false;
            (guide.homeTileX, guide.homeTileY) = (DoorX + 30, FloorY);
            Checks.Assert(Until(() => DoorOpen(z) && DoorOpen(z + 1), 1500, guide), "townsperson never opened the off-HomeZ door at night");
            Checks.Assert(Until(() => DoorClosed(z) && DoorClosed(z + 1) && Enemy3D.GetWorldBottom(guide).X > DoorX + 1, 1500, guide),
                $"townsperson did not shut the off-HomeZ door behind them (pos={Enemy3D.GetWorldBottom(guide)}, open0={DoorOpen(z)}, open1={DoorOpen(z + 1)})");

            //    c) Ranged walker (Nailhead) opens the off-HomeZ door too.
            BuildWallWithDoorway(z, DoorX + 6);
            NPC nailhead = RangedChecks.Spawn(NPCID.Nailhead, DoorX - 5, z + 0.5f);
            Checks.Assert(Until(() => DoorOpen(z), 1200, nailhead), "Nailhead never opened the off-HomeZ door");
        }
        finally
        {
            Main.bloodMoon = false;
            Main.dayTime = true;
            RangedChecks.Mode(false);
            foreach (NPC n in Main.npc)
                n.active = false;
            foreach (Projectile p in Main.projectile)
                p.active = false;
            Enemy3D.Reset();
            World3D.Reset();
            Placing3D.Reset();
            typeof(World3D).Assembly.GetType("Terrarium3D.Door3D")?.GetMethod("Reset", Any)?.Invoke(null, null);
        }
    }
}
