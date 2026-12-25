namespace Terrarium3D;

public enum BackgroundStyle
{
    CloseDiorama = 0,
    CurvedHorizonMist = 1,
    ElevatedClassicParallax = 2,
    HorizonAnchoredLayers = 3,
    TerracedBiomeRidges = 4
}

// Underground biome backdrop style. Today keeps the flat picture on the outer glass.
public enum UndergroundBackgroundStyle : byte
{
    Today = 0,
    ReliefRock = 1,
    BiomeHaze = 2,
    ParallaxLayers = 3
}

public enum WeaponVfxStyle
{
    TerrariaOriginal3D = 0,
    AstraCreative3D = 1
}

// Skin: every face is grass, with a ragged dirt edge against other blocks.
// Rim: sides and undersides are dirt, with grass along the edges that meet open air or
// grass round a corner, as the 2D game outlines a block.
// Wild: grass on top, of several kinds, with dirt sides it hangs over.
// Stripes: the same strip of the tile's sheet on every side.
public enum GrassStyle : byte
{
    Skin = 0,
    Rim = 1,
    Stripes = 2,
    Wild = 3
}
