using Terraria;
using Terraria.ID;
using Terraria.ModLoader.IO;

namespace Terrarium3D.Tests;

// Two worlds created one after the other without entering the first: the game clears the
// world, generates it and saves it, twice. Then the second one is opened.
internal static class WorldSwitchChecks
{
    private const int X = 240, Y = 150;

    public static void CreatedInARow()
    {
        var sys = new TerrariumSystem();
        try
        {
            Create(sys, hill: true);
            TagCompound second = Create(sys, hill: false);

            sys.ClearWorld();
            Generate(hill: false);
            World3D.Reset(); // OnWorldLoad
            sys.LoadWorldData(second);
            Checks.Assert(!Natural3D.At(X, Y).HasTile,
                "the second world was saved with the first one's shape off the middle layer");
            string opened = Shape();
            World3D.Reset();
            Checks.Assert(opened == Shape(), "the second world's depth is not the one its own tiles give");
        }
        finally
        {
            World3D.Reset();
        }
    }

    private static string Shape()
    {
        var shape = new System.Text.StringBuilder();
        for (int x = X - 24; x <= X + 24; x++)
            for (int y = Y - 24; y <= Y + 24; y++)
                for (int z = 0; z < World3D.Depth; z += 5)
                    shape.Append(World3D.IsSolid(x, y, z) ? '#' : '.');
        return shape.ToString();
    }

    private static TagCompound Create(TerrariumSystem sys, bool hill)
    {
        sys.ClearWorld();
        Generate(hill);
        sys.PostWorldGen();
        var tag = new TagCompound();
        sys.SaveWorldData(tag);
        return tag;
    }

    // The same seed gives both worlds the same id.
    private static void Generate(bool hill)
    {
        SyntheticWorld.Build();
        for (int x = X - 20; x <= X + 20; x++)
            for (int y = Y - 20; y <= Y + 20; y++)
                if (hill)
                    SyntheticWorld.Set(x, y, TileID.Stone);
                else
                    SyntheticWorld.Clear(x, y);
    }
}
