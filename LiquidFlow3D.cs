using System;
using System.Collections.Generic;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader.IO;

namespace Terrarium3D;

// Sparse overrides over the static baseline (Main.tile on HomeZ, SkyIsland3D
// water, World3D solidity and ocean dips). Only cells whose liquid changed
// through a 3D edit are stored; settled worlds have an empty frontier and
// Step() does no work. HomeZ itself stays 100% vanilla.
public static class LiquidFlow3D
{
    private const long TyStride = 256L;
    private const long TxStride = 65536L * 256L;
    private const int FrontierCap = 8192;

    private static readonly Dictionary<long, (byte Type, byte Amount)> _overrides = new();
    private static readonly Dictionary<long, int> _columnCounts = new();
    private static readonly Dictionary<long, int> _columnEntryCounts = new();
    private static readonly Queue<(int X, int Y, int Z)> _frontier = new();
    private static readonly HashSet<long> _inQueue = new();

    public static int Version { get; private set; }
    // The columns whose liquid changed since the mesh last took them, or all of them.
    internal static readonly HashSet<(int X, int Y)> Changed = new();
    internal static bool AllChanged { get; private set; } = true;

    internal static void ClearChanged()
    {
        Changed.Clear();
        AllChanged = false;
    }

    public static int FrontierCount => _frontier.Count;
    public static int OverrideCount => _overrides.Count;
    public static bool HasAnyOverrides => _overrides.Count > 0;

    private static long Key(int tx, int ty, int z) => (long)tx * TxStride + (long)ty * TyStride + z;
    private static long ColumnKey(long key) => key >> 8;
    private static long ColumnKey(int tx, int ty) => (long)tx * 65536 + ty;

    // Non-zero-amount overrides in a column: O(1).
    public static bool ColumnHasLiquid(int tx, int ty)
        => _columnCounts.TryGetValue(ColumnKey(tx, ty), out int count) && count > 0;

    // Any override entry in a column, including a drained (0, 0).
    public static bool ColumnHasOverride(int tx, int ty)
        => _columnEntryCounts.TryGetValue(ColumnKey(tx, ty), out int count) && count > 0;

    public static bool ColumnHasAnyOverride(int tx, int ty) => ColumnHasOverride(tx, ty);

    // Static liquid at a cell with no override: HomeZ is live Main.tile,
    // sky islands use SkyIsland3D, otherwise Main.tile liquid through an
    // open voxel, else an ocean dip. Returns amount 0..255.
    public static int Baseline(int x, int y, int z, out byte type)
    {
        type = (byte)LiquidID.Water;
        if (x < 0 || x >= Main.maxTilesX || y < 0 || y >= Main.maxTilesY || z < 0 || z >= World3D.Depth)
            return 0;
        if (z == World3D.Home(x, y))
        {
            Tile t = Main.tile[x, y];
            if (t.LiquidAmount == 0) return 0;
            type = (byte)t.LiquidType;
            return t.LiquidAmount;
        }
        if (SkyIsland3D.IsInsideIsland(x, y))
        {
            if (SkyIsland3D.TryGetWater(x, y, z, out int st, out float sf))
            {
                type = (byte)st;
                return Math.Clamp((int)MathF.Round(sf * 255f), 0, 255);
            }
            return 0;
        }
        if (Beehive3D.TryQueryLiquid(x, y, z, out bool hasHoney, out int ht, out float hf))
        {
            if (!hasHoney) return 0;
            type = (byte)ht;
            return Math.Clamp((int)MathF.Round(hf * 255f), 0, 255);
        }
        if (World3D.IsSolid(x, y, z)) return 0;
        Tile tile = Main.tile[x, y];
        if (tile.LiquidAmount > 0 && !Relief3D.Dry(x, y, z, World3D.Depth))
        {
            type = (byte)tile.LiquidType;
            return tile.LiquidAmount;
        }
        if (Liquid3D.TryGetOceanDipWater(x, y, z, out _))
        {
            type = (byte)LiquidID.Water;
            return 255;
        }
        return 0;
    }

    public static bool TryGet(int x, int y, int z, out int liquidType, out float fillHeight)
    {
        liquidType = LiquidID.Water;
        fillHeight = 0;
        if (x < 0 || x >= Main.maxTilesX || y < 0 || y >= Main.maxTilesY || z < 0 || z >= World3D.Depth)
            return false;
        if (z == World3D.Home(x, y))
        {
            Tile t = Main.tile[x, y];
            if (t.LiquidAmount == 0) return false;
            liquidType = t.LiquidType;
            fillHeight = t.LiquidAmount / 255f;
            return true;
        }
        if (_overrides.TryGetValue(Key(x, y, z), out var ov))
        {
            if (ov.Amount == 0) return false;
            liquidType = ov.Type;
            fillHeight = ov.Amount / 255f;
            return true;
        }
        int amount = Baseline(x, y, z, out byte bt);
        if (amount == 0) return false;
        liquidType = bt;
        fillHeight = amount / 255f;
        return true;
    }

