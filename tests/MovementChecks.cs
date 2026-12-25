using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.ID;

namespace Terrarium3D.Tests;

public static class MovementChecks
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
    private static readonly List<object> hooks = new();

    // What the real Player.Update needs on top of Headless.Init.
    private static void InitVanillaPlayer()
    {
        if (hooks.Count > 0)
            return;
        Type Get(string name) => typeof(Main).Assembly.GetType(name);
        Get("Terraria.ModLoader.ExtraJumpLoader").GetMethod("ResizeArrays", Any).Invoke(null, null);
        Get("Terraria.Initializers.WingStatsInitializer").GetMethod("Load", Any).Invoke(null, null);
        Terraria.GameContent.Creative.CreativePowerManager.Initialize();
        foreach (string name in new[] { "UpdateBiomes", "UpdateDyes", "ItemCheck_ManageRightClickFeatures" })
            hooks.Add(new Hook(typeof(Player).GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic), new Action<Action<Player>, Player>((_, _) => { })));
        hooks.Add(new Hook(typeof(Collision).GetMethod("SwitchTiles", new[] { typeof(Entity), typeof(Vector2), typeof(int), typeof(int), typeof(Vector2), typeof(int) }),
            new Func<Func<Entity, Vector2, int, int, Vector2, int, bool>, Entity, Vector2, int, int, Vector2, int, bool>((_, _, _, _, _, _, _) => false)));
        hooks.Add(new Hook(typeof(Player).GetMethod("ItemCheckWrapped", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic),
            new Action<Action<Player, int>, Player, int>((_, _, _) => { })));
        hooks.Add(new Hook(typeof(Main).Assembly.GetType("Terraria.ModLoader.TileLoader").GetMethod("FloorVisuals", Any),
            new Action<Action<int, Player>, int, Player>((_, _, _) => { })));
        for (int k = 0; k < Main.projectile.Length; k++) Main.projectile[k] ??= new Projectile { whoAmI = k };
        for (int k = 0; k < Main.npc.Length; k++) Main.npc[k] ??= new NPC { whoAmI = k };
        for (int k = 0; k < Main.item.Length; k++) Main.item[k] ??= new Item();
        for (int k = 0; k < Main.dust.Length; k++) Main.dust[k] ??= new Dust();
        for (int k = 0; k < Main.gore.Length; k++) Main.gore[k] ??= new Gore();
        for (int k = 0; k < Main.combatText.Length; k++) Main.combatText[k] ??= new CombatText();
        Main.SceneMetrics ??= new SceneMetrics();
    }

    // The real Terraria.Player.Update is the reference: both players hold the same keys from a flat
    // floor, and every number is read off their displacement per tick (px, vanilla signs: +y down).
    private const int FloorY = 150;

    internal static Player NewPlayer(params int[] accessories)
    {
        var p = new Player { whoAmI = 0, active = true };
        for (int i = 0; i < accessories.Length; i++)
            p.armor[3 + i].SetDefaults(accessories[i]);
        return p;
    }

    internal static void Tick(Player p, bool jump, bool right)
    {
        Main.player[0] = p;
        double surface = Main.worldSurface;
        Main.worldSurface = 12; // the synthetic world is so small that its sky would have low gravity
        p.immune = true;
        p.immuneTime = 1000;
        p.statLife = 500;
        p.fallStart = p.fallStart2 = (int)(p.position.Y / 16f);
        p.controlJump = jump;
        p.controlRight = right;
        p.Update(0);
        Main.worldSurface = surface;
    }

    // A magic mirror (Player.Spawn) and a teleporter (Player.Teleport), used far off in depth and
    // high up, through the sync that follows every tick.
    public static void TeleportsCarryTheBody()
    {
        Flat();
        // Spawning flashes the window's icon and refreshes the lights: there is no window here.
        // Before the mod's hooks, which would compile these calls inline.
        foreach (var (type, name) in new[] { (typeof(Main), "NotifyOfEvent"), (typeof(Lighting), "Clear"), (typeof(Player), "ForceUpdateBiomes") })
            hooks.Add(new ILHook(type.GetMethod(name, Any | System.Reflection.BindingFlags.Instance), il => { il.Body.Instructions.Clear(); il.IL.Emit(Mono.Cecil.Cil.OpCodes.Ret); }));
        var hooksOf = typeof(TerrariumSystem).Assembly.GetType("Terrarium3D.Teleport3D");
        if (hooksOf != null) ((Terraria.ModLoader.ModSystem)Activator.CreateInstance(hooksOf)).Load();
        var active = typeof(TerrariumSystem).GetProperty("Active3D", Any);
        int me = Main.myPlayer, spawnX = Main.spawnTileX, spawnY = Main.spawnTileY;
        bool menu = Main.gameMenu;
        Player3D body = TerrariumSystem.Player;
        try
        {
            active.SetValue(null, true);
            Main.gameMenu = false;
            Player p = Main.player[0] = NewPlayer();
            Main.myPlayer = 0;
            p.statLife = p.statLifeMax = p.statLifeMax2 = 500;
            (Main.spawnTileX, Main.spawnTileY) = (300, FloorY);
            foreach (string way in new[] { "mirror", "teleporter" })
            {
                body.Position = new Vector3(100.5f, -FloorY + 90f, World3D.HomeZ + 20.5f);
                body.Yaw = 1f;
                body.SyncToTerraria(p);
                for (int i = 0; i < 10; i++) body.Update(1f / 60f, 0f, 0f, false, false); // falling
                body.SyncToTerraria(p);
                if (way == "mirror") p.Spawn(PlayerSpawnContext.RecallFromItem);
                else p.Teleport(new Vector2(300 * 16, FloorY * 16 - p.height));
                for (int i = 0; i < 30; i++)
                {
                    body.Update(1f / 60f, 0f, 0f, false, false, false, p);
                    body.SyncToTerraria(p);
                }
                Checks.Assert(Math.Abs(body.Position.X - 300.5f) < 1.5f && Math.Abs(body.Position.Y + FloorY) < 0.1f && body.Position.Z == World3D.HomeZ + 0.5f,
                    $"{way}: the body is at {body.Position}");
                Checks.Assert(Math.Abs(p.Center.X / 16f - body.Position.X) < 0.01f && body.Yaw == 1f, $"{way}: Terraria's player or the view stayed behind");
                Checks.Assert(p.statLife == 500, $"{way}: landing cost {500 - p.statLife} life");
            }
        }
        finally
        {
            active.SetValue(null, false);
            Main.gameMenu = menu;
            (Main.myPlayer, Main.spawnTileX, Main.spawnTileY) = (me, spawnX, spawnY);
            World3D.Reset();
        }
    }

    // A cart over level track, a descent, level track and a climb never jumps where they join.
    public static void CartRampsJoin()
    {
        Flat();
        int[] steps = { 0, 0, 0, 0, 1, 1, 1, 1, 0, 0, 0, 0, -1, -1, -1, -1, 0, 0, 0, 0 };
        int y = FloorY - 10, x = 300;
        foreach (int step in steps)
            SyntheticWorld.Set(x++, y += step, TileID.MinecartTrack);
        World3D.Reset();
        Player3D body = TerrariumSystem.Player;
        foreach (float dt in new[] { 1f / 60f, 1f / 25f })
        {
            body.Position = new Vector3(300.5f, -(FloorY - 10) - 1f, World3D.HomeZ + 0.5f);
            body.Velocity = Vector3.Zero;
            Checks.Assert(Minecart3D.TryMountNear(body, body.Position, Vector3.UnitX), "no cart");
            while (body.Position.X < 318.5f)
            {
                Vector3 from = body.Position;
                Checks.Assert(Minecart3D.Update(dt, null, body, 1f, false, false), $"the cart left the track at {from}");
                float across = body.Position.X - from.X, rise = Math.Abs(body.Position.Y - from.Y);
                Checks.Assert(across > 0f && rise <= across + 0.001f, $"the rail jumps {rise} within {across} at {from}");
            }
            Minecart3D.Reset();
        }
    }

    internal static void Flat()
    {
        SyntheticWorld.Build();
        InitVanillaPlayer();
        Main.myPlayer = 1;
        Main.player[1] = new Player();
        SyntheticWorld.Fill(20, 0, 460, 200, TileID.Stone);
        for (int x = 20; x <= 460; x++)
            for (int y = 0; y < FloorY; y++)
            {
                SyntheticWorld.Clear(x, y);
                Main.tile[x, y].LiquidAmount = 0; // the synthetic pools would slow the fall
            }
        World3D.Reset();
    }

    private static List<Vector2> Vanilla(int[] gear, int ticks, Func<int, bool> jump, bool right = true)
    {
        var p = NewPlayer(gear);
        p.position = new Vector2(120 * 16, FloorY * 16 - Player.defaultHeight);
        for (int t = 0; t < 10; t++)
            Tick(p, false, false);
        var trace = new List<Vector2>();
        for (int t = 0; t < ticks; t++)
        {
            // Stay inside the cleared box, away from the floor and from low gravity.
            if (p.position.Y < 70 * 16) p.position.Y += 60 * 16;
            else if (p.position.Y > 130 * 16 && p.velocity.Y > 0f) p.position.Y -= 50 * 16;
            if (p.position.X > 320 * 16) p.position.X -= 200 * 16;
            Vector2 before = p.position;
            Tick(p, jump(t), right);
            trace.Add(p.position - before);
        }
        return trace;
    }

    // Player3D the way TerrariumSystem drives it: the vanilla player ticks first with the same keys,
    // standing still, and supplies the equipment stats.
    private static List<Vector2> Three(int[] gear, int ticks, Func<int, bool> jump, bool right = true, bool alongZ = false)
    {
        var local = NewPlayer(gear);
        var home = new Vector2(400 * 16, FloorY * 16 - Player.defaultHeight);
        float z = World3D.HomeZ + 0.5f;
        var p = new Player3D { Position = new Vector3(120f, -FloorY, z) };
        var trace = new List<Vector2>();
        for (int t = -10; t < ticks; t++)
        {
            bool j = t >= 0 && jump(t);
            float move = t >= 0 && right ? 1f : 0f;
            local.position = home;
            Tick(local, j, move > 0f);
            local.velocity = Vector2.Zero;
            if (p.Position.Y > -70f) p.Position.Y -= 60f;
            else if (p.Position.Y < -130f && p.Velocity.Y < 0f) p.Position.Y += 50f;
            if (p.Position.X > 320f) p.Position.X -= 200f;
            p.Position.Z = z;
            Vector3 before = p.Position;
            p.UpdateDiorama(1f / 60f, alongZ ? 0f : move, alongZ ? -move : 0f, j, false, false, local);
            if (t >= 0)
                trace.Add(new Vector2(alongZ ? MathF.Abs(p.Velocity.Z) / 60f : p.Position.X - before.X,
                    before.Y - p.Position.Y) * (alongZ ? new Vector2(16f, 16f) : new Vector2(16f, 16f)));
        }
        return trace;
    }

    private record Flight(int ClimbTicks, float Height, float ClimbSpeed, float Glide, float AirSpeed);

    private const float TilesPerSecond = 60f / 16f; // per px/tick

    // Holding jump for 'ticks'; the glide is the steady fall speed at the end.
    private static Flight Measure(List<Vector2> trace)
    {
        float y = 0f, top = 0f, climb = 0f, air = 0f;
        int apex = 0;
        for (int t = 0; t < trace.Count; t++)
        {
            y -= trace[t].Y;
            climb = MathF.Max(climb, -trace[t].Y);
            air = MathF.Max(air, trace[t].X);
            if (y > top) { top = y; apex = t + 1; }
        }
        float glide = 0f;
        for (int t = trace.Count - 30; t < trace.Count; t++)
            glide += trace[t].Y / 30f;
        return new Flight(apex, top / 16f, climb * TilesPerSecond, glide * TilesPerSecond, air * TilesPerSecond);
    }

    private static (float Top, int Ticks) Run(List<Vector2> trace)
    {
        float top = 0f;
        for (int t = trace.Count - 30; t < trace.Count; t++)
            top += trace[t].X / 30f;
        return (top * TilesPerSecond, trace.FindIndex(v => v.X >= top * 0.95f));
    }

    private static readonly (string Name, int[] Gear, int Ticks)[] Loadouts =
    {
        ("Solar Wings", new[] { (int)ItemID.WingsSolar }, 700),
        ("Solar + Terraspark", new[] { (int)ItemID.WingsSolar, ItemID.TerrasparkBoots }, 700),
        ("Angel Wings", new[] { (int)ItemID.AngelWings }, 500),
        ("Angel + Terraspark", new[] { (int)ItemID.AngelWings, ItemID.TerrasparkBoots }, 500),
        ("Fishron Wings", new[] { (int)ItemID.FishronWings }, 700),
        ("Terraspark only", new[] { (int)ItemID.TerrasparkBoots }, 400),
    };

    private static void Close(float expected, float actual, float tolerance, string what)
        => Checks.Assert(MathF.Abs(expected - actual) <= tolerance, $"{what}: vanilla {expected:0.##}, 3D {actual:0.##}");

    public static void FlightMatchesVanilla()
    {
        Flat();
        foreach (var (name, gear, ticks) in Loadouts)
        {
            Flight v = Measure(Vanilla(gear, ticks, _ => true)), n = Measure(Three(gear, ticks, _ => true));
            Console.WriteLine($"  {name}\n    vanilla {v}\n    3D      {n}");
            Close(v.ClimbTicks, n.ClimbTicks, 3, name + " climb ticks");
            Close(v.Height, n.Height, v.Height * 0.03f + 0.3f, name + " height");
            Close(v.ClimbSpeed, n.ClimbSpeed, v.ClimbSpeed * 0.02f, name + " climb speed");
            Close(v.Glide, n.Glide, MathF.Abs(v.Glide) * 0.03f + 0.1f, name + " glide");
            Close(v.AirSpeed, n.AirSpeed, v.AirSpeed * 0.03f, name + " air speed");
        }
        // Extra jumps: press, release, press again in the air.
        foreach (var gear in new[] { new[] { (int)ItemID.WingsSolar, ItemID.CloudinaBottle },
            new[] { (int)ItemID.AngelWings, ItemID.SandstorminaBottle },
            new[] { (int)ItemID.TerrasparkBoots, ItemID.BlizzardinaBottle } })
        {
            Func<int, bool> twice = t => t < 40 || t >= 60;
            Flight v = Measure(Vanilla(gear, 500, twice)), n = Measure(Three(gear, 500, twice));
            Console.WriteLine($"  items {string.Join("+", gear)} double jump\n    vanilla {v}\n    3D      {n}");
            Close(v.ClimbTicks, n.ClimbTicks, 3, "double jump climb ticks");
            Close(v.Height, n.Height, v.Height * 0.03f + 0.5f, "double jump height");
        }
        var insignia = new[] { (int)ItemID.WingsSolar, ItemID.EmpressFlightBooster };
        var forever = Three(insignia, 900, _ => true);
        Checks.Assert(forever[^1].Y < -10f, $"Soaring Insignia stopped climbing: {forever[^1].Y}");
    }

    public static void BootsMatchVanilla()
    {
        Flat();
        foreach (int boots in new[] { ItemID.HermesBoots, ItemID.LightningBoots, ItemID.TerrasparkBoots })
        {
            var gear = new[] { boots };
            var v = Run(Vanilla(gear, 400, _ => false));
            var x = Run(Three(gear, 400, _ => false));
            var z = Run(Three(gear, 400, _ => false, alongZ: true));
            Console.WriteLine($"  item {boots}: vanilla {v.Top:0.##} t/s in {v.Ticks} ticks, 3D X {x.Top:0.##} in {x.Ticks}, 3D Z {z.Top:0.##} in {z.Ticks}");
            Close(v.Top, x.Top, v.Top * 0.02f, $"item {boots} top speed");
            Close(v.Ticks, x.Ticks, 4, $"item {boots} ticks to top speed");
            Close(x.Top, z.Top, x.Top * 0.01f, $"item {boots} Z top speed");
        }
        var walk = Run(Three(Array.Empty<int>(), 60, _ => false));
        Close(9f, walk.Top, 0.05f, "walk without boots");
    }

    // Water Walking Boots and Lava Waders off the middle layer: fall on a pool, walk on it,
    // drop through it with down.
    public static void WaterWalking()
    {
        const int Drop = 20;
        float z = World3D.HomeZ + 4.5f;
        Vector3 Cross(int item, int liquid, bool down)
        {
            Flat();
            SyntheticWorld.Pool(150, FloorY - 4, 200, FloorY - 1, liquid);
            World3D.Reset();
            Liquid3D.Reset();
            var local = item == 0 ? NewPlayer() : NewPlayer(item);
            local.position = new Vector2(400 * 16, FloorY * 16 - Player.defaultHeight);
            Tick(local, false, false);
            var p = new Player3D { Position = new Vector3(160f, -FloorY + 4 + Drop, z) };
            for (int t = 0; t < 240; t++)
                p.UpdateDiorama(1f / 60f, t < 150 ? 0f : 1f, 0f, false, false, down, local);
            return p.Position;
        }
        float surface = -FloorY + 4;
        foreach (var (name, item, liquid, down, floats) in new[]
        {
            ("boots on water", (int)ItemID.WaterWalkingBoots, (int)LiquidID.Water, false, true),
            ("boots on honey", ItemID.WaterWalkingBoots, LiquidID.Honey, false, true),
            ("boots on lava", ItemID.WaterWalkingBoots, LiquidID.Lava, false, false),
            ("waders on lava", ItemID.LavaWaders, LiquidID.Lava, false, true),
            ("boots holding down", ItemID.WaterWalkingBoots, LiquidID.Water, true, false),
            ("no boots", 0, LiquidID.Water, false, false),
        })
        {
            Vector3 end = Cross(item, liquid, down);
            Console.WriteLine($"  {name}: {end.Y - surface:F2} from the surface, walked {end.X - 160f:F1}");
            Checks.Assert(floats ? end.Y == surface : end.Y < surface - 3f, $"{name}: feet at {end.Y}, surface {surface}");
            Checks.Assert(end.X > 165f, $"{name}: did not walk ({end.X})");
        }
    }

    public static void FastMovementCollides()
    {
        Flat();
        var local = NewPlayer(ItemID.WingsSolar, ItemID.TerrasparkBoots);
        local.position = new Vector2(400 * 16, FloorY * 16 - Player.defaultHeight);
        Tick(local, false, false);
        local.velocity = Vector2.Zero;
        float z = World3D.HomeZ + 0.5f;

        // One-block walls and ceilings at speeds well above the top ones.
        SyntheticWorld.Fill(200, 130, 200, FloorY - 1, TileID.Stone);
        SyntheticWorld.Fill(230, 100, 260, 100, TileID.Stone);
        // Four one-block steps, two tiles apart.
        for (int i = 0; i < 4; i++)
            SyntheticWorld.Fill(300 + i * 2, FloorY - 1 - i, 340, FloorY - 1 - i, TileID.Stone);
        World3D.Reset();

        var p = new Player3D { Position = new Vector3(150f, -FloorY, z) };
        for (int t = 0; t < 240; t++)
            p.UpdateDiorama(0.05f, 1f, 0f, false, false, false, local);
        Checks.Assert(p.Position.X < 200f, $"ran through a one-block wall: x={p.Position.X}");

        p = new Player3D { Position = new Vector3(245f, -FloorY, z) };
        for (int t = 0; t < 120; t++)
        {
            p.UpdateDiorama(0.05f, 0f, 0f, true, false, false, local);
            Checks.Assert(p.Position.Y + Player3D.Height <= -100.99f, $"flew through a one-block ceiling: y={p.Position.Y}");
        }

        p = new Player3D { Position = new Vector3(250f, -FloorY, z) };
        for (int t = 0; t < 400 && p.Position.X < 320f; t++)
            p.UpdateDiorama(1f / 60f, 1f, 0f, false, false, false, local);
        Checks.Assert(p.Position.X >= 320f && p.Position.Y > -FloorY + 3.5f, $"failed a step-up at speed: {p.Position}");
    }

    public static void FrameRateIndependent()
    {
        Flat();
        var local = NewPlayer(ItemID.WingsSolar, ItemID.TerrasparkBoots);
        local.position = new Vector2(400 * 16, FloorY * 16 - Player.defaultHeight);
        Tick(local, false, false);
        local.velocity = Vector2.Zero;
        Vector3 At(int fps)
        {
            var p = new Player3D { Position = new Vector3(150f, -FloorY, World3D.HomeZ + 0.5f) };
            for (int i = 0; i < fps * 2; i++)
                p.UpdateDiorama(1f / fps, 1f, 0f, true, false, false, local);
            return p.Position;
        }
        Vector3 reference = At(60);
        foreach (int fps in new[] { 30, 75, 144, 240 })
            Checks.Assert(Vector3.Distance(reference, At(fps)) < 1.2f, $"{fps} fps: {At(fps)} vs 60 fps {reference}");
    }
}
