using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace Terrarium3D.Tests;

public static class KingSlimeChecks
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private const int FloorY = 150; // MovementChecks.Flat
    private const float Dt = 1f / 60f;

    private static readonly List<string> Failed = new();
    private static Player3D Player => TerrariumSystem.Player;

    // A King Slime fight over terraced ground, then the rest of his rules, then
    // the Eye. Every broken rule is listed, not just the first one.
    public static void Run()
    {
        SyntheticWorld.Build();
        int mode = Main.GameMode;
        bool day = Main.dayTime;
        Failed.Clear();
        try
        {
            Fight(World3D.HomeZ + 0.5f, "HomeZ");
            Fight(20.5f, "z 20");
            Leaps();
            Slimes(expert: false);
            Slimes(expert: true);
            TeleportBehindWall();
            TeleportPick(40, 16f);
            TeleportPick(160, 3f);
            Buried();
            Despawn(dead: false);
            Despawn(dead: true);
            Eye();
        }
        finally
        {
            Main.GameMode = mode;
            Main.dayTime = day;
            Main.LocalPlayer.dead = false;
            foreach (NPC n in Main.npc) n.active = false;
            Enemy3D.Reset();
            World3D.Reset();
        }
        Checks.Assert(Failed.Count == 0, $"{Failed.Count} broken:\n  " + string.Join("\n  ", Failed));
    }

    private static void Expect(bool ok, string what)
    {
        if (!ok) Failed.Add(what);
    }

    // Snow terraces running along x, stepping up and down both in x and in depth.
    private static int Terrace(int x, int z) => (z / 3) % 4 + (x / 9) % 3;

    private static void Setup(bool terraces, Func<int, int, int, bool> extra = null)
    {
        typeof(MovementChecks).GetMethod("Flat", Any).Invoke(null, null);
        typeof(TerrariumSystem).GetProperty("Active3D", Any).SetValue(null, true);
        Main.rand = new Terraria.Utilities.UnifiedRandom(7);
        Main.GameMode = GameModeID.Normal;
        Main.dayTime = true;
        Main.slimeRain = false;
        for (int i = 0; i < Main.npc.Length; i++)
        {
            Main.npc[i] ??= new NPC();
            Main.npc[i].active = false;
        }
        Enemy3D.Reset();
        Main.LocalPlayer.dead = false;
        var xs = new List<int>(); var ys = new List<int>(); var zs = new List<int>();
        for (int x = 30; x < 450; x++)
            for (int z = 0; z < World3D.Depth; z++)
                for (int y = FloorY - 40; y < FloorY; y++)
                    if ((terraces && y >= FloorY - Terrace(x, z)) || (extra?.Invoke(x, y, z) ?? false))
                    {
                        xs.Add(x); ys.Add(y); zs.Add(z);
                    }
        if (xs.Count == 0)
            return;
        var blocks = new ushort[xs.Count];
        Array.Fill(blocks, (ushort)(TileID.SnowBlock + 1));
        World3D.ImportOverrides(xs.ToArray(), ys.ToArray(), zs.ToArray(), blocks);
    }

    // Off the vanilla slice even a flat world has hills: level the depths 4..40.
    private static void Level()
    {
        var xs = new List<int>(); var ys = new List<int>(); var zs = new List<int>(); var blocks = new List<ushort>();
        for (int x = 90; x < 350; x++)
            for (int z = 4; z <= 40; z++)
                for (int y = FloorY - 60; y < FloorY + 3; y++)
                {
                    xs.Add(x); ys.Add(y); zs.Add(z);
                    blocks.Add(y < FloorY ? (ushort)0 : (ushort)(TileID.SnowBlock + 1));
                }
        World3D.ImportOverrides(xs.ToArray(), ys.ToArray(), zs.ToArray(), blocks.ToArray());
    }

    private static void PlacePlayer(float x, float z)
    {
        int y = FloorY - 40;
        while (!World3D.IsSolid((int)x, y, (int)z)) y++;
        Player.Position = new Vector3(x, -y, z);
    }

    private static NPC Boss(float x)
    {
        var npc = new NPC
        {
            whoAmI = 0, active = true, type = NPCID.KingSlime, aiStyle = 15, boss = true,
            width = 98, height = 92, scale = 1.25f, life = 2000, lifeMax = 2000, damage = 40, timeLeft = 22500,
        };
        Main.npc[0] = npc;
        npc.Bottom = new Vector2(x * 16, FloorY * 16);
        return npc;
    }

    // The body he shows, a hair smaller so that resting on a face is not inside it.
    private static bool Inside(NPC n)
    {
        Vector3 p = Enemy3D.GetWorldBottom(n);
        float half = (n.type == NPCID.KingSlime ? n.width / 32f : Math.Min(n.width / 32f, 1.25f)) - 0.05f;
        float height = (n.type == NPCID.KingSlime ? n.height / 16f : Math.Min(n.height / 16f, 3f)) - 0.05f;
        for (int x = (int)MathF.Floor(p.X - half); x <= (int)MathF.Floor(p.X + half); x++)
            for (int y = (int)MathF.Floor(p.Y + 0.05f); y <= (int)MathF.Floor(p.Y + height); y++)
                for (int z = (int)MathF.Floor(p.Z - half); z <= (int)MathF.Floor(p.Z + half); z++)
                    if (World3D.IsSolid(x, -y - 1, z))
                        return true;
        return false;
    }

    private static float Across(NPC n)
    {
        Vector3 p = Enemy3D.GetWorldBottom(n);
        return Vector2.Distance(new Vector2(p.X, p.Z), new Vector2(Player.Position.X, Player.Position.Z));
    }

    private static void Step(int ticks)
    {
        for (int t = 0; t < ticks; t++) Enemy3D.Update(Dt, Player);
    }

    private static void Fight(float z, string label)
    {
        Setup(terraces: true);
        PlacePlayer(150.5f, z);
        NPC boss = Boss(185);
        float best = float.MaxValue;
        int inside = 0, leaps = 0;
        for (int t = 0; t < 40 * 60; t++)
        {
            float vy = boss.velocity.Y;
            Step(1);
            if (t > 0 && Inside(boss)) inside++;
            if (vy > -0.01f && boss.velocity.Y < -3f) leaps++;
            best = Math.Min(best, Across(boss));
        }
        Expect(inside == 0, $"{label}: inside terrain for {inside} of 2400 ticks");
        Expect(best < 8f, $"{label}: started 35 tiles away, never closer than {best:F1}");
        Expect(leaps >= 8, $"{label}: {leaps} leaps in 40 seconds");
    }

    // Vanilla's rhythm: two leaps, a short one, a high one. ai[2] is held at zero
    // so that his teleport, which his own height in the air feeds, stays out of it.
    private static void Leaps()
    {
        Setup(terraces: false);
        Level();
        PlacePlayer(150.5f, 20.5f);
        NPC boss = Boss(330);
        int rest = 0;
        float first = 0f;
        var jumps = new List<(int Speed, int Wait)>();
        for (int t = 0; t < 20 * 60 && jumps.Count < 8; t++)
        {
            boss.ai[2] = 0f;
            float vy = boss.velocity.Y;
            Step(1);
            if (t == 0) first = Across(boss);
            if (vy > -0.01f && boss.velocity.Y < -3f)
            {
                jumps.Add(((int)MathF.Round(0.3f - boss.velocity.Y), rest));
                rest = 0;
            }
            else if (boss.velocity.Y == 0f) rest++;
        }
        string pattern = string.Join(" ", jumps.Select(j => j.Speed));
        Expect(pattern == "8 8 6 13 8 8 6 13", $"leap speeds '{pattern}', vanilla is 8 8 6 13 twice");
        // Vanilla counts -120, -120, -120, -200 back up to zero, two a tick.
        string waits = string.Join(" ", jumps.Skip(1).Take(5).Select(j => j.Wait));
        bool timed = jumps.Count >= 6 && jumps.Skip(1).Take(5).Select((j, i) => Math.Abs(j.Wait - (i == 3 ? 100 : 60)) <= 3).All(b => b);
        Expect(timed, $"ticks on the ground between leaps '{waits}', vanilla is 60 60 60 100 60");
        // The player is at another depth: he closes in on x and z alike.
        Expect(Across(boss) < first - 60f && Math.Abs(Enemy3D.GetZ(boss) - Player.Position.Z) < 3f,
            $"after 8 leaps: {Across(boss):F0} of {first:F0} tiles left, z {Enemy3D.GetZ(boss):F1} against {Player.Position.Z}");
    }

    private static List<NPC> Minions() => Main.npc.Where(n => n.active && n.type != NPCID.KingSlime).ToList();

    private static void Slimes(bool expert)
    {
        Setup(terraces: true);
        Main.GameMode = expert ? GameModeID.Expert : GameModeID.Normal;
        PlacePlayer(150.5f, 30.5f);
        NPC boss = Boss(170);
        Step(180);
        string label = expert ? "Expert" : "Normal";
        Expect(Minions().Count == 0, $"{label}: {Minions().Count} slimes before any damage");

        int thresholds = 0, total = 0, wrongCount = 0, away = 0, buried = 0, spiked = 0, odd = 0, idle = 0;
        var sizes = new List<string>();
        var released = new List<NPC>();
        // 6% a hit: vanilla releases 1-3 slimes for every hit past 5% since the last release.
        for (int life = 1880; life > 0; life -= 120)
        {
            boss.life = life;
            var before = Minions();
            Vector3 at = Enemy3D.GetWorldBottom(boss);
            Step(1);
            var fresh = Minions().Except(before).ToList();
            thresholds++;
            total += fresh.Count;
            if (fresh.Count < 1 || fresh.Count > 3) wrongCount++;
            foreach (NPC n in fresh)
            {
                Vector3 p = Enemy3D.GetWorldBottom(n);
                if (Math.Abs(p.X - at.X) > 6f || Math.Abs(p.Z - at.Z) > 5f) away++;
                if (Inside(n)) buried++;
                if (n.type == NPCID.SlimeSpiked) spiked++;
                else if (n.type != NPCID.BlueSlime) odd++;
            }
            int width = (int)(98f * (life / 2000f * 0.5f + 0.75f));
            if (Math.Abs(boss.width - width) > 1) sizes.Add($"{life}hp {boss.width}px (vanilla {width})");

            // They come for the player, unhurt and in daylight.
            if (released.Count == 0 && fresh.Count > 0)
            {
                released.AddRange(fresh);
                NPC first = fresh[0];
                float from = Across(first), closest = from;
                for (int t = 0; t < 600; t++)
                {
                    Step(1);
                    closest = Math.Min(closest, Across(first));
                    if (first.active && Inside(first)) buried++;
                }
                if (from > 4f && closest > from - 3f) idle++;
            }
            foreach (NPC n in Minions()) if (!released.Contains(n)) n.active = false;
        }
        Expect(wrongCount == 0 && thresholds == 16, $"{label}: {total} slimes over {thresholds} releases, {wrongCount} not 1-3");
        Expect(away == 0, $"{label}: {away} slimes appeared away from him");
        Expect(buried == 0, $"{label}: slimes inside terrain {buried} times");
        Expect(odd == 0 && (expert ? spiked > 0 : spiked == 0), $"{label}: {spiked} spiked, {odd} of another type");
        Expect(idle == 0, $"{label}: a released slime did not come for the player");
        Expect(sizes.Count == 0, $"{label}: size {string.Join(", ", sizes.Take(3))}");
    }

    // Walled off: vanilla counts 300 ticks without sight, shrinks him for 60 and
    // brings him to the player, growing back over 30.
    private static void TeleportBehindWall()
    {
        Setup(terraces: false, (x, y, z) => x == 170);
        PlacePlayer(150.5f, 20.5f);
        NPC boss = Boss(195);
        int shrunk = 0, moved = -1, inside = 0, smallest = int.MaxValue;
        for (int t = 0; t < 700; t++)
        {
            Step(1);
            if (t > 0 && Inside(boss)) inside++;
            smallest = Math.Min(smallest, boss.width);
            if (boss.width < 98) shrunk++;
            if (moved < 0 && Enemy3D.GetWorldBottom(boss).X < 170) moved = t;
        }
        Expect(moved is > 320 and < 560, $"wall: crossed to the player at tick {moved}, vanilla about 360-420");
        Expect(smallest < 75 && boss.width == 122, $"wall: wind-up shrank him to {smallest}px, ended {boss.width}px");
        Expect(moved >= 0 && Across(boss) < 14f, $"wall: ended {Across(boss):F1} tiles from the player");
        Expect(inside == 0, $"wall: inside terrain for {inside} ticks");
    }

    // In sight, a due teleport lands him near the player; past 2000px, on the player.
    private static void TeleportPick(int tiles, float near)
    {
        Setup(terraces: false);
        Level();
        PlacePlayer(100.5f, 20.5f);
        NPC boss = Boss(100 + tiles);
        Step(30);
        boss.ai[2] = 300f;
        float closest = float.MaxValue;
        for (int t = 0; t < 95; t++)
        {
            Step(1);
            closest = Math.Min(closest, Across(boss));
        }
        Expect(boss.active && closest <= near, $"teleport from {tiles} tiles: active {boss.active}, came within {closest:F1}");
    }

    // Spawned, grown or built over: he is lifted out and keeps hopping.
    private static void Buried()
    {
        bool built = false;
        Setup(terraces: true);
        PlacePlayer(150.5f, 48.5f);
        NPC boss = Boss(175);
        Step(240);
        Vector3 p = Enemy3D.GetWorldBottom(boss);
        var xs = new List<int>(); var ys = new List<int>(); var zs = new List<int>();
        for (int x = (int)p.X - 6; x <= (int)p.X + 6; x++)
            for (int y = (int)-p.Y - 3; y < (int)-p.Y; y++)
                for (int z = Math.Max(0, (int)p.Z - 6); z <= (int)p.Z + 6 && z < World3D.Depth; z++)
                {
                    xs.Add(x); ys.Add(y); zs.Add(z);
                }
        var blocks = new ushort[xs.Count];
        Array.Fill(blocks, (ushort)(TileID.SnowBlock + 1));
        World3D.ImportOverrides(xs.ToArray(), ys.ToArray(), zs.ToArray(), blocks);
        built = Inside(boss);
        Step(1);
        bool freed = !Inside(boss);
        float from = Across(boss), closest = from;
        for (int t = 0; t < 900; t++)
        {
            Step(1);
            closest = Math.Min(closest, Across(boss));
        }
        Expect(built && freed, $"built over: was buried {built}, freed the next tick {freed}");
        Expect(closest < 8f || closest < from - 8f, $"built over: {from:F1} tiles away, never closer than {closest:F1}");
    }

    private static void Despawn(bool dead)
    {
        Setup(terraces: true);
        PlacePlayer(150.5f, 48.5f);
        NPC boss = Boss(175);
        Step(120);
        if (dead) Main.LocalPlayer.dead = true;
        else PlacePlayer(175.5f + 200f, 48.5f);
        int gone = -1;
        for (int t = 0; t < 300 && gone < 0; t++)
        {
            Step(1);
            if (!boss.active) gone = t;
        }
        string why = dead ? "player dead" : "200 tiles away";
        Expect(gone is >= 0 and <= 90, $"{why}: despawned at tick {gone}, vanilla after the 60 tick wind-up");
        Main.LocalPlayer.dead = false;
    }

    private static void Eye()
    {
        Setup(terraces: true);
        Main.dayTime = false;
        PlacePlayer(150.5f, 20.5f);
        var eye = new NPC
        {
            whoAmI = 0, active = true, type = NPCID.EyeofCthulhu, aiStyle = 4, boss = true, noGravity = true,
            noTileCollide = true, width = 100, height = 110, life = 2800, lifeMax = 2800, damage = 15, timeLeft = 22500,
        };
        Main.npc[0] = eye;
        eye.Bottom = new Vector2(190 * 16, (FloorY - 20) * 16);
        float closest = float.MaxValue;
        int servants = 0;
        for (int t = 0; t < 1200; t++)
        {
            Step(1);
            closest = Math.Min(closest, Vector3.Distance(Enemy3D.GetWorldCenter(eye), Player.Position));
            servants = Math.Max(servants, Main.npc.Count(n => n.active && n.type == NPCID.ServantofCthulhu));
        }
        Expect(closest < 6f && servants > 0, $"Eye: came within {closest:F1}, {servants} servants");
        Main.dayTime = true;
        float height = Enemy3D.GetWorldBottom(eye).Y;
        Step(300);
        float climbed = Enemy3D.GetWorldBottom(eye).Y - height;
        Expect(climbed > 30f && eye.timeLeft <= 10, $"Eye at day: climbed {climbed:F0} tiles, timeLeft {eye.timeLeft}");
    }
}
