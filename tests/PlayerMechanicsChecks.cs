using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ObjectData;

namespace Terrarium3D.Tests;

// Headless checks for 3D player mechanics against vanilla Terraria 1.4.4.9.
public static class PlayerMechanicsChecks
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private const int FloorY = 150;
    private static bool _initDone;
    private static readonly List<object> _hooks = new();
    private static readonly List<(int X, int Y)> _switchesHit = new();

    private static float Home => World3D.HomeZ + 0.5f;
    private static float OffZ => World3D.HomeZ + 20.5f;

    private static void Set3D(bool active)
        => typeof(TerrariumSystem).GetProperty("Active3D", Any).SetValue(null, active);

    private static void EnsureInit()
    {
        RangedChecks.Setup();
        if (_initDone)
            return;
        _initDone = true;

        Main.netMode = 2;
        Mount.Initialize();
        Minecart.Initialize();
        Main.netMode = 0;
        TileObjectData.Initialize();
        Terraria.GameInput.PlayerInput.Initialize();

        for (int k = 0; k < Projectile.perIDStaticNPCImmunity.Length; k++)
            Projectile.perIDStaticNPCImmunity[k] ??= new uint[Main.maxNPCs + 1];

        foreach (string loader in new[]
        {
            "ItemLoader", "ProjectileLoader", "NPCLoader", "TileLoader", "WallLoader",
            "BuffLoader", "PlayerLoader", "SystemLoader", "CombinedHooks"
        })
        {
            Type t = typeof(Main).Assembly.GetType("Terraria.ModLoader." + loader);
            if (t == null) continue;
            foreach (FieldInfo f in t.GetFields(Any))
            {
                if (f.IsStatic && f.FieldType.IsArray && f.GetValue(null) == null
                    && (f.Name.StartsWith("Hook") || f.Name.StartsWith("hook")))
                    f.SetValue(null, Array.CreateInstance(f.FieldType.GetElementType(), 0));
            }
        }

        // Guard headless-unsafe UI / particle / notification calls.
        foreach (var (type, name) in new[]
        {
            (typeof(Main), "NotifyOfEvent"),
            (typeof(Lighting), "Clear"),
            (typeof(Player), "ForceUpdateBiomes"),
            (typeof(Player), "SavePlayer"),
            (typeof(WorldGen), "SaveAndQuit"),
            (typeof(WorldGen), "SaveAndQuitCallBack"),
            (typeof(Recipe), "FindRecipes"),
            (typeof(Terraria.GameInput.TriggersSet), "CopyInto"),
            (typeof(Terraria.GameContent.Achievements.AchievementsHelper), "HandleSpecialEvent"),
            (typeof(Terraria.GameContent.Achievements.AchievementsHelper), "HandleRunning")
        })
        {
            MethodInfo m = type.GetMethod(name, Any);
            if (m != null)
                _hooks.Add(new ILHook(m, il => { il.Body.Instructions.Clear(); il.IL.Emit(Mono.Cecil.Cil.OpCodes.Ret); }));
        }

        _hooks.Add(new Hook(typeof(Wiring).GetMethod("HitSwitch", new[] { typeof(int), typeof(int) }),
            new Action<Action<int, int>, int, int>((_, x, y) => _switchesHit.Add((x, y)))));

        // Install Hazards3D hooks if present (reflection so check runs before fix exists too).
        Type hazards = typeof(TerrariumSystem).Assembly.GetType("Terrarium3D.Hazards3D");
        hazards?.GetMethod("InstallHooks", Any)?.Invoke(null, null);
    }

    private static void ResetArena()
    {
        EnsureInit();
        RangedChecks.Setup();
        Set3D(false);
        _switchesHit.Clear();
        Melee3D.Reset();
        RangedMagic3D.Reset();
        Item3D.Reset();
        Projectile3D.Reset();
        Mount3D.Reset();
        Minecart3D.Reset();
        Placing3D.Reset();
        Crafting3D.Reset();
        Liquid3D.Reset();
        LiquidFlow3D.Reset();
        SandboxHooks.GodMode = false;
        SandboxHooks.FlyMode = false;
        Main.gameMenu = false;
        Main.netMode = NetmodeID.SinglePlayer;
        Main.myPlayer = 0;
        Main.GameMode = GameModeID.Normal;
        Main.dayTime = true;
        Main.time = 18000;
        Main.worldSurface = 12;
        Main.rockLayer = 250;
        Main.rand = new Terraria.Utilities.UnifiedRandom(42);
        for (int i = 0; i < Main.item.Length; i++) Main.item[i] = new Item();
        for (int i = 0; i < Main.projectile.Length; i++) Main.projectile[i] = new Projectile { whoAmI = i };
        for (int i = 0; i < Main.npc.Length; i++) Main.npc[i] = new NPC { whoAmI = i };

        for (int x = 100; x <= 260; x++)
        {
            for (int y = FloorY - 45; y < FloorY; y++)
            {
                SyntheticWorld.Clear(x, y);
                Main.tile[x, y].LiquidAmount = 0;
            }
            SyntheticWorld.Set(x, FloorY, TileID.Stone);
            Main.tile[x, FloorY].LiquidAmount = 0;
        }
        World3D.Reset();
        Liquid3D.Reset();
        LiquidFlow3D.Reset();
        OpenCorridor();
    }

    private static void OpenCorridor()
    {
        // Keep 3D test corridor open air across z = HomeZ+1..HomeZ+40.
        var ox = new List<int>(); var oy = new List<int>(); var oz = new List<int>();
        for (int x = 130; x <= 200; x++)
            for (int y = FloorY - 40; y < FloorY; y++)
                for (int z = World3D.HomeZ + 1; z <= World3D.HomeZ + 40; z++)
                {
                    ox.Add(x); oy.Add(y); oz.Add(z);
                }
        World3D.ImportOverrides(ox.ToArray(), oy.ToArray(), oz.ToArray(), new ushort[ox.Count]);
    }

    private static Player MakePlayer(int tx = 160, float z = -1f)
    {
        if (z < 0f) z = Home;
        var p = new Player { whoAmI = 0, active = true };
        p.ConsumedLifeCrystals = 15;
        p.ConsumedLifeFruit = 20;
        p.statLife = p.statLifeMax = p.statLifeMax2 = 500;
        p.ConsumedManaCrystals = 9;
        p.statMana = p.statManaMax = p.statManaMax2 = 200;
        p.position = new Vector2(tx * 16f, FloorY * 16f - Player.defaultHeight);
        p.fallStart = p.fallStart2 = (int)(p.position.Y / 16f);
        Main.player[0] = p;
        Main.myPlayer = 0;
        TerrariumSystem.Player.SyncFromTerraria(p);
        TerrariumSystem.Player.Position = new Vector3(tx + 0.5f, -FloorY, z);
        TerrariumSystem.Player.ResetFallPeak();
        TerrariumSystem.Player.Velocity = Vector3.Zero;
        TerrariumSystem.Player.OnGround = true;
        TerrariumSystem.Player.Yaw = -MathF.PI * 0.5f;
        TerrariumSystem.Player.Pitch = 0f;
        TerrariumSystem.Player.FacingYaw = TerrariumSystem.Player.Yaw;
        return p;
    }

    private static void Tick3D(Player p, float moveX = 0f, float moveZ = 0f, bool jump = false, bool sprint = false, bool down = false, Vector3 dashWish = default)
    {
        Main.myPlayer = 0;
        p.Update(0);
        TerrariumSystem.Player.UpdateDiorama(1f / 60f, moveX, moveZ, jump, sprint, down, p, dashWish);
        Liquid3D.UpdatePlayerLiquid(1f / 60f, TerrariumSystem.Player, jump);
        TerrariumSystem.Player.SyncToTerraria(p);
        Liquid3D.UpdatePlayerBreath(p, TerrariumSystem.Player);
    }

    // Check 1: Lava, spikes, thorns, hot blocks, pressure plates, honey, shimmer and drowning
    // act strictly from the 3D cells the player body touches on every layer.
    public static void Hazards3DCheck()
    {
        int offLayer = World3D.HomeZ + 20;

        // 1. Spikes: HomeZ spikes must not hurt at OffZ; OffZ spikes must hurt at OffZ with i-frames.
        ResetArena();
        for (int x = 158; x <= 162; x++) SyntheticWorld.Set(x, FloorY, TileID.Spikes);
        World3D.Reset();
        OpenCorridor();
        for (int x = 158; x <= 162; x++)
        {
            World3D.MineBlock(x, FloorY, offLayer);
            Checks.Assert(World3D.PlaceBlock(x, FloorY, offLayer, TileID.Stone), "fixture: stone floor at OffZ");
        }
        Set3D(true);
        Player p = MakePlayer(160, OffZ);
        TerrariumSystem.Player.SyncToTerraria(p);
        for (int t = 0; t < 10; t++) Tick3D(p);
        Checks.Assert(p.statLife == 500, $"HomeZ spikes hurt player at OffZ: lost {500 - p.statLife} HP");

        ResetArena();
        Set3D(true);
        for (int x = 158; x <= 162; x++)
        {
            World3D.MineBlock(x, FloorY, offLayer);
            Checks.Assert(World3D.PlaceBlock(x, FloorY, offLayer, TileID.Spikes), "fixture: spikes at OffZ");
        }
        p = MakePlayer(160, OffZ);
        TerrariumSystem.Player.SyncToTerraria(p);
        for (int t = 0; t < 5; t++) Tick3D(p);
        int spikeDmg = 500 - p.statLife;
        Checks.Assert(spikeDmg > 0, $"OffZ spikes dealt 0 damage");
        Checks.Assert(p.hurtCooldowns[0] > 0, $"OffZ spikes did not apply vanilla tile hurt i-frames (cd={p.hurtCooldowns[0]})");

        // 2. Thorns: HomeZ thorns must not hurt at OffZ; OffZ thorns must hurt and break without breaking HomeZ.
        ResetArena();
        SyntheticWorld.Set(160, FloorY - 1, TileID.CorruptThorns);
        World3D.Reset();
        OpenCorridor();
        Set3D(true);
        p = MakePlayer(160, OffZ);
        TerrariumSystem.Player.SyncToTerraria(p);
        for (int t = 0; t < 5; t++) Tick3D(p);
        Checks.Assert(p.statLife == 500, $"HomeZ thorns hurt player at OffZ: lost {500 - p.statLife} HP");

        ResetArena();
        SyntheticWorld.Set(160, FloorY - 1, TileID.Torches); // distinct tile on HomeZ that must NOT be broken
        World3D.Reset();
        OpenCorridor();
        Checks.Assert(World3D.PlaceProp(160, FloorY - 1, offLayer, TileID.CorruptThorns), "fixture: thorns at OffZ");
        Set3D(true);
        p = MakePlayer(160, OffZ);
        TerrariumSystem.Player.SyncToTerraria(p);
        for (int t = 0; t < 5; t++) Tick3D(p);
        Checks.Assert(p.statLife < 500, "OffZ thorns dealt 0 damage");
        Checks.Assert(!World3D.TryGetOverride(160, FloorY - 1, offLayer, out _), "OffZ thorns were not destroyed on touch");
        Checks.Assert(Main.tile[160, FloorY - 1].HasTile && Main.tile[160, FloorY - 1].TileType == TileID.Torches,
            "Touching OffZ thorns destroyed HomeZ tile");

        // 3. Hot blocks (Hellstone): HomeZ hellstone doesn't burn at OffZ; OffZ hellstone burns without fireWalk, not with Obsidian Skull.
        ResetArena();
        for (int x = 158; x <= 162; x++) SyntheticWorld.Set(x, FloorY, TileID.Hellstone);
        World3D.Reset();
        OpenCorridor();
        for (int x = 158; x <= 162; x++)
        {
            World3D.MineBlock(x, FloorY, offLayer);
            Checks.Assert(World3D.PlaceBlock(x, FloorY, offLayer, TileID.Stone), "fixture: stone over hellstone");
        }
        Set3D(true);
        p = MakePlayer(160, OffZ);
        TerrariumSystem.Player.SyncToTerraria(p);
        for (int t = 0; t < 5; t++) Tick3D(p);
        Checks.Assert(!p.HasBuff(BuffID.Burning), "HomeZ Hellstone applied Burning at OffZ");

        ResetArena();
        for (int x = 158; x <= 162; x++)
        {
            World3D.MineBlock(x, FloorY, offLayer);
            Checks.Assert(World3D.PlaceBlock(x, FloorY, offLayer, TileID.Hellstone), "fixture: hellstone at OffZ");
        }
        Set3D(true);
        p = MakePlayer(160, OffZ);
        TerrariumSystem.Player.SyncToTerraria(p);
        for (int t = 0; t < 5; t++) Tick3D(p);
        Checks.Assert(p.HasBuff(BuffID.Burning), "OffZ Hellstone did not apply Burning");

        p = MakePlayer(160, OffZ);
        p.armor[3].SetDefaults(ItemID.ObsidianSkull);
        TerrariumSystem.Player.SyncToTerraria(p);
        for (int t = 0; t < 5; t++) Tick3D(p);
        Checks.Assert(!p.HasBuff(BuffID.Burning), "Obsidian Skull did not prevent OffZ Hellstone Burning");

        // 4. Pressure plates: HomeZ plate must not trigger from OffZ; HomeZ triggers at HomeZ; OffZ triggers at OffZ.
        ResetArena();
        SyntheticWorld.Set(162, FloorY - 1, TileID.PressurePlates, 0, 0);
        World3D.Reset();
        OpenCorridor();
        Set3D(true);
        p = MakePlayer(160, OffZ);
        TerrariumSystem.Player.SyncToTerraria(p);
        for (int t = 0; t < 25; t++) Tick3D(p, moveX: 1f);
        Checks.Assert(_switchesHit.Count == 0, $"HomeZ pressure plate fired from OffZ ({_switchesHit.Count} hits)");

        _switchesHit.Clear();
        p = MakePlayer(160, Home);
        TerrariumSystem.Player.SyncToTerraria(p);
        for (int t = 0; t < 25; t++) Tick3D(p, moveX: 1f);
        Checks.Assert(_switchesHit.Contains((162, FloorY - 1)), "HomeZ pressure plate did not fire at HomeZ");

        ResetArena();
        Checks.Assert(World3D.PlaceProp(162, FloorY - 1, offLayer, TileID.PressurePlates), "fixture: plate at OffZ");
        Set3D(true);
        p = MakePlayer(160, OffZ);
        TerrariumSystem.Player.SyncToTerraria(p);
        for (int t = 0; t < 25; t++) Tick3D(p, moveX: 1f);
        Checks.Assert(_switchesHit.Contains((162, FloorY - 1)), "OffZ pressure plate did not fire at OffZ");

        // 5. Lava: HomeZ lava must not burn dry OffZ; OffZ lava must burn, Obsidian Skin cancels.
        ResetArena();
        SyntheticWorld.Pool(158, FloorY - 3, 162, FloorY - 1, LiquidID.Lava);
        World3D.Reset(); Liquid3D.Reset(); OpenCorridor();
        Set3D(true);
        for (int y = FloorY - 3; y < FloorY; y++)
            LiquidFlow3D.SetCell(160, y, offLayer, (byte)LiquidID.Water, 0);
        p = MakePlayer(160, OffZ);
        TerrariumSystem.Player.SyncToTerraria(p);
        for (int t = 0; t < 15; t++) Tick3D(p);
        Checks.Assert(p.statLife == 500 && !p.lavaWet, $"HomeZ lava hurt dry OffZ: lost {500 - p.statLife} HP, lavaWet={p.lavaWet}");

        ResetArena();
        Set3D(true);
        for (int y = FloorY - 2; y < FloorY; y++)
            LiquidFlow3D.SetCell(160, y, offLayer, (byte)LiquidID.Lava, 255);
        p = MakePlayer(160, OffZ);
        TerrariumSystem.Player.SyncToTerraria(p);
        for (int t = 0; t < 10; t++) Tick3D(p);
        Checks.Assert(p.statLife < 500 && p.HasBuff(BuffID.OnFire) && p.lavaWet,
            $"OffZ lava failed: lost={500 - p.statLife}, onFire={p.HasBuff(BuffID.OnFire)}, lavaWet={p.lavaWet}");

        p = MakePlayer(160, OffZ);
        p.AddBuff(BuffID.ObsidianSkin, 600);
        TerrariumSystem.Player.SyncToTerraria(p);
        for (int t = 0; t < 10; t++) Tick3D(p);
        Checks.Assert(p.statLife == 500, $"Obsidian Skin did not protect from OffZ lava: lost {500 - p.statLife} HP");

        // 6. Honey: HomeZ honey must not grant Honey buff at dry OffZ; OffZ honey must grant it.
        ResetArena();
        SyntheticWorld.Pool(158, FloorY - 3, 162, FloorY - 1, LiquidID.Honey);
        World3D.Reset(); Liquid3D.Reset(); OpenCorridor();
        Set3D(true);
        for (int y = FloorY - 3; y < FloorY; y++)
            LiquidFlow3D.SetCell(160, y, offLayer, (byte)LiquidID.Water, 0);
        p = MakePlayer(160, OffZ);
        TerrariumSystem.Player.SyncToTerraria(p);
        for (int t = 0; t < 10; t++) Tick3D(p);
        Checks.Assert(!p.HasBuff(BuffID.Honey), "HomeZ honey granted Honey buff at dry OffZ");

        ResetArena();
        Set3D(true);
        for (int y = FloorY - 2; y < FloorY; y++)
            LiquidFlow3D.SetCell(160, y, offLayer, (byte)LiquidID.Honey, 255);
        p = MakePlayer(160, OffZ);
        TerrariumSystem.Player.SyncToTerraria(p);
        for (int t = 0; t < 10; t++) Tick3D(p);
        Checks.Assert(p.HasBuff(BuffID.Honey), "OffZ honey did not grant Honey buff");

        // 7. Shimmer (above Main.UnderworldLayer = maxTilesY - 200 = 100): HomeZ shimmer must not
        // shimmer dry OffZ; OffZ shimmer must apply Shimmer debuff and Chromatic Cloak cancels it.
        const int ShimFloor = 70;
        ResetArena();
        for (int x = 155; x <= 165; x++) SyntheticWorld.Set(x, ShimFloor, TileID.Stone);
        SyntheticWorld.Pool(158, ShimFloor - 4, 162, ShimFloor - 1, LiquidID.Shimmer);
        World3D.Reset(); Liquid3D.Reset();
        var sx = new List<int>(); var sy = new List<int>(); var sz = new List<int>();
        for (int x = 155; x <= 165; x++)
            for (int y = ShimFloor - 10; y < ShimFloor; y++)
                for (int z = World3D.HomeZ + 1; z <= World3D.HomeZ + 40; z++)
                { sx.Add(x); sy.Add(y); sz.Add(z); }
        World3D.ImportOverrides(sx.ToArray(), sy.ToArray(), sz.ToArray(), new ushort[sx.Count]);
        Set3D(true);
        for (int y = ShimFloor - 4; y < ShimFloor; y++)
            LiquidFlow3D.SetCell(160, y, offLayer, (byte)LiquidID.Water, 0);
        p = MakePlayer(160, OffZ);
        TerrariumSystem.Player.Position = new Vector3(160.5f, -ShimFloor, OffZ);
        TerrariumSystem.Player.SyncToTerraria(p);
        for (int t = 0; t < 10; t++) Tick3D(p);
        Checks.Assert(!p.HasBuff(BuffID.Shimmer), "HomeZ shimmer applied Shimmer at dry OffZ");

        ResetArena();
        for (int x = 155; x <= 165; x++) SyntheticWorld.Set(x, ShimFloor, TileID.Stone);
        World3D.Reset(); Liquid3D.Reset();
        World3D.ImportOverrides(sx.ToArray(), sy.ToArray(), sz.ToArray(), new ushort[sx.Count]);
        Set3D(true);
        for (int y = ShimFloor - 4; y < ShimFloor; y++)
            LiquidFlow3D.SetCell(160, y, offLayer, (byte)LiquidID.Shimmer, 255);
        p = MakePlayer(160, OffZ);
        TerrariumSystem.Player.Position = new Vector3(160.5f, -ShimFloor, OffZ);
        TerrariumSystem.Player.SyncToTerraria(p);
        for (int t = 0; t < 10; t++) Tick3D(p);
        Checks.Assert(p.HasBuff(BuffID.Shimmer), "OffZ shimmer did not apply Shimmer debuff");

        p = MakePlayer(160, OffZ);
        p.armor[3].SetDefaults(ItemID.ShimmerCloak);
        TerrariumSystem.Player.Position = new Vector3(160.5f, -ShimFloor, OffZ);
        TerrariumSystem.Player.SyncToTerraria(p);
        for (int t = 0; t < 10; t++) Tick3D(p);
        Checks.Assert(!p.HasBuff(BuffID.Shimmer), "Shimmer Cloak did not prevent OffZ Shimmer debuff");

        // 8. Drowning: OffZ submerged water drains breath AND deals drowning damage; Gills & Neptune's Shell prevent it.
        ResetArena();
        Set3D(true);
        for (int y = FloorY - 5; y < FloorY; y++)
            LiquidFlow3D.SetCell(160, y, offLayer, (byte)LiquidID.Water, 255);
        p = MakePlayer(160, OffZ);
        p.breath = 10;
        TerrariumSystem.Player.SyncToTerraria(p);
        for (int t = 0; t < 200; t++) Tick3D(p);
        Checks.Assert(p.breath == 0 && p.statLife < 500,
            $"OffZ water did not drown player: breath={p.breath}, hp={p.statLife}");

        p = MakePlayer(160, OffZ);
        p.armor[3].SetDefaults(ItemID.NeptunesShell);
        p.breath = 10;
        TerrariumSystem.Player.SyncToTerraria(p);
        for (int t = 0; t < 70; t++) Tick3D(p);
        Checks.Assert(p.merman && p.statLife == 500 && p.breath == p.breathMax,
            $"Neptune's Shell failed in OffZ water: merman={p.merman}, hp={p.statLife}, breath={p.breath}");

        // 9. A cobweb holds the player at its own depth only, then tears; placed on another layer it tears there
        // and leaves the map's tile behind it alone.
        float Crossed(float z, bool placed)
        {
            ResetArena();
            for (int y = FloorY - 3; y < FloorY; y++)
                SyntheticWorld.Set(162, y, placed ? TileID.WoodBlock : TileID.Cobweb);
            World3D.Reset();
            OpenCorridor();
            for (int y = FloorY - 3; placed && y < FloorY; y++)
                Checks.Assert(World3D.PlaceProp(162, y, offLayer, TileID.Cobweb), "fixture: web at OffZ");
            Set3D(true);
            p = MakePlayer(160, z);
            TerrariumSystem.Player.SyncToTerraria(p);
            for (int t = 0; t < 30; t++) Tick3D(p, moveX: 1f);
            return TerrariumSystem.Player.Position.X;
        }
        float open = Crossed(OffZ, placed: false), held = Crossed(OffZ, placed: true);
        Checks.Assert(open > 163f, $"a web on the map's layer held the player 20 layers away (x={open:F1})");
        Checks.Assert(held < 162.5f, $"a web did not hold the player (x={held:F1})");
        for (int t = 0; t < 400; t++) Tick3D(p, moveX: 1f);
        Checks.Assert(TerrariumSystem.Player.Position.X > 163f, $"the web never tore (x={TerrariumSystem.Player.Position.X:F1})");
        Checks.Assert(Main.tile[162, FloorY - 1].TileType == TileID.WoodBlock && Main.tile[162, FloorY - 1].HasTile, "tearing a web broke the map's tile behind it");
        ResetArena();
        for (int y = FloorY - 3; y < FloorY; y++)
            SyntheticWorld.Set(162, y, TileID.Cobweb);
        World3D.Reset();
        float hub = World3D.GetPropZ(162, FloorY - 1, TileID.Cobweb);
        OpenCorridor();
        Set3D(true);
        p = MakePlayer(160, hub);
        TerrariumSystem.Player.SyncToTerraria(p);
        for (int t = 0; t < 30; t++) Tick3D(p, moveX: 1f);
        Checks.Assert(TerrariumSystem.Player.Position.X < 162.5f, $"a web of the map did not hold the player at its depth (x={TerrariumSystem.Player.Position.X:F1})");

        // 10. The Digging Molecart still digs, though vanilla's own movement is off.
        int digs = 0;
        typeof(Mount3D).GetMethod("InstallHooks", Any).Invoke(null, null);
        using (new Hook(typeof(Terraria.GameContent.MinecartDiggerHelper).GetMethod("TryDigging", Any),
            new Action<Action<Terraria.GameContent.MinecartDiggerHelper, Player, Vector2, int, int>, Terraria.GameContent.MinecartDiggerHelper, Player, Vector2, int, int>(
                (_, _, _, _, _, _) => digs++)))
        {
            ResetArena();
            for (int x = 150; x <= 190; x++)
            {
                SyntheticWorld.Set(x, FloorY - 1, TileID.MinecartTrack);
                (Main.tile[x, FloorY - 1].TileFrameX, Main.tile[x, FloorY - 1].TileFrameY) = (1, -1);
            }
            World3D.Reset();
            Set3D(true);
            p = MakePlayer(160, Home);
            p.miscEquips[2].SetDefaults(ItemID.DiggingMoleMinecart);
            TerrariumSystem.Player.Position.Y = -(FloorY - 1) - 0.82f;
            Minecart3D.Update(1f / 60f, p, TerrariumSystem.Player, 0f, false, true);
            Checks.Assert(Minecart3D.IsRiding && p.mount.Type == MountID.DiggingMoleMinecart, "fixture: not in the Molecart");
            for (int t = 0; t < 10; t++)
            {
                Minecart3D.Update(1f / 60f, p, TerrariumSystem.Player, 0f, false, false, up: true);
                TerrariumSystem.Player.SyncToTerraria(p);
                p.Update(0);
            }
            Minecart3D.Reset();
        }
        Checks.Assert(digs > 0, "the Digging Molecart never dug");

        Set3D(false);
        Console.WriteLine("  spikes, thorns, hot blocks, pressure plates, lava, honey, shimmer, drowning: all 3D-exact");
    }

    // Check 2: Area buffs (campfire, heart lantern, star in a bottle, sunflower, bast statue,
    // banners, water candle) count when near in 3D (depth included) and not 40 layers away,
    // while biome detection keeps working as today.
    public static void AreaBuffs3DCheck()
    {
        int offLayer = World3D.HomeZ + 20;
        int zombieBanner = Item.NPCtoBanner(NPCID.Zombie);

        void Scan(Player player)
        {
            Main.SceneMetrics.ScanAndExportToMain(new SceneMetricsScanSettings
            {
                VisualScanArea = new Rectangle(120, FloorY - 40, 80, 60),
                BiomeScanCenterPositionInWorld = player.Center,
                ScanOreFinderData = false
            });
        }

        void PlaceItemOffZ(Player player, int itemId, int tx, int ty, int z)
        {
            var it = new Item();
            it.SetDefaults(itemId);
            it.stack = 5;
            Checks.Assert(Placing3D.Place(player, it, tx, ty, z), $"fixture: failed to place {itemId} at {tx},{ty},{z}");
        }

        // 1. Placed off-HomeZ (at HomeZ + 20): active nearby at OffZ, inactive 40 layers away at HomeZ - 20.
        ResetArena();
        Set3D(true);
        Player p = MakePlayer(160, OffZ);
        PlaceItemOffZ(p, ItemID.Campfire, 156, FloorY - 1, offLayer);
        PlaceItemOffZ(p, ItemID.HeartLantern, 158, FloorY - 3, offLayer);
        PlaceItemOffZ(p, ItemID.StarinaBottle, 160, FloorY - 3, offLayer);
        PlaceItemOffZ(p, ItemID.Sunflower, 162, FloorY - 1, offLayer);
        PlaceItemOffZ(p, ItemID.CatBast, 164, FloorY - 1, offLayer);
        PlaceItemOffZ(p, ItemID.ZombieBanner, 166, FloorY - 3, offLayer);
        PlaceItemOffZ(p, ItemID.WaterCandle, 168, FloorY - 1, offLayer);

        TerrariumSystem.Player.SyncToTerraria(p);
        Scan(p);
        Checks.Assert(Main.SceneMetrics.HasCampfire, "OffZ Campfire not detected");
        Checks.Assert(Main.SceneMetrics.HasHeartLantern, "OffZ Heart Lantern not detected");
        Checks.Assert(Main.SceneMetrics.HasStarInBottle, "OffZ Star in a Bottle not detected");
        Checks.Assert(Main.SceneMetrics.HasSunflower, "OffZ Sunflower not detected");
        Checks.Assert(Main.SceneMetrics.HasCatBast, "OffZ Bast Statue not detected");
        Checks.Assert(Main.SceneMetrics.hasBanner && Main.SceneMetrics.NPCBannerBuff[zombieBanner], "OffZ Zombie Banner not detected");
        Checks.Assert(Main.SceneMetrics.WaterCandleCount > 0, "OffZ Water Candle not detected");

        // Verify Player.Update applies the actual buffs from SceneMetrics.
        Tick3D(p);
        Checks.Assert(p.HasBuff(BuffID.Campfire) && p.HasBuff(BuffID.HeartLamp) && p.HasBuff(BuffID.StarInBottle)
            && p.HasBuff(BuffID.Sunflower) && p.HasBuff(BuffID.CatBast) && p.HasBuff(BuffID.MonsterBanner)
            && p.HasBuff(BuffID.WaterCandle),
            "OffZ SceneMetrics did not grant all vanilla area buffs to Player");

        // Move 40 layers away from OffZ (to HomeZ - 20): none of the OffZ area buffs should count.
        TerrariumSystem.Player.Position = new Vector3(160.5f, -FloorY, World3D.HomeZ - 20.5f);
        TerrariumSystem.Player.SyncToTerraria(p);
        Scan(p);
        Checks.Assert(!Main.SceneMetrics.HasCampfire && !Main.SceneMetrics.HasHeartLantern
            && !Main.SceneMetrics.HasStarInBottle && !Main.SceneMetrics.HasSunflower
            && !Main.SceneMetrics.HasCatBast && !Main.SceneMetrics.hasBanner
            && Main.SceneMetrics.WaterCandleCount == 0,
            "OffZ area buffs still active 40 layers away");

        // 2. Placed on HomeZ: active at HomeZ, NOT active 40 layers away at HomeZ + 40;
        //    meanwhile biome detection (Corruption) keeps working at HomeZ + 40.
        ResetArena();
        SyntheticWorld.Set(156, FloorY - 1, TileID.Campfire, 0, 0);
        SyntheticWorld.Set(158, FloorY - 3, TileID.HangingLanterns, 0, 9 * 36); // Heart Lantern (frameY 324)
        SyntheticWorld.Set(160, FloorY - 3, TileID.HangingLanterns, 0, 7 * 36); // Star in a Bottle (frameY 252)
        SyntheticWorld.Set(162, FloorY - 1, TileID.Sunflower, 0, 0);
        SyntheticWorld.Set(164, FloorY - 1, TileID.CatBast, 0, 0);
        SyntheticWorld.Set(166, FloorY - 3, TileID.Banners, (short)((zombieBanner + 21) * 18), 0);
        SyntheticWorld.Set(168, FloorY - 1, TileID.WaterCandle, 0, 0);
        // 350 Ebonstone tiles for Corruption biome check.
        SyntheticWorld.Fill(135, FloorY + 2, 184, FloorY + 8, TileID.Ebonstone);
        World3D.Reset();
        OpenCorridor();

        Set3D(true);
        p = MakePlayer(160, Home);
        TerrariumSystem.Player.SyncToTerraria(p);
        Scan(p);
        Checks.Assert(Main.SceneMetrics.HasCampfire && Main.SceneMetrics.HasHeartLantern
            && Main.SceneMetrics.HasStarInBottle && Main.SceneMetrics.HasSunflower
            && Main.SceneMetrics.HasCatBast && Main.SceneMetrics.hasBanner
            && Main.SceneMetrics.NPCBannerBuff[zombieBanner] && Main.SceneMetrics.WaterCandleCount > 0,
            "HomeZ area buffs not detected at HomeZ");
        Checks.Assert(Main.SceneMetrics.EnoughTilesForCorruption, "Corruption biome not detected at HomeZ");

        TerrariumSystem.Player.Position = new Vector3(160.5f, -FloorY, World3D.HomeZ + 40.5f);
        TerrariumSystem.Player.SyncToTerraria(p);
        Scan(p);
        Checks.Assert(!Main.SceneMetrics.HasCampfire && !Main.SceneMetrics.HasHeartLantern
            && !Main.SceneMetrics.HasStarInBottle && !Main.SceneMetrics.HasSunflower
            && !Main.SceneMetrics.HasCatBast && !Main.SceneMetrics.hasBanner
            && Main.SceneMetrics.WaterCandleCount == 0,
            "HomeZ area buffs leaked 40 layers away in depth");
        Checks.Assert(Main.SceneMetrics.EnoughTilesForCorruption, "Corruption biome broke off HomeZ");

        // 3. Off-layer lit/unlit toggle + save/load + mining reset + exact border agreement.
        ResetArena();
        Set3D(true);
        p = MakePlayer(160, OffZ);
        PlaceItemOffZ(p, ItemID.Campfire, 156, FloorY - 1, offLayer);
        PlaceItemOffZ(p, ItemID.WaterCandle, 164, FloorY - 1, offLayer);
        TerrariumSystem.Player.SyncToTerraria(p);
        Scan(p);
        Checks.Assert(Main.SceneMetrics.HasCampfire && Main.SceneMetrics.WaterCandleCount > 0,
            "fixture: off-layer campfire/candle should start lit");

        var toggleMethod = typeof(TerrariumSystem).GetMethod("TryInteractNearbyChestOrDoor", Any);
        var sys = new TerrariumSystem();
        bool RightClickOffHome(int tx, int ty, int z)
        {
            TerrariumSystem.Player.Position = new Vector3(tx + 0.5f, -FloorY, z - 2.5f);
            TerrariumSystem.Player.SyncToTerraria(p);
            Vector3 eye = TerrariumSystem.Player.Position + new Vector3(0f, Player3D.EyeHeight, 0f);
            Vector3 aim = new Vector3(tx + 0.5f, -(ty + 0.5f), z + 0.5f);
            return (bool)toggleMethod.Invoke(sys, new object[] { p, eye, Vector3.Normalize(aim - eye) });
        }

        // Toggle campfire & candle off via right-click (matches vanilla campfire right-click toggle).
        Checks.Assert(RightClickOffHome(156, FloorY - 1, offLayer),
            "right-click did not toggle off-layer campfire");
        Checks.Assert(RightClickOffHome(164, FloorY - 1, offLayer),
            "right-click did not toggle off-layer water candle");
        TerrariumSystem.Player.Position = new Vector3(160.5f, -FloorY, OffZ);
        TerrariumSystem.Player.SyncToTerraria(p);
        Scan(p);
        Checks.Assert(!Main.SceneMetrics.HasCampfire, "unlit off-layer campfire still granted buff");
        Checks.Assert(Main.SceneMetrics.WaterCandleCount == 0, "switched-off off-layer water candle still counted");

        // Save/load preserves unlit state across tModLoader's world load sequence
        // (ClearWorld -> OnWorldLoad -> LoadWorldData -> PostWorldLoad), and OnWorldLoad
        // itself must not wipe already-restored saved state.
        var hazSys = new Hazards3D();
        var tag = new Terraria.ModLoader.IO.TagCompound();
        hazSys.SaveWorldData(tag);
        hazSys.ClearWorld();
        hazSys.OnWorldLoad();
        hazSys.LoadWorldData(tag);
        hazSys.PostWorldLoad();
        Scan(p);
        Checks.Assert(!Main.SceneMetrics.HasCampfire && Main.SceneMetrics.WaterCandleCount == 0,
            "unlit off-layer campfire/candle lost state across ClearWorld -> OnWorldLoad -> LoadWorldData -> PostWorldLoad");
        hazSys.OnWorldLoad();
        Scan(p);
        Checks.Assert(!Main.SceneMetrics.HasCampfire && Main.SceneMetrics.WaterCandleCount == 0,
            "OnWorldLoad wiped saved unlit off-layer campfire/candle state");

        // Relight via right-click: buffs return.
        Checks.Assert(RightClickOffHome(156, FloorY - 1, offLayer),
            "right-click did not relight off-layer campfire");
        Checks.Assert(RightClickOffHome(164, FloorY - 1, offLayer),
            "right-click did not relight off-layer water candle");
        TerrariumSystem.Player.Position = new Vector3(160.5f, -FloorY, OffZ);
        TerrariumSystem.Player.SyncToTerraria(p);
        Scan(p);
        Checks.Assert(Main.SceneMetrics.HasCampfire && Main.SceneMetrics.WaterCandleCount > 0,
            "relighted off-layer campfire/candle did not restore buffs");

        // Toggle off, mine, replace: replacement starts lit.
        Checks.Assert(RightClickOffHome(156, FloorY - 1, offLayer), "could not extinguish before mining");
        Checks.Assert(World3D.MineOverrideProp(156, FloorY - 1, offLayer), "could not mine off-layer campfire");
        PlaceItemOffZ(p, ItemID.Campfire, 156, FloorY - 1, offLayer);
        TerrariumSystem.Player.Position = new Vector3(160.5f, -FloorY, OffZ);
        TerrariumSystem.Player.SyncToTerraria(p);
        Scan(p);
        Checks.Assert(Main.SceneMetrics.HasCampfire, "newly placed campfire inherited old unlit state");

        // Fireplace & Peace/Shadow candles off-layer toggle too.
        PlaceItemOffZ(p, ItemID.Fireplace, 152, FloorY - 1, offLayer);
        PlaceItemOffZ(p, ItemID.PeaceCandle, 168, FloorY - 1, offLayer);
        PlaceItemOffZ(p, ItemID.ShadowCandle, 172, FloorY - 1, offLayer);
        Checks.Assert(RightClickOffHome(156, FloorY - 1, offLayer), "could not turn off campfire");
        Checks.Assert(RightClickOffHome(152, FloorY - 1, offLayer), "could not turn off fireplace");
        Checks.Assert(RightClickOffHome(168, FloorY - 1, offLayer), "could not turn off peace candle");
        Checks.Assert(RightClickOffHome(172, FloorY - 1, offLayer), "could not turn off shadow candle");
        TerrariumSystem.Player.Position = new Vector3(160.5f, -FloorY, OffZ);
        TerrariumSystem.Player.SyncToTerraria(p);
        Scan(p);
        Checks.Assert(!Main.SceneMetrics.HasCampfire && Main.SceneMetrics.PeaceCandleCount == 0
            && Main.SceneMetrics.ShadowCandleCount == 0,
            "unlit off-layer fireplace/peace/shadow candle still granted buff");

        // Shown range (GetObjectBuffBounds) must equal counted range (IsInAreaBuffRange + SceneMetrics) at all 6 borders.
        ResetArena();
        Set3D(true);
        int bz = World3D.HomeZ - 4; // +/-28 stays inside [0, 96]
        int btx = 160, bty = FloorY - 1;
        float propZ = bz + 0.5f;
        p = MakePlayer(btx, propZ);
        Checks.Assert(World3D.PlaceProp(btx, bty, bz, TileID.Campfire), "fixture: border test campfire");
        var getBounds = typeof(Hazards3D).GetMethod("GetObjectBuffBounds", Any);
        var inRange = typeof(Hazards3D).GetMethod("IsInAreaBuffRange", Any);
        Checks.Assert(getBounds != null && inRange != null, "Hazards3D single-source range helpers missing");
        object[] bArgs = { btx, bty, propZ, Vector3.Zero, Vector3.Zero };
        getBounds.Invoke(null, bArgs);
        Vector3 bMin = (Vector3)bArgs[3], bMax = (Vector3)bArgs[4];
        Vector3 mid = (bMin + bMax) * 0.5f;
        const float eps = 0.1f;
        (string Face, Vector3 Inside, Vector3 Outside)[] faces =
        {
            ("-X", new(bMin.X + eps, mid.Y, mid.Z), new(bMin.X - eps, mid.Y, mid.Z)),
            ("+X", new(bMax.X - eps, mid.Y, mid.Z), new(bMax.X + eps, mid.Y, mid.Z)),
            ("-Y", new(mid.X, bMin.Y + eps, mid.Z), new(mid.X, bMin.Y - eps, mid.Z)),
            ("+Y", new(mid.X, bMax.Y - eps, mid.Z), new(mid.X, bMax.Y + eps, mid.Z)),
            ("-Z", new(mid.X, mid.Y, bMin.Z + eps), new(mid.X, mid.Y, bMin.Z - eps)),
            ("+Z", new(mid.X, mid.Y, bMax.Z - eps), new(mid.X, mid.Y, bMax.Z + eps)),
        };
        foreach (var (face, inside, outside) in faces)
        {
            bool helperIn = (bool)inRange.Invoke(null, new object[] { btx, bty, propZ, inside });
            bool helperOut = (bool)inRange.Invoke(null, new object[] { btx, bty, propZ, outside });
            Checks.Assert(helperIn && !helperOut, $"range helper mismatch on {face}: inside={helperIn}, outside={helperOut}");

            TerrariumSystem.Player.Position = inside;
            p.position = new Vector2(inside.X * 16f - p.width * 0.5f, -inside.Y * 16f - p.height * 0.5f);
            Scan(p);
            Checks.Assert(Main.SceneMetrics.HasCampfire, $"SceneMetrics missed campfire just inside {face} border ({inside})");

            TerrariumSystem.Player.Position = outside;
            p.position = new Vector2(outside.X * 16f - p.width * 0.5f, -outside.Y * 16f - p.height * 0.5f);
            Scan(p);
            Checks.Assert(!Main.SceneMetrics.HasCampfire, $"SceneMetrics counted campfire just outside {face} border ({outside})");
        }

        Set3D(false);
        Console.WriteLine("  campfire, heart lantern, star in bottle, sunflower, bast, banner, water candle + biomes + toggle/save/borders: all 3D-exact");
    }

    // Check 3: Water and honey stop fall damage; extraFall (Frog Leg, Amphibian Boots),
    // slowFall (Featherfall, Djinn's Curse), Umbrella/Tragic Umbrella, noFallDmg and
    // NegatesFallDamage blocks count with or without wings and boots.
    public static void Falls3DCheck()
    {
        int offLayer = World3D.HomeZ + 20;

        (int Dmg, float MaxFallSpeed) Drop(int height, Action<Player> setup = null, int liquid = -1, ushort floorTile = TileID.Stone)
        {
            ResetArena();
            if (floorTile != TileID.Stone)
            {
                for (int x = 158; x <= 162; x++)
                {
                    World3D.MineBlock(x, FloorY, offLayer);
                    World3D.PlaceBlock(x, FloorY, offLayer, floorTile);
                }
            }
            if (liquid >= 0)
            {
                for (int x = 158; x <= 162; x++)
                    for (int y = FloorY - 3; y < FloorY; y++)
                        LiquidFlow3D.SetCell(x, y, offLayer, (byte)liquid, 255);
            }
            Set3D(true);
            Player p = MakePlayer(160, OffZ);
            setup?.Invoke(p);
            // Settle gear/buffs once before dropping.
            TerrariumSystem.Player.Position = new Vector3(160.5f, -(FloorY - height), OffZ);
            TerrariumSystem.Player.ResetFallPeak();
            TerrariumSystem.Player.OnGround = false;
            TerrariumSystem.Player.Velocity = Vector3.Zero;
            TerrariumSystem.Player.SyncToTerraria(p);
            // Seed fall peak by running a tick in the air after resetting position.
            float maxFall = 0f;
            for (int t = 0; t < 300; t++)
            {
                Tick3D(p);
                maxFall = MathF.Max(maxFall, -TerrariumSystem.Player.Velocity.Y);
                if (TerrariumSystem.Player.OnGround && t > 10)
                    break;
            }
            return (500 - p.statLife, maxFall);
        }

        // Baseline: 40-block drop onto stone hurts.
        var baseline = Drop(40);
        Checks.Assert(baseline.Dmg > 100, $"Baseline 40-block fall dealt only {baseline.Dmg} dmg");

        // Water and Honey pools at OffZ stop fall damage.
        var intoWater = Drop(40, liquid: LiquidID.Water);
        Checks.Assert(intoWater.Dmg == 0, $"Falling into OffZ water dealt {intoWater.Dmg} fall damage");

        var intoHoney = Drop(40, liquid: LiquidID.Honey);
        Checks.Assert(intoHoney.Dmg == 0, $"Falling into OffZ honey dealt {intoHoney.Dmg} fall damage");

        // Frog Leg (+15 extraFall -> safe up to 40 blocks): 35-block drop = 0 dmg, 45-block drop < baseline.
        var frogSafe = Drop(35, p => p.armor[3].SetDefaults(ItemID.FrogLeg));
        Checks.Assert(frogSafe.Dmg == 0, $"Frog Leg took {frogSafe.Dmg} dmg on 35-block drop (safe up to 40)");

        // Amphibian Boots (+10 extraFall -> safe up to 35 blocks) WITH rocket/running boots branch!
        var amphibSafe = Drop(32, p => p.armor[3].SetDefaults(ItemID.AmphibianBoots));
        Checks.Assert(amphibSafe.Dmg == 0, $"Amphibian Boots took {amphibSafe.Dmg} dmg on 32-block drop (safe up to 35)");

        // Featherfall Potion WITHOUT wings/boots: slows fall (~12.5 t/s) and 0 dmg.
        var feather = Drop(40, p => p.AddBuff(BuffID.Featherfall, 3600));
        Checks.Assert(feather.Dmg == 0 && feather.MaxFallSpeed < 15f,
            $"Featherfall without gear failed: dmg={feather.Dmg}, maxFall={feather.MaxFallSpeed:F1} t/s");

        // Djinn's Curse (armor legs) WITHOUT wings/boots: slows fall and 0 dmg.
        var djinn = Drop(40, p => p.armor[2].SetDefaults(ItemID.DjinnsCurse));
        Checks.Assert(djinn.Dmg == 0 && djinn.MaxFallSpeed < 15f,
            $"Djinn's Curse without gear failed: dmg={djinn.Dmg}, maxFall={djinn.MaxFallSpeed:F1} t/s");

        // Umbrella WITHOUT wings/boots: clamps fall speed (~7.5 t/s) and 0 dmg.
        var umbrella = Drop(40, p => { p.inventory[0].SetDefaults(ItemID.Umbrella); p.selectedItem = 0; });
        Checks.Assert(umbrella.Dmg == 0 && umbrella.MaxFallSpeed < 10f,
            $"Umbrella without gear failed: dmg={umbrella.Dmg}, maxFall={umbrella.MaxFallSpeed:F1} t/s");

        // Umbrella WITH Terraspark Boots (gear branch): clamps fall speed (~7.5 t/s) and 0 dmg.
        var umbrellaBoots = Drop(40, p =>
        {
            p.armor[3].SetDefaults(ItemID.TerrasparkBoots);
            p.inventory[0].SetDefaults(ItemID.Umbrella);
            p.selectedItem = 0;
        });
        Checks.Assert(umbrellaBoots.Dmg == 0 && umbrellaBoots.MaxFallSpeed < 10f,
            $"Umbrella with boots failed: dmg={umbrellaBoots.Dmg}, maxFall={umbrellaBoots.MaxFallSpeed:F1} t/s");

        // Cloud / Pink Slime Block negates fall damage.
        var onCloud = Drop(40, floorTile: TileID.Cloud);
        Checks.Assert(onCloud.Dmg == 0, $"Cloud block dealt {onCloud.Dmg} fall damage");

        Set3D(false);
        Console.WriteLine($"  base={baseline.Dmg}, water={intoWater.Dmg}, honey={intoHoney.Dmg}, frog={frogSafe.Dmg}, feather={feather.MaxFallSpeed:F1}t/s, umbrella={umbrella.MaxFallSpeed:F1}t/s");
    }

    // Check 4: Without Flippers/Merman/Inner Tube, player cannot swim up freely in water;
    // with Flippers/Flipper Potion/Neptune's Shell, swimming up works; jumping out of a pool
    // at its edge without Flippers stays possible.
    public static void WaterSwim3DCheck()
    {
        int offLayer = World3D.HomeZ + 20;

        float SwimInDeepPool(Action<Player> setup, bool holdJump)
        {
            ResetArena();
            for (int x = 155; x <= 165; x++)
                for (int y = FloorY - 14; y < FloorY; y++)
                    LiquidFlow3D.SetCell(x, y, offLayer, (byte)LiquidID.Water, 255);
            Set3D(true);
            Player p = MakePlayer(160, OffZ);
            setup?.Invoke(p);
            float startY = -(FloorY - 4);
            TerrariumSystem.Player.Position = new Vector3(160.5f, startY, OffZ);
            TerrariumSystem.Player.OnGround = false;
            TerrariumSystem.Player.Velocity = Vector3.Zero;
            TerrariumSystem.Player.SyncToTerraria(p);
            for (int t = 0; t < 90; t++)
                Tick3D(p, jump: holdJump);
            return TerrariumSystem.Player.Position.Y - startY;
        }

        // 1. No Flippers: holding Space in deep water must NOT swim upward freely.
        float plainDelta = SwimInDeepPool(null, holdJump: true);
        Checks.Assert(plainDelta < 0f, $"Swam upward without Flippers: deltaY={plainDelta:F2}");

        // 2. Flippers, Flipper Potion, Neptune's Shell: holding Space swims upward freely.
        float flipperDelta = SwimInDeepPool(p => p.armor[3].SetDefaults(ItemID.Flipper), holdJump: true);
        Checks.Assert(flipperDelta > 3f, $"Flippers did not swim upward: deltaY={flipperDelta:F2}");

        float potionDelta = SwimInDeepPool(p => p.AddBuff(BuffID.Flipper, 3600), holdJump: true);
        Checks.Assert(potionDelta > 3f, $"Flipper Potion did not swim upward: deltaY={potionDelta:F2}");

        float mermanDelta = SwimInDeepPool(p => p.armor[3].SetDefaults(ItemID.NeptunesShell), holdJump: true);
        Checks.Assert(mermanDelta > 3f, $"Neptune's Shell did not swim upward: deltaY={mermanDelta:F2}");

        // 3. Inner Tube: floats upward without holding Space.
        float tubeDelta = SwimInDeepPool(p => p.armor[3].SetDefaults(ItemID.FloatingTube), holdJump: false);
        Checks.Assert(tubeDelta > 2f, $"Inner Tube did not float upward: deltaY={tubeDelta:F2}");

        // 4. Leaving a 3-tile-deep pool by jumping at its edge WITHOUT Flippers.
        ResetArena();
        for (int x = 155; x <= 165; x++)
            for (int y = FloorY - 3; y < FloorY; y++)
                LiquidFlow3D.SetCell(x, y, offLayer, (byte)LiquidID.Water, 255);
        for (int x = 166; x <= 185; x++)
            for (int y = FloorY - 3; y < FloorY; y++)
                Checks.Assert(World3D.PlaceBlock(x, y, offLayer, TileID.Stone), "fixture: bank block");
        Set3D(true);
        Player edgeP = MakePlayer(164, OffZ);
        TerrariumSystem.Player.Position = new Vector3(164.5f, -FloorY, OffZ);
        TerrariumSystem.Player.OnGround = true;
        TerrariumSystem.Player.SyncToTerraria(edgeP);
        for (int t = 0; t < 60; t++)
            Tick3D(edgeP, moveX: t < 35 ? 1f : 0f, jump: t < 25);
        float bankTop = -(FloorY - 3);
        Checks.Assert(TerrariumSystem.Player.Position.X > 166.2f && TerrariumSystem.Player.Position.Y >= bankTop - 0.05f && TerrariumSystem.Player.OnGround,
            $"Could not jump out of pool onto bank without Flippers: pos={TerrariumSystem.Player.Position}, bankTop={bankTop}");

        Set3D(false);
        Console.WriteLine($"  noFlipper={plainDelta:F1}, flipper={flipperDelta:F1}, potion={potionDelta:F1}, merman={mermanDelta:F1}, tube={tubeDelta:F1}, edgeExit={TerrariumSystem.Player.Position.X:F1}");
    }

    // Check 5: Enemy hits push the player in X and Z with vanilla knockback (cancelled by Cobalt Shield);
    // Frozen, Webbed, Stoned, Confused, Slow, Chilled, Cursed and Silenced restrict movement and attacks as in vanilla.
    public static void KnockbackDebuffs3DCheck()
    {
        // 1. 3D Knockback away from enemy in X and Z, and cancellation by Cobalt Shield.
        ResetArena();
        Set3D(true);
        Player p = MakePlayer(160, OffZ);
        NPC zombie = RangedChecks.Spawn(NPCID.Zombie, 158, OffZ - 2f); // enemy at (-2, -2) from player
        TerrariumSystem.Player.SyncToTerraria(p);
        Vector3 startPos = TerrariumSystem.Player.Position;
        p.Hurt(PlayerDeathReason.ByNPC(zombie.whoAmI), 20, 1);
        Vector3 kbVel = TerrariumSystem.Player.Velocity;
        Checks.Assert(kbVel.X > 5f && kbVel.Z > 5f && kbVel.Y > 8f,
            $"3D knockback did not push away in +X/+Z/+Y: vel={kbVel}");
        for (int t = 0; t < 12; t++) Tick3D(p);
        Vector3 disp = TerrariumSystem.Player.Position - startPos;
        Checks.Assert(disp.X > 1.0f && disp.Z > 1.0f,
            $"3D knockback did not carry player across X and Z: disp={disp}");

        // Cobalt Shield cancels knockback completely.
        ResetArena();
        Set3D(true);
        p = MakePlayer(160, OffZ);
        p.armor[3].SetDefaults(ItemID.CobaltShield);
        zombie = RangedChecks.Spawn(NPCID.Zombie, 158, OffZ - 2f);
        TerrariumSystem.Player.SyncToTerraria(p);
        Tick3D(p); // populate noKnockback from Cobalt Shield
        Vector3 shieldStart = TerrariumSystem.Player.Position;
        p.Hurt(PlayerDeathReason.ByNPC(zombie.whoAmI), 20, 1);
        Checks.Assert(TerrariumSystem.Player.Velocity.LengthSquared() < 0.01f,
            $"Cobalt Shield did not cancel knockback: vel={TerrariumSystem.Player.Velocity}");
        for (int t = 0; t < 5; t++) Tick3D(p);
        Checks.Assert(Vector3.Distance(TerrariumSystem.Player.Position, shieldStart) < 0.05f,
            $"Player moved despite Cobalt Shield knockback immunity");

        // 2. Frozen: blocks horizontal movement, jumping and dashing.
        ResetArena();
        Set3D(true);
        p = MakePlayer(160, OffZ);
        p.armor[3].SetDefaults(ItemID.EoCShield);
        p.AddBuff(BuffID.Frozen, 600);
        TerrariumSystem.Player.SyncToTerraria(p);
        Vector3 frzStart = TerrariumSystem.Player.Position;
        for (int t = 0; t < 20; t++) Tick3D(p, moveX: 1f, jump: true, dashWish: Vector3.UnitX);
        Checks.Assert(MathF.Abs(TerrariumSystem.Player.Position.X - frzStart.X) < 0.05f
            && MathF.Abs(TerrariumSystem.Player.Position.Y - frzStart.Y) < 0.05f,
            $"Frozen player moved/jumped: start={frzStart}, end={TerrariumSystem.Player.Position}");

        // 3. Webbed: stops mid-air falling and horizontal movement.
        ResetArena();
        Set3D(true);
        p = MakePlayer(160, OffZ);
        p.AddBuff(BuffID.Webbed, 600);
        TerrariumSystem.Player.Position = new Vector3(160.5f, -(FloorY - 10), OffZ);
        TerrariumSystem.Player.OnGround = false;
        TerrariumSystem.Player.SyncToTerraria(p);
        Vector3 webStart = TerrariumSystem.Player.Position;
        for (int t = 0; t < 20; t++) Tick3D(p, moveX: 1f, jump: true);
        Checks.Assert(Vector3.Distance(TerrariumSystem.Player.Position, webStart) < 0.1f,
            $"Webbed player moved/fell: start={webStart}, end={TerrariumSystem.Player.Position}");

        // 4. Stoned: blocks movement and deals heavy fall damage on a 5-block drop.
        ResetArena();
        Set3D(true);
        p = MakePlayer(160, OffZ);
        p.AddBuff(BuffID.Stoned, 600);
        p.stoned = p.lastStoned = true; // already petrified so only fall damage is measured
        TerrariumSystem.Player.Position = new Vector3(160.5f, -(FloorY - 6), OffZ);
        TerrariumSystem.Player.OnGround = false;
        TerrariumSystem.Player.ResetFallPeak();
        TerrariumSystem.Player.SyncToTerraria(p);
        float stX0 = TerrariumSystem.Player.Position.X;
        for (int t = 0; t < 60; t++) Tick3D(p, moveX: 1f);
        Checks.Assert(MathF.Abs(TerrariumSystem.Player.Position.X - stX0) < 0.05f,
            $"Stoned player walked horizontally");
        Checks.Assert(500 - p.statLife > 40, $"Stoned 6-block fall dealt only {500 - p.statLife} dmg");

        // 5. Confused: reverses horizontal movement (+X input moves -X).
        ResetArena();
        Set3D(true);
        p = MakePlayer(160, OffZ);
        p.AddBuff(BuffID.Confused, 600);
        TerrariumSystem.Player.SyncToTerraria(p);
        float cfX0 = TerrariumSystem.Player.Position.X;
        for (int t = 0; t < 20; t++) Tick3D(p, moveX: 1f);
        Checks.Assert(TerrariumSystem.Player.Position.X < cfX0 - 1f,
            $"Confused did not reverse movement: x {cfX0:F2} -> {TerrariumSystem.Player.Position.X:F2}");

        // 6. Slow: halves walk speed even without boots.
        ResetArena();
        Set3D(true);
        p = MakePlayer(160, OffZ);
        TerrariumSystem.Player.SyncToTerraria(p);
        Tick3D(p, moveX: 1f);
        float normalVx = TerrariumSystem.Player.Velocity.X;
        p.AddBuff(BuffID.Slow, 600);
        Tick3D(p, moveX: 1f);
        float slowVx = TerrariumSystem.Player.Velocity.X;
        Checks.Assert(slowVx > 0.5f && slowVx <= normalVx * 0.55f,
            $"Slow did not halve walk speed: normal={normalVx:F2}, slow={slowVx:F2}");

        // 7. Cursed & Silenced: Cursed blocks sword and spell; Silenced blocks mana spell but allows sword.
        ResetArena();
        Set3D(true);
        p = MakePlayer(160, OffZ);
        var sword = new Item(); sword.SetDefaults(ItemID.IronBroadsword);
        var wand = new Item(); wand.SetDefaults(ItemID.WandofSparking);
        p.AddBuff(BuffID.Cursed, 600);
        Tick3D(p);
        Vector3 eye = TerrariumSystem.Player.Position + Vector3.Up * Player3D.EyeHeight;
        p.inventory[0] = sword; p.selectedItem = 0;
        Checks.Assert(!Melee3D.TryAttack(p, TerrariumSystem.Player, eye, Vector3.UnitX, out _), "Cursed allowed sword swing");
        p.inventory[0] = wand;
        Checks.Assert(!WeaponShots.Use(p, TerrariumSystem.Player, eye, Vector3.UnitX), "Cursed allowed magic cast");

        p.ClearBuff(BuffID.Cursed);
        p.AddBuff(BuffID.Silenced, 600);
        Tick3D(p);
        p.inventory[0] = wand;
        Checks.Assert(!WeaponShots.Use(p, TerrariumSystem.Player, eye, Vector3.UnitX), "Silenced allowed magic cast");
        p.inventory[0] = sword;
        Checks.Assert(Melee3D.TryAttack(p, TerrariumSystem.Player, eye, Vector3.UnitX, out _), "Silenced wrongly blocked melee sword");

        Set3D(false);
        Console.WriteLine($"  kb=({kbVel.X:F1},{kbVel.Y:F1},{kbVel.Z:F1}), slow={slowVx:F1}/{normalVx:F1}, frozen/webbed/stoned/confused/cursed/silenced: all vanilla");
    }

    // Check 6: SyncToTerraria gives vanilla the real 3D speed so Shroomite stealth, Shiny Stone,
    // life regen and mana regen distinguish sprinting (X or Z) from standing still, without
    // vanilla moving the player a second time, wrong animation, bogus fall damage or 2D run dust.
    public static void VelocitySync3DCheck()
    {
        // 1. Shroomite stealth charges when standing still, breaks when sprinting in X or Z.
        ResetArena();
        Set3D(true);
        Player p = MakePlayer(150, OffZ);
        p.armor[0].SetDefaults(ItemID.ShroomiteMask);
        p.armor[1].SetDefaults(ItemID.ShroomiteBreastplate);
        p.armor[2].SetDefaults(ItemID.ShroomiteLeggings);
        TerrariumSystem.Player.SyncToTerraria(p);
        for (int t = 0; t < 50; t++) Tick3D(p);
        float stillStealth = p.stealth;
        Checks.Assert(stillStealth < 0.45f, $"Shroomite stealth did not charge while standing still: stealth={stillStealth:F2}");

        for (int t = 0; t < 35; t++) Tick3D(p, moveX: 1f, sprint: true);
        float sprintXStealth = p.stealth;
        Checks.Assert(sprintXStealth >= 0.95f, $"Shroomite stealth stayed active while sprinting along X: stealth={sprintXStealth:F2}");

        // Recharge stealth while still, then sprint along Z only.
        for (int t = 0; t < 60; t++) Tick3D(p);
        Checks.Assert(p.stealth < 0.45f, $"Shroomite stealth did not recharge while still: stealth={p.stealth:F2}");
        for (int t = 0; t < 35; t++) Tick3D(p, moveZ: 1f, sprint: true);
        float sprintZStealth = p.stealth;
        Checks.Assert(sprintZStealth >= 0.95f, $"Shroomite stealth stayed active while sprinting along Z: stealth={sprintZStealth:F2}");

        // 2. Shiny Stone & life regen: standing still heals much faster than sprinting.
        int MeasureLifeHeal(bool moving)
        {
            ResetArena();
            Set3D(true);
            Player lp = MakePlayer(140, OffZ);
            lp.armor[3].SetDefaults(ItemID.ShinyStone);
            lp.statLife = 250;
            lp.lifeRegenTime = 1800;
            TerrariumSystem.Player.SyncToTerraria(lp);
            for (int t = 0; t < 240; t++)
                Tick3D(lp, moveX: moving ? 1f : 0f, sprint: moving);
            return lp.statLife - 250;
        }
        int sprintHeal = MeasureLifeHeal(moving: true);
        int standHeal = MeasureLifeHeal(moving: false);
        Checks.Assert(standHeal >= sprintHeal * 2 + 10,
            $"Shiny Stone / standing regen did not distinguish sprinting from still: sprintHeal={sprintHeal}, standHeal={standHeal}");

        // 3. Mana regen: standing still regenerates faster than sprinting.
        int MeasureManaGain(bool moving)
        {
            ResetArena();
            Set3D(true);
            Player mp = MakePlayer(140, OffZ);
            mp.statMana = 0;
            mp.manaRegenDelay = 0;
            TerrariumSystem.Player.SyncToTerraria(mp);
            for (int t = 0; t < 120; t++)
                Tick3D(mp, moveX: moving ? 1f : 0f, sprint: moving);
            return mp.statMana;
        }
        int sprintMana = MeasureManaGain(moving: true);
        int standMana = MeasureManaGain(moving: false);
        Checks.Assert(standMana >= (int)(sprintMana * 1.5f) + 5,
            $"Mana regen did not distinguish sprinting from still: sprintMana={sprintMana}, standMana={standMana}");

        // 4. No double-movement, no bogus 2D dust, valid legFrame, no bogus vanilla fall damage.
        ResetArena();
        Set3D(true);
        p = MakePlayer(140, OffZ);
        p.armor[3].SetDefaults(ItemID.HermesBoots);
        TerrariumSystem.Player.SyncToTerraria(p);
        for (int t = 0; t < 20; t++) Tick3D(p, moveX: 1f, sprint: true);
        // Clear dust and check one vanilla Player.Update(0) step directly.
        for (int i = 0; i < Main.dust.Length; i++)
            if (Main.dust[i] != null) Main.dust[i].active = false;
        Vector2 posBefore = p.position;
        p.Update(0);
        float vanillaDrift = Vector2.Distance(posBefore, p.position);
        Checks.Assert(vanillaDrift < 0.001f, $"Vanilla Player.Update moved player a second time: drift={vanillaDrift:F3} px");
        int dustSpawned = 0;
        for (int i = 0; i < Main.dust.Length; i++)
            if (Main.dust[i] != null && Main.dust[i].active) dustSpawned++;
        Checks.Assert(dustSpawned == 0, $"Vanilla Player.Update spawned {dustSpawned} bogus 2D run dust while sprinting");
        Checks.Assert(p.legFrame.Y > 0, $"PlayerFrame did not animate walking legs while sprinting: legFrame.Y={p.legFrame.Y}");

        // Standing still on ground must use standing legFrame (0).
        for (int t = 0; t < 30; t++) Tick3D(p);
        Checks.Assert(p.legFrame.Y == 0, $"PlayerFrame stayed non-standing while idle: legFrame.Y={p.legFrame.Y}");

        // Airborne drop must not trigger vanilla fall damage mid-air or on landing outside Player3D.
        p.armor[3].TurnToAir();
        p.statLife = 500;
        TerrariumSystem.Player.Position = new Vector3(150.5f, -(FloorY - 35), OffZ);
        TerrariumSystem.Player.ResetFallPeak();
        TerrariumSystem.Player.OnGround = false;
        TerrariumSystem.Player.SyncToTerraria(p);
        for (int t = 0; t < 30; t++) Tick3D(p);
        Checks.Assert(p.statLife == 500, $"Vanilla dealt bogus mid-air fall damage: lost {500 - p.statLife} HP");

        Set3D(false);
        Console.WriteLine($"  stealth(still={stillStealth:F2}, X={sprintXStealth:F2}, Z={sprintZStealth:F2}), heal(sprint={sprintHeal}, still={standHeal}), mana(sprint={sprintMana}, still={standMana}), drift={vanillaDrift:F4}");
    }

    // Check 7: Shield of Cthulhu bash and Solar Flare dash follow vanilla:
    // full melee damage modifiers, melee crits, 4-tick collision i-frames, Solar shield
    // consumption, 3D explosion AoE without leaking across depth, and Solar plough-through.
    public static void Dash3DCheck()
    {
        // 1. Shield of Cthulhu: multiplicative damage + crit + 4-tick i-frames + bounce.
        ResetArena();
        Set3D(true);
        Player p = MakePlayer(155, OffZ);
        p.armor[3].SetDefaults(ItemID.EoCShield);
        NPC target = RangedChecks.Spawn(NPCID.Zombie, 157, OffZ);
        target.life = target.lifeMax = 2000;
        target.defense = 0;
        TerrariumSystem.Player.SyncToTerraria(p);
        Tick3D(p); // populate dashType = 2
        int eocImmune = 0;
        float eocBounceVx = 0f;
        for (int t = 0; t < 10 && target.life == 2000; t++)
        {
            p.GetDamage(Terraria.ModLoader.DamageClass.Melee) *= 2f;
            p.GetCritChance(Terraria.ModLoader.DamageClass.Melee) += 100f;
            TerrariumSystem.Player.UpdateDiorama(1f / 60f, 0f, 0f, false, false, false, p, t == 0 ? Vector3.UnitX : default);
            if (target.life < 2000)
            {
                eocImmune = p.immuneTime;
                eocBounceVx = TerrariumSystem.Player.Velocity.X;
            }
        }
        int eocDmg = 2000 - target.life;
        Checks.Assert(eocDmg >= 90, $"Shield of Cthulhu missed multiplicative damage or crit: dmg={eocDmg} (expected ~120)");
        Checks.Assert(eocImmune == 4, $"Shield of Cthulhu gave {eocImmune} i-frame ticks (vanilla is 4)");
        Checks.Assert(eocBounceVx < -1f, $"Shield of Cthulhu did not bounce backward: vx={eocBounceVx:F1}");

        // 2. Solar Flare dash: consumes 1 shield, 4-tick i-frames, crit, 3D AoE, ploughs through.
        ResetArena();
        Set3D(true);
        p = MakePlayer(155, OffZ);
        p.armor[0].SetDefaults(ItemID.SolarFlareHelmet);
        p.armor[1].SetDefaults(ItemID.SolarFlareBreastplate);
        p.armor[2].SetDefaults(ItemID.SolarFlareLeggings);
        TerrariumSystem.Player.SyncToTerraria(p);
        Tick3D(p); // establish setSolar = true before granting shield buff
        p.AddBuff(BuffID.SolarShield3, 3600);
        Tick3D(p);
        Checks.Assert(p.solarShields == 3 && p.dashType == 3,
            $"fixture: Solar armor did not grant 3 shields and dashType 3 (shields={p.solarShields}, dash={p.dashType})");

        NPC primary = RangedChecks.Spawn(NPCID.Zombie, 157, OffZ);
        primary.life = primary.lifeMax = 2000; primary.defense = 0;
        NPC splash = RangedChecks.Spawn(NPCID.Zombie, 159, OffZ + 2f); // within 3D explosion radius
        splash.life = splash.lifeMax = 2000; splash.defense = 0;
        NPC farLayer = RangedChecks.Spawn(NPCID.Zombie, 157, Home); // 20 layers away, must not be hit
        farLayer.life = farLayer.lifeMax = 2000; farLayer.defense = 0;

        int solarImmune = 0;
        float solarVxAfterHit = 0f;
        bool hitPrimary = false;
        for (int t = 0; t < 10 && !hitPrimary; t++)
        {
            p.GetCritChance(Terraria.ModLoader.DamageClass.Melee) += 100f;
            TerrariumSystem.Player.UpdateDiorama(1f / 60f, 0f, 0f, false, false, false, p, t == 0 ? Vector3.UnitX : default);
            if (primary.life < 2000)
            {
                hitPrimary = true;
                solarImmune = p.immuneTime;
                solarVxAfterHit = TerrariumSystem.Player.Velocity.X;
            }
        }
        int solarDmg = 2000 - primary.life;
        int splashDmg = 2000 - splash.life;
        int farDmg = 2000 - farLayer.life;
        Checks.Assert(hitPrimary, "Solar Flare dash did not hit primary enemy");
        Checks.Assert(p.solarShields == 2, $"Solar Flare dash did not consume a shield: solarShields={p.solarShields}");
        Checks.Assert(solarImmune == 4, $"Solar Flare dash gave {solarImmune} i-frame ticks (vanilla is 4)");
        Checks.Assert(solarDmg >= 250, $"Solar Flare dash did not crit: primary dmg={solarDmg}");
        Checks.Assert(splashDmg > 0, $"Solar Flare explosion did not hit nearby 3D enemy: splashDmg={splashDmg}");
        Checks.Assert(farDmg == 0, $"Solar Flare explosion leaked across 20 depth layers: farDmg={farDmg}");
        Checks.Assert(solarVxAfterHit > 5f, $"Solar Flare dash bounced instead of ploughing through: vx={solarVxAfterHit:F1}");

        Set3D(false);
        Console.WriteLine($"  eoc(dmg={eocDmg}, iframes={eocImmune}), solar(dmg={solarDmg}, splash={splashDmg}, far={farDmg}, shields={p.solarShields}, iframes={solarImmune})");
    }

    // Check 8: Wall-climbing gear (Climbing Claws slow slide + fall reset, Tiger/Master Ninja Gear
    // full cling + wall-jump on X and Z walls off HomeZ) and Gravitation Potion / Gravity Globe
    // guard (never leaves vanilla flipped to gravDir=-1 while 3D stays upright, keeping water-walking intact).
    public static void WallClimbGravity3DCheck()
    {
        int offLayer = World3D.HomeZ + 20;

        void BuildWallX(int wallX)
        {
            for (int y = FloorY - 35; y < FloorY; y++)
                Checks.Assert(World3D.PlaceBlock(wallX, y, offLayer, TileID.Stone), "fixture: X wall");
        }

        void BuildWallZ(int wallZ)
        {
            for (int y = FloorY - 35; y < FloorY; y++)
                for (int x = 158; x <= 162; x++)
                    Checks.Assert(World3D.PlaceBlock(x, y, wallZ, TileID.Stone), "fixture: Z wall");
        }

        // 1. Climbing Claws (spikedBoots == 1): slow slide (~1.875 t/s) on an X wall off HomeZ, 0 fall damage.
        ResetArena();
        BuildWallX(161);
        Set3D(true);
        Player p = MakePlayer(160, OffZ);
        p.armor[3].SetDefaults(ItemID.ClimbingClaws);
        TerrariumSystem.Player.Position = new Vector3(160.62f, -(FloorY - 32), OffZ);
        TerrariumSystem.Player.ResetFallPeak();
        TerrariumSystem.Player.OnGround = false;
        TerrariumSystem.Player.SyncToTerraria(p);
        float maxSlideSpeed = 0f;
        for (int t = 0; t < 180; t++)
        {
            Tick3D(p, moveX: 1f);
            if (t >= 10 && !TerrariumSystem.Player.OnGround)
                maxSlideSpeed = MathF.Max(maxSlideSpeed, -TerrariumSystem.Player.Velocity.Y);
        }
        Checks.Assert(maxSlideSpeed > 0.5f && maxSlideSpeed < 3.0f,
            $"Climbing Claws did not slow-slide on X wall: maxSlideSpeed={maxSlideSpeed:F2} t/s (expected ~1.88)");
        // Let player reach the floor while sliding and confirm 0 fall damage from 32-block drop.
        for (int t = 0; t < 1200 && !TerrariumSystem.Player.OnGround; t++)
            Tick3D(p, moveX: 1f);
        Checks.Assert(TerrariumSystem.Player.OnGround && p.statLife == 500,
            $"Climbing Claws wall slide took fall damage or did not land: hp={p.statLife}, onGround={TerrariumSystem.Player.OnGround}");

        // 2. Master Ninja Gear (spikedBoots >= 2): full cling (no fall) on a Z wall off HomeZ + wall-jump!
        ResetArena();
        BuildWallZ(offLayer + 1);
        Set3D(true);
        p = MakePlayer(160, OffZ);
        p.armor[3].SetDefaults(ItemID.MasterNinjaGear);
        TerrariumSystem.Player.Position = new Vector3(160.5f, -(FloorY - 15), offLayer + 1f - Player3D.HalfWidth - 0.02f);
        TerrariumSystem.Player.ResetFallPeak();
        TerrariumSystem.Player.OnGround = false;
        TerrariumSystem.Player.SyncToTerraria(p);
        Tick3D(p, moveZ: 1f); // settle gear and engage cling
        float clingY0 = TerrariumSystem.Player.Position.Y;
        for (int t = 0; t < 40; t++)
            Tick3D(p, moveZ: 1f);
        float clingDrop = clingY0 - TerrariumSystem.Player.Position.Y;
        Checks.Assert(clingDrop < 0.25f && p.sliding,
            $"Master Ninja Gear did not cling to Z wall: drop={clingDrop:F2}, sliding={p.sliding}");

        // Wall-jump off Z wall rises significantly.
        float jumpY0 = TerrariumSystem.Player.Position.Y;
        Tick3D(p, moveZ: 1f, jump: true);
        for (int t = 0; t < 15; t++)
            Tick3D(p, moveZ: 0f, jump: true);
        float wallJumpRise = TerrariumSystem.Player.Position.Y - jumpY0;
        Checks.Assert(wallJumpRise > 2.5f,
            $"Wall-jump off Z wall did not rise: rise={wallJumpRise:F2}");

        // 3. Gravitation Potion & Gravity Globe: pressing controlUp (W) in 3D never flips gravDir=-1,
        // and Water Walking Boots continue to stand on off-HomeZ water.
        ResetArena();
        for (int x = 158; x <= 162; x++)
            for (int y = FloorY - 4; y < FloorY; y++)
                LiquidFlow3D.SetCell(x, y, offLayer, (byte)LiquidID.Water, 255);
        Set3D(true);
        p = MakePlayer(160, OffZ);
        p.armor[3].SetDefaults(ItemID.WaterWalkingBoots);
        p.armor[4].SetDefaults(ItemID.GravityGlobe);
        p.AddBuff(BuffID.Gravitation, 3600);
        TerrariumSystem.Player.Position = new Vector3(160.5f, -(FloorY - 4) + 0.05f, OffZ);
        TerrariumSystem.Player.ResetFallPeak();
        TerrariumSystem.Player.OnGround = false;
        TerrariumSystem.Player.SyncToTerraria(p);
        for (int t = 0; t < 30; t++)
        {
            p.controlUp = true;
            p.releaseUp = true;
            Tick3D(p);
            Checks.Assert(p.gravDir == 1f, $"Gravity Potion/Globe flipped vanilla gravDir to {p.gravDir} in 3D");
        }
        float waterSurface = -(FloorY - 4);
        Checks.Assert(TerrariumSystem.Player.Position.Y >= waterSurface - 0.15f && TerrariumSystem.Player.OnGround,
            $"Water Walking Boots broke under Gravity Potion/Globe: y={TerrariumSystem.Player.Position.Y:F2}, surface={waterSurface:F2}");

        Set3D(false);
        Console.WriteLine($"  clawsSlide={maxSlideSpeed:F2}t/s, mngClingDrop={clingDrop:F2}, wallJump={wallJumpRise:F1}, gravDir={p.gravDir}");
    }
}
