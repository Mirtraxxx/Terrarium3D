using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReLogic.Content;
using Terraria;
using Terraria.Audio;
using Terraria.ID;

namespace Terrarium3D;

// The Eater of Worlds: vanilla's aiStyle 6 (types 13 to 15) with depth. Links in ai[],
// counts, speeds, splitting and leaving are vanilla's. What a head does along X is done
// along the horizontal line through it and the player, and a segment is pulled along the
// 3D line to the one ahead. Positions here are px with Y down, speeds px per tick.
public static partial class Enemy3D
{
    internal static bool IsEaterOfWorlds(NPC npc)
        => npc.type is NPCID.EaterofWorldsHead or NPCID.EaterofWorldsBody or NPCID.EaterofWorldsTail;

    // The whole worm gets one depth, whichever segment is seen first.
    private static void InitEater(ref MobState s, NPC npc, Player3D player)
    {
        int first = npc.whoAmI;
        for (int i = 0; i < Main.maxNPCs && Main.npc[first].ai[1] > 0f; i++)
        {
            int ahead = (int)Main.npc[first].ai[1];
            if (ahead >= Main.maxNPCs || !Main.npc[ahead].active || !IsBossWorm(Main.npc[ahead]))
                break;
            first = ahead;
        }
        float z = first != npc.whoAmI && States[first].Active ? States[first].Pos.Z
            : player.Position.Z + Hash01(first + (int)(Main.GameUpdateCount % 1000), 25) * 25f - 12f;
        s.Pos.Z = Math.Clamp(z, 2f, World3D.Depth - 2f);
        s.Vel = new Vector3(npc.velocity.X, -npc.velocity.Y, 0f) * PxTick;
        s.DashDir = new Vector3(MathF.Sin(npc.rotation), MathF.Cos(npc.rotation), 0f);
    }

    // False once this segment is gone.
    private static bool UpdateEater(ref MobState s, NPC npc, Player3D player)
    {
        bool alone = Main.netMode != NetmodeID.MultiplayerClient;
        Vector3 center = CenterPx(s, npc), target = PlayerPx(player);
        bool dead = Main.LocalPlayer?.dead == true;
        if (alone && Main.expertMode)
            SpitVile(s, npc, player);
        // Vanilla measures the first move from (0, 0), so a new segment starts to show at once.
        bool born = npc.oldPosition == Vector2.Zero || (npc.type == NPCID.EaterofWorldsHead && npc.ai[0] == 0f);
        npc.target = Main.myPlayer;
        if (dead)
            npc.EncourageDespawn(300);
        if (alone)
        {
            if (npc.type != NPCID.EaterofWorldsTail && npc.ai[0] == 0f)
                GrowEater(s, npc);
            if (!LinkEater(npc))
            {
                Item3D.RecordDropHint(s.Pos.X, s.Pos.Y, s.Pos.Z); // its loot stays at its depth
                npc.life = 0;
                npc.HitEffect();
                npc.checkDead();
                npc.active = false;
                return false;
            }
        }

        Vector3 step;
        float moved; // squared, as vanilla sees it: a head's by its speed before it steers
        int ahead = (int)npc.ai[1];
        if (ahead > 0 && ahead < Main.maxNPCs)
        {
            step = PullSegment(ref s, npc, center, ahead, Main.getGoodWorld ? 62 : (int)(npc.width * npc.scale));
            moved = step.LengthSquared();
        }
        else
        {
            step = new Vector3(s.Vel.X, -s.Vel.Y, s.Vel.Z) / PxTick;
            moved = step.LengthSquared();
            if (!SteerEater(ref s, npc, center, target, dead, ref step))
                return false;
            s.Vel = new Vector3(step.X, -step.Y, step.Z) * PxTick;
            if (step.LengthSquared() > 0.0001f)
                s.DashDir = Vector3.Normalize(s.Vel);
        }
        MoveWorm(ref s, npc, step);
        // Each fades in once it moves and the one ahead shows.
        if ((npc.type == NPCID.EaterofWorldsHead || Main.npc[ahead].alpha < 85) && (born || moved > 4f))
            npc.alpha = Math.Max(0, npc.alpha - 42);
        return true;
    }

