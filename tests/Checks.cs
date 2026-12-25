using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace Terrarium3D.Tests;

public static class Checks
{
    // Name -> check. A check throws to fail. Add new ones here.
    public static readonly (string Name, Action Run)[] All =
    {
        ("match", Match),
        ("prop-spread", PropAndTerrainChecks.PropSpread),
        ("prop-multi", PropAndTerrainChecks.PropMulti),
        ("prop-models", PropModelsChecks.Run),
        ("stalagmite", PropAndTerrainChecks.Stalagmite),
        ("jungle-water", PropAndTerrainChecks.JungleWater),
        ("living-buried", PropAndTerrainChecks.LivingBuried),
        ("living-cost", PropAndTerrainChecks.LivingCost),
        ("living-edits", PropAndTerrainChecks.LivingEdits),
        ("living-pass", PropAndTerrainChecks.LivingPass),
        ("living-tree", PropAndTerrainChecks.LivingTree),
        ("beehive", BeehiveChecks.Run),
        ("match-config", MatchConfig),
        ("match-edits", MatchEdits),
        ("edit-log", EditLog),
        ("packaging", Packaging),
        ("bench-fill", BenchFill),
        ("bench-crater", BenchCrater),
        ("mesh-faces", RendererChecks.MeshFaces),
        ("ramps-soft", () => RampChecks.Drawn(GroundShape.Soft)),
        ("ridge-edge", RampChecks.BeyondTheGlass),
        ("ramps-full", () => RampChecks.Drawn(GroundShape.Ramps)),
        ("ramps-walk", RampChecks.Walk),
        ("ramps-mob", RampChecks.Mob),
        ("ramps-items", RampChecks.Items),
        ("mesh-torches", RendererChecks.MeshTorches),
        ("mining-swell", RendererChecks.MiningSwell),
        ("mesh-backdrop", RendererChecks.MeshBackdrop),
        ("biome-bg", RendererChecks.BiomeBackground),
        ("biome-bg-fixed", RendererChecks.BiomeBackgroundFixed),
        ("biome-bg-ocean", RendererChecks.BiomeBackgroundOcean),
        ("mesh-bomb", RendererChecks.MeshBomb),
        ("sand-blast", RendererChecks.SandBlast),
        ("mesh-stations", RendererChecks.MeshStations),
        ("mesh-palms", RendererChecks.MeshPalms),
        ("hell-rooms", RendererChecks.HellRooms),
        ("tree-depth", RendererChecks.TreeDepth),
        ("grass-tops", GrassTopChecks.Colours),
        ("grass-joins", GrassTopChecks.Joins),
        ("daylight-props", DaylightChecks.Props),
        ("daylight-water", DaylightChecks.Water),
        ("star-light", DaylightChecks.StarLight),
        ("cave-lighting", DaylightChecks.CaveLighting),
        ("horizon-grass", GrassTopChecks.Distance),
        ("mesh-trees", RendererChecks.MeshTrees),
        ("horizon-bounds", HorizonChecks.Bounds),
        ("horizon-seam", HorizonChecks.Seam),
        ("horizon-ocean", HorizonChecks.Ocean),
        ("horizon-island", HorizonChecks.Island),
        ("horizon-lake", HorizonChecks.Lake),
        ("horizon-overlap", HorizonChecks.Overlap),
        ("horizon-dungeon", HorizonChecks.Dungeon),
        ("horizon-cache", HorizonChecks.Cache),
        ("bench-horizon", HorizonChecks.Bench),
        ("bench-walk", RendererChecks.BenchWalk),
        ("bench-torch", RendererChecks.BenchTorch),
        ("liquid", LiquidChecks.Incremental),
        ("bench-liquid", LiquidChecks.Bench),
        ("liquid-range", LiquidChecks.Range),
        ("waterfall", WaterfallChecks.Waterfalls),
        ("rain-curtain", WaterfallChecks.RainCurtain),
        ("bench-waterfall", WaterfallChecks.Bench),
        ("breath-3d", LiquidChecks.Breath3D),
        ("liquid-flow", LiquidChecks.Flow),
        ("liquid-flood", LiquidChecks.Flood),
        ("craft-stations", CraftingChecks.Stations),
        ("craft-legacy", CraftingChecks.LegacyProps),
        ("craft-mining", CraftingChecks.Mining),
        ("place-consumes", CraftingChecks.PlacingConsumes),
        ("craft-hidden-player", CraftingChecks.HiddenPlayerStaysPut),
        ("chest-3d", Chest3DChecks.Run),
        ("interact-3d", Interact3DChecks.Run),
        ("npc-interact-3d", NpcInteract3DChecks.Run),
        ("flight-vanilla", MovementChecks.FlightMatchesVanilla),
        ("boots-vanilla", MovementChecks.BootsMatchVanilla),
        ("fast-collision", MovementChecks.FastMovementCollides),
        ("frame-rate", MovementChecks.FrameRateIndependent),
        ("teleports", MovementChecks.TeleportsCarryTheBody),
        ("rod-teleport", RodTeleportChecks.Run),
        ("right-click-3d", RightClick3DChecks.Run),
        ("cart-ramps", MovementChecks.CartRampsJoin),
        ("water-walking", MovementChecks.WaterWalking),
        ("avatar-facing", PlayerBillboardChecks.Direction),
        ("avatar-plane", PlayerBillboardChecks.Plane),
        ("avatar-walk", PlayerBillboardChecks.Walk),
        ("avatar-wings", PlayerBillboardChecks.Wings),
        ("avatar-items", PlayerBillboardChecks.Items),
        ("avatar-restore", PlayerBillboardChecks.Restore),
        ("avatar-anchor", PlayerBillboardChecks.Placement),
        ("mount-vanilla", MountChecks.MatchesVanilla),
        ("mount-drill", MountChecks.Drill),
        ("mount-aim", MountChecks.Aim),
        ("mount-lifecycle", MountChecks.Lifecycle),
        ("mount-by-track", MountChecks.ByTrack),
        ("minecart-vanilla", MountChecks.MinecartVanilla),
        ("old-man", TownChecks.OldMan),
        ("town-defense", TownChecks.Defense),
        ("king-slime", KingSlimeChecks.Run),
        ("skeletron", SkeletronChecks.Run),
        ("eater-of-worlds", EaterOfWorldsChecks.Run),
        ("queen-bee", QueenBeeChecks.Run),
        ("brain-of-cthulhu", BrainChecks.Run),
        ("deerclops", DeerclopsChecks.Run),
        ("mech-bosses", MechChecks.Run),
        ("destroyer", DestroyerChecks.Run),
        ("wall-of-flesh", WallOfFleshChecks.Run),
        ("duke-fishron", LateBossChecks.Fishron),
        ("queen-slime", LateBossChecks.QueenSlime),
        ("lunatic-cultist", LateBossChecks.Cultist),
        ("plantera", LateBossChecks.Plantera),
        ("golem", LateBossChecks.Golem),
        ("empress", LateBossChecks.Empress),
        ("vanilla-draw-capture", AttackVisualChecks.ZenithAndBetsyCapture),
        ("taken-over-vanilla-path", AttackVisualChecks.TakenOverWeaponsUseVanillaPath),
        ("dust-depth", AttackVisualChecks.DustUsesSpawnerDepth),
        ("slash-plane", AttackVisualChecks.SlashLiesAlongAim),
        ("vanilla-draw-restore", AttackVisualChecks.StateRestoredOnThrow),
        ("bench-attack-vfx", AttackVisualChecks.BenchAttackVfx),
        ("moon-lord", LateBossChecks.MoonLord),
        ("boss-bodies", SolidChecks.Bodies),
        ("boss-blocks", VoxelChecks.Run),
        ("boss-switch", SolidChecks.Switch),
        ("open-door", OpenDoor),
        ("depth-rules", DepthChecks.Rules),
        ("depth-edits", DepthChecks.Edits),
        ("cabin-walls", DepthChecks.CabinWalls),
        ("high-hill", DepthChecks.HighHill),
        ("cloud-walls", RendererChecks.CloudWalls),
        ("surface-ore", DepthChecks.SurfaceOre),
        ("depth-chests", DepthChecks.Chests),
        ("depth-wide", DepthWideChecks.Run),
        ("depth-spread", DepthSpreadChecks.Run),
        ("mod-windows", WindowChecks.CheatSheet),
        ("projectile-depth", ProjectileChecks.Run),
        ("weapon-inventory", WeaponChecks.Inventory),
        ("rocket-launcher", WeaponChecks.RocketLauncher),
        ("weapon-no-waste", WeaponChecks.NoWasteAndHoming),
        ("weapon-classes", WeaponChecks.WeaponClasses),
        ("breakables", WeaponChecks.Breakables),
        ("yoyo-reach", WeaponChecks.YoyoReach),
        ("shot-ai-strike", WeaponChecks.StrikeFromAI),
        ("audit-group2", WeaponChecks.AuditGroup2),
        ("audit-group9", WeaponChecks.AuditGroup9),
        ("audit-group8", WeaponChecks.AuditGroup8),
        ("ranged-mobs", RangedChecks.Run),
        ("special-npcs", RangedChecks.SpecialNpcs),
        ("worms-3d", RangedChecks.Worms3D),
        ("fish-3d", RangedChecks.Fish3D),
        ("shot-homing", RangedChecks.ShotHoming),
        ("shot-following", RangedChecks.ShotFollowing),
        ("summons", SummonChecks.Run),
        ("stardust-dragon", SummonChecks.Dragon),
        ("walker-doors", DoorChecks.Steered),
        ("ranged-doors", DoorChecks.Ranged),
        ("door-3d", Door3DChecks.Run),
        ("anchored-attacks", RangedChecks.Anchored),
        ("hell", Hell),
        ("dungeon-entrance", DungeonEntranceChecks.Run),
        ("sky-islands", SkyIslandChecks.Run),
        ("ocean", OceanChecks.Run),
        ("floating-hud", FloatingHudChecks.Run),
        ("first-person", FirstPersonChecks.Run),
        ("grapple", GrappleChecks.Run),
        ("grapple-aim", GrappleChecks.AimCheck),
        ("tool-pickaxe", ToolChecks.Pickaxe),
        ("tool-every-object", ToolChecks.EveryObject),
        ("tool-axe-hammer", ToolChecks.AxeAndHammer),
        ("tool-actuated", ToolChecks.ActuatedBlocks),
        ("tool-falling-blocks", ToolChecks.FallingBlocks),
        ("tool-seeds-extractinator", ToolChecks.SeedsRegrowthExtractinator),
        ("smart-tools", ToolChecks.SmartTools),
        ("building-speed", ToolChecks.BuildingSpeed),
        ("platform-laying", ToolChecks.PlatformLaying),
        ("platform-clearing", ToolChecks.PlatformClearing),
        ("cave-height", CaveHeightChecks.Run),
        ("two-worlds", WorldSwitchChecks.CreatedInARow),
        ("round-land", ReliefChecks.Run),
        ("crimson-veins", CrimsonVeinsChecks.Run),
        ("hazards-3d", PlayerMechanicsChecks.Hazards3DCheck),
        ("area-buffs-3d", PlayerMechanicsChecks.AreaBuffs3DCheck),
        ("falls-3d", PlayerMechanicsChecks.Falls3DCheck),
        ("water-swim-3d", PlayerMechanicsChecks.WaterSwim3DCheck),
        ("knockback-debuffs-3d", PlayerMechanicsChecks.KnockbackDebuffs3DCheck),
        ("velocity-sync-3d", PlayerMechanicsChecks.VelocitySync3DCheck),
        ("dash-3d", PlayerMechanicsChecks.Dash3DCheck),
        ("wallclimb-gravity-3d", PlayerMechanicsChecks.WallClimbGravity3DCheck),
    };

