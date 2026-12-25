using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using MonoMod.Cil;
using Terraria;
using Terraria.Audio;
using Terraria.ID;
using Terraria.IO;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;
using Terraria.ObjectData;
using Terraria.UI;

namespace Terrarium3D;

/// <summary>
/// Chests placed off the middle layer. Each owns a real Terraria.Chest instance
/// keyed by (tx, ty, z) and saved in mod world data, never written into vanilla's
/// .wld chest table. While open, it borrows one high slot in Main.chest so
/// vanilla's chest UI works unmodified.
/// </summary>
public static class Chest3D
{
    public sealed class StoredChest
    {
        public int Tx, Ty, Z, Type, Style, Width, Height, ItemType;
        public Chest Data;

        public bool Covers(int tx, int ty) => tx >= Tx && tx < Tx + Width && ty >= Ty && ty < Ty + Height;

        public bool IsEmpty()
        {
            if (Data?.item == null)
                return true;
            for (int i = 0; i < Data.item.Length; i++)
            {
                Item item = Data.item[i];
                if (item != null && !item.IsAir && item.type > ItemID.None && item.stack > 0)
                    return false;
            }
            return true;
        }
    }

    private const int SwingsToBreak = 3;
    private static readonly Dictionary<(int Tx, int Ty, int Z), StoredChest> Placed = new();

    private static (int Tx, int Ty, int Z)? _openKey;
    private static int _openSlot = -1;
    private static Chest _openChest;
    private static (int Tx, int Ty, int Z, int W, int H, ushort Type, int Bank)? _openBank;

    private static (int, int, int) _mining;
    private static int _swings;

    public static bool IsDresserTile(int type)
        => type == TileID.Dressers
            || (type >= 0 && type < TileID.Sets.BasicDresser.Length && TileID.Sets.BasicDresser[type]);

    public static bool IsChestTile(int type)
        => type is TileID.Containers or TileID.Containers2
            || (type >= 0 && type < TileID.Sets.BasicChest.Length && TileID.Sets.BasicChest[type])
            || IsDresserTile(type);

    public static void Reset()
    {
        Unbind();
        _openBank = null;
        Placed.Clear();
        _swings = 0;
    }

    // Quick Stack to nearby chests, for the chests vanilla cannot see: same rule, first onto its own kind and the
    // rest into a free slot of a chest that already holds some, within the same distance measured in 3D.
    internal static void QuickStack(Item item, Vector3 from)
    {
        const float reach = 600f / 16f;
        foreach (StoredChest chest in Placed.Values)
        {
            if (item.IsAir)
                return;
            var centre = new Vector3(chest.Tx + chest.Width * 0.5f, -chest.Ty - chest.Height * 0.5f, chest.Z + 0.5f);
            if (_openKey == (chest.Tx, chest.Ty, chest.Z) || Vector3.DistanceSquared(centre, from) >= reach * reach || !IsAlive(chest))
                continue;
            bool holdsSome = false;
            int free = -1;
            Item[] slots = chest.Data.item;
            for (int i = 0; i < slots.Length && !item.IsAir; i++)
            {
                if (slots[i] == null || slots[i].IsAir)
                    free = free < 0 ? i : free;
                else if (slots[i].type == item.type)
                {
                    holdsSome = true;
                    ItemLoader.TryStackItems(slots[i], item, out _);
                    if (item.stack <= 0)
                        item.TurnToAir();
                }
            }
            if (!holdsSome || free < 0 || item.IsAir)
                continue;
            slots[free] = item.Clone();
            item.TurnToAir();
        }
    }

    private static bool IsAlive(StoredChest c)
        => c != null && World3D.TryGetOverride(c.Tx, c.Ty, c.Z, out ushort type) && type == c.Type;

    private static void Unbind()
    {
        if (_openSlot >= 0 && _openSlot < Main.chest.Length && ReferenceEquals(Main.chest[_openSlot], _openChest))
            Main.chest[_openSlot] = null;
        _openSlot = -1;
        _openKey = null;
        _openChest = null;
    }

