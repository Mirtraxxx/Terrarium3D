using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;

namespace Terrarium3D;

// The Empress of Light: vanilla's AI, swung (Enemy3D.Swung.cs), for how she moves and what she
// calls up when. Her patterns fill vanilla's picture, which here would be one thin sheet of air:
// they are laid out around the player, or around her, with vanilla's sizes, counts and timing.
public static partial class Enemy3D
{
    private static Vector3 _across; // the way across the picture her lances are laid out on
    private static (float X, float Z)? _turned; // the plane of the shot being placed, if not the one its AI ran in

    // The player's speed, px per tick, Y down.
    private static Vector3 PlayerSpeed
    {
        get
        {
            Vector3 v = TerrariumSystem.Player.Velocity / PxTick;
            return new Vector3(v.X, -v.Y, v.Z);
        }
    }

    private static void SwingEmpress(On_NPC.orig_VanillaAI orig, NPC npc)
    {
        ref MobState s = ref States[npc.whoAmI];
        Player body = Main.LocalPlayer;
        Vector3 v = PlayerSpeed, to = TerrariumSystem.Player.Position - s.Pos;
        float flat = MathF.Max(Flat(to), 0.01f), fast = Flat(v);
        // Walls of lances stand along the way the player runs. Lances one by one come from all around.
        _across = npc.ai[0] == 7f && fast > 1f ? new Vector3(v.X / fast, 0f, v.Z / fast) : new Vector3(-to.Z / flat, 0f, to.X / flat);
        if (npc.ai[0] == 4f)
            _across = Vector3.TransformNormal(_across, Matrix.CreateRotationY(npc.ai[1] / 100f * MathF.PI));
        Vector2 speed = body.velocity;
        body.velocity = npc.ai[0] == 7f ? new Vector2(Vector3.Dot(v, _across), v.Y) : Vector2.Zero;
        try { SwingBoss(orig, npc); }
        finally { body.velocity = speed; }
        TurnFigure(npc, ref s, ProjectileID.FairyQueenSunDance, new Vector3(s.HeadingX, 0f, s.HeadingZ), 0.02f);
    }

    // The rays of a figure turn about who casts it in the plane the player is in (`goal`), and that
    // follows them slowly.
    private static void TurnFigure(NPC npc, ref MobState s, int ray, Vector3 goal, float most)
    {
        bool shines = false;
        Vector3 sun = s.DashDir;
        float side = MathF.Atan2(sun.Z * goal.X - sun.X * goal.Z, Vector3.Dot(sun, goal));
        if (side > MathHelper.PiOver2) side -= MathF.PI;
        if (side < -MathHelper.PiOver2) side += MathF.PI;
        sun = Vector3.TransformNormal(sun, Matrix.CreateRotationY(Math.Clamp(side, -most, most)));
        for (int i = 0; i < Main.maxProjectiles; i++)
        {
            Projectile p = Main.projectile[i];
            if (!p.active || p.type != ray || p.ai[1] != npc.whoAmI)
                continue;
            shines = true;
            Projectile3D.Hang(p, s.Pos.Z, sun);
        }
        s.DashDir = shines ? sun : goal;
    }

