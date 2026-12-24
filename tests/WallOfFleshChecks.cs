using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using static Terrarium3D.Tests.BossArena;

namespace Terrarium3D.Tests;

// The Wall of Flesh through the game's own code, against vanilla: all it does in X/Y must be
// the same, and it must reach a player at any depth.
public static class WallOfFleshChecks
{
    public static void Run() => BossArena.Run(Fight, Hungry, Touches, TongueAndLeeches, Ends, Toggle, Body3D);

    private static NPC Wall(bool in3D, float z, bool expert = false, float life = 1f, float away = 30f)
    {
        Fresh(in3D, z, expert);
        Main.wofNPCIndex = -1;
        player.gross = true;
        player.tongued = false;
        NPC wall = Spawn(NPCID.WallofFlesh, new Vector3(-away, 5f, 0f));
        wall.life = (int)(wall.lifeMax * life);
        wall.velocity.X = 0f;
        return wall;
    }

    private static void Step(Action<Projectile> born = null)
    {
        Main.wofNPCIndex = -1; // Main.DoUpdate
        Tick(born ?? (_ => { }));
    }

    private static NPC[] Of(int type) => Main.npc.Where(n => n.active && n.type == type).ToArray();

    // The player walks ahead of it, at two depths in 3D.
    private static void Fight()
    {
        foreach (var (expert, life) in new[] { (false, 1f), (true, 0.4f) })
        {
            var runs = new (float X, float Y, int Eyes, int Hungry, int Lasers, float Speed, int Damage, float Aim, int Leeches)[3];
            for (int run = 0; run < 3; run++)
            {
                NPC wall = Wall(run > 0, Home + (run == 2 ? 25f : 0f), expert, life);
                ref var r = ref runs[run];
                r.Aim = 1f;
                float aim = 1f;
                int lasers = 0, damage = 0;
                float speed = 0f;
                for (int t = 0; t < 220; t++)
                {
                    Stand(new Vector3(wall.Center.X / 16f + 30f, Body.Position.Y, Body.Position.Z));
                    Step(p =>
                    {
                        if (p.type != ProjectileID.EyeLaser) return;
                        lasers++;
                        damage = p.damage;
                        Vector3 at = new(p.Center.X / 16f, -p.Center.Y / 16f, ThreeD ? Projectile3D.GetZ(p) : Home);
                        var v = new Vector3(p.velocity.X, -p.velocity.Y, ThreeD ? Projectile3D.GetVz(p) : 0f);
                        speed = MathF.Max(speed, v.Length());
                        aim = MathF.Min(aim, Vector3.Dot(Vector3.Normalize(v), Vector3.Normalize(Me - at)));
                    });
                    if (t == 5) // vanilla waits 10 seconds for the first volley
                        foreach (NPC eye in Of(NPCID.WallofFleshEye)) eye.localAI[1] = 600f;
                }
                r = (wall.Center.X, wall.Center.Y, Of(NPCID.WallofFleshEye).Length, Of(NPCID.TheHungry).Length, lasers, speed, damage, aim, Of(NPCID.LeechHead).Length);
                foreach (NPC eye in Of(NPCID.WallofFleshEye))
                    Expect(eye.realLife == wall.whoAmI && MathF.Abs(eye.Center.X - wall.Center.X) < 6f, "an eye left the wall");
                if (run == 2)
                    Expect(MathF.Abs(Enemy3D.GetZ(wall) - Body.Position.Z) < 1f, $"its face is {MathF.Abs(Enemy3D.GetZ(wall) - Body.Position.Z):0.0} tiles of depth from the player");
            }
            Console.WriteLine($"  {(expert ? "Expert" : "Normal")} {life:P0}: vanilla {runs[0]}\n    3D {runs[1]}\n    3D 25 deeper {runs[2]}");
            foreach (var r in runs.Skip(1))
            {
                Near("way it went", runs[0].X, r.X, 1f);
                Near("height", runs[0].Y, r.Y, 1f);
                Near("eyes", runs[0].Eyes, r.Eyes, 0);
                Near("Hungry", runs[0].Hungry, r.Hungry, 1);
                Near("lasers", runs[0].Lasers, r.Lasers, 2);
                Near("laser damage", runs[0].Damage, r.Damage, 0);
                Near("laser speed", runs[0].Speed, r.Speed, 0.1f);
                Expect(r.Lasers > 0 && r.Aim > 0.99f, $"{r.Lasers} lasers, aimed {r.Aim:0.00}");
            }
        }
    }

