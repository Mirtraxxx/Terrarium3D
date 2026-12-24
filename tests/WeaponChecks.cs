using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace Terrarium3D.Tests;

public static class WeaponChecks
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    private static Player Setup()
    {
        Player player = ProjectileChecks.Setup();
        foreach (string loader in new[] { "ItemLoader", "ProjectileLoader", "PrefixLoader", "NPCLoader", "EquipLoader", "PlayerLoader", "BuffLoader", "TileLoader", "WallLoader" })
        foreach (FieldInfo field in typeof(Main).Assembly.GetType("Terraria.ModLoader." + loader).GetFields(Any))
            if (field.IsStatic && field.Name.StartsWith("Hook") && field.FieldType.IsArray && field.GetValue(null) == null)
                field.SetValue(null, Array.CreateInstance(field.FieldType.GetElementType(), 0));
        var view = (Terraria.Graphics.SpriteViewMatrix)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Terraria.Graphics.SpriteViewMatrix));
        typeof(Terraria.Graphics.SpriteViewMatrix).GetField("_zoom", Any).SetValue(view, Vector2.One);
        Main.GameViewMatrix = view;
        Main.screenWidth = 1920;
        Main.screenHeight = 1080;
        return player;
    }

    public static void Inventory()
    {
        var rows = new List<(string Class, string Outcome, string Name)>();
        Player player = Setup();
        RangedChecks.Mode(true);
        try
        {
            Vector3 eye = default, aim = default;
            var ammoFor = new Dictionary<int, int>();
            var probe = new Item();
            foreach (int id in new[] { (int)ItemID.WoodenArrow, ItemID.MusketBall, ItemID.RocketI, ItemID.Gel, ItemID.PoisonDart, ItemID.GreenSolution, ItemID.Stake, ItemID.FallenStar }
                .Concat(Enumerable.Range(1, ItemID.Count - 1)))
            {
                probe.SetDefaults(id);
                if (probe.ammo > 0 && !ammoFor.ContainsKey(probe.ammo))
                    ammoFor[probe.ammo] = id;
            }
            for (int id = 1; id < ItemID.Count; id++)
            {
                var item = new Item();
                item.SetDefaults(id);
                if (item.IsAir || ItemID.Sets.Deprecated[id] || item.useStyle == 0 || (item.damage <= 0 && item.shoot <= 0)
                    || (item.ammo > 0 && item.useAmmo == 0 && !item.consumable))
                    continue;
                if (item.ammo > 0 && item.shoot > 0 && item.useTime == 100) // ammunition, never swung
                    continue;
                player = Setup();
                Vector3 feet = new(160.5f, -150, World3D.HomeZ + 20.5f);
                TerrariumSystem.Player.Position = feet;
                TerrariumSystem.Player.Yaw = 0f;
                TerrariumSystem.Player.SyncToTerraria(player);
                Main.screenPosition = player.Center - new Vector2(960, 540);
                Main.mouseX = 1400; // the hidden 2D cursor: off to the right
                Main.mouseY = 540;
                eye = feet + new Vector3(0, Player3D.EyeHeight, 0);
                aim = -Vector3.UnitZ; // the crosshair: into the depth
                player.inventory[0] = item;
                player.selectedItem = 0;
                player.statMana = player.statManaMax = player.statManaMax2 = 400;
                player.statLife = player.statLifeMax = player.statLifeMax2 = 400;
                player.maxMinions = 3;
                player.maxTurrets = 3;
                Item ammo = null;
                if (item.useAmmo > 0 && ammoFor.TryGetValue(item.useAmmo, out int ammoId) && ammoId != id)
                {
                    ammo = player.inventory[54];
                    ammo.SetDefaults(ammoId);
                    ammo.stack = 999;
                }
                string outcome;
                try { outcome = Today(player, item, ammo, eye, aim); }
                catch (Exception e) { outcome = "harness error: " + e.GetType().Name; }
                rows.Add((Class(item), outcome, Lang.GetItemNameValue(id) is { Length: > 0 } n && !n.StartsWith("ItemName.") ? n : ItemID.Search.GetName(id)));
            }
        }
        finally { RangedChecks.Mode(false); }
        Report(rows);
    }

    // What holding left click with this does in 3D.
    private static string Today(Player player, Item item, Item ammo, Vector3 eye, Vector3 aim)
    {
        if (item.pick > 0 || item.axe > 0 || item.hammer > 0) return "mining tool (mod's own)";
        if (item.createTile >= TileID.Dirt || item.createWall > 0) return "placeable";
        foreach (Projectile p in Main.projectile) p.active = false;
        Melee3D.Reset();
        RangedMagic3D.Reset();
        bool bomb = item.type is ItemID.Bomb or ItemID.StickyBomb or ItemID.BouncyBomb or ItemID.Dynamite or ItemID.StickyDynamite or ItemID.BouncyDynamite;
        // TerrariumSystem's ItemCheck suppression.
        bool vanilla = !(item.type == ItemID.LastPrism || bomb || item.CountsAsClass(Terraria.ModLoader.DamageClass.Melee)
            || item.CountsAsClass(Terraria.ModLoader.DamageClass.Ranged) || item.CountsAsClass(Terraria.ModLoader.DamageClass.Magic));
        int mana = player.statMana, stack = item.stack, rounds = ammo?.stack ?? 0;
        var real = new HashSet<int>();
        bool melee = false, standIn = false;
        float cooldown = 0f;
        for (int t = 0; t < 90; t++)
        {
            cooldown -= 1f / 60f;
            if (cooldown <= 0f)
            {
                if (Melee3D.TryAttack(player, TerrariumSystem.Player, eye, aim, out float c)) { cooldown = c; melee = true; }
                else if (RangedMagic3D.TryUse(player, TerrariumSystem.Player, eye, aim, out c)) cooldown = c;
            }
            standIn |= PoolUsed();
            if (vanilla)
            {
                player.controlUseItem = true;
                if (item.autoReuse || t % 30 == 0) player.releaseUseItem = true;
                player.ItemCheck();
                foreach (Projectile p in Main.projectile)
                    if (p.active) real.Add(p.type);
            }
        }
        bool used = player.statMana < mana || item.stack < stack || (ammo != null && ammo.stack < rounds);
        if (item.type == ItemID.LastPrism) return "3D special (kept)";
        if (bomb || item.type is ItemID.Grenade or ItemID.BouncyGrenade or ItemID.StickyGrenade)
            return standIn ? "3D special (kept)" : "nothing";
        if (real.Count > 0) return "vanilla shot, but aimed by the hidden 2D cursor";
        if (melee)
            return item.shoot <= 0 || MeleeSpecial(item.type) ? "3D special (kept)" : item.noMelee
                ? "wrong: plain sword swing instead of the weapon" : "swing only: its projectile is missing";
        if (standIn)
            return used ? "hand-made stand-in, uses ammo/mana/item" : "hand-made stand-in";
        return used ? "ammo/mana used, nothing comes out" : "nothing happens";
    }

    private static bool MeleeSpecial(int type) => type is ItemID.WoodenBoomerang or ItemID.EnchantedBoomerang or ItemID.IceBoomerang
        or ItemID.Flamarang or ItemID.ThornChakram or ItemID.Mace or ItemID.FlamingMace or ItemID.BallOHurt or ItemID.TheMeatball
        or ItemID.Sunfury or ItemID.BlueMoon or ItemID.Spear or ItemID.Trident or ItemID.DarkLance or ItemID.TheRottedFork
        or ItemID.Gladius or ItemID.Ruler or ItemID.Starfury or ItemID.EnchantedSword or ItemID.IceBlade or ItemID.BladeofGrass
        or ItemID.NightsEdge or ItemID.TerraBlade;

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
        if (item.CountsAsClass(Terraria.ModLoader.DamageClass.Summon)) return "summon: minion/other";
        if (item.consumable && item.ammo == 0 || item.CountsAsClass(Terraria.ModLoader.DamageClass.Throwing)) return "thrown / consumable";
        if (item.useAmmo > 0 && item.CountsAsClass(Terraria.ModLoader.DamageClass.Ranged))
            return "ranged: " + (item.useAmmo == AmmoID.Arrow ? "arrow" : item.useAmmo == AmmoID.Bullet ? "bullet" : item.useAmmo == AmmoID.Rocket ? "rocket"
                : item.useAmmo == AmmoID.Gel ? "gel" : item.useAmmo == AmmoID.Dart ? "dart" : "other ammo");
        if (item.CountsAsClass(Terraria.ModLoader.DamageClass.Ranged)) return "ranged: no ammo";
        if (item.CountsAsClass(Terraria.ModLoader.DamageClass.Magic)) return item.channel ? "magic: channelled/guided" : "magic";
        if (item.CountsAsClass(Terraria.ModLoader.DamageClass.Melee))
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

    private static void Report(List<(string Class, string Outcome, string Name)> rows)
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
                Console.WriteLine($"  {r.Name} [{r.Class}] {r.Outcome}");
    }
}
