using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace Terrarium3D.Tests;

public delegate void FillFn(int minTx, int minTy, int width, int height, ushort[] cells);
public delegate bool QueryFn(int tx, int ty, int z, out ushort type);

// The reference and the current World3D behind one shape, so an edit script is
// written once and run against both.
public sealed record VoxelApi(
    FillFn Fill,
    Func<int, int, int, bool> MineBlock,
    Func<int, int, int, bool> MinePlatform,
    Func<int, int, int, int, bool> PlaceBlock,
    Func<int, int, int, int, bool> PlaceProp,
    Func<int, int, int, bool> MineProp,
    Func<int, int, int, float, int> Crater,
    Action<int, int, int, List<Vector3>> Lights,
    Action<int, int> Notify,
    Action<int, int, int, int> NotifyRect,
    Action SaveLoad)
{
    public static readonly VoxelApi Reference = new(
        RefWorld3D.FillVoxels, RefWorld3D.MineBlock, RefWorld3D.MinePlatform, RefWorld3D.PlaceBlock,
        RefWorld3D.PlaceProp, RefWorld3D.MineOverrideProp, RefWorld3D.CarveSphereCrater,
        RefWorld3D.CollectNearbyLightProps,
        RefWorld3D.NotifyExternalTileEdit, RefWorld3D.NotifyExternalTileEdits,
        () =>
        {
            RefWorld3D.ExportOverrides(out var x, out var y, out var z, out var v);
            RefWorld3D.ImportOverrides(x, y, z, v);
        });

    public static readonly VoxelApi Current = new(
        World3D.FillVoxels, World3D.MineBlock, World3D.MinePlatform, (x, y, z, t) => World3D.PlaceBlock(x, y, z, t),
        World3D.PlaceProp, World3D.MineOverrideProp, World3D.CarveSphereCrater,
        World3D.CollectNearbyLightProps,
        World3D.NotifyExternalTileEdit, World3D.NotifyExternalTileEdits,
        () =>
        {
            World3D.ExportOverrides(out var x, out var y, out var z, out var v);
            World3D.ImportOverrides(x, y, z, v);
        });
}
