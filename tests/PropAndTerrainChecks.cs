using System;
using System.Collections.Generic;
using System.Linq;
using Terraria;
using Terraria.ID;

namespace Terrarium3D.Tests;

// Backend 2: passive-prop spread, Jungle water overhangs, Living Tree profile.
// Fixtures are built on the synthetic world, then Reset both implementations.
public static class PropAndTerrainChecks
{
    private static void Fresh()
    {
        SyntheticWorld.Build();
        RefWorld3D.Reset();
        World3D.Reset();
    }

    private static int ZOf(float z) => (int)Math.Round(z - 0.5f);

    // Flat grass ground at y=110 (Dirt below), air above, for x in [x0..x1].
    private static void FlatGround(int x0, int x1)
    {
        for (int x = x0; x <= x1; x++)
        {
            for (int y = 100; y <= 109; y++)
            {
                SyntheticWorld.Clear(x, y);
                SyntheticWorld.Wall(x, y, (ushort)0);
            }
            SyntheticWorld.Set(x, 110, TileID.Grass);
            for (int y = 111; y <= 115; y++)
                SyntheticWorld.Set(x, y, TileID.Dirt);
        }
    }

    private static void SameProp(int tx, int ty, ushort type)
    {
        float a = RefWorld3D.GetPropZ(tx, ty, type), b = World3D.GetPropZ(tx, ty, type);
        Checks.Assert(a == b, $"GetPropZ({tx},{ty},{type}): Ref {a}, World {b}");
    }

    public static void PropSpread()
    {
        Fresh();
        Checks.Assert(World3D.Depth == 96 && World3D.HomeZ == 48, $"fixture needs Depth 96/HomeZ 48, got {World3D.Depth}/{World3D.HomeZ}");
        FlatGround(40, 120);

        // Grounded passive props on flat ground: hash candidates in rim
        // hills at the z edges are often blocked, so probing must find a
        // valid layer well away from HomeZ instead of collapsing to it.
        var zs = new List<int>();
        for (int x = 42; x <= 118; x += 2)
        {
            SyntheticWorld.Set(x, 109, TileID.Plants, (x % 4) * 18);
            SameProp(x, 109, TileID.Plants);
            int z = ZOf(World3D.GetPropZ(x, 109, TileID.Plants));
            zs.Add(z);
            Checks.Assert(z == World3D.HomeZ || (z >= 12 && z <= 83),
                $"Plants at {x} chose z={z}, outside [12..83] or HomeZ");
            if (z != World3D.HomeZ)
            {
                Checks.Assert(World3D.IsSolid(x, 110, z) && !World3D.IsSolid(x, 109, z),
                    $"Plants at {x} z={z} not grounded/open");
            }
        }
        Checks.Assert(zs.Count(z => z != World3D.HomeZ) >= 25,
            $"only {zs.Count(z => z != World3D.HomeZ)}/{zs.Count} Plants off HomeZ");
        Checks.Assert(zs.Any(z => z < World3D.HomeZ - 10) && zs.Any(z => z > World3D.HomeZ + 10),
            $"Plants z range [{zs.Min()}..{zs.Max()}] does not cover both sides of HomeZ");
        Checks.Assert(new HashSet<int>(zs).Count >= 15, $"Plants use only {new HashSet<int>(zs).Count} distinct z");

        // Trees on the same flat ground (root at Grass 110).
        var treeZs = new List<int>();
        for (int x = 44; x <= 116; x += 6)
        {
            for (int y = 103; y <= 109; y++) SyntheticWorld.Set(x, y, TileID.Trees);
            SameProp(x, 109, TileID.Trees);
            treeZs.Add(ZOf(World3D.GetPropZ(x, 109, TileID.Trees)));
        }
        Checks.Assert(treeZs.Count(z => z != World3D.HomeZ) >= 5,
            $"only {treeZs.Count(z => z != World3D.HomeZ)} Trees off HomeZ");
    }

