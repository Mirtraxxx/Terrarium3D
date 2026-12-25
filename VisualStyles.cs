namespace Terrarium3D;

public enum BackgroundStyle
{
    CloseDiorama = 0,
    CurvedHorizonMist = 1,
    ElevatedClassicParallax = 2,
    TerracedBiomeRidges = 3
}

// Underground biome backdrop style. Today keeps the flat picture on the outer glass.
public enum UndergroundBackgroundStyle : byte
{
    Today = 0,
    ReliefRock = 1
}

public enum WeaponVfxStyle
{
    TerrariaOriginal3D = 0,
    AstraCreative3D = 1
}

// What the open edges of natural ground do. Buildings are square in all three.
public enum GroundShape : byte
{
    Cubes = 0,
    Soft = 1,  // half a block down
    Ramps = 2  // a whole block down, 45 degrees
}

// Tuft: the game's own web picture. Round: webs spun like real ones.
public enum WebStyle : byte
{
    Tuft = 0,
    Round = 1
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

// Today: two thin slatted planks per block with gaps (default).
// Deck: continuous solid plank deck, full 8px (0.5) 2D sprite profile with end caps and brackets.
// Twin: continuous slim twin rails (5px wide, 4px tall, 37.5% open center slot).
// Grate: continuous open-window frame (2px rim / 4px shared joists, 12x12 open window = 56% see-through).
public enum PlatformStyle : byte
{
    Today = 0,
    Deck = 1,
    Twin = 2,
    Grate = 3,
    Planks = 4,
    Framed = 5,
    Airy = 6,
    OneWay = 7,
    Merged = 8,
    MergedClear = 9,
    Calm = 10,
    CalmClear = 11
}
