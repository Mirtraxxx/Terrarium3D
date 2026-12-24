using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.Audio;
using Terraria.ID;

namespace Terrarium3D;

// The Brain of Cthulhu and his Creepers: vanilla's aiStyle 54 and 55 with depth.
// A port, as Skeletron is: swung into the player's plane, the swarm would be a flat
// sheet and every teleport would land in it. States, timers, speeds and ai[] are
// vanilla's; ai[1], ai[2] hold the teleport's tile and TeleportZ its depth.
// Positions here are px with Y down, speeds px per tick, as vanilla's.
public static partial class Enemy3D
{
    internal static bool IsBrain(NPC npc) => npc.type is NPCID.BrainofCthulhu or NPCID.Creeper;

    private static void InitBrain(ref MobState s, NPC npc, Player3D player)
    {
        s.Pos.Z = player.Position.Z;
        if (npc.type == NPCID.Creeper) // come from 2D: around the Brain in depth too
        {
            if (NPC.crimsonBoss >= 0 && States[NPC.crimsonBoss].Active)
                s.Pos.Z = States[NPC.crimsonBoss].Pos.Z;
            s.Pos.Z += Main.rand.NextFloat(-5f, 5f);
        }
        s.Vel = new Vector3(npc.velocity.X, -npc.velocity.Y, 0f) * PxTick;
    }

    // False once it is gone.
    private static bool UpdateBrain(ref MobState s, NPC npc, Player3D player)
    {
        Vector3 v = new Vector3(s.Vel.X, -s.Vel.Y, s.Vel.Z) / PxTick;
        bool struck = s.Struck;
        s.Struck = false;
        if (!(npc.type == NPCID.Creeper ? CreeperAI(s, npc, player, struck, ref v) : BrainAI(ref s, npc, player, struck, ref v)))
        {
            npc.active = false;
            return false;
        }
        Vector3 step = new(v.X, -v.Y, v.Z);
        s.Vel = step * PxTick;
        s.Pos += step / 16f;
        s.OnGround = false;
        if (Flat(v) > 0.1f)
            s.Yaw = YawFromVector(v.X, v.Z);
        return true;
    }

    private static bool BrainAI(ref MobState s, NPC npc, Player3D player, bool struck, ref Vector3 v)
    {
        NPC.crimsonBoss = npc.whoAmI;
        npc.target = Main.myPlayer;
        if (npc.localAI[0] == 0f)
        {
            npc.localAI[0] = 1f;
            for (int i = NPC.GetBrainOfCthuluCreepersCount(); i > 0; i--)
                SpawnCreeper(s, npc);
        }
        Vector3 to = PlayerPx(player) - CenterPx(s, npc);
        if (Flat(to) + MathF.Abs(to.Y) > 6000f)
        {
            npc.life = 0;
            return false;
        }

        float distance = to.Length();
        if (npc.ai[0] < 0f) // open: chases the player
        {
            if (Main.getGoodWorld)
                NPC.brainOfGravity = npc.whoAmI;
            if (npc.localAI[2] == 0f)
                Open(npc);
            npc.dontTakeDamage = false;
            if (distance > 0.01f)
                v = (v * 50f + to * (8f / distance)) / 51f;
            if (npc.ai[0] == -1f)
            {
                npc.localAI[1]++;
                if (struck)
                    npc.localAI[1] -= Main.rand.Next(5);
                if (npc.localAI[1] >= 60 + Main.rand.Next(120))
                    PickSpot(ref s, npc, player, 10, 12, -2f);
            }
            else if (npc.ai[0] == -2f)
            {
                v *= 0.9f;
                npc.ai[3] += 25f;
                if (npc.ai[3] >= 255f)
                {
                    npc.ai[3] = 255f;
                    Teleport(ref s, npc, player);
                    npc.ai[0] = -3f;
                }
                npc.alpha = (int)npc.ai[3];
            }
            else if (npc.ai[0] == -3f)
            {
                npc.ai[3] -= 25f;
                if (npc.ai[3] <= 0f)
                {
                    npc.ai[3] = 0f;
                    npc.ai[0] = -1f;
                }
                npc.alpha = (int)npc.ai[3];
            }
        }
        else // drifts, unhurt, while Creepers live
        {
            float speed = Main.getGoodWorld ? 3f : 1f;
            v = distance < speed ? to : to * (speed / distance);
            if (npc.ai[0] == 0f)
            {
                if (!NPC.AnyNPCs(NPCID.Creeper))
                {
                    npc.ai[0] = -1f;
                    npc.localAI[1] = 0f;
                    npc.alpha = 0;
                }
                npc.localAI[1]++;
                if (npc.localAI[1] >= 120 + Main.rand.Next(300))
                    PickSpot(ref s, npc, player, 12, 40, 1f);
            }
            else if (npc.ai[0] == 1f)
            {
                npc.alpha += 5;
                if (npc.alpha >= 255)
                {
                    npc.alpha = 255;
                    Teleport(ref s, npc, player);
                    npc.ai[0] = 2f;
                }
            }
            else if (npc.ai[0] == 2f)
            {
                npc.alpha -= 5;
                if (npc.alpha <= 0)
                {
                    npc.alpha = 0;
                    npc.ai[0] = 0f;
                }
            }
        }

        // The player died or left the Crimson: he sinks away.
        if (Main.LocalPlayer.dead || !Main.LocalPlayer.ZoneCrimson)
        {
            if (npc.localAI[3] < 120f)
                npc.localAI[3]++;
            if (npc.localAI[3] > 60f)
                v.Y += (npc.localAI[3] - 60f) * 0.25f;
            npc.ai[0] = 2f;
            npc.alpha = 10;
        }
        else if (npc.localAI[3] > 0f)
            npc.localAI[3]--;
        return true;
    }

