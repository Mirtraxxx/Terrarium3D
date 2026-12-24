using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.Audio;
using Terraria.DataStructures;
using Terraria.GameContent;
using Terraria.ID;

namespace Terrarium3D;

// Skeletron, his hands and the Dungeon Guardian: vanilla's aiStyle 11 and 12 with
// depth. A port, not vanilla's AI swung into the player's plane as for ranged
// mobs: vanilla's X is both "beside the head" (where the hands rest and wind up)
// and "toward the player" (where they charge), and in 3D those are two axes.
// States, timers, speeds and ai[] are vanilla's. What vanilla does along X is done
// along the horizontal way to the target, and the hands spread along the head's
// side axis. Positions here are px with Y down, speeds px per tick, as vanilla's.
public static partial class Enemy3D
{
    internal static bool IsSkeletron(NPC npc)
        => npc.type is NPCID.SkeletronHead or NPCID.SkeletronHand or NPCID.DungeonGuardian;

    // Vanilla's hitboxes overlap in X and Y; this is the third axis.
    internal static bool SkeletronTouches(NPC npc)
        => MathF.Abs(GetZ(npc) - TerrariumSystem.Player.Position.Z) <= npc.width / 32f + Player3D.HalfWidth;

    private static Vector3 CenterPx(in MobState s, NPC npc)
        => new(s.Pos.X * 16f, -s.Pos.Y * 16f - npc.height / 2f, s.Pos.Z * 16f);

    private static Vector3 PlayerPx(Player3D player)
        => new(player.Position.X * 16f, -player.Position.Y * 16f - Player.defaultHeight / 2f, player.Position.Z * 16f);

    private static float Flat(Vector3 v) => MathF.Sqrt(v.X * v.X + v.Z * v.Z);

    // The head's own +X, as the 2D map shows it to whoever it faces.
    private static Vector3 Side(float yaw) => new(-MathF.Cos(yaw), 0f, MathF.Sin(yaw));

    // Its side axis is a line, not a direction: passing over the player does not swap the hands.
    private static void Face(ref MobState s, Vector3 to)
    {
        if (Flat(to) < 48f)
            return;
        float sign = -MathF.Sin(s.Yaw) * to.X - MathF.Cos(s.Yaw) * to.Z < 0f ? -1f : 1f;
        TurnToward(ref s.Yaw, YawFromVector(sign * to.X, sign * to.Z), 2.5f, Tick);
    }

    private static void InitSkeletron(ref MobState s, NPC npc, Player3D player)
    {
        float z = player.Position.Z;
        if (npc.type == NPCID.SkeletronHand && States[(int)npc.ai[1]].Active)
            z = States[(int)npc.ai[1]].Pos.Z;
        else if (npc.type == NPCID.SkeletronHead)
            for (int i = 0; i < Main.maxNPCs; i++) // he rises from the Old Man, at its depth
                if (Main.npc[i].type == NPCID.OldMan && MathF.Abs(Main.npc[i].Center.X - npc.Center.X) < 48f && States[i].Pos.Z > 0f)
                    z = States[i].Pos.Z;
        s.Pos.Z = z;
        s.Vel = new Vector3(npc.velocity.X, -npc.velocity.Y, 0f) * PxTick;
        s.Yaw = YawFromVector(player.Position.X - s.Pos.X, player.Position.Z - s.Pos.Z);
    }

    private static bool UpdateSkeletron(ref MobState s, NPC npc, Player3D player)
    {
        Vector3 v = new Vector3(s.Vel.X, -s.Vel.Y, s.Vel.Z) / PxTick;
        Vector3 center = CenterPx(s, npc);
        if (npc.type != NPCID.SkeletronHand)
            SkeletronHeadAI(ref s, npc, player, center, ref v);
        else if (!SkeletronHandAI(ref s, npc, player, center, ref v))
            return false;
        Vector3 step = new(v.X, -v.Y, v.Z);
        s.Vel = step * PxTick;
        s.Pos += step / 16f;
        s.OnGround = false;
        return true;
    }

