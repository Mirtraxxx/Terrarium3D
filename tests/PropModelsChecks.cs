using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.ID;
using Layer = Terrarium3D.Renderer3D.Layer;

namespace Terrarium3D.Tests;

// Sprite-based 3D prop models (pots, chests, doors): distinct art per style, round pots,
// bounds never exceeding today's models, and chest lid animation capture.
public static class PropModelsChecks
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic
        | BindingFlags.Static | BindingFlags.Instance;

    private static (Texture2D Tex, Color[] Pixels) LoadFakeSheet(string name)
    {
        var (pixels, width) = ((Color[], int))typeof(GrassTopChecks).GetMethod("Xnb", Any)
            .Invoke(null, new object[] { name });
        int height = pixels.Length / width;
        var tex = (Texture2D)RuntimeHelpers.GetUninitializedObject(typeof(Texture2D));
        GC.SuppressFinalize(tex);
        typeof(Texture2D).GetProperty("Width").GetSetMethod(true).Invoke(tex, new object[] { width });
        typeof(Texture2D).GetProperty("Height").GetSetMethod(true).Invoke(tex, new object[] { height });
        return (tex, pixels);
    }

    private static List<VertexPositionColorTexture> Collect(Renderer3D renderer,
        float x0, float x1, float y0, float y1, float z0, float z1, params Layer[] layers)
    {
        var result = new List<VertexPositionColorTexture>();
        foreach (var chunk in renderer.Chunks)
        {
            if (chunk.CpuVertices == null) continue;
            foreach (var range in chunk.Ranges)
            {
                if (!layers.Contains(range.Layer)) continue;
                for (int i = range.Start; i < range.Start + range.Count; i++)
                {
                    var v = chunk.CpuVertices[i];
                    if (v.Position.X >= x0 && v.Position.X <= x1
                        && v.Position.Y >= y0 && v.Position.Y <= y1
                        && v.Position.Z >= z0 && v.Position.Z <= z1)
                        result.Add(v);
                }
            }
        }
        return result;
    }

    private static HashSet<(int U, int V)> UvSignature(List<VertexPositionColorTexture> verts, Texture2D tex)
    {
        var sig = new HashSet<(int, int)>();
        foreach (var v in verts)
            sig.Add(((int)MathF.Round(v.TextureCoordinate.X * tex.Width),
                     (int)MathF.Round(v.TextureCoordinate.Y * tex.Height)));
        return sig;
    }

    public static void Run()
    {
        SyntheticWorld.Build();
        if (typeof(Terraria.ObjectData.TileObjectData).GetField("_data", Any).GetValue(null) == null)
            Terraria.ObjectData.TileObjectData.Initialize();

        // Flat floor at y=110 with open air above.
        for (int x = 30; x <= 140; x++)
        {
            for (int y = 100; y <= 109; y++)
            {
                SyntheticWorld.Clear(x, y);
                SyntheticWorld.Wall(x, y, 0);
            }
            SyntheticWorld.Set(x, 110, TileID.StoneSlab);
        }

        // Two pot styles (Forest=0, Ice=3)
        int potAx = 40, potBx = 52;
        for (int c = 0; c < 2; c++)
            for (int r = 0; r < 2; r++)
            {
                SyntheticWorld.Set(potAx + c, 108 + r, TileID.Pots, c * 18, r * 18);
                SyntheticWorld.Set(potBx + c, 108 + r, TileID.Pots, c * 18, 3 * 36 + r * 18);
            }

        // Two chest styles (Wood=0, Gold=1)
        int chestAx = 68, chestBx = 80;
        for (int c = 0; c < 2; c++)
            for (int r = 0; r < 2; r++)
            {
                SyntheticWorld.Set(chestAx + c, 108 + r, TileID.Containers, c * 18, r * 18);
                SyntheticWorld.Set(chestBx + c, 108 + r, TileID.Containers, 36 + c * 18, r * 18);
            }

        // Two closed door styles (Wood=0, Ebonwood=1)
        int doorAx = 96, doorBx = 108;
        for (int r = 0; r < 3; r++)
        {
            SyntheticWorld.Set(doorAx, 107 + r, TileID.ClosedDoor, 0, r * 18);
            SyntheticWorld.Set(doorBx, 107 + r, TileID.ClosedDoor, 0, 54 + r * 18);
        }

        World3D.Reset();

        var potSheet = LoadFakeSheet("Tiles_28");
        var chestSheet = LoadFakeSheet("Tiles_21");
        var openDoorSheet = LoadFakeSheet("Tiles_11");
        var pixelMap = new Dictionary<Texture2D, Color[]>
        {
            [potSheet.Tex] = potSheet.Pixels,
            [chestSheet.Tex] = chestSheet.Pixels,
            [openDoorSheet.Tex] = openDoorSheet.Pixels,
        };

        var renderer = RendererChecks.NewRenderer();
        var tiles = (Dictionary<ushort, Texture2D>)typeof(Renderer3D).GetField("_tileTextures", Any).GetValue(renderer);
        tiles[TileID.Pots] = potSheet.Tex;
        tiles[TileID.Containers] = chestSheet.Tex;
        tiles[TileID.OpenDoor] = openDoorSheet.Tex;
        if (typeof(Renderer3D).GetField("PropModels", Any)?.GetValue(renderer) is { } propModels)
            propModels.GetType().GetField("ReadSheet", Any)
                ?.SetValue(propModels, (Func<Texture2D, Color[]>)(tex => pixelMap.GetValueOrDefault(tex)));

        try
        {
            RendererChecks.Settle(renderer, RendererChecks.View(74, 108, false));

            // 1. Pots: different art, round (> 4 angles), within bounds.
            float potAz = World3D.GetPropZ(potAx, 108, TileID.Pots, out _);
            float potBz = World3D.GetPropZ(potBx, 108, TileID.Pots, out _);
            var potAVerts = Collect(renderer, potAx - 1f, potAx + 3f, -111f, -107f, potAz - 2f, potAz + 2f, Layer.Models);
            var potBVerts = Collect(renderer, potBx - 1f, potBx + 3f, -111f, -107f, potBz - 2f, potBz + 2f, Layer.Models);
            Checks.Assert(potAVerts.Count > 0 && potBVerts.Count > 0, "pot meshes missing");
            var potASig = UvSignature(potAVerts, potSheet.Tex);
            var potBSig = UvSignature(potBVerts, potSheet.Tex);
            Checks.Assert(potASig.Count > 1 && !potASig.SetEquals(potBSig),
                $"two pot styles gave identical art (A={potASig.Count}, B={potBSig.Count})");

            // Check roundness: vertices around the pot center at more than 4 angles.
            var angles = new HashSet<int>();
            float pcx = potAx + 1f;
            foreach (var v in potAVerts)
            {
                float dx = v.Position.X - pcx, dz = v.Position.Z - potAz;
                if (dx * dx + dz * dz < 0.01f) continue;
                angles.Add((int)MathF.Round(MathF.Atan2(dz, dx) * 20f));
            }
            Checks.Assert(angles.Count > 4, $"pot is not round: only {angles.Count} distinct angles");

            // Check bounds against today's pot (radius <= 0.74, height <= 1.69 above y=-110).
            foreach (var (name, verts, px, pz) in new[] { ("potA", potAVerts, potAx, potAz), ("potB", potBVerts, potBx, potBz) })
            {
                foreach (var v in verts)
                {
                    Checks.Assert(v.Position.X >= px - 0.01f && v.Position.X <= px + 2.01f, $"{name} X out of cells: {v.Position.X}");
                    Checks.Assert(v.Position.Y >= -110.01f && v.Position.Y <= -110f + 1.70f, $"{name} Y exceeds today: {v.Position.Y}");
                    Checks.Assert(MathF.Abs(v.Position.Z - pz) <= 0.75f, $"{name} Z exceeds today: {MathF.Abs(v.Position.Z - pz)}");
                }
            }

            // 2. Chests: different art, within bounds, lid captured.
            float chestAz = World3D.GetPropZ(chestAx, 108, TileID.Containers, out _);
            float chestBz = World3D.GetPropZ(chestBx, 108, TileID.Containers, out _);
            var chestAVerts = Collect(renderer, chestAx - 1f, chestAx + 3f, -111f, -107f, chestAz - 2f, chestAz + 2f, Layer.Models);
            var chestBVerts = Collect(renderer, chestBx - 1f, chestBx + 3f, -111f, -107f, chestBz - 2f, chestBz + 2f, Layer.Models);
            Checks.Assert(chestAVerts.Count > 0 && chestBVerts.Count > 0, "chest meshes missing");
            var chestASig = UvSignature(chestAVerts, chestSheet.Tex);
            var chestBSig = UvSignature(chestBVerts, chestSheet.Tex);
            Checks.Assert(chestASig.Count > 1 && !chestASig.SetEquals(chestBSig),
                $"two chest styles gave identical art (A={chestASig.Count}, B={chestBSig.Count})");

            foreach (var (name, verts, cx, cz) in new[] { ("chestA", chestAVerts, chestAx, chestAz), ("chestB", chestBVerts, chestBx, chestBz) })
            {
                foreach (var v in verts)
                {
                    Checks.Assert(v.Position.X >= cx + 0.06f && v.Position.X <= cx + 1.94f, $"{name} X exceeds today: {v.Position.X}");
                    Checks.Assert(v.Position.Y >= -110.01f && v.Position.Y <= -110f + 1.31f, $"{name} Y exceeds today: {v.Position.Y}");
                    Checks.Assert(MathF.Abs(v.Position.Z - cz) <= 0.715f, $"{name} Z exceeds today: {MathF.Abs(v.Position.Z - cz)}");
                }
            }

            bool lidA = renderer.Chunks.Any(c => c.Parts.Any(p => p.Lid && p.X == chestAx && p.Y == 108 && p.Count > 0));
            bool lidB = renderer.Chunks.Any(c => c.Parts.Any(p => p.Lid && p.X == chestBx && p.Y == 108 && p.Count > 0));
            Checks.Assert(lidA && lidB, $"chest lid not captured (A={lidA}, B={lidB})");

            // 3. Doors: different art, within bounds.
            int doorAz = World3D.HomeOf(doorAx, 109);
            int doorBz = World3D.HomeOf(doorBx, 109);
            var doorAVerts = Collect(renderer, doorAx - 0.5f, doorAx + 1.5f, -110.5f, -106.5f, doorAz - 1.5f, doorAz + 2.5f, Layer.Prop, Layer.Models);
            var doorBVerts = Collect(renderer, doorBx - 0.5f, doorBx + 1.5f, -110.5f, -106.5f, doorBz - 1.5f, doorBz + 2.5f, Layer.Prop, Layer.Models);
            Checks.Assert(doorAVerts.Count > 0 && doorBVerts.Count > 0, "door meshes missing");
            var doorASig = UvSignature(doorAVerts, openDoorSheet.Tex);
            var doorBSig = UvSignature(doorBVerts, openDoorSheet.Tex);
            Checks.Assert(doorASig.Count > 1 && !doorASig.SetEquals(doorBSig),
                $"two door styles gave identical art (A={doorASig.Count}, B={doorBSig.Count})");

            foreach (var (name, verts, dx, dz) in new[] { ("doorA", doorAVerts, doorAx, doorAz), ("doorB", doorBVerts, doorBx, doorBz) })
            {
                foreach (var v in verts)
                {
                    Checks.Assert(v.Position.X >= dx - 0.01f && v.Position.X <= dx + 1.01f, $"{name} X out of cell: {v.Position.X}");
                    Checks.Assert(v.Position.Y >= -110.01f && v.Position.Y <= -106.99f, $"{name} Y out of cells: {v.Position.Y}");
                    Checks.Assert(v.Position.Z >= dz - 1.01f && v.Position.Z <= dz + 2.01f, $"{name} Z out of doorway: {v.Position.Z}");
                }
            }
        }
        finally
        {
            renderer.Dispose();
        }
    }
}
