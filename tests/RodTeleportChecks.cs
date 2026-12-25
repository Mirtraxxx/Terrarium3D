using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace Terrarium3D.Tests;

// Rod of Discord and Rod of Harmony in 3D: teleports to the 3D crosshair (including depth),
// blocks solid targets and pre-Plantera Lihzahrd Temple, applies vanilla Chaos State and damage
// on Rod of Discord, and neither on Rod of Harmony.
internal static class RodTeleportChecks
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic
        | BindingFlags.Static | BindingFlags.Instance;
    private static bool _loaded;
    private static readonly List<IDisposable> Hooks = new();

    private static void InitOnce()
    {
        if (_loaded)
            return;
        _loaded = true;
        foreach (var (type, name) in new[]
        {
            (typeof(Main), "NotifyOfEvent"),
            (typeof(Lighting), "Clear"),
            (typeof(Player), "ForceUpdateBiomes")
        })
        {
            Hooks.Add(new ILHook(type.GetMethod(name, Any), il =>
            {
                il.Body.Instructions.Clear();
                il.IL.Emit(Mono.Cecil.Cil.OpCodes.Ret);
            }));
        }
        foreach (string loaderName in new[]
        {
            "Terraria.ModLoader.BuffLoader",
            "Terraria.ModLoader.ItemLoader",
            "Terraria.ModLoader.PlayerLoader",
            "Terraria.ModLoader.WallLoader",
            "Terraria.ModLoader.TileLoader"
        })
        {
            var loader = typeof(ModLoader).Assembly.GetType(loaderName);
            if (loader == null)
                continue;
            foreach (FieldInfo f in loader.GetFields(Any))
                if (f.IsStatic && f.Name.StartsWith("Hook") && f.FieldType.IsArray && f.GetValue(null) == null)
                    f.SetValue(null, Array.CreateInstance(f.FieldType.GetElementType(), 0));
        }

        var tpSys = typeof(TerrariumSystem).Assembly.GetType("Terrarium3D.Teleport3D");
        if (tpSys != null)
            ((ModSystem)Activator.CreateInstance(tpSys)).Load();
    }

    private static void AimAt(Player3D body, Vector3 target)
    {
        Vector3 eye = body.Position + new Vector3(0f, Player3D.EyeHeight, 0f);
        Vector3 d = Vector3.Normalize(target - eye);
        body.Pitch = MathF.Asin(Math.Clamp(d.Y, -0.99f, 0.99f));
        body.Yaw = MathF.Atan2(-d.X, -d.Z);
        body.FacingYaw = body.Yaw;
    }

    public static void Run()
    {
        SyntheticWorld.Build();
        InitOnce();
        World3D.Reset();

        int floor = 160; // below Main.worldSurface so temple wall check is active
        Main.worldSurface = 100;
        Main.rockLayer = 130;
        for (int x = 80; x <= 220; x++)
        {
            for (int y = 130; y < floor; y++)
            {
                SyntheticWorld.Clear(x, y);
                SyntheticWorld.Wall(x, y, WallID.None);
            }
            for (int y = floor; y <= floor + 4; y++)
                SyntheticWorld.Set(x, y, TileID.Stone);
        }

        // Carve a wide open hall across depth [HomeZ - 25 .. HomeZ + 25] above floor.
        int home = World3D.HomeZ;
        var xs = new List<int>();
        var ys = new List<int>();
        var zs = new List<int>();
        var vals = new List<ushort>();
        for (int x = 90; x <= 200; x++)
            for (int z = home - 25; z <= home + 25; z++)
            {
                if (z == home)
                    continue;
                for (int y = floor - 14; y <= floor; y++)
                {
                    xs.Add(x);
                    ys.Add(y);
                    zs.Add(z);
                    vals.Add((ushort)(y == floor ? TileID.Stone + 1 : 0));
                }
            }
        World3D.ImportOverrides(xs.ToArray(), ys.ToArray(), zs.ToArray(), vals.ToArray());

        // Solid wall on HomeZ at x=120..124 so 2D is solid there, while z = home + 18 is open air!
        for (int x = 120; x <= 124; x++)
            for (int y = floor - 5; y < floor; y++)
                SyntheticWorld.Set(x, y, TileID.Stone);

        // Cramped 1-tile-high niche on z = home + 15 at x=140..144 (with back wall at z = home + 16):
        // player (2.5 tall) cannot fit.
        for (int x = 140; x <= 144; x++)
        {
            for (int y = floor - 5; y <= floor - 2; y++)
                World3D.PlaceBlock(x, y, home + 15, TileID.Stone);
            for (int y = floor - 5; y <= floor - 1; y++)
                World3D.PlaceBlock(x, y, home + 16, TileID.Stone);
        }

        // Lihzahrd Temple room at x=165..175, y=floor-6..floor-1 (unsafe Lihzahrd wall).
        for (int x = 165; x <= 175; x++)
            for (int y = floor - 6; y < floor; y++)
                SyntheticWorld.Wall(x, y, WallID.LihzahrdBrickUnsafe);

        var activeProp = typeof(TerrariumSystem).GetProperty("Active3D", Any);
        var useRod = typeof(Player).GetMethod("ItemCheck_UseTeleportRod", Any);
        int savedMe = Main.myPlayer;
        bool savedMenu = Main.gameMenu;
        bool savedPlant = NPC.downedPlantBoss;

        try
        {
            activeProp.SetValue(null, true);
            Main.gameMenu = false;
            Main.myPlayer = 0;
            Main.screenWidth = 1920;
            Main.screenHeight = 1080;
            var player = new Player
            {
                whoAmI = 0,
                width = 20,
                height = 42,
                gravDir = 1f,
                statLife = 500,
                statLifeMax = 500,
                statLifeMax2 = 500
            };
            Main.player[0] = player;

            Player3D body = TerrariumSystem.Player;
            body.Position = new Vector3(110.5f, -floor, home + 0.5f);
            body.SyncToTerraria(player);
            Main.screenPosition = player.Center - new Vector2(Main.screenWidth * 0.5f, Main.screenHeight * 0.5f);

            var rodDiscord = new Item { type = ItemID.RodofDiscord, netID = ItemID.RodofDiscord, useTime = 20, useAnimation = 20 };
            var rodHarmony = new Item { type = ItemID.RodOfHarmony, netID = ItemID.RodOfHarmony, useTime = 20, useAnimation = 20 };

            void Fire(Item rod)
            {
                body.SyncToTerraria(player);
                player.itemAnimation = 20;
                player.itemTime = 0;
                useRod.Invoke(player, new object[] { rod });
            }

            // 1. Rod of Discord into depth (z = home + 18, x = 122 where HomeZ is solid but z=home+18 is open!).
            Vector3 dest1 = new(122.5f, -floor, home + 18.5f);
            AimAt(body, dest1);
            float yawBefore = body.Yaw;
            Fire(rodDiscord);
            Checks.Assert(MathF.Abs(body.Position.X - dest1.X) < 1.2f
                && MathF.Abs(body.Position.Y - dest1.Y) < 0.5f
                && MathF.Abs(body.Position.Z - dest1.Z) < 1.2f,
                $"Rod of Discord did not teleport in depth: expected ~{dest1}, got {body.Position}");
            Checks.Assert(MathF.Abs(body.Yaw - yawBefore) < 0.01f, "Rod of Discord changed camera yaw");
            Checks.Assert(player.HasBuff(BuffID.ChaosState), "Rod of Discord did not apply Chaos State");
            Checks.Assert(player.statLife == 500, $"first Rod of Discord use dealt damage: life={player.statLife}");

            // 2. Second use with Chaos State active deals vanilla damage (statLifeMax2 / 7 = 71).
            player.chaosState = true;
            Vector3 dest2 = new(112.5f, -floor, home - 12.5f);
            AimAt(body, dest2);
            Fire(rodDiscord);
            Checks.Assert(MathF.Abs(body.Position.Z - dest2.Z) < 1.2f,
                $"second Rod of Discord use did not teleport to {dest2}, got {body.Position}");
            int expectedLife = 500 - 500 / 7;
            Checks.Assert(player.statLife == expectedLife,
                $"Chaos State damage wrong: expected life {expectedLife}, got {player.statLife}");

            // 3. Rod of Harmony teleports in depth with NO Chaos State and NO damage.
            player.ClearBuff(BuffID.ChaosState);
            player.chaosState = false;
            player.statLife = 500;
            Vector3 dest3 = new(122.5f, -floor, home + 12.5f);
            AimAt(body, dest3);
            Fire(rodHarmony);
            Checks.Assert(MathF.Abs(body.Position.Z - dest3.Z) < 1.2f,
                $"Rod of Harmony did not teleport in depth: expected ~{dest3}, got {body.Position}");
            Checks.Assert(!player.HasBuff(BuffID.ChaosState), "Rod of Harmony applied Chaos State");
            Checks.Assert(player.statLife == 500, "Rod of Harmony dealt damage");

            // 4. Cannot teleport into a cramped solid space (1-block gap at x=142, z=home+15).
            body.Position = new Vector3(142.5f, -floor, home + 10.5f);
            player.ClearBuff(BuffID.ChaosState);
            player.chaosState = false;
            Vector3 cramped = new(142.5f, -(floor - 0.5f), home + 15.5f);
            AimAt(body, cramped);
            Vector3 beforeBlocked = body.Position;
            Fire(rodDiscord);
            Checks.Assert(Vector3.Distance(body.Position, beforeBlocked) < 0.05f,
                $"Rod of Discord teleported into a solid/cramped space: {body.Position}");
            Checks.Assert(!player.HasBuff(BuffID.ChaosState), "failed Rod of Discord teleport applied Chaos State");

            // 5. No Lihzahrd Temple before Plantera, allowed after Plantera.
            body.Position = new Vector3(155.5f, -floor, home + 0.5f);
            Vector3 templeSpot = new(170.5f, -floor, home + 0.5f);
            NPC.downedPlantBoss = false;
            AimAt(body, templeSpot);
            Vector3 beforeTemple = body.Position;
            Fire(rodDiscord);
            Checks.Assert(Vector3.Distance(body.Position, beforeTemple) < 0.05f,
                $"Rod of Discord teleported into Lihzahrd Temple before Plantera: {body.Position}");
            Checks.Assert(!player.HasBuff(BuffID.ChaosState), "blocked temple teleport applied Chaos State");

            NPC.downedPlantBoss = true;
            AimAt(body, templeSpot);
            Fire(rodDiscord);
            Checks.Assert(MathF.Abs(body.Position.X - templeSpot.X) < 1.5f,
                $"Rod of Discord failed to teleport into temple after Plantera: {body.Position}");
        }
        finally
        {
            NPC.downedPlantBoss = savedPlant;
            activeProp.SetValue(null, false);
            Main.myPlayer = savedMe;
            Main.gameMenu = savedMenu;
            World3D.Reset();
        }
    }
}
