using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;

namespace Terrarium3D.Tests;

// The bosses built of blocks, from made up sprites of the same size: no graphics device, no game textures.
public static class VoxelChecks
{
    // Every edge of a closed body is shared by an even number of faces.
    internal static void Closed(string name, Enemy3D.Part part)
    {
        Checks.Assert(part != null, $"{name} has no blocks");
        Checks.Assert(part.Indices.All(i => i >= 0 && i < part.Vertices.Length) && part.Indices.Length == part.Vertices.Length / 4 * 6, $"{name}: wrong indices");
        var edges = new Dictionary<(Vector3, Vector3), int>();
        for (int i = 0; i < part.Vertices.Length; i += 4)
            for (int k = 0; k < 4; k++)
            {
                Vector3 a = part.Vertices[i + k].Position, b = part.Vertices[i + (k + 1) % 4].Position;
                var edge = (Vector3.Min(a, b), Vector3.Max(a, b));
                edges[edge] = edges.GetValueOrDefault(edge) + 1;
            }
        Checks.Assert(edges.Values.All(n => n % 2 == 0), $"{name} has a hole in its surface");
    }

    private static Enemy3D.Dots Draw(int width, int height, Func<int, int, Color> at)
    {
        var px = new Color[width * 2 * height * 2];
        for (int i = 0; i < px.Length; i++)
            px[i] = at(i % (width * 2) / 2, i / (width * 2) / 2);
        return new Enemy3D.Dots(px, new Rectangle(0, 0, width * 2, height * 2), width * 2, height * 2);
    }

    public static void Run()
    {
        Headless.Init(); // the fingers move with the game's clock
        Color bone = new(150, 150, 110), pit = new(40, 40, 30);
        Enemy3D.Dots face = Draw(40, 51, (x, y) =>
        {
            float dx = MathF.Abs(x + 0.5f - 20.5f), half = y < 30 ? 19f : 12f;
            if (dx > half) return default;
            return y is > 15 and < 24 && dx is > 5f and < 14f || y == 39 && dx < 9f ? pit : bone;
        });
        Enemy3D.Part[] head = Enemy3D.BuildSkull(face, Enemy3D.SkeletronFace);
        Closed("the skull", head[0]);
        Closed("the jaw", head[1]);
        var skull = head[0].Vertices;
        float Size(Func<Vector3, float> of) => skull.Max(v => of(v.Position)) - skull.Min(v => of(v.Position));
        Checks.Assert(Size(v => v.Z) > 40f && Size(v => v.X) is > 34f and <= 40f, $"the skull is {Size(v => v.X)} wide and {Size(v => v.Z)} deep");
        // An eye is a pit in front, and there is none behind.
        float Reach(float x, float y, int way) => skull.Where(v => MathF.Abs(v.Position.X - x) < 1f && MathF.Abs(v.Position.Y - y) < 1f).Max(v => v.Position.Z * way);
        Checks.Assert(Reach(0f, 6f, 1) - Reach(9f, 6f, 1) > 5f, "no socket for the eye");
        Checks.Assert(Reach(0f, 6f, -1) - Reach(9f, 6f, -1) < 5f, "an eye in the back of the head");

        Vector3 Chin(float open)
        {
            Enemy3D.PoseHead(head, Matrix.Identity, open);
            Vector3 low = head[1].Vertices.Select(v => v.Position).OrderBy(p => p.Y - p.Z).First();
            return Vector3.Transform(low, Enemy3D.Joints[1]);
        }
        Checks.Assert(Chin(0.6f).Y < Chin(0f).Y - 5f, "an open jaw does not hang lower");

        // Four fingers with gaps between them, and a thumb.
        Enemy3D.Dots palm = Draw(28, 38, (x, y) => y < 13 && x < 19 || x is >= 1 and < 4 or >= 6 and < 9 or >= 12 and < 15 or >= 18 and < 21 && y >= 13
            || x >= 22 && y is >= 8 and < 22 || x >= 19 && y is >= 5 and < 9 ? bone : default);
        Enemy3D.Part[] hand = Enemy3D.BuildHand(palm);
        Checks.Assert(hand.Length == 14, $"a hand of {hand.Length} parts");
        for (int i = 0; i < hand.Length; i++)
            Closed($"part {i} of the hand", hand[i]);
        Vector3 Tip(int finger, float grip)
        {
            Enemy3D.PoseHand(hand, Matrix.Identity, grip);
            int last = 2 + finger * 3 + 2;
            return Vector3.Transform(new Vector3(0f, -5f, 0f), Enemy3D.Joints[last]);
        }
        for (int f = 0; f < 4; f++)
            Checks.Assert(Tip(f, 0.7f).Y > Tip(f, 0f).Y + 5f && Tip(f, 0.7f).Z < -4f, $"finger {f} does not close: {Tip(f, 0f)} to {Tip(f, 0.7f)}");

        Closed("the arm", Enemy3D.BuildArm(Draw(13, 49, (x, y) => x is 5 or 6 or 7 && y is > 10 and < 40 ? default : bone))[0]);
        Checks.Assert(Enemy3D.BuildHand(face) == null && Enemy3D.BuildArm(face) == null, "a sprite of another size is taken for vanilla's");

        // Upright it stands as the sprite does for whoever it looks at; no way of pointing breaks it.
        Vector3 ahead = Vector3.Backward;
        foreach (Vector3 up in new[] { Vector3.Up, Vector3.Down, Vector3.Right, ahead, -ahead, Vector3.Normalize(new Vector3(1f, 2f, 3f)) })
        {
            Matrix m = Enemy3D.Stand(up, ahead);
            Checks.Assert(Vector3.Distance(m.Up, up) < 1e-4f && MathF.Abs(m.Determinant() - 1f) < 1e-3f && MathF.Abs(m.Right.Length() - 1f) < 1e-3f, $"pointing along {up}: {m}");
        }
        Matrix straight = Enemy3D.Stand(Vector3.Up, ahead);
        Checks.Assert(Vector3.Distance(straight.Right, Vector3.Right) < 1e-4f && Vector3.Distance(straight.Backward, ahead) < 1e-4f, "the head is mirrored");
    }
}
