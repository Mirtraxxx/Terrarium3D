using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.ID;

namespace Terrarium3D;

// Queen Bee and the bees she releases run vanilla's own AI, swung into the plane through
// them and the player (Enemy3D.Ranged.cs): vanilla's X only ever means "toward the player"
// for them. She needs her own way in and out of that plane, because a charge has to stay
// straight when it misses, the world ends in depth, and she leaves along the world's X.
public static partial class Enemy3D
{
    internal static bool IsHive(NPC npc) => npc.type is NPCID.QueenBee or NPCID.Bee or NPCID.BeeSmall;

    // ai[0] 0 counts line-ups and charges in ai[1]: odd is a charge, braking once ai[2] is 1.
    private static bool Charging(NPC npc) => npc.ai[0] == 0f && npc.ai[1] % 2f == 1f && npc.ai[2] == 0f;

    // Vanilla brings her in from beside the screen; here from any side the depth has room
    // for. Close by, as when 3D is switched on mid-fight, she stays about level with the player.
    private static void InitQueenBee(ref MobState s, NPC npc, Player3D player)
    {
        s.Pos.Z = player.Position.Z + (Main.rand.NextFloat() * 1.4f - 0.7f) * MathF.Abs(s.Pos.X - player.Position.X);
        s.Vel = new Vector3(npc.velocity.X, -npc.velocity.Y, 0f) * PxTick;
        s.Yaw = YawFromVector(player.Position.X - s.Pos.X, player.Position.Z - s.Pos.Z);
    }

    private static void OnQueenBeeAI(On_NPC.orig_VanillaAI orig, NPC npc)
    {
        if (npc.type != NPCID.QueenBee || _frame != null || Main.gameMenu || Main.netMode != NetmodeID.SinglePlayer)
        {
            orig(npc);
            return;
        }
        if (!TerrariumSystem.Active3D)
            Flatten(npc);
        else if (RunsVanillaAI(npc))
        {
            SwingQueenBee(orig, npc);
            return;
        }
        orig(npc);
    }

    // First tick back in 2D: her speed in depth goes to X, or a charge along depth would
    // hang there and never get far enough to end.
    private static void Flatten(NPC npc)
    {
        ref MobState s = ref States[npc.whoAmI];
        bool wasIn3D = s.Active && (s.HeadingX != 0f || s.HeadingZ != 0f)
            && MathF.Abs(npc.Center.X / 16f - s.Pos.X) < 0.1f;
        s.HeadingX = s.HeadingZ = 0f;
        if (!wasIn3D)
            return;
        Vector3 to = TerrariumSystem.Player.Position - s.Pos;
        float side = (to.X < 0f) == (s.Vel.X * to.X + s.Vel.Z * to.Z < 0f) ? 1f : -1f;
        npc.velocity.X = side * Flat(s.Vel) / PxTick;
    }

    private static void SwingQueenBee(On_NPC.orig_VanillaAI orig, NPC npc)
    {
        ref MobState s = ref States[npc.whoAmI];
        Player body = Main.player[Main.myPlayer];
        bool leaving = npc.ai[0] == 5f || body.dead, charging = Charging(npc);
        // Where Update stops her in depth.
        float edge = Math.Clamp(npc.width / 32f, 0.8f, 3.6f) + 0.15f;
        float outward = s.Pos.Z <= edge ? -1f : s.Pos.Z >= World3D.Depth - edge ? 1f : 0f;
        Vector3 to = TerrariumSystem.Player.Position - s.Pos;
        if (charging && s.Vel.Z * outward > 0f)
        {
            // She slides along the end of the world while that still is a charge;
            // otherwise this is as far as she can get, and she brakes as vanilla would.
            float speed = Flat(s.Vel);
            s.Vel.Z = 0f;
            if (s.Vel.X * to.X <= 0f || MathF.Abs(s.Vel.X) < speed * 0.5f)
            {
                npc.ai[2] = 1f;
                charging = false;
            }
        }

        _spawns = _shots = 0;
        Vector2 real;
        if (leaving) // for the nearer end of the world's X, wherever the player is
        {
            real = body.position;
            (_hx, _hz) = (s.HeadingX, s.HeadingZ) = (1f, 0f);
            _cx = npc.Center.X;
            _at = s.Pos;
            _frame = npc;
        }
        else
            real = EnterPlane(npc, s.Pos, npc.Center.X, ref s.HeadingX, ref s.HeadingZ);
        npc.velocity = Swung(s.Vel);
        npc.direction = npc.spriteDirection = -MathF.Sin(s.Yaw) * _hx - MathF.Cos(s.Yaw) * _hz < 0f ? -1 : 1;
        try { orig(npc); }
        finally { LeavePlane(real); }
        for (int i = 0; i < _spawns; i++) // thrown after NewNPC returns
            States[Spawns[i]].Vel = SwungBack(Main.npc[Spawns[i]].velocity);

        // Speed across the plane is not vanilla's to see. A charge keeps it, so it stays
        // straight past a player who dodged; a new one is aimed afresh; else it dies out.
        bool pushed = npc.ai[0] == 0f && npc.ai[1] % 2f == 0f && outward != 0f;
        float keep = Charging(npc) ? (charging ? 1f : 0f) : pushed ? 1f : leaving ? 0.98f : 0.9f;
        float along = s.Vel.X * _hx + s.Vel.Z * _hz;
        s.Vel = SwungBack(npc.velocity)
            + new Vector3(s.Vel.X - along * _hx, 0f, s.Vel.Z - along * _hz) * keep;
        if (pushed && s.Vel.Z * outward > 0f)
        {
            // Backing off for a charge with the end of the world behind her: go around instead.
            s.Vel.X = Math.Clamp(s.Vel.X + (to.X > 0f ? -1f : 1f) * MathF.Abs(s.Vel.Z), -16f * PxTick, 16f * PxTick);
            s.Vel.Z = 0f;
        }
        if ((npc.localAI[0] == 1f || leaving) && Flat(s.Vel) > PxTick)
            s.Yaw = YawFromVector(s.Vel.X, s.Vel.Z);
        else if (npc.direction != 0)
            s.Yaw = YawFromVector(_hx * npc.direction, _hz * npc.direction);
    }