    private static void SkeletronHeadAI(ref MobState s, NPC npc, Player3D player, Vector3 center, ref Vector3 v)
    {
        npc.reflectsProjectiles = false;
        npc.defense = npc.defDefense;
        npc.target = Main.myPlayer;
        if (npc.ai[0] == 0f && Main.netMode != NetmodeID.MultiplayerClient)
        {
            npc.ai[0] = 1f;
            if (npc.type != NPCID.DungeonGuardian)
            {
                SpawnHand(s, npc, -1f, 0f);
                SpawnHand(s, npc, 1f, 150f);
            }
        }
        if (npc.type == NPCID.DungeonGuardian && npc.localAI[0] == 0f)
        {
            npc.localAI[0] = 1f;
            SoundEngine.PlaySound(SoundID.Roar, npc.Center);
        }

        Vector3 target = PlayerPx(player), to = target - center;
        Face(ref s, to);
        if (Main.LocalPlayer?.dead == true || Flat(to) > 2000f || MathF.Abs(to.Y) > 2000f)
            npc.ai[1] = 3f;
        if ((npc.type == NPCID.DungeonGuardian || Main.IsItDay()) && npc.ai[1] != 3f && npc.ai[1] != 2f)
        {
            npc.ai[1] = 2f;
            SoundEngine.PlaySound(SoundID.Roar, npc.Center);
        }

        int hands = 0;
        if (Main.expertMode)
        {
            for (int i = 0; i < Main.maxNPCs; i++)
                if (Main.npc[i].active && Main.npc[i].type == npc.type + 1)
                    hands++;
            npc.defense += hands * 25;
            if ((hands < 2 || npc.life < npc.lifeMax * 0.75) && npc.ai[1] == 0f)
            {
                float period = 80f;
                if (hands == 0)
                    period /= 2f;
                if (Main.getGoodWorld)
                    period *= 0.8f;
                if (Main.netMode != NetmodeID.MultiplayerClient && npc.ai[2] % period == 0f
                    && InSight(s.Pos + Vector3.Up * (npc.height / 32f), player.Position + Vector3.Up * (Player.defaultHeight / 32f)))
                    AimSkull(s, npc, center, to, v, hands == 0 ? 5f : 3f);
            }
        }

        float distance = to.Length();
        Vector3 toward = distance > 0.01f ? to / distance : Vector3.Zero;
        if (npc.ai[1] == 0f) // hovers above the player
        {
            npc.damage = npc.defDamage;
            npc.ai[2]++;
            if (npc.ai[2] >= 800f)
            {
                npc.ai[2] = 0f;
                npc.ai[1] = 1f;
            }
            npc.rotation = Vector3.Dot(v, Side(s.Yaw)) / 15f;
            float rise = 0.02f, riseMax = 2f, speedUp = 0.05f, speedMax = 8f;
            if (Main.expertMode)
                (rise, riseMax, speedUp, speedMax) = (0.03f, 4f, 0.07f, 9.5f);
            if (Main.getGoodWorld)
            {
                rise += 0.01f; riseMax += 1f; speedUp += 0.05f; speedMax += 2f;
            }
            Bob(ref v.Y, center.Y - npc.height / 2f - (target.Y - Player.defaultHeight / 2f - 250f), rise, 0.98f, riseMax);
            Steer(ref v, to, speedUp, 0.98f, speedMax);
        }
        else if (npc.ai[1] == 1f) // spins at the player
        {
            if (Main.getGoodWorld)
            {
                if (hands > 0)
                    npc.reflectsProjectiles = true;
                else if (Main.netMode != NetmodeID.MultiplayerClient && npc.ai[2] % 200f == 0f && NPC.CountNPCS(NPCID.DarkCaster) < 6)
                    SpawnStamped(NPCID.DarkCaster, new Vector2(npc.Center.X, npc.Bottom.Y), s.Pos.Z);
            }
            npc.defense -= 10;
            npc.ai[2]++;
            if (npc.ai[2] == 2f)
                SoundEngine.PlaySound(SoundID.Roar, npc.Center);
            if (npc.ai[2] >= 400f)
            {
                npc.ai[2] = 0f;
                npc.ai[1] = 0f;
            }
            npc.rotation += npc.direction * 0.3f;
            float speed = 1.5f;
            npc.damage = npc.GetAttackDamage_LerpBetweenFinalValues(npc.defDamage, npc.defDamage * 1.3f);
            if (Main.expertMode)
            {
                speed = 3.5f;
                if (distance > 150f)
                    speed *= 1.05f;
                for (float far = 200f; far <= 600f; far += 50f)
                    if (distance > far)
                        speed *= 1.1f;
                speed *= hands == 0 ? 1.1f : hands == 1 ? 1.05f : 1f;
            }
            if (Main.getGoodWorld)
                speed *= 1.3f;
            v = toward * speed;
        }
        else if (npc.ai[1] == 2f) // enraged: day, or the Dungeon Guardian
        {
            npc.damage = 1000;
            npc.defense = 9999;
            npc.rotation += npc.direction * 0.3f;
            v = toward * 8f;
        }
        else if (npc.ai[1] == 3f) // leaves
        {
            v.Y += 0.1f;
            if (v.Y < 0f)
                v.Y *= 0.95f;
            v.X *= 0.95f;
            v.Z *= 0.95f;
            npc.EncourageDespawn(50);
        }
    }

