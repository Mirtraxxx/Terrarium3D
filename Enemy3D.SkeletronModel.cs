using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReLogic.Content;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;

namespace Terrarium3D;

// Skeletron built of blocks: a skull with a jaw, hands with fingers and the arm bones between.
// All places are in dots of vanilla's sprites (40 x 51 the head, 28 x 38 a hand, 13 x 49 a bone).
public static partial class Enemy3D
{
    private const int SkullZ = 26; // the layer the ears are at
    private const int Dark = 216; // sockets, nose and what is between the teeth

    // Where a skull's face is in its picture: its middle, the row its mouth begins at and its last one.
    internal readonly record struct SkullFace(float X, int Mouth, int Chin, bool Glows);

    internal static readonly SkullFace SkeletronFace = new(20.5f, 34, 50, false);

    // ---- the skull ----

    // How far a row of the skull goes to the front and to the back of the ears.
    private static (float Front, float Back) SkullDepth(int y)
    {
        float Round(float middle, float reach) => MathF.Sqrt(MathF.Max(0f, 1f - MathF.Pow((y + 0.5f - middle) / reach, 2f)));
        float front = y < 13 ? 20f * Round(13f, 13.5f) : y < 19 ? 20f : y < 29 ? 18.5f : 17.5f;
        float back = y < 14 ? 25f * Round(14f, 14.5f) : y < 30 ? 25f * Round(14f, 17f) : -3f;
        return (front, back);
    }

    private static float HalfRow(Dots dots, SkullFace f, int y)
    {
        int from = 0, to = dots.Width - 1;
        while (from < to && !dots.Full(from, y)) from++;
        while (to > from && !dots.Full(to, y)) to--;
        return MathF.Max(f.X - from, to + 1 - f.X);
    }

    // Whether a dot of the face belongs to an eye or the nose, and how deep that is.
    private static int Hollow(Dots dots, SkullFace f, int x, int y)
    {
        float off = MathF.Abs(x + 0.5f - f.X);
        int up = f.Mouth - y;
        if (f.Glows && up is >= 12 and <= 16 && off is > 5f and < 13f && Dots.Light(dots[x, y]) >= Dark)
            return 5; // the light in it
        if (!dots.Full(x, y) || Dots.Light(dots[x, y]) >= Dark)
            return 0;
        if (up is >= 8 and <= 21 && off is > 3f and < 17f && off < HalfRow(dots, f, y) - 2f)
            return 9;
        return up is >= 3 and <= 12 && off < 5f ? 5 : 0;
    }