    private static void Open(NPC npc)
    {
        npc.localAI[2] = 1f;
        SoundEngine.PlaySound(SoundID.NPCHit1, npc.position);
        for (int gore = 392; gore <= 395; gore++)
            Gore.NewGore(npc.GetSource_FromAI(), npc.position, new Vector2(Main.rand.Next(-30, 31), Main.rand.Next(-30, 31)) * 0.2f, gore);
        for (int i = 0; i < 20; i++)
            Dust.NewDust(npc.position, npc.width, npc.height, DustID.Blood, Main.rand.Next(-30, 31) * 0.2f, Main.rand.Next(-30, 31) * 0.2f);
        SoundEngine.PlaySound(SoundID.Roar, npc.position);
    }

    private static void SpawnCreeper(in MobState brain, NPC npc)
    {
        Vector3 at = CenterPx(brain, npc);
        int i = NPC.NewNPC(npc.GetSource_FromAI(), (int)at.X + Main.rand.Next(-npc.width, npc.width),
            (int)at.Y + Main.rand.Next(-npc.height, npc.height), NPCID.Creeper);
        if (i >= Main.maxNPCs)
            return;
        Initialize(ref States[i], Main.npc[i], i);
        States[i].Pos.Z = brain.Pos.Z + Main.rand.Next(-npc.width, npc.width) / 16f;
        States[i].Vel = new Vector3(Main.rand.Next(-30, 31), Main.rand.Next(-30, 31), Main.rand.Next(-30, 31)) * (0.1f * PxTick);
    }

    // Vanilla picks each axis between near and far tiles, on either side, and moves the
    // spot ahead of a player who runs that way. Here X becomes any heading in X and Z.
    private static void PickSpot(ref MobState s, NPC npc, Player3D player, int near, int far, float state)
    {
        npc.localAI[1] = 0f;
        Vector3 target = PlayerPx(player), moving = new(player.Velocity.X, -player.Velocity.Y, player.Velocity.Z);
        for (int attempt = 1; ; attempt++)
        {
            (float sin, float cos) = MathF.SinCos(Main.rand.NextFloat(MathHelper.TwoPi));
            float flat = Main.rand.Next(near, far + 1);
            Vector3 off = new(cos * flat, Main.rand.Next(near, far + 1) * (Main.rand.NextBool(2) ? 1 : -1), sin * flat);
            if (Vector3.Dot(moving, off) > 0f)
                off += Vector3.Normalize(off) * (moving.Length() / PxTick);
            int x = (int)MathF.Floor(target.X / 16f + off.X), y = (int)MathF.Floor(target.Y / 16f + off.Y);
            int z = (int)MathF.Floor(target.Z / 16f + off.Z);
            if (attempt <= 100 && (World3D.IsSolid(x, y, z) || (state > 0f && attempt <= 75
                && !InSight(new Vector3(x + 0.5f, -y - 0.5f, z + 0.5f), new Vector3(target.X, -target.Y, target.Z) / 16f))))
                continue;
            npc.ai[0] = state;
            npc.ai[1] = x;
            npc.ai[2] = y;
            if (state < 0f)
                npc.ai[3] = 0f;
            s.TeleportZ = Math.Clamp(z + 0.5f, MinZ, World3D.Depth - MinZ);
            return;
        }
    }