    public static void BeforeOpenVanilla(Player player)
    {
        _openBank = null;
        if (_openSlot >= 0)
        {
            if (player != null && player.chest == _openSlot)
                player.chest = -1;
            Unbind();
        }
    }

    public static void DetachIfReplaced(Player player)
    {
        if (_openSlot >= 0 && (player == null || player.chest != _openSlot))
            Unbind();
        if (_openBank is { } b && (player == null || player.chest != b.Bank))
            _openBank = null;
    }

    public static void TrackOpenBank(int tx, int ty, int z, int width, int height, ushort type, int bank)
        => _openBank = (tx, ty, z, Math.Max(1, width), Math.Max(1, height), type, bank);

    public static void ClearOpenBank() => _openBank = null;

    public static void CloseIf3D(Player player)
    {
        bool closeBank = _openBank is { } b && player != null && player.chest == b.Bank;
        _openBank = null;
        if (_openSlot < 0 && !closeBank)
            return;
        if (player != null && (player.chest == _openSlot || closeBank))
        {
            player.chest = -1;
            try { SoundEngine.PlaySound(SoundID.MenuClose); } catch { }
            try { Recipe.FindRecipes(); } catch { }
        }
        Unbind();
    }

    public static bool TryGetPlaced(int tx, int ty, int z, out StoredChest chest)
    {
        if (Placed.TryGetValue((tx, ty, z), out chest) && IsAlive(chest))
            return true;
        chest = null;
        return false;
    }

    public static bool TryFindAt(int tx, int ty, int z, out StoredChest chest)
    {
        chest = null;
        if (Placed.Count == 0 || !World3D.InBounds(tx, ty, z))
            return false;
        foreach (StoredChest c in Placed.Values)
        {
            if (c.Z == z && c.Covers(tx, ty) && IsAlive(c))
            {
                chest = c;
                return true;
            }
        }
        return false;
    }

    // True when (tx, ty, z) is occupied by a 3D chest or directly supports one.
    public static bool ProtectsCell(int tx, int ty, int z)
    {
        if (Placed.Count == 0)
            return false;
        foreach (StoredChest c in Placed.Values)
        {
            if (c.Z != z || !IsAlive(c))
                continue;
            if (tx >= c.Tx && tx < c.Tx + c.Width && ty >= c.Ty && ty <= c.Ty + c.Height)
                return true;
        }
        return false;
    }

    public static bool Place(int tx, int ty, int z, int type, int style = 0, int itemType = 0, bool requireFloor = true)
    {
        if (!World3D.InBounds(tx, ty, z) || !IsChestTile(type))
            return false;

        TileObjectData data = TryGetTileData(type, style);
        int width = data?.Width ?? (IsDresserTile(type) ? 3 : 2);
        int height = data?.Height ?? 2;
        int baseLeft = tx - (data?.Origin.X ?? 0);
        int top = ty - (data?.Origin.Y ?? 1);
        if (z == World3D.Home(baseLeft, top))
        {
            int created = -1;
            World3D.EditTiles(tx, ty, () =>
            {
                if (type is TileID.Containers or TileID.Containers2)
                    created = WorldGen.PlaceChest(tx, ty, (ushort)type, notNearOtherChests: false, style: style);
                else if (WorldGen.PlaceObject(tx, ty, type, mute: true, style: style))
                    created = 0;
            });
            if (created < 0)
                return false;
            try { SoundEngine.PlaySound(SoundID.Dig); } catch { }
            return true;
        }

        int left = baseLeft;
        if (!Fits(left, top, z, width, height, requireFloor))
        {
            if (width <= 1 || !Fits(baseLeft - 1, top, z, width, height, requireFloor))
                return false;
            left = baseLeft - 1;
        }

        var chest = new Chest { x = left, y = top, name = "" };
        for (int i = 0; i < chest.item.Length; i++)
            chest.item[i] = new Item();

        World3D.SetPropCell(left, top, z, type);
        Placed[(left, top, z)] = new StoredChest
        {
            Tx = left, Ty = top, Z = z,
            Type = type, Style = style, Width = width, Height = height,
            ItemType = itemType, Data = chest
        };
        World3D.NotifyExternalTileEdits(left - 1, top - 1, left + width, top + height);
        try { SoundEngine.PlaySound(SoundID.Dig); } catch { }
        return true;
    }

