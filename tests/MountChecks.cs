using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.ID;

namespace Terrarium3D.Tests;

public static class MountChecks
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private const float Px = 3.75f; // 1 px/tick in blocks/s
    private const int FloorY = 150; // MovementChecks.Flat
    private static bool done;
    private static int picked;
    private static readonly List<Hook> hooks = new();

    private static readonly Action Flat = Private<Action>("Flat");
    private static readonly Action<Player, bool, bool> TickKeys = Private<Action<Player, bool, bool>>("Tick");

    private static T Private<T>(string name) where T : Delegate
        => typeof(MovementChecks).GetMethod(name, Any).CreateDelegate<T>();

    private static void Setup()
    {
        Flat();
        typeof(TerrariumSystem).GetProperty("Active3D", Any).SetValue(null, true);
        Main.gameMenu = false;
        Mount3D.Reset();
        if (done)
            return;
        done = true;
        Main.netMode = 2; // a server skips the textures
        Mount.Initialize();
        Main.netMode = 0;
        typeof(Mount3D).GetMethod("InstallHooks", Any).Invoke(null, null);
        // No mods are loaded: vanilla walks empty hook lists.
        foreach (string loader in new[] { "TileLoader", "BuffLoader" })
        foreach (FieldInfo field in typeof(Main).Assembly.GetType("Terraria.ModLoader." + loader).GetFields(Any))
            if (field.Name.StartsWith("Hook") && field.FieldType.IsArray && field.GetValue(null) == null)
                field.SetValue(null, Array.CreateInstance(field.FieldType.GetElementType(), 0));
        hooks.Add(new Hook(typeof(Terraria.GameContent.Drawing.ParticleOrchestrator).GetMethod("SpawnParticlesDirect", Any),
            new Action<Action<Terraria.GameContent.Drawing.ParticleOrchestraType, Terraria.GameContent.Drawing.ParticleOrchestraSettings>,
                Terraria.GameContent.Drawing.ParticleOrchestraType, Terraria.GameContent.Drawing.ParticleOrchestraSettings>((_, _, _) => { })));
        hooks.Add(new Hook(typeof(Lighting).GetMethod("AddLight", new[] { typeof(int), typeof(int), typeof(float), typeof(float), typeof(float) }),
            new Action<Action<int, int, float, float, float>, int, int, float, float, float>((_, _, _, _, _, _) => { })));
        // The real KillWall and PickTile want items, dust and mod hooks: keep the part that matters here.
        hooks.Add(new Hook(typeof(WorldGen).GetMethod("KillWall", Any),
            new Action<Action<int, int, bool>, int, int, bool>((_, x, y, _) =>
            {
                Tile t = Main.tile[x, y];
                t.WallType = WallID.None;
            })));
        hooks.Add(new Hook(typeof(Player).GetMethod("PickTile", Any),
            new Action<Action<Player, int, int, int>, Player, int, int, int>((_, _, x, y, _) =>
            {
                picked++;
                SyntheticWorld.Clear(x, y);
            })));
    }

    private static Player Rider(int mount)
    {
        var p = new Player { whoAmI = 0, active = true };
        Main.player[0] = p;
        p.position = new Vector2(120 * 16, FloorY * 16 - Player.defaultHeight);
        p.mount.SetMount(mount, p);
        return p;
    }

    // Vanilla ticks as another player's body, so none of the 3D hooks apply to it.
    private static void VanillaTick(Player p, bool jump, bool right)
    {
        Main.myPlayer = 1;
        TickKeys(p, jump, right);
    }

    private static List<Vector2> Vanilla(int mount, int ticks, bool jump)
    {
        var p = Rider(mount);
        for (int t = 0; t < 10; t++)
            VanillaTick(p, false, false);
        var trace = new List<Vector2>();
        for (int t = 0; t < ticks; t++)
        {
            if (p.position.Y < 70 * 16) p.position.Y += 60 * 16;
            if (p.position.X > 320 * 16) p.position.X -= 200 * 16;
            Vector2 before = p.position;
            VanillaTick(p, jump, true);
            Checks.Assert(p.mount.Active, $"vanilla mount {mount} was lost");
            trace.Add((p.position - before) * new Vector2(1f, -1f));
        }
        return trace;
    }

    private static List<Vector2> Three(int mount, int ticks, bool jump, bool alongZ = false)
    {
        var local = Rider(mount);
        var body = new Player3D { Position = new Vector3(120f, -FloorY, World3D.HomeZ + 0.5f) };
        Mount3D.Reset();
        var trace = new List<Vector2>();
        for (int t = -10; t < ticks; t++)
        {
            float move = t >= 0 ? 1f : 0f;
            if (body.Position.Y > -70f) body.Position.Y -= 60f;
            if (body.Position.X > 320f) body.Position.X -= 200f;
            body.Position.Z = World3D.HomeZ + 0.5f;
            Vector3 before = body.Position;
            Main.myPlayer = 0;
            body.Walk(1f / 60f, alongZ ? 0f : move, alongZ ? -move : 0f, jump && t >= 0, false, false, local);
            if (t >= 0)
                trace.Add(new Vector2(alongZ ? MathF.Abs(body.Position.Z - before.Z) : body.Position.X - before.X,
                    body.Position.Y - before.Y) * 16f);
        }
        return trace;
    }

    private static void Close(float expected, float actual, float tolerance, string what)
        => Checks.Assert(MathF.Abs(expected - actual) <= tolerance, $"{what}: vanilla {expected:0.##}, 3D {actual:0.##}");

    // Every ridden mount against the real Player.Update: run, then run with jump held.
    public static void MatchesVanilla()
    {
        Setup();
        for (int m = 0; m < MountID.Count; m++)
        {
            if (MountID.Sets.Cart[m])
                continue;
            string name = $"mount {m}";
            List<Vector2> v = Vanilla(m, 300, false), n = Three(m, 300, false), z = Three(m, 300, false, alongZ: true);
            float Top(List<Vector2> trace) => trace.Skip(270).Average(s => s.X) * Px;
            List<Vector2> vj = Vanilla(m, 240, true), nj = Three(m, 240, true);
            float Height(List<Vector2> trace, int ticks) => trace.Take(ticks).Sum(s => s.Y) / 16f;
            float Peak(List<Vector2> trace) => Enumerable.Range(1, trace.Count).Max(t => Height(trace, t));
            Console.WriteLine($"  {name}: run {Top(v):0.##}/{Top(n):0.##} z {Top(z):0.##}, after 60 ticks {v.Take(60).Sum(s => s.X) / 16f:0.##}/{n.Take(60).Sum(s => s.X) / 16f:0.##}, "
                + $"jump peak {Peak(vj):0.##}/{Peak(nj):0.##}, up after 240 {Height(vj, 240):0.##}/{Height(nj, 240):0.##}, air speed {Top(vj.Concat(vj).ToList()):0.##}/{Top(nj.Concat(nj).ToList()):0.##}");
            Close(Top(v), Top(n), Top(v) * 0.03f + 0.05f, name + " top speed");
            Close(Top(n), Top(z), Top(n) * 0.02f + 0.05f, name + " top speed along Z");
            Close(Peak(vj), Peak(nj), Peak(vj) * 0.04f + 0.4f, name + " jump or flight height");
        }
    }

    private static Player3D OnDrill(out Player local, Vector3 at)
    {
        local = Rider(MountID.Drill);
        Main.myPlayer = 0;
        Mount3D.Reset();
        return new Player3D { Position = at };
    }

    // A block of `type` from x = 210 on, through every z layer. The layers are
    // stored edits, so the organic relief does not reshape them while drilling.
    private static void Rock(ushort type, int fromX = 210)
    {
        SyntheticWorld.Fill(fromX, 130, 235, FloorY - 1, type);
        World3D.Reset();
        var cells = (from x in Enumerable.Range(190, 46)
            from y in Enumerable.Range(130, FloorY - 130)
            from z in Enumerable.Range(0, World3D.Depth)
            where z != World3D.HomeZ
            select (x, y, z)).ToArray();
        World3D.ImportOverrides(cells.Select(c => c.x).ToArray(), cells.Select(c => c.y).ToArray(), cells.Select(c => c.z).ToArray(),
            cells.Select(c => (ushort)(c.x >= fromX ? type + 1 : 0)).ToArray());
    }

    private static HashSet<(int X, int Y, int Z)> Solids()
    {
        var set = new HashSet<(int, int, int)>();
        for (int x = 190; x <= 235; x++)
            for (int y = 130; y < FloorY; y++)
                for (int z = 0; z < World3D.Depth; z++)
                    if (World3D.IsSolid(x, y, z))
                        set.Add((x, y, z));
        return set;
    }

    // Left button against a wall of blocks, right button against walls, then off the mount.
    public static void Drill()
    {
        Setup();
        // Vanilla's own drill on a 2D wall, for the rate.
        SyntheticWorld.Fill(210, 130, 230, FloorY - 1, TileID.Stone);
        var v = Rider(MountID.Drill);
        Main.myPlayer = 1;
        v.position = new Vector2(203 * 16, 140 * 16);
        v.controlUseItem = true;
        v.mount._abilityActive = true;
        Main.myPlayer = 0;
        typeof(TerrariumSystem).GetProperty("Active3D", Any).SetValue(null, false);
        Main.screenPosition = Vector2.Zero;
        Main.mouseX = 225 * 16;
        Main.mouseY = 141 * 16;
        picked = 0;
        const int Ticks = 15; // vanilla runs out of 2D rock in reach after 18
        for (int t = 0; t < Ticks; t++)
        {
            v.mount.UpdateDrill(v, false, false);
            v.mount.UseDrill(v);
        }
        int vanilla = picked;
        typeof(TerrariumSystem).GetProperty("Active3D", Any).SetValue(null, true);

        // The same wall in 3D.
        Rock(TileID.Stone);
        int home = World3D.HomeZ;
        var body = OnDrill(out Player local, new Vector3(203f, -142f, home + 0.5f));
        Vector3 eye = body.Position + Vector3.Up * Player3D.EyeHeight, dir = Vector3.UnitX;
        var before = Solids();
        Checks.Assert(before.Contains((210, 141, home)) && before.Contains((210, 141, home + 1)), "no wall to drill");
        // Vanilla code must leave the 2D world alone while 3D is on.
        picked = 0;
        local.controlUseItem = true;
        local.mount._abilityActive = true;
        local.mount.UseDrill(local);
        Checks.Assert(picked == 0, "vanilla's 2D drill still ran");
        int version = World3D.Version;
        for (int t = 0; t < Ticks; t++)
            Mount3D.UpdateAbility(1f / 60f, local, body, eye, dir, true, false);
        var gone = new HashSet<(int X, int Y, int Z)>(before);
        gone.ExceptWith(Solids());
        Console.WriteLine($"  {Ticks} ticks: vanilla {vanilla} blocks, 3D {gone.Count}; x {gone.Min(g => g.X)}..{gone.Max(g => g.X)}, "
            + $"y {gone.Min(g => g.Y)}..{gone.Max(g => g.Y)}, z {gone.Min(g => g.Z) - home}..{gone.Max(g => g.Z) - home}");
        Checks.Assert(vanilla == Ticks * 2, $"vanilla reference broke {vanilla}");
        // Vanilla clears a row of 4, the 3D beam a disc of 13: the tunnel has to get longer as fast.
        float deep2D = vanilla / 4f, deep3D = gone.Count / 13f;
        Checks.Assert(MathF.Abs(deep3D / deep2D - 1f) < 0.15f, $"3D dug {deep3D:0.0} blocks deep, vanilla {deep2D:0.0}");
        Checks.Assert(gone.Contains((210, 141, home)) && !Main.tile[210, 141].HasTile, "the block in front is still there");
        Checks.Assert(gone.All(g => g.Y >= 137 && g.Y <= 144 && Math.Abs(g.Z - home) <= 2), "broke blocks outside the beam");
        Checks.Assert(World3D.Version > version, "the renderer was not told");

        // Tougher ore takes the vanilla number of hits: chlorophyte 210/5 = 42 -> 3.
        Rock(TileID.Chlorophyte);
        before = Solids();
        body = OnDrill(out local, body.Position);
        for (int t = 0; t < 30; t++)
            Mount3D.UpdateAbility(1f / 60f, local, body, eye, dir, true, false);
        int ore = before.Count - Solids().Count;
        Checks.Assert(ore == 70, $"chlorophyte: 210 hits broke {ore}, vanilla 70");

        // A full chest and the tiles under it stay, like in vanilla.
        Rock(TileID.Stone);
        for (int x = 210; x < 212; x++)
            for (int y = 139; y < 141; y++)
                SyntheticWorld.Set(x, y, TileID.Containers, (x - 210) * 18, (y - 139) * 18);
        int chest = Chest.CreateChest(210, 139);
        Main.chest[chest].item[0] = new Item();
        Main.chest[chest].item[0].SetDefaults(ItemID.IronBar);
        body = OnDrill(out local, body.Position);
        for (int t = 0; t < 120; t++)
            Mount3D.UpdateAbility(1f / 60f, local, body, eye, dir, true, false);
        Main.chest[chest] = null;
        Checks.Assert(Main.tile[210, 139].HasTile, "broke a full chest");
        Checks.Assert(Main.tile[210, 141].HasTile && Main.tile[211, 141].HasTile, "dug out the floor of a chest");

        // Right button: walls behind, looking at the back plane, with the blocks left alone.
        for (int x = 195; x <= 230; x++)
            for (int y = 130; y < FloorY; y++)
                SyntheticWorld.Wall(x, y, WallID.Stone);
        int Walls()
        {
            int count = 0;
            for (int x = 195; x <= 230; x++)
                for (int y = 130; y < FloorY; y++)
                    count += Main.tile[x, y].WallType != 0 ? 1 : 0;
            return count;
        }
        int walls = Walls(), solids = Solids().Count;
        for (int t = 0; t < 8; t++)
            Mount3D.UpdateAbility(1f / 60f, local, body, eye, Vector3.UnitZ, false, true);
        Checks.Assert(walls - Walls() == 16, $"8 ticks removed {walls - Walls()} walls, vanilla 16");
        Checks.Assert(Main.tile[203, 140].WallType == 0, "the wall in front is still there");
        Checks.Assert(Solids().Count == solids, "the wall beam broke blocks");

        // Holding both buttons in rock, the worst case for lag.
        Rock(TileID.Stone, 190);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int t = 0; t < 120; t++)
            Mount3D.UpdateAbility(1f / 60f, local, body, eye, dir, true, true);
        Console.WriteLine($"  both buttons: {clock.Elapsed.TotalMilliseconds / 120:0.###} ms per tick");
    }

    // What the outline shows is what the drill breaks, and over the shoulder the
    // crosshair is on it.
    public static void Aim()
    {
        Setup();
        int home = World3D.HomeZ;
        Vector3 at = new(203f, -142f, home + 0.5f);
        var shown = Mount3D.OutlineBlocks;
        try
        {
            TerrariumSystem.SetCaptureCameraMode(CameraMode.ThirdPersonBehind);
            foreach (var (turn, pitch) in new[] { (0f, -0.1f), (0.25f, -0.3f), (-0.2f, 0.15f) })
            {
                Rock(TileID.Stone);
                var body = OnDrill(out Player local, at);
                body.Yaw = body.FacingYaw = -MathHelper.PiOver2 + turn;
                body.Pitch = pitch;
                Vector3 eye = default, dir = default;
                void Tick(bool left)
                {
                    TerrariumSystem.ThirdPersonAim(body, out eye, out dir, out _);
                    Mount3D.UpdateAbility(1f / 60f, local, body, eye, dir, left, false);
                }
                for (int t = 0; t < 30; t++)
                    Tick(false);
                TerrariumSystem.GetChaseCamera(body, out Vector3 camera, out Vector3 forward);
                Checks.Assert(Mount3D.ShoulderBlend == 1f, "the camera never reached the shoulder");
                Checks.Assert(Raycast3D.Cast(camera, forward, 40f, out var seen), "the crosshair is on nothing");
                var cell = (seen.Tx, seen.Ty, seen.Z);
                Checks.Assert(shown.Contains(cell), $"turn {turn} pitch {pitch}: the crosshair block {cell} is not outlined");
                var solid = Solids();
                for (int t = 0; t < 12; t++)
                {
                    var outline = new HashSet<(int X, int Y, int Z)>(shown);
                    Tick(true);
                    var left = Solids();
                    solid.ExceptWith(left);
                    Checks.Assert(solid.IsSubsetOf(outline) && solid.Count == Math.Min(7, outline.Count),
                        $"tick {t}: broke {solid.Count} blocks, {solid.Count(c => !outline.Contains(c))} of them not outlined");
                    solid = left;
                }
                Checks.Assert(!solid.Contains(cell), $"turn {turn} pitch {pitch}: the block under the crosshair is still there");
            }

            // Looking at the back wall: the cell under the crosshair, and only outlined cells go.
            Rock(TileID.Stone, 236);
            for (int x = 195; x <= 230; x++)
                for (int y = 130; y < FloorY; y++)
                    SyntheticWorld.Wall(x, y, WallID.Stone);
            var rider = OnDrill(out Player user, at);
            rider.Yaw = rider.FacingYaw = MathHelper.Pi - 0.05f;
            Vector3 from = default, along = default;
            void Press(bool right)
            {
                TerrariumSystem.ThirdPersonAim(rider, out from, out along, out _);
                Mount3D.UpdateAbility(1f / 60f, user, rider, from, along, false, right);
            }
            for (int t = 0; t < 30; t++)
                Press(false);
            TerrariumSystem.GetChaseCamera(rider, out Vector3 cam, out Vector3 ahead);
            Vector3 on = cam + ahead * ((Renderer3D.WallZ - cam.Z) / ahead.Z);
            var under = ((int)MathF.Floor(on.X), (int)MathF.Floor(-on.Y));
            var walls = new HashSet<(int X, int Y)>(Mount3D.OutlineWalls);
            Checks.Assert(walls.Contains(under), $"the wall under the crosshair {under} is not outlined");
            for (int t = 0; t < walls.Count; t++)
                Press(true);
            for (int x = 195; x <= 230; x++)
                for (int y = 130; y < FloorY; y++)
                    Checks.Assert(Main.tile[x, y].WallType == 0 == walls.Contains((x, y)), $"wall {x},{y} does not match the outline");
        }
        finally { TerrariumSystem.SetCaptureCameraMode(CameraMode.FirstPerson); }

        // From the saddle the aim holds still, so the first outline is all that breaks.
        Rock(TileID.Stone);
        var saddle = OnDrill(out Player pilot, at);
        Vector3 head = saddle.Position + Vector3.Up * Player3D.EyeHeight;
        Mount3D.UpdateAbility(1f / 60f, pilot, saddle, head, Vector3.UnitX, false, false);
        var first = new HashSet<(int X, int Y, int Z)>(shown);
        var whole = Solids();
        for (int t = 0; t < first.Count; t++)
            Mount3D.UpdateAbility(1f / 60f, pilot, saddle, head, Vector3.UnitX, true, false);
        whole.ExceptWith(Solids());
        Checks.Assert(first.Count > 0 && whole.SetEquals(first), $"outlined {first.Count} blocks, broke {whole.Count}");
    }

    // The mount key beside a track: far off in depth it summons the mount, if one is
    // equipped, and never pulls to the cart; next to the track it boards the cart.
    public static void ByTrack()
    {
        Setup();
        Main.myPlayer = 0;
        var body = TerrariumSystem.Player;
        Main.worldSurface = FloorY + 40; // open through the whole depth
        SyntheticWorld.Fill(140, FloorY - 1, 160, FloorY - 1, TileID.MinecartTrack);
        World3D.Reset();
        foreach (float z in new[] { 14f, 36f, World3D.HomeZ + 0.5f, 60f, 82f })
        foreach (float yaw in new[] { 0f, 1.6f, 3.1f })
        foreach (bool owns in new[] { true, false })
        {
            Minecart3D.Reset();
            Mount3D.Reset();
            var local = new Player { whoAmI = 0, active = true };
            Main.player[0] = local;
            if (owns)
                local.miscEquips[3].SetDefaults(ItemID.DrillContainmentUnit);
            body.Position = new Vector3(150f, -FloorY, z);
            while (!body.HasRoom(4f))
                body.Position.Y++; // onto the ground of this layer
            body.Velocity = Vector3.Zero;
            body.OnGround = true;
            (body.Yaw, body.Pitch) = (yaw, 0f);
            typeof(Main).GetField("_gameUpdateCount", Any).SetValue(null, Main.GameUpdateCount + 100);
            // One press of the key, as TerrariumSystem handles it.
            local.QuickMount();
            Minecart3D.Update(1f / 60f, local, body, 0f, false, !Mount3D.TookMountKey());
            bool beside = z == World3D.HomeZ + 0.5f;
            Checks.Assert(Minecart3D.IsRiding == beside, $"cart {Minecart3D.IsRiding} at depth {z}, yaw {yaw}");
            Checks.Assert(Mount3D.IsRiding == (owns && !beside), $"mount {local.mount.Active} at depth {z}, yaw {yaw}");
            Checks.Assert(beside ? local.mount.Active && local.mount.Cart : local.mount.Active == owns, $"vanilla mount state wrong at depth {z}, yaw {yaw}");
            Checks.Assert(body.Position.Y < 6 - FloorY, $"no ground beside the track at depth {z}");
            Checks.Assert(body.Position.Z == z, $"moved from depth {z} to {body.Position.Z}");
        }
        Minecart3D.Reset();
        Mount3D.Reset();
    }

    // Mount by the quick-mount key, hover on three axes, leave, walk again.
    public static void Lifecycle()
    {
        Setup();
        Main.myPlayer = 0;
        var local = new Player { whoAmI = 0, active = true };
        Main.player[0] = local;
        var body = TerrariumSystem.Player;
        body.Position = new Vector3(150f, -FloorY, World3D.HomeZ + 0.5f);
        body.Velocity = Vector3.Zero;
        body.OnGround = true;
        float height = Player3D.Height, eye = Player3D.EyeHeight;
        local.miscEquips[3].SetDefaults(ItemID.DrillContainmentUnit);
        SyntheticWorld.Fill(140, FloorY - 3, 160, FloorY - 3, TileID.Stone);
        World3D.Reset();
        local.QuickMount();
        Checks.Assert(!local.mount.Active, "mounted under a ceiling that is too low");
        for (int x = 140; x <= 160; x++)
            SyntheticWorld.Clear(x, FloorY - 3);
        World3D.Reset();
        local.QuickMount();
        Checks.Assert(Mount3D.IsDrill, "quick mount did not summon the drill");
        Checks.Assert(Mount3D.TookMountKey(), "the cart key would fire too");
        Checks.Assert(MathF.Abs(Player3D.Height - height - 1f) < 0.01f && Player3D.EyeHeight > eye, "hitbox and camera did not rise");

        void Run(int ticks, float x, float z, bool up, bool down)
        {
            for (int t = 0; t < ticks; t++)
                body.Walk(1f / 60f, x, z, up, false, down, local);
        }
        Vector3 start = body.Position;
        Run(1, 0f, 0f, false, false);
        Run(60, 0f, 0f, true, false);
        Checks.Assert(body.Position.Y > start.Y + 5f, $"did not rise: {body.Position}");
        Run(60, 0f, 0f, false, false);
        float hover = body.Position.Y;
        Run(120, 0f, 0f, false, false);
        Checks.Assert(MathF.Abs(body.Position.Y - hover) < 0.05f, $"does not hover: {hover} -> {body.Position.Y}");
        Vector3 at = body.Position;
        Run(60, 1f, 0f, false, false);
        Checks.Assert(body.Position.X > at.X + 5f, "no flight along X");
        Run(60, 0f, -1f, false, false);
        Checks.Assert(MathF.Abs(body.Position.Z - at.Z) > 5f, "no flight along Z");
        Run(240, 0f, 0f, false, true);
        Checks.Assert(body.OnGround && body.Position.Y < hover - 5f, $"did not land: {body.Position}");

        local.QuickMount();
        Checks.Assert(!local.mount.Active && !Mount3D.IsRiding, "did not dismount");
        Checks.Assert(Player3D.Height == height && Player3D.EyeHeight == eye, "size not restored");
        body.Position = new Vector3(150f, -FloorY, World3D.HomeZ + 0.5f);
        Run(30, 1f, 0f, false, false);
        Checks.Assert(MathF.Abs(body.Velocity.X - 9f) < 0.1f, $"walk speed after dismount: {body.Velocity.X}");
        float ground = body.Position.Y, top = ground;
        for (int t = 0; t < 120; t++)
        {
            Run(1, 0f, 0f, t < 30, false);
            top = MathF.Max(top, body.Position.Y);
        }
        Checks.Assert(body.OnGround && top - ground is > 3f and < 9f, $"walking jump after dismount: {top - ground}");
    }

    // Vanilla minecart stats, Minecart Upgrade Kit, special cart effects, jump vs R leave,
    // and special tracks (booster, bumper, bouncy bumper, pressure plate, junction).
    public static void MinecartVanilla()
    {
        Setup();
        Main.myPlayer = 0;
        Minecart.Initialize();
        var failures = new List<string>();
        void Check(bool ok, string what) { if (!ok) failures.Add(what); }

        void BuildFlatTrack(int startX, int endX, int ty)
        {
            Flat();
            for (int x = startX; x <= endX; x++)
            {
                SyntheticWorld.Set(x, ty, TileID.MinecartTrack);
                Tile t = Main.tile[x, ty];
                t.TileFrameX = 1; // flat normal rail
                t.TileFrameY = -1;
            }
            World3D.Reset();
            Main.myPlayer = 0; // Flat() leaves another player's body
        }

        Player MakeRider(int mountId = 0, bool superCart = false)
        {
            var p = new Player { whoAmI = 0, active = true };
            Main.player[0] = p;
            if (mountId > 0)
            {
                p.miscEquips[2].SetDefaults(ItemID.Minecart);
                p.miscEquips[2].mountType = mountId;
            }
            p.unlockedSuperCart = superCart;
            p.enabledSuperCart = superCart;
            return p;
        }

        (float peakSpeed, float accel10, int defense, int lavaMax, bool ignoreWater) RideFlat(int mountId, bool superCart, int ticks = 420)
        {
            Minecart3D.Reset();
            BuildFlatTrack(40, 440, FloorY - 4);
            Player local = MakeRider(mountId, superCart);
            Player3D body = TerrariumSystem.Player;
            body.Position = new Vector3(45.5f, -(FloorY - 4) - 0.82f, World3D.HomeZ + 0.5f);
            body.Velocity = Vector3.Zero;
            body.OnGround = true;
            Minecart3D.Update(1f / 60f, local, body, 0f, false, true);
            float accel10 = 0f, peak = 0f;
            int def = 0, lava = 0;
            bool ignWater = false;
            for (int t = 1; t <= ticks; t++)
            {
                local.ResetEffects();
                if (local.mount.Active)
                    local.mount.UpdateEffects(local);
                Minecart3D.Update(1f / 60f, local, body, 1f, false, false);
                if (t == 60) accel10 = Minecart3D.SpeedX;
                peak = MathF.Max(peak, MathF.Abs(Minecart3D.SpeedX));
                def = Math.Max(def, local.statDefense);
                lava = Math.Max(lava, local.lavaMax);
                ignWater |= local.ignoreWater;
            }
            Minecart3D.Reset();
            return (peak, accel10, def, lava, ignWater);
        }

        // 1. Speed & acceleration per cart type (1 px/tick = 3.75 tiles/s; accel = mount.Acceleration * 225 t/s^2).
        var wood = RideFlat(13, false, 420); // Wooden Minecart
        Check(MathF.Abs(wood.peakSpeed - 10f * Px) < 1.5f, $"Wooden Minecart top speed={wood.peakSpeed:0.##} (expected ~37.5)");
        Check(MathF.Abs(wood.accel10 - 0.03f * 225f) < 1.5f, $"Wooden Minecart 1s speed={wood.accel10:0.##} (expected ~6.75)");

        var std = RideFlat(6, false, 420); // Standard Minecart
        Check(MathF.Abs(std.peakSpeed - 13f * Px) < 1.5f, $"Standard Minecart top speed={std.peakSpeed:0.##} (expected ~48.75)");
        Check(MathF.Abs(std.accel10 - 0.04f * 225f) < 1.5f, $"Standard Minecart 1s speed={std.accel10:0.##} (expected ~9.0)");

        var mole = RideFlat(39, false, 420); // Digging Molecart
        Check(MathF.Abs(mole.peakSpeed - 6f * Px) < 1.5f, $"Digging Molecart top speed={mole.peakSpeed:0.##} (expected ~22.5)");
        Check(MathF.Abs(mole.accel10 - 0.02f * 225f) < 1.5f, $"Digging Molecart 1s speed={mole.accel10:0.##} (expected ~4.5)");

        // 2. Minecart Upgrade Kit (UsingSuperCart): 75 t/s, +2..+7 defense bonus scaling with speed.
        var super = RideFlat(6, true, 300);
        Check(MathF.Abs(super.peakSpeed - 20f * Px) < 1.5f, $"SuperCart top speed={super.peakSpeed:0.##} (expected ~75.0)");
        Check(super.defense >= 6, $"SuperCart defense at speed={super.defense} (expected >= 6, vanilla +7 at max)");

        // 3. Special cart effects: Demonic Hellcart (+420 lavaMax) & Fish Minecart (ignoreWater).
        var hell = RideFlat(22, false, 30); // Demonic Hellcart
        Check(hell.lavaMax >= 420, $"Demonic Hellcart lavaMax={hell.lavaMax} (expected >= 420)");

        var fish = RideFlat(16, false, 30); // Fish Minecart
        Check(fish.ignoreWater, "Fish Minecart did not set ignoreWater=true");

        // 4. Jump with Space stays riding the cart, rises, and lands back on track; R leaves cleanly.
        {
            Minecart3D.Reset();
            BuildFlatTrack(60, 200, FloorY - 4);
            Player local = MakeRider(6, false);
            Player3D body = TerrariumSystem.Player;
            body.Position = new Vector3(70.5f, -(FloorY - 4) - 0.82f, World3D.HomeZ + 0.5f);
            body.Velocity = Vector3.Zero;
            Minecart3D.Update(1f / 60f, local, body, 0f, false, true);
            float baseY = body.Position.Y, peakY = baseY;
            bool stayedRiding = true;
            for (int t = 0; t < 120; t++)
            {
                bool riding = Minecart3D.Update(1f / 60f, local, body, 1f, t < 12, false);
                stayedRiding &= riding && Minecart3D.IsRiding;
                peakY = MathF.Max(peakY, body.Position.Y);
            }
            Check(stayedRiding, "Space dismounted the cart instead of jumping");
            Check(peakY - baseY > 3f, $"Cart jump height too low: {peakY - baseY:0.##}");
            Check(MathF.Abs(body.Position.Y - baseY) < 0.25f, $"Cart did not land back on track (y={body.Position.Y:0.##}, rail={baseY:0.##})");
            bool stillRiding = Minecart3D.Update(1f / 60f, local, body, 0f, false, true);
            Check(!stillRiding && !Minecart3D.IsRiding && !local.mount.Active, "R key did not leave the cart cleanly");
        }

        // 5. Booster track (+4 px/tick = +15 t/s right, -15 t/s left once per tile).
        {
            Minecart3D.Reset();
            BuildFlatTrack(60, 140, FloorY - 4);
            Main.tile[72, FloorY - 4].TileFrameX = 30; // boost right
            World3D.Reset();
            Player local = MakeRider(6, false);
            Player3D body = TerrariumSystem.Player;
            body.Position = new Vector3(70.5f, -(FloorY - 4) - 0.82f, World3D.HomeZ + 0.5f);
            body.Velocity = Vector3.Zero;
            Minecart3D.Update(1f / 60f, local, body, 0f, false, true);
            for (int t = 0; t < 40; t++)
                Minecart3D.Update(1f / 60f, local, body, 1f, false, false);
            Check(Minecart3D.SpeedX > 15f, $"Booster right did not boost speed (speed={Minecart3D.SpeedX:0.##})");
            Minecart3D.Reset();
        }

        // 6. Bouncy bumper reverses velocity; regular bumper stops cart.
        {
            Minecart3D.Reset();
            BuildFlatTrack(60, 90, FloorY - 4);
            Main.tile[85, FloorY - 4].TileFrameX = 25; // right bouncy bumper (-2)
            World3D.Reset();
            Player local = MakeRider(6, false);
            Player3D body = TerrariumSystem.Player;
            body.Position = new Vector3(82.5f, -(FloorY - 4) - 0.82f, World3D.HomeZ + 0.5f);
            body.Velocity = Vector3.Zero;
            Minecart3D.Update(1f / 60f, local, body, 0f, false, true);
            bool reversed = false;
            for (int t = 0; t < 90; t++)
            {
                Minecart3D.Update(1f / 60f, local, body, 1f, false, false);
                if (Minecart3D.SpeedX < -1f) { reversed = true; break; }
            }
            Check(reversed, $"Bouncy bumper did not bounce cart back (speed={Minecart3D.SpeedX:0.##})");

            // Regular bumper stops cleanly.
            Minecart3D.Reset();
            BuildFlatTrack(60, 90, FloorY - 4);
            Main.tile[85, FloorY - 4].TileFrameX = 3; // right regular bumper (-1)
            World3D.Reset();
            body.Position = new Vector3(82.5f, -(FloorY - 4) - 0.82f, World3D.HomeZ + 0.5f);
            body.Velocity = Vector3.Zero;
            Minecart3D.Update(1f / 60f, local, body, 0f, false, true);
            for (int t = 0; t < 90; t++)
                Minecart3D.Update(1f / 60f, local, body, 1f, false, false);
            Check(Minecart3D.IsRiding && body.Position.X < 86f && MathF.Abs(Minecart3D.SpeedX) < 1f,
                $"Regular bumper did not stop cart (riding={Minecart3D.IsRiding}, x={body.Position.X:0.##}, speed={Minecart3D.SpeedX:0.##})");
            Minecart3D.Reset();
        }

        // 7. Pressure-plate track triggers Wiring.HitSwitch.
        {
            Minecart3D.Reset();
            BuildFlatTrack(60, 90, FloorY - 4);
            Main.tile[75, FloorY - 4].TileFrameX = 21; // pressure plate
            World3D.Reset();
            int hitCount = 0;
            var hitHook = new Hook(typeof(Wiring).GetMethod("HitSwitch", Any),
                new Action<Action<int, int>, int, int>((_, x, y) => { if (x == 75 && y == FloorY - 4) hitCount++; }));
            try
            {
                Player local = MakeRider(6, false);
                Player3D body = TerrariumSystem.Player;
                body.Position = new Vector3(72.5f, -(FloorY - 4) - 0.82f, World3D.HomeZ + 0.5f);
                body.Velocity = Vector3.Zero;
                Minecart3D.Update(1f / 60f, local, body, 0f, false, true);
                for (int t = 0; t < 180; t++)
                    Minecart3D.Update(1f / 60f, local, body, 1f, false, false);
            }
            finally { hitHook.Dispose(); }
            Check(hitCount == 1, $"Pressure-plate track called HitSwitch {hitCount} times (expected 1)");
            Minecart3D.Reset();
        }

        // 8. Junction / switch track: holding Up takes the upper branch, holding Down takes the lower branch.
        {
            Minecart3D.Reset();
            BuildFlatTrack(60, 95, FloorY - 4);
            Main.tile[75, FloorY - 4].TileFrameX = 1;
            Main.tile[75, FloorY - 4].TileFrameY = 5; // back track curves up-right
            for (int x = 76; x <= 95; x++)
            {
                SyntheticWorld.Set(x, FloorY - 5, TileID.MinecartTrack);
                Main.tile[x, FloorY - 5].TileFrameX = 1;
            }
            World3D.Reset();
            Player local = MakeRider(6, false);
            Player3D body = TerrariumSystem.Player;
            body.Position = new Vector3(73.5f, -(FloorY - 4) - 0.82f, World3D.HomeZ + 0.5f);
            body.Velocity = Vector3.Zero;
            Minecart3D.Update(1f / 60f, local, body, 0f, false, true);
            for (int t = 0; t < 200 && body.Position.X < 80f; t++)
            {
                Minecart3D.Update(1f / 60f, local, body, 1f, false, false, up: true);
            }
            Check(body.Position.X >= 79f && body.Position.Y > -(FloorY - 4) - 0.2f,
                $"Holding Up at junction did not take upper branch (x={body.Position.X:0.##}, y={body.Position.Y:0.##})");

            // Holding Down stays flat on the lower branch with no spike onto the upper branch.
            Minecart3D.Reset();
            body.Position = new Vector3(73.5f, -(FloorY - 4) - 0.82f, World3D.HomeZ + 0.5f);
            body.Velocity = Vector3.Zero;
            Minecart3D.Update(1f / 60f, local, body, 0f, false, true);
            float maxYDown = body.Position.Y;
            for (int t = 0; t < 200 && body.Position.X < 80f; t++)
            {
                Minecart3D.Update(1f / 60f, local, body, 1f, false, false, down: true);
                maxYDown = MathF.Max(maxYDown, body.Position.Y);
            }
            Check(body.Position.X >= 79f && body.Position.Y < -(FloorY - 4) - 0.5f && maxYDown < -(FloorY - 4) - 0.5f,
                $"Holding Down at junction climbed upper branch (x={body.Position.X:0.##}, y={body.Position.Y:0.##}, maxY={maxYDown:0.##})");
            Minecart3D.Reset();
        }

        // 9. Terraria's own player update runs under the ride: it must not ram a second time (it does not know
        //    depth), press plates again or lose the kit's defense, and a ride that ends any way leaves no cart.
        {
            Minecart3D.Reset();
            BuildFlatTrack(60, 200, FloorY - 4);
            Main.tile[70, FloorY - 4].TileFrameX = 21; // pressure plate under the cart
            World3D.Reset();
            Player local = MakeRider(6, true);
            Player3D body = TerrariumSystem.Player;
            body.Position = new Vector3(70.5f, -(FloorY - 4) - 0.82f, World3D.HomeZ + 0.5f);
            body.Velocity = Vector3.Zero;
            Minecart3D.Update(1f / 60f, local, body, 0f, false, true);
            NPC far = Main.npc[0];
            far.SetDefaults(NPCID.Zombie);
            far.active = true;
            far.whoAmI = 0;
            int plates = 0, rams = 0;
            var ram = new Hook(typeof(Player).GetMethod("ApplyDamageToNPC", Any),
                new Action<Action<Player, NPC, int, float, int, bool, Terraria.ModLoader.DamageClass, bool>, Player, NPC, int, float, int, bool,
                    Terraria.ModLoader.DamageClass, bool>((_, _, _, _, _, _, _, _, _) => rams++));
            var plate = new Hook(typeof(Wiring).GetMethod("HitSwitch", Any),
                new Action<Action<int, int>, int, int>((_, _, _) => plates++));
            int still = 0, moving = 0;
            bool space = false; // the local player reads the real keyboard: hold the key for it
            var keyboard = new Hook(typeof(Player).GetMethod("UpdateControlHolds", Any),
                new Action<Action<Player>, Player>((orig, p) => { orig(p); p.controlJump = space; }));
            try
            {
                body.SyncToTerraria(local);
                for (int t = 0; t < 40; t++)
                {
                    far.Center = local.Center; // on the same spot of the map, 20 layers away: only vanilla can hit it
                    space = t % 20 is > 5 and < 15;
                    TickKeys(local, false, false);
                    body.SyncToTerraria(local);
                }
                still = local.statDefense;
                Check(rams == 0, $"jumping in the cart hurt an enemy at another depth {rams} times");
                Check(plates == 0, $"the resting cart pressed a plate {plates} times");
                far.active = false;
                for (int t = 0; t < 90; t++)
                {
                    TickKeys(local, false, true);
                    Minecart3D.Update(1f / 60f, local, body, 1f, false, false);
                    body.SyncToTerraria(local);
                }
                TickKeys(local, false, true);
                moving = local.statDefense;
                Check(moving > still, $"upgrade kit's defense {still} at rest, {moving} moving");
            }
            finally
            {
                plate.Dispose();
                keyboard.Dispose();
                ram.Dispose();
                far.active = false;
            }
            Minecart3D.Reset(); // a teleport
            Check(!local.mount.Active, "a teleport out of the cart left the player in vanilla's cart");
            Minecart3D.Update(1f / 60f, local, body, 0f, false, false);
            body.Position = new Vector3(75.5f, -(FloorY - 4) - 0.82f, World3D.HomeZ + 0.5f);
            Minecart3D.Update(1f / 60f, local, body, 0f, false, true);
            Check(local.mount.Active, "could not board again");
            Minecart3D.Dismount(body, jumpOff: false); // the grappling hook
            Check(!local.mount.Active, "leaving with the hook left the player in vanilla's cart");
            Minecart3D.Reset();
        }

        if (failures.Count > 0)
            throw new Exception($"minecart-vanilla ({failures.Count} failures):\n  - " + string.Join("\n  - ", failures));
    }
}
