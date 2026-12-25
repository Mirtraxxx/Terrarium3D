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

// How platforms look. Wood and Calm clear up where they are in the way, see PlatformClearing3D.
// Wood: thick, with the 2D sprite round its edge. Calm: a thin floor, nearly clear from below.
// Slats: two narrow boards a block with gaps, the first look.
public enum PlatformStyle : byte
{
    Wood = 0,
    Calm = 1,
    Slats = 2
}