    private static bool Fits(int left, int top, int z, int width, int height, bool requireFloor)
    {
        for (int x = left; x < left + width; x++)
            for (int y = top; y < top + height; y++)
                if (!World3D.InBounds(x, y, z) || World3D.IsSolid(x, y, z)
                    || World3D.TryGetOverride(x, y, z, out _)
                    || Crafting3D.TryFindAt(x, y, z, out _)
                    || TryFindAt(x, y, z, out _))
                    return false;

        if (requireFloor)
        {
            for (int x = left; x < left + width; x++)
                if (!World3D.IsSolid(x, top + height, z)
                    && !(World3D.TryGetPlatformType(x, top + height, z, out ushort plat) && TileID.Sets.Platforms[plat]))
                    return false;
        }
        return true;
    }

    public static bool TryRayHit(Vector3 eye, Vector3 dirNorm, float maxDist,
        out StoredChest best, out int hitTy, out float bestT)
    {
        best = null;
        hitTy = 0;
        bestT = maxDist;
        if (Placed.Count == 0)
            return false;
        foreach (StoredChest c in Placed.Values)
        {
            if (!IsAlive(c))
                continue;
            Vector3 min = new(c.Tx, -(c.Ty + c.Height), c.Z);
            Vector3 max = new(c.Tx + c.Width, -c.Ty, c.Z + 1f);
            if (!Interact3D.RayIntersectsBox(eye, dirNorm, min, max, out float tEnter) || tEnter > bestT)
                continue;
            float hitY = eye.Y + dirNorm.Y * tEnter;
            int row = Math.Clamp((int)MathF.Floor(-hitY), c.Ty, c.Ty + c.Height - 1);
            best = c;
            hitTy = row;
            bestT = tEnter;
        }
        return best != null;
    }

    public static bool TryFindClosestInCone(Vector3 eye, Vector3 dirNorm, float maxDist,
        out StoredChest best, out float bestDist)
        => TryFindClosestInCone(eye, dirNorm, maxDist, out best, out _, out bestDist);

    public static bool TryFindClosestInCone(Vector3 eye, Vector3 dirNorm, float maxDist,
        out StoredChest best, out int hitTy, out float bestDist)
    {
        best = null;
        hitTy = 0;
        bestDist = maxDist;
        if (Placed.Count == 0)
            return false;
        foreach (StoredChest c in Placed.Values)
        {
            if (!IsAlive(c))
                continue;
            float cz = c.Z + 0.5f;
            if (MathF.Abs(cz - eye.Z) > maxDist + 1f
                || MathF.Abs(c.Tx + c.Width * 0.5f - eye.X) > maxDist + c.Width
                || MathF.Abs(-(c.Ty + c.Height * 0.5f) - eye.Y) > maxDist + c.Height)
                continue;
            for (int dx = 0; dx < c.Width; dx++)
                for (int dy = 0; dy < c.Height; dy++)
                {
                    Vector3 pos = new(c.Tx + dx + 0.5f, -(c.Ty + dy + 0.5f), cz);
                    Vector3 to = pos - eye;
                    float dist = to.Length();
                    if (dist > bestDist || dist < 0.001f)
                        continue;
                    if (Vector3.Dot(to / dist, dirNorm) <= 0.85f)
                        continue;
                    best = c;
                    hitTy = c.Ty + dy;
                    bestDist = dist;
                }
        }
        return best != null;
    }