    // Stores (type, amount). Draining to 0 keeps a (0, 0) entry when the
    // baseline would otherwise regenerate the cell; only a zero baseline
    // removes the key. Keeps _columnCounts / _columnEntryCounts exact.
    public static void SetCell(int x, int y, int z, byte type, byte amount)
    {
        long key = Key(x, y, z);
        bool existed = _overrides.TryGetValue(key, out var old);
        if (existed && amount > 0 && old.Type == type && old.Amount == amount)
            return;
        if (!existed && amount == 0 && Baseline(x, y, z, out _) == 0)
            return;

        long col = ColumnKey(key);
        int oldAmount = existed ? old.Amount : 0;
        if (oldAmount == 0 && amount > 0)
            _columnCounts[col] = _columnCounts.TryGetValue(col, out int c) ? c + 1 : 1;
        else if (oldAmount > 0 && amount == 0)
        {
            int c = _columnCounts.TryGetValue(col, out int v) ? v - 1 : 0;
            if (c > 0) _columnCounts[col] = c; else _columnCounts.Remove(col);
        }

        if (amount == 0 && Baseline(x, y, z, out _) == 0)
        {
            if (existed)
            {
                _overrides.Remove(key);
                int e = _columnEntryCounts.TryGetValue(col, out int v) ? v - 1 : 0;
                if (e > 0) _columnEntryCounts[col] = e; else _columnEntryCounts.Remove(col);
            }
        }
        else
        {
            if (!existed)
                _columnEntryCounts[col] = _columnEntryCounts.TryGetValue(col, out int v) ? v + 1 : 1;
            _overrides[key] = (type, amount);
        }
        Version++;
        if (!AllChanged && Changed.Add((x, y)) && Changed.Count > FrontierCap)
            AllChanged = true;
    }

    private static bool InFlowBounds(int x, int y, int z)
        => x >= 0 && x < Main.maxTilesX && y >= 0 && y < Main.maxTilesY
            && z >= 1 && z <= World3D.Depth - 2 && z != World3D.Home(x, y);

    private static void Enqueue(int x, int y, int z)
    {
        if (!InFlowBounds(x, y, z)) return;
        long key = Key(x, y, z);
        if (_inQueue.Contains(key) || _frontier.Count >= FrontierCap) return;
        _frontier.Enqueue((x, y, z));
        _inQueue.Add(key);
    }

    private static void EnqueueIfWet(int x, int y, int z)
    {
        if (!InFlowBounds(x, y, z)) return;
        if (!TryGet(x, y, z, out int type, out float fill)) return;
        long key = Key(x, y, z);
        if (!_overrides.ContainsKey(key))
            SetCell(x, y, z, (byte)type, (byte)Math.Clamp((int)MathF.Round(fill * 255f), 0, 255));
        Enqueue(x, y, z);
    }

    // A voxel was mined, placed or carved. HomeZ is left to vanilla; the
    // edited voxel and its 6 neighbours are considered for flow.
    public static void NotifyEdit(int tx, int ty, int z)
    {
        if (InFlowBounds(tx, ty, z) && World3D.IsSolid(tx, ty, z))
        {
            // Became solid: clear any liquid it held, keep (0, 0) if the
            // baseline would regenerate it. Neighbours are handled below.
            SetCell(tx, ty, z, 0, 0);
        }
        EnqueueIfWet(tx, ty, z);
        EnqueueIfWet(tx - 1, ty, z);
        EnqueueIfWet(tx + 1, ty, z);
        EnqueueIfWet(tx, ty - 1, z);
        EnqueueIfWet(tx, ty + 1, z);
        EnqueueIfWet(tx, ty, z - 1);
        EnqueueIfWet(tx, ty, z + 1);
    }

