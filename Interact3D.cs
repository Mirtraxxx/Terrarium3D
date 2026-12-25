using System;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Audio;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ObjectData;

namespace Terrarium3D;

/// <summary>
/// Right-click interactions for portable storage (Piggy Bank, Safe, Defender's Forge,
/// Void Vault) and buff stations (Crystal Ball, Ammo Box, Bewitching Table, Sharpening
/// Station, War Table, Slice of Cake) at any depth, delegating effects to vanilla's
/// Player.TileInteractionsUse.
/// </summary>
public static class Interact3D
{
    public readonly record struct Target(int Tx, int Ty, int Z, ushort Type, int Width, int Height);

    private static readonly Action<Player, int, int> VanillaTileUse = typeof(Player)
        .GetMethod("TileInteractionsUse", BindingFlags.NonPublic | BindingFlags.Instance)
        .CreateDelegate<Action<Player, int, int>>();

    public static bool IsPortableBank(int type)
        => type is TileID.PiggyBank or TileID.Safes or TileID.DefendersForge or TileID.VoidVault;

    public static bool IsBuffStation(int type)
        => type is TileID.CrystalBall or TileID.AmmoBox or TileID.BewitchingTable
            or TileID.SharpeningStation or TileID.WarTable or TileID.SliceOfCake;

    public static bool IsRightClickProp(int type) => IsPortableBank(type) || IsBuffStation(type);

    public static bool RayIntersectsBox(Vector3 eye, Vector3 dir, Vector3 min, Vector3 max, out float tEnter)
    {
        float tMin = 0f;
        float tMax = float.PositiveInfinity;
        if (!Slab(eye.X, dir.X, min.X, max.X, ref tMin, ref tMax)
            || !Slab(eye.Y, dir.Y, min.Y, max.Y, ref tMin, ref tMax)
            || !Slab(eye.Z, dir.Z, min.Z, max.Z, ref tMin, ref tMax))
        {
            tEnter = 0f;
            return false;
        }
        tEnter = tMin;
        return true;

        static bool Slab(float o, float d, float lo, float hi, ref float t0, ref float t1)
        {
            if (MathF.Abs(d) < 1e-6f)
                return o >= lo && o <= hi;
            float inv = 1f / d;
            float a = (lo - o) * inv;
            float b = (hi - o) * inv;
            if (a > b) (a, b) = (b, a);
            if (a > t0) t0 = a;
            if (b < t1) t1 = b;
            return t0 <= t1;
        }
    }

    public static bool TryRayHitOffHome(Vector3 eye, Vector3 dirNorm, float maxDist,
        out Target best, out float bestT)
    {
        best = default;
        bestT = maxDist;
        bool found = false;

        foreach (Crafting3D.Station s in Crafting3D.GetPlacedOffHome())
        {
            if (!IsRightClickProp(s.Type))
                continue;
            Vector3 min = new(s.Tx, -(s.Ty + s.Height), s.Z);
            Vector3 max = new(s.Tx + s.Width, -s.Ty, s.Z + 1f);
            if (!RayIntersectsBox(eye, dirNorm, min, max, out float tEnter) || tEnter > bestT)
                continue;
            found = true;
            bestT = tEnter;
            best = new Target(s.Tx, s.Ty, s.Z, (ushort)s.Type, s.Width, s.Height);
        }

        int bx = (int)MathF.Floor(eye.X), by = (int)MathF.Floor(-eye.Y), bz = (int)MathF.Floor(eye.Z);
        int range = (int)MathF.Ceiling(maxDist);
        for (int tx = Math.Max(0, bx - range); tx <= Math.Min(Main.maxTilesX - 1, bx + range); tx++)
            for (int ty = Math.Max(0, by - range); ty <= Math.Min(Main.maxTilesY - 1, by + range); ty++)
                for (int oz = Math.Max(0, bz - range); oz <= Math.Min(World3D.Depth - 1, bz + range); oz++)
                {
                    if (oz == World3D.Home(tx, ty) || !World3D.TryGetOverride(tx, ty, oz, out ushort type)
                        || !IsRightClickProp(type) || Crafting3D.TryGetPlaced(tx, ty, oz, out _))
                        continue;
                    Vector3 min = new(tx, -(ty + 1), oz);
                    Vector3 max = new(tx + 1, -ty, oz + 1);
                    if (!RayIntersectsBox(eye, dirNorm, min, max, out float tEnter) || tEnter > bestT)
                        continue;
                    found = true;
                    bestT = tEnter;
                    best = new Target(tx, ty, oz, type, 1, 1);
                }

        return found;
    }

