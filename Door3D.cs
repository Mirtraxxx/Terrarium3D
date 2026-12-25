using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Audio;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace Terrarium3D;

/// <summary>
/// Doors and tall gates placed off the middle layer. Each spans 3 (or 5) vertical
/// override cells on its Z layer, switching between ClosedDoor/OpenDoor (or
/// TallGateClosed/TallGateOpen) so World3D solidity and rendering follow naturally.
/// </summary>
public static class Door3D
{
    public sealed class DoorRecord
    {
        public int Tx, TopY, Z, Style, Height, ItemType, SwingDir;
        public ushort ClosedType, OpenType;
        public bool IsOpen;

        public ushort ActiveType => IsOpen ? OpenType : ClosedType;
        public bool Covers(int tx, int ty) => tx == Tx && ty >= TopY && ty < TopY + Height;
    }

    private const int SwingsToBreak = 3;
    private static readonly Dictionary<(int Tx, int TopY, int Z), DoorRecord> Placed = new();
    private static (int, int, int) _mining;
    private static int _swings;

    public static bool IsDoorTile(int type)
        => type is TileID.ClosedDoor or TileID.OpenDoor or TileID.TallGateClosed or TileID.TallGateOpen;

    public static bool IsClosedDoorTile(int type)
        => type is TileID.ClosedDoor or TileID.TallGateClosed;

    public static void Reset()
    {
        Placed.Clear();
        _swings = 0;
    }

    private static bool IsAlive(DoorRecord d)
        => d != null && World3D.TryGetOverride(d.Tx, d.TopY, d.Z, out ushort type)
            && (type == d.ClosedType || type == d.OpenType);

    public static bool Place(int tx, int ty, int z, int type, int style = 0, int itemType = 0)
    {
        if (!World3D.InBounds(tx, ty, z) || !IsClosedDoorTile(type))
            return false;

        if (z == World3D.Home(tx, ty))
        {
            bool ok = false;
            World3D.EditTiles(tx, ty, () =>
            {
                ok = WorldGen.PlaceTile(tx, ty, type, mute: true, forced: false, style: style);
            });
            if (!ok)
                return false;
            try { SoundEngine.PlaySound(SoundID.Dig); } catch { }
            return true;
        }

        int height = type == TileID.TallGateClosed ? 5 : 3;
        ushort closedType = (ushort)type;
        ushort openType = type == TileID.TallGateClosed ? TileID.TallGateOpen : TileID.OpenDoor;

        // Try vertical alignments containing ty, preferring ty as the bottom cell.
        int topY = -1;
        for (int offset = height - 1; offset >= 0; offset--)
        {
            int candidate = ty - offset;
            if (FitsDoorway(tx, candidate, z, height))
            {
                topY = candidate;
                break;
            }
        }
        if (topY < 0)
            return false;

        for (int r = 0; r < height; r++)
            World3D.SetPropCell(tx, topY + r, z, closedType);

        Placed[(tx, topY, z)] = new DoorRecord
        {
            Tx = tx, TopY = topY, Z = z,
            ClosedType = closedType, OpenType = openType,
            Style = style, Height = height, ItemType = itemType,
            IsOpen = false, SwingDir = 1
        };
        World3D.NotifyExternalTileEdits(tx - 1, topY - 1, tx + 1, topY + height);
        try { SoundEngine.PlaySound(SoundID.Dig); } catch { }
        return true;
    }

    private static bool FitsDoorway(int tx, int topY, int z, int height)
    {
        if (!World3D.InBounds(tx, topY - 1, z) || !World3D.InBounds(tx, topY + height, z))
            return false;
        if (!World3D.IsSolid(tx, topY - 1, z) || !World3D.IsSolid(tx, topY + height, z))
            return false;
        for (int r = 0; r < height; r++)
        {
            int y = topY + r;
            if (World3D.IsSolid(tx, y, z)
                || World3D.TryGetOverride(tx, y, z, out _)
                || Crafting3D.TryFindAt(tx, y, z, out _)
                || Chest3D.TryFindAt(tx, y, z, out _)
                || TryFindAt(tx, y, z, out _))
                return false;
        }
        return true;
    }

    public static bool TryFindAt(int tx, int ty, int z, out DoorRecord door)
    {
        door = null;
        if (z == World3D.HomeOf(tx, ty) || !World3D.InBounds(tx, ty, z))
            return false;

        for (int offset = 0; offset < 5; offset++)
        {
            int top = ty - offset;
            if (Placed.TryGetValue((tx, top, z), out DoorRecord d) && d.Covers(tx, ty) && IsAlive(d))
            {
                door = d;
                return true;
            }
        }

        // Legacy fallback: raw door overrides from an older save.
        if (World3D.TryGetOverride(tx, ty, z, out ushort ov) && IsDoorTile(ov))
        {
            bool gate = ov is TileID.TallGateClosed or TileID.TallGateOpen;
            ushort closed = gate ? TileID.TallGateClosed : TileID.ClosedDoor;
            ushort open = gate ? TileID.TallGateOpen : TileID.OpenDoor;
            int top = ty, bottom = ty;
            while (top > 0 && World3D.TryGetOverride(tx, top - 1, z, out ushort above) && above == ov)
                top--;
            while (bottom + 1 < Main.maxTilesY && World3D.TryGetOverride(tx, bottom + 1, z, out ushort below) && below == ov)
                bottom++;
            door = new DoorRecord
            {
                Tx = tx, TopY = top, Z = z,
                ClosedType = closed, OpenType = open,
                Height = bottom - top + 1,
                IsOpen = ov == open, SwingDir = 1
            };
            Placed[(tx, top, z)] = door;
            return true;
        }

        return false;
    }