    // False once the hand is gone with its head.
    private static bool SkeletronHandAI(ref MobState s, NPC npc, Player3D player, Vector3 center, ref Vector3 v)
    {
        int owner = (int)npc.ai[1];
        NPC head = Main.npc[owner];
        if (!head.active || head.aiStyle != 11)
        {
            npc.ai[2] += 10f;
            if (npc.ai[2] > 50f || Main.netMode != NetmodeID.Server)
            {
                npc.life = -1;
                npc.HitEffect();
                npc.active = false;
                return false;
            }
        }
        ref MobState h = ref States[owner];
        Vector3 headCenter = h.Active ? CenterPx(h, head) : new Vector3(head.Center.X, head.Center.Y, center.Z);
        Vector3 side = Side(h.Active ? h.Yaw : s.Yaw);
        Vector3 target = PlayerPx(player);
        float way = npc.ai[0]; // -1 the hand on the head's +X, 1 the other
        float headTop = headCenter.Y - head.height / 2f, top = center.Y - npc.height / 2f;
        Vector3 rest = headCenter - side * (200f * way);
        // Vanilla's sprite angle, in the picture facing the head.
        float angle = MathF.Atan2(headTop + 230f - center.Y, Vector3.Dot(rest - center, side)) + 1.57f;

        if (npc.ai[2] is 0f or 3f)
        {
            if (head.ai[1] == 3f)
                npc.EncourageDespawn(10);
            if (head.ai[1] != 0f) // held up while the head spins
            {
                Bob(ref v.Y, top - (headTop - 100f), 0.07f, 0.96f, 6f);
                Steer(ref v, headCenter - side * (120f * way) - center, 0.1f, 0.96f, 8f);
            }
            else
            {
                npc.ai[3] += Main.expertMode ? 1.5f : 1f;
                if (npc.ai[3] >= 300f)
                {
                    npc.ai[2]++;
                    npc.ai[3] = 0f;
                }
                for (int i = Main.expertMode ? 2 : 1; i > 0; i--) // vanilla steers twice in Expert
                {
                    Bob(ref v.Y, top - (headTop + 230f), 0.04f, 0.96f, 3f);
                    Steer(ref v, rest - center, 0.07f, 0.96f, 8f);
                }
            }
            npc.rotation = angle;
        }
        else if (npc.ai[2] == 1f) // rises for a slam
        {
            npc.rotation = angle;
            v.X *= 0.95f;
            v.Z *= 0.95f;
            v.Y = MathF.Max(v.Y - (Main.expertMode ? 0.16f : 0.1f), Main.expertMode ? -13f : -8f);
            if (top < headTop - 200f)
            {
                npc.ai[2] = 2f;
                v = Vector3.Normalize(target - center) * (Main.expertMode ? 21f : 18f);
            }
        }
        else if (npc.ai[2] == 2f) // slams down through the player
        {
            if (top > target.Y - Player.defaultHeight / 2f || v.Y < 0f)
                npc.ai[2] = 3f;
        }
        else if (npc.ai[2] == 4f) // draws out to its side for a swipe
        {
            npc.rotation = angle;
            v.Y *= 0.95f;
            float aside = v.X * side.X + v.Z * side.Z;
            Vector3 ahead = new Vector3(v.X - side.X * aside, 0f, v.Z - side.Z * aside) * 0.95f;
            float cap = Main.expertMode ? 12f : 8f;
            aside = Math.Clamp(aside - (Main.expertMode ? 0.17f : 0.1f) * way, -cap, cap);
            v.X = ahead.X + side.X * aside;
            v.Z = ahead.Z + side.Z * aside;
            if (Flat(center - headCenter) > 500f)
            {
                npc.ai[2] = 5f;
                v = Vector3.Normalize(target - center) * (Main.expertMode ? 22f : 17f);
            }
        }
        else if (npc.ai[2] == 5f && v.X * (target.X - center.X) + v.Z * (target.Z - center.Z) <= 0f)
            npc.ai[2] = 0f; // the swipe has passed the player
        return true;
    }

