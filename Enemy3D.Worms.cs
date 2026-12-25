using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.Audio;
using Terraria.ID;

namespace Terrarium3D;

// Non-boss worms (aiStyle 6: Wyvern, Giant Worm, Digger, Bone Serpent, Devourer,
// Crawltipede, Dune Splicer, Tomb Crawler, Blood Eel, Stardust Worm, Truffle Worm Digger).
// Reuses the 3D segment pull, burrow, fall, and drawing helpers from Enemy3D.EaterOfWorlds.cs
// without changing any boss worm behaviour.
public static partial class Enemy3D
{
    internal static bool IsRegularWorm(NPC npc)
        => npc != null && npc.aiStyle == NPCAIStyleID.Worm && !IsBossWorm(npc) && !IsWallPart(npc);

    private static bool IsWormHeadType(int type)
        => type is NPCID.DevourerHead or NPCID.GiantWormHead or NPCID.BoneSerpentHead or NPCID.DiggerHead
            or NPCID.SeekerHead or NPCID.WyvernHead or NPCID.TruffleWormDigger or NPCID.StardustWormHead
            or NPCID.SolarCrawltipedeHead or NPCID.DuneSplicerHead or NPCID.TombCrawlerHead or NPCID.BloodEelHead;

    // One depth per worm, near the player's band if the head is seen first.
    private static void InitRegularWorm(ref MobState s, NPC npc, Player3D player)
    {
        int first = npc.whoAmI;
        for (int i = 0; i < Main.maxNPCs && Main.npc[first].ai[1] > 0f; i++)
        {
            int ahead = (int)Main.npc[first].ai[1];
            if (ahead >= Main.maxNPCs || !Main.npc[ahead].active || !IsRegularWorm(Main.npc[ahead]))
                break;
            first = ahead;
        }
        float z = first != npc.whoAmI && States[first].Active ? States[first].Pos.Z
            : player.Position.Z + (Hash01(first, 17) - 0.5f) * 20f;
        s.Pos.Z = Math.Clamp(z, 2f, World3D.Depth - 2f);
        s.Vel = new Vector3(npc.velocity.X, -npc.velocity.Y, 0f) * PxTick;
        s.DashDir = new Vector3(MathF.Sin(npc.rotation), MathF.Cos(npc.rotation), 0f);
    }

    private static int RegularWormGap(NPC npc)
    {
        int t = npc.type;
        if (t is >= NPCID.WyvernHead and <= NPCID.WyvernTail) return 42;
        if (t is >= NPCID.TombCrawlerHead and <= NPCID.TombCrawlerTail) return npc.width - 6;
        if (t is >= NPCID.DuneSplicerHead and <= NPCID.DuneSplicerTail) return npc.width - 6;
        if (t is >= NPCID.SolarCrawltipedeHead and <= NPCID.SolarCrawltipedeTail) return npc.width + 6;
        if (t is >= NPCID.BloodEelHead and <= NPCID.BloodEelTail) return 24;
        return npc.width;
    }

    private static bool UpdateRegularWorm(ref MobState s, NPC npc, Player3D player)
    {
        int type = npc.type;
        bool isHead = IsWormHeadType(type);
        if (npc.ai[3] > 0f)
            npc.realLife = (int)npc.ai[3];
        npc.target = Main.myPlayer;
        if (type == NPCID.StardustWormHead)
            MarkStars(ref s, npc);

        // Blood Eel fades in as segments move.
        if (type is >= NPCID.BloodEelHead and <= NPCID.BloodEelTail)
        {
            npc.dontTakeDamage = npc.alpha > 0;
            if (type == NPCID.BloodEelHead || (npc.ai[1] > 0f && Main.npc[(int)npc.ai[1]].alpha < 85))
                npc.alpha = Math.Max(0, npc.alpha - 42);
        }

        if (Main.netMode != NetmodeID.MultiplayerClient)
        {
            if (isHead && npc.ai[0] == 0f)
                GrowRegularWorm(in s, npc);
            else if (npc.ai[0] == 0f && type is NPCID.DevourerBody or NPCID.GiantWormBody or NPCID.BoneSerpentBody
                or NPCID.DiggerBody or NPCID.SeekerBody)
                GrowRegularWorm(in s, npc);

            if (!CheckRegularWormLinks(npc))
            {
                npc.life = 0;
                npc.HitEffect();
                npc.checkDead();
                npc.active = false;
                return false;
            }
        }

        Vector3 center = CenterPx(s, npc), target = PlayerPx(player);
        Vector3 step;
        int ahead = (int)npc.ai[1];
        if (!isHead && ahead >= 0 && ahead < Main.maxNPCs)
        {
            step = PullSegment(ref s, npc, center, ahead, RegularWormGap(npc));
            MoveWorm(ref s, npc, step);
        }
        else
        {
            step = new Vector3(s.Vel.X, -s.Vel.Y, s.Vel.Z) / PxTick;
            if (!SteerRegularWorm(ref s, npc, center, target, ref step))
                return false;
            s.Vel = new Vector3(step.X, -step.Y, step.Z) * PxTick;
            if (step.LengthSquared() > 0.0001f)
                s.DashDir = Vector3.Normalize(s.Vel);
            MoveWorm(ref s, npc, step);
        }
        return true;
    }