    public static bool Interact(Player player, StoredChest target, int hitTy)
    {
        if (player == null || target == null || !IsAlive(target))
            return false;
        if (IsDresserTile(target.Type) && hitTy > target.Ty)
        {
            Main.playerInventory = false;
            BeforeOpenVanilla(player);
            player.chest = -1;
            try { Recipe.FindRecipes(); } catch { }
            player.SetTalkNPC(-1);
            Main.npcChatCornerItem = 0;
            Main.npcChatText = "";
            Main.interactedDresserTopLeftX = target.Tx;
            Main.interactedDresserTopLeftY = target.Ty;
            Main.OpenClothesWindow();
            return true;
        }
        return OpenOrToggle(player, target);
    }

    public static bool OpenOrToggle(Player player, StoredChest target)
    {
        if (player == null || target == null || !IsAlive(target))
            return false;
        var key = (target.Tx, target.Ty, target.Z);
        if (player.chest == _openSlot && _openSlot >= 0 && _openKey == key)
        {
            CloseIf3D(player);
            return true;
        }
        bool wasOpen = player.chest != -1;
        Unbind();
        _openBank = null;
        int slot = FindFreeHighSlot();
        if (slot < 0)
            return false;
        Main.chest[slot] = target.Data;
        _openSlot = slot;
        _openKey = key;
        _openChest = target.Data;
        player.OpenChest(target.Tx, target.Ty, slot);
        Main.playerInventory = true;
        try { SoundEngine.PlaySound(wasOpen ? SoundID.MenuTick : SoundID.MenuOpen); } catch { }
        try { Recipe.FindRecipes(); } catch { }
        return true;
    }

    private static int FindFreeHighSlot()
    {
        for (int i = Main.chest.Length - 1; i >= 0; i--)
            if (Main.chest[i] == null)
                return i;
        return -1;
    }

    public static bool TryGetOpen(Player player, out StoredChest chest)
    {
        chest = null;
        if (player == null || _openSlot < 0 || player.chest != _openSlot || _openKey is not { } key)
            return false;
        return Placed.TryGetValue(key, out chest) && IsAlive(chest);
    }

    // Used by Renderer3D lid animation to avoid animating another layer's chest at the same (x, y).
    public static bool IsOpenAt(int tx, int ty, int z)
    {
        Player local = Main.LocalPlayer;
        if (local == null || local.chest < 0)
            return false;
        if (_openSlot >= 0 && local.chest == _openSlot)
            return _openKey is { } open && open.Tx == tx && open.Ty == ty && open.Z == z;
        if (local.chest >= Main.chest.Length || Main.chest[local.chest] is not Chest c)
            return false;
        if (c.x != tx || c.y != ty || !World3D.InBounds(c.x, c.y, 0))
            return false;
        Tile t = Main.tile[c.x, c.y];
        if (!t.HasTile)
            return false;
        return (int)MathF.Floor(World3D.GetPropZ(c.x, c.y, t.TileType)) == z;
    }

    public static bool TryMine(Vector3 eye, Vector3 dir, float maxDist, bool instant = false)
    {
        for (float d = 0.2f; d <= maxDist; d += 0.1f)
        {
            Vector3 p = eye + dir * d;
            int tx = (int)MathF.Floor(p.X);
            int ty = (int)MathF.Floor(-p.Y);
            int z = (int)MathF.Floor(p.Z);
            if (!TryFindAt(tx, ty, z, out StoredChest c))
                continue;
            if (!c.IsEmpty())
            {
                try { SoundEngine.PlaySound(SoundID.Tink); } catch { }
                return true;
            }
            var key = (c.Tx, c.Ty, c.Z);
            if (_mining != key)
            {
                _mining = key;
                _swings = 0;
            }
            if (!instant && ++_swings < SwingsToBreak)
            {
                try { SoundEngine.PlaySound(SoundID.Tink); } catch { }
                return true;
            }
            _swings = 0;
            return TryBreak(c);
        }
        return false;
    }

