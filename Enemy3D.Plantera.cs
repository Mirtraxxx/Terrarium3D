using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;

namespace Terrarium3D;

// Plantera: vanilla's AI, swung (Enemy3D.Swung.cs), for what she shoots and when. She hangs from
// three hooks, and her vines from her and from them, which is a matter of all three axes: how they
// move is worked out here, by vanilla's rules and numbers. What the hooks hold on to is a block of
// the voxel world, where vanilla takes one of the 2D map.
public static partial class Enemy3D
{
    internal static bool IsPlanteraPart(NPC npc) => npc.type is NPCID.Plantera or NPCID.PlanterasHook or NPCID.PlanterasTentacle;

    private static NPC Flower
        => NPC.plantBoss >= 0 && Main.npc[NPC.plantBoss] is { active: true, type: NPCID.Plantera } flower ? flower : null;

    private static float Drive(float speed, float goal, float gain)
    {
        if (speed < goal)
            return speed + (speed < 0f && goal > 0f ? gain * 3f : gain);
        return speed > goal ? speed - (speed > 0f && goal < 0f ? gain * 3f : gain) : speed;
    }

    private static void SwingPlantera(On_NPC.orig_VanillaAI orig, NPC npc)
    {
        ref MobState s = ref States[npc.whoAmI];
        Vector3 v = new Vector3(s.Vel.X, -s.Vel.Y, s.Vel.Z) / PxTick, mean = Vector3.Zero;
        SwingBoss(orig, npc);
        int hooks = 0;
        for (int i = 0; i < Main.maxNPCs && hooks < 3; i++)
            if (Main.npc[i].active && Main.npc[i].type == NPCID.PlanterasHook && States[i].Active)
            {
                mean += CenterPx(States[i], Main.npc[i]);
                hooks++;
            }
        if (hooks == 0)
            return;
        Player body = Main.LocalPlayer;
        float speed = npc.life < npc.lifeMax / 4 ? 7f : npc.life < npc.lifeMax / 2 ? 5f : 2.5f;
        float gain = npc.life < npc.lifeMax / 2 ? 0.05f : 0.025f, reach = 500f;
        if (body.dead || !body.ZoneJungle || body.position.Y < Main.worldSurface * 16.0 || body.position.Y > Main.UnderworldLayer * 16)
            (speed, gain, reach) = (speed + 8f, 0.15f, reach + 350f);
        if (Main.expertMode)
            (speed, gain, reach) = ((speed + 1f) * 1.1f, (gain + 0.01f) * 1.1f, reach + 150f);
        if (Main.getGoodWorld)
            (speed, gain) = (speed * 1.15f, gain * 1.15f);
        mean /= hooks;
        Vector3 to = PlayerPx(TerrariumSystem.Player) - mean;
        if (body.dead)
            (to, speed) = (-to, speed + 8f);
        to *= MathF.Min(1f, reach / MathF.Max(to.Length(), 0.01f));
        to += mean - CenterPx(s, npc);
        float far = to.Length();
        if (far >= speed)
        {
            to *= speed / far;
            float hx = s.HeadingX, hz = s.HeadingZ; // each axis on its own, as in vanilla: along the line to the player, across it, and down
            float along = Drive(v.X * hx + v.Z * hz, to.X * hx + to.Z * hz, gain), across = Drive(v.Z * hx - v.X * hz, to.Z * hx - to.X * hz, gain);
            v = new Vector3(along * hx - across * hz, Drive(v.Y, to.Y, gain), along * hz + across * hx);
        }
        s.Vel = new Vector3(v.X, -v.Y, v.Z) * PxTick;
        TurnAtEdge(ref s, npc, false);
    }