    private static bool PlaceGlory(NPC npc, Projectile p, out float z, out float vz)
    {
        z = vz = 0f;
        if (npc.type != NPCID.HallowBoss)
            return false;
        ref MobState s = ref States[npc.whoAmI];
        Vector3 from;
        switch (p.type)
        {
            case ProjectileID.FairyQueenLance:
                from = LanceAt(npc, p, out Vector3 way);
                float flat = Flat(way);
                _turned = flat > 0.1f ? (way.X / flat, way.Z / flat) : (_across.X, _across.Z);
                p.ai[0] = MathF.Atan2(way.Y, flat);
                break;
            case ProjectileID.HallowBossRainbowStreak:
            case ProjectileID.HallowBossLastingRainbow:
                // Out of the hand she holds up; her flower opens all around it.
                float aside = p.type == ProjectileID.HallowBossRainbowStreak ? -55f : 55f;
                float turn = p.type == ProjectileID.HallowBossLastingRainbow ? p.ai[1] * MathF.PI
                    : npc.ai[0] == 12f ? MathHelper.PiOver2 : Main.rand.NextFloat() * MathHelper.TwoPi;
                (float sin, float cos) = MathF.SinCos(turn);
                (float X, float Z) heading = (_hx * cos - _hz * sin, _hz * cos + _hx * sin);
                from = CenterPx(s, npc) + Side(s.Yaw) * aside;
                float off = p.Center.X - npc.Center.X - aside;
                from += new Vector3(heading.X * off, p.Center.Y - from.Y, heading.Z * off);
                vz = p.velocity.X * heading.Z;
                p.velocity.X *= heading.X;
                _turned = heading;
                break;
            case ProjectileID.FairyQueenSunDance:
                PlaceInPlane(p, out z, out vz);
                _turned = (s.DashDir.X, s.DashDir.Z);
                return true;
            default:
                return false;
        }
        p.Center = new Vector2(from.X, from.Y);
        z = Math.Clamp(from.Z / 16f, 0f, World3D.Depth - 0.01f);
        return true;
    }

    // Where a lance appears and what it points at from there, px. Vanilla's rules, with the player's
    // speed in all three axes; `p` is where they put it for a player who stands still.
    private static Vector3 LanceAt(NPC npc, Projectile p, out Vector3 way)
    {
        const float ahead = 90f;
        Vector3 me = PlayerPx(TerrariumSystem.Player), v = PlayerSpeed, from;
        Vector2 off = p.Center - Main.LocalPlayer.Center;
        if (npc.ai[0] == 7f)
        {
            way = _across * MathF.Cos(p.ai[0]) + Vector3.UnitY * MathF.Sin(p.ai[0]);
            return me + _across * off.X + Vector3.UnitY * off.Y;
        }
        Vector3 back = v.LengthSquared() > 0.01f ? -Vector3.Normalize(v) : -Vector3.UnitY;
        float reach = npc.ai[0] == 11f ? 100f : off.Length();
        if (npc.ai[0] == 11f)
            from = -v * 100f;
        else
        {
            Vector3 dir = (_across * off.X + Vector3.UnitY * off.Y) / MathF.Max(reach, 0.01f);
            from = (Vector3.Dot(dir, back) < 0f ? -dir : dir) * reach - v * 30f;
        }
        float far = from.Length();
        if (far < reach)
            from = far > 0.01f ? from * (reach / far) : back * reach;
        way = v * ahead - from;
        return me + from;
    }

    // ---- drawing: vanilla's layers (Main.DrawNPCDirect_HallowBoss) ----

    internal static Rectangle Strip(Texture2D tex, int rows, int row) => new(0, row % rows * (tex.Height / rows), tex.Width, tex.Height / rows);

    private static int WingPose(NPC npc) => (int)(npc.localAI[0] / 4f);

    private static Texture2D Layer(int extra) => TextureAssets.Extra[extra] is { IsLoaded: true, Value: { IsDisposed: false } tex } ? tex : null;

