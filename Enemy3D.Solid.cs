using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReLogic.Content;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;

namespace Terrarium3D;

// Where bosses' bodies stand: the picture a sprite would be drawn on says where its blocks go
// (Enemy3D.Voxels.cs).
public static partial class Enemy3D
{
    private const int Texel = 2; // vanilla's sprites are drawn in dots of 2 x 2 px

    // Where a frame's px are in the world, read off the quad it would be drawn flat on.
    internal static Matrix SolidWorld(ReadOnlySpan<VertexPositionColorTexture> quad, int width, int height, out Rectangle frame)
    {
        Vector2 a = quad[0].TextureCoordinate, b = quad[1].TextureCoordinate, c = quad[2].TextureCoordinate;
        // Quads keep half a px off the frame's edges.
        int x0 = (int)MathF.Floor(MathF.Min(a.X, b.X) * width + 0.01f), x1 = (int)MathF.Ceiling(MathF.Max(a.X, b.X) * width - 0.01f);
        int y0 = (int)MathF.Floor(MathF.Min(b.Y, c.Y) * height + 0.01f), y1 = (int)MathF.Ceiling(MathF.Max(b.Y, c.Y) * height - 0.01f);
        frame = new Rectangle(x0, y0, Math.Max(1, x1 - x0), Math.Max(1, y1 - y0));
        Vector3 x = (quad[1].Position - quad[0].Position) / (b.X < a.X ? -frame.Width : frame.Width);
        Vector3 y = (quad[2].Position - quad[1].Position) / (c.Y < b.Y ? -frame.Height : frame.Height);
        Vector3 corner = quad[0].Position - x * (b.X < a.X ? frame.Width : 0) - y * (c.Y < b.Y ? frame.Height : 0);
        // Out of the picture: toward who sees it as the quad has it, mirrored or not.
        Vector3 z = Vector3.Normalize(Vector3.Cross(quad[1].Position - quad[0].Position, quad[2].Position - quad[1].Position)) * x.Length();
        return new Matrix(x.X, x.Y, x.Z, 0f, y.X, y.Y, y.Z, 0f, z.X, z.Y, z.Z, 0f, corner.X, corner.Y, corner.Z, 1f);
    }

    // How much shows of a body this close to the camera: one that comes between the camera and
    // the player, or runs into the camera, must not fill the screen.
    internal static float Clearness(Vector3 eye, Vector3 player, float distance)
    {
        float reach = Vector3.DistanceSquared(eye, player) > 9f ? 3f : 1f; // seen from behind, or through their eyes
        return Math.Clamp(distance / reach, 0.3f, 1f);
    }

    internal static float DistanceTo(ReadOnlySpan<VertexPositionColorTexture> quad, Vector3 eye)
    {
        Vector3 middle = (quad[0].Position + quad[2].Position) / 2f;
        Vector3 x = (quad[1].Position - quad[0].Position) / 2f, y = (quad[2].Position - quad[1].Position) / 2f, to = eye - middle;
        return Vector3.Distance(to, x * Math.Clamp(Vector3.Dot(to, x) / x.LengthSquared(), -1f, 1f)
            + y * Math.Clamp(Vector3.Dot(to, y) / y.LengthSquared(), -1f, 1f));
    }

    // Draws the quads in Quads as bodies of blocks. `glow` is what shines on them, by day as by night and
    // through a body that has faded out, `lights` the same made here; `skin` is what they show instead
    // of `tex`. All are sheets laid out as `tex` is.
    private static void DrawSolid(GraphicsDevice gd, AlphaTestEffect effect, Texture2D tex, int count, Func<Dots, Part[]> shape = null,
        Asset<Texture2D> glow = null, Color? shine = null, Texture2D skin = null, Texture2D lights = null)
    {
        lights ??= glow is { IsLoaded: true } ? glow.Value : null;
        Vector3 eye = Matrix.Invert(effect.View).Translation;
        Span<Matrix> at = stackalloc Matrix[1];
        for (int first = 0; first + 6 <= count; first += 6)
        {
            var quad = Quads.AsSpan(first, 6);
            Matrix world = SolidWorld(quad, tex.Width, tex.Height, out Rectangle frame);
            if (ModelOf(gd, tex, frame, shape ?? Plain) is { Length: > 0 } model)
            {
                float dot = model[0].Dot;
                at[0] = Matrix.CreateScale(dot, -dot, dot) * world;
                DrawModel(gd, effect, tex, model, at, DistanceTo(quad, eye), quad[0].Color, lights, shine, skin);
                continue;
            }
            effect.Texture = skin ?? tex;
            foreach (EffectPass pass in effect.CurrentTechnique.Passes)
            {
                pass.Apply();
                gd.DrawUserPrimitives(PrimitiveType.TriangleList, Quads, first, 2);
            }
        }
    }