    private static void Teleport(ref MobState s, NPC npc, Player3D player)
    {
        // A spot picked in 2D has no depth.
        s.Pos = new Vector3(npc.ai[1], -npc.ai[2] - npc.height / 32f, s.TeleportZ > 0f ? s.TeleportZ : player.Position.Z);
        s.TeleportZ = 0f;
        SoundEngine.PlaySound(SoundID.Item8, npc.Center);
    }

    private static bool CreeperAI(in MobState s, NPC npc, Player3D player, bool struck, ref Vector3 v)
    {
        int owner = NPC.crimsonBoss;
        if (owner < 0 || !Main.npc[owner].active)
            return false;
        NPC brain = Main.npc[owner];
        Vector3 center = CenterPx(s, npc);
        Vector3 home = (States[owner].Active ? CenterPx(States[owner], brain) : new Vector3(brain.Center, center.Z)) - center;
        float distance = home.Length();
        if (npc.ai[0] == 0f)
        {
            npc.ai[1] = 0f;
            if (distance > 90f)
            {
                v = (v * 15f + home * (8f / distance)) / 16f;
                return true;
            }
            if (Flat(v) + MathF.Abs(v.Y) < 8f)
                v *= 1.05f;
            if ((Main.expertMode && Main.rand.NextBool(100)) || Main.rand.NextBool(200))
            {
                npc.target = Main.myPlayer;
                v = Vector3.Normalize(PlayerPx(player) - center) * 8f;
                npc.ai[0] = 1f;
            }
            return true;
        }
        if (Main.expertMode)
        {
            float slow = Main.getGoodWorld ? 50f : 100f;
            v = (v * (slow - 1f) + Vector3.Normalize(PlayerPx(player) - center) * (Main.getGoodWorld ? 12f : 9f)) / slow;
        }
        if (distance > 700f)
            npc.ai[0] = 0f;
        else if (struck && (npc.knockBackResist != 0f || ++npc.ai[1] > 5f))
            npc.ai[0] = 0f;
        return true;
    }

    // Vanilla's own knockback, which the finished bosses do without: its X runs from the
    // player to the one struck while vanilla works it out. The hit is kept for the AI,
    // since vanilla forgets it before Update runs.
    internal static int StrikeBrain(On_NPC.orig_StrikeNPC_HitInfo_bool_bool orig, NPC npc, NPC.HitInfo hit, bool fromNet, bool noPlayer)
    {
        if (!IsBrain(npc) || !TerrariumSystem.Active3D || !States[npc.whoAmI].Active)
            return orig(npc, hit, fromNet, noPlayer);
        ref MobState s = ref States[npc.whoAmI];
        Vector3 away = s.Pos - TerrariumSystem.Player.Position;
        float flat = Flat(away);
        away = flat > 0.01f ? new Vector3(away.X / flat, 0f, away.Z / flat) : Vector3.UnitX;
        float along = Vector3.Dot(s.Vel, away);
        Vector3 across = s.Vel - away * along;
        npc.velocity = new Vector2(along, -s.Vel.Y) / PxTick;
        hit.HitDirection = 1;
        int dealt = orig(npc, hit, fromNet, noPlayer);
        s.Vel = away * (npc.velocity.X * PxTick) + new Vector3(across.X, -npc.velocity.Y * PxTick, across.Z);
        s.Struck = true;
        npc.velocity = new Vector2(s.Vel.X, -s.Vel.Y) / PxTick;
        return dealt;
    }