    // A segment follows the one ahead, `gap` px from it, along the 3D line between them.
    private static Vector3 PullSegment(ref MobState s, NPC npc, Vector3 center, int ahead, int gap)
    {
        NPC leader = Main.npc[ahead];
        ref MobState l = ref States[ahead];
        Vector3 to = (l.Active ? CenterPx(l, leader) : new Vector3(leader.Center, center.Z)) - center;
        float distance = to.Length();
        s.Vel = Vector3.Zero; // as vanilla's: a head it turns into starts from rest
        if (distance <= 0.01f)
            return Vector3.Zero;
        s.DashDir = new Vector3(to.X, -to.Y, to.Z) / distance;
        return to * ((distance - gap) / distance);
    }

    private static void MoveWorm(ref MobState s, NPC npc, Vector3 step)
    {
        s.Pos += new Vector3(step.X, -step.Y, step.Z) / 16f;
        s.OnGround = false;
        npc.rotation = MathF.Atan2(-s.DashDir.Y, s.DashDir.X) + 1.57f;
        if (MathF.Abs(s.DashDir.X) + MathF.Abs(s.DashDir.Z) > 0.01f)
            s.Yaw = YawFromVector(s.DashDir.X, s.DashDir.Z);
    }

    private static void GrowEater(in MobState s, NPC npc)
    {
        if (npc.type == NPCID.EaterofWorldsHead)
            npc.ai[2] = NPC.GetEaterOfWorldsSegmentsCount();
        int type = npc.type == NPCID.EaterofWorldsHead || npc.ai[2] > 0f ? NPCID.EaterofWorldsBody : NPCID.EaterofWorldsTail;
        int i = NPC.NewNPC(npc.GetSource_FromAI(), (int)(s.Pos.X * 16f), (int)(-s.Pos.Y * 16f), type, npc.whoAmI);
        npc.ai[0] = i;
        if (i >= Main.maxNPCs)
            return;
        NPC next = Main.npc[i];
        next.CopyInteractions(npc);
        next.ai[1] = npc.whoAmI;
        next.ai[2] = npc.ai[2] - 1f;
        Initialize(ref States[i], next, i);
        States[i].Pos.Z = s.Pos.Z;
        States[i].DashDir = s.DashDir;
    }

    // Vanilla's cut: what loses the segment ahead becomes a head, what loses the one
    // behind a tail. False when it dies with its neighbours.
    private static bool LinkEater(NPC npc)
    {
        NPC ahead = Main.npc[(int)npc.ai[1]], behind = Main.npc[(int)npc.ai[0]];
        if ((!ahead.active && !behind.active) || (npc.type == NPCID.EaterofWorldsHead && !behind.active)
            || (npc.type == NPCID.EaterofWorldsTail && !ahead.active))
            return false;
        if (npc.type == NPCID.EaterofWorldsBody && (!ahead.active || ahead.aiStyle != npc.aiStyle))
            TurnInto(npc, NPCID.EaterofWorldsHead, 0);
        if (npc.type == NPCID.EaterofWorldsBody && (!behind.active || behind.aiStyle != npc.aiStyle))
            TurnInto(npc, NPCID.EaterofWorldsTail, 1);
        return true;
    }

    private static void TurnInto(NPC npc, int type, int link)
    {
        int slot = npc.whoAmI;
        float life = npc.life / (float)npc.lifeMax, kept = npc.ai[link];
        npc.SetDefaultsKeepPlayerInteraction(type);
        npc.life = (int)(npc.lifeMax * life);
        npc.ai[link] = kept;
        npc.target = Main.myPlayer;
        npc.netUpdate = true;
        npc.whoAmI = slot;
        npc.alpha = 0;
    }

