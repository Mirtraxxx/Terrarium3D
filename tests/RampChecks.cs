using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Layer = Terrarium3D.Renderer3D.Layer;

namespace Terrarium3D.Tests;

// The Ground Shape setting: the drawn ground has no holes, what is drawn is what is
// walked on, and a hill can be walked up and down without jumping.
public static class RampChecks
{
    private static void With(GroundShape shape, Action<GroundShape> check)
    {
        var wanted = Ramps3D.Wanted;
        Ramps3D.Wanted = () => shape;
        try { check(shape); }
        finally { Ramps3D.Wanted = wanted; }
    }

    public static void Drawn(GroundShape shape) => With(shape, Meshed);

    public static void Walk()
    {
        foreach (var shape in Enum.GetValues<GroundShape>())
            With(shape, Walked);
    }

    private static void Meshed(GroundShape shape)
    {
        foreach (var (y, underground) in new[] { (100, false), (200, true) })
        {
            RendererChecks.Fresh();
            using var renderer = RendererChecks.NewRenderer();
            RendererChecks.Settle(renderer, RendererChecks.View(170, y, underground));
            var edges = new Dictionary<(Point3, Point3), int>();
            Rectangle seen = renderer.Chunks.Where(c => !c.Core.IsEmpty).Select(c => c.Core).Aggregate(Rectangle.Union);
            int slopes = 0, tops = 0, wrong = 0;
            float worst = 0f;
            Vector3 worstAt = default;
            foreach (var chunk in renderer.Chunks)
                foreach (var range in chunk.Ranges)
                {
                    if (range.Layer != Layer.GrassTop && range.Layer != Layer.Opaque)
                        continue;
                    for (int i = range.Start; i < range.Start + range.Count; i += 3)
                    {
                        Vector3 a = chunk.CpuVertices[i].Position, b = chunk.CpuVertices[i + 1].Position, c = chunk.CpuVertices[i + 2].Position;
                        Count(edges, a, b); Count(edges, b, c); Count(edges, c, a);
                        Vector3 n = Vector3.Cross(b - a, c - a);
                        n.Normalize();
                        // Faces are wound clockwise: a top's normal points down.
                        if (n.Y > -0.3f)
                            continue;
                        Vector3 mid = (a + b + c) / 3f;
                        float floor = Ramps3D.FloorUnder(mid, 0.02f, 0.02f);
                        if (World3D.IsSolid((int)MathF.Floor(mid.X), -(int)MathF.Floor(mid.Y + 0.1f) - 1, (int)MathF.Floor(mid.Z)) && mid.Y == MathF.Round(mid.Y))
                            continue; // under a door
                        tops++;
                        if (MathF.Abs(n.Y) < 0.95f) slopes++;
                        float off = float.IsNaN(floor) ? 1f : MathF.Abs(floor - mid.Y);
                        if (off > 0.02f) wrong++;
                        if (off > worst) (worst, worstAt) = (off, mid);
                    }
                }
            int depth = World3D.Depth, holes = 0;
            string where = "";
            foreach (var ((p, q), count) in edges)
            {
                if (count == 0 || new[] { p, q }.Any(v => v.Z <= 0 || v.Z >= depth * 64 || v.X <= seen.Left * 64 || v.X >= seen.Right * 64
                    || -v.Y <= seen.Top * 64 || -v.Y >= seen.Bottom * 64))
                    continue;
                if (holes++ == 0) where = $"{p} {q}";
            }
            Console.WriteLine($"  {shape} y{y}: {tops} tops, {slopes} sloped, {holes} open edges, {wrong} walked wrong, by up to {worst:0.###} at {worstAt}");
            Checks.Assert(slopes > 500, $"{shape} y{y}: only {slopes} slopes drawn");
            Checks.Assert(holes == 0, $"{shape} y{y}: {holes} open edges, first {where} (1/64 blocks)");
            Checks.Assert(worst < 0.02f, $"{shape} y{y}: drawn and walked ground differ by {worst} at {worstAt}");
        }
    }