    // Vanilla's steering on the vertical axis: diff is how far below the goal it is.
    private static void Bob(ref float speed, float diff, float step, float drag, float max)
    {
        if (diff > 0f)
        {
            if (speed > 0f)
                speed *= drag;
            speed = MathF.Min(speed - step, max);
        }
        else if (diff < 0f)
        {
            if (speed < 0f)
                speed *= drag;
            speed = MathF.Max(speed + step, -max);
        }
    }

    // The same on its X axis, along the horizontal way to a point: vanilla caps only
    // the speed away from the goal, and drags what runs the wrong way.
    private static void Steer(ref Vector3 v, Vector3 to, float step, float drag, float max)
    {
        float distance = Flat(to);
        if (distance < 0.5f)
            return;
        float x = to.X / distance, z = to.Z / distance;
        float along = v.X * x + v.Z * z;
        float acrossX = (v.X - x * along) * drag, acrossZ = (v.Z - z * along) * drag;
        if (along < 0f)
            along *= drag;
        along = MathF.Max(along + step, -max);
        v.X = x * along + acrossX;
        v.Z = z * along + acrossZ;
    }

    private static void SpawnHand(in MobState head, NPC npc, float way, float timer)
    {
        int i = NPC.NewNPC(new EntitySource_Parent(npc), (int)(head.Pos.X * 16f),
            (int)(-head.Pos.Y * 16f - npc.height / 2f), NPCID.SkeletronHand, npc.whoAmI);
        if (i >= Main.maxNPCs)
            return;
        NPC hand = Main.npc[i];
        hand.ai[0] = way;
        hand.ai[1] = npc.whoAmI;
        hand.ai[3] = timer;
        hand.target = npc.target;
        Initialize(ref States[i], hand, i);
        InitSkeletron(ref States[i], hand, TerrariumSystem.Player);
    }

    // ---- Expert skulls ----

    private static void AimSkull(in MobState s, NPC npc, Vector3 center, Vector3 to, Vector3 moving, float speed)
    {
        Vector3 aim = to + new Vector3(Main.rand.Next(-20, 21), Main.rand.Next(-20, 21), Main.rand.Next(-20, 21));
        aim = Vector3.Normalize(aim) * speed
            + new Vector3(Main.rand.Next(-50, 51), Main.rand.Next(-50, 51), Main.rand.Next(-50, 51)) * 0.01f;
        int i = Shoot(s, npc, center, Vector3.Normalize(aim) * speed + moving, 5f, ProjectileID.Skull, npc.GetAttackDamage_ForProjectiles(17f, 17f), -1f);
        if (i < Main.maxProjectiles)
            Main.projectile[i].timeLeft = 300;
    }

