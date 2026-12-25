using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.ID;

namespace Terrarium3D.Tests;

public static class GrappleChecks
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private const int FloorY = 150; // MovementChecks.Flat
    private static bool done;
    private static readonly List<Hook> hooks = new();

    private static Player3D Body => TerrariumSystem.Player;
    private static int Outer => World3D.HomeZ + 20;

    private static T Private<T>(string name) where T : Delegate
        => typeof(MovementChecks).GetMethod(name, Any).CreateDelegate<T>();

    private static void Mode(bool threeD)
        => typeof(TerrariumSystem).GetProperty("Active3D", Any).SetValue(null, threeD);

    private static void Setup()
    {
        Private<Action>("Flat")();
        Main.gameMenu = false;
        Main.myPlayer = 0;
        Mode(true);
        Clear();
        if (done)
            return;
        done = true;
        Main.netMode = 2; // a server skips the textures
        Mount.Initialize();
        Main.netMode = 0;
        // No mods are loaded: vanilla walks empty hook lists.
        foreach (string loader in new[] { "TileLoader", "BuffLoader" })
        foreach (FieldInfo field in typeof(Main).Assembly.GetType("Terraria.ModLoader." + loader).GetFields(Any))
            if (field.Name.StartsWith("Hook") && field.FieldType.IsArray && field.GetValue(null) == null)
                field.SetValue(null, Array.CreateInstance(field.FieldType.GetElementType(), 0));
        var probe = new Projectile();
        for (int type = 1; type < ProjectileID.Count; type++)
        {
            probe.SetDefaults(type);
            Main.projHook[type] = probe.aiStyle == ProjAIStyleID.Hook;
            Main.projFrames[type] = Math.Max(1, Main.projFrames[type]);
        }
        typeof(Grapple3D).GetMethod("InstallHooks", Any).Invoke(null, null);
        hooks.Add(new Hook(typeof(Lighting).GetMethod("AddLight", new[] { typeof(Vector2), typeof(Vector3) }),
            new Action<Action<Vector2, Vector3>, Vector2, Vector3>((_, _, _) => { })));
        hooks.Add(new Hook(typeof(Lighting).GetMethod("AddLight", new[] { typeof(int), typeof(int), typeof(float), typeof(float), typeof(float) }),
            new Action<Action<int, int, float, float, float>, int, int, float, float, float>((_, _, _, _, _, _) => { })));
        // The real KillTile effects want dust; a hook only asks for them.
        hooks.Add(new Hook(typeof(Terraria.GameContent.Drawing.ParticleOrchestrator).GetMethod("SpawnParticlesDirect", Any),
            new Action<Action<Terraria.GameContent.Drawing.ParticleOrchestraType, Terraria.GameContent.Drawing.ParticleOrchestraSettings>,
                Terraria.GameContent.Drawing.ParticleOrchestraType, Terraria.GameContent.Drawing.ParticleOrchestraSettings>((_, _, _) => { })));
    }

    private static void Clear()
    {
        for (int i = 0; i < Main.maxProjectiles; i++)
            if (Main.projectile[i] != null)
                Main.projectile[i].active = false;
        Grapple3D.Reset();
    }

    private static Player Local(int hook)
    {
        var p = new Player { whoAmI = 0, active = true };
        Main.player[0] = p;
        // Static, set by each Player.Update: an earlier check's mount may linger in them.
        (Player.jumpHeight, Player.jumpSpeed) = (15, 5.01f);
        p.miscEquips[4].SetDefaults(hook);
        return p;
    }

    private static void TickHooks()
    {
        for (int i = 0; i < Main.maxProjectiles; i++)
            if (Main.projectile[i].active)
                Main.projectile[i].Update(i);
    }

    private static List<Projectile> Out() => Main.projectile.Take(Main.maxProjectiles).Where(p => p.active).ToList();
    private static int Attached() => Out().Count(p => p.ai[0] == 2f);

    // ---- vanilla, in 2D: the game's own QuickGrapple, hook AI and GrappleMovement ----

    private static Player VanillaAt(int hook, int x, int feetY)
    {
        Clear();
        Mode(false);
        var p = Local(hook);
        p.position = new Vector2(x * 16, feetY * 16 - p.height);
        p.RemoveAllGrapplingHooks();
        return p;
    }

    private static void VanillaFire(Player p, Vector2 at)
    {
        Main.screenPosition = Vector2.Zero;
        (Main.mouseX, Main.mouseY) = ((int)at.X, (int)at.Y);
        p.QuickGrapple();
    }

    private static void VanillaTick(Player p, bool jump, bool move)
    {
        p.grapCount = 0;
        p.grappling[0] = -1;
        TickHooks();
        p.controlJump = jump;
        if (!move || p.grapCount == 0)
            return;
        p.GrappleMovement();
        p.position += Collision.TileCollision(p.position, p.velocity, p.width, p.height, true, true);
    }

    // ---- the same in 3D ----

    private static Player ThreeAt(int hook, float x, int feetY, int z)
    {
        Clear();
        Mode(true);
        var p = Local(hook);
        Body.SyncFromTerraria(p);
        Body.Position = new Vector3(x, -feetY, z + 0.5f);
        Body.Velocity = Vector3.Zero;
        Body.SyncToTerraria(p);
        return p;
    }

    private static void Look(Vector3 at)
    {
        Vector3 d = Vector3.Normalize(at - (Body.Position + Vector3.Up * Player3D.EyeHeight));
        Body.Yaw = MathF.Atan2(-d.X, -d.Z);
        Body.Pitch = MathF.Asin(d.Y);
    }

    private static void Tick(Player p, bool jump = false, bool move = true)
    {
        TickHooks();
        if (move)
            MoveBody(p, jump);
    }

    private static void MoveBody(Player p, bool jump = false)
    {
        Body.Update(1f / 60f, 0f, 0f, jump, false, false, p);
        Body.SyncToTerraria(p);
    }

    // Every voxel the body overlaps must be passable.
    private static bool Inside()
    {
        Vector3 at = Body.Position;
        const float r = Player3D.HalfWidth - 0.001f;
        for (int x = (int)MathF.Floor(at.X - r); x <= (int)MathF.Floor(at.X + r); x++)
        for (int y = (int)MathF.Floor(at.Y + 0.001f); y <= (int)MathF.Floor(at.Y + Player3D.Height - 0.002f); y++)
        for (int z = (int)MathF.Floor(at.Z - r); z <= (int)MathF.Floor(at.Z + r); z++)
            if (World3D.IsSolid(x, -y - 1, z))
                return true;
        return false;
    }

    private static void Block(int x, int y, int z, int type = TileID.Stone)
    {
        World3D.PlaceBlock(x, y, z, type);
        Checks.Assert(World3D.TryGetTileType(x, y, z, out _) || World3D.TryGetPlatformType(x, y, z, out _), $"no block at {x},{y},{z}");
    }

    private static void Ceiling(int y, int z, int type = TileID.Stone, int x0 = 108, int x1 = 133)
    {
        for (int x = x0; x <= x1; x++)
            for (int dz = -2; dz <= 2; dz++)
                Block(x, y, z + dz, type);
    }

    private static List<int> HookItems()
    {
        var items = new List<int>();
        var probe = new Item();
        for (int id = 1; id < ItemID.Count; id++)
        {
            // The familiar clothes copy the local player's look, which there is none of here.
            if (id is 269 or 270 or 271 or 5104 or 5105 or 5106 or 5136 or 5305)
                continue;
            probe.SetDefaults(id);
            if (probe.shoot > 0 && Main.projHook[probe.shoot])
                items.Add(id);
        }
        return items;
    }

    public static void Run()
    {
        Setup();
        List<int> items = HookItems();
        Checks.Assert(items.Count >= 20, $"only {items.Count} vanilla hook items found");
        Console.WriteLine($"  {items.Count} vanilla hook items, each against the game's own 2D code:");
        foreach (int item in items)
            Compare(item);
        OffHome();
        JumpRelease();
        Specials();
        CleanStops();
        Gear();
        Keys();
        Clear(); // a hook still attached would hold the player in the checks after this one
    }

    // Range, launch and retract speed, pull speed, hang point and how many hooks stay attached.
    private static void Compare(int item)
    {
        string name = $"item {item} (projectile {ContentName(item)})";

        (float Far, float First, int Ticks) Flight(bool threeD)
        {
            Setup();
            Player p;
            if (threeD)
            {
                p = ThreeAt(item, 120.625f, 100, Outer);
                Look(new Vector3(300f, -100f + Player3D.Height * 0.5f, Outer + 0.5f));
                p.QuickGrapple();
            }
            else
            {
                p = VanillaAt(item, 120, 100);
                VanillaFire(p, p.Center + new Vector2(2000f, 0f));
            }
            Checks.Assert(Out().Count == 1, $"{name}: {(threeD ? "3D" : "vanilla")} fired {Out().Count} hooks");
            Projectile hook = Out()[0];
            float Distance() => threeD ? Vector3.Distance(Grapple3D.Center(Body), new Vector3(hook.Center.X / 16f, -hook.Center.Y / 16f, Outer + 0.5f)) * 16f
                : Vector2.Distance(p.MountedCenter, hook.Center);
            float far = 0f, first = 0f;
            int ticks = 0;
            for (; hook.active && ticks < 600; ticks++)
            {
                if (threeD) Tick(p, move: false); else VanillaTick(p, false, false);
                if (ticks == 0) first = Distance();
                if (hook.active) far = MathF.Max(far, Distance());
            }
            Checks.Assert(!hook.active, $"{name}: hook never came back");
            return (far, first, ticks);
        }

        var v = Flight(false);
        var n = Flight(true);
        Checks.Assert(MathF.Abs(v.First - n.First) <= 0.6f, $"{name}: launch speed vanilla {v.First:0.##} px, 3D {n.First:0.##}");
        Checks.Assert(MathF.Abs(v.Far - n.Far) <= 2f, $"{name}: range vanilla {v.Far:0.#} px, 3D {n.Far:0.#}");
        Checks.Assert(Math.Abs(v.Ticks - n.Ticks) <= 1, $"{name}: out and back vanilla {v.Ticks} ticks, 3D {n.Ticks}");

        // A ceiling 6 blocks above the head, in both worlds.
        const int Feet = 100, Roof = 91;
        (List<float> Rise, int Latch) Pull(bool threeD)
        {
            Setup();
            Player p;
            if (threeD)
            {
                Ceiling(Roof, Outer);
                p = ThreeAt(item, 120.625f, Feet, Outer);
                Body.Pitch = 1.5707f;
                p.QuickGrapple();
            }
            else
            {
                SyntheticWorld.Fill(108, Roof, 133, Roof, TileID.Stone);
                p = VanillaAt(item, 120, Feet);
                VanillaFire(p, p.Center + new Vector2(0f, -400f));
            }
            float Height() => threeD ? Grapple3D.Center(Body).Y * 16f : -p.Center.Y;
            int latch = -1;
            var rise = new List<float>();
            float start = Height();
            for (int t = 0; t < 120; t++)
            {
                // Like VanillaTick, the body only moves once a hook holds: no fall while it flies.
                if (threeD) { TickHooks(); if (Attached() > 0) MoveBody(p); } else VanillaTick(p, false, true);
                if (latch < 0 && Attached() > 0) latch = t;
                rise.Add(Height() - start);
                if (threeD)
                    Checks.Assert(!Inside(), $"{name}: pulled into a block at {Body.Position}");
            }
            Checks.Assert(latch >= 0, $"{name}: {(threeD ? "3D" : "vanilla")} never attached");
            return (rise, latch);
        }

        var vp = Pull(false);
        var np = Pull(true);
        Checks.Assert(Math.Abs(vp.Latch - np.Latch) <= 1, $"{name}: attached after vanilla {vp.Latch} ticks, 3D {np.Latch}");
        float Speed(List<float> rise) => Enumerable.Range(1, rise.Count - 1).Max(t => rise[t] - rise[t - 1]);
        // A teleporting hook covers the whole rise in one step, 2 px body difference included.
        float slack = ContentName(item) == ProjectileID.QueenSlimeHook ? 2.1f : 0.3f;
        Checks.Assert(MathF.Abs(Speed(vp.Rise) - Speed(np.Rise)) <= slack, $"{name}: pull speed vanilla {Speed(vp.Rise):0.##}, 3D {Speed(np.Rise):0.##}");
        // The bodies differ by 2 px in height, so the hang point may too.
        Checks.Assert(MathF.Abs(vp.Rise[^1] - np.Rise[^1]) <= 2.1f, $"{name}: hangs after rising vanilla {vp.Rise[^1]:0.#} px, 3D {np.Rise[^1]:0.#}");

        // Fire at ten spots in turn: how many stay attached.
        int Many(bool threeD)
        {
            Setup();
            Player p;
            if (threeD)
            {
                Ceiling(Roof, Outer);
                p = ThreeAt(item, 120.625f, Feet, Outer);
            }
            else
            {
                SyntheticWorld.Fill(108, Roof, 133, Roof, TileID.Stone);
                p = VanillaAt(item, 120, Feet);
            }
            for (int shot = 0; shot < 10; shot++)
            {
                float x = 111.5f + shot * 2;
                if (threeD)
                {
                    Look(new Vector3(x, -(Roof + 1), Outer + 0.5f));
                    p.QuickGrapple();
                }
                else
                    VanillaFire(p, new Vector2(x * 16f, (Roof + 1) * 16f));
                for (int t = 0; t < 90; t++)
                    if (threeD) Tick(p, move: false); else VanillaTick(p, false, false);
            }
            return Attached();
        }

        int hv = Many(false), hn = Many(true);
        Checks.Assert(hv == hn && hv > 0, $"{name}: hooks attached at once vanilla {hv}, 3D {hn}");
        Console.WriteLine($"    {name}: range {v.Far:0}/{n.Far:0} px, out-and-back {v.Ticks}/{n.Ticks} ticks, "
            + $"pull {Speed(vp.Rise):0.#}/{Speed(np.Rise):0.#} px/tick, hooks {hv}/{hn}");
    }

    private static int ContentName(int item)
    {
        var probe = new Item();
        probe.SetDefaults(item);
        return probe.shoot;
    }

    // Aim in all three axes at a block placed far off HomeZ, hang there, then mine it.
    private static void OffHome()
    {
        Setup();
        int z = World3D.HomeZ + 26;
        Block(130, 90, z);
        Player p = ThreeAt(ItemID.GrapplingHook, 122.5f, 100, World3D.HomeZ + 18);
        Vector3 start = Body.Position;
        Look(new Vector3(130.5f, -90.5f, z + 0.5f));
        p.QuickGrapple();
        int t = 0;
        for (; t < 60 && Attached() == 0; t++)
            Tick(p);
        var live = Grapple3D.Live;
        Checks.Assert(live.Count == 1 && live[0].Attached, "did not attach off HomeZ");
        Checks.Assert(live[0].Anchor == (130, 90, z), $"anchor {live[0].Anchor}, wanted (130, 90, {z})");
        for (t = 0; t < 120; t++)
        {
            Tick(p);
            Checks.Assert(!Inside(), $"inside a block at {Body.Position}");
        }
        float gap = Vector3.Distance(Grapple3D.Center(Body), new Vector3(130.5f, -90.5f, z + 0.5f));
        Checks.Assert(gap < 2.1f && Body.Position.Z - start.Z > 6f, $"not pulled in depth: {start} -> {Body.Position}, {gap:0.##} from the block");
        Vector3 hang = Body.Position;
        for (t = 0; t < 60; t++)
            Tick(p);
        Checks.Assert(Vector3.Distance(hang, Body.Position) < 0.05f, $"does not hang: {hang} -> {Body.Position}");

        Checks.Assert(World3D.MineBlock(130, 90, z), "could not mine the anchor");
        float y = Body.Position.Y;
        for (t = 0; t < 30; t++)
            Tick(p);
        Checks.Assert(Attached() == 0 && Body.Position.Y < y - 1f, $"still holding the mined block: {Body.Position.Y} vs {y}");
        for (t = 0; t < 120; t++)
            Tick(p);
        Checks.Assert(Out().Count == 0, "the hook did not come back");
        Console.WriteLine($"  off HomeZ (+26): pulled from z {start.Z:0.0} to {hang.Z:0.0}, hung {gap:0.##} blocks from the anchor, let go when it was mined");
    }

    private static void JumpRelease()
    {
        const int Feet = 110, Roof = 97;
        float Sustained(List<float> heights) => heights[8] - heights[0];

        // Vanilla: hang, press jump, let the real Player.Update carry the jump.
        Setup();
        SyntheticWorld.Fill(108, Roof, 133, Roof, TileID.Stone);
        Player v = VanillaAt(ItemID.GrapplingHook, 120, Feet);
        var tick = Private<Action<Player, bool, bool>>("Tick");
        VanillaFire(v, v.Center + new Vector2(0f, -400f));
        // Short of the ceiling: a second hook point would not leave room to jump.
        for (int t = 0; t < 120; t++)
            VanillaTick(v, false, true);
        VanillaTick(v, false, true);
        v.position.Y += 160f; // room above the head for the whole arc
        v.velocity = Vector2.Zero;
        var vanilla = new List<float> { -v.position.Y };
        v.grapCount = 1;
        v.releaseJump = true;
        v.controlJump = true;
        v.velocity = Vector2.Zero;
        VanillaRelease(v);
        v.position += v.velocity;
        vanilla.Add(-v.position.Y);
        Main.myPlayer = 1;
        for (int t = 0; t < 30; t++)
        {
            tick(v, true, false);
            vanilla.Add(-v.position.Y);
        }
        Main.myPlayer = 0;

        // 3D: hang level with the anchor, so the pull is zero, as above.
        Setup();
        int z = Outer;
        Block(125, 100, z);
        Player p = ThreeAt(ItemID.GrapplingHook, 120.625f, Feet, z);
        Body.Position = new Vector3(120.625f, -100.5f - Player3D.Height * 0.5f, z + 0.5f);
        Look(new Vector3(125.5f, -100.5f, z + 0.5f));
        p.QuickGrapple();
        for (int i = 0; i < 120; i++)
            Tick(p, jump: i < 3); // the key held while attaching does not release
        Checks.Assert(Attached() == 1, "holding jump from before released the hook");
        for (int i = 0; i < 5; i++)
            Tick(p);
        var three = new List<float> { Body.Position.Y * 16f };
        for (int t = 0; t < 31; t++)
        {
            Tick(p, jump: true);
            three.Add(Body.Position.Y * 16f);
            Checks.Assert(!Inside(), "jumped into a block");
        }
        Checks.Assert(Out().Count == 0, "jump did not remove the hook");
        float Peak(List<float> heights) => heights.Max() - heights[0];
        Console.WriteLine($"  jump release: rises {Sustained(vanilla):0.#} px over 8 ticks in vanilla, {Sustained(three):0.#} in 3D; peak {Peak(vanilla):0.#} / {Peak(three):0.#} px");
        Checks.Assert(MathF.Abs(Peak(vanilla) - Peak(three)) <= 1f, $"release jump peak: vanilla {Peak(vanilla)}, 3D {Peak(three)}");
        Checks.Assert(MathF.Abs(Sustained(vanilla) - Sustained(three)) <= 1f, $"release jump: vanilla {Sustained(vanilla)}, 3D {Sustained(three)}");

        // Released mid-pull, the momentum carries on until landing.
        Setup();
        for (int x = 135; x <= 136; x++)
            for (int y = 92; y <= 93; y++)
                Block(x, y, z);
        p = ThreeAt(ItemID.GrapplingHook, 120.625f, 100, z);
        Look(new Vector3(135f, -92.5f, z + 0.5f));
        p.QuickGrapple();
        for (int i = 0; i < 60 && Attached() == 0; i++)
            Tick(p);
        for (int i = 0; i < 6; i++)
            Tick(p);
        Tick(p, jump: true);
        float speed = Body.Velocity.X;
        for (int i = 0; i < 6; i++)
            Tick(p);
        Checks.Assert(speed > 20f && Body.Velocity.X > speed * 0.6f, $"momentum lost on release: {speed} -> {Body.Velocity.X}");
    }

    private static void VanillaRelease(Player v)
    {
        // GrappleMovement with the hanging player's zero pull: the hook sits on the player's centre.
        foreach (Projectile p in Out())
        {
            p.Center = v.Center;
            v.grappling[0] = p.whoAmI;
            v.grapCount = 1;
        }
        v.GrappleMovement();
    }

    // Platforms, rails, actuated blocks, and leaving the mount or cart.
    private static void Specials()
    {
        Setup();
        int z = Outer;
        Ceiling(96, z, TileID.Platforms, 119, 122);
        Ceiling(91, z);
        Player p = ThreeAt(ItemID.GrapplingHook, 120.625f, 101, z);
        Body.Pitch = 1.5707f;
        p.QuickGrapple();
        for (int t = 0; t < 120; t++)
            Tick(p);
        var live = Grapple3D.Live;
        Checks.Assert(live.Count == 1 && live[0].Anchor.Y == 96, "did not catch the platform");
        Checks.Assert(MathF.Abs(Grapple3D.Center(Body).Y + 96.5f) < 0.1f, $"does not hang inside the platform: {Body.Position}");

        // A minecart track (not solid) on its own layer.
        Setup();
        SyntheticWorld.Set(128, 95, TileID.MinecartTrack);
        World3D.Reset();
        int rail = (int)MathF.Floor(World3D.GetPropZ(128, 95, TileID.MinecartTrack));
        p = ThreeAt(ItemID.GrapplingHook, 120.625f, 101, rail);
        Look(new Vector3(128.5f, -95.5f, rail + 0.5f));
        p.QuickGrapple();
        for (int t = 0; t < 40; t++)
            Tick(p);
        Checks.Assert(Attached() == 1, "did not catch the rail");

        // Actuated blocks hold nothing.
        Setup();
        SyntheticWorld.Fill(128, 95, 128, 95, TileID.Stone);
        Tile tile = Main.tile[128, 95];
        tile.IsActuated = true;
        World3D.Reset();
        p = ThreeAt(ItemID.GrapplingHook, 120.625f, 101, World3D.HomeZ);
        Look(new Vector3(128.5f, -95.5f, World3D.HomeZ + 0.5f));
        p.QuickGrapple();
        for (int t = 0; t < 90; t++)
            Tick(p, move: false);
        Checks.Assert(Attached() == 0 && Out().Count == 0, "caught an actuated block");
        Console.WriteLine("  catches platforms and minecart rails, refuses actuated blocks");

        // The vanilla mount is dismounted on firing.
        Setup();
        Block(120, 92, z);
        p = ThreeAt(ItemID.GrapplingHook, 120.625f, 101, z);
        p.mount.SetMount(MountID.Bunny, p);
        Checks.Assert(Mount3D.IsRiding, "no mount to begin with");
        Body.Pitch = 1.5707f;
        p.QuickGrapple();
        Checks.Assert(!p.mount.Active && Out().Count == 1, "mount not dismounted");

        // The 3D cart too, keeping its speed.
        Setup();
        SyntheticWorld.Fill(110, 101, 130, 101, TileID.MinecartTrack);
        World3D.Reset();
        p = ThreeAt(ItemID.GrapplingHook, 120.625f, 101, World3D.HomeZ);
        Checks.Assert(Minecart3D.TryMountNear(Body, Body.Position, Vector3.UnitX), "no cart");
        Body.Velocity = new Vector3(5f, 0f, 0f);
        Body.Pitch = 1.5707f;
        p.QuickGrapple();
        Checks.Assert(!Minecart3D.IsRiding && Out().Count == 1 && Body.Velocity.X == 5f, "cart not left");
        Minecart3D.Reset();
        Console.WriteLine("  dismounts the mount and the 3D cart");
    }

    private static Player Hanging()
    {
        Setup();
        Block(120, 92, Outer);
        Player p = ThreeAt(ItemID.GrapplingHook, 120.625f, 101, Outer);
        Body.Pitch = 1.5707f;
        p.QuickGrapple();
        for (int t = 0; t < 60; t++)
            Tick(p);
        Checks.Assert(Attached() == 1, "not hanging");
        return p;
    }

    // Death, teleport and leaving 3D end the hooks; 2D keeps vanilla behaviour.
    private static void CleanStops()
    {
        Player p = Hanging();
        p.dead = true;
        TickHooks();
        Checks.Assert(Out().Count == 0, "hook survived death");

        p = Hanging();
        Body.Position += new Vector3(30f, 0f, 0f);
        TickHooks();
        Checks.Assert(Out().Count == 0, "hook survived a 30-block jump of the player");

        p = Hanging();
        Body.Position.Z = World3D.HomeZ + 0.5f; // the [G] snap: 20 layers
        TickHooks();
        Checks.Assert(Out().Count == 0, "hook survived the layer snap");

        p = Hanging();
        Mode(false);
        TickHooks();
        Checks.Assert(Out().Count == 0 && p.grapCount == 0, "hook survived leaving 3D");
        Mode(true);

        // A hook thrown in 2D does not come along into 3D.
        p = VanillaAt(ItemID.GrapplingHook, 120, 101);
        VanillaFire(p, p.Center + new Vector2(400f, 0f));
        VanillaTick(p, false, false);
        Checks.Assert(Out().Count == 1 && Grapple3D.Live.Count == 0, "2D firing is not vanilla's");
        Mode(true);
        TickHooks();
        Checks.Assert(Out().Count == 0, "2D hook kept in 3D");
        Console.WriteLine("  death, teleport, layer snap and switching 2D/3D remove the hooks");
    }

    // Wings refill on the hook and the fall before it does not count.
    private static void Gear()
    {
        Player p = Hanging();
        p.wingsLogic = 1;
        p.wingTimeMax = 100;
        typeof(Player3D).GetField("_wingTime", Any).SetValue(Body, 3f);
        typeof(Player3D).GetField("_fallPeakY", Any).SetValue(Body, Body.Position.Y + 80f);
        Tick(p);
        Checks.Assert(Body.WingFuelFraction == 1f, $"wing time not refilled: {Body.WingFuelFraction}");
        Checks.Assert((float)typeof(Player3D).GetField("_fallPeakY", Any).GetValue(Body) == Body.Position.Y, "fall height not reset");
    }

    private static void Keys()
    {
        var toggle = new[] { "V" };
        Checks.Assert(Grapple3D.Clash(new[] { "E" }, toggle) == null, "vanilla's E reported as a clash");
        Checks.Assert(Grapple3D.Clash(new[] { "Mouse2" }, toggle)?.Key == "Mouse2", "right button clash missed");
        Checks.Assert(Grapple3D.Clash(new[] { "V" }, toggle)?.Key == "V", "toggle key clash missed");
        Checks.Assert(Grapple3D.Clash(new[] { "V" }, toggle)?.Use == "toggle 2D/3D", "clash message not in English");
        // Vanilla's chain loop: a link every 12 px while the player is 25 px or more away.
        Checks.Assert(Grapple3D.Links(Vector3.Zero, new Vector3(100f / 16f, 0f, 0f), 12f, 25f).Count == 7, "chain spacing");
    }

    public static void AimCheck()
    {
        Setup();
        int z = Outer;

        // Build a test arena off HomeZ: solid back wall at x=142, closer pillar wall at x=130 (partial),
        // floating platform strip at y=94 x=126..132, far out-of-range wall at x=165, and a tree trunk for Squirrel Hook.
        void BuildAimArena()
        {
            Setup();
            for (int y = 85; y <= 105; y++)
            for (int dz = -6; dz <= 6; dz++)
                Block(142, y, z + dz, TileID.Stone);
            // Low/far wall beyond even Static Hook range (37.5 blocks from x=120.5 -> x=165 is 44.5 blocks).
            for (int y = 85; y <= 105; y++)
            for (int dz = -4; dz <= 4; dz++)
                Block(165, y, z + dz, TileID.Stone);
            // Thin platform ledge at y=94, x=126..131, z=Outer.
            for (int x = 126; x <= 131; x++)
                Block(x, 94, z, TileID.Platforms);
            // Ceiling block in range above.
            for (int x = 116; x <= 125; x++)
                Block(x, 90, z, TileID.Stone);
            // Small side block for depth aiming.
            Block(125, 96, z + 5, TileID.Stone);
            Block(125, 96, z - 5, TileID.Stone);
        }

        // 0. No hook equipped: marker reports HasHook == false.
        BuildAimArena();
        Player bare = ThreeAt(ItemID.None, 120.5f, 100, z);
        bare.miscEquips[4].TurnToAir();
        var bareAim = Grapple3D.EvaluateAim(bare, Body);
        Checks.Assert(!bareAim.HasHook && !bareAim.CanCatch, "marker reported a hook when none was equipped");

        // 1. Multiple hook kinds over many look directions: marker must match real firing 100%.
        int[] testHooks =
        {
            ItemID.GrapplingHook,   // 300 px (18.75 blocks)
            ItemID.DiamondHook,     // 450 px (28.125 blocks)
            ItemID.WebSlinger,      // 375 px (23.4375 blocks), 8 hooks
            ItemID.DualHook,        // 440 px (27.5 blocks)
            ItemID.IvyWhip,         // 400 px (25 blocks)
            ItemID.StaticHook,      // 600 px (37.5 blocks)
            ItemID.LunarHook,       // 550 px (34.375 blocks)
            ItemID.SquirrelHook,    // 300 px (18.75 blocks), catches trees too
            ItemID.QueenSlimeHook,  // 480 px (30 blocks), teleports
        };

        int totalShots = 0, totalCatches = 0, totalMisses = 0;
        foreach (int item in testHooks)
        {
            float[] yaws = { -MathF.PI * 0.5f, -MathF.PI * 0.5f + 0.18f, -MathF.PI * 0.5f - 0.18f, -MathF.PI * 0.5f + 0.45f, 0f, MathF.PI };
            float[] pitches = { -0.35f, -0.05f, 0.25f, 0.52f, 0.9f, 1.45f };
            foreach (float yaw in yaws)
            foreach (float pitch in pitches)
            {
                BuildAimArena();
                Player p = ThreeAt(item, 120.5f, 100, z);
                Body.Yaw = yaw;
                Body.Pitch = pitch;
                var aim = Grapple3D.EvaluateAim(p, Body);
                Checks.Assert(aim.HasHook, $"item {item}: HasHook false");

                p.QuickGrapple();
                Checks.Assert(Out().Count == 1, $"item {item}: expected 1 hook fired, got {Out().Count}");
                for (int t = 0; t < 120 && Attached() == 0 && Out().Count > 0; t++)
                    Tick(p, move: false);
                bool latched = Attached() > 0;
                totalShots++;
                if (latched) totalCatches++; else totalMisses++;
                Checks.Assert(aim.CanCatch == latched,
                    $"item {item} yaw={yaw:F2} pitch={pitch:F2}: marker CanCatch={aim.CanCatch} (assist={aim.AimAssisted}, anchor={aim.Anchor}, dist={aim.DistancePx:F1}/{aim.MaxRangePx:F1}) vs actual latched={latched}");
                if (latched)
                {
                    var live = Grapple3D.Live[0];
                    Checks.Assert(live.Anchor == aim.Anchor,
                        $"item {item} yaw={yaw:F2} pitch={pitch:F2}: marker anchor {aim.Anchor} vs latched anchor {live.Anchor}");
                }
            }
        }
        Checks.Assert(totalCatches > 20 && totalMisses > 20, $"aim sweep lacked variety: catches={totalCatches}, misses={totalMisses}");

        // 2. Near-miss on a platform edge (from below AND edge-on): aim help catches it without overriding direct hits.
        // Look across Z at the platform strip (y=94, world Y in [-95, -94]): passing 0.32 blocks BELOW it
        // misses every voxel directly (~2.3 degrees off at 8 blocks) and aim help must snap onto (128, 94, z).
        BuildAimArena();
        Player pa = ThreeAt(ItemID.GrapplingHook, 128.5f, 100, z - 8);
        Body.Position = new Vector3(128.5f, -96.0f - Player3D.EyeHeight, z - 8.5f);
        Vector3 belowEdge = new(128.5f, -95.32f, z + 0.5f);
        Look(belowEdge);
        var assistBelow = Grapple3D.EvaluateAim(pa, Body);
        Checks.Assert(assistBelow.CanCatch && assistBelow.AimAssisted && assistBelow.Anchor == (128, 94, z),
            $"near-miss below platform edge failed: CanCatch={assistBelow.CanCatch}, Assist={assistBelow.AimAssisted}, Anchor={assistBelow.Anchor}");
        pa.QuickGrapple();
        for (int t = 0; t < 80 && Attached() == 0 && Out().Count > 0; t++)
            Tick(pa, move: false);
        Checks.Assert(Attached() == 1 && Grapple3D.Live[0].Anchor == (128, 94, z),
            "firing on assisted below-platform near-miss did not latch onto platform edge");

        // Edge-on: player at same Y level as platform (eye at -94.5), looking 0.48 blocks past z+1 face
        // (wider than LatchHalf = 0.3125 so the unassisted hook misses, ~3.4 degrees off at 8 blocks).
        BuildAimArena();
        pa = ThreeAt(ItemID.GrapplingHook, 118.5f, 96, z);
        Body.Position = new Vector3(118.5f, -94.5f - Player3D.EyeHeight, z + 0.5f);
        Look(new Vector3(126.2f, -94.5f, z + 1.48f));
        var assistEdge = Grapple3D.EvaluateAim(pa, Body);
        Checks.Assert(assistEdge.CanCatch && assistEdge.AimAssisted && assistEdge.Anchor == (126, 94, z),
            $"near-miss edge-on platform failed: CanCatch={assistEdge.CanCatch}, Assist={assistEdge.AimAssisted}, Anchor={assistEdge.Anchor}, Spot={assistEdge.Spot}");

        // Direct hit is NEVER overridden by aim help.
        BuildAimArena();
        pa = ThreeAt(ItemID.GrapplingHook, 128.5f, 100, z - 6);
        Look(new Vector3(128.5f, -94.5f, z + 0.5f)); // dead center on platform face across Z
        var direct = Grapple3D.EvaluateAim(pa, Body);
        Checks.Assert(direct.CanCatch && !direct.AimAssisted && direct.Anchor == (128, 94, z),
            $"direct hit was altered by aim help: {direct}");

        // 3. Cannot latch through a solid wall or beyond range.
        Setup();
        for (int y = 92; y <= 104; y++)
        for (int dz = -5; dz <= 5; dz++)
            Block(125, y, z + dz, TileID.Stone); // solid wall in front
        Block(130, 96, z, TileID.Platforms);     // platform behind wall
        pa = ThreeAt(ItemID.GrapplingHook, 120.5f, 100, z);
        Look(new Vector3(130.5f, -96.5f, z + 0.5f));
        var throughWall = Grapple3D.EvaluateAim(pa, Body);
        Checks.Assert(throughWall.CanCatch && throughWall.Anchor.X == 125,
            $"hook aimed through solid wall: {throughWall.Anchor}");

        // Just beyond range (GrapplingHook = 300px = 18.75 blocks): block at x=142 (21.5 blocks away).
        Setup();
        for (int y = 92; y <= 104; y++)
        for (int dz = -3; dz <= 3; dz++)
            Block(142, y, z + dz, TileID.Stone);
        pa = ThreeAt(ItemID.GrapplingHook, 120.5f, 100, z);
        Look(new Vector3(142.5f, -98.5f, z + 0.5f));
        var tooFar = Grapple3D.EvaluateAim(pa, Body);
        Checks.Assert(!tooFar.CanCatch, $"hook claimed in range past 300px: {tooFar}");
        pa.QuickGrapple();
        for (int t = 0; t < 120 && Out().Count > 0; t++)
            Tick(pa, move: false);
        Checks.Assert(Attached() == 0, "hook latched past its max range");

        // 4. Performance & zero allocation check.
        BuildAimArena();
        pa = ThreeAt(ItemID.DiamondHook, 120.5f, 100, z);
        Look(new Vector3(128.5f, -94.5f, z + 0.5f)); // direct hit
        for (int i = 0; i < 100; i++) Grapple3D.EvaluateAim(pa, Body); // warm-up
        var sw = new System.Diagnostics.Stopwatch();
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        sw.Restart();
        const int runs = 5000;
        for (int i = 0; i < runs; i++)
            Grapple3D.EvaluateAim(pa, Body);
        double directUs = sw.Elapsed.TotalMilliseconds * 1000.0 / runs;
        long directAlloc = GC.GetAllocatedBytesForCurrentThread() - allocBefore;

        Look(new Vector3(120.5f, -90f, z + 100f)); // worst case: open sky (full 12-ray assist fan)
        for (int i = 0; i < 100; i++) Grapple3D.EvaluateAim(pa, Body); // warm-up
        allocBefore = GC.GetAllocatedBytesForCurrentThread();
        sw.Restart();
        for (int i = 0; i < runs; i++)
            Grapple3D.EvaluateAim(pa, Body);
        double skyUs = sw.Elapsed.TotalMilliseconds * 1000.0 / runs;
        long skyAlloc = GC.GetAllocatedBytesForCurrentThread() - allocBefore;

        Checks.Assert(directAlloc == 0 && skyAlloc == 0, $"EvaluateAim allocated bytes: direct={directAlloc}, sky={skyAlloc}");
        Console.WriteLine($"  grapple-aim: {totalShots} shots ({totalCatches} hit / {totalMisses} miss) across {testHooks.Length} hooks matched 100%; "
            + $"cost direct={directUs:F2} us/frame, open-sky={skyUs:F2} us/frame (0 B alloc)");
        Clear();
    }
}