    public static bool TryFindClosestInCone(Vector3 eye, Vector3 dirNorm, float maxDist,
        out DoorRecord best, out float bestDist)
    {
        best = null;
        bestDist = maxDist;
        if (Placed.Count == 0)
            return false;
        foreach (DoorRecord d in Placed.Values)
        {
            if (!IsAlive(d))
                continue;
            float cz = d.Z + 0.5f;
            if (MathF.Abs(cz - eye.Z) > bestDist + 1f
                || MathF.Abs(d.Tx + 0.5f - eye.X) > bestDist + 1f
                || MathF.Abs(-(d.TopY + d.Height * 0.5f) - eye.Y) > bestDist + d.Height)
                continue;
            for (int r = 0; r < d.Height; r++)
            {
                Vector3 pos = new(d.Tx + 0.5f, -(d.TopY + r + 0.5f), cz);
                Vector3 to = pos - eye;
                float dist = to.Length();
                if (dist > bestDist || dist < 0.001f)
                    continue;
                if (Vector3.Dot(to / dist, dirNorm) <= 0.85f)
                    continue;
                best = d;
                bestDist = dist;
            }
        }
        return best != null;
    }

    public static bool TryRayHit(Vector3 eye, Vector3 dirNorm, float maxDist,
        out DoorRecord best, out float bestT)
    {
        best = null;
        bestT = maxDist;
        if (Placed.Count == 0)
            return false;
        foreach (DoorRecord d in Placed.Values)
        {
            if (!IsAlive(d))
                continue;
            Vector3 min = new(d.Tx, -(d.TopY + d.Height), d.Z);
            Vector3 max = new(d.Tx + 1f, -d.TopY, d.Z + 1f);
            if (!Interact3D.RayIntersectsBox(eye, dirNorm, min, max, out float tEnter) || tEnter > bestT)
                continue;
            best = d;
            bestT = tEnter;
        }
        return best != null;
    }

    public static bool Toggle(int tx, int ty, int z, int direction = 1)
    {
        if (!TryFindAt(tx, ty, z, out DoorRecord d))
            return false;
        return d.IsOpen ? Close(d, forced: false) : Open(d, direction);
    }

    public static bool Open(int tx, int ty, int z, int direction = 1)
        => TryFindAt(tx, ty, z, out DoorRecord d) && Open(d, direction);

    public static bool Open(DoorRecord d, int direction = 1)
    {
        if (d == null || !IsAlive(d) || d.IsOpen)
            return false;
        int dir = direction < 0 ? -1 : 1;
        if (d.ClosedType == TileID.ClosedDoor)
        {
            if (!SwingClear(d.Tx + dir, d.TopY, d.Z, d.Height))
            {
                dir = -dir;
                if (!SwingClear(d.Tx + dir, d.TopY, d.Z, d.Height))
                    return false;
            }
        }
        d.IsOpen = true;
        d.SwingDir = dir;
        for (int r = 0; r < d.Height; r++)
            World3D.SetPropCell(d.Tx, d.TopY + r, d.Z, d.OpenType);
        World3D.NotifyExternalTileEdits(d.Tx - 1, d.TopY - 1, d.Tx + 1, d.TopY + d.Height);
        try { SoundEngine.PlaySound(SoundID.DoorOpen); } catch { }
        return true;
    }

    private static bool SwingClear(int x, int topY, int z, int height)
    {
        for (int r = 0; r < height; r++)
            if (!World3D.InBounds(x, topY + r, z) || World3D.IsSolid(x, topY + r, z))
                return false;
        return true;
    }

    public static bool Close(int tx, int ty, int z, bool forced = false)
        => TryFindAt(tx, ty, z, out DoorRecord d) && Close(d, forced);

    public static bool Close(DoorRecord d, bool forced = false)
    {
        if (d == null || !IsAlive(d) || !d.IsOpen)
            return false;
        if (!forced && IsBlockedByBody(d))
            return false;
        d.IsOpen = false;
        for (int r = 0; r < d.Height; r++)
            World3D.SetPropCell(d.Tx, d.TopY + r, d.Z, d.ClosedType);
        World3D.NotifyExternalTileEdits(d.Tx - 1, d.TopY - 1, d.Tx + 1, d.TopY + d.Height);
        try { SoundEngine.PlaySound(SoundID.DoorClosed); } catch { }
        return true;
    }