    public static void DrawEmpress(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, Texture2D tex, Rectangle frame, Vector3 right, Color light)
    {
        Vector3 eye = Matrix.Invert(effect.View).Translation, center = GetWorldCenter(npc), faces = Ahead(npc), aside = Side(States[npc.whoAmI].Yaw);
        Color shade = npc.GetAlpha(Color.Lerp(light, Color.White, 0.5f));
        float t = npc.ai[1], pale = 0f, hidden = 0f, seen = 0f;
        bool dashes = npc.ai[0] is 8f or 9f, vanishes = npc.ai[0] == 10f;
        if (dashes)
        {
            pale = Rise(0f, 30f, t) * Rise(90f, 30f, t);
            seen = Rise(0f, 30f, t) * Rise(90f, 70f, t);
            hidden = Rise(0f, 15f, t) * Rise(45f, 30f, t);
        }
        else if (vanishes)
        {
            pale = Rise(30f, 90f, t) * Rise(165f, 90f, t);
            seen = hidden = Rise(0f, 60f, t) * Rise(180f, 120f, t);
        }
        shade = Color.Lerp(shade, Color.White, pale) * (1f - hidden);
        CompareFunction test = effect.AlphaFunction;
        DepthStencilState depth = gd.DepthStencilState;
        void Light(bool on)
        {
            effect.AlphaFunction = on ? CompareFunction.Always : test; // light adds up: it has no alpha
            gd.DepthStencilState = on ? DepthStencilState.DepthRead : depth;
        }
        if (seen > 0f)
        {
            Light(true);
            DrawLikenesses(gd, effect, npc, tex, frame, right, eye, dashes, pale, seen, hidden);
            Light(false);
        }
        if (shade.A == 0)
            return;
        bool second = npc.AI_120_HallowBoss_IsInPhase2();
        Color glow = Main.hslToRgb(0.6f + 0.04f * (MathF.Sin(Main.GlobalTimeWrappedHourly * MathF.PI) + 1f), 1f, 0.5f) * 0.6f;
        if (NPC.ShouldEmpressBeEnraged())
            glow = Main.OurFavoriteColor * 0.3f;
        glow.A = 0;
        glow *= (1f - hidden) * npc.Opacity;

        // Her wings spread out behind her, a pair from each side.
        void Spread(Texture2D sheet, Rectangle part, float scale, Color color, Texture2D skin, bool solid)
        {
            for (int side = -1; side <= 1; side += 2)
            {
                var half = new Rectangle(side < 0 ? 0 : part.Width - part.Width / 2, part.Y, part.Width / 2, part.Height);
                Vector3 reach = Vector3.Normalize(aside * side - faces * 0.45f) * (half.Width * scale / 32f);
                Picture(center - faces * 0.3f + reach, reach * side, Vector3.Up * (half.Height * scale / 32f), half, sheet.Width, sheet.Height, color, Quads);
                if (solid)
                    DrawSolid(gd, effect, sheet, 6, Thin);
                else
                    Draw(gd, effect, skin ?? sheet, 6);
            }
        }
        Color sheer = shade * Clearness(eye, TerrariumSystem.Player.Position, Vector3.Distance(eye, center) - 3f);
        Light(true);
        if (Layer(ExtrasID.HallowBossWingsBack) is { } back)
            Spread(back, Strip(back, 11, WingPose(npc)), npc.scale * 2f, sheer, null, false);
        if (Layer(ExtrasID.HallowBossWings) is { } wings)
            Spread(wings, Strip(wings, 11, WingPose(npc)), npc.scale * 2f, sheer, SkinOf(wings), false);
        Light(false);
        if (second && Layer(ExtrasID.HallowBossTentacles) is { } curls)
            Spread(curls, Strip(curls, 8, WingPose(npc)), npc.scale, shade, null, true);

        void Put(Texture2D sheet, Rectangle part, float ahead)
        {
            Upright(center, right, LevelWith(eye, npc), part, sheet.Width, sheet.Height, npc.scale / 32f, 0f, shade, Quads);
            TurnQuads(Quads, 6, center, Outward(Quads, eye), faces);
            for (int i = 0; i < 6; i++)
                Quads[i].Position += faces * ahead;
            DrawSolid(gd, effect, sheet, 6);
        }
        Put(tex, frame, 0f);
        Arms(npc, out int left, out int other);
        if (Layer(ExtrasID.HallowBossArmsLeft) is { } leftArm)
            Put(leftArm, Strip(leftArm, 7, left), left == 5 ? 0.6f : 0.35f);
        if (Layer(ExtrasID.HallowBossArmsRight) is { } rightArm)
            Put(rightArm, Strip(rightArm, 7, other), other == 5 ? 0.6f : 0.35f);
        if (!second || Layer(ExtrasID.HallowBossSkirt) is not { } skirt)
            return;
        Light(true);
        for (int i = 0; i < 4; i++)
        {
            (float sin, float cos) = MathF.SinCos(i * MathHelper.PiOver2 + MathHelper.PiOver4);
            Upright(center + (right * cos + Vector3.Up * sin) * 0.3f + Vector3.Normalize(eye - center) * 1.4f, right, eye, skirt.Bounds,
                skirt.Width, skirt.Height, npc.scale / 32f, 0f, glow * 0.5f, Quads);
            Draw(gd, effect, skirt, 6);
        }
        Light(false);
    }