    // Vanilla's AI in the plane through a hook and what it is on its way to hold.
    private static void SwingHook(On_NPC.orig_VanillaAI orig, NPC npc)
    {
        ref MobState s = ref States[npc.whoAmI];
        bool holds = npc.ai[0] > 0f && npc.ai[1] > 0f;
        if (holds && MathF.Abs(s.Spot.X + 0.5f - npc.ai[0]) > 0.1f) // it took hold in 2D
            s.Spot = new Vector3(npc.ai[0] - 0.5f, 0.5f - npc.ai[1], s.Pos.Z);
        Vector3 way = s.Spot - s.Pos;
        float flat = Flat(way);
        (s.HeadingX, s.HeadingZ) = holds && flat > 0.01f ? (way.X / flat, way.Z / flat) : (1f, 0f);
        Vector2 real = HoldPlane(npc, s.Pos, npc.Center.X, s.HeadingX, s.HeadingZ);
        if (holds)
            (npc.ai[0], npc.ai[1]) = (SwungX(s.Spot.X, s.Spot.Z) / 16f + 0.5f, 0.5f - s.Spot.Y);
        var spot = new Vector2(npc.ai[0], npc.ai[1]);
        RunSwung(orig, npc, real);
        s.Vel = SwungBack(npc.velocity);
        if (npc.ai[0] != spot.X || npc.ai[1] != spot.Y) // it lets go
        {
            s.Vel = Vector3.Zero;
            if (!FindGrip(!holds, ref s.Spot))
            {
                (npc.ai[0], npc.ai[1]) = holds ? (s.Spot.X + 0.5f, 0.5f - s.Spot.Y) : (0f, 0f);
                return;
            }
        }
        if (npc.ai[0] > 0f)
            (npc.ai[0], npc.ai[1]) = (s.Spot.X + 0.5f, 0.5f - s.Spot.Y);
    }

    // Any block near the player, one that shows if there is one; walls, once there is nothing else.
    private static bool FindGrip(bool first, ref Vector3 spot)
    {
        if (Flower is not { } flower)
            return false;
        Vector3 near = TerrariumSystem.Player.Position, her = GetWorldCenter(flower);
        if (Main.LocalPlayer.dead)
            near = her - Vector3.Up * 25f;
        else if (first)
            near = (near + her) / 2f;
        int cx = (int)MathF.Floor(near.X), cy = (int)MathF.Floor(-near.Y), cz = (int)MathF.Floor(near.Z);
        for (int tries = 1; tries <= 1000; tries++)
        {
            int range = 20 + tries / 10;
            int x = cx + Main.rand.Next(-range, range + 1), y = cy + Main.rand.Next(-range, range + 1), z = cz + Main.rand.Next(-range, range + 1);
            if (z < 1 || z > World3D.Depth - 2 || !WorldGen.InWorld(x, y, 2))
                continue;
            bool grips = World3D.IsSolid(x, y, z)
                ? tries > 500 || !World3D.IsSolid(x, y - 1, z) || !World3D.IsSolid(x, y + 1, z) || !World3D.IsSolid(x - 1, y, z)
                    || !World3D.IsSolid(x + 1, y, z) || !World3D.IsSolid(x, y, z - 1) || !World3D.IsSolid(x, y, z + 1)
                : tries > 500 && Main.tile[x, y].WallType != WallID.None;
            if (!grips)
                continue;
            spot = new Vector3(x + 0.5f, -y - 0.5f, z + 0.5f);
            return true;
        }
        return false;
    }