    public static bool TryInteractReturnPortal(Player local, Vector3 eye, Vector3 dirNorm, float maxDist)
    {
        if (local == null || !local.PotionOfReturnHomePosition.HasValue || !local.PotionOfReturnOriginalUsePosition.HasValue)
            return false;
        Vector2 home = local.PotionOfReturnHomePosition.Value;
        Vector3 center = new(home.X / 16f, -(home.Y - 21f) / 16f, Teleport3D.GetReturnHomeZ(home));
        Vector3 half = new(0.85f, 1.35f, 0.85f);
        bool hit = RayIntersectsBox(eye, dirNorm, center - half, center + half, out float tEnter) && tEnter <= maxDist;
        if (!hit)
        {
            Vector3 to = center - eye;
            float dist = to.Length();
            hit = dist > 0.001f && dist <= maxDist && Vector3.Dot(to / dist, dirNorm) > 0.88f;
        }
        if (!hit)
            return false;
        local.DoPotionOfReturnReturnToOriginalUsePosition();
        return true;
    }

    public static bool TryFindClosestOffHome(Vector3 eye, Vector3 dirNorm, float maxDist,
        out Target best, out float bestDist)
    {
        best = default;
        bestDist = maxDist;
        bool found = false;

        foreach (Crafting3D.Station s in Crafting3D.GetPlacedOffHome())
        {
            if (!IsRightClickProp(s.Type))
                continue;
            float cz = s.Z + 0.5f;
            if (MathF.Abs(cz - eye.Z) > bestDist + 1f
                || MathF.Abs(s.Tx + s.Width * 0.5f - eye.X) > bestDist + s.Width
                || MathF.Abs(-(s.Ty + s.Height * 0.5f) - eye.Y) > bestDist + s.Height)
                continue;
            for (int dx = 0; dx < s.Width; dx++)
                for (int dy = 0; dy < s.Height; dy++)
                {
                    Vector3 pos = new(s.Tx + dx + 0.5f, -(s.Ty + dy + 0.5f), cz);
                    Vector3 to = pos - eye;
                    float dist = to.Length();
                    if (dist > bestDist || dist < 0.001f)
                        continue;
                    if (Vector3.Dot(to / dist, dirNorm) <= 0.85f)
                        continue;
                    found = true;
                    bestDist = dist;
                    best = new Target(s.Tx, s.Ty, s.Z, (ushort)s.Type, s.Width, s.Height);
                }
        }

        // Legacy single-cell overrides without a Crafting3D record.
        int bx = (int)MathF.Floor(eye.X), by = (int)MathF.Floor(-eye.Y), bz = (int)MathF.Floor(eye.Z);
        int range = (int)MathF.Ceiling(maxDist);
        for (int tx = Math.Max(0, bx - range); tx <= Math.Min(Main.maxTilesX - 1, bx + range); tx++)
            for (int ty = Math.Max(0, by - range); ty <= Math.Min(Main.maxTilesY - 1, by + range); ty++)
                for (int oz = Math.Max(0, bz - range); oz <= Math.Min(World3D.Depth - 1, bz + range); oz++)
                {
                    if (oz == World3D.Home(tx, ty) || !World3D.TryGetOverride(tx, ty, oz, out ushort type)
                        || !IsRightClickProp(type) || Crafting3D.TryGetPlaced(tx, ty, oz, out _))
                        continue;
                    Vector3 pos = new(tx + 0.5f, -(ty + 0.5f), oz + 0.5f);
                    Vector3 to = pos - eye;
                    float dist = to.Length();
                    if (dist > bestDist || dist < 0.001f)
                        continue;
                    if (Vector3.Dot(to / dist, dirNorm) <= 0.85f)
                        continue;
                    found = true;
                    bestDist = dist;
                    best = new Target(tx, ty, oz, type, 1, 1);
                }

        return found;
    }

