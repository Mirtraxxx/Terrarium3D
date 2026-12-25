using System;
using System.Reflection;
using Microsoft.Xna.Framework;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.GameContent;
using Terraria.GameContent.Bestiary;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.Utilities;

namespace Terrarium3D.Tests;

// Right-clicking friendly non-townNPC vendors (Skeleton Merchant), every bound human NPC,
// and the locked Elder Slime chest in 3D opens chat or rescues them with vanilla rules.
internal static class NpcInteract3DChecks
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic
        | BindingFlags.Static | BindingFlags.Instance;
    private static bool _loaded;

    private static void InitOnce()
    {
        if (_loaded)
            return;
        _loaded = true;
        Main.rand ??= new UnifiedRandom(1234);
        Main.BestiaryTracker ??= new BestiaryUnlocksTracker();
        Main.ShopHelper ??= new ShopHelper();
        for (int id = 0; id < NPCID.Count; id++)
            ContentSamples.NpcBestiaryCreditIdsByNpcNetIds.TryAdd(id, id.ToString());
        foreach (string typeName in new[]
        {
            "Terraria.ModLoader.NPCLoader",
            "Terraria.ModLoader.ItemLoader",
            "Terraria.ModLoader.PlayerLoader",
            "Terraria.ModLoader.BuffLoader",
        })
        {
            var t = typeof(ModLoader).Assembly.GetType(typeName);
            if (t == null)
                continue;
            foreach (var f in t.GetFields(Any))
            {
                if (!f.IsStatic || f.GetValue(null) != null)
                    continue;
                if (f.FieldType.IsArray && f.Name.StartsWith("Hook", StringComparison.Ordinal))
                    f.SetValue(null, Array.CreateInstance(f.FieldType.GetElementType(), 0));
            }
        }
    }

    private static NPC SpawnNpc(int slot, int type, float tx, int floor)
    {
        var npc = new NPC { whoAmI = slot };
        npc.SetDefaults(type);
        npc.active = true;
        npc.position = new Vector2(tx * 16f - npc.width * 0.5f, floor * 16f - npc.height);
        Main.npc[slot] = npc;
        return npc;
    }

    public static void Run()
    {
        SyntheticWorld.Build();
        InitOnce();
        World3D.Reset();
        Enemy3D.Reset();
        Chest3D.Reset();

        for (int i = 0; i < Main.npc.Length; i++)
            Main.npc[i] = new NPC { whoAmI = i };
        for (int i = 0; i < Main.player.Length; i++)
            Main.player[i] = new Player { whoAmI = i };

        const int floor = 70;
        for (int x = 100; x <= 180; x++)
        {
            for (int y = 55; y < floor; y++)
                SyntheticWorld.Clear(x, y);
            for (int y = floor; y <= floor + 2; y++)
                SyntheticWorld.Set(x, y, TileID.Stone);
        }

        Main.myPlayer = 0;
        Main.gameMenu = false;
        Main.netMode = NetmodeID.SinglePlayer;
        var player = new Player { whoAmI = 0, chest = -1, width = 20, height = 42, active = true };
        player.SetTalkNPC(-1);
        for (int i = 0; i < player.inventory.Length; i++)
            player.inventory[i] = new Item();
        for (int i = 0; i < player.bank4.item.Length; i++)
            player.bank4.item[i] = new Item();
        Main.player[0] = player;

        var activeProp = typeof(TerrariumSystem).GetProperty("Active3D", Any);
        TerrariumSystem.SetCaptureMode(false);
        var sys = new TerrariumSystem();

        bool prevGoblin = NPC.savedGoblin, prevWizard = NPC.savedWizard, prevMech = NPC.savedMech,
            prevStylist = NPC.savedStylist, prevAngler = NPC.savedAngler,
            prevBartender = NPC.savedBartender, prevGolfer = NPC.savedGolfer,
            prevElder = NPC.unlockedSlimeOldSpawn;

        using var recipeHook = new Hook(typeof(Recipe).GetMethod("FindRecipes"),
            new Action<Action<bool>, bool>((_, _) => { }));
        using var shopHook = new Hook(typeof(ShopHelper).GetMethod("GetShoppingSettings"),
            new Func<Func<ShopHelper, Player, NPC, ShoppingSettings>, ShopHelper, Player, NPC, ShoppingSettings>(
                (_, _, _, _) => ShoppingSettings.NotInShop));
        using var chatHook = new Hook(typeof(NPC).GetMethod("GetChat"),
            new Func<Func<NPC, string>, NPC, string>((_, n) => $"chat:{n.type}"));
        using var nameHook = new Hook(typeof(NPC).GetMethod("getNewNPCName", Any),
            new Func<Func<NPC, string>, NPC, string>((_, n) => $"npc:{n.type}"));

        try
        {
            NPC.savedGoblin = NPC.savedWizard = NPC.savedMech = NPC.savedStylist = false;
            NPC.savedAngler = NPC.savedBartender = NPC.savedGolfer = NPC.unlockedSlimeOldSpawn = false;

            int home = World3D.Home(140, floor - 1);
            Vector3 eye = new(138f, -(floor - Player3D.EyeHeight), home + 0.5f);
            TerrariumSystem.Player.Position = new Vector3(138f, -floor, home + 0.5f);
            TerrariumSystem.Player.SyncToTerraria(player);

            // 1. Standard Town NPC (Guide) still opens chat.
            NPC guide = SpawnNpc(0, NPCID.Guide, 141f, floor);
            Vector3 dir = Vector3.Normalize(Enemy3D.GetWorldCenter(guide) - eye);
            player.SetTalkNPC(-1);
            Checks.Assert(sys.TryInteractNearbyNpc(player, eye, dir) && player.talkNPC == 0,
                "Guide right-click did not open chat");
            guide.active = false;

            // 2. Hostile NPC (Zombie) must NOT open chat.
            NPC zombie = SpawnNpc(1, NPCID.Zombie, 141f, floor);
            dir = Vector3.Normalize(Enemy3D.GetWorldCenter(zombie) - eye);
            player.SetTalkNPC(-1);
            Checks.Assert(!sys.TryInteractNearbyNpc(player, eye, dir) && player.talkNPC == -1,
                "Zombie right-click wrongly opened chat");
            zombie.active = false;

            // 3. Skeleton Merchant (townNPC == false) must open chat.
            NPC skel = SpawnNpc(2, NPCID.SkeletonMerchant, 141f, floor);
            Checks.Assert(!skel.townNPC, "expected SkeletonMerchant.townNPC to be false");
            dir = Vector3.Normalize(Enemy3D.GetWorldCenter(skel) - eye);
            player.SetTalkNPC(-1);
            bool talked = sys.TryInteractNearbyNpc(player, eye, dir);
            Checks.Assert(talked && player.talkNPC == 2 && Main.npcChatText == $"chat:{NPCID.SkeletonMerchant}",
                $"Skeleton Merchant right-click failed: talked={talked}, talkNPC={player.talkNPC}");
            skel.active = false;

            // 4. All 7 bound human NPCs open chat, rescue/transform into town NPCs, and set NPC.saved*.
            var boundCases = new (int BoundType, int RescuedType, Func<bool> IsSaved, string Name)[]
            {
                (NPCID.BoundGoblin, NPCID.GoblinTinkerer, () => NPC.savedGoblin, "BoundGoblin"),
                (NPCID.BoundWizard, NPCID.Wizard, () => NPC.savedWizard, "BoundWizard"),
                (NPCID.BoundMechanic, NPCID.Mechanic, () => NPC.savedMech, "BoundMechanic"),
                (NPCID.WebbedStylist, NPCID.Stylist, () => NPC.savedStylist, "WebbedStylist"),
                (NPCID.SleepingAngler, NPCID.Angler, () => NPC.savedAngler, "SleepingAngler"),
                (NPCID.BartenderUnconscious, NPCID.DD2Bartender, () => NPC.savedBartender, "BartenderUnconscious"),
                (NPCID.GolferRescue, NPCID.Golfer, () => NPC.savedGolfer, "GolferRescue"),
            };

            for (int idx = 0; idx < boundCases.Length; idx++)
            {
                var c = boundCases[idx];
                int slot = 10 + idx;
                NPC n = SpawnNpc(slot, c.BoundType, 141f, floor);
                dir = Vector3.Normalize(Enemy3D.GetWorldCenter(n) - eye);
                player.SetTalkNPC(-1);
                Main.npcChatText = "";
                bool ok = sys.TryInteractNearbyNpc(player, eye, dir);
                Checks.Assert(ok && player.talkNPC == slot,
                    $"{c.Name}: right-click did not talk (ok={ok}, talkNPC={player.talkNPC})");
                Checks.Assert(Main.npcChatText == $"chat:{c.BoundType}",
                    $"{c.Name}: expected rescue greeting before transform, got '{Main.npcChatText}'");
                Checks.Assert(n.type == c.RescuedType && c.IsSaved(),
                    $"{c.Name}: did not rescue/transform (type={n.type}, expected {c.RescuedType}, saved={c.IsSaved()})");
                n.active = false;
            }

            // 5. BoundTownSlimeOld (Old Shaking Chest): needs Golden Key, consumes 1, transforms to TownSlimeOld.
            NPC slime = SpawnNpc(20, NPCID.BoundTownSlimeOld, 141f, floor);
            dir = Vector3.Normalize(Enemy3D.GetWorldCenter(slime) - eye);
            player.SetTalkNPC(-1);
            bool noKey = sys.TryInteractNearbyNpc(player, eye, dir);
            Checks.Assert(slime.type == NPCID.BoundTownSlimeOld && !NPC.unlockedSlimeOldSpawn,
                $"BoundTownSlimeOld unlocked without a Golden Key (noKey={noKey}, type={slime.type})");

            player.inventory[0].SetDefaults(ItemID.GoldenKey);
            player.inventory[0].stack = 2;
            bool freed = sys.TryInteractNearbyNpc(player, eye, dir);
            Checks.Assert(freed && slime.type == NPCID.TownSlimeOld && NPC.unlockedSlimeOldSpawn
                && player.inventory[0].stack == 1,
                $"BoundTownSlimeOld failed to free with Golden Key (freed={freed}, type={slime.type}, unlocked={NPC.unlockedSlimeOldSpawn}, keys={player.inventory[0].stack})");
            slime.active = false;

            // Also works with Golden Key in an open Void Bag.
            NPC.unlockedSlimeOldSpawn = false;
            player.inventory[0].TurnToAir();
            player.inventory[1].SetDefaults(ItemID.VoidLens);
            player.bank4.item[0].SetDefaults(ItemID.GoldenKey);
            player.bank4.item[0].stack = 1;
            NPC slime2 = SpawnNpc(21, NPCID.BoundTownSlimeOld, 141f, floor);
            dir = Vector3.Normalize(Enemy3D.GetWorldCenter(slime2) - eye);
            bool freedVoid = sys.TryInteractNearbyNpc(player, eye, dir);
            Checks.Assert(freedVoid && slime2.type == NPCID.TownSlimeOld && NPC.unlockedSlimeOldSpawn
                && player.bank4.item[0].IsAir,
                $"BoundTownSlimeOld failed to free with Void Bag Golden Key (freed={freedVoid}, type={slime2.type}, keyAir={player.bank4.item[0].IsAir})");
            slime2.active = false;
        }
        finally
        {
            NPC.savedGoblin = prevGoblin;
            NPC.savedWizard = prevWizard;
            NPC.savedMech = prevMech;
            NPC.savedStylist = prevStylist;
            NPC.savedAngler = prevAngler;
            NPC.savedBartender = prevBartender;
            NPC.savedGolfer = prevGolfer;
            NPC.unlockedSlimeOldSpawn = prevElder;
            player.SetTalkNPC(-1);
            Main.npcChatText = "";
            activeProp?.SetValue(null, false);
            for (int i = 0; i < Main.npc.Length; i++)
                Main.npc[i] = new NPC { whoAmI = i };
            Enemy3D.Reset();
            World3D.Reset();
        }
    }
}