    private static float Rise(float from, float to, float t) => Utils.GetLerpValue(from, to, t, clamped: true);

    // The shapes of light she breaks into as she charges and as she changes.
    private static void DrawLikenesses(GraphicsDevice gd, AlphaTestEffect effect, NPC npc, Texture2D tex, Rectangle frame, Vector3 right, Vector3 eye,
        bool dashes, float pale, float seen, float hidden)
    {
        Vector3 center = GetWorldCenter(npc), step = States[npc.whoAmI].Vel / 60f;
        float time = (float)Main.timeForVisualEffects, t = npc.ai[1];
        for (int i = dashes ? -3 : -4; i <= (dashes ? 7 : 4); i++)
        {
            if (i == 0)
                continue;
            Vector3 at = center;
            Color color;
            if (dashes)
            {
                color = Main.hslToRgb((i + 5f) / 10f % 1f, 1f, MathHelper.Lerp(0.5f, 1f, Rise(90f, 0f, t))) * (0.8f * seen);
                if (i > 3) // left behind on her way
                {
                    float trails = Rise(30f, 70f, t);
                    if (trails == 0f)
                        continue;
                    at -= step * (3f * (i - 3) * trails);
                    color *= 1f - hidden;
                }
                else
                {
                    float spin = time / 60f * 0.7f * MathHelper.TwoPi;
                    Matrix turn = Matrix.CreateRotationX(spin + i * 0.44f) * Matrix.CreateRotationY(spin + i * 1.32f) * Matrix.CreateRotationZ(time / 95f + i * 0.31f);
                    at += Vector3.Transform(Vector3.Forward, turn) * (270f / 16f * pale);
                }
            }
            else
            {
                color = Color.White * (0.8f * seen * (1f - hidden));
                (float sin, float cos) = MathF.SinCos(((i < 0 ? i + 1 : i) + 0.5f) * MathHelper.PiOver4 + MathHelper.TwoPi * time / 90f);
                at += t >= 90f ? new Vector3(cos * 600f, 0f, sin * 600f) * (pale / 16f) : Side(States[npc.whoAmI].Yaw) * (200f * i * pale / 16f);
            }
            color.A /= 3;
            if (Vector3.DistanceSquared(at, eye) < 9f) // it would fill the screen
                continue;
            if (Layer(ExtrasID.HallowBossWingsBack) is { } back)
            {
                Upright(at, right, eye, Strip(back, 11, WingPose(npc)), back.Width, back.Height, npc.scale / 16f, 0f, color, Quads);
                Draw(gd, effect, back, 6);
            }
            Upright(at, right, eye, frame, tex.Width, tex.Height, npc.scale / 32f, 0f, color, Quads);
            Draw(gd, effect, tex, 6);
        }
    }

    // Which of the seven poses each arm is in (Main.DrawNPCDirect_GetHallowBossArmFrame).
    internal static void Arms(NPC npc, out int left, out int right)
    {
        float t = npc.ai[1];
        left = right = 0;
        switch ((int)npc.ai[0])
        {
            case 0:
                left = right = t < 106f ? 1 : t < 110f ? 2 : 0;
                break;
            case 2:
            case 11:
                left = t is >= 5f and < 65f ? 3 : 2;
                break;
            case 4:
            case 10:
                left = right = t is >= 6f and < 54f ? 3 : 2;
                break;
            case 5:
                right = t is >= 6f and < 54f ? 3 : 2;
                break;
            case 6:
                left = right = t is >= 6f and < 174f ? 3 : t < 180f ? 2 : 0;
                break;
            case 7: // one arm up, then the other, then both out
                int part = (int)(t / (Main.expertMode ? 40f : 60f));
                left = part switch { 0 or 1 => 3, 2 or 3 => 4, 4 => 1, 5 => 1, _ => 2 };
                right = part switch { 0 => 0, 1 or 2 => 3, 3 or 4 => 4, 5 => 1, _ => 2 };
                if (!Main.expertMode && part >= 4)
                    left = right = 2;
                break;
            case 8:
            case 9:
                left = right = t < 10f ? 2 : t < 20f ? 3 : t < 30f ? 2 : 5;
                break;
        }
    }
}