    internal static Part[] BuildSkull(Dots dots, SkullFace f)
    {
        int mouth = f.Mouth, split = mouth + 5, chin = f.Chin, down = mouth - 34;
        Cell[] tones = dots.Tones(288, f.Glows);
        Cell pit = Tone(dots.Tones(0), 0.05f).Dim(0.8f), tooth = Tone(tones, 0.98f), gap = Tone(dots.Tones(144), 0.02f);
        int depth = SkullZ + 28;
        var skull = new Blocks(dots.Width, dots.Height, depth);
        var jaw = new Blocks(dots.Width, dots.Height, depth);

        Cell Bone(int x, int y, int z, float light)
            => Tone(tones, light + 0.1f * Grain(x / 3, y / 2, z / 3) + 0.05f * Grain(x, y, z));

        for (int y = 0; y < split; y++)
        {
            (float front, float back) = SkullDepth(y - down);
            float half = y < mouth - 4 ? HalfRow(dots, f, y) : 13f;
            for (int x = 0; x < dots.Width; x++)
            {
                float dx = x + 0.5f - f.X, off = MathF.Abs(dx);
                int face = -1; // the foremost layer here
                for (int z = depth - 1; z >= 0; z--)
                {
                    float dz = z + 0.5f - SkullZ, wide = half;
                    if (y < mouth - 11) // the temple, above the cheekbone's arch
                        wide -= 5f * MathF.Max(0f, 1f - MathF.Pow((dz - 3f) / 9f, 2f) - MathF.Pow((y - down - 19f) / 6f, 2f));
                    else if (mouth - y is > 4 and <= 7 && dz is > -9f and < 9f)
                        wide -= 4f; // room for the jaw's hinge
                    if (off >= wide || dz > front || dz < -back)
                        continue;
                    float power = dz > 0f ? 2.6f : 2.1f;
                    float reach = dz > 0f ? dz / front : back > 0f ? dz / back : 0f;
                    if (MathF.Pow(off / wide, power) + MathF.Pow(MathF.Abs(reach), power) > 1f)
                        continue;
                    if (face < 0)
                        face = z;
                    bool shown = dz > front * 0.35f;
                    int hollow = Hollow(dots, f, x, y);
                    if (y >= mouth + 1 && off < 9.5f && dz > 6f && dz < front - 4f)
                        continue; // the mouth
                    if (y >= mouth && off < 10.5f && shown && Dots.Light(dots[x, y]) < Dark)
                        hollow = 3; // between the teeth
                    if (shown && hollow > 0 && face - z < hollow)
                        continue;
                    Cell color;
                    if (shown && hollow == 5 && y < mouth - 11 && Dots.Light(dots[x, y]) >= Dark)
                        color = Dots.At(x, y);
                    else if (shown && hollow > 0)
                        color = face - z < hollow + 1 ? pit.Dim(y < mouth - 5 ? 0.8f : 1f) : pit;
                    else if (shown && z >= face - 1)
                        color = dots.Inner(x, y, f.X);
                    else if (shown && NearHollow(dots, f, x, y))
                        color = dots.Inner(x, y, f.X).Dim(0.55f); // a socket's wall
                    else if (y > mouth && back < 0f)
                        color = y > mouth + 1 && off > 9f ? (z % 4 == 0 ? gap : tooth) : pit; // the back teeth, and the throat behind them
                    else
                    {
                        float light = 0.62f - 0.022f * (y - down - 11);
                        // The seams of the skull's plates: from the crown back, then down to both ears.
                        bool seam = dz < -2f && off < 1f && y - down < 10 || dz < -6f && MathF.Abs(y - down - 9f - off * 0.75f + 1.2f * (((int)off + 1) / 2 % 2)) < 0.8f;
                        bool ear = mouth - y is 8 or 9 && dz is > -12f and < -9f;
                        bool neck = y == mouth - 5 && new Vector2(dx, dz + 1f).Length() < 5f;
                        color = ear || neck ? pit : seam ? Bone(x, y, z, light - 0.3f).Dim(0.6f)
                            : Bone(x, y, z, light - 0.06f * (half - wide));
                    }
                    skull[x, y, z] = color;
                }
            }
        }
        for (int y = mouth - 8; y <= chin; y++)
            for (int x = 0; x < dots.Width; x++)
            {
                float dx = x + 0.5f - f.X, off = MathF.Abs(dx);
                int face = -1;
                for (int z = depth - 1; z >= 0; z--)
                {
                    float dz = z + 0.5f - SkullZ;
                    if (dz < -8f)
                        break;
                    bool full, teeth = false;
                    Cell color;
                    if (dz > 5f) // the chin
                    {
                        if (y < split)
                            continue;
                        float wide = MathF.Min(HalfRow(dots, f, y), 14.5f), front = y < mouth + 10 ? 17f : 17f - 0.12f * MathF.Pow(y - mouth - 9, 2f);
                        float Ring(float w, float f) => MathF.Pow(off / MathF.Max(1f, w), 2.4f) + MathF.Pow((dz - 5f) / MathF.Max(1f, f - 5f), 2.4f);
                        full = Ring(wide, front) <= 1f && Ring(wide - 4f, front - 4f) > 1f;
                        if (!full)
                            continue;
                        if (face < 0)
                            face = z;
                        bool shown = dz > front * 0.5f;
                        teeth = y < split + 4;
                        if (teeth && shown && off < 10.5f)
                        {
                            bool dark = Dots.Light(dots[x, y]) < Dark;
                            if (dark && (y < split + 2 || face - z < 2))
                                continue; // between the teeth, and open air above them
                            color = dark ? pit : dots.Inner(x, y, f.X);
                        }
                        else if (teeth && y < split + 3)
                        {
                            if (y == split && z % 4 == 0)
                                continue;
                            color = z % 4 == 0 ? gap : tooth;
                        }
                        else
                            color = shown && z >= face - 1 ? dots.Inner(x, y, f.X) : Bone(x, y, z, 0.5f - 0.02f * (y - split));
                    }
                    else // back along both sides, then up to the hinge
                    {
                        float outer = 14.5f + 2.5f * MathF.Min(1f, (5f - dz) / 8f), rise = (5f - dz) / 13f;
                        bool branch = dz < -1f && y < mouth + 11 && dz > -8f + (y > mouth + 6 ? (y - mouth - 6) * 0.8f : 0f);
                        bool body = y >= split && y <= chin - 1f - 3f * rise;
                        full = off < outer && off > outer - 3f && (branch || body);
                        if (!full)
                            continue;
                        teeth = body && !branch && y < split + 3;
                        if (teeth && y == split && z % 4 == 0)
                            continue;
                        color = teeth ? z % 4 == 0 ? gap : tooth : Bone(x, y, z, 0.42f - 0.015f * (y - mouth));
                    }
                    jaw[x, y, z] = color;
                }
            }
        return [Build(skull, dots, new Vector3(f.X, dots.Height / 2f, SkullZ)), Build(jaw, dots, new Vector3(f.X, mouth - 6f, SkullZ - 5f))];
    }