    private static bool IsBlockedByBody(DoorRecord d)
    {
        float minX = d.Tx, maxX = d.Tx + 1f;
        float minY = -(d.TopY + d.Height), maxY = -d.TopY;
        float minZ = d.Z, maxZ = d.Z + 1f;

        Player3D body = TerrariumSystem.Player;
        if (body.Position.X + Player3D.HalfWidth > minX && body.Position.X - Player3D.HalfWidth < maxX
            && body.Position.Y + Player3D.Height > minY && body.Position.Y < maxY
            && body.Position.Z + Player3D.HalfWidth > minZ && body.Position.Z - Player3D.HalfWidth < maxZ)
            return true;

        return Enemy3D.AnyMobInBox(minX, maxX, minY, maxY, minZ, maxZ);
    }

    public static bool BreakAt(int tx, int ty, int z)
        => TryFindAt(tx, ty, z, out DoorRecord d) && Break(d);

    public static bool Break(DoorRecord d)
    {
        if (d == null || !IsAlive(d))
            return false;
        Placed.Remove((d.Tx, d.TopY, d.Z));
        for (int r = 0; r < d.Height; r++)
            World3D.ClearPropCell(d.Tx, d.TopY + r, d.Z);
        Item3D.RecordDropHint(d.Tx + 0.5f, -(d.TopY + d.Height * 0.5f), d.Z + 0.5f);
        int drop = d.ItemType > 0 ? d.ItemType : ResolveDropItem(d.ClosedType, d.Style);
        Placing3D.Spawn(d.Tx, d.TopY + d.Height - 1, drop, 1);
        World3D.NotifyExternalTileEdits(d.Tx - 1, d.TopY - 1, d.Tx + 1, d.TopY + d.Height);
        try { SoundEngine.PlaySound(SoundID.Dig); } catch { }
        return true;
    }

    public static bool TryMine(Vector3 eye, Vector3 dir, float maxDist, bool instant = false)
    {
        for (float t = 0.2f; t <= maxDist; t += 0.1f)
        {
            Vector3 p = eye + dir * t;
            if (!TryFindAt((int)MathF.Floor(p.X), (int)MathF.Floor(-p.Y), (int)MathF.Floor(p.Z), out DoorRecord d))
                continue;
            var key = (d.Tx, d.TopY, d.Z);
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
            return Break(d);
        }
        return false;
    }

    private static int ResolveDropItem(ushort closedType, int style)
    {
        int drop = TileLoader.GetItemDropFromTypeAndStyle(closedType, style);
        if (drop > 0)
            return drop;
        return closedType == TileID.TallGateClosed ? ItemID.TallGate : ItemID.WoodenDoor;
    }

    public static void Save(TagCompound tag)
    {
        var list = new List<TagCompound>();
        foreach (DoorRecord d in Placed.Values)
        {
            if (!IsAlive(d))
                continue;
            var entry = new TagCompound
            {
                ["x"] = d.Tx,
                ["y"] = d.TopY,
                ["z"] = d.Z,
                ["closed"] = TileID.Search.GetName(d.ClosedType),
                ["openType"] = TileID.Search.GetName(d.OpenType),
                ["style"] = d.Style,
                ["h"] = d.Height,
                ["open"] = (byte)(d.IsOpen ? 1 : 0),
                ["swing"] = d.SwingDir
            };
            if (d.ItemType > 0)
                entry["item"] = ItemID.Search.GetName(d.ItemType);
            list.Add(entry);
        }
        if (list.Count > 0)
            tag["doors"] = list;
    }

    public static void Load(TagCompound tag)
    {
        Reset();
        if (!tag.ContainsKey("doors"))
            return;
        foreach (TagCompound entry in tag.GetList<TagCompound>("doors"))
        {
            int tx = entry.GetInt("x"), topY = entry.GetInt("y"), z = entry.GetInt("z");
            if (!World3D.InBounds(tx, topY, z))
                continue;
            if (!TileID.Search.TryGetId(entry.GetString("closed"), out int closed))
                continue;
            if (!TileID.Search.TryGetId(entry.GetString("openType"), out int open))
                continue;
            int itemType = entry.ContainsKey("item") && ItemID.Search.TryGetId(entry.GetString("item"), out int id) ? id : 0;
            Placed[(tx, topY, z)] = new DoorRecord
            {
                Tx = tx, TopY = topY, Z = z,
                ClosedType = (ushort)closed, OpenType = (ushort)open,
                Style = entry.GetInt("style"),
                Height = Math.Max(1, entry.GetInt("h")),
                IsOpen = entry.GetByte("open") != 0,
                SwingDir = entry.GetInt("swing") < 0 ? -1 : 1,
                ItemType = itemType
            };
        }
    }
}

public sealed class Door3DSystem : ModSystem
{
    public override void ClearWorld() => Door3D.Reset();
    public override void SaveWorldData(TagCompound tag) => Door3D.Save(tag);
    public override void LoadWorldData(TagCompound tag) => Door3D.Load(tag);
}