    // Opening a door must only clear the doorway: the walls beside it in depth
    // stay as they were, for a leaf swinging either way.
    private static void OpenDoor()
    {
        Fresh();
        const int door = 220, top = 162;
        for (int row = 0; row < 3; row++)
            SyntheticWorld.Clear(door - 1, top + row);
        var closed = Doorway();
        foreach (int dir in new[] { 1, -1 })
        {
            Fresh();
            for (int row = 0; row < 3; row++)
                SyntheticWorld.Clear(door - 1, top + row);
            for (int row = 0; row < 3; row++)
            {
                SyntheticWorld.Set(door, top + row, TileID.OpenDoor, dir == 1 ? 0 : 54, row * 18);
                SyntheticWorld.Set(door + dir, top + row, TileID.OpenDoor, dir == 1 ? 18 : 36, row * 18);
            }
            var open = Doorway();
            foreach (var (cell, solid) in closed)
            {
                bool doorway = cell.X == door && Math.Abs(cell.Z - World3D.HomeZ) <= 1;
                Assert(open[cell] == (doorway ? 0 : solid), $"leaf {dir}: {cell} was {solid}, is {open[cell]} with the door open");
            }
        }

        static Dictionary<(int X, int Y, int Z), ushort> Doorway()
        {
            var cells = new Dictionary<(int X, int Y, int Z), ushort>();
            for (int x = door - 1; x <= door + 1; x++)
                for (int y = top; y < top + 3; y++)
                    for (int z = 0; z < World3D.Depth; z++)
                        cells[(x, y, z)] = World3D.TryGetTileType(x, y, z, out ushort type) ? type : (ushort)0;
            return cells;
        }
    }