    // Turns the quads about their upright through `pivot`, from the way the picture shows to the
    // way the body faces.
    internal static void TurnQuads(VertexPositionColorTexture[] quads, int count, Vector3 pivot, Vector3 shown, Vector3 faces)
    {
        Vector3 axis = Vector3.Normalize(quads[2].Position - quads[1].Position);
        shown -= axis * Vector3.Dot(shown, axis);
        faces -= axis * Vector3.Dot(faces, axis);
        if (shown.LengthSquared() < 1e-4f || faces.LengthSquared() < 1e-4f)
            return;
        float angle = MathF.Atan2(Vector3.Dot(Vector3.Cross(shown, faces), axis), Vector3.Dot(shown, faces));
        Matrix turn = Matrix.CreateFromAxisAngle(axis, angle);
        for (int i = 0; i < count; i++)
            quads[i].Position = pivot + Vector3.TransformNormal(quads[i].Position - pivot, turn);
    }

    // The eye, but as high as the body: pictures that lean toward it stand upright then.
    private static Vector3 LevelWith(Vector3 eye, NPC npc) => eye with { Y = GetWorldCenter(npc).Y };

    // The way the picture's own front, out of it, points at the eye.
    private static Vector3 Outward(VertexPositionColorTexture[] quads, Vector3 eye)
    {
        Vector3 way = Vector3.Cross(quads[1].Position - quads[0].Position, quads[2].Position - quads[1].Position);
        return Vector3.Dot(way, eye - quads[0].Position) < 0f ? -way : way;
    }

    private static Vector3 Ahead(NPC npc)
    {
        float yaw = States[npc.whoAmI].Yaw;
        return new Vector3(-MathF.Sin(yaw), 0f, -MathF.Cos(yaw));
    }

    // Vanilla draws over the ground what hangs into it; here the ground would hide it. How far up
    // to draw it instead: nothing for one that is really inside, as a worm or a mob in a wall is.
    internal static float GroundLift(VertexPositionColorTexture[] quads)
    {
        Vector3 low = quads[0].Position, middle = Vector3.Zero;
        for (int i = 0; i < 6; i++)
        {
            low = quads[i].Position.Y < low.Y ? quads[i].Position : low;
            middle += quads[i].Position / 6f;
        }
        int x = (int)MathF.Floor(middle.X), z = (int)MathF.Floor(middle.Z), y = (int)MathF.Floor(-low.Y);
        int top = y;
        while (top > y - 7 && World3D.IsSolid(x, top, z))
            top--;
        float lift = MathF.Max(0f, -(top + 1) - low.Y);
        return top == y ? 0f : lift <= 3f ? lift : MathF.Max(0f, 6f - lift);
    }

    private static float Lift(int count)
    {
        float lift = GroundLift(Quads);
        for (int i = 0; i < count; i++)
            Quads[i].Position.Y += lift;
        return lift;
    }

    // ---- King Slime and the Eye, which have no file of their own ----

    // The ninja and the crown as vanilla has them (Main.DrawNPCDirect_Inner), around the jelly.
    public static void DrawKingSlime(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, Texture2D tex,
        Rectangle frame, Vector3 right, Color light)
    {
        Vector3 eye = Matrix.Invert(effect.View).Translation, feet = GetWorldBottom(npc), center = GetWorldCenter(npc);
        int pose = frame.Height > 0 ? frame.Y / frame.Height : 0;
        Vector3 speed = States[npc.whoAmI].Vel / PxTick / 16f; // tiles per tick
        void Put(Texture2D sheet, Rectangle part, Vector3 middle, float scale, float tilt, Color shade, Func<Dots, Part[]> shape = null)
        {
            Upright(middle, right, eye with { Y = middle.Y }, part, sheet.Width, sheet.Height, scale / 32f, tilt, shade, Quads);
            TurnQuads(Quads, 6, middle, Outward(Quads, eye), Ahead(npc));
            DrawSolid(gd, effect, sheet, 6, shape);
        }
        if (TextureAssets.Ninja is { IsLoaded: true } ninja)
        {
            float sink = pose switch { 1 => 2f, 3 => -2f, 4 => -6f, _ => 0f };
            Put(ninja.Value, ninja.Value.Bounds, center - new Vector3(speed.X * 2f, speed.Y + sink / 16f, speed.Z * 2f), 1f,
                Vector3.Dot(speed, right) * 0.8f, light);
        }
        Put(tex, frame, feet + Vector3.Up * (frame.Height * npc.scale / 32f), npc.scale, 0f, npc.GetAlpha(light), Jelly);
        if (npc.color != default)
            Put(tex, frame, feet + Vector3.Up * (frame.Height * npc.scale / 32f), npc.scale, 0f, npc.GetColor(light), Jelly);
        if (TextureAssets.Extra[39] is { IsLoaded: true } crown)
        {
            float down = pose switch { 1 => -6f, 3 => 10f, 5 => 0f, _ => 2f };
            Put(crown.Value, crown.Value.Bounds, center + Vector3.Up * ((70f - down) * npc.scale / 16f), 1f, 0f, light, Crown);
        }
    }

