using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;

namespace Terrarium3D.Tests;

// Vanilla projectiles in 3D, run through the real Projectile.NewProjectile / Update / Damage.
public static class ProjectileChecks
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private const int FloorY = 150; // MovementChecks.Flat
    private const int Shot = ProjectileID.EyeLaser; // hostile, straight, dies on tiles
    private const int Life = 500;
    private static bool done;
    private static Hook light, text;

    // Reflection, so the check also builds and reports on a tree without Projectile3D.
    private static readonly Type Projectiles = typeof(TerrariumSystem).Assembly.GetType("Terrarium3D.Projectile3D");
    private static float Home => World3D.HomeZ + 0.5f;

    private static float Depth(Projectile p)
        => Projectiles == null ? Home : (float)Projectiles.GetMethod("GetZ", Any).Invoke(null, new object[] { p });

    private static void Mode(bool threeD)
        => typeof(TerrariumSystem).GetProperty("Active3D", Any).SetValue(null, threeD);

    internal static void MuteLight(bool mute)
    {
        if (mute) light.Apply();
        else light.Undo();
    }

    internal static Player Setup()
    {
        typeof(MovementChecks).GetMethod("Flat", Any).Invoke(null, null);
        OpenAir();
        Main.gameMenu = false;
        Main.myPlayer = 0;
        Projectiles?.GetMethod("Reset", Any).Invoke(null, null);
        if (!done)
        {
            done = true;
            Projectiles?.GetMethod("InstallHooks", Any).Invoke(null, null);
            light = new Hook(typeof(Lighting).GetMethod("AddLight", new[] { typeof(int), typeof(int), typeof(float), typeof(float), typeof(float) }),
                new Action<Action<int, int, float, float, float>, int, int, float, float, float>((_, _, _, _, _, _) => { }));
            // Hurt writes the number over the player with a font.
            text = new Hook(typeof(CombatText).GetMethod("NewText", new[] { typeof(Rectangle), typeof(Color), typeof(string), typeof(bool), typeof(bool) }),
                new Func<Func<Rectangle, Color, string, bool, bool, int>, Rectangle, Color, string, bool, bool, int>((_, _, _, _, _, _) => Main.maxCombatText));
            // No mods are loaded: vanilla walks empty hook lists.
            foreach (string loader in new[] { "TileLoader", "BuffLoader", "PlayerLoader", "ItemLoader", "ProjectileLoader", "PrefixLoader", "NPCLoader", "EquipLoader", "WallLoader" })
            foreach (FieldInfo field in typeof(Main).Assembly.GetType("Terraria.ModLoader." + loader).GetFields(Any))
                if (field.IsStatic && field.Name.StartsWith("Hook") && field.FieldType.IsArray && field.GetValue(null) == null)
                    field.SetValue(null, Array.CreateInstance(field.FieldType.GetElementType(), 0));
            if (Main.GameViewMatrix == null)
            {
                var view = (Terraria.Graphics.SpriteViewMatrix)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Terraria.Graphics.SpriteViewMatrix));
                typeof(Terraria.Graphics.SpriteViewMatrix).GetField("_zoom", Any).SetValue(view, Vector2.One);
                Main.GameViewMatrix = view;
            }
        }
        var player = new Player { whoAmI = 0, active = true };
        Main.player[0] = player;
        return player;
    }

    // Outer layers grow their own hills (the valley rim): keep the shooting range empty above the floor.
    private static void OpenAir()
    {
        var xs = new List<int>();
        var ys = new List<int>();
        var zs = new List<int>();
        for (int x = 130; x <= 180; x++)
            for (int y = FloorY - 14; y < FloorY; y++)
                for (int z = World3D.HomeZ; z <= World3D.HomeZ + 40; z++)
                {
                    xs.Add(x);
                    ys.Add(y);
                    zs.Add(z);
                }
        World3D.ImportOverrides(xs.ToArray(), ys.ToArray(), zs.ToArray(), new ushort[xs.Count]);
    }

    // The 3D body and the hidden vanilla player where TerrariumSystem would keep them.
    private static void Stand(Player player, int tx, float z)
    {
        TerrariumSystem.Player.Position = new Vector3(tx + 0.5f, -FloorY, z);
        TerrariumSystem.Player.SyncToTerraria(player);
        player.statLife = player.statLifeMax = player.statLifeMax2 = Life;
        player.immune = false;
        player.immuneTime = 0;
        Array.Clear(player.hurtCooldowns, 0, player.hurtCooldowns.Length);
    }

    private static NPC Shooter(int tx)
    {
        var npc = Main.npc[5] = new NPC { whoAmI = 5, active = true, life = 100, width = 24, height = 40 };
        npc.Bottom = new Vector2(tx * 16 + 8, FloorY * 16);
        return npc;
    }

    private static void Clear()
    {
        foreach (Projectile p in Main.projectile)
            p.active = false;
    }

    // A shot aimed the way NPC AI aims: at the player's 2D centre.
    private static Projectile Aimed(Player player, NPC npc, float speed = 8f)
    {
        Vector2 aim = Vector2.Normalize(player.Center - npc.Center) * speed;
        return Main.projectile[Projectile.NewProjectile(new EntitySource_Parent(npc), npc.Center, aim, Shot, 30, 0f, 0)];
    }

    // A trap dart: no aim and no parent entity.
    private static Projectile Trap(int tx, Vector2 velocity)
        => Main.projectile[Projectile.NewProjectile(new EntitySource_Wiring(tx, FloorY - 2),
            new Vector2(tx * 16, FloorY * 16 - 21), velocity, Shot, 30, 0f, 0)];

    // Ticks until the shot is gone or has hurt the player. Returns the damage and where it was.
    private static (int Damage, float Z) Fly(Player player, Projectile p, int ticks = 120)
    {
        float z = Depth(p);
        for (int t = 0; t < ticks && p.active && player.statLife == Life; t++)
        {
            p.Update(p.whoAmI);
            z = Depth(p);
        }
        return (Life - player.statLife, z);
    }

    public static void Run()
    {
        var failures = new List<string>();
        void Check(bool ok, string what) { if (!ok) failures.Add(what); }
        Player player = Setup();
        const int px = 160;
        float away = Home + 20f;
        try
        {
            Mode(true);

            // 1. An aimed shot starts at its shooter's depth and reaches a player away from HomeZ.
            Stand(player, px, away);
            var shot = Aimed(player, Shooter(px - 15));
            Check(MathF.Abs(Depth(shot) - Home) < 0.01f, $"aimed shot starts at depth {Depth(shot):0.#}, shooter at {Home}");
            var hit = Fly(player, shot);
            Check(hit.Damage > 0 && MathF.Abs(hit.Z - away) < 1.5f,
                $"aimed shot: {hit.Damage} damage at depth {hit.Z:0.#}, player at {away}");

            // Drawn pointing where it travels: seen from the side it moves along, and mirrored from behind.
            if (Projectiles != null)
            {
                Clear();
                var arrow = Trap(px - 8, new Vector2(8f, 0f));
                arrow.rotation = MathHelper.PiOver2; // an upward sprite flying to +X
                float Angle(Vector3 right)
                {
                    object[] args = { arrow, right, 0f, false };
                    Projectiles.GetMethod("GetSpritePose", Any).Invoke(null, args);
                    return (float)args[2];
                }
                Check(MathF.Abs(Angle(Vector3.UnitX) - MathHelper.PiOver2) < 0.01f, $"front view angle {Angle(Vector3.UnitX)}");
                Check(MathF.Abs(MathF.Cos(Angle(-Vector3.UnitX) - MathHelper.PiOver2) + 1f) < 0.01f, $"back view angle {Angle(-Vector3.UnitX)}");
            }

            // Its 3D speed is vanilla's.
            Clear();
            Stand(player, px, away);
            shot = Aimed(player, Shooter(px - 15));
            shot.Update(shot.whoAmI);
            float z0 = Depth(shot);
            Vector2 p0 = shot.position;
            shot.Update(shot.whoAmI);
            float step = new Vector3(shot.position.X - p0.X, shot.position.Y - p0.Y, (Depth(shot) - z0) * 16f).Length();
            float expected = 8f * (1 + shot.extraUpdates);
            Check(MathF.Abs(step - expected) < 0.2f && Depth(shot) > z0, $"3D step {step:0.##} px/tick toward depth {Depth(shot) - z0:0.##}, vanilla {expected}");

            // 2. A shot passing at another depth does nothing; the same shot at its depth hurts.
            Clear();
            Stand(player, px, away);
            hit = Fly(player, Trap(px - 8, new Vector2(8f, 0f)), 40);
            Check(hit.Damage == 0, $"shot at depth {hit.Z:0.#} hurt a player at depth {away} ({hit.Damage} damage)");
            Clear();
            Stand(player, px, Home);
            Check(Fly(player, Trap(px - 8, new Vector2(8f, 0f)), 40).Damage > 0, "shot at the player's depth did no damage");

            // 3. A wall that exists only at other depths blocks the shot there: across Z, then across X.
            foreach (bool acrossZ in new[] { true, false })
            {
                Clear();
                int wallZ = World3D.HomeZ + 10;
                var cells = new List<(int X, int Y, int Z)>();
                for (int y = FloorY - 12; y < FloorY; y++)
                {
                    if (acrossZ)
                        for (int x = px - 20; x <= px + 5; x++)
                            cells.Add((x, y, wallZ));
                    else
                        for (int z = World3D.HomeZ + 1; z <= World3D.HomeZ + 30; z++)
                            cells.Add((px - 7, y, z));
                }
                foreach (var (x, y, z) in cells)
                    World3D.PlaceBlock(x, y, z, TileID.Stone);
                Check(World3D.IsSolid(cells[0].X, cells[0].Y, cells[0].Z), "fixture: wall not placed");
                Stand(player, px, away);
                shot = Aimed(player, Shooter(px - 15));
                hit = Fly(player, shot);
                string name = acrossZ ? "Z" : "X";
                Check(hit.Damage == 0 && !shot.active, $"wall across {name}: {hit.Damage} damage, projectile active={shot.active}");
                Check(acrossZ ? hit.Z < wallZ + 0.1f : shot.position.X < (px - 6) * 16,
                    $"wall across {name}: shot got to x={shot.position.X / 16f:0.#}, depth {hit.Z:0.#}");
                foreach (var (x, y, z) in cells)
                    World3D.MineBlock(x, y, z);
            }

            // 4. A reused slot inherits nothing.
            Clear();
            Stand(player, px, away);
            shot = Aimed(player, Shooter(px - 15));
            for (int t = 0; t < 5; t++)
                shot.Update(shot.whoAmI);
            Check(Depth(shot) > Home + 1f, $"aimed shot did not leave HomeZ: {Depth(shot):0.#}");
            int slot = shot.whoAmI;
            shot.active = false;
            var reused = Trap(px - 8, new Vector2(8f, 0f));
            Check(reused.whoAmI == slot, "fixture: slot not reused");
            for (int t = 0; t < 5; t++)
                reused.Update(slot);
            Check(MathF.Abs(Depth(reused) - Home) < 0.01f, $"reused slot sits at depth {Depth(reused):0.#}");

            // Nothing is allocated per projectile per tick once it is flying.
            Clear();
            Stand(player, px, away);
            var cruising = Main.projectile[Projectile.NewProjectile(new EntitySource_Parent(player),
                new Vector2((px - 8) * 16, FloorY * 16 - 40), new Vector2(0.05f, 0f), Shot, 30, 0f, 0)];
            cruising.Update(cruising.whoAmI);
            long Allocated()
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int t = 0; t < 100; t++)
                {
                    cruising.timeLeft = 600;
                    cruising.Update(cruising.whoAmI);
                }
                Check(cruising.active && MathF.Abs(Depth(cruising) - (Projectiles == null ? Home : away)) < 0.01f,
                    $"fixture: cruising shot active={cruising.active} at depth {Depth(cruising):0.#}");
                return GC.GetAllocatedBytesForCurrentThread() - before;
            }
            Allocated();
            long threeD = Allocated();
            Mode(false);
            Allocated();
            long twoD = Allocated();
            Check(threeD <= twoD, $"3D allocates {threeD} B per 100 ticks, 2D {twoD} B");

            // 5. 2D mode is vanilla: depth plays no part and the velocity is untouched.
            Clear();
            Stand(player, px, away);
            shot = Aimed(player, Shooter(px - 15));
            Vector2 velocity = shot.velocity;
            hit = Fly(player, shot);
            Check(hit.Damage > 0 && shot.velocity == velocity, $"2D mode: {hit.Damage} damage, velocity {velocity} -> {shot.velocity}");
        }
        finally
        {
            Mode(false);
            Clear();
        }
        Checks.Assert(failures.Count == 0, string.Join("\n  ", failures));
    }
}