    public static void PropMulti()
    {
        Fresh();
        FlatGround(40, 130);

        // Sunflower 2x4: every tile shares the bottom-left anchor's z.
        for (int col = 0; col < 2; col++)
            for (int row = 0; row < 4; row++)
                SyntheticWorld.Set(50 + col, 106 + row, TileID.Sunflower, col * 18, row * 18);
        float sunflowerZ = World3D.GetPropZ(50, 109, TileID.Sunflower);
        for (int col = 0; col < 2; col++)
            for (int row = 0; row < 4; row++)
            {
                SameProp(50 + col, 106 + row, TileID.Sunflower);
                Checks.Assert(World3D.GetPropZ(50 + col, 106 + row, TileID.Sunflower) == sunflowerZ,
                    $"Sunflower tile {col},{row} split from anchor z {sunflowerZ}");
            }

        // SmallPiles 2x1 and LargePiles 3x2 share one anchor z.
        SyntheticWorld.Set(60, 109, TileID.SmallPiles);
        SyntheticWorld.Set(61, 109, TileID.SmallPiles);
        Checks.Assert(World3D.GetPropZ(60, 109, TileID.SmallPiles) == World3D.GetPropZ(61, 109, TileID.SmallPiles),
            "SmallPiles columns split across z");
        SameProp(60, 109, TileID.SmallPiles);
        for (int col = 0; col < 3; col++)
        {
            SyntheticWorld.Set(70 + col, 108, TileID.LargePiles);
            SyntheticWorld.Set(70 + col, 109, TileID.LargePiles);
        }
        float largeZ = World3D.GetPropZ(70, 109, TileID.LargePiles);
        for (int col = 0; col < 3; col++)
            for (int row = 0; row < 2; row++)
            {
                SameProp(70 + col, 108 + row, TileID.LargePiles);
                Checks.Assert(World3D.GetPropZ(70 + col, 108 + row, TileID.LargePiles) == largeZ,
                    $"LargePiles tile {col},{row} split from anchor z {largeZ}");
            }

        // Vines hang from a Stone ceiling: all rows share the top anchor's z.
        for (int x = 80; x <= 85; x++)
        {
            SyntheticWorld.Set(x, 100, TileID.Stone);
            for (int y = 101; y <= 104; y++) SyntheticWorld.Set(x, y, TileID.Vines);
        }
        float vineZ = World3D.GetPropZ(80, 101, TileID.Vines);
        for (int y = 101; y <= 104; y++)
        {
            SameProp(80, y, TileID.Vines);
            Checks.Assert(World3D.GetPropZ(80, y, TileID.Vines) == vineZ,
                $"Vine row {y} split from top anchor z {vineZ}");
        }
        if (vineZ != World3D.HomeZ + 0.5f)
        {
            int z = ZOf(vineZ);
            Checks.Assert(z >= 12 && z <= 83, $"Vines chose z={z}, outside [12..83]");
            Checks.Assert(World3D.IsSolid(80, 100, z) && !World3D.IsSolid(80, 101, z),
                $"Vines at z={z} not hanging from solid ceiling");
        }

        // Stalactite 1x2 hangs from the ceiling too.
        SyntheticWorld.Set(90, 100, TileID.Stone);
        SyntheticWorld.Set(90, 101, TileID.Stalactite);
        SyntheticWorld.Set(90, 102, TileID.Stalactite);
        Checks.Assert(World3D.GetPropZ(90, 101, TileID.Stalactite) == World3D.GetPropZ(90, 102, TileID.Stalactite),
            "Stalactite rows split across z");
        SameProp(90, 101, TileID.Stalactite);
    }

    public static void JungleWater()
    {
        Fresh();
        // JungleGrass bank at y=110 (x 100..111), Mud below; water pool
        // x 112..120, y 110..112, Mud floor y=113, air y 108..109 above it.
        for (int x = 100; x <= 111; x++)
        {
            SyntheticWorld.Clear(x, 108);
            SyntheticWorld.Clear(x, 109);
            SyntheticWorld.Set(x, 110, TileID.JungleGrass);
            for (int y = 111; y <= 115; y++) SyntheticWorld.Set(x, y, TileID.Mud);
        }
        SyntheticWorld.Pool(112, 110, 120, 112, LiquidID.Water);
        for (int x = 112; x <= 120; x++)
        {
            SyntheticWorld.Clear(x, 108);
            SyntheticWorld.Clear(x, 109);
            SyntheticWorld.Set(x, 113, TileID.Mud);
            for (int y = 114; y <= 115; y++) SyntheticWorld.Set(x, y, TileID.Mud);
        }

        int floating = 0, firstX = -1, firstY = -1, firstZ = -1;
        for (int x = 95; x <= 125; x++)
            for (int y = 100; y <= 112; y++)
                for (int z = 0; z < World3D.Depth; z++)
                {
                    if (!World3D.TryGetTileType(x, y, z, out _)) continue;
                    if (y + 1 >= SyntheticWorld.Height) continue;
                    if (Main.tile[x, y + 1].LiquidAmount <= 0) continue;
                    if (!World3D.IsSolid(x, y + 1, z))
                    {
                        floating++;
                        if (firstX < 0) { firstX = x; firstY = y; firstZ = z; }
                    }
                }
        Checks.Assert(floating == 0,
            $"{floating} floating voxels directly above water (first {firstX},{firstY},{firstZ})");

        // Ref must agree over the fixture.
        for (int x = 95; x <= 125; x++)
            for (int y = 100; y <= 115; y++)
                for (int z = 0; z < World3D.Depth; z++)
                {
                    bool a = RefWorld3D.TryGetTileType(x, y, z, out ushort at);
                    bool b = World3D.TryGetTileType(x, y, z, out ushort bt);
                    Checks.Assert(a == b && at == bt,
                        $"JungleWater TryGetTileType({x},{y},{z}): Ref {a}/{at}, World {b}/{bt}");
                }
    }