    // The land beyond the glass goes on from the very block the world ends in: same height,
    // same ground, whatever the Ground Shape and however coarse the page.
    public static void BeyondTheGlass()
    {
        RendererChecks.Fresh();
        int depth = World3D.Depth, left = 160, right = left + Ridge3D.PageWidth, pad = Ridge3D.Around;
        using var ridge = new Ridge3D();
        var biomes = new BiomeBackground3D();
        var columns = Enumerable.Range(left - pad, right - left + 2 * pad).Select(x => ridge.Capture(x, depth, biomes)).ToArray();
        for (int x = left; x < right; x++)
            for (int side = 0; side < 2; side++)
            {
                var column = columns[x - left + pad];
                int row = column.Row(side), z = side == 0 ? 0 : depth - 1;
                Checks.Assert(World3D.TryGetTileType(x, row, z, out ushort type) && type == column.Type(side)
                    && !(World3D.TryGetTileType(x, row - 1, z, out ushort above) && Ramps3D.IsGround(above)),
                    $"column {x} side {side}: the world does not end at row {row}");
            }
        foreach (float drop in new[] { 0f, 0.5f, 1f })
            foreach (int step in new[] { 1, 2, 4 })
            {
                var mesh = Ridge3D.Build(columns, left, right, depth, step, drop, true);
                foreach (var range in mesh.Ranges)
                    for (int i = range.Start; i < range.Start + range.Count; i += 3)
                    {
                        var (a, b, c) = (mesh.Vertices[i].Position, mesh.Vertices[i + 1].Position, mesh.Vertices[i + 2].Position);
                        Vector3 mid = (a + b + c) / 3f;
                        int side = mid.Z < 0f ? 0 : 1, x = (int)MathF.Min(MathF.Min(a.X, b.X), c.X);
                        // Tops of the first row; coarse ones follow every step-th column.
                        if (range.Material < 0 || (range.Material & 1) != 0 || (side == 0 ? -mid.Z : mid.Z - depth) > step)
                            continue;
                        var column = columns[x - left + pad];
                        float top = MathF.Max(MathF.Max(a.Y, b.Y), c.Y);
                        Checks.Assert(range.Material >> 1 == column.Type(side) && top <= -column.Row(side) && (step > 1 || top >= -column.Row(side) - drop),
                            $"drop {drop} step {step} column {x} side {side}: the land starts at {top}, the world ends at {-column.Row(side)}");
                    }
            }
    }

    private record struct Point3(int X, int Y, int Z);

    private static void Count(Dictionary<(Point3, Point3), int> edges, Vector3 a, Vector3 b)
    {
        static Point3 At(Vector3 v) => new((int)MathF.Round(v.X * 64), (int)MathF.Round(v.Y * 64), (int)MathF.Round(v.Z * 64));
        Point3 p = At(a), q = At(b);
        bool turned = p.X != q.X ? p.X > q.X : p.Y != q.Y ? p.Y > q.Y : p.Z > q.Z;
        if (p == q) return;
        var key = turned ? (q, p) : (p, q);
        edges[key] = edges.GetValueOrDefault(key) + (turned ? -1 : 1);
    }

    // A zombie follows the player over a hill, on the ground as it is drawn.
    public static void Mob()
    {
        foreach (var shape in Enum.GetValues<GroundShape>())
            With(shape, _ => DoorChecks.Run(check =>
            {
                RangedChecks.Setup();
                for (int i = 0; i < 12; i++)
                    SyntheticWorld.Fill(150 + i, 150 - Math.Min(i + 1, 12 - i), 150 + i, 149, TileID.Stone);
                World3D.Reset();
                float z = World3D.HomeZ + 0.5f, sunk = 0f, before = -150f, jolt = 0f;
                RangedChecks.Stand(168, z);
                NPC zombie = RangedChecks.Spawn(NPCID.Zombie, 147, z);
                bool there = DoorChecks.Until(() =>
                {
                    Vector3 at = Enemy3D.GetWorldBottom(zombie);
                    jolt = MathF.Max(jolt, MathF.Abs(at.Y - before));
                    before = at.Y;
                    float floor = Ramps3D.FloorUnder(at, 0.9f, 0.1f);
                    if (!float.IsNaN(floor))
                        sunk = MathF.Max(sunk, floor - at.Y);
                    return at.X > 163f;
                }, 1500, zombie);
                Console.WriteLine($"  {shape}: zombie {(there ? "over" : "stuck at " + Enemy3D.GetWorldBottom(zombie))}, in the ground by up to {sunk:0.##}, biggest jolt {jolt:0.##}");
                check(there, $"{shape}: the zombie never got over the hill");
                check(shape == GroundShape.Cubes || sunk < 0.05f && jolt < 0.4f, $"{shape}: in the ground by {sunk}, jolt {jolt}");
            }));
    }