    // A picture facing the eye, `scale` in half tiles per px, tilted clockwise on screen.
    private static void Upright(Vector3 middle, Vector3 right, Vector3 eye, Rectangle frame, int width, int height, float scale,
        float tilt, Color shade, VertexPositionColorTexture[] into)
    {
        (float sin, float cos) = MathF.SinCos(tilt);
        Vector3 lean = Lean(middle, right, eye);
        Picture(middle, (right * cos - lean * sin) * (frame.Width * scale), (right * sin + lean * cos) * (frame.Height * scale),
            frame, width, height, shade, into);
    }

    private static void Picture(Vector3 middle, Vector3 across, Vector3 up, Rectangle frame, int width, int height, Color shade,
        VertexPositionColorTexture[] into)
    {
        float u0 = (frame.X + 0.5f) / width, u1 = (frame.Right - 0.5f) / width;
        float v0 = (frame.Y + 0.5f) / height, v1 = (frame.Bottom - 0.5f) / height;
        into[0] = into[3] = new(middle - across - up, shade, new Vector2(u0, v1));
        into[1] = new(middle + across - up, shade, new Vector2(u1, v1));
        into[2] = into[4] = new(middle + across + up, shade, new Vector2(u1, v0));
        into[5] = new(middle - across + up, shade, new Vector2(u0, v0));
    }

    private static readonly Vector3[] Gaze = new Vector3[Main.maxNPCs + 1];

    // The Eye and its servants look down in their sprites, so that end points where they look: at
    // the player, or along the charge. A ball can be seen from any side, so nothing holds it back.
    internal static int EyeQuad(NPC npc, Vector3 right, Rectangle frame, int width, int height, Color shade,
        VertexPositionColorTexture[] into)
    {
        ref MobState s = ref States[npc.whoAmI];
        Vector3 center = GetWorldCenter(npc);
        Vector3 look = TerrariumSystem.Player.Position + Vector3.Up * (Player3D.Height / 2f) - center;
        if (npc.type == NPCID.EyeofCthulhu ? s.BossPhase == 2 : (npc.type == NPCID.ServantofCthulhu || Coasts(npc)) && s.Vel.LengthSquared() > 1f)
            look = npc.type == NPCID.EyeofCthulhu ? s.DashDir : s.Vel;
        look = look.LengthSquared() > 1e-4f ? Vector3.Normalize(look) : Vector3.Down;
        bool spins = IsTwin(npc) && npc.ai[0] is 1f or 2f; // vanilla's change of phase
        if (spins)
            look = Vector3.TransformNormal(look, Matrix.CreateRotationY(npc.rotation));
        Vector3 turned = spins ? look : Vector3.Lerp(Gaze[npc.whoAmI], look, 0.2f); // it swings around, it does not snap
        look = Gaze[npc.whoAmI] = turned.LengthSquared() > 0.01f ? Vector3.Normalize(turned) : look;
        // Its light side, out of the picture, stays on top.
        Vector3 across = Vector3.Cross(look, Vector3.Up);
        across = across.LengthSquared() > 1e-4f ? Vector3.Normalize(across) : right;
        float scale = npc.scale / 32f;
        // The ball, not the veins behind it, sits on the hitbox.
        center -= look * ((frame.Height - frame.Width) * scale);
        Picture(center, across * (frame.Width * scale), -look * (frame.Height * scale), frame, width, height, shade, into);
        return 6;
    }

    public static void DrawEye(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, Texture2D tex, Rectangle frame, Vector3 right, Color shade)
        => DrawSolid(gd, effect, tex, EyeQuad(npc, right, frame, tex.Width, tex.Height, shade, Quads), Eye);

    // What belongs to a boss is drawn as brightly as it is: night must not hide what kills.
    internal static bool IsBossPart(NPC npc)
        => npc.boss || npc.type is NPCID.ServantofCthulhu || IsSkeletron(npc) || IsBrain(npc) || IsBossWorm(npc) || IsSwungBoss(npc) || IsWallPart(npc);
}