    private static int SolidCount(int x, int y)
    {
        int n = 0;
        for (int z = 0; z < World3D.Depth; z++)
            if (World3D.IsSolid(x, y, z)) n++;
        return n;
    }

    public static void LivingTree()
    {
        Fresh();
        int g = SyntheticWorld.GroundY(320);
        Checks.Assert(World3D.Depth == 96, $"fixture needs Depth 96, got {World3D.Depth}");

        // Forest Living Tree (SyntheticWorld.LivingTree): finite rounded
        // trunk and canopy, not a 96-deep slab.
        int centreTrunk = SolidCount(317, g - 20);
        int edgeTrunk = SolidCount(315, g - 20);
        Checks.Assert(centreTrunk >= 10 && centreTrunk <= 40,
            $"centre trunk solid at {centreTrunk} z layers (want finite ~21)");
        Checks.Assert(edgeTrunk <= 3, $"edge trunk solid at {edgeTrunk} z layers (want thin)");
        Checks.Assert(!World3D.IsSolid(317, g - 20, 0) && !World3D.IsSolid(317, g - 20, World3D.Depth - 1),
            "trunk must not reach z edges");
        Checks.Assert(World3D.IsSolid(317, g - 20, World3D.HomeZ), "trunk must be solid at HomeZ");
        int centreLeaf = SolidCount(320, g - 36);
        int edgeLeaf = SolidCount(337, g - 36);
        int topLeaf = SolidCount(320, g - 46);
        Checks.Assert(centreLeaf >= 5 && centreLeaf <= 30,
            $"centre canopy solid at {centreLeaf} z layers (want finite dome)");
        Checks.Assert(edgeLeaf <= 2, $"edge canopy solid at {edgeLeaf} z layers");
        Checks.Assert(topLeaf <= 2, $"top canopy solid at {topLeaf} z layers");
        Checks.Assert(World3D.IsSolid(320, g - 36, World3D.HomeZ), "canopy centre must be solid at HomeZ");

        // Hollow interior shaft stays playable around HomeZ.
        for (int dz = -4; dz <= 4; dz++)
            Checks.Assert(!World3D.IsSolid(320, g - 10, World3D.HomeZ + dz),
                $"hollow shaft blocked at HomeZ{dz:+0;-0;+0}");
        Checks.Assert(World3D.IsSolid(320, g - 10, World3D.HomeZ - 5)
            && World3D.IsSolid(320, g - 10, World3D.HomeZ + 5),
            "hollow shaft flanks must seal at HomeZ±5");

        // Jungle LivingMahogany fixture: same profile rules.
        for (int y = 80; y <= 100; y++)
        {
            for (int x = 400; x <= 409; x++) SyntheticWorld.Set(x, y, TileID.LivingMahogany);
            for (int x = 403; x <= 406; x++)
            {
                SyntheticWorld.Clear(x, y);
                SyntheticWorld.Wall(x, y, WallID.LivingWoodUnsafe);
            }
        }
        for (int x = 387; x <= 421; x++)
            for (int y = 55; y <= 75; y++)
            {
                double u = (x - 404) / 17.0, v = (y - 65) / 10.0;
                if (u * u + v * v <= 1 && !Main.tile[x, y].HasTile)
                    SyntheticWorld.Set(x, y, TileID.LivingMahoganyLeaves);
            }
        int mahoganyCentre = SolidCount(402, 90);
        int mahoganyEdge = SolidCount(400, 90);
        Checks.Assert(mahoganyCentre >= 10 && mahoganyCentre <= 40,
            $"LivingMahogany centre solid at {mahoganyCentre} z layers");
        Checks.Assert(mahoganyEdge <= 3, $"LivingMahogany edge solid at {mahoganyEdge} z layers");
        int mahoganyLeaf = SolidCount(404, 65);
        Checks.Assert(mahoganyLeaf >= 5 && mahoganyLeaf <= 30,
            $"LivingMahoganyLeaves centre solid at {mahoganyLeaf} z layers");
        for (int dz = -4; dz <= 4; dz++)
            Checks.Assert(!World3D.IsSolid(404, 90, World3D.HomeZ + dz),
                $"LivingMahogany hollow shaft blocked at HomeZ{dz:+0;-0;+0}");
    }
}