    public static bool UseHome(Player player, int tx, int ty) => TryUseHome(player, tx, ty);

    public static bool TryUseHome(Player player, int tx, int ty)
    {
        if (player == null || !World3D.InBounds(tx, ty, 0))
            return false;
        Tile t = Main.tile[tx, ty];
        if (!t.HasTile || t.TileType == TileID.MinecartTrack)
            return false;

        bool happened = false;
        World3D.EditTiles(tx, ty, () => happened = InvokeVanilla(player, tx, ty));
        Chest3D.DetachIfReplaced(player);
        return happened;
    }

    public static bool UseOffHome(Player player, Target target)
    {
        if (player == null || !World3D.InBounds(target.Tx, target.Ty, target.Z)
            || !IsRightClickProp(target.Type))
            return false;

        if (IsPortableBank(target.Type) && player.chest >= 0)
            Chest3D.BeforeOpenVanilla(player);

        int w = Math.Max(1, target.Width);
        int h = Math.Max(1, target.Height);
        // Ensure DefendersForge / VoidVault have their (left + 1, top + 2) anchor tile present while lent.
        if (target.Type is TileID.DefendersForge or TileID.VoidVault)
        {
            w = Math.Max(w, 3);
            h = Math.Max(h, 3);
        }

        var saved = new (int X, int Y, bool Active, ushort Type, short Fx, short Fy)[w * h];
        int count = 0;
        try
        {
            for (int dx = 0; dx < w; dx++)
                for (int dy = 0; dy < h; dy++)
                {
                    int x = target.Tx + dx, y = target.Ty + dy;
                    if (x < 0 || x >= Main.maxTilesX || y < 0 || y >= Main.maxTilesY)
                        continue;
                    Tile cell = Main.tile[x, y];
                    saved[count++] = (x, y, cell.HasTile, cell.TileType, cell.TileFrameX, cell.TileFrameY);
                    cell.HasTile = true;
                    cell.TileType = target.Type;
                    cell.TileFrameX = (short)(dx * 18);
                    cell.TileFrameY = (short)(dy * 18);
                }

            InvokeVanilla(player, target.Tx, target.Ty);
        }
        finally
        {
            for (int i = 0; i < count; i++)
            {
                var s = saved[i];
                Tile cell = Main.tile[s.X, s.Y];
                cell.HasTile = s.Active;
                cell.TileType = s.Type;
                cell.TileFrameX = s.Fx;
                cell.TileFrameY = s.Fy;
            }
        }

        if (IsPortableBank(target.Type))
        {
            if (player.chest is -2 or -3 or -4 or -5)
                Chest3D.TrackOpenBank(target.Tx, target.Ty, target.Z, target.Width, target.Height, target.Type, player.chest);
            else
                Chest3D.ClearOpenBank();
        }
        return true;
    }

    public static bool CanInteractNpc(NPC npc)
    {
        if (npc == null || !npc.active)
            return false;
        if (npc.type == NPCID.BoundTownSlimeOld)
            return true;
        bool defaultCanChat = npc.townNPC
            || npc.type is NPCID.BoundGoblin or NPCID.BoundWizard or NPCID.BoundMechanic
                or NPCID.WebbedStylist or NPCID.SleepingAngler or NPCID.BartenderUnconscious
                or NPCID.SkeletonMerchant or NPCID.GolferRescue;
        return ModLoader.Mods.Length > 0
            ? NPCLoader.CanChat(npc).GetValueOrDefault(defaultCanChat)
            : defaultCanChat;
    }