    // Hell (Underworld) at y >= 240 in the synthetic world: a vast volcanic
    // cavern sealed only at the z edges, with a standalone ruined tower
    // (interior ±10, shell ±11) and a lava lake open across the depth.
    private static void Hell()
    {
        Fresh();
        World3D.UnderworldLayerOverride = 240;
        RefWorld3D.UnderworldLayerOverride = 240;
        try
        {
            int home = World3D.HomeZ, depth = World3D.Depth;
            Assert(home == 48 && depth == 96, $"Hell fixture assumes Depth 96 / HomeZ 48, got {depth}/{home}");
            Assert(World3D.UnderworldY == 240 && World3D.HellZMin == 4 && World3D.HellZMax == 92
                && World3D.HellRoomZMin == 38 && World3D.HellRoomZMax == 58 && World3D.HellShellHalf == 11,
                "Hell bounds wrong");

            // Open cavern: Ash ceiling/floor, air x=56..64, y=241..244.
            SyntheticWorld.Fill(55, 240, 65, 240, TileID.Ash);
            SyntheticWorld.Fill(55, 245, 65, 245, TileID.Ash);
            for (int x = 55; x <= 65; x++)
                for (int y = 241; y <= 244; y++)
                {
                    SyntheticWorld.Clear(x, y);
                    SyntheticWorld.Wall(x, y, (ushort)0);
                }
            // Underground control: air at y=200, Stone ceiling/floor.
            SyntheticWorld.Fill(55, 199, 65, 199, TileID.Stone);
            SyntheticWorld.Fill(55, 201, 65, 201, TileID.Stone);
            for (int x = 55; x <= 65; x++)
            {
                SyntheticWorld.Clear(x, 200);
                SyntheticWorld.Wall(x, 200, (ushort)0);
            }

            // Ruined tower: ObsidianBrick shell, ObsidianBrickUnsafe interior.
            SyntheticWorld.Room(100, 250, 110, 260, TileID.ObsidianBrick, WallID.ObsidianBrickUnsafe);
            for (int row = 0; row < 3; row++)
                SyntheticWorld.Set(100, 257 + row, TileID.ClosedDoor, 0, row * 18);
            for (int x = 102; x <= 108; x++)
                SyntheticWorld.Set(x, 254, TileID.Platforms);

            // Lava lake: Ash ceiling, Obsidian floor, lava y=268..269.
            SyntheticWorld.Fill(140, 267, 150, 267, TileID.Ash);
            SyntheticWorld.Pool(140, 268, 150, 269, LiquidID.Lava);
            SyntheticWorld.Fill(140, 270, 150, 270, TileID.Obsidian);

            bool Open(int x, int y, int z)
                => !World3D.TryGetTileType(x, y, z, out _) && !World3D.TryGetPlatformType(x, y, z, out _);
            bool Solid(int x, int y, int z, out ushort type) => World3D.TryGetTileType(x, y, z, out type);

            // 1. Open cavern air.
            Assert(Open(60, 242, home - 40) && Open(60, 242, home + 40),
                "cavern air must be open at HomeZ ± 40");
            int openLayers = 0;
            for (int z = 0; z < depth; z++)
                if (Open(60, 242, z)) openLayers++;
            Assert(openLayers >= 81, $"cavern air open at only {openLayers} layers");
            Assert(Solid(60, 242, 0, out ushort seal0) && seal0 == TileID.Ash,
                $"cavern seal at z=0 must be Ash, got {(Solid(60, 242, 0, out ushort t0) ? t0 : 0)}");
            Assert(Solid(60, 242, depth - 1, out ushort seal1) && seal1 == TileID.Ash,
                $"cavern seal at z=Depth-1 must be Ash, got {(Solid(60, 242, depth - 1, out ushort t1) ? t1 : 0)}");
            foreach (int dz in new[] { -35, -20, 20, 35 })
                Assert(Solid(60, 200, home + dz, out _), $"underground control at ty=200 must be sealed at HomeZ {dz:+0;-0;+0}");

            // 2. Ruined tower.
            foreach (int dz in new[] { -10, 10 })
                Assert(Open(105, 252, home + dz), $"tower interior air must be open at HomeZ {dz:+0;-0;+0}");
            foreach (int dz in new[] { -11, 11 })
                Assert(Solid(105, 252, home + dz, out _), $"tower shell must be solid at HomeZ {dz:+0;-0;+0}");
            foreach (int dz in new[] { -35, -16, 16, 35 })
                Assert(Open(105, 252, home + dz), $"cavern air beyond tower shell must be open at HomeZ {dz:+0;-0;+0}");
            foreach (var (x, y) in new[] { (100, 255), (105, 250), (105, 260) })
            {
                foreach (int dz in new[] { -11, -10, 10, 11 })
                    Assert(Solid(x, y, home + dz, out ushort brick) && brick == TileID.ObsidianBrick,
                        $"ObsidianBrick at {x},{y} must be solid inside shell at HomeZ {dz:+0;-0;+0}");
                foreach (int dz in new[] { -16, 16 })
                    Assert(Open(x, y, home + dz), $"ObsidianBrick at {x},{y} must be open at HomeZ {dz:+0;-0;+0}");
            }
            foreach (int dz in new[] { -10, 10 })
                Assert(World3D.TryGetPlatformType(105, 254, home + dz, out ushort plat) && plat == TileID.Platforms,
                    $"tower platform must be present at HomeZ {dz:+0;-0;+0}");
            foreach (int dz in new[] { -16, -11, 11, 16 })
                Assert(!World3D.TryGetPlatformType(105, 254, home + dz, out _),
                    $"tower platform must be absent at HomeZ {dz:+0;-0;+0}");
            foreach (int dz in new[] { -1, 1 })
                Assert(Solid(100, 258, home + dz, out ushort door) && door == TileID.ClosedDoor,
                    $"ClosedDoor must be solid at HomeZ {dz:+0;-0;+0}");
            foreach (int dz in new[] { -11, -2, 2, 11 })
                Assert(Solid(100, 258, home + dz, out _), $"door jamb must be solid at HomeZ {dz:+0;-0;+0}");
            foreach (int dz in new[] { -35, -16, 16, 35 })
                Assert(Open(100, 258, home + dz), $"door must be open air at HomeZ {dz:+0;-0;+0}");

            // 3. Lava lake.
            for (int z = 1; z <= depth - 2; z++)
                Assert(Open(145, 268, z), $"lava must be open at z={z}");
            Assert(Solid(145, 268, 0, out _) && Solid(145, 268, depth - 1, out _),
                "lava must be sealed at z=0 and z=Depth-1");
            for (int z = 0; z < depth; z++)
                Assert(Solid(145, 270, z, out ushort floor) && floor == TileID.Obsidian,
                    $"Obsidian lava floor must be solid at z={z}");

            // 4. HomeZ fidelity in the Hell region.
            for (int x = 0; x < SyntheticWorld.Width; x++)
                for (int y = 240; y < SyntheticWorld.Height; y++)
                {
                    Tile t = Main.tile[x, y];
                    if (!t.HasTile || t.TileType >= Main.tileSolid.Length || t.TileType >= Main.tileSolidTop.Length
                        || !Main.tileSolid[t.TileType] || Main.tileSolidTop[t.TileType])
                        continue;
                    Assert(World3D.TryGetTileType(x, y, home, out ushort got) && got == t.TileType,
                        $"HomeZ fidelity at {x},{y}: expected {t.TileType}, got {(World3D.TryGetTileType(x, y, home, out ushort g) ? g : 0)}");
                }

            // 5. FillVoxels matches the reference across the Hell fixture.
            var regions = new List<(int, int)> { (55, 236), (95, 236), (135, 236) };
            Same(Capture(RefWorld3D.FillVoxels, regions), Capture(World3D.FillVoxels, regions), regions,
                "Hell FillVoxels");
        }
        finally
        {
            World3D.UnderworldLayerOverride = null;
            RefWorld3D.UnderworldLayerOverride = null;
        }
    }