    private static bool NearHollow(Dots dots, SkullFace f, int x, int y)
    {
        for (int j = -1; j <= 1; j++)
            for (int i = -1; i <= 1; i++)
                if (Hollow(dots, f, x + i, y + j) > 0)
                    return true;
        return false;
    }

    // ---- the hands ----

    // The middle of the row where each finger's bones meet, from the knuckle down.
    private static readonly (float X, int Y)[][] Fingers =
    {
        [(2.5f, 20), (2.5f, 26), (2f, 31)],
        [(7.5f, 20), (7.5f, 27), (7.5f, 32)],
        [(13f, 21), (13.5f, 28), (13f, 33)],
        [(20.5f, 20), (20.5f, 27), (21f, 32)],
    };
    private const float HandZ = 6f;

    private static Blocks Turned(Dots dots, Of of, float deepest)
    {
        var b = new Blocks(dots.Width, dots.Height, (int)MathF.Ceiling(deepest) * 2);
        Round(b, dots, of, deepest);
        return b;
    }

    // The palm, the thumb, then three bones for each finger.
    internal static Part[] BuildHand(Dots dots)
    {
        if (dots.Width != 28 || dots.Height != 38)
            return null;
        bool Thumb(int x, int y) => y is >= 8 and < 23 && x >= (y < 13 ? 19 : 21) && !(y >= 13 && x < 22);
        int FingerAt(int x) => x < 5 ? 0 : x < 11 ? 1 : x < 17 ? 2 : 3;
        Part Bone(Of of, Vector3 joint) => Build(Turned(dots, of, HandZ), dots, joint);

        var parts = new Part[2 + Fingers.Length * 3];
        parts[0] = Bone((x, y) => !Thumb(x, y) && y < Fingers[FingerAt(x)][0].Y, new Vector3(14f, 19f, HandZ));
        parts[1] = Bone(Thumb, new Vector3(19.5f, 8f, HandZ));
        for (int f = 0; f < Fingers.Length; f++)
            for (int i = 0; i < 3; i++)
            {
                int finger = f, from = Fingers[f][i].Y, to = i < 2 ? Fingers[f][i + 1].Y : dots.Height;
                parts[2 + f * 3 + i] = Bone((x, y) => y >= from && y < to && FingerAt(x) == finger && !Thumb(x, y),
                    new Vector3(Fingers[f][i].X, from, HandZ));
            }
        return parts;
    }

    // ---- the arms ----

