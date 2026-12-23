using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.ID;

namespace Terrarium3D;

internal static class QaBot3D
{
    private const string Root = @"D:\Documentos\My Games\Terraria\tModLoader\";
    private const string Trigger = Root + "Terrarium3D_qabot.txt";
    private const string Output = Root + "Terrarium3D_qa_shots";
    private const string ReportPath = Output + @"\qa_report.txt";
    private const double TimeoutSeconds = 220.0;

    internal static bool Enabled { get; private set; } = File.Exists(Trigger);

    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static int menuTicks;
    private static bool entering, prepared, drawn, refreshed, finishing;
    private static int stepIndex, tickCount, drawFrames;
    private static long lastTickStamp;
    private static double fpsMin = double.PositiveInfinity, fpsSum;
    private static int fpsCount;

    // Per-step scratch state.
    private static float startY, peakY, maxY, startX, qaStartY;
    private static int carved, chestIndex, trackX, trackY, torchTx, torchTy, torchZ;
    private static bool mounted, torchPlaced, weaponSpawned, qa3OffCenter, qa4OffCenter;
    private static BackgroundStyle origBackground;
    private static WeaponVfxStyle origWeapon;
    private static bool origGod, origFly, origInstant, origMining, origSmart, origPrism;
    private static float origMiningProgress, origPrismCharge, origPrismLength;
    private static Vector3 origPrismOrigin, origPrismDir;
    private static bool savedOriginals;

    private sealed class Step
    {
        public string Id;
        public string Shot; // null => functional test only
        public int WaitFrames;
        public int SpawnDelay; // weapon spawn: WaitFrames - SpawnDelay ticks in
    }

    private static Step[] steps;