    // A shot `ahead` ticks out of the center, px with Y down.
    private static int Shoot(in MobState s, NPC npc, Vector3 center, Vector3 velocity, float ahead, int type, int damage, float ai0)
    {
        // Made in a swung plane along the shot, so PlaceShot gives it its depth (Enemy3D.Ranged.cs).
        float flat = Flat(velocity);
        (_hx, _hz) = flat > 0.001f ? (velocity.X / flat, velocity.Z / flat) : (1f, 0f);
        _at = s.Pos;
        _cx = s.Pos.X * 16f;
        _shots = 0;
        _frame = npc;
        try
        {
            return Projectile.NewProjectile(new EntitySource_Parent(npc), _cx + flat * ahead, center.Y + velocity.Y * ahead,
                flat, velocity.Y, type, damage, 0f, Main.myPlayer, ai0);
        }
        finally
        {
            _frame = null;
        }
    }

    // Hooked on VanillaAI: Projectile.AI is one line that the runtime inlines, so a hook
    // there never runs.
    internal static void SkullAI(On_Projectile.orig_VanillaAI orig, Projectile p)
    {
        Vector2 before = p.velocity;
        orig(p);
        if (p.type == ProjectileID.Skull && p.hostile && p.active && Projectile3D.Moving(p))
            HomeSkull(p, before, ref Projectile3D.MovingVz);
    }

    // Vanilla's skull (Projectile.AI, type 270) with depth: between ticks 30 and 110 it
    // turns 1/25 of the way to the player each tick, and it speeds up to 18.
    private static void HomeSkull(Projectile p, Vector2 before, ref float vz)
    {
        Vector3 v = new(before.X, before.Y, vz);
        float speed = v.Length();
        if (p.ai[1] > 30f && p.ai[1] < 110f)
        {
            Vector3 to = PlayerPx(TerrariumSystem.Player) - new Vector3(p.Center, Projectile3D.GetZ(p) * 16f);
            if (to.LengthSquared() > 0.01f)
                v = Vector3.Normalize(v * 24f + Vector3.Normalize(to) * speed) * speed;
        }
        if (speed < 18f)
            v *= 1.02f;
        v.Y = MathF.Min(v.Y, 16f); // aiStyle 1's fall cap
        p.velocity = new Vector2(v.X, v.Y);
        vz = v.Z;
    }

    // ---- drawing: vanilla's sprites and arm bones, in 3D ----

    private static readonly VertexPositionColorTexture[] Quads = new VertexPositionColorTexture[18];

    // Whether the camera sees the head's picture from behind.
    private static bool Mirrored(NPC npc, Vector3 right)
    {
        int head = npc.type == NPCID.SkeletronHand ? (int)npc.ai[1] : npc.whoAmI;
        return Vector3.Dot(Side(States[head].Yaw), right) < 0f;
    }

    // Up on screen for a sprite at center: the quad leans toward the eye, so a head
    // hovering almost overhead in first person stays a head instead of a flat sliver.
    private static Vector3 Lean(Vector3 center, Vector3 right, Vector3 eye)
    {
        Vector3 up = Vector3.Cross(eye - center, right);
        return up.LengthSquared() > 1e-6f ? Vector3.Normalize(up) : Vector3.Up;
    }

    // A camera-facing quad turned by vanilla's rotation.
    internal static int SpriteQuad(NPC npc, Vector3 right, Vector3 eye, Rectangle frame, int width, int height, Color shade,
        VertexPositionColorTexture[] into)
    {
        float scale = npc.scale / 32f;
        bool mirrored = Mirrored(npc, right);
        bool flip = npc.type == NPCID.SkeletronHand && (npc.ai[0] < 0f) != mirrored;
        (float sin, float cos) = MathF.SinCos(mirrored ? -npc.rotation : npc.rotation);
        Vector3 center = GetWorldBottom(npc) + Vector3.Up * (frame.Height * scale);
        Vector3 lean = Lean(center, right, eye);
        Vector3 across = (right * cos - lean * sin) * (frame.Width * scale);
        Vector3 up = (right * sin + lean * cos) * (frame.Height * scale);
        float u0 = (frame.X + 0.5f) / width, u1 = (frame.Right - 0.5f) / width;
        float v0 = (frame.Y + 0.5f) / height, v1 = (frame.Bottom - 0.5f) / height;
        if (flip)
            (u0, u1) = (u1, u0);
        into[0] = into[3] = new(center - across - up, shade, new Vector2(u0, v1));
        into[1] = new(center + across - up, shade, new Vector2(u1, v1));
        into[2] = into[4] = new(center + across + up, shade, new Vector2(u1, v0));
        into[5] = new(center - across + up, shade, new Vector2(u0, v0));
        return 6;
    }