    public static bool TryBreak(StoredChest c)
    {
        if (c == null || !IsAlive(c))
            return false;
        if (!c.IsEmpty())
        {
            try { SoundEngine.PlaySound(SoundID.Tink); } catch { }
            return false;
        }
        var key = (c.Tx, c.Ty, c.Z);
        if (_openKey == key)
            CloseIf3D(Main.LocalPlayer);
        Placed.Remove(key);
        World3D.ClearPropCell(c.Tx, c.Ty, c.Z);
        Item3D.RecordDropHint(c.Tx + c.Width * 0.5f, -(c.Ty + c.Height * 0.5f), c.Z + 0.5f);
        int drop = c.ItemType > 0 ? c.ItemType : ResolveDropItem(c.Type, c.Style);
        Placing3D.Spawn(c.Tx, c.Ty, drop, 1);
        World3D.NotifyExternalTileEdits(c.Tx - 1, c.Ty - 1, c.Tx + c.Width, c.Ty + c.Height);
        try { SoundEngine.PlaySound(SoundID.Dig); } catch { }
        return true;
    }

    private static TileObjectData TryGetTileData(int type, int style)
    {
        try { return TileObjectData.GetTileData(type, style); }
        catch { return null; }
    }

    private static int ResolveDropItem(int type, int style)
    {
        int drop = TileLoader.GetItemDropFromTypeAndStyle(type, style);
        if (drop > 0)
            return drop;
        if (type == TileID.Containers && (uint)style < Chest.chestItemSpawn.Length && Chest.chestItemSpawn[style] > 0)
            return Chest.chestItemSpawn[style];
        if (type == TileID.Containers2 && (uint)style < Chest.chestItemSpawn2.Length && Chest.chestItemSpawn2[style] > 0)
            return Chest.chestItemSpawn2[style];
        return ItemID.Chest;
    }

    internal static void HandleRange(On_Player.orig_HandleBeingInChestRange orig, Player self)
    {
        if (!TerrariumSystem.Active3D || self.whoAmI != Main.myPlayer)
        {
            orig(self);
            return;
        }
        if (self.chest == -1)
        {
            Unbind();
            _openBank = null;
            orig(self);
            return;
        }
        if (_openSlot >= 0 && self.chest != _openSlot)
            Unbind();
        if (_openBank is { } tracked && self.chest != tracked.Bank)
            _openBank = null;

        if (self.chest != -2)
            self.piggyBankProjTracker.Clear();
        if (self.chest != -5)
            self.voidLensChest.Clear();
        if (self.piggyBankProjTracker.ProjectileLocalIndex >= 0 || self.voidLensChest.ProjectileLocalIndex >= 0)
        {
            orig(self);
            return;
        }

        int cx, cy, cz, w, h;
        bool alive;
        if (TryGetOpen(self, out StoredChest open))
        {
            (cx, cy, cz, w, h, alive) = (open.Tx, open.Ty, open.Z, open.Width, open.Height, true);
        }
        else if (_openSlot >= 0 && self.chest == _openSlot)
        {
            (cx, cy, cz, w, h, alive) = (0, 0, 0, 1, 1, false);
        }
        else if (_openBank is { } bank && self.chest == bank.Bank)
        {
            alive = World3D.TryGetOverride(bank.Tx, bank.Ty, bank.Z, out ushort ov) && ov == bank.Type;
            (cx, cy, cz, w, h) = (bank.Tx, bank.Ty, bank.Z, bank.W, bank.H);
        }
        else if (World3D.InBounds(self.chestX, self.chestY, 0) && Main.tile[self.chestX, self.chestY].HasTile)
        {
            Tile t = Main.tile[self.chestX, self.chestY];
            (cx, cy, w, h) = VanillaBounds(self.chestX, self.chestY, t.TileType);
            cz = (int)MathF.Floor(World3D.GetPropZ(self.chestX, self.chestY, t.TileType));
            alive = true;
        }
        else
        {
            (cx, cy, cz, w, h, alive) = (0, 0, 0, 1, 1, false);
        }

        Vector3 pos = TerrariumSystem.Player.Position;
        int px = (int)MathF.Floor(pos.X);
        int py = (int)MathF.Floor(-pos.Y - Player3D.Height * 0.5f);
        int pz = (int)MathF.Floor(pos.Z);
        int nearX = Math.Clamp(px, cx, cx + w - 1);
        int nearY = Math.Clamp(py, cy, cy + h - 1);
        bool inRange = alive
            && px >= nearX - Player.tileRangeX && px <= nearX + Player.tileRangeX + 1
            && py >= nearY - Player.tileRangeY && py <= nearY + Player.tileRangeY + 1
            && pz >= cz - Player.tileRangeX && pz <= cz + Player.tileRangeX;

        if (!inRange)
        {
            try { SoundEngine.PlaySound(SoundID.MenuClose); } catch { }
            self.chest = -1;
            Unbind();
            _openBank = null;
            try { Recipe.FindRecipes(); } catch { }
        }
    }