    private static void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(Output);
            File.AppendAllText(ReportPath, $"{DateTime.Now:O} INFO {message}{Environment.NewLine}");
        }
        catch (Exception e) { Console.Error.WriteLine(e); }
    }

    private static void Report(string id, bool pass, string detail)
    {
        try
        {
            Directory.CreateDirectory(Output);
            File.AppendAllText(ReportPath,
                $"[{DateTime.Now:HH:mm:ss}] {(pass ? "PASS" : "FAIL")} {id} {detail}{Environment.NewLine}");
        }
        catch (Exception e) { Console.Error.WriteLine(e); }
    }

    private static void Skip(string id, string detail) => Report(id, false, "SKIP " + detail);

    private static void ResetFps()
    {
        fpsMin = double.PositiveInfinity;
        fpsSum = 0;
        fpsCount = 0;
        lastTickStamp = Clock.ElapsedTicks;
    }

    private static void SampleFps()
    {
        long now = Clock.ElapsedTicks;
        double elapsed = (now - lastTickStamp) / (double)Stopwatch.Frequency;
        lastTickStamp = now;
        if (elapsed > 0.0001 && elapsed < 1.0)
        {
            double fps = 1.0 / elapsed;
            if (fps < fpsMin) fpsMin = fps;
            fpsSum += fps;
            fpsCount++;
        }
    }

    private static string FpsDetail()
    {
        if (fpsCount == 0) return "fps=min:n/a avg:n/a samples:0";
        return $"fps=min:{fpsMin:F1} avg:{fpsSum / fpsCount:F1} samples:{fpsCount}";
    }

    private static void SaveOriginals()
    {
        if (savedOriginals) return;
        try
        {
            origBackground = TerrariumConfig.Instance?.BackgroundMode ?? BackgroundStyle.CloseDiorama;
            origWeapon = TerrariumConfig.Instance?.WeaponVfxMode ?? WeaponVfxStyle.AstraCreative3D;
            origGod = SandboxHooks.GodMode;
            origFly = SandboxHooks.FlyMode;
            origInstant = SandboxHooks.InstantMine;
            origMining = SandboxHooks.HasMiningTarget;
            origMiningProgress = SandboxHooks.MiningProgress;
            origSmart = SandboxHooks.SmartCursorActive;
            origPrism = SandboxHooks.LastPrismActive;
            origPrismCharge = SandboxHooks.LastPrismCharge;
            origPrismOrigin = SandboxHooks.LastPrismOrigin;
            origPrismDir = SandboxHooks.LastPrismDir;
            origPrismLength = SandboxHooks.LastPrismLength;
        }
        catch { }
        savedOriginals = true;
    }

    private static void RestoreOriginals()
    {
        if (!savedOriginals) return;
        try
        {
            var cfg = TerrariumConfig.Instance;
            if (cfg != null)
            {
                cfg.BackgroundMode = origBackground;
                cfg.WeaponVfxMode = origWeapon;
            }
        }
        catch { }
        try
        {
            SandboxHooks.GodMode = origGod;
            SandboxHooks.FlyMode = origFly;
            SandboxHooks.InstantMine = origInstant;
            SandboxHooks.HasMiningTarget = origMining;
            SandboxHooks.MiningProgress = origMiningProgress;
            SandboxHooks.SmartCursorActive = origSmart;
            SandboxHooks.LastPrismActive = origPrism;
            SandboxHooks.LastPrismCharge = origPrismCharge;
            SandboxHooks.LastPrismOrigin = origPrismOrigin;
            SandboxHooks.LastPrismDir = origPrismDir;
            SandboxHooks.LastPrismLength = origPrismLength;
        }
        catch { }
    }

    // First solid voxel from the sky at tx (HomeZ layer); feet Y = -solidTy.
    private static bool TryGround(int tx, out int solidTy)
    {
        solidTy = -1;
        if (tx < 0 || tx >= Main.maxTilesX) return false;
        for (int ty = 1; ty < Main.maxTilesY - 100; ty++)
        {
            if (World3D.IsSolid(tx, ty, World3D.HomeZ))
            {
                solidTy = ty;
                return true;
            }
        }
        return false;
    }

    private static bool TrySurfaceSpot(out Vector3 feetPos)
    {
        feetPos = Vector3.Zero;
        if (TryGround(Main.spawnTileX - 10, out int ty))
        {
            feetPos = new Vector3(Main.spawnTileX - 10 + 0.5f, -ty, World3D.HomeZ + 0.5f);
            return true;
        }
        feetPos = new Vector3(Main.spawnTileX + 0.5f, -Main.spawnTileY, World3D.HomeZ + 0.5f);
        return true;
    }

    private static Vector3 Forward(float yaw, float pitch)
    {
        var f = new Vector3(-MathF.Sin(yaw) * MathF.Cos(pitch), MathF.Sin(pitch), -MathF.Cos(yaw) * MathF.Cos(pitch));
        return f.LengthSquared() > 0.000001f ? Vector3.Normalize(f) : Vector3.UnitX;
    }

    private static void SetScene(Vector3 pos, float yaw, float pitch, CameraMode mode,
        BackgroundStyle? background = null, WeaponVfxStyle? weapon = null,
        bool clearLighting = false, double? time = null, bool? dayTime = null)
    {
        var camera = TerrariumSystem.Player;
        camera.Position = pos;
        camera.Velocity = Vector3.Zero;
        camera.Yaw = yaw;
        camera.FacingYaw = yaw;
        camera.Pitch = pitch;
        camera.OnGround = false;
        TerrariumSystem.SetCaptureCameraMode(mode);
        try
        {
            var cfg = TerrariumConfig.Instance;
            if (cfg != null)
            {
                if (background.HasValue) cfg.BackgroundMode = background.Value;
                if (weapon.HasValue) cfg.WeaponVfxMode = weapon.Value;
            }
        }
        catch { }
        if (time.HasValue)
        {
            Main.time = time.Value;
            if (dayTime.HasValue) Main.dayTime = dayTime.Value;
        }
        if (clearLighting)
        {
            try { Lighting.Clear(); } catch { }
        }
    }

    internal static void TickMenu()
    {
        if (!Enabled) return;
        try
        {
            if (Clock.Elapsed.TotalSeconds > TimeoutSeconds)
                throw new TimeoutException($"Timed out in menu after {Clock.Elapsed.TotalSeconds:F0}s");
            if (entering || !Main.gameMenu || Main.menuMode != 0 || ++menuTicks < 60) return;
            entering = true;
            Log("Starting QaBot");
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

    private static Step[] BuildSteps() => new Step[]
    {
        new() { Id = "QA1_LivingTree_NoTeleport" },
        new() { Id = "QA2_JumpHeight" },
        new() { Id = "QA3_BombCrater3D", Shot = "tour_bomb_crater.png", WaitFrames = 25 },
        new() { Id = "QA4_Cabin_Chest_Door", Shot = "tour_cabin_open_chest.png", WaitFrames = 25 },
        new() { Id = "QA5_Water_Swim_FPS", Shot = "tour_water_pool.png", WaitFrames = 25 },
        new() { Id = "QA6_Minecart_Ride", Shot = "tour_minecart.png", WaitFrames = 25 },
        new() { Id = "QA7_Depth36_Check" },
        new() { Id = "bg_01_close_diorama", Shot = "bg_01_close_diorama.png", WaitFrames = 20 },
        new() { Id = "bg_02_curved_horizon", Shot = "bg_02_curved_horizon.png", WaitFrames = 20 },
        new() { Id = "bg_03_elevated_parallax", Shot = "bg_03_elevated_parallax.png", WaitFrames = 20 },
        new() { Id = "tour_forest_36depth", Shot = "tour_forest_36depth.png", WaitFrames = 20 },
        new() { Id = "tour_thirdperson_behind", Shot = "tour_thirdperson_behind.png", WaitFrames = 20 },
        new() { Id = "tour_diorama_25d", Shot = "tour_diorama_25d.png", WaitFrames = 20 },
        new() { Id = "tour_snow_biome", Shot = "tour_snow_biome.png", WaitFrames = 20 },
        new() { Id = "tour_cave_torch", Shot = "tour_cave_torch.png", WaitFrames = 25 },
        new() { Id = "weapon_terrablade_original", Shot = "weapon_terrablade_original.png", WaitFrames = 20, SpawnDelay = 6 },
        new() { Id = "weapon_terrablade_astra", Shot = "weapon_terrablade_astra.png", WaitFrames = 20, SpawnDelay = 6 },
        new() { Id = "weapon_daedalus_original", Shot = "weapon_daedalus_original.png", WaitFrames = 20, SpawnDelay = 10 },
        new() { Id = "weapon_daedalus_astra", Shot = "weapon_daedalus_astra.png", WaitFrames = 20, SpawnDelay = 10 },
        new() { Id = "weapon_lastprism_original", Shot = "weapon_lastprism_original.png", WaitFrames = 20 },
        new() { Id = "weapon_lastprism_astra", Shot = "weapon_lastprism_astra.png", WaitFrames = 20 },
    };

    internal static bool TickWorld(TerrariumSystem system)
    {
        if (!Enabled || !entering || Main.gameMenu || Main.LocalPlayer?.active != true) return false;
        try
        {
            if (Clock.Elapsed.TotalSeconds > TimeoutSeconds)
                throw new TimeoutException($"Timed out at step {stepIndex}, tick {tickCount}");
            if (steps == null)
            {
                SaveOriginals();
                steps = BuildSteps();
                Directory.CreateDirectory(Output);
                File.WriteAllText(ReportPath, $"QaBot3D report started {DateTime.Now:O} Depth={World3D.Depth} HomeZ={World3D.HomeZ}{Environment.NewLine}");
            }
            var step = steps[stepIndex];
            SampleFps();
            if (!prepared)
            {
                PrepareStep(step);
                prepared = true;
                tickCount = 0;
                drawFrames = 0;
                refreshed = false;
                weaponSpawned = false;
                ResetFps();
                Log($"Preparing {step.Id}");
                return true;
            }
            tickCount++;
            if (step.Shot == null)
            {
                if (TickTest(step))
                    Advance();
            }
            else
            {
                TickShot(step);
                if (!refreshed && tickCount >= 15)
                {
                    system.RefreshCaptureMesh();
                    refreshed = true;
                }
                if (torchPlaced && step.Id == "tour_cave_torch")
                {
                    try { Lighting.AddLight(torchTx, torchTy, 1f, 0.95f, 0.8f); } catch { }
                }
                if (step.Id.StartsWith("weapon_"))
                    WeaponVfx3D.Update(1f / 60f);
            }
        }
        catch (Exception e)
        {
            Report(stepIdSafe(), false, $"exception {e.GetType().Name}: {e.Message}");
            Log(e.ToString());
            if (Clock.Elapsed.TotalSeconds > TimeoutSeconds) Finish(e); else Advance();
        }
        return true;
    }

    private static string stepIdSafe() => steps != null && stepIndex < steps.Length ? steps[stepIndex].Id : "?";

    private static void Advance()
    {
        prepared = false;
        drawn = false;
        if (++stepIndex >= steps.Length) Finish(null);
    }

    internal static void SceneDrawn()
    {
        drawn = Enabled && prepared && steps != null && stepIndex < steps.Length && steps[stepIndex].Shot != null;
    }

    internal static void CaptureAfterDraw(GraphicsDevice gd)
    {
        if (!Enabled || !drawn) return;
        drawn = false;
        var step = steps[stepIndex];
        if (++drawFrames < step.WaitFrames) return;
        try
        {
            int width = gd.PresentationParameters.BackBufferWidth;
            int height = gd.PresentationParameters.BackBufferHeight;
            var pixels = new Color[width * height];
            gd.GetBackBufferData(pixels);
            using (var texture = new Texture2D(gd, width, height))
            using (var stream = File.Create(Path.Combine(Output, step.Shot)))
            {
                texture.SetData(pixels);
                texture.SaveAsPng(stream, width, height);
            }
            Log($"Saved {step.Shot} ({width}x{height}) {FpsDetail()}");
            FinishStep(step);
            Advance();
        }
        catch (Exception e)
        {
            Report(step.Id, false, $"capture exception {e.GetType().Name}: {e.Message}");
            Advance();
        }
    }

    private static void Finish(Exception error)
    {
        if (finishing) return;
        finishing = true;
        Enabled = false;
        if (error != null) Report("QaBot", false, $"exception {error.GetType().Name}: {error.Message}");
        try { SandboxHooks.LastPrismActive = false; } catch { }
        try
        {
            var local = Main.LocalPlayer;
            if (local != null) local.chest = -1;
        }
        catch { }
        RestoreOriginals();
        try { File.Delete(Trigger); } catch (Exception e) { Log(e.ToString()); }
        Log($"Finished in {Clock.Elapsed.TotalSeconds:F1}s (world/player not saved)");
        try { Main.instance.Exit(); } catch { }
    }

    // ---- Functional tests ----

    private static bool TickTest(Step step)
    {
        var camera = TerrariumSystem.Player;
        var local = Main.LocalPlayer;
        switch (step.Id)
        {
            case "QA1_LivingTree_NoTeleport":
                if (tickCount == 1)
                {
                    if (!TryFindLivingTree(out int trunkX, out float feetY))
                    {
                        Skip(step.Id, "no LivingWood trunk >=6 above grass found");
                        return true;
                    }
                    camera.Position = new Vector3(trunkX - 1.5f, feetY, World3D.HomeZ + 0.5f);
                    camera.Velocity = Vector3.Zero;
                    camera.Yaw = -MathF.PI / 2f;
                    camera.FacingYaw = camera.Yaw;
                    camera.Pitch = 0f;
                    camera.OnGround = false;
                    startY = feetY;
                    maxY = feetY;
                    startX = camera.Position.X;
                    // stash trunkX in startX check via local field reuse: encode in qaStartY
                    qaStartY = trunkX;
                    return false;
                }
                camera.Update(1f / 60f, forwardInput: 1f, rightInput: 0f, jump: false, sprint: true);
                if (camera.Position.Y > maxY) maxY = camera.Position.Y;
                if (tickCount >= 46)
                {
                    bool pass = maxY - startY <= 1.5f && camera.Position.X < qaStartY;
                    Report(step.Id, pass,
                        $"maxYDelta={maxY - startY:F3} startY={startY:F3} maxY={maxY:F3} endX={camera.Position.X:F3} trunkX={qaStartY} {FpsDetail()}");
                    return true;
                }
                return false;
            case "QA2_JumpHeight":
                if (tickCount == 1)
                {
                    if (!TryFindFlat(out int tx, out int solidTy))
                    {
                        Skip(step.Id, "no flat surface near spawn");
                        return true;
                    }
                    camera.Position = new Vector3(tx + 0.5f, -solidTy, World3D.HomeZ + 0.5f);
                    camera.Velocity = Vector3.Zero;
                    camera.Yaw = -MathF.PI / 2f;
                    camera.FacingYaw = camera.Yaw;
                    camera.Pitch = 0f;
                    camera.OnGround = false;
                    return false;
                }
                if (tickCount <= 11)
                {
                    camera.Update(1f / 60f, 0f, 0f, jump: false, sprint: false);
                    return false;
                }
                if (tickCount == 12)
                {
                    startY = camera.Position.Y;
                    peakY = startY;
                    return false;
                }
                camera.Update(1f / 60f, 0f, 0f, jump: true, sprint: false);
                if (camera.Position.Y > peakY) peakY = camera.Position.Y;
                if (tickCount >= 52)
                {
                    Report(step.Id, peakY - startY >= 5.0f,
                        $"peakDelta={peakY - startY:F3} startY={startY:F3} peakY={peakY:F3} {FpsDetail()}");
                    return true;
                }
                return false;
            case "QA7_Depth36_Check":
                Report(step.Id, World3D.Depth >= 32, $"Depth={World3D.Depth} HomeZ={World3D.HomeZ}");
                return true;
            default:
                return true;
        }
    }

    private static bool TryFindLivingTree(out int trunkX, out float feetY)
    {
        trunkX = -1;
        feetY = 0;
        for (int distance = 0; distance <= 300; distance++)
        {
            foreach (int x in new[] { Main.spawnTileX - distance, Main.spawnTileX + distance })
            {
                if (x < 1 || x >= Main.maxTilesX - 1) continue;
                // Deepest LivingWood in column.
                int bottom = -1;
                for (int y = 1; y < Main.maxTilesY - 100; y++)
                {
                    if (Main.tile[x, y].HasTile && Main.tile[x, y].TileType == TileID.LivingWood)
                        bottom = y;
                    else if (bottom >= 0 && y > bottom + 1) break;
                }
                if (bottom < 0) continue;
                int height = 0;
                for (int y = bottom; y >= 0 && Main.tile[x, y].HasTile && Main.tile[x, y].TileType == TileID.LivingWood; y--)
                    height++;
                if (height < 6) continue;
                if (bottom + 1 >= Main.maxTilesY) continue;
                var below = Main.tile[x, bottom + 1];
                if (!below.HasTile || below.TileType is not (TileID.Grass or TileID.Dirt)) continue;
                // Ground at player tile (trunkX-2).
                if (!TryGround(x - 2, out int solidTy)) continue;
                trunkX = x;
                feetY = -solidTy;
                return true;
            }
        }
        return false;
    }

    private static bool TryFindFlat(out int tx, out int solidTy)
    {
        tx = -1;
        solidTy = -1;
        for (int distance = 0; distance <= 100; distance++)
        {
            foreach (int x in new[] { Main.spawnTileX - distance, Main.spawnTileX + distance })
            {
                if (!TryGround(x, out int ty)) continue;
                bool flat = true;
                for (int d = -2; d <= 2; d++)
                {
                    if (!TryGround(x + d, out int ty2) || ty2 != ty) { flat = false; break; }
                }
                if (!flat) continue;
                tx = x;
                solidTy = ty;
                return true;
            }
        }
        return false;
    }

    // ---- Shot preparation ----

    private static void PrepareStep(Step step)
    {
        var camera = TerrariumSystem.Player;
        var local = Main.LocalPlayer;
        switch (step.Id)
        {
            case "QA1_LivingTree_NoTeleport":
            case "QA2_JumpHeight":
            case "QA7_Depth36_Check":
                return; // handled in TickTest
            case "QA3_BombCrater3D":
            {
                int cx = Main.spawnTileX + 35;
                if (!TryGround(cx, out int cy))
                {
                    Skip(step.Id, $"no ground at {cx}");
                    SetScene(new Vector3(cx + 0.5f, -Main.spawnTileY, World3D.HomeZ + 0.5f),
                        -MathF.PI / 2f, -0.2f, CameraMode.FirstPerson, clearLighting: true, time: 27000, dayTime: true);
                    return;
                }
                carved = World3D.CarveSphereCrater(cx, cy, World3D.HomeZ, 3.6f);
                qa3OffCenter = !World3D.IsSolid(cx, cy, World3D.HomeZ + 2);
                Vector3 pos = TryGround(cx - 5, out int gy)
                    ? new Vector3(cx - 5 + 0.5f, -gy, World3D.HomeZ + 0.5f)
                    : new Vector3(cx - 5 + 0.5f, -cy, World3D.HomeZ + 0.5f);
                SetScene(pos, -MathF.PI / 2f, -0.2f, CameraMode.FirstPerson, clearLighting: true, time: 27000, dayTime: true);
                break;
            }
            case "QA4_Cabin_Chest_Door":
            {
                chestIndex = -1;
                qa4OffCenter = false;
                if (!TryFindCabin(out int chestX, out int chestY))
                {
                    Skip(step.Id, "no underground Containers with wall found");
                    TrySurfaceSpot(out var pos);
                    SetScene(pos, -MathF.PI / 2f, 0f, CameraMode.FirstPerson, clearLighting: true, time: 27000, dayTime: true);
                    break;
                }
                qa4OffCenter = MathF.Abs(World3D.GetPropZ(chestX, chestY, TileID.Containers) - (World3D.HomeZ + 0.5f)) > 0.5f;
                chestIndex = Chest.FindChestByGuessing(chestX, chestY);
                if (chestIndex < 0) chestIndex = Chest.FindChest(chestX, chestY);
                int floorTy = chestY + 1;
                while (floorTy < Main.maxTilesY && !WorldGen.SolidTile(chestX - 2, floorTy)) floorTy++;
                float feetY = floorTy < Main.maxTilesY ? -floorTy : -(chestY + 2);
                SetScene(new Vector3(chestX - 2.5f, feetY, World3D.HomeZ + 0.5f),
                    -MathF.PI / 2f, 0f, CameraMode.FirstPerson, clearLighting: true, time: 27000, dayTime: true);
                if (local != null && chestIndex >= 0) local.chest = chestIndex;
                break;
            }
            case "QA5_Water_Swim_FPS":
            {
                if (!TryFindWaterPool(out int px, out int py))
                {
                    Skip(step.Id, "no water pool LiquidAmount>=200 with open air above");
                    TrySurfaceSpot(out var fallbackPos);
                    SetScene(fallbackPos, -MathF.PI / 2f, -0.25f, CameraMode.FirstPerson, clearLighting: true, time: 27000, dayTime: true);
                    break;
                }
                Vector3 pos = TryGround(px - 4, out int gy)
                    ? new Vector3(px - 4 + 0.5f, -gy, World3D.HomeZ + 0.5f)
                    : new Vector3(px - 4 + 0.5f, -py, World3D.HomeZ + 0.5f);
                SetScene(pos, -MathF.PI / 2f, -0.3f, CameraMode.FirstPerson, clearLighting: true, time: 27000, dayTime: true);
                break;
            }
            case "QA6_Minecart_Ride":
            {
                mounted = false;
                if (!TryFindTrackRun(out trackX, out trackY))
                {
                    Skip(step.Id, "no MinecartTrack run >=6");
                    TrySurfaceSpot(out var pos);
                    SetScene(pos, -MathF.PI / 2f, 0f, CameraMode.FirstPerson, clearLighting: true, time: 27000, dayTime: true);
                    break;
                }
                camera.Position = new Vector3(trackX - 1.5f, -trackY, World3D.HomeZ + 0.5f);
                camera.Velocity = Vector3.Zero;
                camera.Yaw = -MathF.PI / 2f;
                camera.FacingYaw = camera.Yaw;
                camera.Pitch = 0f;
                camera.OnGround = false;
                TerrariumSystem.SetCaptureCameraMode(CameraMode.FirstPerson);
                try
                {
                    Main.time = 27000;
                    Main.dayTime = true;
                    Lighting.Clear();
                }
                catch { }
                var eye = camera.Position + new Vector3(0f, Player3D.EyeHeight, 0f);
                mounted = Minecart3D.TryMountNear(camera, eye, Forward(camera.Yaw, camera.Pitch));
                startX = camera.Position.X;
                break;
            }
            case "bg_01_close_diorama":
                TrySurfaceSpot(out var bg1);
                SetScene(bg1, -MathF.PI / 2f - 0.4f, -0.05f, CameraMode.FirstPerson,
                    background: BackgroundStyle.CloseDiorama, clearLighting: true, time: 27000, dayTime: true);
                break;
            case "bg_02_curved_horizon":
                TrySurfaceSpot(out var bg2);
                SetScene(bg2, -MathF.PI / 2f - 0.4f, -0.05f, CameraMode.FirstPerson,
                    background: BackgroundStyle.CurvedHorizonMist, clearLighting: true, time: 27000, dayTime: true);
                break;
            case "bg_03_elevated_parallax":
                TrySurfaceSpot(out var bg3);
                SetScene(bg3, -MathF.PI / 2f - 0.4f, -0.05f, CameraMode.FirstPerson,
                    background: BackgroundStyle.ElevatedClassicParallax, clearLighting: true, time: 27000, dayTime: true);
                break;
            case "tour_forest_36depth":
            {
                Vector3 pos;
                if (TryFindSunflower(out int sx, out int sy) && TryGround(sx - 4, out int gy))
                    pos = new Vector3(sx - 4 + 0.5f, -gy + 1.5f, 6.0f);
                else if (TrySurfaceSpot(out var fallback))
                    pos = new Vector3(fallback.X, fallback.Y + 1.5f, 6.0f);
                else
                    pos = new Vector3(Main.spawnTileX - 9.5f, -Main.spawnTileY + 1.5f, 6.0f);
                SetScene(pos, -MathF.PI / 2f, -0.35f, CameraMode.FirstPerson,
                    background: BackgroundStyle.CloseDiorama, clearLighting: true, time: 27000, dayTime: true);
                break;
            }
            case "tour_thirdperson_behind":
                TrySurfaceSpot(out var tp);
                SetScene(tp, -MathF.PI / 2f, -0.1f, CameraMode.ThirdPersonBehind,
                    background: BackgroundStyle.CloseDiorama, clearLighting: true, time: 27000, dayTime: true);
                break;
            case "tour_diorama_25d":
                TrySurfaceSpot(out var diorama);
                SetScene(diorama, -MathF.PI / 2f, 0f, CameraMode.Diorama25D,
                    background: BackgroundStyle.CloseDiorama, clearLighting: true, time: 27000, dayTime: true);
                break;
            case "tour_snow_biome":
            {
                if (TryFindSnow(out int snowX, out int snowY) && TryGround(snowX - 4, out int gy))
                    SetScene(new Vector3(snowX - 4 + 0.5f, -gy, World3D.HomeZ + 0.5f),
                        -MathF.PI / 2f, 0f, CameraMode.FirstPerson, clearLighting: true, time: 27000, dayTime: true);
                else
                {
                    Skip(step.Id, "no surface SnowBlock found");
                    TrySurfaceSpot(out var fallback);
                    SetScene(fallback, -MathF.PI / 2f, 0f, CameraMode.FirstPerson, clearLighting: true, time: 27000, dayTime: true);
                }
                break;
            }
            case "tour_cave_torch":
            {
                torchPlaced = false;
                if (!TryFindDryCave(out int cx, out int cy))
                {
                    Skip(step.Id, "no dry cave found");
                    TrySurfaceSpot(out var fallback);
                    SetScene(fallback, -MathF.PI / 2f, -0.18f, CameraMode.FirstPerson, clearLighting: true, time: 27000, dayTime: true);
                    break;
                }
                torchTx = cx + 2;
                torchTy = cy - 1;
                torchZ = World3D.HomeZ + 4;
                torchPlaced = World3D.PlaceProp(torchTx, torchTy, torchZ, TileID.Torches);
                if (!torchPlaced)
                {
                    torchZ = World3D.HomeZ + 3;
                    torchPlaced = World3D.PlaceProp(torchTx, torchTy, torchZ, TileID.Torches);
                }
                SetScene(new Vector3(cx + 0.5f, -cy, World3D.HomeZ + 0.5f),
                    -MathF.PI / 2f, -0.18f, CameraMode.FirstPerson, clearLighting: true, time: 27000, dayTime: true);
                break;
            }
            case "weapon_terrablade_original":
            case "weapon_daedalus_original":
            case "weapon_lastprism_original":
                PrepareWeapon(step, WeaponVfxStyle.TerrariaOriginal3D);
                break;
            case "weapon_terrablade_astra":
            case "weapon_daedalus_astra":
            case "weapon_lastprism_astra":
                PrepareWeapon(step, WeaponVfxStyle.AstraCreative3D);
                break;
            default:
                TrySurfaceSpot(out var any);
                SetScene(any, -MathF.PI / 2f, 0f, CameraMode.FirstPerson, clearLighting: true, time: 27000, dayTime: true);
                break;
        }
    }

    private static void PrepareWeapon(Step step, WeaponVfxStyle style)
    {
        TrySurfaceSpot(out var pos);
        SetScene(pos, -MathF.PI / 2f, 0f, CameraMode.FirstPerson,
            weapon: style, clearLighting: true, time: 50000, dayTime: false);
        WeaponVfx3D.Reset();
        if (step.Id.Contains("lastprism"))
        {
            var eye = TerrariumSystem.Player.Position + new Vector3(0f, Player3D.EyeHeight, 0f);
            var fwd = Forward(TerrariumSystem.Player.Yaw, TerrariumSystem.Player.Pitch);
            SandboxHooks.LastPrismActive = true;
            SandboxHooks.LastPrismCharge = 0.72f;
            SandboxHooks.LastPrismOrigin = eye + fwd * 0.8f - Vector3.Up * 0.25f;
            SandboxHooks.LastPrismDir = fwd;
            SandboxHooks.LastPrismLength = 32f;
        }
    }

    private static void TickShot(Step step)
    {
        var camera = TerrariumSystem.Player;
        var local = Main.LocalPlayer;
        if (step.Id == "QA6_Minecart_Ride")
        {
            if (mounted && tickCount <= 25 && local != null)
                Minecart3D.Update(1f / 60f, local, camera, 1f, jump: false, toggleMount: false);
        }
        else if (step.Id.StartsWith("weapon_") && !weaponSpawned && step.SpawnDelay > 0)
        {
            if (tickCount >= step.WaitFrames - step.SpawnDelay)
            {
                weaponSpawned = true;
                var eye = camera.Position + new Vector3(0f, Player3D.EyeHeight, 0f);
                var fwd = Forward(camera.Yaw, camera.Pitch);
                if (step.Id.Contains("terrablade"))
                    WeaponVfx3D.SpawnTerraWave(eye + fwd * 1.5f, fwd, 24f);
                else if (step.Id.Contains("daedalus"))
                    WeaponVfx3D.SpawnDaedalusVolley(eye + fwd * 10f + Vector3.Up * 12f, eye + fwd * 10f, fwd, ItemID.HolyArrow);
            }
        }
        else if (step.Id.StartsWith("weapon_") && !weaponSpawned && step.SpawnDelay == 0)
        {
            // Last Prism is a continuous state set in PrepareWeapon; nothing to spawn.
            weaponSpawned = true;
        }
        camera.SyncToTerraria(local);
    }

    private static void FinishStep(Step step)
    {
        var camera = TerrariumSystem.Player;
        var local = Main.LocalPlayer;
        switch (step.Id)
        {
            case "QA3_BombCrater3D":
                Report(step.Id, carved >= 15 && qa3OffCenter,
                    $"carved={carved} offCenterZ={qa3OffCenter} {FpsDetail()}");
                break;
            case "QA4_Cabin_Chest_Door":
                if (local != null) local.chest = -1;
                Report(step.Id, qa4OffCenter && chestIndex >= 0,
                    $"propZOffCenter={qa4OffCenter} chestIndex={chestIndex} {FpsDetail()}");
                break;
            case "QA5_Water_Swim_FPS":
                Report(step.Id, fpsCount > 0 && fpsMin >= 25,
                    $"{FpsDetail()} threshold=min>=25");
                break;
            case "QA6_Minecart_Ride":
                bool moved = MathF.Abs(camera.Position.X - startX) > 1.0f;
                Report(step.Id, mounted && moved,
                    $"mounted={mounted} dx={camera.Position.X - startX:F3} startX={startX:F3} endX={camera.Position.X:F3} {FpsDetail()}");
                try { Minecart3D.Dismount(camera, jumpOff: false); } catch { }
                break;
            case "weapon_lastprism_original":
            case "weapon_lastprism_astra":
                SandboxHooks.LastPrismActive = false;
                break;
            default:
                Report(step.Id, true, $"shot saved {step.Shot} {FpsDetail()}");
                break;
        }
    }

    // ---- Scanners ----

    private static bool TryFindCabin(out int chestX, out int chestY)
    {
        chestX = -1;
        chestY = -1;
        int y0 = (int)Main.worldSurface + 10;
        for (int y = y0; y < Main.maxTilesY - 200; y++)
        for (int x = 0; x < Main.maxTilesX; x++)
        {
            var t = Main.tile[x, y];
            if (t.HasTile && t.TileType == TileID.Containers && t.WallType != WallID.None)
            {
                chestX = x;
                chestY = y;
                return true;
            }
        }
        return false;
    }

    private static bool TryFindWaterPool(out int px, out int py)
    {
        px = -1;
        py = -1;
        int yMax = (int)Main.worldSurface + 20;
        if (yMax < 10) yMax = 10;
        for (int y = 1; y <= yMax && y < Main.maxTilesY - 1; y++)
        for (int d = 0; d <= 300; d++)
        foreach (int x in new[] { Main.spawnTileX - d, Main.spawnTileX + d })
        {
            if (x < 1 || x >= Main.maxTilesX - 1) continue;
            if (Main.tile[x, y].LiquidAmount < 200) continue;
            if (Main.tile[x, y - 1].HasTile || Main.tile[x, y - 1].LiquidAmount != 0) continue;
            px = x;
            py = y;
            return true;
        }
        return false;
    }

    private static bool TryFindTrackRun(out int trackX, out int trackY)
    {
        trackX = -1;
        trackY = -1;
        for (int y = (int)Main.worldSurface; y < Main.maxTilesY - 200; y++)
        {
            int run = 0;
            for (int x = 0; x < Main.maxTilesX; x++)
            {
                if (Main.tile[x, y].HasTile && Main.tile[x, y].TileType == TileID.MinecartTrack)
                {
                    if (++run >= 6)
                    {
                        trackX = x - run + 1;
                        trackY = y;
                        return true;
                    }
                }
                else
                    run = 0;
            }
        }
        return false;
    }

    private static bool TryFindSunflower(out int sx, out int sy)
    {
        sx = -1;
        sy = -1;
        int yMax = (int)Main.worldSurface + 5;
        for (int y = 1; y <= yMax && y < Main.maxTilesY - 1; y++)
        for (int d = 0; d <= 80; d++)
        foreach (int x in new[] { Main.spawnTileX - d, Main.spawnTileX + d })
        {
            if (x < 0 || x >= Main.maxTilesX) continue;
            if (Main.tile[x, y].HasTile && Main.tile[x, y].TileType == TileID.Sunflower)
            {
                sx = x;
                sy = y;
                return true;
            }
        }
        return false;
    }

    private static bool TryFindSnow(out int snowX, out int snowY)
    {
        snowX = -1;
        snowY = -1;
        int yMax = (int)Main.worldSurface + 5;
        for (int y = 1; y <= yMax && y < Main.maxTilesY - 1; y++)
        for (int d = 0; d <= 400; d++)
        foreach (int x in new[] { Main.spawnTileX - d, Main.spawnTileX + d })
        {
            if (x < 1 || x >= Main.maxTilesX - 1) continue;
            if (Main.tile[x, y].HasTile && Main.tile[x, y].TileType == TileID.SnowBlock
                && !Main.tile[x, y - 1].HasTile)
            {
                snowX = x;
                snowY = y;
                return true;
            }
        }
        return false;
    }

    private static bool TryFindDryCave(out int cx, out int cy)
    {
        cx = -1;
        cy = -1;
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
                if (WorldGen.SolidTile(x, roof))
                {
                    cx = x;
                    cy = y;
                    return true;
                }
        }
        return false;
    }
}
