using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.ID;

namespace Terrarium3D;

// Cobwebs. A clump of vanilla web tiles is one web around one hub: either the game's tuft, or a round spun web
// across the cave and one along it, with threads running out to the rock around.
internal static class Cobweb3D
{
    internal const int Size = 256;
    // Patches line up with the renderer's chunks, so an edit to a web always redraws all of it.
    private const int Patch = 16, NestPatch = 8;
    private const float Reach = 5f;

    internal readonly record struct Web(int HubX, int HubY, Vector3 Hub, float Radius, uint Seed, Rectangle Tiles);

    // The layer a web tile hangs in, and is hit in: its hub's.
    internal static float DepthOf(int tx, int ty) => Find(tx, ty).Hub.Z;

    // The clump of web tiles this one belongs to; a big nest splits into one web per small patch.
    internal static Web Find(int tx, int ty)
    {
        Web web = Find(tx, ty, Patch);
        return Math.Max(web.Tiles.Width, web.Tiles.Height) > NestPatch + 2 ? Find(tx, ty, NestPatch) : web;
    }

    private static Web Find(int tx, int ty, int cell)
    {
        int left = tx / cell * cell, top = ty / cell * cell;
        Span<bool> seen = stackalloc bool[cell * cell];
        Span<int> queue = stackalloc int[cell * cell];
        int head = 0, tail = 1, minX = tx, maxX = tx, minY = ty, maxY = ty;
        queue[0] = (ty - top) * cell + tx - left;
        seen[queue[0]] = true;
        while (head < tail)
        {
            int at = queue[head++], x = at % cell, y = at / cell;
            minX = Math.Min(minX, left + x); maxX = Math.Max(maxX, left + x);
            minY = Math.Min(minY, top + y); maxY = Math.Max(maxY, top + y);
            for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                int nx = x + dx, ny = y + dy;
                if (nx < 0 || ny < 0 || nx >= cell || ny >= cell || seen[ny * cell + nx] || !IsWeb(left + nx, top + ny))
                    continue;
                seen[ny * cell + nx] = true;
                queue[tail++] = ny * cell + nx;
            }
        }
        float cx = (minX + maxX + 1) * 0.5f, cy = (minY + maxY + 1) * 0.5f, best = float.MaxValue;
        int hubX = tx, hubY = ty;
        for (int i = 0; i < tail; i++)
        {
            int x = left + queue[i] % cell, y = top + queue[i] / cell;
            float d = (x + 0.5f - cx) * (x + 0.5f - cx) + (y + 0.5f - cy) * (y + 0.5f - cy) + (x - left) * 1e-3f + (y - top) * 1e-4f;
            if (d < best) (best, hubX, hubY) = (d, x, y);
        }
        uint seed = (uint)(hubX * 73856093 ^ hubY * 19349663);
        seed ^= seed >> 13; seed *= 0x5bd1e995; seed ^= seed >> 15;
        return new(hubX, hubY, new(cx, -cy, World3D.HomeOf(hubX, hubY) + 0.5f), Math.Max(maxX - minX, maxY - minY) * 0.5f + 1.1f,
            seed, new(minX, minY, maxX - minX + 1, maxY - minY + 1));
    }

    // The game's own tuft with a body: its picture crossed with itself at the hub, see-through as vanilla draws it.
    internal static void EmitTuft(List<VertexPositionColorTexture> mesh, in Web web, Func<int, int, Renderer3D.UVRect> frame, Func<Vector3, Color> light)
    {
        const int Turns = 2;
        Vector3 hub = web.Hub;
        for (int turn = 0; turn < Turns; turn++)
        {
            float angle = MathF.PI * turn / Turns + ((web.Seed & 31) - 15.5f) * 0.012f;
            Vector3 u = new(MathF.Cos(angle), 0f, MathF.Sin(angle)), n = new(-u.Z, 0f, u.X);
            Vector3 At(int x, int y) => new Vector3(hub.X, -y, hub.Z) + u * (x - hub.X)
                + n * (0.25f * MathF.Sin(x * 1.1f + y * 0.8f + turn * 2f));
            for (int y = web.Tiles.Top; y < web.Tiles.Bottom; y++)
            for (int x = web.Tiles.Left; x < web.Tiles.Right; x++)
            {
                if (!IsWeb(x, y))
                    continue;
                Renderer3D.UVRect r = frame(x, y);
                Quad(mesh, At(x, y + 1), At(x + 1, y + 1), At(x + 1, y), At(x, y), new(r.U0, r.V1), new(r.U1, r.V0), light, 0.5f);
            }
        }
    }

    private static bool IsWeb(int tx, int ty)
        => tx >= 0 && ty >= 0 && tx < Main.maxTilesX && ty < Main.maxTilesY && Main.tile[tx, ty].HasTile && Main.tile[tx, ty].TileType == TileID.Cobweb;

    internal static void EmitRound(List<VertexPositionColorTexture> mesh, in Web web, Func<Vector3, Color> light)
    {
        float turn = (web.Seed >> 3 & 255) / 255f - 0.5f;
        Vector3 across = Vector3.Normalize(new Vector3(MathF.Sin(turn * 0.9f), 0f, MathF.Cos(turn * 0.9f)));
        Vector3 along = Vector3.Normalize(new Vector3(MathF.Cos(turn * 0.7f), 0f, -MathF.Sin(turn * 0.7f)));
        Disc(mesh, web, along, across, 0.16f, light);
        Disc(mesh, web, across, along, 0.12f, light);
        for (int i = 0; i < 13; i++)
        {
            float a = MathHelper.TwoPi * (i + (web.Seed >> i & 3) * 0.2f) / 13f;
            Vector3 side = i % 2 == 0 ? along : across;
            Vector3 dir = Vector3.Normalize(side * MathF.Cos(a) + Vector3.UnitY * MathF.Sin(a) + (i % 2 == 0 ? across : along) * 0.18f);
            if (!Raycast3D.Cast(web.Hub, dir, web.Radius + Reach, out Raycast3D.HitResult hit))
                continue;
            Thread(mesh, web.Hub + dir * MathF.Min(web.Radius * 0.5f, hit.Distance * 0.5f), web.Hub + dir * (hit.Distance + 0.05f), light);
        }
    }

    // A slightly dished round web: a grid of quads, so rock cuts it cell by cell and light varies over it.
    private static void Disc(List<VertexPositionColorTexture> mesh, in Web web, Vector3 u, Vector3 normal, float dish, Func<Vector3, Color> light)
    {
        const int Steps = 6;
        float r = web.Radius;
        Web w = web;
        Vector3 At(int i, int j)
        {
            float x = i * 2f / Steps - 1f, y = j * 2f / Steps - 1f;
            return w.Hub + (u * x + Vector3.UnitY * y) * r + normal * (dish * r * (x * x + y * y - 0.4f));
        }
        for (int i = 0; i < Steps; i++)
        for (int j = 0; j < Steps; j++)
            if (i % (Steps - 1) != 0 || j % (Steps - 1) != 0) // the corners are bare, and one holds the threads' colour
                Quad(mesh, At(i, j), At(i + 1, j), At(i + 1, j + 1), At(i, j + 1),
                    new(i / (float)Steps, 1f - j / (float)Steps), new((i + 1) / (float)Steps, 1f - (j + 1) / (float)Steps), light);
    }

    private static void Thread(List<VertexPositionColorTexture> mesh, Vector3 from, Vector3 to, Func<Vector3, Color> light)
    {
        const float Half = 0.018f;
        const int Parts = 4;
        float sag = Vector3.Distance(from, to) * 0.07f;
        Vector3 Point(float t) => Vector3.Lerp(from, to, t) - Vector3.UnitY * (sag * 4f * t * (1f - t));
        for (int i = 0; i < Parts; i++)
        {
            Vector3 a = Point(i / (float)Parts), b = Point((i + 1) / (float)Parts), dir = Vector3.Normalize(b - a);
            Vector3 n1 = Vector3.Cross(dir, MathF.Abs(dir.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
            n1 = Vector3.Normalize(n1) * Half;
            Vector3 n2 = Vector3.Normalize(Vector3.Cross(dir, n1)) * Half;
            Vector2 t0 = new(1f / Size, 1f / Size), t1 = new(3f / Size, 3f / Size);
            Quad(mesh, a - n1, b - n1, b + n1, a + n1, t0, t1, light);
            Quad(mesh, a - n2, b - n2, b + n2, a + n2, t0, t1, light);
        }
    }

    private static void Quad(List<VertexPositionColorTexture> mesh, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector2 t0, Vector2 t1,
        Func<Vector3, Color> light, float opacity = 1f)
    {
        Color shade = light((a + c) * 0.5f) * opacity;
        VertexPositionColorTexture va = new(a, shade, t0), vb = new(b, shade, new(t1.X, t0.Y)), vc = new(c, shade, t1), vd = new(d, shade, new(t0.X, t1.Y));
        mesh.Add(va); mesh.Add(vb); mesh.Add(vc);
        mesh.Add(va); mesh.Add(vc); mesh.Add(vd);
    }

    // One spun web: uneven spokes, and a thread between them that sags towards the hub, torn here and there.
    internal static Color[] Paint()
    {
        var pixels = new Color[Size * Size];
        var random = new Random(7);
        void Dot(float x, float y, int shade)
        {
            int px = (int)x, py = (int)y;
            if (px >= 0 && py >= 0 && px < Size && py < Size && pixels[py * Size + px].R < shade)
                pixels[py * Size + px] = new Color(shade, shade, shade);
        }
        const float Mid = Size / 2f, Rim = Size / 2f - 4;
        const int Spokes = 14;
        var angle = new float[Spokes + 1];
        var length = new float[Spokes + 1];
        for (int i = 0; i < Spokes; i++)
        {
            angle[i] = MathHelper.TwoPi * (i + 0.55f * (random.NextSingle() - 0.5f)) / Spokes;
            length[i] = Rim * (0.82f + 0.18f * random.NextSingle());
        }
        (angle[Spokes], length[Spokes]) = (angle[0] + MathHelper.TwoPi, length[0]);
        for (int i = 0; i < Spokes; i++)
            for (float r = 0; r < length[i]; r += 0.5f)
                Dot(Mid + MathF.Cos(angle[i]) * r, Mid + MathF.Sin(angle[i]) * r, 250);
        for (int i = 0; i < Spokes; i++)
            for (float ring = 0.09f; ring < 0.97f; ring += 0.055f + 0.02f * ring)
            {
                if (random.NextSingle() < 0.07f)
                    continue;
                float from = ring + 0.02f * i / Spokes, to = ring + 0.02f * (i + 1) / Spokes;
                Vector2 a = new Vector2(MathF.Cos(angle[i]), MathF.Sin(angle[i])) * from * length[i];
                Vector2 b = new Vector2(MathF.Cos(angle[i + 1]), MathF.Sin(angle[i + 1])) * to * length[i + 1];
                Vector2 c = (a + b) * 0.5f * 0.86f;
                for (float t = 0; t <= 1; t += 0.01f)
                {
                    Vector2 p = a * (1 - t) * (1 - t) + c * 2 * t * (1 - t) + b * t * t;
                    Dot(Mid + p.X, Mid + p.Y, 205);
                }
            }
        for (int y = 0; y < 5; y++)
            for (int x = 0; x < 5; x++)
                pixels[y * Size + x] = new Color(235, 235, 235);
        return pixels;
    }
}
