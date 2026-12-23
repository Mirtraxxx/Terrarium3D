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
    private static float startY, peakY, maxY, startX, qaStartY, qa10StartY;
    private static int carved, chestIndex, trackX, trackY, torchTx, torchTy, torchZ, chestX, chestY, waterPx, waterPy, qa8Tx, qa8Ty, qa10Tx, qa10SolidTy, qa10TopTy, qa10BotTy, qa1Dir, qa4OpenSideDir;
    private static bool mounted, torchPlaced, weaponSpawned, qa3OffCenter, qa4OffCenter, qa4TorchPlaced, qa10Touching, qa10ClimbingTouching;
    private static string qa1WallType = "";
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
        int yStart = Math.Max(1, Main.spawnTileY - 90);
        for (int ty = yStart; ty < Main.maxTilesY - 100; ty++)
        {
            if (!World3D.IsSolid(tx, ty, World3D.HomeZ)) continue;
            int solidBelow = 0;
            for (int d = 1; d <= 6 && ty + d < Main.maxTilesY; d++)
                if (World3D.IsSolid(tx, ty + d, World3D.HomeZ)) solidBelow++;
            if (solidBelow < 4) continue;
            solidTy = ty;
            return true;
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
    // Yaw/pitch whose Forward() points from `from` toward `target`.
    private static void AimYawPitch(Vector3 from, Vector3 target, out float yaw, out float pitch)
    {
        Vector3 delta = target - from;
        float len = delta.Length();
        if (len < 0.000001f) { yaw = -MathF.PI / 2f; pitch = 0f; return; }
        pitch = Math.Clamp(MathF.Asin(Math.Clamp(delta.Y / len, -1f, 1f)), -1.5f, 1.5f);
        yaw = MathF.Atan2(-delta.X, -delta.Z);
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
        new() { Id = "QA5_Water_Swim_FPS", Shot = "tour_water_pool.png", WaitFrames = 55 },
        new() { Id = "tour_underwater", Shot = "tour_underwater.png", WaitFrames = 24 },
        new() { Id = "QA6_Minecart_Ride", Shot = "tour_minecart.png", WaitFrames = 25 },
        new() { Id = "QA7_Depth36_Check" },
        new() { Id = "QA8_ProgressiveMining_Cracks", Shot = "tour_mining_cracks.png", WaitFrames = 20 },
        new() { Id = "QA9_SmartCursor_Toggle" },
        new() { Id = "QA10_Rope_Climb" },
        new() { Id = "bg_01_close_diorama", Shot = "bg_01_close_diorama.png", WaitFrames = 20 },
        new() { Id = "bg_02_curved_horizon", Shot = "bg_02_curved_horizon.png", WaitFrames = 20 },
        new() { Id = "bg_03_elevated_parallax", Shot = "bg_03_elevated_parallax.png", WaitFrames = 20 },
        new() { Id = "tour_forest_36depth", Shot = "tour_forest_36depth.png", WaitFrames = 20 },
        new() { Id = "tour_thirdperson_behind", Shot = "tour_thirdperson_behind.png", WaitFrames = 20 },
        new() { Id = "tour_diorama_25d", Shot = "tour_diorama_25d.png", WaitFrames = 20 },
        new() { Id = "tour_snow_biome", Shot = "tour_snow_biome.png", WaitFrames = 20 },
        new() { Id = "tour_cave_torch", Shot = "tour_cave_torch.png", WaitFrames = 25 },
        new() { Id = "weapon_terrablade_original", Shot = "weapon_terrablade_original.png", WaitFrames = 20, SpawnDelay = 7 },
        new() { Id = "weapon_terrablade_astra", Shot = "weapon_terrablade_astra.png", WaitFrames = 20, SpawnDelay = 7 },
        new() { Id = "weapon_daedalus_original", Shot = "weapon_daedalus_original.png", WaitFrames = 22, SpawnDelay = 12 },
        new() { Id = "weapon_daedalus_astra", Shot = "weapon_daedalus_astra.png", WaitFrames = 22, SpawnDelay = 12 },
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
                TickShot(step, system);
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
                    if (!TryFindLivingTree(out int trunkX, out float feetY, out int dir, out string wallType))
                    {
                        Skip(step.Id, "no surface LivingWood trunk >=6 above feet found");
                        return true;
                    }
                    qa1Dir = dir;
                    qa1WallType = wallType;
                    if (dir < 0)
                    {
                        camera.Position = new Vector3(trunkX + 1.5f, feetY, World3D.HomeZ + 0.5f);
                        camera.Yaw = MathF.PI / 2f;
                    }
                    else
                    {
                        camera.Position = new Vector3(trunkX - 1.5f, feetY, World3D.HomeZ + 0.5f);
                        camera.Yaw = -MathF.PI / 2f;
                    }
                    camera.Velocity = Vector3.Zero;
                    camera.FacingYaw = camera.Yaw;
                    camera.Pitch = 0f;
                    camera.OnGround = false;
                    startX = camera.Position.X;
                    qaStartY = trunkX;
                    return false;
                }
                if (tickCount <= 6)
                {
                    camera.Update(1f / 60f, forwardInput: 0f, rightInput: 0f, jump: false, sprint: false);
                    return false;
                }
                if (tickCount == 7)
                {
                    startY = camera.Position.Y;
                    maxY = startY;
                }
                camera.Update(1f / 60f, forwardInput: 1f, rightInput: 0f, jump: false, sprint: true);
                if (camera.Position.Y > maxY) maxY = camera.Position.Y;
                if (tickCount >= 51)
                {
                    bool sideOk = qa1Dir < 0 ? camera.Position.X > qaStartY : camera.Position.X < qaStartY;
                    bool pass = maxY - startY <= 0.5f && sideOk;
                    Report(step.Id, pass,
                        $"wallType={qa1WallType} dir={qa1Dir} maxYDelta={maxY - startY:F3} startY={startY:F3} maxY={maxY:F3} endX={camera.Position.X:F3} trunkX={qaStartY} {FpsDetail()}");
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
            case "QA9_SmartCursor_Toggle":
                SandboxHooks.SmartCursorActive = true;
                bool readBack = SandboxHooks.SmartCursorActive;
                SandboxHooks.SmartCursorActive = false;
                bool restored = !SandboxHooks.SmartCursorActive;
                bool sprintReadable = false;
                bool sprintValue = false;
                try
                {
                    var cfg = TerrariumConfig.Instance;
                    sprintReadable = cfg != null;
                    sprintValue = cfg?.AllowSprint ?? false;
                }
                catch { }
                Report(step.Id, readBack && restored && sprintReadable,
                    $"smartCursorReadBack={readBack} restored={restored} allowSprintReadable={sprintReadable} allowSprint={sprintValue} {FpsDetail()}");
                return true;
            case "QA10_Rope_Climb":
                if (tickCount == 1)
                {
                    if (!TryFindFlatForest(out int tx, out int solidTy))
                    {
                        Skip(step.Id, "no flat Forest ground with open air column");
                        return true;
                    }
                    qa10TopTy = solidTy - 1;
                    qa10BotTy = solidTy - 5;
                    for (int y = qa10TopTy; y >= qa10BotTy; y--)
                        World3D.PlaceProp(tx, y, World3D.HomeZ, TileID.Rope);
                    qa10Tx = tx;
                    qa10SolidTy = solidTy;
                    qa10ClimbingTouching = false;
                    camera.Position = new Vector3(tx + 0.5f, -solidTy + 0.35f, World3D.HomeZ + 0.5f);
                    camera.Velocity = Vector3.Zero;
                    camera.Yaw = -MathF.PI / 2f;
                    camera.FacingYaw = camera.Yaw;
                    camera.Pitch = 0f;
                    camera.OnGround = false;
                    qa10StartY = camera.Position.Y;
                    qa10Touching = camera.IsTouchingRope();
                    return false;
                }
                camera.Update(1f / 60f, 0f, 0f, jump: true, sprint: false);
                if (tickCount > 1) qa10ClimbingTouching |= camera.IsTouchingRope();
                if (tickCount >= 21)
                {
                    float climbDelta = camera.Position.Y - qa10StartY;
                    bool pass = qa10Touching && qa10ClimbingTouching && climbDelta >= 1.5f;
                    for (int y = qa10TopTy; y >= qa10BotTy; y--)
                        World3D.MineOverrideProp(qa10Tx, y, World3D.HomeZ);
                    Report(step.Id, pass,
                        $"touchingRope={qa10Touching} duringTouching={qa10ClimbingTouching} climbDelta={climbDelta:F3} startY={qa10StartY:F3} endY={camera.Position.Y:F3} tx={qa10Tx} solidTy={qa10SolidTy} topTy={qa10TopTy} botTy={qa10BotTy} {FpsDetail()}");
                    return true;
                }
                return false;
            default:
                return true;
        }
    }

    private static bool TryFindLivingTree(out int trunkX, out float feetY, out int dir, out string wallType)
    {
        trunkX = -1;
        feetY = 0;
        dir = 1;
        wallType = "";
        bool TryCandidate(int x, int approachDir, bool requireLivingWood, out int feetTyOut)
        {
            feetTyOut = -1;
            if (!TryGround(x - 2 * approachDir, out int feetTy)) return false;
            if (feetTy >= (int)Main.worldSurface + 25 || feetTy - 6 < 0) return false;
            int livingWoodCount = 0;
            for (int y = feetTy - 1; y >= feetTy - 6; y--)
            {
                if (!World3D.IsSolid(x, y, World3D.HomeZ)) return false;
                if (y >= 0 && y < Main.maxTilesY && Main.tile[x, y].HasTile && Main.tile[x, y].TileType == TileID.LivingWood)
                    livingWoodCount++;
            }
            if (requireLivingWood && livingWoodCount < 3) return false;
            if (!World3D.IsSolid(x - approachDir, feetTy, World3D.HomeZ)) return false;
            for (int y = feetTy - 1; y >= feetTy - 4; y--)
                if (World3D.IsSolid(x - approachDir, y, World3D.HomeZ) || World3D.IsSolid(x - 2 * approachDir, y, World3D.HomeZ))
                    return false;
            feetTyOut = feetTy;
            return true;
        }
        for (int pass = 0; pass < 2; pass++)
        {
            bool requireLivingWood = pass == 0;
            for (int distance = 0; distance <= Main.maxTilesX / 2; distance++)
            {
                foreach (int x in new[] { Main.spawnTileX - distance, Main.spawnTileX + distance })
                {
                    if (x < 2 || x >= Main.maxTilesX - 1) continue;
                    foreach (int approachDir in new[] { 1, -1 })
                    {
                        if (!TryCandidate(x, approachDir, requireLivingWood, out int feetTy)) continue;
                        trunkX = x;
                        feetY = -feetTy;
                        dir = approachDir;
                        wallType = requireLivingWood ? "LivingWood" : "SurfaceWall";
                        return true;
                    }
                }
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

    private static bool TryFindForestSpot(out int fx, out int gy)
        => TryFindForestSpotNear(Main.spawnTileX, out fx, out gy);

    private static bool TryFindForestSpotNear(int anchor, out int fx, out int gy)
    {
        fx = -1;
        gy = -1;
        int yStart = Math.Max(1, Main.spawnTileY - 90);
        int yMax = (int)Main.worldSurface + 15;
        if (yMax < yStart) yMax = yStart;
        for (int distance = 0; distance <= 900; distance++)
        {
            foreach (int x in new[] { anchor - distance, anchor + distance })
            {
                if (x < 1 || x >= Main.maxTilesX - 1) continue;
                for (int y = yStart; y <= yMax && y < Main.maxTilesY; y++)
                {
                    if (!Main.tile[x, y].HasTile || Main.tile[x, y].TileType != TileID.Grass) continue;
                    if (!World3D.IsSolid(x, y, World3D.HomeZ)) continue;
                    if (y > 0 && Main.tile[x, y - 1].HasTile) continue;
                    int solidBelow = 0;
                    for (int d = 1; d <= 6 && y + d < Main.maxTilesY; d++)
                        if (World3D.IsSolid(x, y + d, World3D.HomeZ)) solidBelow++;
                    if (solidBelow < 4) continue;
                    fx = x;
                    gy = y;
                    return true;
                }
            }
        }
        return false;
    }

    private static bool TryFindFlatForest(out int tx, out int solidTy)
    {
        tx = -1;
        solidTy = -1;
        for (int distance = 0; distance <= 900; distance++)
        {
            foreach (int x in new[] { Main.spawnTileX - distance, Main.spawnTileX + distance })
            {
                if (!TryGround(x, out int ty)) continue;
                if (!Main.tile[x, ty].HasTile || Main.tile[x, ty].TileType != TileID.Grass) continue;
                bool ok = true;
                for (int d = -2; d <= 2 && ok; d++)
                    ok = TryGround(x + d, out int ty2) && ty2 == ty;
                if (!ok) continue;
                for (int y = ty - 1; y >= ty - 5 && ok; y--)
                    ok = y >= 0 && !World3D.IsSolid(x, y, World3D.HomeZ);
                if (!ok) continue;
                tx = x;
                solidTy = ty;
                return true;
            }
        }
        return false;
    }

    private static bool TryFindOpenForestSpot(out int fx, out int gy)
    {
        fx = -1;
        gy = -1;
        int yStart = Math.Max(1, Main.spawnTileY - 90);
        int yMax = (int)Main.worldSurface + 15;
        if (yMax < yStart) yMax = yStart;
        for (int distance = 0; distance <= 900; distance++)
        {
            foreach (int x in new[] { Main.spawnTileX - distance, Main.spawnTileX + distance })
            {
                if (x < 6 || x >= Main.maxTilesX - 2) continue;
                for (int y = yStart; y <= yMax && y < Main.maxTilesY; y++)
                {
                    if (!Main.tile[x, y].HasTile || Main.tile[x, y].TileType != TileID.Grass) continue;
                    if (!World3D.IsSolid(x, y, World3D.HomeZ)) continue;
                    if (y > 0 && Main.tile[x, y - 1].HasTile) continue;
                    int solidBelow = 0;
                    for (int d = 1; d <= 6 && y + d < Main.maxTilesY; d++)
                        if (World3D.IsSolid(x, y + d, World3D.HomeZ)) solidBelow++;
                    if (solidBelow < 4) continue;
                    bool treeFree = true;
                    for (int cx = x - 6; cx <= x + 2 && treeFree; cx++)
                        for (int cy = y - 12; cy < y && treeFree; cy++)
                            if (cy >= 0 && cx >= 0 && cx < Main.maxTilesX
                                && Main.tile[cx, cy].HasTile && Main.tile[cx, cy].TileType == TileID.Trees)
                                treeFree = false;
                    if (!treeFree) continue;
                    fx = x;
                    gy = y;
                    return true;
                }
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
            case "QA9_SmartCursor_Toggle":
            case "QA10_Rope_Climb":
                return; // handled in TickTest
            case "QA3_BombCrater3D":
            {
                int cx;
                int cy;
                if (TryFindForestSpotNear(Main.spawnTileX - 28, out int fx, out int gy))
                {
                    cx = fx;
                    cy = gy;
                }
                else if (TryGround(Main.spawnTileX - 25, out int gy2))
                {
                    cx = Main.spawnTileX - 25;
                    cy = gy2;
                }
                else
                {
                    Skip(step.Id, "no Forest ground near spawn-28");
                    SetScene(new Vector3(Main.spawnTileX - 25 + 0.5f, -Main.spawnTileY, World3D.HomeZ + 0.5f),
                        -MathF.PI / 2f, -0.2f, CameraMode.FirstPerson, clearLighting: true, time: 27000, dayTime: true);
                    return;
                }
                carved = World3D.CarveSphereCrater(cx, cy, World3D.HomeZ, 3.8f);
                qa3OffCenter = !World3D.IsSolid(cx, cy, World3D.HomeZ + 2);
                SetScene(new Vector3(cx - 7.5f, -cy + 3.2f, World3D.HomeZ + 3.5f),
                    -MathF.PI / 2f + 0.38f, -0.48f, CameraMode.FirstPerson, clearLighting: true, time: 27000, dayTime: true);
                SandboxHooks.FlyMode = true;
                break;
            }
            case "QA4_Cabin_Chest_Door":
            {
                chestIndex = -1;
                qa4OffCenter = false;
                chestX = -1;
                chestY = -1;
                qa4OpenSideDir = -1;
                qa4TorchPlaced = false;
                if (!TryFindCabin(out int foundX, out int foundY, out int foundSide))
                {
                    Skip(step.Id, "no underground Containers with wall found");
                    TrySurfaceSpot(out var pos);
                    SetScene(pos, -MathF.PI / 2f, 0f, CameraMode.FirstPerson, clearLighting: true, time: 27000, dayTime: true);
                    break;
                }
                chestX = foundX;
                chestY = foundY;
                qa4OpenSideDir = foundSide;
                var scan = new System.Collections.Generic.List<string>();
                for (int sx = chestX - 3; sx <= chestX + 3; sx++)
                for (int sy = chestY - 2; sy <= chestY + 1; sy++)
                {
                    if (sx < 0 || sx >= Main.maxTilesX || sy < 0 || sy >= Main.maxTilesY) continue;
                    var t = Main.tile[sx, sy];
                    if (!t.HasTile && t.WallType == Terraria.ID.WallID.None && t.LiquidAmount == 0) continue;
                    scan.Add($"({sx},{sy}) type={t.TileType} wall={t.WallType} liquid={t.LiquidAmount} hasTile={t.HasTile}");
                }
                Log($"QA4 cabin scan chest=({chestX},{chestY}) openSideDir={qa4OpenSideDir}: {(scan.Count == 0 ? "(none)" : string.Join("; ", scan))}");
                qa4OffCenter = MathF.Abs(World3D.GetPropZ(chestX, chestY, TileID.Containers) - (World3D.HomeZ + 0.5f)) > 0.5f;
                chestIndex = Chest.FindChestByGuessing(chestX, chestY);
                if (chestIndex < 0) chestIndex = Chest.FindChest(chestX, chestY);
                qa4TorchPlaced = World3D.PlaceProp(chestX - 1, chestY - 1, World3D.HomeZ, TileID.Torches);
                int floorTy = chestY + 1;
                while (floorTy < Main.maxTilesY && !WorldGen.SolidTile(chestX - 2, floorTy)) floorTy++;
                float feetY = floorTy < Main.maxTilesY ? -floorTy : -(chestY + 2);
                float chestZ = World3D.GetPropZ(chestX, chestY, TileID.Containers);
                var camPos = new Vector3(qa4OpenSideDir < 0 ? chestX - 2.6f : chestX + 3.6f, feetY, World3D.HomeZ + 0.5f);
                AimYawPitch(camPos + new Vector3(0f, Player3D.EyeHeight, 0f), new Vector3(chestX + 1.0f, -(chestY + 1.1f), chestZ), out float aimYaw, out float aimPitch);
                SetScene(camPos, aimYaw, aimPitch, CameraMode.FirstPerson, clearLighting: true, time: 27000, dayTime: true);
                camera.SyncToTerraria(local);
                if (local != null && chestIndex >= 0) local.chest = chestIndex;
                break;
            }
            case "QA5_Water_Swim_FPS":
            {
                waterPx = -1;
                waterPy = -1;
                if (!TryFindWaterPool(out int px, out int py))
                {
                    Skip(step.Id, "no water pool LiquidAmount>=200 with open air above");
                    TrySurfaceSpot(out var fallbackPos);
                    SetScene(fallbackPos, -MathF.PI / 2f, -0.25f, CameraMode.FirstPerson, clearLighting: true, time: 27000, dayTime: true);
                    break;
                }
                waterPx = px;
                waterPy = py;
                SetScene(new Vector3(px - 1.5f, -(py - 2), World3D.HomeZ + 0.5f),
                    -MathF.PI / 2f, -0.40f, CameraMode.FirstPerson, clearLighting: true, time: 27000, dayTime: true);
                break;
            }
            case "tour_underwater":
            {
                waterPx = -1;
                waterPy = -1;
                if (!TryFindWaterPool(out int px, out int py))
                {
                    Skip(step.Id, "no water pool for underwater shot");
                    TrySurfaceSpot(out var fallbackPos);
                    SetScene(fallbackPos, -MathF.PI / 2f, -0.05f, CameraMode.FirstPerson, clearLighting: true, time: 27000, dayTime: true);
                    break;
                }
                waterPx = px;
                waterPy = py;
                int pyBottom = py;
                while (pyBottom + 1 < Main.maxTilesY
                    && Main.tile[px, pyBottom + 1].LiquidAmount >= 200
                    && Main.tile[px, pyBottom + 1].LiquidType == LiquidID.Water)
                    pyBottom++;
                Log($"tour_underwater pool px={px} py={py} pyBottom={pyBottom}");
                SetScene(new Vector3(px + 0.5f, -(py + 0.5f) - Player3D.EyeHeight, World3D.HomeZ + 0.5f),
                    -MathF.PI / 2f, -0.05f, CameraMode.FirstPerson, clearLighting: true, time: 27000, dayTime: true);
                if (py > (int)Main.worldSurface)
                {
                    try { Lighting.AddLight(px + 1, py, 1.1f, 1.0f, 0.85f); } catch { }
                }
                break;
            }
            case "QA8_ProgressiveMining_Cracks":
            {
                qa8Tx = -1;
                qa8Ty = -1;
                if (!TryFindForestSpot(out int fx, out int gy))
                {
                    Skip(step.Id, "no Forest surface spot for mining");
                    TrySurfaceSpot(out var fallbackPos);
                    SetScene(fallbackPos, -MathF.PI / 2f, 0f, CameraMode.FirstPerson, clearLighting: true, time: 27000, dayTime: true);
                    break;
                }
                qa8Tx = fx;
                qa8Ty = gy;
                SandboxHooks.InstantMine = false;
                SandboxHooks.HasMiningTarget = true;
                SandboxHooks.MiningTx = fx;
                SandboxHooks.MiningTy = gy;
                SandboxHooks.MiningZ = World3D.HomeZ;
                SandboxHooks.MiningProgress = 0.72f;
                Vector3 camPos = new Vector3(fx - 1.6f, -gy, World3D.HomeZ + 0.5f);
                AimYawPitch(camPos + new Vector3(0f, Player3D.EyeHeight, 0f),
                    new Vector3(fx + 0.5f, -gy - 0.25f, World3D.HomeZ + 0.5f), out float crackYaw, out float crackPitch);
                SetScene(camPos, crackYaw, crackPitch, CameraMode.FirstPerson,
                    background: BackgroundStyle.CurvedHorizonMist, clearLighting: true, time: 27000, dayTime: true);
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
                    pos = new Vector3(sx - 4.5f, -gy + 1.2f, 9.0f);
                else if (TryFindForestSpot(out int fx, out int gy2))
                    pos = new Vector3(fx - 4.5f, -gy2 + 1.2f, 9.0f);
                else if (TrySurfaceSpot(out var fallback))
                    pos = new Vector3(fallback.X, fallback.Y + 1.2f, 9.0f);
                else
                    pos = new Vector3(Main.spawnTileX - 9.5f, -Main.spawnTileY + 1.2f, 9.0f);
                SetScene(pos, -MathF.PI / 2f - 0.35f, -0.22f, CameraMode.FirstPerson,
                    background: BackgroundStyle.CurvedHorizonMist, clearLighting: true, time: 27000, dayTime: true);
                break;
            }
            case "tour_thirdperson_behind":
            {
                if (TryFindOpenForestSpot(out int tpX, out int tpY))
                    SetScene(new Vector3(tpX + 0.5f, -tpY, World3D.HomeZ + 0.5f),
                        -MathF.PI / 2f, -0.1f, CameraMode.ThirdPersonBehind,
                        background: BackgroundStyle.CurvedHorizonMist, clearLighting: true, time: 27000, dayTime: true);
                else
                {
                    Skip(step.Id, "no open Forest spot without Trees in x-6..x+2");
                    TrySurfaceSpot(out var tp);
                    SetScene(tp, -MathF.PI / 2f, -0.1f, CameraMode.ThirdPersonBehind,
                        background: BackgroundStyle.CurvedHorizonMist, clearLighting: true, time: 27000, dayTime: true);
                }
                break;
            }
            case "tour_diorama_25d":
                TrySurfaceSpot(out var diorama);
                SetScene(diorama, -MathF.PI / 2f, 0f, CameraMode.Diorama25D,
                    background: BackgroundStyle.CloseDiorama, clearLighting: true, time: 27000, dayTime: true);
                break;
            case "tour_snow_biome":
            {
                if (TryFindSnow(out int snowX, out int snowY) && TryGround(snowX, out int gy))
                {
                    SandboxHooks.FlyMode = true;
                    SetScene(new Vector3(snowX - 3.5f, -gy + 2.2f, World3D.HomeZ + 0.5f),
                        -MathF.PI / 2f - 0.25f, -0.22f, CameraMode.FirstPerson,
                        background: BackgroundStyle.CurvedHorizonMist, clearLighting: true, time: 27000, dayTime: true);
                }
                else
                {
                    Skip(step.Id, "no surface SnowBlock/IceBlock found");
                    TrySurfaceSpot(out var fallback);
                    SetScene(fallback, -MathF.PI / 2f, 0f, CameraMode.FirstPerson,
                        background: BackgroundStyle.CurvedHorizonMist, clearLighting: true, time: 27000, dayTime: true);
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
        Vector3 pos;
        if (TryFindForestSpot(out int fx, out int gy))
            pos = new Vector3(fx + 0.5f, -gy, World3D.HomeZ + 0.5f);
        else
        {
            TrySurfaceSpot(out var fallback);
            pos = fallback;
        }
        SetScene(pos, -MathF.PI / 2f, 0f, CameraMode.FirstPerson,
            background: BackgroundStyle.CurvedHorizonMist, weapon: style, clearLighting: true, time: 50000, dayTime: false);
        WeaponVfx3D.Reset();
        if (step.Id.Contains("lastprism"))
        {
            var eye = TerrariumSystem.Player.Position + new Vector3(0f, Player3D.EyeHeight, 0f);
            var fwd = Forward(TerrariumSystem.Player.Yaw, TerrariumSystem.Player.Pitch);
            SandboxHooks.LastPrismActive = true;
            SandboxHooks.LastPrismCharge = 0.85f;
            SandboxHooks.LastPrismOrigin = eye + fwd * 0.8f - Vector3.Up * 0.25f;
            SandboxHooks.LastPrismDir = fwd;
            SandboxHooks.LastPrismLength = 34f;
        }
    }

    private static void TickShot(Step step, TerrariumSystem system)
    {
        var camera = TerrariumSystem.Player;
        var local = Main.LocalPlayer;
        if (step.Id == "QA6_Minecart_Ride")
        {
            if (mounted && tickCount <= 25 && local != null)
                Minecart3D.Update(1f / 60f, local, camera, 1f, jump: false, toggleMount: false);
            try
            {
                for (int dx = 0; dx <= 10; dx += 2)
                {
                    int lx = (int)camera.Position.X + dx;
                    int ly = (int)(-camera.Position.Y) - 1;
                    if (lx >= 0 && lx < Main.maxTilesX && ly >= 0 && ly < Main.maxTilesY)
                        Lighting.AddLight(lx, ly, 1.1f, 1.0f, 0.85f);
                }
            }
            catch { }
            if (tickCount == 15) system.RefreshCaptureMesh();
        }
        else if (step.Id == "QA5_Water_Swim_FPS")
        {
            if (waterPy > (int)Main.worldSurface)
            {
                try
                {
                    for (int dx = 0; dx <= 2; dx++)
                        if (waterPx + dx >= 0 && waterPx + dx < Main.maxTilesX && waterPy >= 0 && waterPy < Main.maxTilesY)
                            Lighting.AddLight(waterPx + dx, waterPy, 1.1f, 1.0f, 0.85f);
                }
                catch { }
            }
            if (tickCount == 16) ResetFps();
        }
        else if (step.Id == "tour_underwater")
        {
            if (waterPy > (int)Main.worldSurface)
            {
                try
                {
                    for (int dx = 0; dx <= 2; dx++)
                        if (waterPx + dx >= 0 && waterPx + dx < Main.maxTilesX && waterPy >= 0 && waterPy < Main.maxTilesY)
                            Lighting.AddLight(waterPx + dx, waterPy, 1.1f, 1.0f, 0.85f);
                }
                catch { }
            }
        }
        else if (step.Id == "QA4_Cabin_Chest_Door")
        {
            camera.SyncToTerraria(local);
            if (local != null && chestIndex >= 0) local.chest = chestIndex;
            if (chestX >= 0 && chestY >= 0)
            {
                try
                {
                    for (int dx = -1; dx <= 1; dx++)
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int lx = chestX + dx;
                        int ly = chestY + dy;
                        if (lx >= 0 && lx < Main.maxTilesX && ly >= 0 && ly < Main.maxTilesY)
                            Lighting.AddLight(lx, ly, 1.15f, 1.05f, 0.9f);
                    }
                }
                catch { }
            }
            if (tickCount == 12) system.RefreshCaptureMesh();
        }
        else if (step.Id.StartsWith("weapon_") && !weaponSpawned && step.SpawnDelay > 0)
        {
            if (tickCount >= step.WaitFrames - step.SpawnDelay)
            {
                weaponSpawned = true;
                var eye = camera.Position + new Vector3(0f, Player3D.EyeHeight, 0f);
                var fwd = Forward(camera.Yaw, camera.Pitch);
                if (step.Id.Contains("terrablade"))
                    WeaponVfx3D.SpawnTerraWave(eye + fwd * 1.4f, fwd, 22f);
                else if (step.Id.Contains("daedalus"))
                    WeaponVfx3D.SpawnDaedalusVolley(eye + fwd * 11f + Vector3.Up * 11f, eye + fwd * 11f - Vector3.Up * 1.5f, fwd, ItemID.HolyArrow);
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
                SandboxHooks.FlyMode = false;
                Report(step.Id, carved >= 15 && qa3OffCenter,
                    $"carved={carved} offCenterZ={qa3OffCenter} {FpsDetail()}");
                break;
            case "tour_snow_biome":
                SandboxHooks.FlyMode = false;
                Report(step.Id, true, $"shot saved {step.Shot} {FpsDetail()}");
                break;
            case "QA4_Cabin_Chest_Door":
                if (local != null) local.chest = -1;
                Report(step.Id, qa4OffCenter && chestIndex >= 0,
                    $"propZOffCenter={qa4OffCenter} chestIndex={chestIndex} torchPlaced={qa4TorchPlaced} {FpsDetail()}");
                break;
            case "QA5_Water_Swim_FPS":
                Report(step.Id, fpsCount >= 10 && fpsMin >= 25 && fpsCount > 0 && (fpsSum / fpsCount) >= 45,
                    $"{FpsDetail()} threshold=count>=10 min>=25 avg>=45 px={waterPx} py={waterPy}");
                break;
            case "tour_underwater":
            {
                var eye = camera.Position + new Vector3(0f, Player3D.EyeHeight, 0f);
                bool submerged = Liquid3D.IsPointSubmerged(eye, out int liqType);
                Report(step.Id, submerged && liqType == LiquidID.Water,
                    $"submerged={submerged} liquidType={liqType} eye={eye} px={waterPx} py={waterPy} {FpsDetail()}");
                break;
            }
            case "QA8_ProgressiveMining_Cracks":
            {
                bool solid = qa8Tx >= 0 && qa8Ty >= 0 && World3D.IsSolid(qa8Tx, qa8Ty, World3D.HomeZ);
                Report(step.Id, solid && SandboxHooks.MiningProgress > 0.5f,
                    $"solid={solid} miningProgress={SandboxHooks.MiningProgress:F3} tx={qa8Tx} ty={qa8Ty} {FpsDetail()}");
                SandboxHooks.HasMiningTarget = false;
                SandboxHooks.MiningProgress = 0f;
                break;
            }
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

    private static bool TryFindCabin(out int chestX, out int chestY, out int openSideDir)
    {
        chestX = -1;
        chestY = -1;
        openSideDir = -1;
        bool IsOpenSide(int cx, int cy, int side, out int foundDir)
        {
            foundDir = side;
            for (int i = 1; i <= 3; i++)
            {
                int sx = side < 0 ? cx - i : cx + 1 + i;
                if (sx < 0 || sx >= Main.maxTilesX || cy - 1 < 0 || cy >= Main.maxTilesY) return false;
                if (World3D.IsSolid(sx, cy, World3D.HomeZ) || World3D.IsSolid(sx, cy - 1, World3D.HomeZ)) return false;
            }
            return true;
        }
        int y0 = (int)Main.worldSurface + 10;
        for (int pass = 0; pass < 2; pass++)
        {
            for (int y = y0; y < Main.maxTilesY - 200; y++)
            for (int x = 0; x < Main.maxTilesX; x++)
            {
                var t = Main.tile[x, y];
                if (!t.HasTile || t.TileType != TileID.Containers || t.WallType == WallID.None) continue;
                if (Chest.FindChest(x, y) < 0) continue;
                if (pass == 0 && t.WallType is 7 or 8 or 9 or 94 or 95 or 96 or 97 or 98 or 99) continue;
                if (IsOpenSide(x, y, -1, out int dir) || IsOpenSide(x, y, 1, out dir))
                {
                    chestX = x;
                    chestY = y;
                    openSideDir = dir;
                    return true;
                }
            }
        }
        return false;
    }

    private static bool TryFindWaterPool(out int px, out int py)
    {
        px = -1;
        py = -1;
        int surface = (int)Main.worldSurface;
        // Pass 1: surface (preferring surface first). Pass 2: shallow underground fallback.
        int[][] ranges = new[] { new[] { 20, surface + 25 }, new[] { surface + 26, surface + 140 } };
        foreach (var range in ranges)
        {
            int yMin = Math.Max(2, range[0]);
            int yMax = Math.Min(range[1], Main.maxTilesY - 1);
            for (int y = yMin; y <= yMax; y++)
            for (int d = 0; d <= 1200; d++)
            foreach (int x in new[] { Main.spawnTileX - d, Main.spawnTileX + d })
            {
                if (x < 0 || x + 3 >= Main.maxTilesX) continue;
                bool pool = true;
                for (int i = 0; i < 4 && pool; i++)
                {
                    var t = Main.tile[x + i, y];
                    pool = t.LiquidAmount >= 200 && t.LiquidType == LiquidID.Water;
                }
                if (!pool) continue;
                bool open = true;
                for (int dy = -2; dy <= -1 && open; dy++)
                for (int i = 0; i < 4 && open; i++)
                    open = !World3D.IsSolid(x + i, y + dy, World3D.HomeZ) && Main.tile[x + i, y + dy].LiquidAmount == 0;
                if (!open) continue;
                px = x;
                py = y;
                return true;
            }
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
        if (yMax < 1) yMax = 1;
        for (int y = 1; y <= yMax && y < Main.maxTilesY - 1; y++)
        for (int d = 0; d <= 900; d++)
        foreach (int x in new[] { Main.spawnTileX - d, Main.spawnTileX + d })
        {
            if (x < 0 || x >= Main.maxTilesX) continue;
            if (!Main.tile[x, y].HasTile || Main.tile[x, y].TileType != TileID.Sunflower) continue;
            bool onGrass = (y + 1 < Main.maxTilesY && Main.tile[x, y + 1].HasTile && Main.tile[x, y + 1].TileType == TileID.Grass)
                || (y + 2 < Main.maxTilesY && Main.tile[x, y + 2].HasTile && Main.tile[x, y + 2].TileType == TileID.Grass);
            if (!onGrass) continue;
            sx = x;
            sy = y;
            return true;
        }
        return false;
    }

    private static bool TryFindSnow(out int snowX, out int snowY)
    {
        snowX = -1;
        snowY = -1;
        for (int d = 0; d <= Main.maxTilesX; d += 4)
        {
            foreach (int x in new[] { Main.spawnTileX - d, Main.spawnTileX + d })
            {
                if (x < 1 || x >= Main.maxTilesX - 1) continue;
                if (!TryGround(x, out int y)) continue;
                if (y < 2 || y >= Main.maxTilesY) continue;
                if (!Main.tile[x, y].HasTile || Main.tile[x, y].TileType is not (TileID.SnowBlock or TileID.IceBlock)) continue;
                bool openAhead = true;
                for (int cx = x + 1; cx <= x + 6 && openAhead; cx++)
                    openAhead = cx >= 0 && cx < Main.maxTilesX && !World3D.IsSolid(cx, y - 2, World3D.HomeZ);
                if (!openAhead) continue;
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