    private static void SpitVile(in MobState s, NPC npc, Player3D player)
    {
        int odds;
        if (npc.type == NPCID.EaterofWorldsHead)
            odds = 90 + (int)(npc.life / (float)npc.lifeMax * 300f);
        else if (npc.type == NPCID.EaterofWorldsBody && (npc.position.Y / 16f < Main.worldSurface || Main.getGoodWorld))
        {
            int x = (int)(npc.Center.X / 16f), y = (int)(npc.Center.Y / 16f);
            if (!WorldGen.InWorld(x, y) || Main.tile[x, y].WallType != 0)
                return;
            odds = Main.getGoodWorld ? 450 : 900;
        }
        else
            return;
        if (Main.rand.Next(odds) != 0
            || !InSight(s.Pos + Vector3.Up * (npc.height / 32f), player.Position + Vector3.Up * (Player.defaultHeight / 32f)))
            return;
        int i = NPC.NewNPC(npc.GetSource_FromAI(), (int)(npc.Center.X + npc.velocity.X), (int)(npc.Center.Y + npc.velocity.Y),
            NPCID.VileSpitEaterOfWorlds, 0, 0f, 1f);
        if (i >= Main.maxNPCs)
            return;
        Initialize(ref States[i], Main.npc[i], i); // from here on Enemy3D.Ranged.cs flies it
        States[i].Pos.Z = Math.Clamp(s.Pos.Z, MinZ, World3D.Depth - MinZ);
    }

    // ---- the head ----

    // False once it has left with everything behind it.
    private static bool SteerEater(ref MobState s, NPC npc, Vector3 center, Vector3 target, bool dead, ref Vector3 v)
    {
        // Another type steers only when the one ahead is NPC 0, which vanilla reads as none.
        float max = 8f, gain = 0.07f;
        if (npc.type == NPCID.EaterofWorldsHead)
        {
            (max, gain) = Main.expertMode ? (12f, 0.15f) : (10f, 0.07f);
            if (Main.getGoodWorld)
                (max, gain) = (max + 4f, gain + 0.05f);
        }
        (float toX, float toY) = WormWay(ref s, center, target);

        bool digs = InGround(s.Pos, npc) || (npc.type == NPCID.EaterofWorldsHead && FarFrom(center, target, npc));
        if (npc.type == NPCID.EaterofWorldsHead)
            npc.localAI[0] = digs ? 1f : 0f;
        if (!digs)
        {
            FallEater(ref v, toX, s.HeadingX, s.HeadingZ, max, gain, 0.11f);
            return true;
        }

        float distance = MathF.Sqrt(toX * toX + toY * toY);
        if (npc.soundDelay == 0)
        {
            npc.soundDelay = (int)Math.Clamp(distance / 40f, 10f, 20f);
            SoundEngine.PlaySound(SoundID.WormDig, npc.position);
        }
        float farX = MathF.Abs(toX), farY = MathF.Abs(toY);
        float scale = distance > 0f ? max / distance : 0f;
        toX *= scale;
        toY *= scale;
        Player body = Main.LocalPlayer;
        if (body != null && (dead || (npc.type == NPCID.EaterofWorldsHead && !body.ZoneCorrupt && !body.ZoneCrimson)))
        {
            // Nobody left in the corruption: straight down and away.
            if (Main.netMode != NetmodeID.MultiplayerClient && npc.position.Y / 16f > (Main.rockLayer + Main.maxTilesY) / 2.0)
            {
                npc.active = false;
                for (int i = (int)npc.ai[0]; i > 0 && i < Main.maxNPCs && Main.npc[i].active && Main.npc[i].aiStyle == npc.aiStyle;
                    i = (int)Main.npc[i].ai[0])
                    Main.npc[i].active = false;
                return false;
            }
            toX = 0f;
            toY = max;
        }

        Burrow(ref s, ref v, toX, toY, farX > farY, max, gain, 0f);
        return true;
    }