    // The two bones vanilla draws from a hand toward points beside its head
    // (Main.DrawNPCExtras), at the same distances, each turned to the camera about its length.
    internal static int ArmQuads(NPC hand, Vector3 right, Vector3 eye, int width, int height, Color shade,
        VertexPositionColorTexture[] into)
    {
        if (hand.type != NPCID.SkeletronHand && !IsPrimeArm(hand))
            return 0;
        NPC head = Main.npc[(int)hand.ai[1]];
        if (!head.active)
            return 0;
        float way = hand.ai[0];
        Vector3 side = Side(States[head.whoAmI].Yaw), headCenter = GetWorldCenter(head);
        Vector3 from = GetWorldBottom(hand) + Vector3.Up * ((hand.height - 20f) / 16f) - side * (5f * way / 16f);
        int count = 0;
        for (int bone = 0; bone < 2; bone++)
        {
            Vector3 joint = headCenter - side * ((bone == 0 ? 200f : 50f) * way / 16f)
                - Vector3.Up * ((bone == 0 ? 130f : 80f) / 16f);
            Vector3 along = Vector3.Normalize(joint - from);
            Vector3 middle = from + along * ((bone == 0 ? 92f : 60f) / 16f);
            Vector3 toEye = Vector3.Normalize(eye - middle);
            Vector3 across = Vector3.Cross(along, toEye);
            across = (across.LengthSquared() > 0.0001f ? Vector3.Normalize(across) : right) * (width / 32f);
            Vector3 half = along * (height / 32f);
            Vector3 at = middle - toEye * 0.06f; // behind the hand sprite
            into[count++] = new(at - half - across, shade, new Vector2(0f, 0f));
            into[count++] = new(at - half + across, shade, new Vector2(1f, 0f));
            into[count++] = new(at + half + across, shade, new Vector2(1f, 1f));
            into[count++] = into[count - 4];
            into[count++] = into[count - 3];
            into[count++] = new(at + half - across, shade, new Vector2(0f, 1f));
            from = middle + along * (46f / 16f);
        }
        return count;
    }

    public static void DrawSkeletron(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, Texture2D tex,
        Rectangle frame, Vector3 right, Color shade)
    {
        Vector3 eye = Matrix.Invert(effect.View).Translation;
        var bone = TextureAssets.BoneArm;
        SpriteQuad(npc, right, eye, frame, tex.Width, tex.Height, shade, Quads);
        float lift = GroundLift(Quads);
        if (npc.type == NPCID.SkeletronHand && bone?.IsLoaded == true)
        {
            int count = ArmQuads(npc, right, eye, bone.Value.Width, bone.Value.Height, shade, Quads);
            if (count > 0) // the wrist goes up with the hand
                Quads[0].Position.Y = Quads[3].Position.Y = Quads[1].Position.Y += lift;
            DrawSolid(gd, effect, bone.Value, count);
        }
        SpriteQuad(npc, right, eye, frame, tex.Width, tex.Height, shade, Quads);
        Lift(6);
        TurnQuads(Quads, 6, GetWorldCenter(npc), Outward(Quads, eye), Ahead(npc.type == NPCID.SkeletronHand ? Main.npc[(int)npc.ai[1]] : npc));
        DrawSolid(gd, effect, tex, 6);
    }

    private static void Draw(GraphicsDevice gd, AlphaTestEffect effect, Texture2D tex, int vertices)
    {
        if (vertices == 0)
            return;
        effect.Texture = tex;
        foreach (EffectPass pass in effect.CurrentTechnique.Passes)
        {
            pass.Apply();
            gd.DrawUserPrimitives(PrimitiveType.TriangleList, Quads, 0, vertices / 3);
        }
    }
}
