using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.Audio;
using Terraria.GameContent;
using Terraria.ID;

namespace Terrarium3D;

// The Destroyer: vanilla's aiStyle 37 with depth, on the Eater of Worlds' ground
// (Enemy3D.EaterOfWorlds.cs). It never splits: every segment's life is the head's. Its probes
// are ranged mobs (Enemy3D.Ranged.cs). Positions here are px with Y down, speeds px per tick.
public static partial class Enemy3D
{
    internal static bool IsDestroyer(NPC npc)
        => (npc.type is NPCID.TheDestroyer or NPCID.TheDestroyerBody or NPCID.TheDestroyerTail) && !NPC.IsMechQueenUp;

    internal static bool IsBossWorm(NPC npc) => IsEaterOfWorlds(npc) || IsDestroyer(npc) || IsDragon(npc);

    // False once it has left.
    private static bool UpdateDestroyer(ref MobState s, NPC npc, Player3D player)
    {
        bool head = npc.type == NPCID.TheDestroyer;
        if (npc.ai[3] > 0f)
            npc.realLife = (int)npc.ai[3];
        npc.target = Main.myPlayer;
        if (head || Main.npc[(int)npc.ai[1]].alpha < 128)
            npc.alpha = Math.Max(0, npc.alpha - 42);
        if (!head && (npc.ai[1] <= 0f || Main.npc[(int)npc.ai[1]].life <= 0))
        {
            npc.life = 0;
            npc.HitEffect();
            npc.checkDead();
            if (!npc.active)
                return false;
        }
        if (Main.netMode != NetmodeID.MultiplayerClient)
        {
            if (head && npc.ai[0] == 0f)
                GrowDestroyer(s, npc);
            if (npc.type == NPCID.TheDestroyerBody)
                ShootLaser(ref s, npc, player);
        }

        Vector3 center = CenterPx(s, npc), step;
        int ahead = (int)npc.ai[1];
        if (ahead > 0 && ahead < Main.maxNPCs)
            step = PullSegment(ref s, npc, center, ahead, (int)(44f * npc.scale));
        else
        {
            step = new Vector3(s.Vel.X, -s.Vel.Y, s.Vel.Z) / PxTick;
            if (!SteerDestroyer(ref s, npc, center, PlayerPx(player), ref step))
                return false;
            s.Vel = new Vector3(step.X, -step.Y, step.Z) * PxTick;
            if (step.LengthSquared() > 0.0001f)
                s.DashDir = Vector3.Normalize(s.Vel);
        }
        MoveWorm(ref s, npc, step);
        return true;
    }

    // The whole body at once, every segment still inside the head.
    private static void GrowDestroyer(in MobState s, NPC npc)
    {
        npc.ai[3] = npc.realLife = npc.whoAmI;
        int count = NPC.GetDestroyerSegmentsCount(), last = npc.whoAmI;
        for (int j = 0; j <= count; j++)
        {
            int i = NPC.NewNPC(npc.GetSource_FromAI(), (int)(s.Pos.X * 16f), (int)(-s.Pos.Y * 16f),
                j == count ? NPCID.TheDestroyerTail : NPCID.TheDestroyerBody, npc.whoAmI);
            if (i >= Main.maxNPCs)
                return;
            NPC next = Main.npc[i];
            next.ai[3] = next.realLife = npc.whoAmI;
            next.ai[1] = last;
            Main.npc[last].ai[0] = i;
            Initialize(ref States[i], next, i);
            States[i].Pos.Z = s.Pos.Z;
            States[i].DashDir = s.DashDir;
            last = i;
        }
    }

    private static void ShootLaser(ref MobState s, NPC npc, Player3D player)
    {
        npc.localAI[0] += Main.rand.Next(4);
        if (npc.localAI[0] < Main.rand.Next(1400, 26000))
            return;
        npc.localAI[0] = 0f;
        if (!InSight(s.Pos + Vector3.Up * (npc.height / 32f), player.Position + Vector3.Up * (Player.defaultHeight / 32f)))
            return;
        Vector3 center = CenterPx(s, npc);
        static Vector3 Off() => new(Main.rand.Next(-20, 21), Main.rand.Next(-20, 21), Main.rand.Next(-20, 21));
        Vector3 v = Vector3.Normalize(PlayerPx(player) - center + Off()) * 8f + Off() * 0.05f;
        int i = Shoot(s, npc, center, v, 5f, ProjectileID.DeathLaser, npc.GetAttackDamage_ForProjectiles(22f, 18f), 0f);
        if (i < Main.maxProjectiles)
            Main.projectile[i].timeLeft = 300;
    }

    // False once it has left with everything behind it.
    private static bool SteerDestroyer(ref MobState s, NPC npc, Vector3 center, Vector3 target, ref Vector3 v)
    {
        bool leaves = Main.IsItDay() || Main.LocalPlayer?.dead == true;
        bool digs = !leaves && (InGround(s.Pos, npc) || (center.Y > target.Y && FarFrom(center, target, npc)));
        float max = 16f, gain = Main.getGoodWorld ? 0.12f : 0.1f;
        if (leaves)
        {
            v.Y++;
            if (npc.position.Y > Main.worldSurface * 16.0)
            {
                v.Y++;
                max = 32f;
            }
            if (npc.position.Y > Main.rockLayer * 16.0)
            {
                for (int i = 0; i < Main.maxNPCs; i++)
                    if (Main.npc[i].aiStyle == npc.aiStyle)
                        Main.npc[i].active = false;
                return false;
            }
        }
        npc.localAI[0] = digs ? 1f : 0f;
        (float toX, float toY) = WormWay(ref s, center, target);
        if (!digs)
        {
            FallEater(ref v, toX, s.HeadingX, s.HeadingZ, max, gain, 0.15f);
            return true;
        }
        float distance = MathF.Sqrt(toX * toX + toY * toY);
        if (npc.soundDelay == 0)
        {
            npc.soundDelay = (int)Math.Clamp(distance / 40f, 10f, 20f);
            SoundEngine.PlaySound(SoundID.WormDig, npc.position);
        }
        float scale = distance > 0f ? max / distance : 0f;
        Burrow(ref s, ref v, toX * scale, toY * scale, MathF.Abs(toX) > MathF.Abs(toY), max, gain, gain * 1.5f);
        return true;
    }

    public static void DrawDestroyer(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, Texture2D tex,
        Rectangle frame, Vector3 right, Color shade)
    {
        int kind = npc.type - NPCID.TheDestroyer;
        // The body has a second picture, without the probe it carried.
        DrawWorm(gd, effect, npc, tex, OutlineOf(tex, frame, kind == 1 && frame.Y > 0 ? 6 : 3 + kind), frame, right, shade,
            kind < TextureAssets.Dest.Length ? TextureAssets.Dest[kind] : null);
    }
}
