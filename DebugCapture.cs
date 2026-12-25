using System;
using System.IO;
using System.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.ID;

namespace Terrarium3D;

internal static class DebugCapture
{
    private const string Root = @"D:\Documentos\My Games\Terraria\tModLoader\";
    private const string Trigger = Root + "Terrarium3D_autorun.txt";
    private const string Output = Root + "Terrarium3D_shots";
    private static readonly string[] Names = ["01_surface_fp.png", "02_surface_thirdperson.png",
        "03_surface_diorama25d.png", "04_cave_dark.png", "05_cave_torch.png"];
    internal static bool Enabled { get; private set; } = File.Exists(Trigger) || QaBot3D.Enabled;
    private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
    private static int menuTicks, shot, frames;
    private static bool entering, prepared, drawn, placed, refreshed;
    private static Point treeView, cave;
    private static float treePitch;

    private static void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(Output);
            File.AppendAllText(Path.Combine(Output, "capture.log"), $"{DateTime.Now:O} {message}{Environment.NewLine}");
        }
        catch (Exception e) { Console.Error.WriteLine(e); }
    }

    // Main.Update also runs during loading and when world simulation is paused.
    internal static void TickMenu()
    {
        if (QaBot3D.Enabled) { QaBot3D.TickMenu(); return; }
        if (!Enabled) return;
        try
        {
            if (Clock.Elapsed.TotalSeconds > 120)
                throw new TimeoutException($"Timed out at shot {shot + 1}, frame {frames}, menu {Main.menuMode}");
            if (entering || !Main.gameMenu || Main.menuMode != 0 || ++menuTicks < 60) return;
            entering = true;
            Log("Starting capture");
            Main.LoadPlayers();
            var player = Main.PlayerList.FirstOrDefault(p => Path.GetFileName(p.Path).Equals("1.plr", StringComparison.OrdinalIgnoreCase))
                ?? Main.PlayerList.First();
            player.SetAsActive();
            Main.LoadWorlds();
            var world = Main.WorldList.FirstOrDefault(w => Path.GetFileName(w.Path).Equals("Defecation_of_Hope.wld", StringComparison.OrdinalIgnoreCase))
                ?? Main.WorldList.First();
            world.SetAsActive();
            Log($"Loading {Path.GetFileName(player.Path)} / {Path.GetFileName(world.Path)}");
            Main.menuMode = 10;
            WorldGen.playWorld();
        }
        catch (Exception e) { Finish(e); }
    }

    internal static bool TickWorld(TerrariumSystem system)
    {
        if (QaBot3D.Enabled) return QaBot3D.TickWorld(system);
        if (!Enabled || !entering || Main.gameMenu || Main.LocalPlayer?.active != true) return false;
        try
        {
            Main.dayTime = true;
            Main.time = 27000;
            CameraMode capMode = shot switch
            {
                1 => CameraMode.ThirdPersonBehind,
                2 => CameraMode.Diorama25D,
                _ => CameraMode.FirstPerson
            };
            TerrariumSystem.SetCaptureCameraMode(capMode);
            var player = Main.LocalPlayer;
            var camera = TerrariumSystem.Player;
            if (!prepared)
            {
                if (shot == 1) FindTree();
                if (shot == 3)
                {
                    cave = FindCave();
                    Lighting.Clear();
                    player.selectedItem = 0;
                    if (TerrariumSystem.IsHoldingLightSource())
                        player.selectedItem = Enumerable.Range(1, 9).First(i => player.inventory[i].IsAir
                            || player.inventory[i].createTile != TileID.Torches && player.inventory[i].type != ItemID.Glowstick
                            && player.inventory[i].type != ItemID.StickyGlowstick && player.inventory[i].type != ItemID.Campfire
                            && player.inventory[i].type != ItemID.Flare);
                }
                if (shot == 4)
                {
                    int x = cave.X + 3, y = cave.Y - 1;
                    placed = WorldGen.PlaceTile(x, y, TileID.Torches, mute: true, forced: true);
                    if (!placed || !Main.tile[x, y].HasTile || Main.tile[x, y].TileType != TileID.Torches)
                        throw new InvalidOperationException("Torch placement failed");
                    int slot = Array.FindIndex(player.inventory, 0, 50, item => !item.IsAir && item.createTile == TileID.Torches);
                    if (slot >= 0) player.selectedItem = slot;
                }
                Point view = shot switch
                {
                    0 => new Point(Main.spawnTileX - 10, Main.spawnTileY),
                    1 or 2 => treeView,
                    _ => cave
                };
                camera.Position = new Vector3(view.X + 0.5f, -view.Y, World3D.Home(view.X, view.Y - 1) + 0.5f);
                camera.Velocity = Vector3.Zero;
                camera.Yaw = -MathHelper.PiOver2;
                camera.FacingYaw = camera.Yaw;
                camera.Pitch = shot == 1 ? -0.10f : shot >= 3 ? -0.18f : 0f;
                if (shot == 1)
                {
                    player.selectedItem = 0;
                    Vector3 aim = new Vector3(-MathF.Sin(camera.Yaw), -0.05f, -MathF.Cos(camera.Yaw));
                    Melee3D.TryAttack(player, camera, camera.Position + new Vector3(0f, Player3D.EyeHeight, 0f), Vector3.Normalize(aim), out _);
                }
                frames = 0;
                refreshed = false;
                prepared = true;
                Log($"Preparing {Names[shot]} at {view}");
            }
            // The same cave camera may have no held torch to trigger a mesh rebuild.
            // Resample lighting once after each teleport or temporary tile edit.
            if (!refreshed && frames >= 15)
            {
                system.RefreshCaptureMesh();
                refreshed = true;
            }
            camera.SyncToTerraria(player);
            if (shot == 1 && frames == 18)
            {
                Vector3 aim = new Vector3(-MathF.Sin(camera.Yaw), -0.05f, -MathF.Cos(camera.Yaw));
                Melee3D.TryAttack(player, camera, camera.Position + new Vector3(0f, Player3D.EyeHeight, 0f), Vector3.Normalize(aim), out _);
            }
            if (shot == 1)
                Melee3D.Update(1f / 60f, player, camera);
            if (placed) Lighting.AddLight(cave.X + 3, cave.Y - 1, 1f, 0.95f, 0.8f);
        }
        catch (Exception e) { Finish(e); }
        return true;
    }

    private static bool Tree(int x, int y) => Main.tile[x, y].HasTile && Main.tile[x, y].TileType == TileID.Trees;

    private static void FindTree()
    {
        for (int distance = 0; distance <= 60; distance++)
        foreach (int x in new[] { Main.spawnTileX - distance, Main.spawnTileX + distance })
        for (int y = Main.spawnTileY + 60; y >= Main.spawnTileY - 60; y--)
        {
            if (!Tree(x, y) || Tree(x, y + 1) || !Tree(x, y - 1) || !Tree(x, y - 2)) continue;
            int top = y;
            while (top > 1 && Tree(x, top - 1)) top--;
            int floor = y + 1;
            while (floor > y - 8 && WorldGen.SolidTile(x - 4, floor - 1)) floor--;
            treeView = new Point(x - 4, floor);
            treePitch = MathF.Atan2(floor - top - Player3D.EyeHeight, 4f) * 0.5f;
            return;
        }
        throw new InvalidOperationException("No tree near spawn");
    }

    private static Point FindCave()
    {
        for (int y = (int)Main.worldSurface + 16; y < Main.maxTilesY - 200; y++)
        for (int d = 0; d < Main.maxTilesX; d++)
        {
            int x = Main.spawnTileX + (d % 2 == 0 ? d / 2 : -(d + 1) / 2);
            if (x < 20 || x >= Main.maxTilesX - 24 || !WorldGen.SolidTile(x, y)) continue;
            bool clear = true;
            for (int i = x; clear && i <= x + 3; i++)
            {
                clear = WorldGen.SolidTile(i, y);
                for (int j = y - 3; clear && j < y; j++)
                    clear = !Main.tile[i, j].HasTile && Main.tile[i, j].LiquidAmount == 0;
            }
            if (!clear) continue;
            for (int roof = y - 4; roof >= y - 28; roof--)
                if (WorldGen.SolidTile(x, roof)) return new Point(x, y);
        }
        throw new InvalidOperationException("No dry cave with torch support");
    }

    internal static void SceneDrawn()
    {
        if (QaBot3D.Enabled) { QaBot3D.SceneDrawn(); return; }
        drawn = Enabled && prepared;
    }

    internal static void CaptureAfterDraw(GraphicsDevice gd)
    {
        if (QaBot3D.Enabled) { QaBot3D.CaptureAfterDraw(gd); return; }
        if (!Enabled || !drawn) return;
        drawn = false;
        if (++frames < (shot == 4 ? 30 : 25)) return;
        try
        {
            int width = gd.PresentationParameters.BackBufferWidth;
            int height = gd.PresentationParameters.BackBufferHeight;
            var pixels = new Color[width * height];
            gd.GetBackBufferData(pixels);
            using (var texture = new Texture2D(gd, width, height))
            using (var stream = File.Create(Path.Combine(Output, Names[shot])))
            {
                texture.SetData(pixels);
                texture.SaveAsPng(stream, width, height);
            }
            Log($"Saved {Names[shot]} ({width}x{height})");
            prepared = false;
            if (++shot == Names.Length) Finish(null);
        }
        catch (Exception e) { Finish(e); }
    }

    private static void Finish(Exception error)
    {
        Enabled = false;
        if (error != null) Log(error.ToString());
        try
        {
            if (placed && !Main.gameMenu && Main.tile[cave.X + 3, cave.Y - 1].TileType == TileID.Torches)
                WorldGen.KillTile(cave.X + 3, cave.Y - 1, noItem: true);
        }
        catch (Exception e) { Log(e.ToString()); }
        try { File.Delete(Trigger); }
        catch (Exception e) { Log(e.ToString()); }
        Log("Exiting");
        Main.instance.Exit();
    }
}
