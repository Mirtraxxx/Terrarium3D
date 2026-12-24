using System;
using System.Diagnostics;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace Terrarium3D.Tests;

// Danger arrows, speed view and jolts, the liquid at the eye, rain under a roof and event light.
public static class FirstPersonChecks
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private const float Dt = 1f / 60f;
    private static float Aspect => 16f / 9f;

    private static void Require(bool ok, string what) => Checks.Assert(ok, "first-person: " + what);

    public static void Run()
    {
        SyntheticWorld.Build();
        World3D.Reset();
        bool day = Main.dayTime, blood = Main.bloodMoon, eclipse = Main.eclipse;
        float cloud = Main.cloudAlpha, atmo = Main.atmo, eclipseLight = Main.eclipseLight, wind = Main.windSpeedCurrent;
        Color sky = Main.ColorOfTheSkies;
        try
        {
            Main.dayTime = true;
            Main.bloodMoon = Main.eclipse = false;
            Main.cloudAlpha = Main.eclipseLight = 0f;
            Main.atmo = 1f;
            Main.ColorOfTheSkies = Color.White;
            for (int i = 0; i < Main.npc.Length; i++) { Main.npc[i] ??= new NPC(); Main.npc[i].active = false; }
            for (int i = 0; i < Main.projectile.Length; i++) { Main.projectile[i] ??= new Projectile(); Main.projectile[i].active = false; }
            FirstPerson3D.ConfigOverride = new TerrariumConfig();
            Reset();
            Arrows();
            Reset();
            View();
            Reset();
            Liquids();
            Reset();
            Roof();
            Events();
            Cost();
        }
        finally
        {
            Main.dayTime = day; Main.bloodMoon = blood; Main.eclipse = eclipse;
            Main.cloudAlpha = cloud; Main.atmo = atmo; Main.eclipseLight = eclipseLight; Main.windSpeedCurrent = wind;
            Main.ColorOfTheSkies = sky;
            SetSnowTiles(0);
            foreach (NPC n in Main.npc) n.active = false;
            foreach (Projectile p in Main.projectile) if (p != null) p.active = false;
            FirstPerson3D.ConfigOverride = null;
            Reset();
            World3D.Reset();
        }
    }

    private static void Reset()
    {
        FirstPerson3D.Reset();
        Danger3D.Reset();
        Weather3D.Reset();
        Projectile3D.Reset();
    }

    // ---- danger arrows ----

    // The eye stands four layers in front of the home layer, where mobs live, facing -Z. A mob
    // placed at the eye's depth therefore stands four layers ahead of it.
    private static readonly Vector3 Eye = new(100f, -60f, 52.5f);
    private static readonly Vector3 Ahead = new(0f, 0f, -1f);

    private static void Camera(Vector3 forward, bool firstPerson = true, Vector3 velocity = default)
        => Danger3D.SetCamera(Eye, forward, 75f, Aspect, velocity, firstPerson);

    private static NPC Mob(int slot, Vector3 center, int type = NPCID.Zombie)
    {
        NPC npc = Main.npc[slot];
        npc.active = true;
        npc.type = type;
        npc.friendly = npc.townNPC = false;
        npc.damage = 14;
        npc.life = npc.lifeMax = 45;
        npc.width = npc.height = 32;
        // Enemy3D.GetWorldCenter: bottom + 1 tile for a 32 px mob.
        npc.position = new Vector2(center.X * 16f - 16f, -(center.Y - 1f) * 16f - 32f);
        return npc;
    }

    private static int Shown()
    {
        int shown = 0;
        foreach (var arrow in Danger3D.Arrows)
            if (arrow.Alpha > 0f) shown++;
        return shown;
    }

    private static Danger3D.Arrow Only()
    {
        Require(Shown() == 1, $"expected one arrow, got {Shown()}");
        foreach (var arrow in Danger3D.Arrows)
            if (arrow.Alpha > 0f) return arrow;
        return default;
    }

    private static void Frames(int count)
    {
        for (int i = 0; i < count; i++) Danger3D.Update(Dt);
    }

    private static void Arrows()
    {
        Camera(Ahead);
        // Direction on screen (+Y down) for each side.
        void Way(Vector3 offset, float x, float y, bool behind, string name)
        {
            Vector2 d = Danger3D.ScreenDirection(Eye + offset, out bool back);
            Require(Vector2.Dot(d, Vector2.Normalize(new Vector2(x, y))) > 0.97f && back == behind, $"{name}: {d}, behind {back}");
        }
        Way(new(0, 0, 8), 0, 1, true, "straight behind");
        Way(new(-8, 0, 0), -1, 0, false, "left");
        Way(new(8, 0, 0), 1, 0, false, "right");
        Way(new(0, 8, 0), 0, -1, false, "above");
        Way(new(0, -8, 0), 0, 1, false, "below");
        Way(new(-6, 0, 6), -1, 1, true, "behind left");
        Way(new(6, 0, 6), 1, 1, true, "behind right");
        Way(new(0, -5, 5), 0, 1, true, "behind below");
        Way(new(0, 9, 2), 0, -1, true, "high above, a little behind");
        Camera(Vector3.Normalize(new Vector3(0f, -1f, -0.3f))); // looking down
        Require(Danger3D.ScreenDirection(Eye + new Vector3(0, 0, -20), out _).Y < -0.9f, "level mob while looking down is up");

        // Never over the hotbar, life or minimap, and on screen, at common sizes and UI scales.
        Span<Rectangle> reserved = stackalloc Rectangle[3];
        foreach (var (w, h, ui) in new[] { (1280, 720, 1f), (1920, 1080, 1f), (1920, 1080, 1.5f), (2560, 1440, 1.25f), (800, 600, 1f) })
        {
            Danger3D.Reserved(w, h, ui, reserved);
            for (int a = 0; a < 360; a += 3)
            {
                var d = new Vector2(MathF.Cos(MathHelper.ToRadians(a)), MathF.Sin(MathHelper.ToRadians(a)));
                Vector2 p = Danger3D.Place(d, w, h, ui, 40f);
                var box = new Rectangle((int)p.X - 40, (int)p.Y - 40, 80, 80);
                foreach (Rectangle r in reserved)
                    Require(!r.Intersects(box), $"arrow at {a} deg covers {r} on {w}x{h} x{ui}");
                // The control hints: right-aligned, one text row above the status line, never UI-scaled.
                var hints = new Rectangle(Math.Max(12, w - 900), h - 68, Math.Min(900, w - 24), 32);
                Require(!hints.Intersects(box), $"arrow at {a} deg covers the control hints on {w}x{h} x{ui}");
                Require(p.X > 0 && p.Y > 0 && p.X < w && p.Y < h, $"arrow off screen at {a} deg on {w}x{h}");
                // It still points the right way from the centre.
                Require(Vector2.Dot(p - new Vector2(w, h) * 0.5f, d) > 0, $"arrow at {a} deg crossed the centre");
            }
        }

        // Which mobs get an arrow. The home layer is 10 tiles ahead of the eye.
        Camera(Ahead);
        Mob(0, Eye);
        Frames(30);
        Require(Shown() == 0, "a mob in view has an arrow");
        Camera(-Ahead); // turn around: the same mob, four layers off, is now behind
        Frames(10);
        var arrow = Only();
        Require(arrow.Behind && arrow.Direction.Y > 0.97f && arrow.Alpha == 1f, $"mob behind: {arrow.Direction} {arrow.Alpha}");
        Main.npc[0].active = false;
        Frames(5);
        Require(Only().Alpha is > 0f and < 1f, "arrow does not fade out");
        Frames(40);
        Require(Shown() == 0, "arrow never disappears");

        Camera(Ahead);
        NPC mob = Mob(0, Eye + new Vector3(-30, 0, -10));
        Frames(30);
        Require(Shown() == 0, "a far mob standing still has an arrow");
        for (int i = 0; i < 30; i++) // 24 tiles/s toward the player, ending still outside the view
        {
            mob.position.X += 0.4f * 16f;
            Danger3D.Update(Dt);
        }
        Require(Only().Direction.X < -0.6f, "closing mob has no arrow on its side");
        mob.active = false;
        Frames(60);

        Mob(0, Eye + new Vector3(-8, 0, 0)).friendly = true;
        Mob(1, Eye + new Vector3(8, 0, 0), NPCID.Bunny).damage = 0;
        Mob(2, Eye + new Vector3(0, 6, 0)).townNPC = true;
        Frames(30);
        Require(Shown() == 0, "friendly, harmless or town NPC has an arrow");

        Mob(0, Eye + new Vector3(-8, 0, 0));
        Mob(1, Eye + new Vector3(8, 0, 0));
        Mob(2, Eye + new Vector3(0, 6, 0));
        Mob(3, Eye + new Vector3(0, -6, 0));
        Mob(4, Eye + new Vector3(7, 6, 0));
        Mob(5, Eye + new Vector3(-8.2f, 0.3f, 0));
        Frames(60);
        Require(Shown() == Danger3D.Slots, $"six mobs show {Shown()} arrows");

        FirstPerson3D.ConfigOverride.DangerArrows = false;
        Frames(1);
        Require(Shown() == 0, "arrows with the switch off");
        FirstPerson3D.ConfigOverride.DangerArrows = true;
        Camera(Ahead, firstPerson: false);
        Frames(30);
        Require(Shown() == 0, "arrows outside first person");
        for (int i = 0; i < 6; i++) Main.npc[i].active = false;
        Camera(Ahead);
        Frames(60);

        Projectile shot = Main.projectile[0];
        shot.active = shot.hostile = true;
        shot.friendly = false;
        shot.damage = 20;
        shot.width = shot.height = 16;
        // Home layer, to the left of the eye, flying right at 10 px/tick.
        shot.Center = new Vector2((Eye.X - 15f) * 16f, -Eye.Y * 16f);
        shot.velocity = new Vector2(10f, 0f);
        Frames(10);
        Require(Only().Direction.X < -0.6f && Only().Key >= 1000, "incoming projectile has no arrow");
        shot.velocity = new Vector2(-10f, 0f);
        Frames(60);
        Require(Shown() == 0, "a projectile flying away keeps its arrow");
        shot.active = false;

        Danger3D.RegisterHit(Eye + new Vector3(0, 0, 7), 20, 200);
        Frames(1);
        Require(Danger3D.HitArrow.Alpha > 0.9f && Danger3D.HitArrow.Behind && Danger3D.HitArrow.Direction.Y > 0.97f, "no hit arrow from behind");
        Frames(70);
        Require(Danger3D.HitArrow.Alpha is > 0f and < 0.9f, "hit arrow does not fade");
        Frames(40);
        Require(Danger3D.HitArrow.Alpha == 0f, "hit arrow stays");
        Danger3D.RegisterHit(Eye + new Vector3(0, 0, -7), 20, 200);
        Frames(1);
        Require(Danger3D.HitArrow.Alpha == 0f, "hit arrow for a source in view");
        OffSliceShot(shot);
    }

    // Puts a projectile off the home layer, as Projectile3D has it after flying there.
    private static void Deep(Projectile p, float z, float vz)
    {
        var states = (Array)typeof(Projectile3D).GetField("States", Any).GetValue(null);
        object state = states.GetValue(p.whoAmI);
        state.GetType().GetField("Set").SetValue(state, true);
        state.GetType().GetField("Z").SetValue(state, z);
        state.GetType().GetField("Vz").SetValue(state, vz);
        states.SetValue(state, p.whoAmI);
    }

    // A shot moving only in depth: 20 tiles behind, flying at the player at 30 tiles/s.
    private static void OffSliceShot(Projectile shot)
    {
        Frames(100);
        shot.active = true;
        shot.velocity = Vector2.Zero;
        shot.Center = new Vector2(Eye.X * 16f, -Eye.Y * 16f);
        Deep(shot, Eye.Z + 20f, -8f);
        Frames(60);
        var arrow = Only();
        Require(arrow.Behind && arrow.Direction.Y > 0.97f && arrow.Key >= 1000, $"shot coming along Z: {arrow.Direction}, behind {arrow.Behind}");
        Deep(shot, Eye.Z + 20f, 8f);
        Frames(60);
        Require(Shown() == 0, "a shot flying away along Z keeps its arrow");

        // Hit by it, through the game's own hook: the arrow points back the way it came.
        Deep(shot, Eye.Z, -8f);
        Player before = Main.player[Main.myPlayer];
        var local = before ?? new Player { active = true, whoAmI = Main.myPlayer };
        Main.player[Main.myPlayer] = local;
        var active = typeof(TerrariumSystem).GetProperty("Active3D", Any);
        object was = active.GetValue(null);
        try
        {
            active.SetValue(null, true);
            var hurt = new DangerPlayer();
            typeof(DangerPlayer).GetProperty("Entity", Any).SetValue(hurt, local);
            hurt.PostHurt(new Player.HurtInfo { DamageSource = PlayerDeathReason.ByProjectile(-1, 0), Damage = 20 });
        }
        finally
        {
            active.SetValue(null, was);
            Main.player[Main.myPlayer] = before;
        }
        shot.active = false;
        Frames(1);
        Require(Danger3D.HitArrow.Alpha > 0.9f && Danger3D.HitArrow.Behind, $"hit by a shot along Z: alpha {Danger3D.HitArrow.Alpha}");
    }

    // ---- speed view and jolts ----

    private static void Step(Player3D body, int frames = 1)
    {
        for (int i = 0; i < frames; i++) FirstPerson3D.Update(Dt, body, new Vector3(100f, -60f, 48.5f));
    }

    private static float LandingDip(float fallSpeed)
    {
        FirstPerson3D.Reset();
        var body = new Player3D { OnGround = false, Velocity = new(0, -fallSpeed, 0) };
        Step(body, 3);
        body.OnGround = true;
        body.Velocity = Vector3.Zero;
        float most = 0f;
        for (int i = 0; i < 30; i++)
        {
            Step(body);
            most = MathF.Max(most, FirstPerson3D.Dip);
        }
        Require(FirstPerson3D.Dip == 0f, "jolt never ends");
        return most;
    }

    private static void View()
    {
        var body = new Player3D { OnGround = true, Velocity = new(11.25f, 0, 0) };
        Step(body, 120);
        Require(FirstPerson3D.FieldOfView(75f) == 75f, "vanilla's run opens the view");
        body.Velocity = new(34f, 0, 0); // shield dash
        float last = 75f;
        for (int i = 0; i < 240; i++)
        {
            Step(body);
            float fov = FirstPerson3D.FieldOfView(75f);
            Require(fov >= last && fov - last < 1f && fov <= 75f + FirstPerson3D.MaxExtraFov, $"view jumps or passes its limit: {last} to {fov}");
            last = fov;
        }
        Require(last > 75f + FirstPerson3D.MaxExtraFov - 0.1f, $"dash opens the view only to {last}");
        Require(FirstPerson3D.FieldOfView(100f) <= FirstPerson3D.MaxFov && FirstPerson3D.FieldOfView(60f) > 60f, "limits at the setting's ends");
        body.Velocity = new(0, -37.5f, 0);
        body.OnGround = false;
        Step(body, 60);
        Require(FirstPerson3D.ExtraFov > 7f, "a long fall does not open the view");
        body.Velocity = Vector3.Zero;
        body.OnGround = true;
        Step(body, 300);
        Require(FirstPerson3D.ExtraFov < 0.05f, "view never settles back");
        FirstPerson3D.ConfigOverride.DynamicFieldOfView = false;
        body.Velocity = new(34f, 0, 0);
        Step(body, 60);
        Require(FirstPerson3D.FieldOfView(75f) == 75f, "view moves with the switch off");
        FirstPerson3D.ConfigOverride.DynamicFieldOfView = true;

        float hop = LandingDip(14f), drop = LandingDip(24f), fall = LandingDip(37.5f);
        Require(hop == 0f && drop > 0f && fall > drop && fall <= FirstPerson3D.MaxDip + 1e-4f, $"landing dips {hop} {drop} {fall}");

        float Roll(int damage, int side)
        {
            FirstPerson3D.Reset();
            FirstPerson3D.Hit(damage, 400, side);
            Step(new Player3D { OnGround = true }, 8);
            return FirstPerson3D.Roll;
        }
        float small = Roll(10, 1), big = Roll(100, 1);
        Require(MathF.Abs(big) > MathF.Abs(small) && MathF.Abs(big) <= FirstPerson3D.MaxRoll + 1e-6f && small != 0f, $"hit rolls {small} {big}");
        Require(MathF.Sign(Roll(100, -1)) == -MathF.Sign(big), "hit roll ignores the side");

        // The crosshair stays on the aimed point while shaken, and the shot ray is untouched.
        FirstPerson3D.Reset();
        FirstPerson3D.Hit(200, 400, 1);
        Step(new Player3D { OnGround = true }, 8);
        Require(FirstPerson3D.Dip > 0f, "no dip on a hit");
        Vector3 eye = new(100, -60, 48.5f), forward = Vector3.Normalize(new Vector3(0.4f, -0.3f, -0.8f));
        foreach (float reach in new[] { 2f, 6f, 20f })
        {
            Vector3 seen = Vector3.Transform(eye + forward * reach, FirstPerson3D.View(eye, forward, reach));
            Require(MathF.Abs(seen.X) < 1e-3f && MathF.Abs(seen.Y) < 1e-3f, $"aim at {reach} moves by {seen.X}, {seen.Y}");
        }

        FirstPerson3D.ConfigOverride.CameraJolts = false;
        Require(LandingDip(37.5f) == 0f && Roll(100, 1) == 0f, "jolts with the switch off");
        FirstPerson3D.ConfigOverride.CameraJolts = true;
    }

    // ---- the liquid at the eye ----

    private static void Liquids()
    {
        SyntheticWorld.Pool(100, 50, 110, 54, LiquidID.Water);
        SyntheticWorld.Pool(130, 50, 140, 54, LiquidID.Lava);
        SyntheticWorld.Pool(160, 50, 170, 54, LiquidID.Honey);
        World3D.Reset();
        var body = new Player3D { OnGround = true };
        void Look(float x, float y, int frames = 30)
        {
            for (int i = 0; i < frames; i++) FirstPerson3D.Update(Dt, body, new Vector3(x, y, World3D.HomeZ + 0.5f));
        }
        float start = 100f, end = 200f;
        Vector3 color = Vector3.One;
        Look(105f, -46f);
        FirstPerson3D.LiquidFog(ref start, ref end, ref color, false);
        Require(FirstPerson3D.Wet == 0f && end == 200f && color == Vector3.One, "fog changes in air");

        float Sight(float x, int type)
        {
            FirstPerson3D.Reset();
            Look(x, -52f);
            Require(FirstPerson3D.LiquidType == type && FirstPerson3D.Wet == 1f, $"eye in liquid {type} reads {FirstPerson3D.LiquidType}, wet {FirstPerson3D.Wet}");
            float s = 100f, e = 200f;
            Vector3 c = Vector3.One;
            FirstPerson3D.LiquidFog(ref s, ref e, ref c, false);
            Require(e < 60f && s < e, $"liquid {type} sight {s}..{e}");
            return e;
        }
        float water = Sight(105f, LiquidID.Water), lava = Sight(135f, LiquidID.Lava), honey = Sight(165f, LiquidID.Honey);
        Require(lava < honey && honey < water, $"sight water {water}, honey {honey}, lava {lava}");

        // Bobbing on the surface (y = -50) enters once and stays; leaving is quick.
        FirstPerson3D.Reset();
        Look(105f, -49.95f, 5);
        int changes = 0;
        bool under = false;
        for (int i = 0; i < 120; i++)
        {
            Look(105f, -50f + 0.06f * MathF.Sin(i * 0.5f), 1);
            if (FirstPerson3D.Submerged != under) changes++;
            under = FirstPerson3D.Submerged;
        }
        Require(changes == 1, $"surface flickers: {changes} changes");
        Look(105f, -49.6f, 1);
        Require(FirstPerson3D.Wet is > 0f and < 1f, "surfacing is a hard cut");
        Look(105f, -49.6f, 12);
        Require(FirstPerson3D.Wet == 0f, "surfacing is slow");
    }

    // ---- rain and snow ----

    private static void SetSnowTiles(int count)
    {
        if (Main.SceneMetrics == null) // the game builds it with the window
            typeof(Main).GetField("SceneMetrics", Any).SetValue(null, new SceneMetrics());
        typeof(SceneMetrics).GetProperty("SnowTileCount", Any).SetValue(Main.SceneMetrics, count);
    }

    // The ground is near y 108; a roof at row 90 covers x 60..72 over every layer.
    private static void Roof()
    {
        SyntheticWorld.Fill(60, 90, 72, 90, TileID.Stone);
        World3D.Reset();
        float z = World3D.HomeZ + 0.5f;
        var center = new Vector3(66f, -96f, z);
        Main.cloudAlpha = 1f;
        Main.windSpeedCurrent = 0.4f;
        SetSnowTiles(0);
        Weather3D.BeginColumns(center, 0f, 10000);
        Require(World3D.IsSolid(65, 90, (int)z), "no roof in the fixture");
        Require(!Weather3D.Exposed(new Vector3(65.5f, -95.5f, z)), "rain under a roof");
        Require(Weather3D.Exposed(new Vector3(65.5f, -85.5f, z)), "no rain above the roof");
        Require(Weather3D.Exposed(new Vector3(80.5f, -95.5f, z)), "no rain beside the roof");
        Require(!Weather3D.Exposed(new Vector3(80.5f, -200.5f, z)), "rain underground");

        // Real frames: every drop on screen has only open air above it.
        int visible = 0, sheltered = 0;
        for (int frame = 0; frame < 400; frame++)
        {
            Require(Weather3D.Update(Dt, center, false), "no weather in a storm");
            if (frame < 300) continue;
            for (int i = 0; i < Weather3D.RainCount; i++)
            {
                var drop = Weather3D.Rain[i];
                int x = (int)MathF.Floor(drop.Position.X), ty = (int)MathF.Floor(-drop.Position.Y), dz = (int)MathF.Floor(drop.Position.Z);
                bool covered = false;
                for (int row = Math.Max(0, ty - 80); row <= ty && !covered; row++)
                    covered = World3D.IsSolid(x, row, dz);
                if (drop.Visible)
                {
                    visible++;
                    Require(!covered, $"drop drawn under cover at {x},{ty},{dz}");
                }
                else if (covered) sheltered++;
            }
        }
        Require(visible > 1000 && sheltered > 1000, $"drops: {visible} drawn, {sheltered} sheltered");
        Require(!Weather3D.Update(Dt, center, true), "weather in a cave");

        Main.cloudAlpha = 0f;
        Require(!Weather3D.Update(Dt, center, false), "rain without clouds");
        Main.cloudAlpha = 0.5f;
        Weather3D.Update(Dt, center, false);
        int half = Weather3D.RainCount;
        Main.cloudAlpha = 1f;
        Weather3D.Update(Dt, center, false);
        Require(half > 0 && Math.Abs(Weather3D.RainCount - 2 * half) <= 1, $"intensity {half} at half, {Weather3D.RainCount} at full");
        Require(Weather3D.RainVelocity(0.4f).X > 0 && Weather3D.RainVelocity(-0.4f).X < 0, "wind");
        SetSnowTiles(SceneMetrics.SnowTileMax);
        Weather3D.Update(Dt, center, false);
        Require(Weather3D.SnowCount > 0 && Weather3D.RainCount == 0, $"snow biome: {Weather3D.SnowCount} flakes, {Weather3D.RainCount} drops");
        SetSnowTiles(0);
        Main.cloudAlpha = 0f;
    }

    // ---- sky events ----

    private static void Events()
    {
        Main.dayTime = true;
        Main.ColorOfTheSkies = Color.White;
        Color noon = Renderer3D.SurfaceDaylight();
        Require(Weather3D.LightTint() == Vector3.One && noon == Color.White, "a clear day is tinted");
        Main.eclipse = true;
        Main.eclipseLight = 1f;
        Color dark = Renderer3D.SurfaceDaylight();
        Require(dark.R > dark.G && dark.G > dark.B && dark.R < 200, $"eclipse daylight {dark}");
        Main.eclipse = false;
        Main.eclipseLight = 0f;
        Main.cloudAlpha = 1f;
        Require(Renderer3D.SurfaceDaylight().R < noon.R, "overcast does not darken");
        Main.cloudAlpha = 0f;
        Main.dayTime = false;
        Main.ColorOfTheSkies = new Color(40, 25, 25);
        Color night = Renderer3D.SurfaceDaylight();
        Main.bloodMoon = true;
        Color red = Renderer3D.SurfaceDaylight();
        Require(red.R > night.R && red.G < night.G && red.R > red.G, $"Blood Moon daylight {red} from {night}");
        double time = Main.time;
        Main.time = 16200.0;
        Require(Weather3D.MoonColor() == new Color(205, 55, 55), $"Blood Moon disc {Weather3D.MoonColor()}");
        Main.time = time;
        Main.bloodMoon = false;
        Require(Weather3D.MoonColor() == Color.White, "moon stays red");
        Main.dayTime = true;
        Main.ColorOfTheSkies = Color.White;
        ViewSky();
    }

    // The 3D sky by day, from what vanilla leaves of it in a full storm, half a storm and an eclipse.
    private static void ViewSky()
    {
        Require(Weather3D.ViewSky(Color.White) == Color.White, "a clear day sky changes");
        var storm = new Color(25, 25, 25);
        Main.cloudAlpha = 1f;
        Color full = Weather3D.ViewSky(storm);
        Require(full.R is > 100 and < 160, $"full storm sky {full}");
        Main.dayTime = false;
        Require(Weather3D.ViewSky(storm) == storm, "a storm at night changes");
        Main.dayTime = true;
        SetSnowTiles(SceneMetrics.SnowTileMax);
        Require(Weather3D.ViewSky(storm) == storm, "a snow storm changes");
        SetSnowTiles(0);
        Main.cloudAlpha = 0.5f;
        Require(Weather3D.ViewSky(new Color(140, 140, 140)).R > full.R, "half a storm is not lighter than a full one");
        Main.cloudAlpha = 0f;
        Main.eclipseLight = 1f;
        Color eclipse = Weather3D.ViewSky(new Color(20, 10, 0));
        Require(eclipse.R is >= 100 and < 130 && eclipse.R > eclipse.G && eclipse.G > eclipse.B, $"eclipse sky {eclipse}");
        Main.eclipseLight = 0f;
    }

    // ---- cost ----

    // Main-thread cost of everything added, per frame, in a storm with mobs around. GPU time excluded.
    private static void Cost()
    {
        SyntheticWorld.Build();
        World3D.Reset();
        Reset();
        Main.cloudAlpha = 1f;
        Main.windSpeedCurrent = 0.4f;
        for (int i = 0; i < 40; i++)
            Mob(i, new Vector3(220f + i, -100f, 58.5f));
        var body = new Player3D { OnGround = true, Velocity = new(14f, 0, 0) };
        const int frames = 1200;
        var times = new double[frames];
        long allocated = 0;
        double worstColumns = 0;
        for (int frame = -600; frame < frames; frame++)
        {
            var eye = new Vector3(220f + (frame + 600) * 0.004f, -100f, 48.5f);
            body.Position = eye - Vector3.UnitY * 2.1f;
            long before = GC.GetAllocatedBytesForCurrentThread(), clock = Stopwatch.GetTimestamp();
            FirstPerson3D.Update(Dt, body, eye);
            Danger3D.SetCamera(eye, Ahead, 75f, Aspect, body.Velocity, true);
            Danger3D.Update(Dt);
            Renderer3D.SurfaceDaylight();
            Weather3D.Update(Dt, eye, false);
            Weather3D.BuildRain(eye, 180, 40, 0, Color.White);
            Weather3D.BuildSnow(eye, 1000, 3000, Color.White);
            double ms = (Stopwatch.GetTimestamp() - clock) * 1000.0 / Stopwatch.Frequency;
            if (frame >= 0)
            {
                times[frame] = ms;
                allocated += GC.GetAllocatedBytesForCurrentThread() - before;
            }
            worstColumns = Math.Max(worstColumns, ms);
        }
        Array.Sort(times);
        Console.WriteLine($"  first-person storm, {Weather3D.RainCount} drops, 40 mobs: median {times[frames / 2]:F3} ms, "
            + $"p95 {times[frames * 95 / 100]:F3}, p99 {times[frames * 99 / 100]:F3}, worst incl. warmup {worstColumns:F3}; "
            + $"{allocated / (double)frames:F0} bytes allocated per frame");
        foreach (NPC n in Main.npc) n.active = false;
        Main.cloudAlpha = 0f;
    }
}