    // A dropped star lies still on sloped ground instead of jumping up and down.
    public static void Items()
    {
        foreach (var shape in Enum.GetValues<GroundShape>())
            With(shape, _ => DoorChecks.Run(check =>
            {
                foreach (int slope in new[] { 0, 1, 2, 5 })
                {
                    RangedChecks.Setup();
                    for (int i = 0; i < 12; i++)
                    {
                        SyntheticWorld.Fill(150 + i, 150 - Math.Min(i + 1, 12 - i), 150 + i, 149, TileID.Stone);
                        Tile top = Main.tile[150 + i, 150 - Math.Min(i + 1, 12 - i)];
                        if (slope == 5) top.IsHalfBlock = true;
                        else top.Slope = (SlopeType)slope;
                    }
                    World3D.Reset();
                    for (int offset = 0; offset < 16; offset += 3)
                        Star(shape, slope, offset, check);
                }
            }));
    }

    private static void Star(GroundShape shape, int slope, int offset, Action<bool, string> check)
    {
        Item3D.Reset();
        Item star = Main.item[0] = new Item();
        star.SetDefaults(ItemID.FallenStar);
        star.active = true;
        star.position = new Vector2(153 * 16 + offset, 140 * 16);
        float low = float.MaxValue, high = float.MinValue;
        int jumps = 0; float before = 0; string trace = "";
        for (int t = 0; t < 400; t++)
        {
            star.UpdateItem(0);
            Item3D.Update(1f / 60f, null);
            float bottom = -star.Bottom.Y / 16f, y = bottom + Item3D.Settled(star);
            if (t < 200) { before = y; continue; }
            if (MathF.Abs(y - before) > 0.02f) jumps++;
            before = y; low = MathF.Min(low, y); high = MathF.Max(high, y);
            if (t < 206) trace += $" [{y:0.00} v{star.velocity.Y:0.000} b{bottom:0.000}]";
        }
        if (jumps > 0) Console.WriteLine($"  {shape} slope {slope} +{offset}: {jumps} jumps, {low:0.##}..{high:0.##}{trace}");
        check(jumps == 0, $"{shape}: a star on slope {slope} jumped {jumps} times");
        float floor = Ramps3D.FloorUnder(new Vector3(star.Center.X / 16f, before, Item3D.GetZ(star)), 0.02f, 0.02f);
        check(!float.IsNaN(floor), $"{shape}: a star on slope {slope} +{offset} lies at {before}, off the 3D ground");
    }

    // A hill of one-block steps, 12 up and 12 down.
    private static void Walked(GroundShape shape)
    {
        const int floor = 150, start = 160;
        MovementChecks.Flat();
        for (int i = 0; i < 24; i++)
            SyntheticWorld.Fill(start + 2 * i, floor - Math.Min(i + 1, 24 - i), start + 2 * i + 1, floor - 1, TileID.Stone);
        World3D.Reset();
        var local = MovementChecks.NewPlayer();
        local.position = new Vector2(150 * 16, floor * 16 - Player.defaultHeight);
        MovementChecks.Tick(local, false, false);
        local.velocity = Vector2.Zero;
        var p = new Player3D { Position = new Vector3(155f, -floor, World3D.HomeZ + 0.5f) };
        float peak = float.MinValue, jolt = 0f;
        int air = 0, ticks = 0;
        for (; ticks < 1500 && p.Position.X < 214f; ticks++)
        {
            float before = p.Position.Y;
            p.UpdateDiorama(1f / 60f, 1f, 0f, false, false, false, local);
            jolt = MathF.Max(jolt, MathF.Abs(p.Position.Y - before));
            peak = MathF.Max(peak, p.Position.Y);
            if (!p.OnGround) air++;
        }
        Console.WriteLine($"  {shape}: over the hill in {ticks} ticks, peak {peak + floor:0.##}, biggest jolt {jolt:0.##}, {air} ticks in the air");
        Checks.Assert(p.Position.X >= 214f, $"{shape}: stuck at {p.Position}");
        Checks.Assert(MathF.Abs(p.Position.Y + floor) < 0.02f, $"{shape}: ended at height {p.Position.Y + floor}");
        Checks.Assert(peak + floor > 11.9f - 0.01f, $"{shape}: only got {peak + floor} up");
        if (shape != GroundShape.Cubes)
            Checks.Assert(jolt < 0.35f && air < 5, $"{shape}: jolt {jolt}, {air} ticks in the air");
    }
}