    private static void Hungry()
    {
        foreach (float deeper in new[] { 0f, 22f })
        {
            NPC wall = Wall(true, Home + deeper, away: 14f);
            int hurt = 0;
            float depth = 0f, far = 0f;
            for (int t = 0; t < 400; t++)
            {
                Stand(new Vector3(wall.Center.X / 16f + 12f, Body.Position.Y, Body.Position.Z));
                Step();
                hurt = Math.Max(hurt, Touch());
                foreach (NPC h in Of(NPCID.TheHungry))
                {
                    depth = MathF.Max(depth, MathF.Abs(Enemy3D.GetZ(h) - Enemy3D.GetZ(wall)));
                    if (t > 100) far = MathF.Max(far, Vector3.Distance(At(h), At(wall)));
                }
            }
            Console.WriteLine($"  Hungry, player {deeper:0} deeper: {hurt} damage, spread over {depth:0.0} tiles of depth, at most {far:0.0} from the mouth");
            Expect(hurt > 0, "no Hungry reaches the player");
            Expect(depth > 5f && far < 34f, $"the Hungry are {depth:0.0} deep and {far:0.0} far");
        }
    }

    private static void Touches()
    {
        foreach (float z in new[] { Home, Home + 30f, Home - 30f })
        {
            NPC wall = Wall(true, z, away: 14f);
            Step(); Step();
            Stand(new Vector3(wall.Center.X / 16f, Body.Position.Y, z));
            foreach (NPC n in Main.npc) n.damage = 0;
            typeof(Player).GetMethod("WOFTongue", Any).Invoke(player, null);
            Expect(player.statLife < Life, $"its flesh does not hurt at depth {z:0}");
        }
    }

    private static void TongueAndLeeches()
    {
        foreach (bool expert in new[] { false, true })
        {
            NPC wall = Wall(true, Home + 20f, expert);
            Step(); Step();
            Stand(new Vector3(wall.Center.X / 16f - 25f, Body.Position.Y, Home - 15f));
            player.tongued = true;
            int ticks = 0;
            float fastest = 0f;
            while (Body.Position.X < wall.Center.X / 16f + 11f && ticks++ < 400)
            {
                Vector3 before = Body.Position;
                Step();
                Body.Update(1f / 60f, 0f, 0f, false, false, false, player);
                fastest = MathF.Max(fastest, Vector3.Distance(before, Body.Position) * 16f);
            }
            Console.WriteLine($"  tongue: in front after {ticks} ticks at {fastest:0.0} px/tick, {MathF.Abs(Body.Position.Z - Enemy3D.GetZ(wall)):0.0} tiles of depth from its mouth");
            Expect(ticks < 200 && fastest <= (expert ? 22.1f : 11.1f) && MathF.Abs(Body.Position.Z - Enemy3D.GetZ(wall)) < 4f, "the tongue does not bring the player back");
            player.tongued = false;
        }
        NPC w = Wall(true, Home + 20f);
        Step();
        w.ai[1] = 2701f;
        for (int t = 0; t < 70; t++) Step();
        NPC leech = Of(NPCID.LeechHead).FirstOrDefault();
        Expect(leech != null, "no leech");
        if (leech == null) return;
        Expect(MathF.Abs(Enemy3D.GetZ(leech) - Enemy3D.GetZ(w)) < 3f, "a leech does not start at the mouth's depth");
        Stand(new Vector3(leech.Center.X / 16f + 20f, Body.Position.Y, Body.Position.Z - 10f));
        for (int t = 0; t < 90 && leech.active; t++) Step();
        Expect(!leech.active || MathF.Abs(Enemy3D.GetZ(leech) - Body.Position.Z) < 3f, $"a leech is {MathF.Abs(Enemy3D.GetZ(leech) - Body.Position.Z):0.0} tiles of depth from the player");
        foreach (NPC tail in Of(NPCID.LeechTail))
            Expect(MathF.Abs(Enemy3D.GetZ(tail) - Enemy3D.GetZ(Main.npc[(int)tail.ai[1]])) < 2f, "a leech is torn apart in depth");
    }