    // ai[0], ai[1]: which way from its root a vine reaches, picked anew now and then. Spot.Z is how
    // much of that is in depth.
    private static void SwingTentacle(On_NPC.orig_VanillaAI orig, NPC npc)
    {
        ref MobState s = ref States[npc.whoAmI];
        var way = new Vector2(npc.ai[0], npc.ai[1]);
        Vector3 v = new Vector3(s.Vel.X, -s.Vel.Y, s.Vel.Z) / PxTick;
        RunSwung(orig, npc, HoldPlane(npc, s.Pos, npc.Center.X, 1f, 0f));
        if (!npc.active || Flower is not { } flower || Root(npc) is not { } root)
            return;
        if (npc.ai[0] != way.X || npc.ai[1] != way.Y)
            s.Spot.Z = Main.rand.Next(-100, 101);
        float reach = 200f + (flower.life < flower.lifeMax * 0.25 ? 100f : 0f) + (flower.life < flower.lifeMax * 0.1 ? 100f : 0f), gain = 0.2f;
        if (Main.expertMode)
            (reach, gain) = (reach + (1f - npc.life / (float)npc.lifeMax) * 300f, gain + 0.3f);
        if (Main.getGoodWorld)
            gain += 4f;
        var off = new Vector3(npc.ai[0], npc.ai[1], s.Spot.Z);
        off *= reach / MathF.Max(off.Length(), 0.01f);
        Vector3 to = PxOf(root) + off - CenterPx(s, npc);
        static float Reach(float speed, float to, float off, float gain)
        {
            speed += to > 0f ? gain : -gain;
            return Math.Clamp(speed * off < 0f && to * off > 0f ? speed * 0.9f : speed, -8f, 8f);
        }
        s.Vel = new Vector3(Reach(v.X, to.X, off.X, gain), -Reach(v.Y, to.Y, off.Y, gain), Reach(v.Z, to.Z, off.Z, gain)) * PxTick;
    }

    private static Vector3 PxOf(NPC npc) => CenterPx(States[npc.whoAmI], npc);

    // What a vine grows from: her, or one of her hooks.
    private static NPC Root(NPC vine)
        => vine.ai[3] > 0f ? Main.npc[(int)vine.ai[3] - 1] is { active: true } hook ? hook : null : Flower;

    // ---- drawing ----

    // The same picture `copies` times around the axis up through it: petals and claws on every side.
    internal static int AroundQuads(Vector3 center, Vector3 axis, int copies, bool left, Rectangle frame, int width, int height,
        float scale, Color shade, VertexPositionColorTexture[] into)
    {
        Vector3 across = Vector3.Cross(axis, MathF.Abs(axis.Y) < 0.9f ? Vector3.Up : Vector3.UnitX);
        across.Normalize();
        for (int i = 0; i < copies; i++)
        {
            Vector3 side = Vector3.TransformNormal(across, Matrix.CreateFromAxisAngle(axis, i * MathHelper.Pi / copies));
            (Vector3 x, Vector3 y) = left ? (-axis, side) : (side, axis);
            Picture(center, x * (frame.Width * scale / 32f), y * (frame.Height * scale / 32f), frame, width, height, shade, OneQuad);
            OneQuad.CopyTo(into, i * 6);
        }
        return copies * 6;
    }

    private static readonly VertexPositionColorTexture[] OneQuad = new VertexPositionColorTexture[6];

    public static void DrawPlantera(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, Texture2D tex, Rectangle frame, Color shade)
    {
        Vector3 center = GetWorldCenter(npc);
        NPC root = npc.type == NPCID.PlanterasHook ? Flower : npc.type == NPCID.PlanterasTentacle ? Root(npc) : null;
        if (root != null && (npc.type == NPCID.PlanterasHook ? TextureAssets.Chain26 : TextureAssets.Chain27) is { IsLoaded: true } vine)
            DrawRope(gd, effect, vine.Value, center, GetWorldCenter(root), 1f, shade);
        // She looks at the player; her hooks and vines away from where they grow.
        Vector3 axis = root != null ? center - GetWorldCenter(root)
            : TerrariumSystem.Player.Position + Vector3.Up * (Player3D.Height / 2f) - center;
        axis = axis.LengthSquared() > 0.01f ? Vector3.Normalize(axis) : Vector3.Up;
        axis = Gaze[npc.whoAmI] = TurnTo(Gaze[npc.whoAmI], axis, Vector3.Up, 0.2f);
        DrawSolid(gd, effect, tex, AroundQuads(center, axis, npc.type == NPCID.Plantera ? 3 : 2, npc.type == NPCID.PlanterasTentacle, frame,
            tex.Width, tex.Height, npc.scale, shade, Quads));
    }
}