    private static readonly System.Reflection.MethodInfo StarMarks = typeof(NPC).GetMethod("SpawnStardustMark_StardustWorm",
        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

    // Every 10 s the Milkyway Weaver slows down and draws the stars that call more of the pillar's mobs, at its depth.
    private static void MarkStars(ref MobState s, NPC npc)
    {
        const float Cycle = 600f, Draws = Cycle - 30f;
        npc.ai[2]++;
        if (s.Vel.Length() >= PxTick && npc.ai[2] <= Draws)
            s.Vel *= Utils.Remap(npc.ai[2], Draws * 0.5f, Draws, 1f, 0.5f);
        if (Main.netMode == NetmodeID.MultiplayerClient)
            return;
        if (npc.ai[2] == Draws)
        {
            (_townShotOwner, _townShotZ, _townShotVz) = (npc, Math.Clamp(s.Pos.Z, 0f, World3D.Depth - 0.01f), 0f);
            try { StarMarks?.Invoke(npc, null); }
            finally { _townShotOwner = null; }
            if (s.Vel.LengthSquared() > 0.0001f)
                s.Vel = Vector3.Normalize(s.Vel) * 6f * PxTick;
        }
        if (npc.ai[2] >= Cycle)
            npc.ai[2] = 0f;
    }

    private static void GrowRegularWorm(in MobState s, NPC npc)
    {
        int type = npc.type;
        if (type == NPCID.WyvernHead)
        {
            npc.ai[3] = npc.realLife = npc.whoAmI;
            int last = npc.whoAmI;
            for (int m = 0; m < 14; m++)
            {
                int seg = m is 1 or 8 ? NPCID.WyvernLegs
                    : m == 11 ? NPCID.WyvernBody2
                    : m == 12 ? NPCID.WyvernBody3
                    : m == 13 ? NPCID.WyvernTail
                    : NPCID.WyvernBody;
                last = SpawnRegularSegment(in s, npc, last, seg);
                if (last < 0) return;
            }
            return;
        }
        if (type == NPCID.TombCrawlerHead || type == NPCID.DuneSplicerHead || type == NPCID.BloodEelHead || type == NPCID.SolarCrawltipedeHead)
        {
            npc.ai[3] = npc.realLife = npc.whoAmI;
            int count = type == NPCID.TombCrawlerHead ? Main.rand.Next(6, 10)
                : type == NPCID.DuneSplicerHead ? Main.rand.Next(12, 21)
                : type == NPCID.BloodEelHead ? 16
                : 30;
            int body = type + 1, tail = type + 2;
            int last = npc.whoAmI;
            for (int m = 0; m < count; m++)
            {
                last = SpawnRegularSegment(in s, npc, last, m == count - 1 ? tail : body);
                if (last < 0) return;
            }
            return;
        }
        if (type is NPCID.DevourerHead or NPCID.GiantWormHead or NPCID.BoneSerpentHead or NPCID.DiggerHead or NPCID.SeekerHead)
        {
            npc.ai[3] = npc.realLife = npc.whoAmI;
            npc.ai[2] = type switch
            {
                NPCID.GiantWormHead => Main.rand.Next(4, 7),
                NPCID.BoneSerpentHead => Main.rand.Next(14, 23) + (Main.getGoodWorld ? (Main.remixWorld ? 7 : 3) : 0),
                NPCID.DiggerHead => Main.rand.Next(6, 12),
                NPCID.SeekerHead => Main.rand.Next(20, 26),
                _ => Main.rand.Next(8, 13) * (Main.remixWorld ? 2 : 1),
            };
            int next = SpawnRegularSegment(in s, npc, npc.whoAmI, type + 1);
            if (next >= 0)
                Main.npc[next].ai[2] = npc.ai[2] - 1f;
            return;
        }
        if (type is NPCID.DevourerBody or NPCID.GiantWormBody or NPCID.BoneSerpentBody or NPCID.DiggerBody or NPCID.SeekerBody)
        {
            int nextType = npc.ai[2] > 0f ? type : type + 1;
            int next = SpawnRegularSegment(in s, npc, npc.whoAmI, nextType);
            if (next >= 0)
                Main.npc[next].ai[2] = npc.ai[2] - 1f;
        }
    }

    private static int SpawnRegularSegment(in MobState s, NPC parent, int prevIdx, int segType)
    {
        int i = NPC.NewNPC(parent.GetSource_FromAI(), (int)(s.Pos.X * 16f), (int)(-s.Pos.Y * 16f), segType, parent.whoAmI);
        if (i < 0 || i >= Main.maxNPCs)
            return -1;
        NPC next = Main.npc[i];
        next.CopyInteractions(parent);
        next.ai[3] = parent.ai[3];
        next.realLife = parent.realLife;
        next.ai[1] = prevIdx;
        Main.npc[prevIdx].ai[0] = i;
        Initialize(ref States[i], next, i);
        States[i].Pos = s.Pos;
        States[i].DashDir = s.DashDir;
        return i;
    }

    private static bool CheckRegularWormLinks(NPC npc)
    {
        int type = npc.type;
        if (!IsWormHeadType(type))
        {
            int ahead = (int)npc.ai[1];
            if (ahead < 0 || ahead >= Main.maxNPCs || !Main.npc[ahead].active || Main.npc[ahead].aiStyle != npc.aiStyle)
                return false;
        }
        bool isTail = type is NPCID.DevourerTail or NPCID.GiantWormTail or NPCID.BoneSerpentTail or NPCID.DiggerTail
            or NPCID.SeekerTail or NPCID.WyvernTail or NPCID.SolarCrawltipedeTail or NPCID.DuneSplicerTail
            or NPCID.TombCrawlerTail or NPCID.BloodEelTail or NPCID.TruffleWormDigger or NPCID.StardustWormHead;
        if (!isTail && npc.ai[0] > 0f)
        {
            int behind = (int)npc.ai[0];
            if (behind < 0 || behind >= Main.maxNPCs || !Main.npc[behind].active || Main.npc[behind].aiStyle != npc.aiStyle)
                return false;
        }
        return true;
    }

    private static bool SteerRegularWorm(ref MobState s, NPC npc, Vector3 center, Vector3 target, ref Vector3 v)
    {
        int type = npc.type;
        bool dead = Main.LocalPlayer?.dead == true;
        Player body = Main.LocalPlayer;

        // Vanilla speeds and turn rates from AI_006_Worms.
        (float max, float gain) = type switch
        {
            NPCID.DiggerHead => (5.5f, 0.045f),
            NPCID.GiantWormHead => (6f, 0.05f),
            NPCID.TombCrawlerHead => (7f, 0.1f),
            NPCID.DevourerHead => (9f, 0.1f),
            NPCID.DuneSplicerHead => body?.ZoneSandstorm == true && !dead ? (16f, 0.35f) : (10f, 0.25f),
            NPCID.WyvernHead => (11f, 0.25f),
            NPCID.BloodEelHead => (15f, 0.45f),
            NPCID.TruffleWormDigger => (6f, 0.15f),
            NPCID.StardustWormHead => (9f, 0.3f),
            NPCID.SolarCrawltipedeHead => (10f, 0.3f),
            NPCID.BoneSerpentHead => Main.getGoodWorld ? (10f, 0.12f) : (9f, 0.1f),
            _ => (8f, 0.07f),
        };

        bool alwaysAir = type is NPCID.WyvernHead or NPCID.BloodEelHead or NPCID.SolarCrawltipedeHead or NPCID.StardustWormHead;
        bool digs = alwaysAir || InGround(s.Pos, npc) || FarFrom(center, target, npc);
        bool fleeSurface = type is NPCID.GiantWormHead or NPCID.BoneSerpentHead or NPCID.DiggerHead or NPCID.DuneSplicerHead;
        if (type == NPCID.TombCrawlerHead)
            fleeSurface = body?.ZoneUndergroundDesert == false;
        bool leaves = dead || (type == NPCID.BloodEelHead && Main.dayTime)
            || (fleeSurface && body != null && body.position.Y < Main.worldSurface * 16.0);

        if (leaves)
        {
            npc.EncourageDespawn(type == NPCID.BloodEelHead && Main.dayTime ? 60 : 300);
            if (fleeSurface || (type == NPCID.BloodEelHead && Main.dayTime))
                v.Y += type == NPCID.BloodEelHead ? 1f : type == NPCID.TombCrawlerHead ? 0.1f : 0.2f;
        }

        // Crawltipede targets a point above airborne players (ignores grounded players like vanilla).
        Vector3 steerTarget = target;
        if (type == NPCID.SolarCrawltipedeHead && body != null)
        {
            int px = (int)(body.Center.X / 16f), py = (int)(body.Center.Y / 16f), groundY = -1;
            for (int x = px - 2; x <= px + 2 && groundY < 0; x++)
                for (int y = py; y <= py + 15; y++)
                    if (World3D.IsSolid(x, y, (int)MathF.Floor(TerrariumSystem.Player.Position.Z)))
                    {
                        groundY = y;
                        break;
                    }
            if (groundY > 0 && body.position.Y > groundY * 16 - 800)
            {
                steerTarget.Y = groundY * 16 - 800;
                if (Flat(target - center) < 500f)
                    steerTarget.X = target.X + (v.X > 0f ? -600f : 600f);
            }
            else
            {
                max = 14f;
                gain = 0.5f;
            }
        }

        (float toX, float toY) = WormWay(ref s, center, steerTarget);
        if (type == NPCID.TruffleWormDigger)
        {
            toX = -toX;
            toY = -toY;
        }

        if (!digs)
        {
            FallEater(ref v, toX, s.HeadingX, s.HeadingZ, max, gain, type == NPCID.BoneSerpentHead && v.Y < 0f ? 0.08f : 0.11f);
            return true;
        }

        float distance = MathF.Sqrt(toX * toX + toY * toY);
        if (!alwaysAir && npc.soundDelay == 0)
        {
            npc.soundDelay = (int)Math.Clamp(distance / 40f, 10f, 20f);
            SoundEngine.PlaySound(SoundID.WormDig, npc.position);
        }
        float scale = distance > 0f ? max / distance : 0f;
        toX *= scale;
        toY *= scale;

        // Flyers loop back smoothly when they pass close to the player or go too low.
        if (alwaysAir && type is NPCID.WyvernHead or NPCID.BloodEelHead)
        {
            float turnDist = type == NPCID.WyvernHead ? 300f : 120f;
            float along = v.X * s.HeadingX + v.Z * s.HeadingZ;
            bool reversing = (along * toX < 0f || v.Y * toY < 0f)
                && MathF.Abs(along) + MathF.Abs(v.Y) > gain * 0.5f && distance < turnDist;
            if (reversing)
            {
                if (MathF.Sqrt(v.X * v.X + v.Z * v.Z + v.Y * v.Y) < max)
                    v *= 1.1f;
                return true;
            }
        }

        Burrow(ref s, ref v, toX, toY, MathF.Abs(toX) > MathF.Abs(toY), max, gain, 0f);
        return true;
    }

    public static void DrawRegularWorm(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, Texture2D tex,
        Rectangle frame, Vector3 right, Color shade)
    {
        DrawWorm(gd, effect, npc, tex, frame, shade);
    }
}