    // ---- drawing ----

    private static readonly bool[] LooksRight = new bool[Main.maxNPCs + 1];

    // Which way the sprite faces on screen. Flying straight at the camera there is no
    // such way: it keeps the last one.
    private static bool FacesRight(NPC npc, Vector3 right)
    {
        ref MobState s = ref States[npc.whoAmI];
        var ahead = new Vector3(-MathF.Sin(s.Yaw), 0f, -MathF.Cos(s.Yaw));
        if (npc.type != NPCID.QueenBee && Flat(s.Vel) > 0.5f)
            ahead = new Vector3(s.Vel.X, 0f, s.Vel.Z) / Flat(s.Vel);
        float across = Vector3.Dot(ahead, right);
        if (MathF.Abs(across) > 0.08f)
            LooksRight[npc.whoAmI] = across > 0f;
        return LooksRight[npc.whoAmI];
    }

    // A quad facing the eye, with vanilla's rotation: bees tilt with their speed across the
    // picture, the queen flies level.
    internal static int HiveQuad(NPC npc, Vector3 right, Vector3 eye, Rectangle frame, int width, int height, Color shade,
        VertexPositionColorTexture[] into)
    {
        float scale = npc.scale / 32f;
        float turn = npc.type == NPCID.QueenBee ? npc.rotation : Vector3.Dot(States[npc.whoAmI].Vel, right) / PxTick * 0.2f;
        (float sin, float cos) = MathF.SinCos(turn);
        Vector3 center = GetWorldBottom(npc) + Vector3.Up * (frame.Height * scale);
        Vector3 lean = Lean(center, right, eye);
        Vector3 across = (right * cos - lean * sin) * (frame.Width * scale);
        Vector3 up = (right * sin + lean * cos) * (frame.Height * scale);
        float u0 = (frame.X + 0.5f) / width, u1 = (frame.Right - 0.5f) / width;
        float v0 = (frame.Y + 0.5f) / height, v1 = (frame.Bottom - 0.5f) / height;
        if (FacesRight(npc, right)) // the sprites are drawn looking left
            (u0, u1) = (u1, u0);
        into[0] = into[3] = new(center - across - up, shade, new Vector2(u0, v1));
        into[1] = new(center + across - up, shade, new Vector2(u1, v1));
        into[2] = into[4] = new(center + across + up, shade, new Vector2(u1, v0));
        into[5] = new(center - across + up, shade, new Vector2(u0, v0));
        return 6;
    }

    public static void DrawHive(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, Texture2D tex,
        Rectangle frame, Vector3 right, Color shade)
    {
        Vector3 eye = Matrix.Invert(effect.View).Translation;
        // Charging she is seen from the side, hovering from the front.
        bool side = npc.type == NPCID.QueenBee && frame.Y < frame.Height * 4;
        if (side)
            frame.Y = 0; // the others have the wings before the body
        int count = HiveQuad(npc, right, npc.type == NPCID.QueenBee ? LevelWith(eye, npc) : eye, frame, tex.Width, tex.Height, shade, Quads);
        if (npc.type != NPCID.QueenBee)
        {
            Draw(gd, effect, tex, count);
            return;
        }
        Lift(count);
        Vector3 shown = !side ? Outward(Quads, eye) : LooksRight[npc.whoAmI] ? right : -right;
        TurnQuads(Quads, count, GetWorldCenter(npc), shown, Ahead(npc));
        if (!side || ModelOf(gd, tex, frame, BeeSide) is not { Length: 3 } bee)
        {
            DrawSolid(gd, effect, tex, count, side ? BeeSide : BeeFront);
            return;
        }
        Matrix world = Matrix.CreateScale(Texel, -Texel, Texel) * SolidWorld(Quads.AsSpan(0, 6), tex.Width, tex.Height, out _);
        float beat = 0.6f + 0.6f * MathF.Sin(Main.GlobalTimeWrappedHourly * MathHelper.TwoPi * 5f); // from upright to level
        Span<Matrix> at = stackalloc Matrix[3];
        at[0] = world;
        for (int i = 1; i < 3; i++)
        {
            Vector3 joint = bee[i].Joint;
            at[i] = Matrix.CreateRotationX(i == 1 ? -beat : beat) * Matrix.CreateTranslation(joint.X, -joint.Y, joint.Z) * world;
        }
        DrawModel(gd, effect, tex, bee, at, DistanceTo(Quads.AsSpan(0, 6), eye), shade);
    }
}