    private static (int X, int Y, int W, int H) VanillaBounds(int chestX, int chestY, ushort type)
    {
        if (type is TileID.DefendersForge or TileID.VoidVault)
            return (chestX - 1, chestY - 2, 3, 4);
        if (TileID.Sets.BasicDresser[type])
            return (chestX, chestY, 3, 2);
        if (type == TileID.PiggyBank)
            return (chestX, chestY, 2, 1);
        return (chestX, chestY, 2, 2);
    }

    // The game autosaves on another thread while the chest window is drawn, and the window puts an
    // empty chest into a slot it finds null. So the open 3D chest stays where it is, and the save
    // reads a copy of the table without it.
    [ThreadStatic] private static Chest[] _saveView;

    internal static int SaveChestsGuarded(On_WorldFile.orig_SaveChests orig, System.IO.BinaryWriter writer)
    {
        Chest[] live = Main.chest;
        var before = (Chest[])live.Clone();
        var view = (Chest[])before.Clone();
        Chest open = _openChest;
        for (int i = 0; i < view.Length; i++)
            if (open != null && ReferenceEquals(view[i], open))
                before[i] = view[i] = null;
        _saveView = view;
        try
        {
            return orig(writer);
        }
        finally
        {
            _saveView = null;
            // Vanilla drops chests whose tiles are gone while it saves.
            for (int i = 0; i < view.Length; i++)
                if (view[i] == null && before[i] != null && ReferenceEquals(live[i], before[i]))
                    live[i] = null;
        }
    }