    internal static Part[] BuildArm(Dots dots)
    {
        if (dots.Width != 13 || dots.Height != 49)
            return null;
        // Two bones side by side, though the picture's ends touch.
        Blocks left = Turned(dots, (x, _) => x < 6, 4f), right = Turned(dots, (x, _) => x >= 6, 4f);
        for (int z = 0; z < right.Depth; z++)
            for (int y = 0; y < right.Height; y++)
                for (int x = 6; x < right.Width; x++)
                    left[x, y, z] = right[x, y, z];
        return [Build(left, dots, new Vector3(6.5f, 24.5f, 4f))];
    }

    // ---- how they are held ----

    internal static readonly Matrix[] Joints = new Matrix[2 + 4 * 3];

    private static Matrix At(Part[] model, int part, int parent, Matrix turn)
    {
        Vector3 off = model[part].Joint - model[parent].Joint;
        return turn * Matrix.CreateTranslation(off.X, -off.Y, off.Z) * Joints[parent];
    }

    private static float SpriteScale(NPC npc) => npc.scale * Texel / 16f;

    private static Vector3 LookOf(NPC npc)
    {
        float yaw = States[npc.whoAmI].Look;
        return new Vector3(-MathF.Sin(yaw), 0f, -MathF.Cos(yaw));
    }

    // The head looks down at the player and spins about the way it looks.
    internal static Matrix HeadStand(NPC npc, Vector3 center, Vector3 look)
    {
        Vector3 to = TerrariumSystem.Player.Position + Vector3.Up * Player3D.EyeHeight - center;
        float down = Math.Clamp(MathF.Atan2(-to.Y, MathF.Max(1f, Flat(to))), -0.5f, 1.2f);
        // Spinning about any other line would bring its crown round to the player instead of its face.
        if (npc.ai[1] is 1f or 2f && Flat(to) > 0.01f)
        {
            look = Vector3.Normalize(new Vector3(to.X, 0f, to.Z));
            down = MathF.Atan2(-to.Y, Flat(to));
        }
        return Matrix.CreateScale(SpriteScale(npc)) * Matrix.CreateRotationZ(-npc.rotation) * Matrix.CreateRotationX(down)
            * Stand(Vector3.Up, look) * Matrix.CreateTranslation(center);
    }

    internal static void PoseHead(Part[] model, Matrix stand, float open)
    {
        Joints[0] = stand;
        Joints[1] = At(model, 1, 0, Matrix.CreateRotationX(open));
    }

    // `grip` from 0, the fingers straight, to 1, a fist.
    internal static void PoseHand(Part[] model, Matrix stand, float grip)
    {
        Joints[0] = stand;
        Joints[1] = At(model, 1, 0, Matrix.CreateRotationZ(-0.35f * grip) * Matrix.CreateRotationX(0.5f * grip));
        for (int f = 0; f < 4; f++)
        {
            float bend = grip + 0.06f * MathF.Sin(Main.GlobalTimeWrappedHourly * 2.2f - f * 0.8f); // one after the other
            for (int i = 0; i < 3; i++)
                Joints[2 + f * 3 + i] = At(model, 2 + f * 3 + i, i == 0 ? 0 : 1 + f * 3 + i,
                    Matrix.CreateRotationX(bend * (i == 0 ? 1.1f : 1.4f)) * Matrix.CreateRotationZ(i == 0 ? (1.5f - f) * -0.12f * (1f - grip) : 0f));
        }
    }

    // How far the jaw is open or the hand shut, eased by 1/8 a tick, and where the head looks:
    // s.Yaw may leave the player at its back, see Face.
    private static void MoveLimbs(ref MobState s, NPC npc, Vector3 velocity, Vector3 to)
    {
        if (Flat(to) > 32f)
            TurnToward(ref s.Look, YawFromVector(to.X, to.Z), 4f, Tick);
        float limb = npc.type != NPCID.SkeletronHand ? npc.ai[1] is 1f or 2f ? 0.6f : 0.08f + 0.05f * MathF.Sin(npc.ai[2] * 0.05f)
            : 0.15f + 0.55f * MathF.Min(1f, velocity.Length() / 14f);
        s.Limb += (limb - s.Limb) / 8f;
    }

