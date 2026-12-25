using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.Achievements;
using Terraria.GameContent.Achievements;
using Terraria.GameContent.Drawing;
using Terraria.ID;
using Terraria.ModLoader;

namespace Terrarium3D.Tests;

public static class WeaponChecks
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private const int FloorY = 150;
    private static bool _weaponInit;
    private static Hook _achEvent, _achGet, _lightColor, _convert, _particles, _popupText, _findRecipes;

    private static Player Setup()
    {
        Player player = ProjectileChecks.Setup();
        for (int i = 1; i < Main.player.Length; i++)
            Main.player[i] ??= new Player { whoAmI = i };
        if (!_weaponInit)
        {
            _weaponInit = true;
            Projectile.InitializeStaticThings();
            Terraria.ObjectData.TileObjectData.Initialize();
            var achMgr = new AchievementManager();
            _achEvent = new Hook(typeof(AchievementsHelper).GetMethod("HandleSpecialEvent", Any),
                new Action<Action<Player, int>, Player, int>((_, _, _) => { }));
            _achGet = new Hook(typeof(Main).GetProperty("Achievements", Any).GetGetMethod(true),
                new Func<Func<AchievementManager>, AchievementManager>(_ => achMgr));
            _lightColor = new Hook(typeof(Lighting).GetMethod("GetColor", new[] { typeof(int), typeof(int) }),
                new Func<Func<int, int, Color>, int, int, Color>((_, _, _) => Color.White));
            _convert = new Hook(typeof(TileLoader).GetMethod("Convert", Any),
                new Func<Func<int, int, int, bool>, int, int, int, bool>((_, _, _, _) => false));
            _particles = new Hook(typeof(ParticleOrchestrator).GetMethod("SpawnParticlesDirect", Any),
                new Action<Action<ParticleOrchestraType, ParticleOrchestraSettings>, ParticleOrchestraType, ParticleOrchestraSettings>((_, _, _) => { }));
            _popupText = new Hook(typeof(PopupText).GetMethod("NewText", new[] { typeof(PopupTextContext), typeof(Item), typeof(int), typeof(bool), typeof(bool) }),
                new Func<Func<PopupTextContext, Item, int, bool, bool, int>, PopupTextContext, Item, int, bool, bool, int>((_, _, _, _, _, _) => -1));
            _findRecipes = new Hook(typeof(Recipe).GetMethod("FindRecipes", new[] { typeof(bool) }),
                new Action<Action<bool>, bool>((orig, delay) => { if (Main.recipe[0] != null) orig(delay); }));
        }
        Main.screenWidth = 1920;
        Main.screenHeight = 1080;
        return player;
    }

    private static Dictionary<int, int> BuildAmmoTable()
    {
        var ammoFor = new Dictionary<int, int>();
        var probe = new Item();
        foreach (int id in new[] { (int)ItemID.WoodenArrow, ItemID.MusketBall, ItemID.RocketI, ItemID.Gel, ItemID.PoisonDart, ItemID.GreenSolution, ItemID.Stake, ItemID.FallenStar, ItemID.SandBlock, ItemID.Snowball, ItemID.Flare, ItemID.Nail, ItemID.CandyCorn, ItemID.ExplosiveJackOLantern, ItemID.StyngerBolt, ItemID.CopperCoin }
            .Concat(Enumerable.Range(1, ItemID.Count - 1)))
        {
            probe.SetDefaults(id);
            if (probe.ammo > 0 && !ammoFor.ContainsKey(probe.ammo))
                ammoFor[probe.ammo] = id;
        }
        return ammoFor;
    }

    private static void ResetPlayerWorld(out Player player, Item item, Dictionary<int, int> ammoFor, out Item ammo, out Vector3 eye, out Vector3 aim)
    {
        player = Setup();
        Vector3 feet = new(160.5f, -FloorY, World3D.HomeZ + 20.5f);
        TerrariumSystem.Player.Position = feet;
        TerrariumSystem.Player.Yaw = 0f; // looks straight along -Z
        TerrariumSystem.Player.Pitch = 0f;
        TerrariumSystem.Player.SyncToTerraria(player);
        Main.screenPosition = player.Center - new Vector2(960, 540);
        Main.mouseX = 1400; // hidden 2D cursor: off to +X
        Main.mouseY = 540;
        eye = feet + new Vector3(0, Player3D.EyeHeight, 0);
        aim = -Vector3.UnitZ; // 3D crosshair: straight into -Z depth
        player.inventory[0] = item;
        player.selectedItem = 0;
        ContentSamples.ItemsByType[item.type] = item;
        player.statMana = player.statManaMax = player.statManaMax2 = 400;
        player.statLife = player.statLifeMax = player.statLifeMax2 = 400;
        player.maxMinions = 3;
        player.maxTurrets = 3;
        player.whipRangeMultiplier = 1f;
        ammo = null;
        if (item.useAmmo > 0 && ammoFor.TryGetValue(item.useAmmo, out int ammoId) && ammoId != item.type)
        {
            ammo = player.inventory[54];
            ammo.SetDefaults(ammoId);
            ammo.stack = 999;
        }
        if (item.stack <= 1 && item.consumable)
            item.stack = 10;
    }

    public static void Inventory()
    {
        Headless.Init();
        InventoryInner();
    }

    private static void InventoryInner()
    {
        Setup();
        var rows = new List<(string Class, string Outcome, string Name, int Id)>();
        bool prev3D = TerrariumSystem.Active3D;
        RangedChecks.Mode(true);
        try
        {
            var ammoFor = BuildAmmoTable();
            for (int id = 1; id < ItemID.Count; id++)
            {
                var item = new Item();
                item.SetDefaults(id);
                if (item.IsAir || ItemID.Sets.Deprecated[id] || item.useStyle == 0 || (item.damage <= 0 && item.shoot <= 0)
                    || (item.ammo > 0 && item.useAmmo == 0 && !item.consumable))
                    continue;
                if (item.ammo > 0 && item.shoot > 0 && item.useTime == 100) // ammunition, never swung
                    continue;
                ResetPlayerWorld(out Player player, item, ammoFor, out Item ammo, out Vector3 eye, out Vector3 aim);
                string outcome;
                try { outcome = Evaluate(player, item, ammo, eye, aim); }
                catch (Exception e)
                {
                    outcome = "harness error: " + e.GetType().Name;
                    if (Environment.GetEnvironmentVariable("WEAPON_TRACE") == "1")
                        Console.WriteLine($"  ERR {id} {ItemID.Search.GetName(id)}: {e.GetType().Name}: {e.Message}\n    {e.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}\n    {e.StackTrace?.Split('\n').Skip(1).FirstOrDefault()?.Trim()}");
                }
                string name = Lang.GetItemNameValue(id) is { Length: > 0 } n && !n.StartsWith("ItemName.") ? n : ItemID.Search.GetName(id);
                rows.Add((Class(item), outcome, name, id));
            }
        }
        finally { RangedChecks.Mode(prev3D); }
        Report(rows);
    }

    // Mirrors what holding left-click with this item does in 3D.
    private static string Evaluate(Player player, Item item, Item ammo, Vector3 eye, Vector3 aim)
    {
        if (item.pick > 0 || item.axe > 0 || item.hammer > 0) return "mining tool (mod's own)";
        if (item.createTile >= TileID.Dirt || item.createWall > 0) return "placeable";
        foreach (Projectile p in Main.projectile) p.active = false;
        Projectile3D.Reset();
        Melee3D.Reset();
        RangedMagic3D.Reset();

        if (item.type == ItemID.LastPrism) return "3D special (kept)";

        bool custom3D = RangedMagic3D.IsCustom3D(item);
        bool meleeExclusive = Melee3D.HandlesExclusively(item);
        bool runVanilla = !custom3D && !meleeExclusive;

        int mana = player.statMana, stack = item.stack, rounds = ammo?.stack ?? 0;
        var real = new HashSet<int>();
        bool spawnedNpc = false;
        for (int i = 0; i < Main.maxNPCs; i++) Main.npc[i] = new NPC { whoAmI = i };
        bool movedIntoDepth = false, aimedWrongX = false;
        bool melee = false, standIn = false;
        float playerZ = TerrariumSystem.Player.Position.Z;
        float playerX = player.Center.X;
        float cooldown = 0f;

        for (int t = 0; t < 90; t++)
        {
            cooldown -= 1f / 60f;
            if (cooldown <= 0f)
            {
                if (Melee3D.TryAttack(player, TerrariumSystem.Player, eye, aim, out float c)) { cooldown = c; melee = true; }
                else if (custom3D && RangedMagic3D.TryUse(player, TerrariumSystem.Player, eye, aim, out c)) cooldown = c;
            }
            standIn |= PoolUsed();

            if (runVanilla)
            {
                player.controlUseItem = true;
                if (item.autoReuse || t % 30 == 0) player.releaseUseItem = true;
                Projectile3D.RunItemCheckIn3D(static p => p.ItemCheck(), player, eye, aim);
            }
            if (item.type == ItemID.EmpressBlade)
                player.empressBlade = true;
            if (player.HasBuff(BuffID.EmpressBlade))
                player.empressBlade = true;
            player.numMinions = 0;
            player.slotsMinions = 0f;
            Array.Clear(player.ownedProjectileCounts, 0, player.ownedProjectileCounts.Length);
            for (int i = 0; i < Main.maxProjectiles; i++)
                if (Main.projectile[i].active && Main.projectile[i].owner == player.whoAmI && Main.projectile[i].type < player.ownedProjectileCounts.Length)
                    player.ownedProjectileCounts[Main.projectile[i].type]++;
            for (int i = 0; i < Main.maxNPCs; i++)
                if (Main.npc[i].active) spawnedNpc = true;
            for (int i = 0; i < Main.maxProjectiles; i++)
            {
                Projectile p = Main.projectile[i];
                if (!p.active) continue;
                real.Add(p.type);
                p.Update(i);
                if (!p.active) continue;
                float z = Projectile3D.GetZ(p);
                float vz = Projectile3D.GetVz(p);
                if (z < playerZ - 0.15f || vz < -0.1f)
                    movedIntoDepth = true;
                if (MathF.Abs(p.Center.X - playerX) > 24f && MathF.Abs(z - playerZ) < 0.05f && MathF.Abs(vz) < 0.05f)
                    aimedWrongX = true;
            }
            if (t == 25 && player.channel)
            {
                // Release channelled weapons (e.g. flails) mid-test so launch/return also runs.
                player.controlUseItem = false;
                player.channel = false;
            }
        }

        bool used = player.statMana < mana || item.stack < stack || (ammo != null && ammo.stack < rounds);
        if (custom3D)
            return standIn ? "3D special (kept)" : (used ? "ammo/mana used, nothing comes out" : "nothing happens");
        if (melee && real.Count > 0)
            return aimedWrongX && !movedIntoDepth ? "vanilla shot, but aimed by the hidden 2D cursor" : "3D swing + vanilla projectile in 3D";
        if (real.Count > 0)
            return aimedWrongX && !movedIntoDepth ? "vanilla shot, but aimed by the hidden 2D cursor" : "vanilla shot aimed in 3D";
        if (spawnedNpc)
            return "vanilla NPC release";
        if (melee)
            return item.shoot <= 0 || Melee3D.HandlesExclusively(item) ? "3D special (kept)" : item.noMelee
                ? "wrong: plain sword swing instead of the weapon" : "swing only: its projectile is missing";
        if (standIn)
            return used ? "hand-made stand-in, uses ammo/mana/item" : "hand-made stand-in";
        return used ? "ammo/mana used, nothing comes out" : "nothing happens";
    }

    // Check (1): user's sequence with Rocket Launcher across Rocket I-IV and several 3D directions.
    public static void RocketLauncher()
    {
        Headless.Init();
        RocketLauncherInner();
    }

    private static void RocketLauncherInner()
    {
        Setup();
        var failures = new List<string>();
        void Check(bool ok, string what) { if (!ok) failures.Add(what); }

        bool prev3D = TerrariumSystem.Active3D;
        RangedChecks.Mode(true);
        try
        {
            var directions = new (string Name, Vector3 Dir, float Yaw, float Pitch)[]
            {
                ("into -Z depth", -Vector3.UnitZ, 0f, 0f),
                ("diagonal +X/-Z", Vector3.Normalize(new Vector3(1f, 0f, -1f)), -MathF.PI * 0.25f, 0f),
                ("along +X", Vector3.UnitX, -MathF.PI * 0.5f, 0f),
            };
            var rockets = new (string Name, int ItemType, int ProjType, bool BreaksBlocks)[]
            {
                ("Rocket I", ItemID.RocketI, ProjectileID.RocketI, false),
                ("Rocket II", ItemID.RocketII, ProjectileID.RocketII, true),
                ("Rocket III", ItemID.RocketIII, ProjectileID.RocketIII, false),
                ("Rocket IV", ItemID.RocketIV, ProjectileID.RocketIV, true),
            };

            foreach (var rocket in rockets)
            foreach (var dir in directions)
            {
                Player player = Setup();
                foreach (Projectile p in Main.projectile) p.active = false;
                for (int i = 0; i < Main.maxNPCs; i++) Main.npc[i] = new NPC { whoAmI = i };
                Enemy3D.Reset();
                Projectile3D.Reset();
                RangedMagic3D.Reset();

                Vector3 feet = new(160.5f, -FloorY, World3D.HomeZ + 20.5f);
                TerrariumSystem.Player.Position = feet;
                TerrariumSystem.Player.Yaw = dir.Yaw;
                TerrariumSystem.Player.Pitch = dir.Pitch;
                TerrariumSystem.Player.SyncToTerraria(player);
                Main.screenPosition = player.Center - new Vector2(960, 540);
                Main.mouseX = 1400; // hidden 2D cursor off to +X: must not be used
                Main.mouseY = 540;

                // Place a stone wall 8 tiles ahead along `dir`, plus an indestructible Dungeon Brick inside the wall.
                Vector3 wallCenter = feet + Vector3.Up * 1.5f + dir.Dir * 8f;
                int wx = (int)MathF.Floor(wallCenter.X);
                int wy = (int)MathF.Floor(-wallCenter.Y);
                int wz = (int)MathF.Floor(wallCenter.Z);
                var wallCells = new List<(int X, int Y, int Z)>();
                int brickX = wx, brickY = wy - 1, brickZ = wz;
                for (int dx = -2; dx <= 2; dx++)
                for (int dy = -2; dy <= 2; dy++)
                for (int dz = -2; dz <= 2; dz++)
                {
                    int x = wx + dx, y = wy + dy, z = wz + dz;
                    if (!World3D.InBounds(x, y, z) || y >= FloorY) continue;
                    // Thin wall perpendicular to aim: 2 blocks thick along aim.
                    Vector3 rel = new Vector3(x + 0.5f, -(y + 0.5f), z + 0.5f) - wallCenter;
                    float along = Vector3.Dot(rel, dir.Dir);
                    if (along >= -0.6f && along <= 1.6f)
                    {
                        ushort tile = (x == brickX && y == brickY && z == brickZ) ? TileID.BlueDungeonBrick : TileID.Stone;
                        World3D.PlaceBlock(x, y, z, tile);
                        wallCells.Add((x, y, z));
                    }
                }

                // Two enemies: one right in front of the wall at the explosion's depth, one at the same X/Y but 12 layers deeper.
                Vector3 nearSpot = feet + Vector3.Up * 1.2f + dir.Dir * 6.5f;
                int nearIdx = SpawnDummyNpc(10, nearSpot);
                int farIdx = SpawnDummyNpc(11, new Vector3(nearSpot.X, nearSpot.Y, nearSpot.Z - 12f));
                NPC nearNpc = Main.npc[nearIdx], farNpc = Main.npc[farIdx];
                int nearLife0 = nearNpc.life, farLife0 = farNpc.life;

                var launcher = new Item();
                launcher.SetDefaults(ItemID.RocketLauncher);
                player.inventory[0] = launcher;
                player.selectedItem = 0;
                var ammo = player.inventory[54];
                ammo.SetDefaults(rocket.ItemType);
                ammo.stack = 50;

                Vector3 eye = feet + new Vector3(0f, Player3D.EyeHeight, 0f);
                player.controlUseItem = true;
                player.releaseUseItem = true;
                Projectile3D.RunItemCheckIn3D(static p => p.ItemCheck(), player, eye, dir.Dir);

                Projectile shot = null;
                for (int i = 0; i < Main.maxProjectiles; i++)
                    if (Main.projectile[i].active && Main.projectile[i].type == rocket.ProjType)
                    { shot = Main.projectile[i]; break; }

                string tag = $"{rocket.Name} ({dir.Name})";
                Check(shot != null, $"{tag}: no projectile of type {rocket.ProjType} spawned");
                Check(ammo.stack == 49, $"{tag}: expected 1 rocket consumed (49 left), got {ammo.stack}");
                if (shot == null) continue;

                // Verify initial 3D velocity aligns with aim direction.
                Vector3 v0 = new(shot.velocity.X, -shot.velocity.Y, Projectile3D.GetVz(shot));
                float speed0 = v0.Length();
                float align = speed0 > 0.01f ? Vector3.Dot(v0 / speed0, dir.Dir) : 0f;
                Check(speed0 > 2f && align > 0.9f, $"{tag}: velocity {v0} does not align with aim {dir.Dir} (dot={align:0.##})");

                // Simulate flight until explosion completes.
                Vector3 p0 = new(shot.Center.X / 16f, -shot.Center.Y / 16f, Projectile3D.GetZ(shot));
                Vector3 maxAdvance = p0;
                bool exploded = false;
                for (int t = 0; t < 120 && shot.active; t++)
                {
                                shot.Update(shot.whoAmI);
                    Vector3 cur = new(shot.Center.X / 16f, -shot.Center.Y / 16f, Projectile3D.GetZ(shot));
                    if (Vector3.Dot(cur - p0, dir.Dir) > Vector3.Dot(maxAdvance - p0, dir.Dir))
                        maxAdvance = cur;
                    if (!shot.active) exploded = true;
                }
                float travelled = Vector3.Dot(maxAdvance - p0, dir.Dir);
                Check(exploded, $"{tag}: rocket never exploded on wall");
                Check(travelled > 3f && travelled < 11f, $"{tag}: rocket travelled {travelled:0.#} tiles toward wall at 8");
                Check(nearNpc.life < nearLife0 || !nearNpc.active, $"{tag}: enemy at explosion depth was not hurt ({nearNpc.life}/{nearLife0})");
                Check(farNpc.life == farLife0 && farNpc.active, $"{tag}: enemy 12 layers away in depth was wrongly hurt ({farNpc.life}/{farLife0})");

                int broken = 0;
                foreach (var (x, y, z) in wallCells)
                    if (!World3D.IsSolid(x, y, z))
                        broken++;
                if (rocket.BreaksBlocks)
                {
                    Check(broken > 0, $"{tag}: block-breaking rocket broke 0 wall blocks (end={maxAdvance}, wall=({wx},{wy},{wz}), count={wallCells.Count}, solid0={World3D.IsSolid(wx, wy, wz)})");
                    Check(World3D.IsSolid(brickX, brickY, brickZ), $"{tag}: broke protected Blue Dungeon Brick");
                }
                else
                {
                    Check(broken == 0, $"{tag}: non-destructive rocket broke {broken} wall blocks");
                }
            }
        }
        finally
        {
            RangedChecks.Mode(prev3D);
            foreach (Projectile p in Main.projectile) p.active = false;
        }
        Checks.Assert(failures.Count == 0, string.Join("\n  ", failures));
    }

    // Check (2): sweep all vanilla weapons for "ammo or mana used but nothing fired",
    // plus verify homing friendly shots home in depth.
    public static void NoWasteAndHoming()
    {
        Headless.Init();
        NoWasteAndHomingInner();
    }

    private static void NoWasteAndHomingInner()
    {
        Setup();
        var failures = new List<string>();
        void Check(bool ok, string what) { if (!ok) failures.Add(what); }

        bool prev3D = TerrariumSystem.Active3D;
        RangedChecks.Mode(true);
        try
        {
            var ammoFor = BuildAmmoTable();
            int checkedWeapons = 0;
            var wasted = new List<string>();
            for (int id = 1; id < ItemID.Count; id++)
            {
                var item = new Item();
                item.SetDefaults(id);
                if (item.IsAir || ItemID.Sets.Deprecated[id] || item.useStyle == 0 || item.damage <= 0)
                    continue;
                if (item.pick > 0 || item.axe > 0 || item.hammer > 0 || item.createTile >= TileID.Dirt || item.createWall > 0)
                    continue;
                if (item.ammo > 0 && item.useAmmo == 0 && !item.consumable)
                    continue;
                if (item.ammo > 0 && item.shoot > 0 && item.useTime == 100)
                    continue;
                checkedWeapons++;
                ResetPlayerWorld(out Player player, item, ammoFor, out Item ammo, out Vector3 eye, out Vector3 aim);
                string outcome;
                try { outcome = Evaluate(player, item, ammo, eye, aim); }
                catch (Exception e)
                {
                    outcome = "harness error: " + e.GetType().Name;
                    if (Environment.GetEnvironmentVariable("WEAPON_TRACE") == "1")
                        Console.WriteLine($"  ERR {id} {ItemID.Search.GetName(id)}: {e.GetType().Name}: {e.Message}\n    {e.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}\n    {e.StackTrace?.Split('\n').Skip(1).FirstOrDefault()?.Trim()}");
                }
                if (outcome.StartsWith("ammo/mana used") || outcome.StartsWith("harness error") || outcome.Contains("hidden 2D cursor"))
                    wasted.Add($"{ItemID.Search.GetName(id)} ({id}): {outcome}");
            }
            Check(wasted.Count == 0, $"weapons with wasted ammo/mana, 2D aim, or errors ({wasted.Count}/{checkedWeapons}):\n  " + string.Join("\n  ", wasted.Take(30)));

            // Verify friendly homing in depth: Chlorophyte Bullet fired along +X curves in -Z to hit an enemy 6 layers deeper.
            VerifyHomingInDepth(ItemID.Minishark, ItemID.ChlorophyteBullet, ProjectileID.ChlorophyteBullet, "Chlorophyte Bullet", failures);
            // Verify Snowman Cannon homing rocket curves in -Z to hit an enemy off-axis in depth.
            VerifyHomingInDepth(ItemID.SnowmanCannon, ItemID.RocketI, ProjectileID.RocketSnowmanI, "Snowman Cannon", failures);
        }
        finally
        {
            RangedChecks.Mode(prev3D);
            foreach (Projectile p in Main.projectile) p.active = false;
        }
        Checks.Assert(failures.Count == 0, string.Join("\n  ", failures));
    }

    private static void VerifyHomingInDepth(int weaponId, int ammoId, int projId, string label, List<string> failures)
    {
        Player player = Setup();
        foreach (Projectile p in Main.projectile) p.active = false;
        for (int i = 0; i < Main.maxNPCs; i++) Main.npc[i] = new NPC { whoAmI = i };
        Enemy3D.Reset();
        Projectile3D.Reset();
        RangedMagic3D.Reset();

        Vector3 feet = new(150.5f, -FloorY, World3D.HomeZ + 20.5f);
        TerrariumSystem.Player.Position = feet;
        TerrariumSystem.Player.Yaw = -MathF.PI * 0.5f; // facing +X
        TerrariumSystem.Player.Pitch = 0f;
        TerrariumSystem.Player.SyncToTerraria(player);
        Main.screenPosition = player.Center - new Vector2(960, 540);

        // Place target 12 tiles ahead in +X and 5 layers off-axis in -Z.
        Vector3 enemyPos = new(feet.X + 12f, feet.Y + 1.5f, feet.Z - 5f);
        int npcIdx = SpawnDummyNpc(12, enemyPos);
        NPC npc = Main.npc[npcIdx];
        int life0 = npc.life;

        var weapon = new Item();
        weapon.SetDefaults(weaponId);
        player.inventory[0] = weapon;
        player.selectedItem = 0;
        var ammo = player.inventory[54];
        ammo.SetDefaults(ammoId);
        ammo.stack = 50;

        Vector3 eye = feet + new Vector3(0f, Player3D.EyeHeight, 0f);
        player.controlUseItem = true;
        player.releaseUseItem = true;
        Projectile3D.RunItemCheckIn3D(static p => p.ItemCheck(), player, eye, Vector3.UnitX);

        Projectile shot = null;
        for (int i = 0; i < Main.maxProjectiles; i++)
            if (Main.projectile[i].active && Main.projectile[i].type == projId)
            { shot = Main.projectile[i]; break; }
        if (shot == null)
        {
            failures.Add($"{label}: failed to spawn projectile {projId}");
            return;
        }
        float minZ = Projectile3D.GetZ(shot);
        for (int t = 0; t < 120 && shot.active && npc.life == life0; t++)
        {
                shot.Update(shot.whoAmI);
            minZ = MathF.Min(minZ, Projectile3D.GetZ(shot));
        }
        if (npc.life >= life0 && npc.active)
            failures.Add($"{label}: did not home in depth to hit enemy at Z={enemyPos.Z:0.#} (minZ={minZ:0.#}, startZ={feet.Z:0.#})");
    }

    // Verifies real 3D combat along -Z depth (hit target at depth, miss target at another depth)
    // across spears, boomerangs, yoyos, flails, whips, channelled beams/magic, sentries, minions,
    // projectile swords, bouncing shots, and kept 3D specials.
    public static void WeaponClasses()
    {
        Headless.Init();
        WeaponClassesInner();
    }

    private static void WeaponClassesInner()
    {
        Setup();
        var failures = new List<string>();
        bool prev3D = TerrariumSystem.Active3D;
        RangedChecks.Mode(true);
        try
        {
            VerifyDepthHit("Spear (Gungnir)", ItemID.Gungnir, distZ: 4.5f, ticks: 50, releaseAt: -1, failures: failures);
            VerifyDepthHit("Boomerang (Light Disc)", ItemID.LightDisc, distZ: 6.5f, ticks: 90, releaseAt: -1, expectReturn: true, failures: failures);
            VerifyDepthHit("Yoyo (Terrarian)", ItemID.Terrarian, distZ: 5.5f, ticks: 70, releaseAt: -1, holdChannel: true, failures: failures);
            VerifyDepthHit("Flail (Dao of Pow)", ItemID.DaoofPow, distZ: 6.0f, ticks: 90, releaseAt: 15, holdChannel: true, failures: failures);
            VerifyDepthHit("Whip (Snapthorn)", ItemID.ThornWhip, distZ: 5.0f, ticks: 40, releaseAt: -1, failures: failures);
            VerifyDepthHit("Channelled Beam (Charged Blaster Cannon)", ItemID.ChargedBlasterCannon, distZ: 8.0f, ticks: 140, releaseAt: -1, holdChannel: true, failures: failures);
            VerifyDepthHit("Guided Magic (Magic Missile)", ItemID.MagicMissile, distZ: 8.0f, ticks: 80, releaseAt: 20, holdChannel: true, failures: failures);
            VerifyDepthHit("Sentry (Staff of the Frost Hydra)", ItemID.StaffoftheFrostHydra, distZ: 9.0f, ticks: 180, releaseAt: -1, fireOnce: true, failures: failures);
            VerifyDepthHit("Minion (Imp Staff)", ItemID.ImpStaff, distZ: 8.0f, ticks: 140, releaseAt: -1, fireOnce: true, failures: failures);
            VerifyDepthHit("Minion (Terraprisma)", ItemID.EmpressBlade, distZ: 7.0f, ticks: 140, releaseAt: -1, fireOnce: true, failures: failures);
            VerifyDepthHit("Projectile Sword (Meowmere)", ItemID.Meowmere, distZ: 9.0f, ticks: 80, releaseAt: -1, fireOnce: true, failures: failures);

            // Bouncing spell: Water Bolt shot into -Z hits a Z-wall and bounces back with Vz > 0.
            VerifyBounceOnZWall(failures);

            // Kept 3D specials still work through RangedMagic3D.IsCustom3D.
            VerifyKeptSpecials(failures);
        }
        finally
        {
            RangedChecks.Mode(prev3D);
            foreach (Projectile p in Main.projectile) p.active = false;
        }
        Checks.Assert(failures.Count == 0, string.Join("\n  ", failures));
    }

    private static void VerifyDepthHit(string label, int itemId, float distZ, int ticks, int releaseAt,
        bool holdChannel = false, bool expectReturn = false, bool fireOnce = false, List<string> failures = null)
    {
        Player player = Setup();
        foreach (Projectile p in Main.projectile) p.active = false;
        for (int i = 0; i < Main.maxNPCs; i++) Main.npc[i] = new NPC { whoAmI = i };
        Enemy3D.Reset();
        Projectile3D.Reset();
        Melee3D.Reset();
        RangedMagic3D.Reset();

        Vector3 feet = new(160.5f, -FloorY, World3D.HomeZ + 22.5f);
        TerrariumSystem.Player.Position = feet;
        TerrariumSystem.Player.Yaw = 0f; // -Z
        TerrariumSystem.Player.Pitch = 0f;
        TerrariumSystem.Player.SyncToTerraria(player);
        Main.screenPosition = player.Center - new Vector2(960, 540);
        Main.mouseX = 1400; // hidden 2D cursor off to +X: must not be used
        Main.mouseY = 540;

        Vector3 nearPos = new(feet.X, feet.Y + 1.4f, feet.Z - distZ);
        Vector3 farPos = new(feet.X, feet.Y + 1.4f, feet.Z + 12f); // same X/Y, 12 layers behind player
        int nearIdx = SpawnDummyNpc(10, nearPos);
        int farIdx = SpawnDummyNpc(11, farPos);
        NPC nearNpc = Main.npc[nearIdx], farNpc = Main.npc[farIdx];
        int nearLife0 = nearNpc.life, farLife0 = farNpc.life;

        var item = new Item();
        item.SetDefaults(itemId);
        player.inventory[0] = item;
        player.selectedItem = 0;
        ContentSamples.ItemsByType[item.type] = item;
        player.statMana = player.statManaMax = player.statManaMax2 = 400;
        player.statLife = player.statLifeMax = player.statLifeMax2 = 400;
        player.maxMinions = 3;
        player.maxTurrets = 3;
        player.whipRangeMultiplier = 1f;

        Vector3 eye = feet + new Vector3(0f, Player3D.EyeHeight, 0f);
        Vector3 aim = -Vector3.UnitZ;

        bool sawShot = false;
        bool returned = false;
        int trackedSlot = -1;
        for (int t = 0; t < ticks; t++)
        {
            bool pressing = fireOnce ? t == 0 : (releaseAt < 0 || t < releaseAt);
            player.controlUseItem = pressing;
            if (t == 0) player.releaseUseItem = true;
            else if (!pressing) { player.releaseUseItem = true; if (holdChannel) player.channel = false; }
            else player.releaseUseItem = !holdChannel && item.autoReuse;

            Projectile3D.RunItemCheckIn3D(static p => p.ItemCheck(), player, eye, aim);
            if (itemId == ItemID.EmpressBlade) player.empressBlade = true;
            if (itemId == ItemID.ImpStaff) player.impMinion = true;
            player.numMinions = 0;
            player.slotsMinions = 0f;
            Array.Clear(player.ownedProjectileCounts, 0, player.ownedProjectileCounts.Length);
            for (int i = 0; i < Main.maxProjectiles; i++)
                if (Main.projectile[i].active && Main.projectile[i].owner == player.whoAmI && Main.projectile[i].type < player.ownedProjectileCounts.Length)
                    player.ownedProjectileCounts[Main.projectile[i].type]++;

            for (int i = 0; i < Main.maxProjectiles; i++)
            {
                Projectile p = Main.projectile[i];
                if (!p.active) continue;
                sawShot = true;
                if (trackedSlot < 0) trackedSlot = i;
                p.Update(i);
            }
            if (trackedSlot >= 0 && !Main.projectile[trackedSlot].active)
                returned = true;
        }

        if (!sawShot) failures.Add($"{label}: no projectile spawned");
        if (nearNpc.life >= nearLife0 && nearNpc.active) failures.Add($"{label}: did not damage target at -Z depth ({distZ:0.#} tiles)");
        if (farNpc.life != farLife0) failures.Add($"{label}: damaged off-depth target 12 layers behind ({farLife0} -> {farNpc.life})");
        if (expectReturn && !returned) failures.Add($"{label}: boomerang did not return to player");
    }

    private static bool _breakableHooks;

    // Pots, webs and plants break to a shot at their depth, on whatever layer that is, and to a tool's swing.
    public static void Breakables()
    {
        Setup();
        if (!_breakableHooks)
        {
            _breakableHooks = true;
            Breakables3D.InstallHooks();
        }
        bool was = TerrariumSystem.Active3D;
        RangedChecks.Mode(true);
        try
        {
            const int tx = 160, ty = FloorY - 1;
            float Web()
            {
                SyntheticWorld.Set(tx, ty, TileID.Cobweb);
                World3D.Reset();
                return World3D.GetPropZ(tx, ty, TileID.Cobweb);
            }
            bool Cut(float z)
            {
                Projectile3D.Reset();
                foreach (Projectile p in Main.projectile) p.active = false;
                TerrariumSystem.Player.Position = new Vector3(tx + 0.5f, -FloorY, z);
                Projectile shot = Main.projectile[Projectile.NewProjectile(new Terraria.DataStructures.EntitySource_Parent(Main.LocalPlayer), new Vector2(tx * 16 + 8, ty * 16 + 8),
                    Vector2.UnitX, ProjectileID.WoodenArrowFriendly, 10, 0f, 0)];
                if ((bool)typeof(Projectile).GetMethod("CanCutTiles", Any).Invoke(shot, null))
                    typeof(Projectile).GetMethod("CutTiles", Any).Invoke(shot, null);
                return !Main.tile[tx, ty].HasTile;
            }
            float at = Web();
            Checks.Assert(!Cut(at + 12f), "an arrow twelve layers away cut a web");
            Web();
            Checks.Assert(Cut(at + 1f), "an arrow through a web one layer off the map's slice left it standing");
            at = Web();
            Vector3 eye = new(tx + 0.5f, -ty + 1f, at + 3f);
            Checks.Assert(Breakables3D.Swing(eye, Vector3.UnitZ, 3f) == 0, "a swing the other way broke it");
            Checks.Assert(Breakables3D.Swing(eye, -Vector3.UnitZ, 3f) == 1 && !Main.tile[tx, ty].HasTile, "a tool's swing left a web standing");
        }
        finally { RangedChecks.Mode(was); }
    }

    // The wheel sets how far a yoyo in play goes; without one it is the hotbar's.
    public static void YoyoReach()
    {
        Player player = Setup();
        bool was = TerrariumSystem.Active3D;
        RangedChecks.Mode(true);
        try
        {
            foreach (Projectile p in Main.projectile) p.active = false;
            for (int i = 0; i < Main.maxNPCs; i++) Main.npc[i] = new NPC { whoAmI = i };
            Projectile3D.Reset();
            Reach3D.Reset();
            Vector3 feet = new(160.5f, -FloorY, World3D.HomeZ + 38.5f), eye = feet + new Vector3(0f, Player3D.EyeHeight, 0f);
            TerrariumSystem.Player.Position = feet;
            TerrariumSystem.Player.Yaw = TerrariumSystem.Player.Pitch = 0f;
            TerrariumSystem.Player.SyncToTerraria(player);
            var item = new Item();
            item.SetDefaults(ItemID.Terrarian);
            ContentSamples.ItemsByType[item.type] = item;
            player.inventory[0] = item;
            player.selectedItem = 0;
            Checks.Assert(!Reach3D.Scroll(player, 1), "the wheel is the hotbar's while no yoyo is out");
            float Fly(int ticks)
            {
                for (int t = 0; t < ticks; t++)
                {
                    player.controlUseItem = true;
                    player.releaseUseItem = Reach3D.InPlay(player) == null;
                    Projectile3D.RunItemCheckIn3D(static p => p.ItemCheck(), player, eye, -Vector3.UnitZ);
                    for (int i = 0; i < Main.maxProjectiles; i++)
                        if (Main.projectile[i].active) Main.projectile[i].Update(i);
                }
                Projectile yoyo = Reach3D.InPlay(player);
                return yoyo == null ? -1f : MathF.Abs(Projectile3D.GetZ(yoyo) - feet.Z);
            }
            float full = Fly(90);
            Checks.Assert(full > 12f, $"the Terrarian went {full:0.0} tiles at full string");
            var wheel = new Reach3DPlayer();
            typeof(ModType<Player, ModPlayer>).GetProperty("Entity").SetValue(wheel, player);
            void Wheel(int notches)
            {
                Terraria.GameInput.PlayerInput.ScrollWheelDelta = notches * 120;
                wheel.SetControls();
            }
            Checks.Assert(player.itemAnimation > 0, "a yoyo in play keeps its item in use, when the hotbar gets no wheel");
            Wheel(-7);
            Checks.Assert(Terraria.GameInput.PlayerInput.ScrollWheelDelta == 0, "the wheel is the yoyo's while it is out");
            float near = Fly(90);
            Checks.Assert(near > 2f && near < full * 0.5f, $"pulled in, it stands at {near:0.0} of {full:0.0} tiles");
            for (int i = 0; i < 9; i++) Wheel(1);
            Checks.Assert(Fly(90) > full * 0.9f, "scrolled out, it flies out again");
            Checks.Assert(Reach3D.String(player, ProjectileID.Terrarian) == Reach3D.FullString(player, ProjectileID.Terrarian), "scrolled out, it has its whole string and no more");

            // The Zenith: as far as the wheel says, whatever the crosshair is on.
            foreach (Projectile p in Main.projectile) p.active = false;
            var zenith = new Item();
            zenith.SetDefaults(ItemID.Zenith);
            ContentSamples.ItemsByType[zenith.type] = zenith;
            player.inventory[0] = zenith;
            player.channel = false;
            player.itemAnimation = 0;
            Checks.Assert(!Reach3D.Scroll(player, 1), "the wheel is the hotbar's while the Zenith rests");
            float Farthest()
            {
                float most = 0f;
                foreach (Projectile p in Main.projectile) p.active = false; // blades thrown before the wheel turned
                for (int t = 0; t < 120; t++)
                {
                    player.controlUseItem = player.releaseUseItem = true;
                    Projectile3D.RunItemCheckIn3D(static p => p.ItemCheck(), player, eye, -Vector3.UnitZ);
                    foreach (Projectile p in Main.projectile)
                        if (p.active)
                        {
                            p.Update(p.whoAmI);
                            if (p.active && p.type == ProjectileID.FinalFractal) most = MathF.Max(most, MathF.Abs(Projectile3D.GetZ(p) - feet.Z));
                        }
                }
                return most;
            }
            float plain = Farthest();
            Wheel(-20);
            float close = Farthest();
            Wheel(8);
            float far = Farthest();
            Checks.Assert(plain > 12f && close < plain * 0.75f && far > plain * 1.2f, $"the Zenith reaches {close:0.0} pulled in, {plain:0.0} untouched and {far:0.0} scrolled out");
            Terraria.GameInput.PlayerInput.ScrollWheelDelta = 0;
        }
        finally { RangedChecks.Mode(was); }
    }

    private static void VerifyBounceOnZWall(List<string> failures)
    {
        Player player = Setup();
        foreach (Projectile p in Main.projectile) p.active = false;
        Projectile3D.Reset();
        RangedMagic3D.Reset();

        Vector3 feet = new(160.5f, -FloorY, World3D.HomeZ + 22.5f);
        TerrariumSystem.Player.Position = feet;
        TerrariumSystem.Player.Yaw = 0f;
        TerrariumSystem.Player.Pitch = 0f;
        TerrariumSystem.Player.SyncToTerraria(player);
        Main.screenPosition = player.Center - new Vector2(960, 540);

        int wallZ = (int)MathF.Floor(feet.Z - 6f);
        for (int dx = -2; dx <= 2; dx++)
            for (int dy = 0; dy < 5; dy++)
                World3D.PlaceBlock(160 + dx, FloorY - 1 - dy, wallZ, TileID.Stone);

        var bolt = new Item();
        bolt.SetDefaults(ItemID.WaterBolt);
        player.inventory[0] = bolt;
        player.selectedItem = 0;
        player.statMana = player.statManaMax = player.statManaMax2 = 400;
        player.controlUseItem = true;
        player.releaseUseItem = true;
        Projectile3D.RunItemCheckIn3D(static p => p.ItemCheck(), player, feet + new Vector3(0f, Player3D.EyeHeight, 0f), -Vector3.UnitZ);

        Projectile shot = null;
        for (int i = 0; i < Main.maxProjectiles; i++)
            if (Main.projectile[i].active && Main.projectile[i].type == ProjectileID.WaterBolt)
            { shot = Main.projectile[i]; break; }
        if (shot == null) { failures.Add("Water Bolt: did not spawn"); return; }

        bool bounced = false;
        for (int t = 0; t < 60 && shot.active; t++)
        {
            shot.Update(shot.whoAmI);
            if (Projectile3D.GetVz(shot) > 0.5f) { bounced = true; break; }
        }
        if (!bounced || !shot.active)
            failures.Add($"Water Bolt: did not bounce off Z-wall (active={shot.active}, vz={Projectile3D.GetVz(shot):0.##})");
    }

    private static void VerifyKeptSpecials(List<string> failures)
    {
        // Daedalus Stormbow (any arrow type), Bomb, and Grenade stay on RangedMagic3D's custom 3D path.
        foreach (int id in new[] { ItemID.DaedalusStormbow, ItemID.Bomb, ItemID.Grenade })
        {
            Player player = Setup();
            foreach (Projectile p in Main.projectile) p.active = false;
            Projectile3D.Reset();
            RangedMagic3D.Reset();
            Vector3 feet = new(160.5f, -FloorY, World3D.HomeZ + 22.5f);
            TerrariumSystem.Player.Position = feet;
            TerrariumSystem.Player.Yaw = 0f;
            TerrariumSystem.Player.Pitch = 0f;
            TerrariumSystem.Player.SyncToTerraria(player);

            var item = new Item();
            item.SetDefaults(id);
            if (item.consumable) item.stack = 5;
            player.inventory[0] = item;
            player.selectedItem = 0;
            if (id == ItemID.DaedalusStormbow)
            {
                player.inventory[54].SetDefaults(ItemID.JestersArrow); // non-wooden arrow!
                player.inventory[54].stack = 20;
            }
            if (!RangedMagic3D.IsCustom3D(item))
                failures.Add($"Kept special {ItemID.Search.GetName(id)}: not recognized by IsCustom3D");
            bool fired = RangedMagic3D.TryUse(player, TerrariumSystem.Player, feet + new Vector3(0f, Player3D.EyeHeight, 0f), -Vector3.UnitZ, out _);
            if (!fired || !PoolUsed())
                failures.Add($"Kept special {ItemID.Search.GetName(id)}: custom 3D pool did not fire");
        }
    }

    // Group 2 audit proof: flasks/on-hit effects, melee speed/debuff blocks, Spectre/Nebula in 3D,
    // Daedalus Stormbow archery/Endless Quiver, explosive self-damage (depth-gated), and right-click alt-fire.
    public static void AuditGroup2()
    {
        Headless.Init();
        AuditGroup2Inner();
    }

    private static void AuditGroup2Inner()
    {
        Setup();
        var failures = new List<string>();
        void Check(bool ok, string what) { if (!ok) failures.Add(what); }
        bool prev3D = TerrariumSystem.Active3D;
        RangedChecks.Mode(true);
        try
        {
            // 1. Melee3D flasks (all 7 debuff flasks) + Frost Armor + Magma Stone + Beetle Might.
            var flasks = new (byte Enchant, int BuffId, string Name)[]
            {
                (1, BuffID.Venom, "Venom"),
                (2, BuffID.CursedInferno, "Cursed Flames"),
                (3, BuffID.OnFire, "Fire"),
                (4, BuffID.Midas, "Gold"),
                (5, BuffID.Ichor, "Ichor"),
                (6, BuffID.Confused, "Nanites"),
                (8, BuffID.Poisoned, "Poison"),
            };
            foreach (var f in flasks)
            {
                Player p = Setup();
                foreach (Projectile pr in Main.projectile) pr.active = false;
                for (int i = 0; i < Main.maxNPCs; i++) Main.npc[i] = new NPC { whoAmI = i };
                Enemy3D.Reset(); Melee3D.Reset(); Projectile3D.Reset();
                Vector3 feet = new(160.5f, -FloorY, World3D.HomeZ + 20.5f);
                TerrariumSystem.Player.Position = feet;
                TerrariumSystem.Player.Yaw = 0f; TerrariumSystem.Player.Pitch = 0f;
                TerrariumSystem.Player.SyncToTerraria(p);
                int idx = SpawnDummyNpc(10, feet + new Vector3(0f, 1.3f, -2.0f));
                NPC npc = Main.npc[idx];
                npc.buffImmune[f.BuffId] = false;
                var sword = new Item(); sword.SetDefaults(ItemID.CopperBroadsword);
                p.inventory[0] = sword; p.selectedItem = 0;
                p.meleeEnchant = f.Enchant;
                Vector3 eye = feet + new Vector3(0f, Player3D.EyeHeight, 0f);
                Melee3D.TryAttack(p, TerrariumSystem.Player, eye, -Vector3.UnitZ, out _);
                for (int t = 0; t < 20; t++) Melee3D.Update(1f / 60f, p, TerrariumSystem.Player);
                Check(npc.HasBuff(f.BuffId), $"Melee3D Flask of {f.Name}: did not apply buff {f.BuffId}");
            }

            {
                Player p = Setup();
                for (int i = 0; i < Main.maxNPCs; i++) Main.npc[i] = new NPC { whoAmI = i };
                Enemy3D.Reset(); Melee3D.Reset(); Projectile3D.Reset();
                Vector3 feet = new(160.5f, -FloorY, World3D.HomeZ + 20.5f);
                TerrariumSystem.Player.Position = feet;
                TerrariumSystem.Player.Yaw = 0f; TerrariumSystem.Player.Pitch = 0f;
                TerrariumSystem.Player.SyncToTerraria(p);
                int idx = SpawnDummyNpc(10, feet + new Vector3(0f, 1.3f, -2.0f));
                NPC npc = Main.npc[idx];
                npc.buffImmune[BuffID.Frostburn2] = false;
                npc.buffImmune[BuffID.OnFire3] = false;
                var sword = new Item(); sword.SetDefaults(ItemID.CopperBroadsword);
                p.inventory[0] = sword; p.selectedItem = 0;
                p.frostBurn = true;
                p.magmaStone = true;
                p.beetleOffense = true;
                p.beetleCounter = 0f;
                Vector3 eye = feet + new Vector3(0f, Player3D.EyeHeight, 0f);
                Melee3D.TryAttack(p, TerrariumSystem.Player, eye, -Vector3.UnitZ, out float baseCd);
                for (int t = 0; t < 20; t++) Melee3D.Update(1f / 60f, p, TerrariumSystem.Player);
                Check(npc.HasBuff(BuffID.Frostburn2), "Melee3D Frost Armor: did not apply Frostburn2");
                Check(npc.HasBuff(BuffID.OnFire3), "Melee3D Magma Stone: did not apply OnFire3");
                Check(p.beetleCounter > 0f, $"Melee3D Beetle Might: beetleCounter stayed {p.beetleCounter}");

                // 2. Melee3D attack speed scales cooldown, and Frozen/Webbed/Stoned/Cursed block attacks.
                p.GetAttackSpeed(DamageClass.Melee) += 1f; // +100% melee speed
                Melee3D.TryAttack(p, TerrariumSystem.Player, eye, -Vector3.UnitZ, out float fastCd);
                Check(fastCd < baseCd * 0.65f, $"Melee3D attack speed ignored: base={baseCd:0.###}s, +100%={fastCd:0.###}s");

                p.frozen = true;
                Check(!Melee3D.TryAttack(p, TerrariumSystem.Player, eye, -Vector3.UnitZ, out _), "Melee3D allowed attack while Frozen");
                p.frozen = false; p.cursed = true;
                Check(!Melee3D.TryAttack(p, TerrariumSystem.Player, eye, -Vector3.UnitZ, out _), "Melee3D allowed attack while Cursed");
                p.cursed = false;
            }

            // 3. Spectre Hood, Spectre Mask, and Nebula Armor on vanilla magic shot & Last Prism in 3D.
            {
                Player p = Setup();
                foreach (Projectile pr in Main.projectile) pr.active = false;
                for (int i = 0; i < Main.maxNPCs; i++) Main.npc[i] = new NPC { whoAmI = i };
                for (int i = 0; i < Main.maxItems; i++) Main.item[i] = new Item();
                Enemy3D.Reset(); Projectile3D.Reset(); RangedMagic3D.Reset(); Item3D.Reset();
                Vector3 feet = new(160.5f, -FloorY, World3D.HomeZ + 20.5f);
                TerrariumSystem.Player.Position = feet;
                TerrariumSystem.Player.Yaw = 0f; TerrariumSystem.Player.Pitch = 0f;
                TerrariumSystem.Player.SyncToTerraria(p);
                Vector3 enemyPos = feet + new Vector3(0f, 1.4f, -6f);
                SpawnDummyNpc(10, enemyPos);
                var wb = new Item(); wb.SetDefaults(ItemID.WaterBolt);
                p.inventory[0] = wb; p.selectedItem = 0;
                p.statMana = p.statManaMax = p.statManaMax2 = 400;
                p.statLife = 200; p.statLifeMax = p.statLifeMax2 = 400;
                p.ghostHeal = true; p.ghostHurt = true; p.lifeSteal = 80f; p.ghostDmg = 0f;
                p.setNebula = true; p.nebulaCD = 0;
                Vector3 eye = feet + new Vector3(0f, Player3D.EyeHeight, 0f);
                bool sawHeal = false, sawWrath = false, sawNebula = false;
                float orbZ = float.NaN;
                for (int shotIdx = 0; shotIdx < 12 && !(sawHeal && sawWrath && sawNebula); shotIdx++)
                {
                    p.nebulaCD = 0;
                    Main.npc[10].immune[0] = 0;
                    p.itemTime = 0; p.itemAnimation = 0;
                    p.controlUseItem = true; p.releaseUseItem = true;
                    Projectile3D.RunItemCheckIn3D(static pl => pl.ItemCheck(), p, eye, -Vector3.UnitZ);
                    for (int t = 0; t < 25; t++)
                    {
                        for (int i = 0; i < Main.maxProjectiles; i++)
                        {
                            Projectile pr = Main.projectile[i];
                            if (!pr.active) continue;
                            if (pr.type == ProjectileID.SpiritHeal && !sawHeal) { sawHeal = true; orbZ = Projectile3D.GetZ(pr); }
                            if (pr.type == ProjectileID.SpectreWrath) sawWrath = true;
                            pr.Update(i);
                        }
                        for (int i = 0; i < Main.maxItems; i++)
                            if (Main.item[i].active && Main.item[i].type is ItemID.NebulaPickup1 or ItemID.NebulaPickup2 or ItemID.NebulaPickup3)
                                sawNebula = true;
                    }
                }
                Check(sawHeal, "Spectre Hood: no SpiritHeal orb spawned on magic hit in 3D");
                Check(!float.IsNaN(orbZ) && MathF.Abs(orbZ - enemyPos.Z) < 2.5f, $"Spectre Hood orb spawned at wrong Z={orbZ:0.#} (enemy Z={enemyPos.Z:0.#})");
                Check(sawWrath, "Spectre Mask: no SpectreWrath orb spawned on magic hit in 3D");
                Check(sawNebula, "Nebula Armor: no Nebula booster spawned across 12 magic hits in 3D");

                // Last Prism custom 3D channeling also triggers Spectre Hood + Nebula boosters.
                foreach (Projectile pr in Main.projectile) pr.active = false;
                for (int i = 0; i < Main.maxItems; i++) Main.item[i] = new Item();
                Projectile3D.Reset(); RangedMagic3D.Reset();
                var prism = new Item(); prism.SetDefaults(ItemID.LastPrism);
                p.inventory[0] = prism; p.selectedItem = 0;
                p.statMana = 400; p.lifeSteal = 80f; p.ghostDmg = 0f; p.nebulaCD = 0;
                bool prismHeal = false, prismNebula = false;
                for (int t = 0; t < 100 && !(prismHeal && prismNebula); t++)
                {
                    p.nebulaCD = 0;
                    RangedMagic3D.UpdateChanneling(1f / 60f, p, TerrariumSystem.Player, eye, -Vector3.UnitZ, true);
                    for (int i = 0; i < Main.maxProjectiles; i++)
                        if (Main.projectile[i].active && Main.projectile[i].type == ProjectileID.SpiritHeal) prismHeal = true;
                    for (int i = 0; i < Main.maxItems; i++)
                        if (Main.item[i].active && Main.item[i].type is ItemID.NebulaPickup1 or ItemID.NebulaPickup2 or ItemID.NebulaPickup3) prismNebula = true;
                }
                RangedMagic3D.UpdateChanneling(1f / 60f, p, TerrariumSystem.Player, eye, -Vector3.UnitZ, false);
                // Held at rest with a big mana pool, it empties the pool as in 2D and stops.
                p.manaFlower = false;
                p.statManaMax = p.statManaMax2 = p.statMana = 400;
                p.velocity = Vector2.Zero;
                int fired = 0;
                for (int t = 0; t < 600; t++)
                {
                    p.maxRegenDelay = ((1f - p.statMana / (float)p.statManaMax2) * 240f + 45f) * 0.7f; // Player.Update
                    RangedMagic3D.UpdateChanneling(1f / 60f, p, TerrariumSystem.Player, eye, -Vector3.UnitZ, true);
                    if (!SandboxHooks.LastPrismActive) break;
                    fired++;
                    p.UpdateManaRegen();
                }
                RangedMagic3D.UpdateChanneling(1f / 60f, p, TerrariumSystem.Player, eye, -Vector3.UnitZ, false);
                Check(fired is > 200 and < 330, $"Last Prism: 400 mana lasted {fired} ticks, about 240 to 290 in 2D");
                Check(prismHeal, "Last Prism: Spectre Hood did not trigger");
                Check(prismNebula, "Last Prism: Nebula Armor boosters did not spawn");
            }

            // 4. Daedalus Stormbow accepts Endless Quiver, applies Frost Armor, and respects archery damage boost.
            {
                Player p = Setup();
                for (int i = 0; i < Main.maxNPCs; i++) Main.npc[i] = new NPC { whoAmI = i };
                Enemy3D.Reset(); RangedMagic3D.Reset();
                Vector3 feet = new(160.5f, -FloorY, World3D.HomeZ + 20.5f);
                TerrariumSystem.Player.Position = feet;
                TerrariumSystem.Player.Yaw = 0f; TerrariumSystem.Player.Pitch = 0f;
                TerrariumSystem.Player.SyncToTerraria(p);
                var bow = new Item(); bow.SetDefaults(ItemID.DaedalusStormbow);
                p.inventory[0] = bow; p.selectedItem = 0;
                p.inventory[54].SetDefaults(ItemID.EndlessQuiver); p.inventory[54].stack = 1;
                p.frostBurn = true;
                Vector3 eye = feet + new Vector3(0f, Player3D.EyeHeight, 0f);
                bool fired = RangedMagic3D.TryUse(p, TerrariumSystem.Player, eye, -Vector3.UnitZ, out _);
                Check(fired && PoolUsed() && p.inventory[54].stack == 1, "Daedalus Stormbow: Endless Quiver failed or was consumed");
            }

            // 5. Self-damage from own explosives (RangedMagic3D Dynamite + vanilla Rocket Launcher), gated by 3D depth.
            {
                Player p = Setup();
                foreach (Projectile pr in Main.projectile) pr.active = false;
                Enemy3D.Reset(); Projectile3D.Reset(); RangedMagic3D.Reset();
                Vector3 feet = new(160.5f, -FloorY, World3D.HomeZ + 20.5f);
                TerrariumSystem.Player.Position = feet;
                TerrariumSystem.Player.Yaw = 0f; TerrariumSystem.Player.Pitch = -MathF.PI * 0.45f; // straight down at feet
                TerrariumSystem.Player.SyncToTerraria(p);
                p.statLife = p.statLifeMax = p.statLifeMax2 = 400;
                p.immune = false; p.immuneTime = 0;
                var dyn = new Item(); dyn.SetDefaults(ItemID.Dynamite); dyn.stack = 5;
                p.inventory[0] = dyn; p.selectedItem = 0;
                RangedMagic3D.TryUse(p, TerrariumSystem.Player, feet + new Vector3(0f, Player3D.EyeHeight, 0f), -Vector3.UnitY, out _);
                for (int t = 0; t < 270; t++) RangedMagic3D.Update(1f / 60f, p, TerrariumSystem.Player);
                Check(p.statLife < 400, $"Own Dynamite dealt 0 self-damage (life={p.statLife}/400)");

                // Own Dynamite far away in Z (player walks 14 layers back after throwing) deals 0 self-damage.
                p.statLife = 400; p.immune = false; p.immuneTime = 0;
                RangedMagic3D.Reset();
                RangedMagic3D.TryUse(p, TerrariumSystem.Player, feet + new Vector3(0f, Player3D.EyeHeight, 0f), -Vector3.UnitY, out _);
                TerrariumSystem.Player.Position = feet + new Vector3(0f, 0f, 14f);
                TerrariumSystem.Player.SyncToTerraria(p);
                for (int t = 0; t < 270; t++) RangedMagic3D.Update(1f / 60f, p, TerrariumSystem.Player);
                Check(p.statLife == 400, $"Own Dynamite 14 layers away dealt self-damage (life={p.statLife}/400)");

                // Vanilla Rocket I exploding on wall right next to player hurts player; 14 layers deeper does not.
                p.statLife = 400; p.immune = false; p.immuneTime = 0;
                TerrariumSystem.Player.Position = feet;
                TerrariumSystem.Player.Yaw = 0f; TerrariumSystem.Player.Pitch = 0f;
                TerrariumSystem.Player.SyncToTerraria(p);
                int nearWallZ = (int)MathF.Floor(feet.Z - 2f);
                for (int dx = -1; dx <= 1; dx++)
                    for (int dy = 0; dy < 4; dy++)
                        World3D.PlaceBlock(160 + dx, FloorY - 1 - dy, nearWallZ, TileID.Stone);
                var rl = new Item(); rl.SetDefaults(ItemID.RocketLauncher);
                p.inventory[0] = rl; p.selectedItem = 0;
                p.inventory[54].SetDefaults(ItemID.RocketI); p.inventory[54].stack = 10;
                p.controlUseItem = true; p.releaseUseItem = true;
                Projectile3D.RunItemCheckIn3D(static pl => pl.ItemCheck(), p, feet + new Vector3(0f, Player3D.EyeHeight, 0f), -Vector3.UnitZ);
                for (int t = 0; t < 25; t++)
                    for (int i = 0; i < Main.maxProjectiles; i++)
                        if (Main.projectile[i].active) Main.projectile[i].Update(i);
                Check(p.statLife < 400, $"Own vanilla Rocket I at close range dealt 0 self-damage (life={p.statLife}/400)");

                // Now fire Rocket I into a wall 14 layers deep (same X/Y as player!) -> must NOT hurt player.
                p.statLife = 400; p.immune = false; p.immuneTime = 0;
                for (int dx = -1; dx <= 1; dx++)
                    for (int dy = 0; dy < 4; dy++)
                        World3D.MineBlock(160 + dx, FloorY - 1 - dy, nearWallZ);
                int farWallZ = (int)MathF.Floor(feet.Z - 14f);
                for (int dx = -1; dx <= 1; dx++)
                    for (int dy = 0; dy < 4; dy++)
                        World3D.PlaceBlock(160 + dx, FloorY - 1 - dy, farWallZ, TileID.Stone);
                p.itemTime = 0; p.itemAnimation = 0; p.controlUseItem = true; p.releaseUseItem = true;
                Projectile3D.RunItemCheckIn3D(static pl => pl.ItemCheck(), p, feet + new Vector3(0f, Player3D.EyeHeight, 0f), -Vector3.UnitZ);
                for (int t = 0; t < 45; t++)
                    for (int i = 0; i < Main.maxProjectiles; i++)
                        if (Main.projectile[i].active) Main.projectile[i].Update(i);
                Check(p.statLife == 400, $"Own vanilla Rocket I 14 layers deeper dealt self-damage through X/Y overlap (life={p.statLife}/400)");
            }

            // 6. Right-click alt-fire in 3D: Tome of Infinite Wisdom tornado, Sky Dragon's Fury alt orb, and minion focus target in -Z.
            {
                Player p = Setup();
                foreach (Projectile pr in Main.projectile) pr.active = false;
                for (int i = 0; i < Main.maxNPCs; i++) Main.npc[i] = new NPC { whoAmI = i };
                Enemy3D.Reset(); Projectile3D.Reset();
                Vector3 feet = new(160.5f, -FloorY, World3D.HomeZ + 20.5f);
                TerrariumSystem.Player.Position = feet;
                TerrariumSystem.Player.Yaw = 0f; TerrariumSystem.Player.Pitch = 0f;
                TerrariumSystem.Player.SyncToTerraria(p);
                Vector3 eye = feet + new Vector3(0f, Player3D.EyeHeight, 0f);

                // Tome of Infinite Wisdom alt-fire -> ProjectileID.BookStaffStorm (704) flying into -Z.
                var tome = new Item(); tome.SetDefaults(ItemID.BookStaff);
                p.inventory[0] = tome; p.selectedItem = 0;
                p.statMana = p.statManaMax = p.statManaMax2 = 400;
                p.altFunctionUse = 1; p.controlUseItem = true; p.releaseUseItem = true;
                Projectile3D.RunItemCheckIn3D(static pl => pl.ItemCheck(), p, eye, -Vector3.UnitZ);
                Projectile storm = null;
                for (int i = 0; i < Main.maxProjectiles; i++)
                    if (Main.projectile[i].active && Main.projectile[i].type == 704) { storm = Main.projectile[i]; break; }
                Check(storm != null && Projectile3D.GetVz(storm) < -1f, $"Tome of Infinite Wisdom alt-fire failed (storm={storm != null}, vz={(storm != null ? Projectile3D.GetVz(storm) : 0f):0.##})");

                // Minion staff right-click locks MinionAttackTargetNPC onto an enemy in -Z depth.
                foreach (Projectile pr in Main.projectile) pr.active = false;
                int targetIdx = SpawnDummyNpc(12, feet + new Vector3(0f, 1.5f, -10f));
                var staff = new Item(); staff.SetDefaults(ItemID.ImpStaff);
                p.inventory[0] = staff; p.selectedItem = 0;
                p.MinionAttackTargetNPC = -1;
                p.itemTime = 0; p.itemAnimation = 0;
                p.altFunctionUse = 1; p.controlUseItem = true; p.releaseUseItem = true;
                Projectile3D.RunItemCheckIn3D(static pl => pl.ItemCheck(), p, eye, -Vector3.UnitZ);
                Check(p.MinionAttackTargetNPC == targetIdx, $"Minion staff right-click did not lock 3D target {targetIdx} (got {p.MinionAttackTargetNPC})");
            }
        }
        finally
        {
            RangedChecks.Mode(prev3D);
            foreach (Projectile p in Main.projectile) p.active = false;
            for (int i = 0; i < Main.maxNPCs; i++) Main.npc[i] = new NPC { whoAmI = i };
            Enemy3D.Reset();
            RangedMagic3D.Reset();
        }
        Checks.Assert(failures.Count == 0, string.Join("\n  ", failures));
    }

    // Group 9 audit proof:
    // (1) 7 minions (p.friendly=false), 3 light pets (projPet=false), and Chlorophyte Leaf Crystal follow in depth.
    // (2) Whips, sentry shots, Bug Net, Inferno Potion, and GrabItems require 3D depth overlap (blocked 20 layers away).
    public static void AuditGroup9()
    {
        Headless.Init();
        AuditGroup9Inner();
    }

    private static void AuditGroup9Inner()
    {
        Setup();
        var failures = new List<string>();
        void Check(bool ok, string what) { if (!ok) failures.Add(what); }
        bool prev3D = TerrariumSystem.Active3D;
        RangedChecks.Mode(true);
        try
        {
            float homeZ = World3D.HomeZ + 0.5f;
            float farZ = World3D.HomeZ + 20.5f;

            // 1. All 7 previously-stuck minions + 3 light pets + Chlorophyte Leaf Crystal follow player from homeZ to farZ.
            var followers = new (int ProjId, string Name, Action<Player> KeepAlive)[]
            {
                (ProjectileID.BabySlime, "Slime Minion", pl => pl.slime = true),
                (ProjectileID.FlyingImp, "Imp Minion", pl => pl.impMinion = true),
                (ProjectileID.Hornet, "Hornet Minion", pl => pl.hornetMinion = true),
                (ProjectileID.VenomSpider, "Spider Minion", pl => pl.spiderMinion = true),
                (ProjectileID.OneEyedPirate, "Pirate Minion", pl => pl.pirateMinion = true),
                (ProjectileID.Pygmy, "Pygmy Minion", pl => pl.pygmy = true),
                (ProjectileID.Raven, "Raven Minion", pl => pl.raven = true),
                (ProjectileID.ShadowOrb, "Shadow Orb", pl => pl.lightOrb = true),
                (ProjectileID.CrimsonHeart, "Crimson Heart", pl => pl.crimsonHeart = true),
                (ProjectileID.SuspiciousTentacle, "Suspicious Looking Tentacle", pl => pl.suspiciouslookingTentacle = true),
                (ProjectileID.CrystalLeaf, "Chlorophyte Leaf Crystal", pl => pl.crystalLeaf = true),
            };
            foreach (var f in followers)
            {
                Player p = Setup();
                foreach (Projectile pr in Main.projectile) pr.active = false;
                for (int i = 0; i < Main.maxNPCs; i++) Main.npc[i] = new NPC { whoAmI = i };
                Enemy3D.Reset(); Projectile3D.Reset();
                TerrariumSystem.Player.Position = new Vector3(160.5f, -FloorY, homeZ);
                TerrariumSystem.Player.SyncToTerraria(p);
                p.maxMinions = 3;
                f.KeepAlive(p);
                int slot = Projectile.NewProjectile(p.GetSource_FromThis(), p.Center.X, p.Center.Y - 24f, 0f, 0f, f.ProjId, 20, 1f, p.whoAmI);
                Projectile prj = Main.projectile[slot];
                TerrariumSystem.Player.Position = new Vector3(160.5f, -FloorY, farZ);
                TerrariumSystem.Player.SyncToTerraria(p);
                for (int t = 0; t < 300 && prj.active; t++)
                {
                    f.KeepAlive(p);
                    p.numMinions = 0; p.slotsMinions = 0f;
                    prj.timeLeft = Math.Max(prj.timeLeft, 60);
                    prj.Update(slot);
                }
                float endZ = Projectile3D.GetZ(prj);
                Check(prj.active && MathF.Abs(endZ - farZ) < 6f, $"{f.Name} ({f.ProjId}): stuck at Z={endZ:0.#} (player moved {homeZ:0.#} -> {farZ:0.#})");
            }

            // 2. Cross-depth isolation: player at farZ (HomeZ+20.5), enemy/bunny/gel at homeZ (HomeZ+0.5) with stone wall at HomeZ+10.
            {
                Player p = Setup();
                foreach (Projectile pr in Main.projectile) pr.active = false;
                for (int i = 0; i < Main.maxNPCs; i++) Main.npc[i] = new NPC { whoAmI = i };
                for (int i = 0; i < Main.maxItems; i++) Main.item[i] = new Item();
                Enemy3D.Reset(); Projectile3D.Reset(); Item3D.Reset();

                int wallZ = World3D.HomeZ + 10;
                for (int dx = -3; dx <= 3; dx++)
                    for (int dy = 0; dy < 5; dy++)
                        World3D.PlaceBlock(160 + dx, FloorY - 1 - dy, wallZ, TileID.Stone);

                Vector3 playerFeet = new(160.5f, -FloorY, farZ);
                TerrariumSystem.Player.Position = playerFeet;
                TerrariumSystem.Player.Yaw = 0f; TerrariumSystem.Player.Pitch = 0f;
                TerrariumSystem.Player.SyncToTerraria(p);
                p.whipRangeMultiplier = 1f;
                p.maxTurrets = 3;

                // 2a. Whip at farZ must NOT hit enemy at homeZ (20 layers away).
                int zombieIdx = SpawnDummyNpc(10, new Vector3(160.5f, -FloorY + 1.4f, homeZ));
                NPC zombie = Main.npc[zombieIdx];
                int life0 = zombie.life;
                var whip = new Item(); whip.SetDefaults(ItemID.ThornWhip);
                p.inventory[0] = whip; p.selectedItem = 0; ContentSamples.ItemsByType[whip.type] = whip;
                p.controlUseItem = true; p.releaseUseItem = true;
                Projectile3D.RunItemCheckIn3D(static pl => pl.ItemCheck(), p, playerFeet + new Vector3(0f, Player3D.EyeHeight, 0f), -Vector3.UnitZ);
                for (int t = 0; t < 35; t++)
                    for (int i = 0; i < Main.maxProjectiles; i++)
                        if (Main.projectile[i].active) Main.projectile[i].Update(i);
                Check(zombie.life == life0, $"Whip hit enemy 20 layers away through wall ({life0} -> {zombie.life})");

                // 2b. Sentry shot (Houndius Shootius) at farZ must NOT hit enemy at homeZ through wall.
                foreach (Projectile pr in Main.projectile) pr.active = false;
                var sentry = new Item(); sentry.SetDefaults(ItemID.HoundiusShootius);
                p.inventory[0] = sentry; p.selectedItem = 0; p.statMana = p.statManaMax = p.statManaMax2 = 400;
                p.itemTime = 0; p.itemAnimation = 0; p.controlUseItem = true; p.releaseUseItem = true;
                Projectile3D.RunItemCheckIn3D(static pl => pl.ItemCheck(), p, playerFeet + new Vector3(0f, Player3D.EyeHeight, 0f), -Vector3.UnitZ);
                for (int t = 0; t < 90; t++)
                    for (int i = 0; i < Main.maxProjectiles; i++)
                        if (Main.projectile[i].active) Main.projectile[i].Update(i);
                Check(zombie.life == life0, $"Houndius Shootius hit enemy 20 layers away through wall ({life0} -> {zombie.life})");

                // 2c. Inferno Potion at farZ must NOT hurt enemy at homeZ (20 layers away), MUST hurt enemy at farZ.
                int nearZombieIdx = SpawnDummyNpc(11, new Vector3(160.5f, -FloorY + 1.4f, farZ - 3f));
                NPC nearZombie = Main.npc[nearZombieIdx];
                zombie.damage = 14; nearZombie.damage = 14;
                zombie.buffImmune[BuffID.OnFire3] = false; nearZombie.buffImmune[BuffID.OnFire3] = false;
                int nearLife0 = nearZombie.life;
                p.buffType[0] = BuffID.Inferno; p.buffTime[0] = 600;
                p.infernoCounter = 0;
                p.UpdateBuffs(0);
                Check(zombie.life == life0 && !zombie.HasBuff(BuffID.OnFire3), $"Inferno Potion hit enemy 20 layers away ({life0} -> {zombie.life}, buff={zombie.HasBuff(BuffID.OnFire3)})");
                Check(nearZombie.life < nearLife0 || nearZombie.HasBuff(BuffID.OnFire3), "Inferno Potion failed to hit nearby enemy at same depth");
                p.buffType[0] = 0; p.buffTime[0] = 0;

                // 2d. Bug Net at farZ must NOT catch bunny at homeZ (20 layers away), MUST catch bunny at farZ.
                var farBunny = new NPC { whoAmI = 12 }; farBunny.SetDefaults(NPCID.Bunny);
                farBunny.active = true; farBunny.Center = new Vector2(160.5f * 16f, (FloorY - 1) * 16f);
                Main.npc[12] = farBunny;
                var statesField = typeof(Enemy3D).GetField("States", Any);
                var states = (Array)statesField.GetValue(null);
                void SetNpcZ(int slot, float z)
                {
                    object st = states.GetValue(slot);
                    Type stType = st.GetType();
                    stType.GetField("Active").SetValue(st, true);
                    stType.GetField("Pos").SetValue(st, new Vector3(160.5f, -FloorY, z));
                    states.SetValue(st, slot);
                }
                SetNpcZ(12, homeZ);
                var net = new Item(); net.SetDefaults(ItemID.BugNet);
                p.inventory[0] = net; p.selectedItem = 0;
                Rectangle swingRect = new((int)farBunny.position.X - 16, (int)farBunny.position.Y - 16, 64, 64);
                NPC.CheckCatchNPC(farBunny, swingRect, net, p, false);
                Check(farBunny.active, "Bug Net caught a Bunny 20 layers away through a wall");

                var nearBunny = new NPC { whoAmI = 13 }; nearBunny.SetDefaults(NPCID.Bunny);
                nearBunny.active = true; nearBunny.Center = new Vector2(160.5f * 16f, (FloorY - 1) * 16f);
                Main.npc[13] = nearBunny;
                SetNpcZ(13, farZ - 1.5f);
                NPC.CheckCatchNPC(nearBunny, swingRect, net, p, false);
                Check(!nearBunny.active, "Bug Net failed to catch a Bunny 1.5 tiles away in depth");

                // 2e. GrabItems at farZ must NOT pick up Gel at homeZ (20 layers away), MUST pick up Gel at farZ.
                Item farGel = Main.item[0];
                farGel.SetDefaults(ItemID.Gel);
                farGel.active = true; farGel.whoAmI = 0; farGel.stack = 5;
                farGel.position = p.Center; farGel.noGrabDelay = 0; farGel.playerIndexTheItemIsReservedFor = 0;
                Item nearGel = Main.item[1];
                nearGel.SetDefaults(ItemID.Gel);
                nearGel.active = true; nearGel.whoAmI = 1; nearGel.stack = 3;
                nearGel.position = p.Center; nearGel.noGrabDelay = 0; nearGel.playerIndexTheItemIsReservedFor = 0;
                var zArr = (float[])typeof(Item3D).GetField("_z", Any).GetValue(null);
                var trArr = (bool[])typeof(Item3D).GetField("_tracked", Any).GetValue(null);
                zArr[0] = homeZ; trArr[0] = true;
                zArr[1] = farZ; trArr[1] = true;
                typeof(Player).GetMethod("GrabItems", Any).Invoke(p, new object[] { 0 });
                Check(Main.item[0].active, "GrabItems picked up Gel 20 layers away through a wall");
                Check(!Main.item[1].active, "GrabItems failed to pick up Gel at player's own 3D depth");
            }
        }
        finally
        {
            RangedChecks.Mode(prev3D);
            foreach (Projectile p in Main.projectile) p.active = false;
            for (int i = 0; i < Main.maxNPCs; i++) Main.npc[i] = new NPC { whoAmI = i };
            for (int i = 0; i < Main.maxItems; i++) Main.item[i] = new Item();
            Enemy3D.Reset();
            Item3D.Reset();
        }
        Checks.Assert(failures.Count == 0, string.Join("\n  ", failures));
    }

    // Group 8 aimed-item audit proof:
    // Tile-targeting tools (Paintbrush, Red Wrench, Water Bucket, Staff of Regrowth) hit the exact
    // 3D crosshair block (including to the -X left, never the hidden 2D cursor or mirrored +X),
    // and projectile tools (Clentaminator, Fishing Rod, Portal Gun, Ice Rod, Rope Coil) aim along 3D crosshair.
    public static void AuditGroup8()
    {
        Headless.Init();
        AuditGroup8Inner();
    }

    private static void AuditGroup8Inner()
    {
        Setup();
        var failures = new List<string>();
        void Check(bool ok, string what) { if (!ok) failures.Add(what); }
        bool prev3D = TerrariumSystem.Active3D;
        RangedChecks.Mode(true);
        try
        {
            // Place a stone block and a dirt block to the player's LEFT (-X, 2 tiles away) on HomeZ,
            // while leaving the hidden 2D cursor pinned to +X (Main.mouseX = 1400).
            Player p = Setup();
            int targetTx = 158;
            int targetTy = FloorY - 2;
            int home = World3D.Home(targetTx, targetTy);
            Vector3 feet = new(160.5f, -FloorY, home + 0.5f);
            TerrariumSystem.Player.Position = feet;
            TerrariumSystem.Player.Yaw = MathF.PI * 0.5f; // facing -X (left)
            TerrariumSystem.Player.Pitch = 0f;
            TerrariumSystem.Player.SyncToTerraria(p);
            Main.screenPosition = p.Center - new Vector2(960, 540);
            Main.mouseX = 1400; // hidden 2D cursor far to +X: must NOT be used
            Main.mouseY = 540;
            Vector3 eye = feet + new Vector3(0f, Player3D.EyeHeight, 0f);
            Vector3 targetCenter = new(targetTx + 0.5f, -(targetTy + 0.5f), home + 0.5f);
            Vector3 aimLeft = Vector3.Normalize(targetCenter - eye);

            // 1. Paintbrush aims at 3D crosshair block (-X, tx=158) and paints it Red, not +X.
            World3D.PlaceBlock(targetTx, targetTy, home, TileID.Stone);
            Tile targetTile = Main.tile[targetTx, targetTy];
            targetTile.HasTile = true;
            targetTile.TileType = TileID.Stone;
            targetTile.TileColor = PaintID.None;
            World3D.PlaceBlock(163, targetTy, home, TileID.Stone); // decoy on mirrored +X
            Tile decoyTile = Main.tile[163, targetTy];
            decoyTile.HasTile = true;
            decoyTile.TileType = TileID.Stone;
            decoyTile.TileColor = PaintID.None;

            var brush = new Item(); brush.SetDefaults(ItemID.Paintbrush);
            var paint = new Item(); paint.SetDefaults(ItemID.RedPaint); paint.stack = 20;
            p.inventory[0] = brush; p.inventory[1] = paint; p.selectedItem = 0;
            p.controlUseItem = true; p.releaseUseItem = true;
            Projectile3D.RunItemCheckIn3D(static pl => pl.ItemCheck(), p, eye, aimLeft);
            Check(Main.tile[targetTx, targetTy].TileColor == PaintID.RedPaint,
                $"Paintbrush did not paint 3D crosshair block ({targetTx},{targetTy}): color={Main.tile[targetTx, targetTy].TileColor}, decoy(163)={Main.tile[163, targetTy].TileColor}");
            Check(Main.tile[163, targetTy].TileColor == PaintID.None, "Paintbrush painted mirrored +X decoy instead of -X crosshair block");

            // 2. Red Wrench places red wire on the 3D crosshair block (-X, tx=158), not mirrored +X.
            targetTile.RedWire = false;
            decoyTile.RedWire = false;
            var wrench = new Item(); wrench.SetDefaults(ItemID.Wrench);
            var wire = new Item(); wire.SetDefaults(ItemID.Wire); wire.stack = 20;
            p.inventory[0] = wrench; p.inventory[1] = wire; p.selectedItem = 0;
            p.itemTime = 0; p.itemAnimation = 0; p.controlUseItem = true; p.releaseUseItem = true;
            Projectile3D.RunItemCheckIn3D(static pl => pl.ItemCheck(), p, eye, aimLeft);
            Check(Main.tile[targetTx, targetTy].RedWire, $"Red Wrench did not wire 3D crosshair block ({targetTx},{targetTy})");
            Check(!Main.tile[163, targetTy].RedWire, "Red Wrench wired mirrored +X decoy instead of -X crosshair block");

            // 3. Water Bucket pours water at the empty tile adjacent to the aimed block (159, targetTy), not +X.
            Tile placeTile = Main.tile[159, targetTy];
            placeTile.HasTile = false;
            placeTile.LiquidAmount = 0;
            Tile wrongLiquid = Main.tile[162, targetTy];
            wrongLiquid.LiquidAmount = 0;
            var bucket = new Item(); bucket.SetDefaults(ItemID.WaterBucket); bucket.stack = 5;
            p.inventory[0] = bucket; p.inventory[1] = new Item(); p.selectedItem = 0;
            p.itemTime = 0; p.itemAnimation = 0; p.controlUseItem = true; p.releaseUseItem = true;
            Projectile3D.RunItemCheckIn3D(static pl => pl.ItemCheck(), p, eye, aimLeft);
            Check(Main.tile[159, targetTy].LiquidAmount > 0, $"Water Bucket did not pour water at 3D crosshair place tile (159,{targetTy})");
            Check(Main.tile[162, targetTy].LiquidAmount == 0, "Water Bucket poured water on wrong +X side");
            placeTile.LiquidAmount = 0;

            // 4. Staff of Regrowth is NOT exclusively suppressed by Melee3D and plants grass on aimed Dirt (-X, tx=158).
            var regrowth = new Item(); regrowth.SetDefaults(ItemID.StaffofRegrowth);
            Check(!Melee3D.HandlesExclusively(regrowth), "Staff of Regrowth is still exclusively suppressed by Melee3D");
            targetTile.HasTile = true;
            targetTile.TileType = TileID.Dirt;
            Tile aboveTarget = Main.tile[targetTx, targetTy - 1];
            aboveTarget.HasTile = false;
            p.inventory[0] = regrowth; p.selectedItem = 0;
            p.itemTime = 0; p.itemAnimation = 0; p.controlUseItem = true; p.releaseUseItem = true;
            Projectile3D.RunItemCheckIn3D(static pl => pl.ItemCheck(), p, eye, aimLeft);
            Check(Main.tile[targetTx, targetTy].TileType == TileID.Grass,
                $"Staff of Regrowth did not plant grass on 3D crosshair dirt ({targetTx},{targetTy}): type={Main.tile[targetTx, targetTy].TileType}");

            // 5. Projectile utility tools aim along 3D crosshair (-Z depth): Clentaminator, Portal Gun, Ice Rod, Rope Coil, Fishing Rod.
            var projTools = new (int ItemId, int AmmoId, string Name, bool CheckZ)[]
            {
                (ItemID.Clentaminator, ItemID.GreenSolution, "Clentaminator", true),
                (ItemID.PortalGun, 0, "Portal Gun", true),
                (ItemID.IceRod, 0, "Ice Rod", true),
                (ItemID.RopeCoil, 0, "Rope Coil", true),
                (ItemID.WoodFishingPole, ItemID.ApprenticeBait, "Fishing Rod", false),
            };
            foreach (var tool in projTools)
            {
                foreach (Projectile pr in Main.projectile) pr.active = false;
                Projectile3D.Reset();
                Vector3 zFeet = new(160.5f, -FloorY, World3D.HomeZ + 20.5f);
                TerrariumSystem.Player.Position = zFeet;
                TerrariumSystem.Player.Yaw = tool.CheckZ ? 0f : MathF.PI * 0.5f; // -Z for 3D tools, -X for bobber
                TerrariumSystem.Player.Pitch = 0f;
                TerrariumSystem.Player.SyncToTerraria(p);
                Main.screenPosition = p.Center - new Vector2(960, 540);
                Main.mouseX = 1400; // hidden 2D cursor off to +X
                Main.mouseY = 540;
                var it = new Item(); it.SetDefaults(tool.ItemId);
                if (it.consumable) it.stack = 5;
                p.inventory[0] = it; p.selectedItem = 0;
                p.inventory[54] = new Item();
                if (tool.AmmoId > 0) { p.inventory[54].SetDefaults(tool.AmmoId); p.inventory[54].stack = 50; }
                p.statMana = p.statManaMax = p.statManaMax2 = 400;
                p.itemTime = 0; p.itemAnimation = 0; p.controlUseItem = true; p.releaseUseItem = true;
                Vector3 aimDir = tool.CheckZ ? -Vector3.UnitZ : -Vector3.UnitX;
                Projectile3D.RunItemCheckIn3D(static pl => pl.ItemCheck(), p, zFeet + new Vector3(0f, Player3D.EyeHeight, 0f), aimDir);
                Projectile shot = null;
                for (int i = 0; i < Main.maxProjectiles; i++)
                    if (Main.projectile[i].active) { shot = Main.projectile[i]; break; }
                Check(shot != null, $"{tool.Name}: no projectile spawned");
                if (shot != null)
                {
                    if (tool.CheckZ)
                        Check(Projectile3D.GetVz(shot) < -0.5f, $"{tool.Name}: did not shoot into -Z depth (vz={Projectile3D.GetVz(shot):0.##}, vx={shot.velocity.X:0.##})");
                    else
                        Check(shot.velocity.X < -0.5f, $"{tool.Name}: aimed at hidden +X cursor instead of -X 3D crosshair (vx={shot.velocity.X:0.##})");
                }
            }
        }
        finally
        {
            RangedChecks.Mode(prev3D);
            foreach (Projectile p in Main.projectile) p.active = false;
            Enemy3D.Reset();
        }
        Checks.Assert(failures.Count == 0, string.Join("\n  ", failures));
    }

    // A shot whose AI strikes on its own (the Rainbow Crystal's burst) hits at its real
    // place in depth, and the enemy it strikes is at its real place too, where its loot falls.
    public static void StrikeFromAI()
    {
        Headless.Init();
        Player player = Setup();
        bool prev3D = TerrariumSystem.Active3D;
        RangedChecks.Mode(true);
        float struckAt = float.NaN;
        using var spy = new Hook(typeof(NPC).GetMethod("StrikeNPC", new[] { typeof(NPC.HitInfo), typeof(bool), typeof(bool) }),
            new Func<Func<NPC, NPC.HitInfo, bool, bool, int>, NPC, NPC.HitInfo, bool, bool, int>((orig, n, hit, net, quiet) =>
            {
                struckAt = n.Center.X;
                return orig(n, hit, net, quiet);
            }));
        try
        {
            foreach (Projectile p in Main.projectile) p.active = false;
            for (int i = 0; i < Main.maxNPCs; i++) Main.npc[i] = new NPC { whoAmI = i };
            Enemy3D.Reset();
            Projectile3D.Reset();
            Vector3 burst = new(160.5f, -FloorY + 6f, World3D.HomeZ + 10.5f);
            NPC near = Main.npc[SpawnDummyNpc(10, burst + new Vector3(0.3f, 0f, -1f))];
            NPC far = Main.npc[SpawnDummyNpc(11, burst + new Vector3(0f, 0f, -12f))];
            float realX = near.Center.X;
            int slot = Projectile.NewProjectile(player.GetSource_FromThis(), burst.X * 16f, -burst.Y * 16f, 0f, 0f,
                ProjectileID.RainbowCrystalExplosion, 50, 1f, player.whoAmI);
            Projectile3D.SetPlayerOrbDepth(slot, burst.Z);
            Main.projectile[slot].localAI[1] = 29f;
            Main.projectile[slot].Update(slot);
            Checks.Assert(near.life < near.lifeMax, "the burst missed the enemy next to it in depth");
            Checks.Assert(far.life == far.lifeMax, "the burst hit an enemy 12 layers away");
            Checks.Assert(MathF.Abs(struckAt - realX) < 1f, $"struck at X {struckAt:0.#}, the enemy stands at {realX:0.#}");
        }
        finally
        {
            RangedChecks.Mode(prev3D);
            foreach (Projectile p in Main.projectile) p.active = false;
            for (int i = 0; i < Main.maxNPCs; i++) Main.npc[i] = new NPC { whoAmI = i };
            Enemy3D.Reset();
        }
    }

    private static int SpawnDummyNpc(int slot, Vector3 center)
    {
        var npc = new NPC { whoAmI = slot };
        npc.SetDefaults(NPCID.BlueSlime);
        npc.active = true;
        npc.life = npc.lifeMax = 5000;
        npc.defense = 0;
        npc.width = 32;
        npc.height = 32;
        npc.Center = new Vector2(center.X * 16f, -center.Y * 16f);
        Main.npc[slot] = npc;
        // Register 3D depth in Enemy3D via SpawnStamped-style state placement.
        var statesField = typeof(Enemy3D).GetField("States", Any);
        var states = (Array)statesField.GetValue(null);
        object st = states.GetValue(slot);
        Type stType = st.GetType();
        stType.GetField("Active").SetValue(st, true);
        stType.GetField("Pos").SetValue(st, new Vector3(center.X, center.Y - npc.height / 32f, center.Z));
        states.SetValue(st, slot);
        // SetValue on array works for value types when boxed object is passed back.
        return slot;
    }

    private static bool PoolUsed()
    {
        var pool = (Array)typeof(RangedMagic3D).GetField("Pool", Any)?.GetValue(null);
        if (pool == null) return false;
        foreach (object slot in pool)
            if ((bool)slot.GetType().GetField("Active").GetValue(slot))
                return true;
        return false;
    }

    private static string Class(Item item)
    {
        if (item.pick > 0 || item.axe > 0 || item.hammer > 0) return "tool";
        if (item.createTile >= TileID.Dirt || item.createWall > 0) return "placeable";
        int shoot = item.shoot;
        int style = shoot > 0 ? Terraria.ID.ContentSamples.ProjectilesByType.TryGetValue(shoot, out var s) ? s.aiStyle : Style(shoot) : -1;
        if (shoot > 0 && ProjectileID.Sets.IsAWhip[shoot]) return "summon: whip";
        if (shoot > 0 && Main.projHook[shoot]) return "utility: hook";
        if (item.damage <= 0) return "utility (no damage: pets, light pets, tools)";
        if (item.sentry) return "summon: sentry";
        if (item.CountsAsClass(DamageClass.Summon)) return "summon: minion/other";
        if (item.consumable && item.ammo == 0 || item.CountsAsClass(DamageClass.Throwing)) return "thrown / consumable";
        if (item.useAmmo > 0 && item.CountsAsClass(DamageClass.Ranged))
            return "ranged: " + (item.useAmmo == AmmoID.Arrow ? "arrow" : item.useAmmo == AmmoID.Bullet ? "bullet" : item.useAmmo == AmmoID.Rocket ? "rocket"
                : item.useAmmo == AmmoID.Gel ? "gel" : item.useAmmo == AmmoID.Dart ? "dart" : "other ammo");
        if (item.CountsAsClass(DamageClass.Ranged)) return "ranged: no ammo";
        if (item.CountsAsClass(DamageClass.Magic)) return item.channel ? "magic: channelled/guided" : "magic";
        if (item.CountsAsClass(DamageClass.Melee))
        {
            if (!item.noMelee) return shoot > 0 ? "melee: sword with projectile" : "melee: swing";
            return "melee: " + (style == ProjAIStyleID.Boomerang ? "boomerang" : style == ProjAIStyleID.Spear ? "spear" : style == ProjAIStyleID.Yoyo ? "yoyo"
                : style == ProjAIStyleID.Flail ? "flail" : "other held/thrown");
        }
        return "other";
    }

    private static int Style(int type)
    {
        var p = new Projectile();
        p.SetDefaults(type);
        return p.aiStyle;
    }

    private static void Report(List<(string Class, string Outcome, string Name, int Id)> rows)
    {
        Console.WriteLine($"{rows.Count} vanilla items with damage or shoot");
        Console.WriteLine("-- outcome totals --");
        foreach (var g in rows.GroupBy(r => r.Outcome).OrderByDescending(g => g.Count()))
            Console.WriteLine($"{g.Count(),5}  {g.Key}");
        Console.WriteLine("-- by class --");
        foreach (var c in rows.GroupBy(r => r.Class).OrderBy(g => g.Key))
            Console.WriteLine($"{c.Key} ({c.Count()}): " + string.Join("; ", c.GroupBy(r => r.Outcome).OrderByDescending(g => g.Count()).Select(g => $"{g.Count()} {g.Key}")));
        if (Environment.GetEnvironmentVariable("WEAPON_LIST") is { Length: > 0 } want)
            foreach (var r in rows.Where(r => r.Outcome.Contains(want) || r.Class.Contains(want)))
                Console.WriteLine($"  {r.Name} ({r.Id}) [{r.Class}] {r.Outcome}");
    }
}