    internal static void SaveReadsView(ILContext il)
    {
        var c = new ILCursor(il);
        while (c.TryGotoNext(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.chest))))
            c.EmitDelegate<Func<Chest[], Chest[]>>(chests => _saveView ?? chests);
    }

    internal static void DrawNameWithTile(On_ChestUI.orig_DrawName orig, Microsoft.Xna.Framework.Graphics.SpriteBatch spriteBatch)
    {
        Player local = Main.LocalPlayer;
        if (!TerrariumSystem.Active3D || !TryGetOpen(local, out StoredChest open) || !string.IsNullOrEmpty(open.Data.name)
            || !World3D.InBounds(local.chestX, local.chestY, 0))
        {
            orig(spriteBatch);
            return;
        }
        Tile cell = Main.tile[local.chestX, local.chestY];
        var (active, type, fx, fy) = (cell.HasTile, cell.TileType, cell.TileFrameX, cell.TileFrameY);
        try
        {
            cell.HasTile = true;
            cell.TileType = (ushort)open.Type;
            cell.TileFrameX = (short)(open.Style * 36);
            cell.TileFrameY = 0;
            orig(spriteBatch);
        }
        finally
        {
            cell.HasTile = active;
            (cell.TileType, cell.TileFrameX, cell.TileFrameY) = (type, fx, fy);
        }
    }

    public static void Save(TagCompound tag)
    {
        var list = new List<TagCompound>();
        foreach (StoredChest c in Placed.Values)
        {
            if (!IsAlive(c))
                continue;
            var entry = new TagCompound
            {
                ["x"] = c.Tx,
                ["y"] = c.Ty,
                ["z"] = c.Z,
                ["type"] = TileID.Search.GetName(c.Type),
                ["style"] = c.Style,
                ["w"] = c.Width,
                ["h"] = c.Height,
                ["name"] = c.Data?.name ?? ""
            };
            if (c.ItemType > 0)
                entry["item"] = ItemID.Search.GetName(c.ItemType);
            var slots = new List<TagCompound>();
            if (c.Data?.item != null)
            {
                for (int i = 0; i < c.Data.item.Length; i++)
                {
                    Item item = c.Data.item[i];
                    if (item == null || item.IsAir || item.type <= ItemID.None || item.stack <= 0)
                        continue;
                    slots.Add(new TagCompound { ["s"] = i, ["i"] = ItemIO.Save(item) });
                }
            }
            if (slots.Count > 0)
                entry["slots"] = slots;
            list.Add(entry);
        }
        if (list.Count > 0)
            tag["chests"] = list;
    }

    public static void Load(TagCompound tag)
    {
        Reset();
        if (!tag.ContainsKey("chests"))
            return;
        foreach (TagCompound entry in tag.GetList<TagCompound>("chests"))
        {
            int tx = entry.GetInt("x"), ty = entry.GetInt("y"), z = entry.GetInt("z");
            if (!World3D.InBounds(tx, ty, z))
                continue;
            if (!TileID.Search.TryGetId(entry.GetString("type"), out int type))
                continue;
            int itemType = entry.ContainsKey("item") && ItemID.Search.TryGetId(entry.GetString("item"), out int id) ? id : 0;
            var data = new Chest { x = tx, y = ty, name = entry.GetString("name") ?? "" };
            for (int i = 0; i < data.item.Length; i++)
                data.item[i] = new Item();
            if (entry.ContainsKey("slots"))
            {
                foreach (TagCompound s in entry.GetList<TagCompound>("slots"))
                {
                    int idx = s.GetInt("s");
                    if ((uint)idx < data.item.Length)
                        data.item[idx] = ItemIO.Load(s.GetCompound("i"));
                }
            }
            Placed[(tx, ty, z)] = new StoredChest
            {
                Tx = tx, Ty = ty, Z = z,
                Type = type, Style = entry.GetInt("style"),
                Width = Math.Max(1, entry.GetInt("w")),
                Height = Math.Max(1, entry.GetInt("h")),
                ItemType = itemType, Data = data
            };
        }
    }
}

public sealed class Chest3DSystem : ModSystem
{
    private static bool _hooksInstalled;

    public override void Load()
    {
        if (_hooksInstalled)
            return;
        _hooksInstalled = true;
        On_Player.HandleBeingInChestRange += Chest3D.HandleRange;
        On_WorldFile.SaveChests += Chest3D.SaveChestsGuarded;
        IL_WorldFile.SaveChests += Chest3D.SaveReadsView;
        On_ChestUI.DrawName += Chest3D.DrawNameWithTile;
        On_Chest.PutItemInNearbyChest += (orig, item, position) =>
        {
            item = orig(item, position);
            if (TerrariumSystem.Active3D && Main.netMode == NetmodeID.SinglePlayer)
                Chest3D.QuickStack(item, TerrariumSystem.Player.Position);
            return item;
        };
    }

    public override void Unload() => _hooksInstalled = false;
    public override void ClearWorld() => Chest3D.Reset();
    public override void SaveWorldData(TagCompound tag) => Chest3D.Save(tag);
    public override void LoadWorldData(TagCompound tag) => Chest3D.Load(tag);
}