    // From it to the player along the line through both, and down. The line keeps its sense, so
    // passing the player leaves them at -X as in 2D; right over or under them it stays as it was.
    private static (float X, float Y) WormWay(ref MobState s, Vector3 center, Vector3 target)
    {
        Vector3 way = target - center;
        float flat = Flat(way);
        if (s.HeadingX == 0f && s.HeadingZ == 0f)
            s.HeadingX = 1f;
        if (flat > 16f)
        {
            float sign = way.X * s.HeadingX + way.Z * s.HeadingZ < 0f ? -1f : 1f;
            (s.HeadingX, s.HeadingZ) = (sign * way.X / flat, sign * way.Z / flat);
        }
        // Vanilla measures from tile to tile.
        return ((Whole(target.X) - Whole(center.X)) * s.HeadingX + (Whole(target.Z) - Whole(center.Z)) * s.HeadingZ,
            Whole(target.Y) - Whole(center.Y));
    }

    // `both` is what the Destroyer adds while it goes the right way on both axes.
    private static void Burrow(ref MobState s, ref Vector3 v, float toX, float toY, bool wide, float max, float gain, float both)
    {
        float hx = s.HeadingX, hz = s.HeadingZ;
        // Vanilla has no speed across the line: brake it as hard as it steers.
        float along = v.X * hx + v.Z * hz;
        float sideX = v.X - along * hx, sideZ = v.Z - along * hz;
        float aside = MathF.Sqrt(sideX * sideX + sideZ * sideZ);
        float keep = aside > gain ? (aside - gain) / aside : 0f;
        if (both > 0f && along * toX > 0f && v.Y * toY > 0f)
        {
            along = Push(along, toX, both);
            v.Y = Push(v.Y, toY, both);
        }
        DigEater(ref along, ref v.Y, toX, toY, wide, max, gain);
        v.X = along * hx + sideX * keep;
        v.Z = along * hz + sideZ * keep;
        // Nobody can reach it past the edge: back in as fast as it can turn.
        if (s.Pos.Z < 0f || s.Pos.Z > World3D.Depth)
            v.Z += (s.Pos.Z < 0f ? 3f : -3f) * gain;
    }

    private static float Push(float speed, float goal, float by) => speed < goal ? speed + by : speed > goal ? speed - by : speed;

    // Vanilla's thrust underground: each axis toward its share of the top speed.
    private static void DigEater(ref float x, ref float y, float toX, float toY, bool wide, float max, float gain)
    {
        static float Away(float speed, float by) => speed > 0f ? speed + by : speed - by;

        if ((x > 0f && toX > 0f) || (x < 0f && toX < 0f) || (y > 0f && toY > 0f) || (y < 0f && toY < 0f))
        {
            x = Push(x, toX, gain);
            y = Push(y, toY, gain);
            if (MathF.Abs(toY) < max * 0.2f && ((x > 0f && toX < 0f) || (x < 0f && toX > 0f)))
                y = Away(y, gain * 2f);
            if (MathF.Abs(toX) < max * 0.2f && ((y > 0f && toY < 0f) || (y < 0f && toY > 0f)))
                x = Away(x, gain * 2f);
        }
        else if (wide)
        {
            x = Push(x, toX, gain * 1.1f);
            if (MathF.Abs(x) + MathF.Abs(y) < max * 0.5f)
                y = Away(y, gain);
        }
        else
        {
            y = Push(y, toY, gain * 1.1f);
            if (MathF.Abs(x) + MathF.Abs(y) < max * 0.5f)
                x = Away(x, gain);
        }
    }

    // In the open it falls, on along its own horizontal way.
    private static void FallEater(ref Vector3 v, float toX, float hx, float hz, float max, float gain, float fall)
    {
        v.Y = MathF.Min(v.Y + fall, max);
        float speed = Flat(v);
        float x = speed > 0f ? v.X / speed : hx, z = speed > 0f ? v.Z / speed : hz;
        float push = 0f;
        if (speed + MathF.Abs(v.Y) < max * 0.4f)
            push = gain * 1.1f;
        else if (v.Y >= max)
        {
            float along = v.X * hx + v.Z * hz;
            (x, z) = (hx, hz);
            push = along < toX ? gain : along > toX ? -gain : 0f;
        }
        else if (v.Y > 4f)
            push = gain * -0.9f;
        v.X += x * push;
        v.Z += z * push;
    }