    public static bool TryInteractNpc(Player local, Vector3 eye, Vector3 dir)
    {
        if (local == null || local.dead || Main.npc == null || dir.LengthSquared() < 1e-6f)
            return false;
        if (local.ownedProjectileCounts[651] > 0)
            return false;

        Vector3 dirNorm = Vector3.Normalize(dir);
        NPC bestNpc = null;
        float bestDist = float.MaxValue;
        for (int i = 0; i < Main.npc.Length; i++)
        {
            NPC n = Main.npc[i];
            if (!CanInteractNpc(n))
                continue;
            Vector3 delta = Enemy3D.GetWorldCenter(n) - eye;
            float dist = delta.Length();
            if (dist > 6.8f || dist < 0.01f || Vector3.Dot(delta / dist, dirNorm) <= 0.86f)
                continue;
            if (dist < bestDist)
            {
                bestDist = dist;
                bestNpc = n;
            }
        }
        if (bestNpc == null)
            return false;

        if (bestNpc.type == NPCID.BoundTownSlimeOld)
        {
            if (TryConsumeGoldenKey(local))
            {
                Recipe.FindRecipes();
                NPC.TransformElderSlime(bestNpc.whoAmI);
                try { SoundEngine.PlaySound(SoundID.Unlock); } catch { }
            }
            return true;
        }

        Main.CancelHairWindow();
        Main.SetNPCShopIndex(0);
        Main.InGuideCraftMenu = false;
        local.dropItemCheck();
        Main.npcChatCornerItem = 0;
        local.sign = -1;
        Main.editSign = false;
        Chest3D.BeforeOpenVanilla(local);
        local.chest = -1;
        Main.playerInventory = false;
        local.SetTalkNPC(bestNpc.whoAmI);
        Main.npcChatText = bestNpc.GetChat();
        RescueBoundNpcIfNeeded(bestNpc, local.whoAmI);
        Recipe.FindRecipes();
        try { SoundEngine.PlaySound(SoundID.MenuOpen); } catch { }
        return true;
    }

    private static bool TryConsumeGoldenKey(Player player)
    {
        for (int i = 0; i < 58; i++)
        {
            Item item = player.inventory[i];
            if (item != null && item.type == ItemID.GoldenKey && item.stack > 0)
            {
                if (--item.stack <= 0)
                    item.TurnToAir();
                return true;
            }
        }
        if (player.useVoidBag() && player.bank4?.item != null)
        {
            for (int i = 0; i < player.bank4.item.Length; i++)
            {
                Item item = player.bank4.item[i];
                if (item != null && item.type == ItemID.GoldenKey && item.stack > 0)
                {
                    if (--item.stack <= 0)
                        item.TurnToAir();
                    return true;
                }
            }
        }
        return false;
    }

    private static void RescueBoundNpcIfNeeded(NPC npc, int playerIndex)
    {
        int rescued = npc.type switch
        {
            NPCID.BoundGoblin => NPCID.GoblinTinkerer,
            NPCID.BoundWizard => NPCID.Wizard,
            NPCID.BoundMechanic => NPCID.Mechanic,
            NPCID.WebbedStylist => NPCID.Stylist,
            NPCID.SleepingAngler => NPCID.Angler,
            NPCID.BartenderUnconscious => NPCID.DD2Bartender,
            NPCID.GolferRescue => NPCID.Golfer,
            _ => -1
        };
        if (rescued < 0)
            return;
        npc.AI_000_TransformBoundNPC(playerIndex, rescued);
        switch (rescued)
        {
            case NPCID.GoblinTinkerer: NPC.savedGoblin = true; break;
            case NPCID.Wizard: NPC.savedWizard = true; break;
            case NPCID.Mechanic: NPC.savedMech = true; break;
            case NPCID.Stylist: NPC.savedStylist = true; break;
            case NPCID.Angler: NPC.savedAngler = true; break;
            case NPCID.DD2Bartender: NPC.savedBartender = true; break;
            case NPCID.Golfer: NPC.savedGolfer = true; break;
        }
    }

    private static bool InvokeVanilla(Player player, int tx, int ty)
    {
        bool prevAttempt = player.tileInteractAttempted;
        bool prevRelease = player.releaseUseTile;
        bool prevHappened = player.tileInteractionHappened;
        try
        {
            player.tileInteractAttempted = true;
            player.releaseUseTile = true;
            player.tileInteractionHappened = false;
            VanillaTileUse(player, tx, ty);
            return player.tileInteractionHappened;
        }
        finally
        {
            player.tileInteractAttempted = prevAttempt;
            player.releaseUseTile = prevRelease;
            player.tileInteractionHappened = prevHappened || player.tileInteractionHappened;
        }
    }
}