    // One tick of gravity-first, hysteresis horizontal flow. Budget cells.
    public static void Step(int budget = 64)
    {
        for (int n = 0; n < budget && _frontier.Count > 0; n++)
        {
            var (x, y, z) = _frontier.Dequeue();
            _inQueue.Remove(Key(x, y, z));
            if (!InFlowBounds(x, y, z) || World3D.IsSolid(x, y, z)) continue;
            if (!TryGet(x, y, z, out int srcType, out float srcFill)) continue;
            int srcAmount = Math.Clamp((int)MathF.Round(srcFill * 255f), 0, 255);
            if (srcAmount == 0) continue;

            // Gravity first: platforms are not floors (IsSolid excludes them).
            bool belowOut = y + 1 >= Main.maxTilesY - 1;
            if (!belowOut && !World3D.IsSolid(x, y + 1, z))
            {
                int dstAmount = 0, dstType = srcType;
                if (TryGet(x, y + 1, z, out int dt, out float df))
                {
                    dstAmount = Math.Clamp((int)MathF.Round(df * 255f), 0, 255);
                    dstType = dt;
                }
                if ((dstAmount == 0 || dstType == srcType) && dstAmount < 255)
                {
                    int move = Math.Min(srcAmount, 255 - dstAmount);
                    if (move > 0)
                    {
                        SetCell(x, y + 1, z, (byte)srcType, (byte)(dstAmount + move));
                        SetCell(x, y, z, (byte)srcType, (byte)(srcAmount - move));
                        Enqueue(x, y + 1, z);
                        if (srcAmount - move > 0) Enqueue(x, y, z);
                        EnqueueIfWet(x, y - 1, z);
                        EnqueueIfWet(x - 1, y, z);
                        EnqueueIfWet(x + 1, y, z);
                        EnqueueIfWet(x, y, z - 1);
                        EnqueueIfWet(x, y, z + 1);
                    }
                    continue;
                }
            }

            // Horizontal only when blocked below and well above hysteresis.
            if (srcAmount < 16) continue;
            bool blockedBelow = belowOut || World3D.IsSolid(x, y + 1, z);
            if (!blockedBelow && TryGet(x, y + 1, z, out int bt, out float bf)
                && bt == srcType && Math.Clamp((int)MathF.Round(bf * 255f), 0, 255) >= 255)
                blockedBelow = true;
            if (!blockedBelow) continue;

            int bestAmount = int.MaxValue, bestX = 0, bestY = 0, bestZ = 0;
            foreach (var (nx, ny, nz) in new[] { (x - 1, y, z), (x + 1, y, z), (x, y, z - 1), (x, y, z + 1) })
            {
                if (!InFlowBounds(nx, ny, nz) || World3D.IsSolid(nx, ny, nz)) continue;
                int amt = 0;
                if (TryGet(nx, ny, nz, out int dt, out float df))
                {
                    if (dt != srcType) continue;
                    amt = Math.Clamp((int)MathF.Round(df * 255f), 0, 255);
                }
                if (amt < bestAmount) { bestAmount = amt; bestX = nx; bestY = ny; bestZ = nz; }
            }
            if (bestAmount == int.MaxValue || srcAmount - bestAmount < 16) continue;
            int move2 = Math.Max(8, (srcAmount - bestAmount) / 2);
            SetCell(bestX, bestY, bestZ, (byte)srcType, (byte)(bestAmount + move2));
            SetCell(x, y, z, (byte)srcType, (byte)(srcAmount - move2));
            Enqueue(bestX, bestY, bestZ);
            Enqueue(x, y, z);
            EnqueueIfWet(x, y - 1, z);
        }
    }

    public static void Reset()
    {
        _overrides.Clear();
        _columnCounts.Clear();
        _columnEntryCounts.Clear();
        _frontier.Clear();
        _inQueue.Clear();
        Version = 0;
        AllChanged = true;
    }

    public static void SaveWorldData(TagCompound tag)
    {
        if (_overrides.Count == 0) return;
        int[] xs = new int[_overrides.Count], ys = new int[_overrides.Count], zs = new int[_overrides.Count];
        int[] types = new int[_overrides.Count], amts = new int[_overrides.Count];
        int i = 0;
        foreach (var pair in _overrides)
        {
            long k = pair.Key;
            xs[i] = (int)(k / TxStride);
            long rem = k % TxStride;
            ys[i] = (int)(rem / TyStride);
            zs[i] = (int)(rem % TyStride);
            types[i] = pair.Value.Type;
            amts[i] = pair.Value.Amount;
            i++;
        }
        tag["flowXs"] = xs;
        tag["flowYs"] = ys;
        tag["flowZs"] = zs;
        tag["flowTypes"] = types;
        tag["flowAmts"] = amts;
    }

    public static void LoadWorldData(TagCompound tag)
    {
        if (!tag.ContainsKey("flowXs") || !tag.ContainsKey("flowYs") || !tag.ContainsKey("flowZs")
            || !tag.ContainsKey("flowTypes") || !tag.ContainsKey("flowAmts"))
        {
            Reset();
            return;
        }
        int[] xs = (int[])tag["flowXs"];
        int[] ys = (int[])tag["flowYs"];
        int[] zs = (int[])tag["flowZs"];
        int[] types = (int[])tag["flowTypes"];
        int[] amts = (int[])tag["flowAmts"];
        _overrides.Clear();
        _columnCounts.Clear();
        _columnEntryCounts.Clear();
        _frontier.Clear();
        _inQueue.Clear();
        int n = Math.Min(Math.Min(xs.Length, ys.Length), Math.Min(zs.Length, Math.Min(types.Length, amts.Length)));
        for (int i = 0; i < n; i++)
            if (World3D.InBounds(xs[i], ys[i], zs[i]) && zs[i] != World3D.Home(xs[i], ys[i]))
                SetCell(xs[i], ys[i], zs[i], (byte)types[i], (byte)amts[i]);
    }
}