    private static readonly Func<Dots, Part[]> SkeletronSkull = d => d.Width == 40 && d.Height == 51 ? BuildSkull(d, SkeletronFace) : null, // another sprite's skull is elsewhere in it
        SkeletronHands = BuildHand, BoneRods = BuildArm;

    public static void DrawSkeletron(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, Texture2D tex,
        Rectangle frame, Vector3 right, Color shade)
    {
        Vector3 eye = Matrix.Invert(effect.View).Translation;
        bool isHand = npc.type == NPCID.SkeletronHand;
        SpriteQuad(npc, right, eye, frame, tex.Width, tex.Height, shade, Quads);
        Vector3 lift = Vector3.Up * GroundLift(Quads), center = (Quads[0].Position + Quads[2].Position) / 2f + lift;
        Part[] model = ModelOf(gd, tex, frame, isHand ? SkeletronHands : SkeletronSkull);
        if (model == null)
        {
            Lift(6);
            DrawSolid(gd, effect, tex, 6);
            return;
        }
        float scale = SpriteScale(npc), limb = States[npc.whoAmI].Limb, distance = Vector3.Distance(eye, center);
        if (!isHand)
        {
            PoseHead(model, HeadStand(npc, center, LookOf(npc)), limb);
            DrawModel(gd, effect, tex, model, Joints, distance - 24f * scale, shade);
            return;
        }
        NPC head = Main.npc[(int)npc.ai[1]];
        Vector3 ahead = LookOf(head);
        Vector3 along = DrawArm(gd, effect, npc, head, TextureAssets.BoneArm, lift, ahead, eye, shade);
        Matrix flip = Matrix.CreateScale(npc.ai[0] < 0f ? -scale : scale, scale, scale);
        PoseHand(model, flip * Stand(along, ahead) * Matrix.CreateTranslation(center), limb);
        DrawModel(gd, effect, tex, model, Joints, distance - 16f * scale, shade);
    }

    // The way the bone at the hand goes.
    private static Vector3 DrawArm(GraphicsDevice gd, AlphaTestEffect effect, NPC hand, NPC head, Asset<Texture2D> bone, Vector3 lift, Vector3 ahead,
        Vector3 eye, Color shade)
    {
        Span<(Vector3 Middle, Vector3 Along)> bones = stackalloc (Vector3, Vector3)[2];
        ArmBones(hand, head, lift, bones);
        if (bone is { IsLoaded: true, Value: var arm } && ModelOf(gd, arm, arm.Bounds, BoneRods) is { } rods)
            foreach ((Vector3 middle, Vector3 along) in bones)
            {
                Joints[0] = Matrix.CreateScale(Texel / 16f) * Stand(along, ahead) * Matrix.CreateTranslation(middle);
                DrawModel(gd, effect, arm, rods, Joints, Vector3.Distance(eye, middle) - 3f, shade);
            }
        return bones[0].Along;
    }

    // The two bones vanilla draws from a hand toward points beside its head (Main.DrawNPCExtras).
    internal static void ArmBones(NPC hand, NPC head, Vector3 lift, Span<(Vector3 Middle, Vector3 Along)> into)
    {
        float way = hand.ai[0];
        Vector3 side = Side(States[head.whoAmI].Yaw), headCenter = GetWorldCenter(head);
        Vector3 from = GetWorldBottom(hand) + lift + Vector3.Up * ((hand.height - 20f) / 16f) - side * (5f * way / 16f);
        for (int bone = 0; bone < 2; bone++)
        {
            Vector3 joint = headCenter - side * ((bone == 0 ? 200f : 50f) * way / 16f)
                - Vector3.Up * ((bone == 0 ? 130f : 80f) / 16f);
            Vector3 along = Vector3.Normalize(joint - from);
            Vector3 middle = from + along * ((bone == 0 ? 92f : 60f) / 16f);
            into[bone] = (middle, along);
            from = middle + along * (46f / 16f);
        }
    }
}