    // ---- drawing ----

    // How solid vanilla draws the false copies: Expert's grow with the damage done, up to half life.
    internal static float CopyStrength(NPC npc)
    {
        if (npc.type != NPCID.BrainofCthulhu || npc.life >= npc.lifeMax || !(Main.expertMode || Main.getGoodWorld))
            return 0f;
        float lost = 2f * (1f - (float)npc.life / npc.lifeMax);
        return Main.getGoodWorld ? 1f : MathF.Min(lost * lost, 1f);
    }

    // A shadow would show where he is while he is unseen, or which of the four is real.
    internal static bool HidesShadow(NPC npc)
        => IsWallPart(npc) || npc.hide || npc.alpha > 200 || npc.type == NPCID.BrainofCthulhu && (npc.alpha > 0 || CopyStrength(npc) > 0f);

    // NPC slots in drawing order: the Brain after the rest, since he is seen through.
    internal static int DrawSlot(int order)
    {
        int brain = NPC.crimsonBoss;
        if (brain < 0 || !Main.npc[brain].active || Main.npc[brain].type != NPCID.BrainofCthulhu)
            return order < Main.maxNPCs ? order : -1;
        return order == brain ? -1 : order == Main.maxNPCs ? brain : order;
    }

    // Vanilla mirrors the Brain across the player; here he is turned around them by
    // quarters, as far away and as high as he is. Turn 0 is the real one.
    internal static int BrainQuad(NPC npc, int turn, Vector3 right, Vector3 eye, Rectangle frame, int width, int height,
        Color shade, VertexPositionColorTexture[] into)
    {
        float scale = npc.scale / 32f;
        Vector3 center = GetWorldBottom(npc);
        // Vanilla hangs the Brain's sprite below its hitbox and centers a Creeper's on its own.
        center.Y += npc.type == NPCID.Creeper ? npc.height / 32f : frame.Height * scale - (4f + 50f * npc.scale) / 16f;
        if (turn > 0)
        {
            Vector3 player = TerrariumSystem.Player.Position;
            float x = center.X - player.X, z = center.Z - player.Z;
            for (int i = 0; i < turn; i++)
                (x, z) = (-z, x);
            center.X = player.X + x;
            center.Z = player.Z + z;
            shade *= CopyStrength(npc);
        }
        Vector3 across = right * (frame.Width * scale), up = Lean(center, right, eye) * (frame.Height * scale);
        float u0 = (frame.X + 0.5f) / width, u1 = (frame.Right - 0.5f) / width;
        float v0 = (frame.Y + 0.5f) / height, v1 = (frame.Bottom - 0.5f) / height;
        into[0] = into[3] = new(center - across - up, shade, new Vector2(u0, v1));
        into[1] = new(center + across - up, shade, new Vector2(u1, v1));
        into[2] = into[4] = new(center + across + up, shade, new Vector2(u1, v0));
        into[5] = new(center - across + up, shade, new Vector2(u0, v0));
        return 6;
    }

    public static void DrawBrain(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, Texture2D tex,
        Rectangle frame, Vector3 right, Color shade)
    {
        Vector3 eye = LevelWith(Matrix.Invert(effect.View).Translation, npc);
        DepthStencilState depth = gd.DepthStencilState;
        for (int turn = CopyStrength(npc) > 0f ? 3 : 0; turn >= 0; turn--)
        {
            int count = BrainQuad(npc, turn, right, eye, frame, tex.Width, tex.Height, shade, Quads);
            // What is seen through must not hide what is drawn later behind it.
            gd.DepthStencilState = Quads[0].Color.A < 255 ? DepthStencilState.DepthRead : depth;
            Lift(count);
            Vector3 middle = (Quads[0].Position + Quads[2].Position) / 2f;
            TurnQuads(Quads, count, middle, Outward(Quads, eye), TerrariumSystem.Player.Position - middle);
            DrawSolid(gd, effect, tex, count, npc.type == NPCID.Creeper ? Pupil : frame.Y >= frame.Height * 4 ? BrainOpen : Brain);
        }
        gd.DepthStencilState = depth;
    }
}
