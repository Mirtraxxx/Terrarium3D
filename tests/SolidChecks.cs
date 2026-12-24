using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.ID;

namespace Terrarium3D.Tests;

// The bosses' solid bodies, without a graphics device, and what a switch to 2D and back does to them.
public static class SolidChecks
{
    private const int FloorY = 150; // MovementChecks.Flat
    private const int Px = 160;
    private static float Home => World3D.HomeZ + 0.5f;

    private static void Mode(bool on)
        => typeof(TerrariumSystem).GetProperty("Active3D", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, on);

    // A white disc of radius r with a dark pit in the middle, in dots.
    private static Color[] Disc(int size, float r)
    {
        var px = new Color[size * size];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float d = MathF.Sqrt(MathF.Pow((x / 2) * 2 + 1f - size / 2f, 2) + MathF.Pow((y / 2) * 2 + 1f - size / 2f, 2));
                px[y * size + x] = d > r ? Color.Transparent : d < 6f ? new Color(20, 20, 20) : Color.White;
            }
        return px;
    }

    // Every shape made of a disc, and of one with a mouth cut into its lower end.
    public static void Bodies()
    {
        Headless.Init();
        var frame = new Rectangle(0, 80, 80, 80);
        Color[] disc = Disc(80, 36f), jaws = Disc(80, 36f);
        for (int y = 52; y < 80; y++)
            for (int x = 0; x < 80; x++)
                if (MathF.Pow((x + 0.5f - 40f) / 18f, 2) + MathF.Pow((y - 74f) / 22f, 2) < 1f)
                    jaws[y * 80 + x] = Color.Transparent;
        Enemy3D.Dots Of(Color[] px) => new(px, frame, 80, 240);
        var shapes = typeof(Enemy3D).GetFields(BindingFlags.Static | BindingFlags.NonPublic)
            .Where(f => f.FieldType == typeof(Func<Enemy3D.Dots, Enemy3D.Part[]>)).ToArray();
        int made = 0;
        foreach (FieldInfo field in shapes)
            foreach (Color[] px in new[] { disc, jaws, new Color[6400] })
            {
                var parts = ((Func<Enemy3D.Dots, Enemy3D.Part[]>)field.GetValue(null))(Of(px));
                foreach (Enemy3D.Part part in (parts ?? []).Where(p => p != null))
                {
                    VoxelChecks.Closed(field.Name, part);
                    Checks.Assert(field.Name is nameof(Enemy3D.BrainOpen) or nameof(Enemy3D.Deer) || part.Vertices.All(v => v.TextureCoordinate.Y > 80 / 240f && v.TextureCoordinate.Y < 160 / 240f
                        && v.TextureCoordinate.X is > 0f and < 1f), $"{field.Name}: shows the frame next to its own");
                    made++;
                }
            }
        Checks.Assert(made > shapes.Length, $"{made} bodies from {shapes.Length} shapes");

        Enemy3D.Part[] flat = Enemy3D.Plain(Of(disc)), round = Enemy3D.Eye(Of(disc));
        foreach ((string name, Enemy3D.Part body) in new[] { ("blown up", flat[0]), ("round", round[0]) })
        {
            float deep = body.Vertices.Max(v => v.Position.Z), back = body.Vertices.Min(v => v.Position.Z);
            Checks.Assert(deep is > 10f and < 20f && deep == -back, $"{name}: a disc of radius 18 is {back:0.0} to {deep:0.0} deep");
        }
        float Front(float x, float y) => flat[0].Vertices.Where(p => MathF.Abs(p.Position.X - x) < 1.1f && MathF.Abs(p.Position.Y + y) < 1.1f).Max(p => p.Position.Z);
        Checks.Assert(Front(20f, 20f) < Front(26f, 20f), "dark is not dug in");

        // A mouth is hollow, but closed at its arch, and the same from every side.
        Enemy3D.Blocks open = Enemy3D.Eyeball(Of(jaws));
        int Up(int x, int z)
        {
            int y = 37;
            while (y >= 0 && !open.Full(x, y, z)) y--;
            return y;
        }
        Checks.Assert(Up(20, open.Depth / 2) is > 20 and < 30, $"the mouth ends at {Up(20, open.Depth / 2)}");
        Checks.Assert(open.Full(20, 15, open.Depth / 2) && open.Full(8, 32, open.Depth / 2) && open.Full(20, 32, open.Depth / 2 - 12), "its jaws are not all around");

        Enemy3D.Dots vast = new(Enumerable.Repeat(Color.White, 600 * 600).ToArray(), new Rectangle(0, 0, 600, 600), 600, 600, 6);
        Enemy3D.Part huge = Enemy3D.Plain(vast)[0];
        Checks.Assert(huge.Dot == 6f && huge.Vertices.Max(v => v.Position.X) * huge.Dot == 600f, "larger blocks do not span the frame");

        Quads(frame);
    }

    private static void Quads(Rectangle frame)
    {
        VertexPositionColorTexture[] Quad(bool mirrored)
        {
            var quad = new VertexPositionColorTexture[6];
            Vector2 a = new(0.5f / 80f, 159.5f / 240f), b = new(79.5f / 80f, 80.5f / 240f);
            if (mirrored) (a.X, b.X) = (b.X, a.X);
            quad[0] = quad[3] = new(new Vector3(-2f, -2f, 7f), Color.White, a);
            quad[1] = new(new Vector3(2f, -2f, 7f), Color.White, new Vector2(b.X, a.Y));
            quad[2] = quad[4] = new(new Vector3(2f, 2f, 7f), Color.White, b);
            quad[5] = new(new Vector3(-2f, 2f, 7f), Color.White, new Vector2(a.X, b.Y));
            return quad;
        }
        foreach (bool mirrored in new[] { false, true })
        {
            var quad = Quad(mirrored);
            Matrix world = Enemy3D.SolidWorld(quad, 80, 240, out Rectangle found);
            Checks.Assert(found == frame, $"the quad's frame is read as {found}");
            Vector3 corner = Vector3.Transform(Vector3.Zero, world), end = Vector3.Transform(new Vector3(80f, 80f, 0f), world);
            float left = mirrored ? 2f : -2f;
            Checks.Assert(Vector3.Distance(corner, new(left, 2f, 7f)) < 0.01f && Vector3.Distance(end, new(-left, -2f, 7f)) < 0.01f, $"mirrored {mirrored}: the frame spans {corner} to {end}");
            Checks.Assert(MathF.Abs(world.Backward.Length() - 4f / 80f) < 1e-4f, "depth is not to scale");
            Checks.Assert(world.Backward.Z > 0f, $"mirrored {mirrored}: its front is not out of the picture");
        }
        var turned = Quad(false);
        Enemy3D.TurnQuads(turned, 6, new Vector3(0f, 0f, 7f), Vector3.UnitX, Vector3.Normalize(new Vector3(1f, 0f, -0.3f)));
        Vector3 way = Vector3.Normalize(turned[1].Position - turned[0].Position);
        Checks.Assert(Vector3.Dot(way, Vector3.Normalize(new Vector3(1f, 0f, -0.3f))) > 0.999f, $"turned to {way}");
        turned = Quad(false);
        Enemy3D.TurnQuads(turned, 6, new Vector3(0f, 0f, 7f), Vector3.UnitX, -Vector3.UnitX);
        way = Vector3.Normalize(turned[1].Position - turned[0].Position);
        Checks.Assert(way.X < -0.999f && MathF.Abs(turned[2].Position.Y - 2f) < 0.01f, $"facing away, it does not show its back: {way}");

        // How near the camera a body is, and what shows of it: all, but between the camera and the player.
        var plain = Quad(false);
        Checks.Assert(MathF.Abs(Enemy3D.DistanceTo(plain, new Vector3(1f, 1f, 4f)) - 3f) < 0.01f && MathF.Abs(Enemy3D.DistanceTo(plain, new Vector3(5f, 0f, 7f)) - 3f) < 0.01f, "the distance to a quad is wrong");
        Vector3 player = Vector3.Zero, behind = new(0f, 2f, 5f);
        Checks.Assert(Enemy3D.Clearness(player, player, 1.5f) == 1f && Enemy3D.Clearness(behind, player, 1.5f) < 0.6f && Enemy3D.Clearness(behind, player, 4f) == 1f
            && Enemy3D.Clearness(behind, player, -1f) >= 0.29f, "what is close to the camera shows wrongly");
    }

    public static void Switch()
    {
        try
        {
            ProjectileChecks.Setup();
            foreach (int type in new[] { (int)NPCID.KingSlime, NPCID.EyeofCthulhu, NPCID.SkeletronHead, NPCID.QueenBee })
                foreach (float side in new[] { -3f, 3f })
                    Toggle(type, side);
            Ground();
        }
        finally
        {
            Mode(false);
            foreach (NPC n in Main.npc) n.active = false;
            Enemy3D.Reset();
            World3D.Reset();
        }
    }

    private static NPC Place(int type, float x, float up)
    {
        for (int i = 0; i < Main.npc.Length; i++)
            Main.npc[i] = new NPC { whoAmI = i };
        Enemy3D.Reset();
        Mode(true);
        Main.dayTime = false;
        TerrariumSystem.Player.Position = new Vector3(Px + 0.5f, -FloorY, Home + 14f);
        TerrariumSystem.Player.SyncToTerraria(Main.LocalPlayer);
        NPC npc = Main.npc[0];
        npc.SetDefaults(type);
        npc.active = true;
        npc.target = Main.myPlayer;
        npc.Bottom = new Vector2(x, -FloorY + up) * new Vector2(16f, -16f);
        Enemy3D.Update(1f / 60f, TerrariumSystem.Player);
        return npc;
    }

    // 14 layers away in depth and 3 tiles to one side; then vanilla moves it.
    private static void Toggle(int type, float side)
    {
        NPC npc = Place(type, Px + 0.5f + side, type == NPCID.KingSlime ? 0f : 9f);
        string name = $"type {type} at {side}";
        // Vanilla's own place first: in 3D from the layer the player comes back on.
        TerrariumSystem.Player.Position.Z = Enemy3D.GetZ(npc) + 14f;
        Vector3 to = Enemy3D.GetWorldBottom(npc) - TerrariumSystem.Player.Position;
        float away = MathF.Sqrt(to.X * to.X + to.Z * to.Z), height = npc.Bottom.Y;
        Enemy3D.Flatten();
        Mode(false);
        float dx = npc.Center.X / 16f - TerrariumSystem.Player.Position.X;
        Checks.Assert(MathF.Abs(MathF.Abs(dx) - away) < 0.1f && dx * to.X >= 0f && MathF.Abs(npc.Bottom.Y - height) < 0.01f,
            $"{name}: {away:0.0} tiles away in 3D, {dx:0.0} in 2D, moved {(npc.Bottom.Y - height) / 16f:0.0} up or down");
        npc.position += new Vector2(37f, type == NPCID.KingSlime ? 0f : -25f);
        npc.velocity = new Vector2(3f, -2f);
        Vector2 there = npc.Center;
        TerrariumSystem.Player.SyncFromTerraria(Main.LocalPlayer);
        Mode(true);
        Enemy3D.Resume();
        Vector3 back = Enemy3D.GetWorldCenter(npc);
        Checks.Assert(Vector2.Distance(new(back.X * 16f, -back.Y * 16f), there) < 1f && MathF.Abs(back.Z - Home) < 0.01f, $"{name}: at {there / 16f} in 2D, back in 3D at {back}");
        Enemy3D.Update(1f / 60f, TerrariumSystem.Player);
        Checks.Assert(Vector2.Distance(npc.Center, there) < 40f, $"{name}: jumps {Vector2.Distance(npc.Center, there):0} px on its first tick back");
    }

    // One that walks is not put into a wall.
    private static void Ground()
    {
        NPC npc = Place(NPCID.KingSlime, Px + 3.5f, 0f);
        npc.noTileCollide = false;
        TerrariumSystem.Player.Position.Z = Enemy3D.GetZ(npc) + 14f;
        for (int x = Px + 8; x < Px + 26; x++)
            for (int y = FloorY - 12; y < FloorY; y++)
                SyntheticWorld.Set(x, y, TileID.Stone);
        Vector2 before = npc.position;
        Enemy3D.Flatten();
        Checks.Assert(npc.position == before, $"King Slime moved {(npc.position - before) / 16f} into a wall");
    }
}