    private const int ChunkW = 18, ChunkH = 34;

    public static void Assert(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private static void Fresh()
    {
        SyntheticWorld.Build();
        RefWorld3D.Reset();
        World3D.Reset();
    }

    // The whole world (plus an out-of-world margin) as overlapping render regions.
    private static List<(int Tx, int Ty)> Chunks()
    {
        var list = new List<(int, int)>();
        for (int ty = -1; ty < SyntheticWorld.Height; ty += 32)
            for (int tx = -1; tx < SyntheticWorld.Width; tx += 16)
                list.Add((tx, ty));
        return list;
    }

    private static List<ushort[]> Capture(FillFn fill, List<(int Tx, int Ty)> regions)
    {
        var result = new List<ushort[]>();
        foreach (var (tx, ty) in regions)
        {
            var cells = new ushort[ChunkW * ChunkH * World3D.Depth];
            Array.Fill(cells, ushort.MaxValue); // unwritten cells must be noticed
            fill(tx, ty, ChunkW, ChunkH, cells);
            result.Add(cells);
        }
        return result;
    }

    private static void Same(List<ushort[]> expected, List<ushort[]> actual,
        List<(int Tx, int Ty)> regions, string what)
    {
        int depth = World3D.Depth, bad = 0;
        string first = null;
        for (int r = 0; r < regions.Count; r++)
            for (int i = 0; i < expected[r].Length; i++)
                if (expected[r][i] != actual[r][i])
                {
                    bad++;
                    first ??= $"tx={regions[r].Tx + i / depth % ChunkW} ty={regions[r].Ty + i / depth / ChunkW} "
                        + $"z={i % depth}: expected {expected[r][i]}, got {actual[r][i]} (type+1, 0=empty)";
                }
        Assert(bad == 0, $"{what}: {bad} voxels differ, first at {first}");
    }

    private static void SamePoint(int tx, int ty, int z)
    {
        bool a = RefWorld3D.TryGetTileType(tx, ty, z, out ushort at);
        bool b = World3D.TryGetTileType(tx, ty, z, out ushort bt);
        if (a != b || at != bt)
            throw new Exception($"TryGetTileType({tx},{ty},{z}): expected {a}/{at}, got {b}/{bt}");
        a = RefWorld3D.TryGetPlatformType(tx, ty, z, out at);
        b = World3D.TryGetPlatformType(tx, ty, z, out bt);
        if (a != b || at != bt)
            throw new Exception($"TryGetPlatformType({tx},{ty},{z}): expected {a}/{at}, got {b}/{bt}");
        a = RefWorld3D.IsSolid(tx, ty, z);
        b = World3D.IsSolid(tx, ty, z);
        if (a != b)
            throw new Exception($"IsSolid({tx},{ty},{z}): expected {a}, got {b}");
    }

    private static void ComparePoints(int count)
    {
        var rng = new Random(7);
        for (int i = 0; i < count; i++)
            SamePoint(rng.Next(-2, SyntheticWorld.Width + 2), rng.Next(-2, SyntheticWorld.Height + 2),
                rng.Next(-2, World3D.Depth + 2));
    }

    private static void Match()
    {
        Fresh();
        var regions = Chunks();
        Same(Capture(RefWorld3D.FillVoxels, regions), Capture(World3D.FillVoxels, regions), regions,
            "FillVoxels");
        // Point queries over every voxel, in a different order from FillVoxels.
        for (int tx = -1; tx <= SyntheticWorld.Width; tx++)
            for (int z = -1; z <= World3D.Depth; z++)
                for (int ty = -1; ty <= SyntheticWorld.Height; ty++)
                    SamePoint(tx, ty, z);
        ComparePoints(200_000);
        for (int tx = 0; tx < SyntheticWorld.Width; tx++)
            for (int ty = 0; ty < SyntheticWorld.Height; ty++)
            {
                Tile t = Main.tile[tx, ty];
                if (!t.HasTile || Main.tileSolid[t.TileType]) continue;
                float a = RefWorld3D.GetPropZ(tx, ty, t.TileType), b = World3D.GetPropZ(tx, ty, t.TileType);
                Assert(a == b, $"GetPropZ({tx},{ty}): expected {a}, got {b}");
            }
    }

    // Other depths (both sides of the Depth > 40 and >= 60 rules) and organic relief off.
    private static void MatchConfig()
    {
        Fresh();
        var config = new TerrariumConfig();
        ContentInstance.Register(config);
        try
        {
            var regions = SyntheticWorld.Areas.Select(a => (a.Tx, a.Ty)).ToList();
            foreach (var (depth, room, organic) in new[]
                { (18, 7, true), (40, 9, true), (48, 15, true), (120, 11, true), (96, 9, false) })
            {
                config.Depth = depth;
                config.StructureRoomDepth = room;
                config.OrganicDepth = organic;
                Assert(World3D.Depth == depth, "config instance not picked up");
                RefWorld3D.Reset();
                World3D.Reset();
                Same(Capture(RefWorld3D.FillVoxels, regions), Capture(World3D.FillVoxels, regions), regions,
                    $"depth={depth} room={room} organic={organic}");
                ComparePoints(20_000);
            }
        }
        finally
        {
            // Back to the defaults for later checks.
            var d = new TerrariumConfig();
            config.Depth = d.Depth;
            config.StructureRoomDepth = d.StructureRoomDepth;
            config.OrganicDepth = d.OrganicDepth;
            RefWorld3D.Reset();
            World3D.Reset();
        }
    }

    // Runs every kind of edit; returns what each call answered.
    private static List<string> EditScript(VoxelApi w)
    {
        var log = new List<string>();
        int home = World3D.HomeZ;
        void Log(string what, object result) => log.Add($"{what}={result}");
        // Read between edits so stale caches in an implementation show up.
        void Touch(int tx, int ty)
        {
            var cells = new ushort[ChunkW * ChunkH * World3D.Depth];
            w.Fill(tx - 9, ty - 17, ChunkW, ChunkH, cells);
            Log($"cells@{tx},{ty}", cells.Aggregate(17L, (h, c) => h * 31 + c));
        }

        foreach (var (x, y) in new[] { (30, SyntheticWorld.GroundY(30) + 2), (141, 118), (100, 222),
            (199, 108), (235, 165), (279, 114), (320, 100), (362, 50), (415, 36) })
        {
            Touch(x, y);
            foreach (int z in new[] { home, home - 1, home + 9, 3, World3D.Depth - 2 })
                Log($"mine {x},{y},{z}", w.MineBlock(x, y, z));
            Log($"place {x},{y}", w.PlaceBlock(x, y, home + 9, TileID.WoodBlock));
            Log($"place-home {x},{y}", w.PlaceBlock(x, y, home, TileID.Stone));
            Log($"place-air {x},{y - 30}", w.PlaceBlock(x, y - 30, home, TileID.Stone));
            Log($"place-plat {x},{y - 28}", w.PlaceBlock(x, y - 28, home + 3, TileID.Platforms));
            Touch(x, y);
        }
        foreach (var (x, y) in new[] { (48, 94), (100, 215), (198, 101), (230, 156) })
            foreach (int z in new[] { home, home + 5, home - 7 })
            {
                Log($"mine-plat {x},{y},{z}", w.MinePlatform(x, y, z));
                Touch(x, y);
            }
        foreach (var (x, y, type) in new[] { (199, 104, TileID.Torches), (75, 112, TileID.Torches),
            (102, 214, TileID.Campfire), (233, 160, TileID.Torches), (30, 70, TileID.Torches) })
            foreach (int z in new[] { home, home + 6 })
            {
                Log($"prop {x},{y},{z}", w.PlaceProp(x, y, z, type));
                Touch(x, y);
            }
        var lights = new List<Vector3>();
        w.Lights(150, 130, 400, lights);
        Log("lights", string.Join(";", lights.Select(l => l.ToString()).OrderBy(s => s, StringComparer.Ordinal)));
        Log("unprop", w.MineProp(199, 104, home));
        Log("unprop-outer", w.MineProp(102, 214, home + 6));

        foreach (var (x, y, z, r) in new[] {
            (100, 240, home, 5.6f), (141, 130, home, 3.4f), (204, 107, home, 3.8f), // cabin chest
            (279, 112, home, 3.4f), (280, 254, home + 2, 5.6f), (362, 48, home, 5.6f),
            (30, SyntheticWorld.GroundY(30), home, 3.4f), (60, SyntheticWorld.GroundY(60), 3, 5.6f),
            (320, 108, home - 4, 3.4f), (235, 165, home, 5.6f), (2, 250, 1, 5.6f), (101, 241, home + 3, 3.4f) })
        {
            Touch(x, y);
            Log($"crater {x},{y},{z},{r}", w.Crater(x, y, z, r));
            Touch(x, y);
        }

        // Edits made by the game itself, then the save/load round trip.
        SyntheticWorld.Set(60, 90, TileID.Stone);
        w.Notify(60, 90);
        Touch(60, 90);
        SyntheticWorld.Fill(150, 180, 160, 184, TileID.Dirt);
        for (int x = 80; x < 90; x++) SyntheticWorld.Clear(x, SyntheticWorld.GroundY(x));
        w.NotifyRect(80, 100, 160, 184);
        Touch(155, 182);
        Touch(85, 108);
        w.SaveLoad();
        Touch(100, 240);
        return log;
    }

    private static long TileHash()
    {
        long h = 17;
        for (int x = 0; x < SyntheticWorld.Width; x++)
            for (int y = 0; y < SyntheticWorld.Height; y++)
            {
                Tile t = Main.tile[x, y];
                h = h * 31 + (t.HasTile ? t.TileType + 1 : 0);
                h = h * 31 + t.LiquidAmount * 1000 + t.WallType;
            }
        return h;
    }

    private static void MatchEdits()
    {
        var regions = Chunks();
        Fresh();
        var expectedLog = EditScript(VoxelApi.Reference);
        long expectedTiles = TileHash();
        var expected = Capture(RefWorld3D.FillVoxels, regions);

        Fresh();
        var actualLog = EditScript(VoxelApi.Current);
        for (int i = 0; i < expectedLog.Count; i++)
            Assert(expectedLog[i] == actualLog[i], $"edit step {i}: expected {expectedLog[i]}, got {actualLog[i]}");
        Assert(expectedTiles == TileHash(), "Main.tile differs after the edit script");
        Same(expected, Capture(World3D.FillVoxels, regions), regions, "after edits");
        ConsistentPoints(expected, regions, 200_000);
        // Guard against a script that silently does nothing.
        int applied = expectedLog.Count(s => s.EndsWith("=True"));
        Assert(applied > 50, $"edit script barely edited anything ({applied})");
    }

    // Point queries must agree with the expected cells (the reference's overrides
    // belong to the earlier run, so it cannot be queried live here).
    private static void ConsistentPoints(List<ushort[]> expected, List<(int Tx, int Ty)> regions, int count)
    {
        var rng = new Random(7);
        for (int n = 0; n < count; n++)
        {
            int r = rng.Next(regions.Count), x = rng.Next(ChunkW), y = rng.Next(ChunkH), z = rng.Next(World3D.Depth);
            int tx = regions[r].Tx + x, ty = regions[r].Ty + y;
            if (!World3D.InBounds(tx, ty, z)) continue;
            int cell = expected[r][(y * ChunkW + x) * World3D.Depth + z];
            bool tile = World3D.TryGetTileType(tx, ty, z, out ushort type);
            bool any = tile || World3D.TryGetPlatformType(tx, ty, z, out type);
            int got = any ? type + 1 : 0;
            Assert(got == cell, $"after edits, point ({tx},{ty},{z}): expected {cell}, got {got} (type+1)");
            bool solid = cell != 0 && Main.tileSolid[cell - 1] && !Main.tileSolidTop[cell - 1];
            Assert(World3D.IsSolid(tx, ty, z) == solid, $"after edits, IsSolid({tx},{ty},{z}): expected {solid}");
        }
    }

    // Every edit is one logged region of the edited tiles, and every voxel it
    // changes lies within that region widened by World3D's influence constants.
    private static void EditLog()
    {
        Fresh();
        int home = World3D.HomeZ;
        var failures = new List<string>();
        foreach (var (name, x, y, z, r) in new[] {
            ("underground", 440, 260, home, 5.6f), ("outer-layer", 440, 230, home + 20, 3.4f),
            ("surface", 30, SyntheticWorld.GroundY(30), home, 5.6f), ("chasm", 137, 140, home, 3.4f),
            ("sky-island", 362, 50, home, 5.6f) })
            CheckEdit($"crater {name}", x, y, () => World3D.CarveSphereCrater(x, y, z, r) > 0, failures, true);

        // Single blocks: grass surface, both cave mouths, cabin, chasm, trees, sky.
        var spots = new List<(string Name, int X, int Y)>();
        foreach (int x in new[] { 9, 30, 58, 69, 70, 72, 74, 76, 80, 118, 320, 452, 455, 458, 470 })
            for (int dy = -1; dy <= 3; dy++)
                spots.Add(($"ground{dy:+0;-0;+0}", x, SyntheticWorld.GroundY(x) + dy));
        foreach (var (x, y) in new[] { (141, 120), (190, 106), (199, 94), (230, 156), (275, 108), (100, 215),
            (362, 46), (358, 36), (350, 43), (340, 46), (415, 36), (447, 52) })
            spots.Add(("feature", x, y));
        foreach (var (kind, x, y) in spots)
        {
            string at = $"{kind} {x},{y}";
            CheckEdit($"mine {at}", x, y, () => World3D.MineBlock(x, y, home), failures);
            CheckEdit($"place {at}", x, y, () => World3D.PlaceBlock(x, y, home, TileID.Stone), failures);
            CheckEdit($"mine outer {at}", x, y, () => World3D.MineBlock(x, y, home + 7), failures);
            // The same spot edited by the game itself.
            CheckEdit($"external clear {at}", x, y, () => External(x, y, () => SyntheticWorld.Clear(x, y)), failures);
            CheckEdit($"external set {at}", x, y, () => External(x, y, () => SyntheticWorld.Set(x, y, TileID.Dirt)), failures);
            CheckEdit($"external wall {at}", x, y, () => External(x, y, () => SyntheticWorld.Wall(x, y, WallID.Stone)), failures);
        }

        int v = World3D.Version;
        World3D.Reset();
        Assert(!World3D.TryGetEditsSince(v, new List<World3D.EditRegion>()),
            "TryGetEditsSince must return false after Reset");
        Assert(failures.Count == 0, $"{failures.Count} edits: " + string.Join("; ", failures.Take(5)));
    }

    internal static bool External(int x, int y, Action change)
    {
        change();
        World3D.NotifyExternalTileEdit(x, y);
        return true;
    }

    internal static void CheckEdit(string name, int x, int y, Func<bool> edit, List<string> failures,
        bool mustChange = false)
    {
        // Wider and taller than the sky influence plus the largest crater.
        const int W = 120, H = 60;
        int depth = World3D.Depth, x0 = x - W / 2, y0 = y - H / 2;
        var before = new ushort[W * H * depth];
        var after = new ushort[W * H * depth];
        World3D.FillVoxels(x0, y0, W, H, before);
        int version = World3D.Version;
        bool applied = edit();
        Assert(applied || !mustChange, $"{name}: nothing edited");
        var regions = new List<World3D.EditRegion>();
        Assert(World3D.TryGetEditsSince(version, regions), $"{name}: TryGetEditsSince returned false");
        Assert(regions.Count == (applied ? 1 : 0), $"{name}: {regions.Count} regions");
        World3D.FillVoxels(x0, y0, W, H, after);
        int changed = 0, outside = 0;
        string first = null;
        for (int i = 0; i < before.Length; i++)
        {
            if (before[i] == after[i]) continue;
            changed++;
            int tx = x0 + i / depth % W, ty = y0 + i / depth / W;
            if (applied && Within(regions[0], tx, ty)) continue;
            outside++;
            first ??= $"{tx},{ty},{i % depth}";
        }
        Assert(changed > 0 || !mustChange, $"{name}: no voxel changed");
        if (outside > 0)
            failures.Add($"{name}: {outside}/{changed} changed voxels out of reach, first {first}");
    }

    private static bool Within(World3D.EditRegion g, int tx, int ty)
    {
        bool sky = ty < Math.Max(Math.Max(40, Main.spawnTileY - 55), (int)Main.worldSurface - 25);
        int reachX = sky ? World3D.SkyInfluenceX : World3D.InfluenceX;
        int up = sky ? World3D.SkyInfluenceUp : World3D.InfluenceUp;
        int down = sky ? World3D.SkyInfluenceDown : World3D.InfluenceDown;
        return tx >= g.MinTx - reachX && tx <= g.MaxTx + reachX
            && ty >= g.MinTy - up && ty <= g.MaxTy + down;
    }

    // tModLoader's own build.txt parser must ignore everything under tests/.
    private static void Packaging()
    {
        Headless.Init();
        const BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Static | BindingFlags.Instance;
        var type = typeof(Main).Assembly.GetType("Terraria.ModLoader.Core.BuildProperties");
        object props = type.GetMethod("ReadBuildFile", any).Invoke(null, new object[] { Program.ModRoot });
        var ignore = type.GetMethod("ignoreFile", any);
        bool Ignored(string path) => (bool)ignore.Invoke(props,
            new object[] { path.Replace('/', System.IO.Path.DirectorySeparatorChar) });
        foreach (var path in new[] { "tests/Program.cs", "tests/README.md", "tests/bin/Release/net8.0/x.dll",
            "tests/obj/x.cs" })
            Assert(Ignored(path), $"build.txt would package {path}");
        Assert(!Ignored("World3D.cs"), "build.txt ignores World3D.cs");
    }

    private static (double Median, double Worst) Stats(double[] ms)
    {
        Array.Sort(ms);
        int n = ms.Length;
        return ((ms[(n - 1) / 2] + ms[n / 2]) / 2, ms[n - 1]);
    }

    private static (double Median, double Worst) Time(int runs, Action<int> action)
    {
        var ms = new double[runs];
        for (int i = 0; i < runs; i++)
        {
            var clock = Stopwatch.StartNew();
            action(i);
            ms[i] = clock.Elapsed.TotalMilliseconds;
        }
        return Stats(ms);
    }

    private static ((double Median, double Worst), (double Median, double Worst)) TimePair(
        int runs, Action<int> first, Action<int> second)
    {
        var a = new double[runs];
        var b = new double[runs];
        GC.Collect();
        for (int i = 0; i < runs; i++)
        {
            a[i] = Time(1, first).Median;
            b[i] = Time(1, second).Median;
        }
        return (Stats(a), Stats(b));
    }

    private static void BenchFill()
    {
        Fresh();
        var cells = new ushort[ChunkW * ChunkH * World3D.Depth];
        Console.WriteLine($"  FillVoxels {ChunkW}x{ChunkH}x{World3D.Depth}, ms (median / worst of 30)");
        Console.WriteLine($"  {"area",-22}{"reference",18}{"current",18}");
        foreach (var (name, tx, ty) in SyntheticWorld.Areas)
        {
            for (int i = 0; i < 3; i++)
            {
                RefWorld3D.FillVoxels(tx, ty, ChunkW, ChunkH, cells);
                World3D.FillVoxels(tx, ty, ChunkW, ChunkH, cells);
            }
            var (a, b) = TimePair(30, _ => RefWorld3D.FillVoxels(tx, ty, ChunkW, ChunkH, cells),
                _ => World3D.FillVoxels(tx, ty, ChunkW, ChunkH, cells));
            Console.WriteLine($"  {name,-22}{a.Median,8:F2} /{a.Worst,8:F2}{b.Median,8:F2} /{b.Worst,8:F2}");
        }
    }

    private static void BenchCrater()
    {
        Console.WriteLine("  CarveSphereCrater, ms (median / worst of 40 fresh spots)");
        Console.WriteLine($"  {"radius layer",-22}{"reference",18}{"current",18}");
        foreach (float radius in new[] { 3.4f, 5.6f })
            foreach (var (layer, dz) in new[] { ("home", 0), ("outer", 12) })
            {
                var line = $"  {radius + " " + layer,-22}";
                foreach (var api in new[] { VoxelApi.Reference, VoxelApi.Current })
                {
                    Fresh();
                    int z = World3D.HomeZ + dz;
                    // Non-overlapping spots underground: 40 timed, 5 warm-up.
                    void Carve(int i) => api.Crater(12 + i % 15 * 30, 140 + i / 15 * 40, z, radius);
                    for (int i = 0; i < 5; i++) Carve(40 + i);
                    var t = Time(40, Carve);
                    line += $"{t.Median,8:F2} /{t.Worst,8:F2}";
                }
                Console.WriteLine(line);
            }
    }
}