    private static float Whole(float px) => (int)(px / 16f) * 16;

    // Vanilla digs through anything more than 1000 px from the player.
    private static bool FarFrom(Vector3 center, Vector3 target, NPC npc)
        => MathF.Abs(center.X - target.X) >= 1000f + npc.width / 2f || MathF.Abs(center.Y - target.Y) >= 1000f + npc.height / 2f
            || MathF.Abs(center.Z - target.Z) >= 1000f + npc.width / 2f;

    // Solids, platforms and liquid touching its box, on its own layers. Past the first and
    // last layer everything is solid, so there it digs and turns back.
    private static bool InGround(Vector3 feet, NPC npc)
    {
        float half = npc.width / 32f;
        int x1 = (int)MathF.Ceiling(feet.X + half), y1 = (int)MathF.Ceiling(-feet.Y), z1 = (int)MathF.Ceiling(feet.Z + half);
        for (int y = y1 - 1; y > -feet.Y - npc.height / 16f - 1f; y--)
            for (int z = (int)MathF.Floor(feet.Z - half); z < z1; z++)
                for (int x = (int)MathF.Floor(feet.X - half); x < x1; x++)
                    if (World3D.IsSolid(x, y, z) || (World3D.IsPlatform(x, y, z) && Main.tile[x, y].TileFrameY == 0)
                        || Liquid3D.IsPointSubmerged(new Vector3(x + 0.5f, -y - 0.745f, z + 0.5f), out _)) // over 64 of 255
                        return true;
        return false;
    }

    // ---- drawing ----

    // The worm, and vile spit.
    public static void DrawEater(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, Texture2D tex,
        Rectangle frame, Vector3 right, Color shade)
    {
        Vector3 eye = Matrix.Invert(effect.View).Translation;
        if (!IsEaterOfWorlds(npc))
        {
            Draw(gd, effect, tex, SpriteQuad(npc, right, eye, frame, tex.Width, tex.Height, shade, Quads));
            return;
        }
        DrawWorm(gd, effect, npc, tex, frame, shade);
    }

    internal static Vector3 AlongOf(NPC npc)
        => States[npc.whoAmI].DashDir is var along && along.LengthSquared() > 0.5f ? along : Vector3.Up;

    // Which way a worm's back is: up, and going straight up or down where it last was.
    internal static Vector3 BackSide(NPC npc)
    {
        Vector3 along = AlongOf(npc);
        Vector3 back = Gaze[npc.whoAmI] * 0.8f + Vector3.Up * 0.2f;
        back -= along * Vector3.Dot(back, along);
        if (back.LengthSquared() < 1e-4f)
            back = Vector3.Cross(along, MathF.Abs(along.X) < 0.9f ? Vector3.UnitX : Vector3.UnitZ);
        return Gaze[npc.whoAmI] = Vector3.Normalize(back);
    }

    // One segment along the way it goes. Every other one is a little thinner: where two overlap, their
    // blocks do not fight for the same place.
    private static void DrawWorm(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, Texture2D tex, Rectangle frame, Color shade, Asset<Texture2D> glow = null)
    {
        Vector3 along = AlongOf(npc);
        float scale = npc.scale / 32f;
        Picture(GetWorldCenter(npc), Vector3.Cross(along, BackSide(npc)) * (frame.Width * scale * (npc.whoAmI % 2 == 0 ? 1f : 0.96f)),
            along * (frame.Height * scale), frame, tex.Width, tex.Height, shade, Quads);
        DrawSolid(gd, effect, tex, 6, Segment, glow);
    }
}