    private static void Ends()
    {
        NPC wall = Wall(true, Home);
        for (int t = 0; t < 10; t++) Step();
        NPC hungry = Of(NPCID.TheHungry)[3];
        float z = Enemy3D.GetZ(hungry);
        hungry.StrikeNPC(new NPC.HitInfo { Damage = 100000, SourceDamage = 100000, HitDirection = 1 });
        NPC loose = Of(NPCID.TheHungryII).FirstOrDefault();
        Expect(loose != null && MathF.Abs(Enemy3D.GetZ(loose) - z) < 1f, "a Hungry torn loose is not where it hung");
        int gone = 0;
        player.dead = true;
        while (wall.active && gone++ < 600) Step();
        player.dead = false;
        Console.WriteLine($"  player dead: gone after {gone} ticks");
        Expect(gone is > 170 and < 200, $"gone after {gone} ticks of the player's death, vanilla 180");
        wall = Wall(true, Home + 10f);
        for (int t = 0; t < 10; t++) Step();
        int life = wall.life;
        Of(NPCID.WallofFleshEye)[0].StrikeNPC(new NPC.HitInfo { Damage = 200, SourceDamage = 200, HitDirection = 1 });
        Expect(wall.life < life, "hurting an eye does not hurt the wall");
    }

    private static void Toggle()
    {
        NPC wall = Wall(true, Home + 15f);
        for (int t = 0; t < 60; t++) Step();
        float x = wall.Center.X;
        Enemy3D.Flatten();
        RangedChecks.Mode(false);
        ThreeD = false;
        Expect(MathF.Abs(wall.Center.X - x) < 1f, "it moves when 3D is switched off");
        for (int t = 0; t < 60; t++) Step();
        x = wall.Center.X;
        Enemy3D.Resume();
        RangedChecks.Mode(true);
        ThreeD = true;
        Step();
        Expect(MathF.Abs(wall.Center.X - x) < 20f && Of(NPCID.WallofFleshEye).Length == 2, "it is not the same wall back in 3D");
    }

    private static void Body3D()
    {
        NPC wall = Wall(true, Home + 5f);
        for (int t = 0; t < 40; t++) Step();
        float face = wall.Center.X / 16f;
        (int i0, int i1, int j0, int j1) = Enemy3D.FleshSpan(110f, 160f);
        // A plain strip, for its lumps alone.
        var plain = Enumerable.Repeat(Color.White, 98 * 140).ToArray();
        var strip = Enemy3D.Flesh(new Enemy3D.Dots(plain, new Rectangle(6, 140, 98, 140), 190, 420, 7))[0].Vertices;
        var used = new List<Vector3>();
        for (int i = i0; i < i1; i++)
            for (int j = j0; j < j1; j++)
                foreach (var v in strip)
                    used.Add(Vector3.Transform(v.Position, Enemy3D.FleshPlace(i, j, face, wall.direction)));
        Expect(used.Min(v => v.Z) < World3D.HellZMin && used.Max(v => v.Z) > World3D.HellZMax, "it does not fill the depth of hell");
        Expect(used.Min(v => v.Y) <= -160f && used.Max(v => v.Y) >= -110f, "it does not fill its height");
        Expect(used.All(v => (v.X - face) * wall.direction is > -0.01f and < 1.3f), "it bulges too far from where it hurts");
        Expect(strip.All(v => v.TextureCoordinate.X is > 0f and < 0.56f && v.TextureCoordinate.Y is > 0.33f and < 0.67f), "it shows more than flesh");
        // Its pictures look left; spun, the end they look to is closed.
        var disc = new Color[60 * 40];
        for (int y = 0; y < 40; y++)
            for (int x = 0; x < 60; x++)
                if ((x - 20) * (x - 20) + (y - 20) * (y - 20) < 400) disc[y * 60 + x] = Color.White;
        var spots = Enemy3D.EyeLeft(new Enemy3D.Dots(disc, new Rectangle(0, 40, 60, 40), 60, 80))[0].Vertices;
        Expect(spots.Min(v => v.Position.X) < 2f && spots.Max(v => v.Position.Z) > 8f
            && spots.All(v => v.TextureCoordinate.Y is > 0.5f and < 1f), "a ball that looks left is not one");
    }
}
