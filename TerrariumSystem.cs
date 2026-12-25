using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Terraria;
using Terraria.Audio;
using Terraria.DataStructures;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;
using Terraria.UI;
using ReLogic.Graphics;

namespace Terrarium3D
{
    public class TerrariumSystem : ModSystem
    {
        private const float PitchLimit = 1.52f;
        private const float ArrowLookRate = 2.2f; // radians per second

        public static bool Active3D { get; private set; }
        public static bool AutoBoss2D { get; private set; }
        public static CameraMode CurrentCameraMode { get; private set; } = CameraMode.FirstPerson;
        public static bool DioramaMode => CurrentCameraMode == CameraMode.Diorama25D;
        public static bool ThirdPersonMode => CurrentCameraMode == CameraMode.ThirdPersonBehind;
        public static Player3D Player { get; } = new Player3D();
        public static Raycast3D.HitResult? CurrentTarget { get; private set; }
        private static Raycast3D.HitResult? _aimed; // what the crosshair is on, also when the Smart Cursor digs elsewhere
        private static NPC _enemyInView;

        private Renderer3D _renderer;
        private static Texture2D _backgroundPixel;

        private bool _skipMouseRecenter;
        private float _mineCooldown;
        private float _placeCooldown;
        private RightPress3D _rightPress;
        private float _tapClock;
        private float _lastTapW, _lastTapS, _lastTapA, _lastTapD, _lastTapX;
        private bool _wasW, _wasS, _wasA, _wasD, _wasX, _wasR;
        private float _snapCooldown;
        private static bool _isAttacking;
        private static bool _slashParity;
        private static float _swingLoopPhase;
        private static float _placeBounce;
        private static float _stride;
        private static float _sway;
        private static Vector2 _lookLag;
        private static float _jumpLag;
        private static int _motionItem;
        private float _torchCooldown;
        private readonly List<Vector3> _torchLightScratch = new();
        private float _dioramaCooldown;
        private bool _wasDead;
        private float _mineDamage;
        private int _mineTx, _mineTy, _mineZ;
        private bool _hasMineTarget;
        private float _mineIdle;
        private float _treeChopDamage;
        private int _treeChopTx, _treeChopTy;
        private bool _poundRelease = true;
        private int _wallHitTx = -1, _wallHitTy = -1;
        private float _wallDamage;
        private bool _smartShown;
        private Vector3 _aimEye, _aimDir;

        private bool _hooksActive;
        private bool _announcedBossDead;
        private bool _announcedBoss3D;

        public override void Load()
        {
            if (_hooksActive)
                return;

            // DoDraw_WallsAndWoF does not exist in 1.4.4.9; WallsAndBlacks draws the walls.
            // Inline lambdas only: the generated On hook delegate types are only
            // visible in expression position, not in field/signature position.
            On_Main.DoDraw_Tiles_Solid += (orig, self) =>
            {
                if (ShouldSkipVanillaTiles())
                    return;
                orig(self);
            };
            On_Main.DoDraw_Tiles_NonSolid += (orig, self) =>
            {
                if (ShouldSkipVanillaTiles())
                    return;
                orig(self);
            };
            On_Main.DoDraw_WallsAndBlacks += (orig, self) =>
            {
                if (ShouldSkipVanillaTiles())
                    return;
                orig(self);
            };
            On_Main.DrawPlayers_AfterProjectiles += (orig, self) =>
            {
                if (ShouldSkipVanillaTiles())
                    return;
                orig(self);
            };
            if (!Main.dedServ)
                On_Main.Draw += (orig, self, time) =>
                {
                    PlayerBillboard3D.Prepare(self.GraphicsDevice);
                    Enemy3D.PaintSkins(self.GraphicsDevice);
                    orig(self, time);
                };
            if (!Main.dedServ && DebugCapture.Enabled)
            {
                On_Main.Update += (orig, self, time) =>
                {
                    orig(self, time);
                    DebugCapture.TickMenu();
                };
                On_Main.Draw += (orig, self, time) =>
                {
                    orig(self, time);
                    DebugCapture.CaptureAfterDraw(self.GraphicsDevice);
                };
            }
            _hooksActive = true;
            // Vanilla's own Smart Cursor aims from the 2D mouse: its yellow square is drawn over the 3D view
            // and it moves the hidden player's tile target.
            On_SmartCursorHelper.SmartCursorLookup += (orig, player) =>
            {
                if (Active3D)
                    Main.SmartCursorShowing = false;
                else
                    orig(player);
            };
            On_Player.SmartSelectLookup += (orig, self) =>
            {
                if (!ShouldSkipVanillaTiles() || self.whoAmI != Main.myPlayer || !TrySmartSelect(self))
                    orig(self);
            };
            // Suppress vanilla 2D item use only for items handled exclusively by custom 3D
            // code (Last Prism, placeables, mining tools, bombs/grenades, Daedalus Stormbow,
            // pure melee swings & Melee3D specials). Everything else runs vanilla ItemCheck
            // in a vertical plane aimed along the 3D crosshair.
            On_Player.ItemCheck += (orig, self) =>
            {
                if (ShouldSkipVanillaTiles() && self.whoAmI == Main.myPlayer)
                {
                    if (Mount3D.BlocksItems)
                        return;
                    Item held = self.HeldItem;
                    if (self.altFunctionUse == 0 && !self.shieldRaised && held != null && !held.IsAir
                        && (held.type == ItemID.LastPrism
                            || held.createTile >= TileID.Dirt // Placing3D places and consumes it
                            || held.pick > 0 || held.axe > 0 || held.hammer > 0
                            || RangedMagic3D.IsCustom3D(held)
                            || Melee3D.HandlesExclusively(held)))
                        return;
                    if (IsUiOpen(self) && held is { IsAir: false } && (held.damage > 0 || held.shoot > ProjectileID.None))
                        self.controlUseItem = false; // clicks belong to the open window
                    GetAimRay(self, out Vector3 eye, out Vector3 dir, out _);
                    int spawned = Projectile3D.RunItemCheckIn3D(p => orig(p), self, eye, dir);
                    if (spawned > 0 && held != null && !held.IsAir && !Melee3D.IsMeleeWeapon(held))
                        PlayerBillboard3D.Use(held, dir, Math.Clamp(Math.Max(held.useAnimation, held.useTime) / 60f, 0.12f, 0.55f));
                    return;
                }
                orig(self);
            };
        }

        private static void DisposeGraphicsOnMainThread(Renderer3D renderer, Texture2D bgPixel)
        {
            Main.QueueMainThreadAction(() =>
            {
                try { PlayerBillboard3D.Dispose(); } catch { }
                try { Enemy3D.DisposeSkins(); } catch { }
                try { renderer?.Dispose(); } catch { }
                try { bgPixel?.Dispose(); } catch { }
                try { Melee3D.Dispose(); } catch { }
                try { RangedMagic3D.Dispose(); } catch { }
                try { Liquid3D.Dispose(); } catch { }
                try { WeaponVfx3D.Dispose(); } catch { }
                try { VanillaDraw3D.Dispose(); } catch { }
                try { Dust3D.Dispose(); } catch { }
                try { MobilityVfx3D.Dispose(); } catch { }
            });
        }

        public override void Unload()
        {
            // The mod assembly is unloaded with the hooks; guard Load against
            // duplicate subscription on reload.
            _hooksActive = false;

            Renderer3D renderer = _renderer;
            Texture2D bgPixel = _backgroundPixel;
            _renderer = null;
            _backgroundPixel = null;
            DisposeGraphicsOnMainThread(renderer, bgPixel);
        }

        public override void OnWorldLoad()
        {
            Active3D = false;
            AutoBoss2D = false;
            CurrentTarget = null;
            _skipMouseRecenter = true;
            _mineCooldown = 0f;
            _placeCooldown = 0f;
            _rightPress = default;
            PlayerBillboard3D.Reset();
            _isAttacking = _slashParity = false;
            _swingLoopPhase = _placeBounce = _stride = _sway = 0f;
            _lookLag = Vector2.Zero;
            _jumpLag = 0f;
            _motionItem = ItemID.None;
            _torchCooldown = 0f;
            _announcedBossDead = false;
            _announcedBoss3D = false;
            _dioramaCooldown = 0f;
            _wasDead = false;
            _mineDamage = 0f;
            _hasMineTarget = false;
            _mineIdle = 0f;
            _treeChopDamage = 0f;
            _poundRelease = true;
            _wallHitTx = _wallHitTy = -1;
            _wallDamage = 0f;
            _smartShown = SandboxHooks.SmartCursorActive;
            SandboxHooks.HasMiningTarget = false;
            SandboxHooks.LastPrismActive = false;
            WeaponVfx3D.Reset();
            MobilityVfx3D.Reset();
            CurrentCameraMode = TerrariumConfig.Instance?.DefaultCameraMode ?? CameraMode.FirstPerson;
            Enemy3D.Reset();
            Melee3D.Reset();
            RangedMagic3D.Reset();
            Item3D.Reset();
            World3D.Reset();
            Minecart3D.Reset();
        }

        // Creating a world saves it too, without OnWorldLoad: nothing of the world before may be left,
        // nor what was remembered while the new one was half made.
        public override void ClearWorld() => World3D.Reset();
        public override void PostWorldGen() => World3D.Reset();

        public override void OnWorldUnload()
        {
            Active3D = false;
            AutoBoss2D = false;
            CurrentTarget = null;
            Renderer3D renderer = _renderer;
            _renderer = null;
            DisposeGraphicsOnMainThread(renderer, null);
            Enemy3D.Reset();
            Melee3D.Reset();
            RangedMagic3D.Reset();
            Item3D.Reset();
            World3D.Reset();
            SkyIsland3D.Reset();
            Minecart3D.Reset();
            _wasDead = false;
            _mineDamage = 0f;
            _hasMineTarget = false;
            _treeChopDamage = 0f;
            _poundRelease = true;
            _wallHitTx = _wallHitTy = -1;
            _wallDamage = 0f;
            _smartShown = SandboxHooks.SmartCursorActive;
            SandboxHooks.HasMiningTarget = false;
            SandboxHooks.LastPrismActive = false;
            WeaponVfx3D.Reset();
            MobilityVfx3D.Reset();
        }

        public override void SaveWorldData(TagCompound tag)
        {
            World3D.ExportOverrides(out int[] xs, out int[] ys, out int[] zs, out ushort[] vals);
            if (xs.Length > 0)
            {
                int[] valsInt = new int[vals.Length];
                for (int i = 0; i < vals.Length; i++)
                    valsInt[i] = vals[i];
                tag["xs"] = xs;
                tag["ys"] = ys;
                tag["zs"] = zs;
                tag["vals"] = valsInt;
            }
            DungeonEntrance3D.Save(tag);
            SkyIsland3D.SaveWorldData(tag);
            LiquidFlow3D.SaveWorldData(tag);
            Natural3D.Save(tag);
            Spread3D.Save(tag);
        }

        // Remember the world before the first tick can change it.
        public override void PreUpdateEntities()
        {
            if (Main.netMode != NetmodeID.SinglePlayer)
                return;
            Natural3D.Ensure();
            SkyIsland3D.EnsureBuilt();
            Spread3D.Update();
        }

        public override void LoadWorldData(TagCompound tag)
        {
            Natural3D.Load(tag); // first: everything below reads voxels
            if (tag.ContainsKey("xs") && tag.ContainsKey("ys") && tag.ContainsKey("zs") && tag.ContainsKey("vals"))
            {
                int[] xs = (int[])tag["xs"];
                int[] ys = (int[])tag["ys"];
                int[] zs = (int[])tag["zs"];
                int[] valsInt = (int[])tag["vals"];
                ushort[] vals = new ushort[valsInt.Length];
                for (int i = 0; i < valsInt.Length; i++)
                    vals[i] = (ushort)valsInt[i];
                World3D.ImportOverrides(xs, ys, zs, vals);
            }
            DungeonEntrance3D.Load(tag);
            SkyIsland3D.LoadWorldData(tag);
            LiquidFlow3D.LoadWorldData(tag);
            Spread3D.Load(tag);
        }

        private static bool ShouldSkipVanillaTiles()
            => Active3D && !Main.gameMenu && Main.netMode == NetmodeID.SinglePlayer;


        internal void RefreshCaptureMesh()
        {
            _renderer?.Dispose();
            _renderer = null;
        }

        internal static void SetCaptureMode(bool diorama)
        {
            Active3D = true;
            CurrentCameraMode = diorama ? CameraMode.Diorama25D : CameraMode.FirstPerson;
            CurrentTarget = null;
        }

        internal static void SetCaptureCameraMode(CameraMode mode)
        {
            Active3D = true;
            CurrentCameraMode = mode;
            CurrentTarget = null;
        }

        internal static void GetDioramaCamera(Player3D player, out Vector3 eye, out Vector3 forward)
        {
            eye = new Vector3(player.Position.X, player.Position.Y + 6.5f, -19.5f);
            forward = Vector3.Normalize(player.Position + Vector3.Up * 1.8f - eye);
        }

        // Mario-3D style behind-the-back chase camera: 8.5 tiles behind the
        // player's look direction and 1.4 tiles up, pulled in if solid tiles
        // block the ray from the focus point to the desired position.
        public static void GetChaseCamera(Player3D player, out Vector3 camPos, out Vector3 camForward)
        {
            Vector3 focus = player.Position + new Vector3(0f, Mount3D.ChaseHeight + 0.65f, 0f);
            float pitch = Math.Clamp(player.Pitch, -0.75f, 0.55f);
            Vector3 lookDir = new(-MathF.Sin(player.Yaw) * MathF.Cos(pitch), MathF.Sin(pitch), -MathF.Cos(player.Yaw) * MathF.Cos(pitch));
            lookDir.Normalize();
            Vector3 desiredCamPos = focus - lookDir * 8.5f + Vector3.Up * 1.4f;
            Vector3 rayDir = Vector3.Normalize(desiredCamPos - focus);
            float rayLength = (desiredCamPos - focus).Length();
            float camDist = rayLength;
            for (float d = 0.35f; d < rayLength; d += 0.35f)
            {
                Vector3 sample = focus + rayDir * d;
                if (World3D.IsSolid((int)MathF.Floor(sample.X), -(int)MathF.Floor(sample.Y) - 1, (int)MathF.Floor(sample.Z)))
                {
                    camDist = Math.Max(1.8f, d - 0.45f);
                    break;
                }
            }
            camPos = focus + rayDir * camDist;
            camForward = Vector3.Normalize((focus + lookDir * 14f) - camPos);
            if (Mount3D.ShoulderBlend > 0f)
                Mount3D.ShoulderCamera(player, Mount3D.ShoulderBlend, ref camPos, ref camForward);
        }

        // Aim ray for the current camera mode (shared by PostUpdateEverything and 3D teleport rods).
        internal static void GetAimRay(out Vector3 eye, out Vector3 dir, out float reach, int mouseX = -1, int mouseY = -1)
        {
            if (DioramaMode)
            {
                int mx = mouseX >= 0 ? mouseX : Main.mouseX;
                int my = mouseY >= 0 ? mouseY : Main.mouseY;
                GetDioramaCamera(Player, out eye, out Vector3 fwd);
                Vector3 right = Vector3.Normalize(Vector3.Cross(fwd, Vector3.UnitY));
                float kx = MathF.Tan(MathHelper.ToRadians(28f)) / Math.Max(1f, Main.screenWidth * 0.5f);
                float ky = MathF.Tan(MathHelper.ToRadians(28f)) / Math.Max(1f, Main.screenHeight * 0.5f);
                dir = Vector3.Normalize(
                    fwd
                    + right * ((mx - Main.screenWidth * 0.5f) * kx)
                    - Vector3.UnitY * ((my - Main.screenHeight * 0.5f) * ky));
                reach = 60f;
            }
            else if (ThirdPersonMode)
                ThirdPersonAim(Player, out eye, out dir, out reach);
            else
            {
                eye = Player.Position + new Vector3(0f, Player3D.EyeHeight, 0f);
                dir = new Vector3(
                    -MathF.Sin(Player.Yaw) * MathF.Cos(Player.Pitch),
                    MathF.Sin(Player.Pitch),
                    -MathF.Cos(Player.Yaw) * MathF.Cos(Player.Pitch));
                reach = 7f;
            }
        }

        // Aim from the player's eye along the chase camera's forward, so
        // mining/enemies ahead of the character are hit naturally.
        internal static void ThirdPersonAim(Player3D player, out Vector3 eye, out Vector3 dir, out float reach)
        {
            GetChaseCamera(player, out Vector3 camPos, out dir);
            eye = player.Position + new Vector3(0f, Player3D.EyeHeight, 0f);
            reach = 8.5f;
            if (Mount3D.IsDrill)
            {
                // The drill digs exactly what the crosshair is on.
                eye = Mount3D.CrosshairStart(camPos, dir);
                reach = Mount3D.DrillReach;
            }
        }

        internal static void GetAimRay(Player local, out Vector3 eye, out Vector3 dir, out float reach)
        {
            MouseState mouse = !IsUiOpen(local) && !Main.dedServ ? Mouse.GetState()
                : new MouseState(Main.screenWidth / 2, Main.screenHeight / 2, 0, ButtonState.Released,
                    ButtonState.Released, ButtonState.Released, ButtonState.Released, ButtonState.Released);
            GetAimRay(out eye, out dir, out reach, mouse.X, mouse.Y);
        }

        private static bool IsUiOpen(Player local)
            => Main.playerInventory
            || Main.ingameOptionsWindow
            || Main.npcShop > 0
            || Main.editSign
            || Main.editChest
            || Main.inFancyUI
            || Main.mapFullscreen
            || (local != null && local.talkNPC >= 0)
            || !string.IsNullOrEmpty(Main.npcChatText)
            || ModWindows3D.AnyOpen()
            || Main.instance == null
            || !Main.instance.IsActive;

        // Vanilla walks with the inventory or an NPC's chat open, but not while text
        // is typed or a full-screen page is up.
        private static bool CanWalkWithUi()
            => !Main.drawingPlayerChat && !Main.editSign && !Main.editChest && !Main.blockInput
            && !Main.ingameOptionsWindow && !Main.inFancyUI && !Main.mapFullscreen
            && !ModWindows3D.AnyOpen()
            && Main.instance != null && Main.instance.IsActive;

        // With a UI open the other keys belong to it (Alt favourites, Ctrl trashes, Shift moves stacks).
        internal static KeyboardState WalkKeys(KeyboardState keys)
            => new(Array.FindAll(keys.GetPressedKeys(),
                k => k is Keys.W or Keys.A or Keys.S or Keys.D or Keys.Space));

        // K is Cheat Sheet's ToggleCheatSheetHotbar keybind and J is vanilla's Quick Mana; L is free.
        internal static Keys CameraKey()
            => ModLoader.TryGetMod("CheatSheet", out _) ? Keys.L : Keys.K;

        public override void PostUpdateEverything()
        {
            if (Main.netMode != NetmodeID.SinglePlayer || Main.gameMenu)
                return;

            Player local = Main.LocalPlayer;
            if (local == null)
                return;

            if (DebugCapture.TickWorld(this))
                return;

            if (Terrarium3D.Toggle3DKey?.JustPressed == true)
            {
                if (!Active3D)
                {
                    Active3D = true;
                    AutoBoss2D = false;
                    _skipMouseRecenter = true;
                    CurrentCameraMode = TerrariumConfig.Instance?.DefaultCameraMode ?? CameraMode.FirstPerson;
                    Player.SyncFromTerraria(local);
                    Enemy3D.Resume();
                }
                else
                {
                    Active3D = false;
                    _skipMouseRecenter = true;
                    Chest3D.CloseIf3D(local);
                    Minecart3D.Reset();
                    WeaponVfx3D.Reset();
                    MobilityVfx3D.Reset();
                    Enemy3D.Flatten();
                    Player.SyncToTerraria(local);
                    CurrentTarget = null;
                }
                return;
            }

            if (!Active3D)
            {
                CurrentTarget = null;
                if (AutoBoss2D && !_announcedBossDead && Main.npc != null)
                {
                    bool bossAlive = false;
                    for (int i = 0; i < Main.npc.Length; i++)
                    {
                        if (Main.npc[i].active && Main.npc[i].boss)
                        {
                            bossAlive = true;
                            break;
                        }
                    }
                    if (!bossAlive)
                    {
                        _announcedBossDead = true;
                        Main.NewText("Boss derrotado! Aperte V para voltar ao modo 3D.", 140, 255, 160);
                    }
                }
                return;
            }

            if (TerrariumConfig.Instance?.Auto2DOnBoss == true && Main.npc != null)
            {
                for (int i = 0; i < Main.npc.Length; i++)
                {
                    if (Main.npc[i].active && Main.npc[i].boss && !Enemy3D.IsBossSupportedIn3D(Main.npc[i]))
                    {
                        Active3D = false;
                        _skipMouseRecenter = true;
                        Chest3D.CloseIf3D(local);
                        Minecart3D.Reset();
                        AutoBoss2D = true;
                        _announcedBossDead = false;
                        CurrentTarget = null;
                        Enemy3D.Flatten();
                        Player.SyncToTerraria(local);
                        Main.NewText("Modo Boss 2D ativo!", 255, 220, 120);
                        return;
                    }
                }
            }

            // 3D-supported bosses (King Slime / Eye of Cthulhu) stay in 3D.
            if (Main.npc != null)
            {
                bool has3DBoss = false;
                for (int i = 0; i < Main.npc.Length; i++)
                {
                    if (Main.npc[i].active && Enemy3D.IsBossSupportedIn3D(Main.npc[i]))
                    {
                        has3DBoss = true;
                        break;
                    }
                }
                if (has3DBoss)
                {
                    if (!_announcedBoss3D)
                    {
                        _announcedBoss3D = true;
                        Main.NewText("Chefe 3D ativo! Lute em 360° pelo vale!", 255, 210, 90);
                    }
                }
                else
                    _announcedBoss3D = false;
            }

            const float dt = 1f / 60f;
            // Real death: Terraria runs its death screen / respawn countdown.
            // Freeze 3D movement and inputs until respawn, then teleport to
            // the real spawn point / bed via SyncFromTerraria.
            if (local.dead)
            {
                _wasDead = true;
                CurrentTarget = null;
                SandboxHooks.HasMiningTarget = false;
                SandboxHooks.LastPrismActive = false;
                _mineDamage = 0f;
                _hasMineTarget = false;
                Minecart3D.Reset();
                WeaponVfx3D.Reset();
                MobilityVfx3D.Reset();
                Enemy3D.Update(dt, Player); // 3D bosses leave
                return;
            }
            if (_wasDead)
            {
                _wasDead = false;
                Player.SyncFromTerraria(local);
            }
            if (SandboxHooks.GodMode)
            {
                local.statLife = local.statLifeMax2;
                local.statMana = local.statManaMax2;
                local.immune = true;
                local.immuneTime = 10;
                local.breath = local.breathMax;
            }

            // Terraria skips this hook while it is paused (Autopause included), so
            // with a UI open the world keeps running here; only the input changes.
            // The one cursor is Terraria's own, which is where every UI reads the click.
            bool uiOpen = IsUiOpen(local);
            if (uiOpen)
                _skipMouseRecenter = true;
            KeyboardState keyboard = !CanWalkWithUi() && (uiOpen || Main.drawingPlayerChat) ? default
                : uiOpen ? WalkKeys(Keyboard.GetState()) : Keyboard.GetState();
            float forwardInput = (keyboard.IsKeyDown(Keys.W) ? 1f : 0f) - (keyboard.IsKeyDown(Keys.S) ? 1f : 0f);
            float rightInput = (keyboard.IsKeyDown(Keys.D) ? 1f : 0f) - (keyboard.IsKeyDown(Keys.A) ? 1f : 0f);
            bool jump = keyboard.IsKeyDown(Keys.Space);
            // Like the 2D game there is no run key: Shift is vanilla's Auto Select and Ctrl its Smart Cursor.
            const bool sprint = true;
            bool dropThrough = keyboard.IsKeyDown(Keys.C);

            // [K] / [L] Cycle FirstPerson -> ThirdPersonBehind -> Diorama25D -> FirstPerson.
            // Cheat Sheet's CheatSheetPlayer.ProcessTriggers toggles its hotbar
            // on its ToggleCheatSheetHotbar keybind, which is also K, so with
            // Cheat Sheet loaded every K press would flip both. Camera uses L
            // then, keeping K for the hotbar; without Cheat Sheet, K stays.
            if (keyboard.IsKeyDown(CameraKey()) && _dioramaCooldown <= 0f)
            {
                _dioramaCooldown = 0.3f;
                CurrentCameraMode = CurrentCameraMode switch
                {
                    CameraMode.FirstPerson => CameraMode.ThirdPersonBehind,
                    CameraMode.ThirdPersonBehind => CameraMode.Diorama25D,
                    _ => CameraMode.FirstPerson,
                };
                if (TerrariumConfig.Instance != null)
                    TerrariumConfig.Instance.DefaultCameraMode = CurrentCameraMode;
                _skipMouseRecenter = true;
                Main.NewText(CurrentCameraMode switch
                {
                    CameraMode.ThirdPersonBehind => "Modo 3a Pessoa ativo!",
                    CameraMode.Diorama25D => "Modo Diorama 2.5D ativo!",
                    _ => "Modo 1a Pessoa ativo!",
                }, 150, 210, 255);
            }
            // Vanilla's own key toggles the Smart Cursor; its cursor icon is not drawn here, so say it.
            if (_smartShown != SandboxHooks.SmartCursorActive)
            {
                _smartShown = SandboxHooks.SmartCursorActive;
                if (Main.cSmartCursorModeIsToggleAndNotHold)
                    Main.NewText(_smartShown ? "Smart Cursor 3D ON" : "Smart Cursor 3D OFF", 140, 255, 160);
            }

            // [F] Quick-torch: place a real torch at the targeted spot.
            if (keyboard.IsKeyDown(Keys.F) && _torchCooldown <= 0f)
            {
                bool wet = _aimed is { } spot && World3D.InBounds(spot.PlaceTx, spot.PlaceTy, spot.PlaceZ)
                    && spot.PlaceZ == World3D.Home(spot.PlaceTx, spot.PlaceTy) && Main.tile[spot.PlaceTx, spot.PlaceTy].LiquidAmount > 0;
                Item torch = SmartTools3D.FindTorch(local, wet);

                if (torch != null && _aimed.HasValue)
                {
                    Raycast3D.HitResult h = _aimed.Value;
                    if (Placing3D.Place(local, torch, h.PlaceTx, h.PlaceTy, h.PlaceZ))
                    {
                        PlayerBillboard3D.Use(torch, Vector3.Zero, 0.25f);
                        _placeBounce = 1f;
                    }
                    _torchCooldown = 0.25f;
                }
                else if (torch == null)
                {
                    Main.NewText(wet && SmartTools3D.FindTorch(local, wet: false) != null
                        ? "Essa tocha apaga na agua!" : "Sem tochas no inventario!", 255, 190, 120);
                    _torchCooldown = 0.25f;
                }
            }

            // [G] Snap to the middle Terraria layer so NPCs, drops and chests line up.
            _snapCooldown -= dt;
            if (keyboard.IsKeyDown(Keys.G) && _snapCooldown <= 0f)
            {
                _snapCooldown = 0.35f;
                int z = Player.HomeLayer;
                int x0 = (int)MathF.Floor(Player.Position.X - Player3D.HalfWidth);
                int x1 = (int)MathF.Floor(Player.Position.X + Player3D.HalfWidth - 0.0001f);
                int y0 = (int)MathF.Floor(Player.Position.Y);
                int y1 = (int)MathF.Floor(Player.Position.Y + Player3D.Height - 0.0001f);
                bool clear = true;
                for (int ix = x0; ix <= x1 && clear; ix++)
                for (int iy = y0; iy <= y1 && clear; iy++)
                    if (World3D.IsSolid(ix, -iy - 1, z))
                        clear = false;
                if (clear)
                    Player.Position.Z = z + 0.5f;
            }

            // Arrow-key backup look (first/third person only).
            if (!DioramaMode)
            {
                if (keyboard.IsKeyDown(Keys.Left))
                    Player.Yaw += ArrowLookRate * dt;
                if (keyboard.IsKeyDown(Keys.Right))
                    Player.Yaw -= ArrowLookRate * dt;
                if (keyboard.IsKeyDown(Keys.Up))
                    Player.Pitch = Math.Clamp(Player.Pitch + ArrowLookRate * dt, -PitchLimit, PitchLimit);
                if (keyboard.IsKeyDown(Keys.Down))
                    Player.Pitch = Math.Clamp(Player.Pitch - ArrowLookRate * dt, -PitchLimit, PitchLimit);
            }

            // A click with a UI open belongs to the UI, never to the world behind it.
            MouseState mouse = !uiOpen ? Mouse.GetState()
                : new MouseState(Main.screenWidth / 2, Main.screenHeight / 2, 0, ButtonState.Released,
                    ButtonState.Released, ButtonState.Released, ButtonState.Released, ButtonState.Released);
            Vector2 lookDelta = Vector2.Zero;
            // Mouse look around the viewport center; skip recenter on the first
            // frame after enabling 3D or closing a UI so the camera never jumps.
            // Diorama mode keeps the free cursor for point-and-click aiming.
            if (!DioramaMode && !uiOpen)
            {
                int cx = Main.screenWidth / 2;
                int cy = Main.screenHeight / 2;
                if (_skipMouseRecenter)
                {
                    _skipMouseRecenter = false;
                }
                else
                {
                    int dx = mouse.X - cx;
                    int dy = mouse.Y - cy;
                    if (dx != 0 || dy != 0)
                    {
                        float sens = TerrariumConfig.Instance?.MouseSensitivity ?? 0.0024f;
                        lookDelta = new Vector2(dx, dy) * sens;
                        Player.Yaw -= dx * sens;
                        Player.Pitch = Math.Clamp(Player.Pitch - dy * sens, -PitchLimit, PitchLimit);
                    }
                    Mouse.SetPosition(cx, cy);
                }
            }

            // Once per press, like the mount on the same key: held, it would board after a dismount.
            bool mountPressed = keyboard.IsKeyDown(Keys.R) && !_wasR;
            _wasR = keyboard.IsKeyDown(Keys.R);

            float cartAccel;
            if (DioramaMode)
            {
                cartAccel = (keyboard.IsKeyDown(Keys.D) ? 1f : 0f) - (keyboard.IsKeyDown(Keys.A) ? 1f : 0f);
            }
            else
            {
                Vector3 fwd = new(-MathF.Sin(Player.Yaw), 0f, -MathF.Cos(Player.Yaw));
                Vector3 right = new(MathF.Cos(Player.Yaw), 0f, -MathF.Sin(Player.Yaw));
                cartAccel = Math.Clamp(fwd.X * forwardInput + right.X * rightInput, -1f, 1f);
            }

            mountPressed &= !Mount3D.TookMountKey();
            // Junctions follow the look, as ropes do: W and S already drive the cart. The diorama has no look.
            bool cartUp = DioramaMode ? forwardInput > 0f : Player.Pitch > 0.45f;
            bool cartDown = dropThrough || (DioramaMode ? forwardInput < 0f : Player.Pitch < -0.45f);
            bool ridingCart = Minecart3D.Update(dt, local, Player, cartAccel, jump, mountPressed, cartUp, cartDown);
            _tapClock += dt;
            Vector3 dashWish = Vector3.Zero;
            bool wDown = keyboard.IsKeyDown(Keys.W);
            bool sDown = keyboard.IsKeyDown(Keys.S);
            bool aDown = keyboard.IsKeyDown(Keys.A);
            bool dDown = keyboard.IsKeyDown(Keys.D);
            bool xDown = keyboard.IsKeyDown(Keys.X);
            bool doubleW = wDown && !_wasW && _tapClock - _lastTapW <= 0.26f;
            bool doubleS = sDown && !_wasS && _tapClock - _lastTapS <= 0.26f;
            bool doubleA = aDown && !_wasA && _tapClock - _lastTapA <= 0.26f;
            bool doubleD = dDown && !_wasD && _tapClock - _lastTapD <= 0.26f;
            bool xPressed = xDown && !_wasX;
            if (wDown && !_wasW) _lastTapW = _tapClock;
            if (sDown && !_wasS) _lastTapS = _tapClock;
            if (aDown && !_wasA) _lastTapA = _tapClock;
            if (dDown && !_wasD) _lastTapD = _tapClock;
            if (xDown && !_wasX) _lastTapX = _tapClock;
            _wasW = wDown; _wasS = sDown; _wasA = aDown; _wasD = dDown; _wasX = xDown;
            if (DioramaMode)
            {
                float moveX = (dDown ? 1f : 0f) - (aDown ? 1f : 0f);
                float moveZ = (sDown ? 1f : 0f) - (wDown ? 1f : 0f);
                if (doubleD || doubleA || doubleW || doubleS)
                    dashWish = new Vector3(moveX, 0f, moveZ);
                else if (xPressed)
                    dashWish = (moveX != 0f || moveZ != 0f) ? new Vector3(moveX, 0f, moveZ)
                        : new Vector3(-MathF.Sin(Player.FacingYaw), 0f, -MathF.Cos(Player.FacingYaw));
                if (!ridingCart)
                {
                    // Classic side-scroller + depth: A/D along X, W/S into/out of Z.
                    Player.UpdateDiorama(dt, moveX, moveZ, jump, sprint, dropThrough, local, dashWish);
                }
            }
            else
            {
                Vector3 fwd = new(-MathF.Sin(Player.Yaw), 0f, -MathF.Cos(Player.Yaw));
                Vector3 right = new(MathF.Cos(Player.Yaw), 0f, -MathF.Sin(Player.Yaw));
                if (doubleW) dashWish = fwd;
                else if (doubleS) dashWish = -fwd;
                else if (doubleD) dashWish = right;
                else if (doubleA) dashWish = -right;
                else if (xPressed)
                    dashWish = (forwardInput != 0f || rightInput != 0f)
                        ? fwd * forwardInput + right * rightInput
                        : fwd;
                if (!ridingCart)
                    Player.Update(dt, forwardInput, rightInput, jump, sprint, dropThrough, local, dashWish);
            }
            if (!ridingCart)
                Liquid3D.UpdatePlayerLiquid(dt, Player, jump);
            LiquidFlow3D.Step();
            FallingBlocks3D.Step(local, Player);
            PlayerBillboard3D.Tick(Player, local.HeldItem, ridingCart || Mount3D.IsRiding);
            Player.SyncToTerraria(local);
            if (!SandboxHooks.GodMode)
                Liquid3D.UpdatePlayerBreath(local, Player);
            Enemy3D.Update(dt, Player);
            if (!ridingCart)
            Melee3D.Update(dt, local, Player);
            RangedMagic3D.Update(dt, local, Player);
            Item3D.Update(dt, Player);
            WeaponVfx3D.Update(dt);
            MobilityVfx3D.Update(dt);

            GetAimRay(out Vector3 eye, out Vector3 dir, out float reach, mouse.X, mouse.Y);
            if (!DioramaMode && !Mount3D.IsDrill)
                reach = ToolReach(local, local.HeldItem, reach, placing: local.HeldItem?.createTile >= TileID.Dirt);
            _aimed = CurrentTarget = Raycast3D.Cast(eye, dir, reach, out Raycast3D.HitResult hit) ? hit : null;
            (_aimEye, _aimDir) = (eye, dir);
            SmartTools3D.Tunnel.Clear();
            SmartTools3D.PlaceTarget = null;
            float toolLimit = _aimed?.Distance ?? reach;
            if (!Mount3D.IsDrill && PropTarget3D.TryFind(eye, dir, toolLimit, local.HeldItem, out Raycast3D.HitResult prop))
            {
                CurrentTarget = prop;
                toolLimit = prop.Distance + 0.15f;
            }
            else if (SandboxHooks.SmartCursorActive && !DioramaMode && !Mount3D.IsDrill && local.HeldItem != null && local.HeldItem.pick > 0)
                ApplySmartCursor(eye, dir, reach);
            else if (!DioramaMode && !Mount3D.IsDrill && SmartTools3D.IsPlatformItem(local.HeldItem))
                TryFindPlaceCell(local, eye, dir, out _); // shows where it goes
            RangedMagic3D.UpdateChanneling(dt, local, Player, eye, dir, mouse.LeftButton == ButtonState.Pressed && !Mount3D.BlocksItems);
            _enemyInView = FindEnemyInCone(eye, dir);
            // Refresh vanilla lighting for 3D torches/campfires on outer Z
            // layers every half second; CollectNearbyLightProps does AddLight.
            if (Main.GameUpdateCount % 30 == 0)
            {
                _torchLightScratch.Clear();
                World3D.CollectNearbyLightProps(
                    (int)MathF.Floor(Player.Position.X), (int)MathF.Floor(-Player.Position.Y),
                    12, _torchLightScratch);
            }

            _mineCooldown -= dt;
            if (mouse.LeftButton != ButtonState.Pressed)
            {
                _poundRelease = true;
                _mineIdle += dt;
                if (_mineIdle > 0.35f)
                {
                    _mineDamage = 0f;
                    _wallDamage = 0f;
                    _hasMineTarget = false;
                    SandboxHooks.HasMiningTarget = false;
                }
            }
            else
                _mineIdle = 0f;
            if (SandboxHooks.TreeShakeTimer > 0f)
                SandboxHooks.TreeShakeTimer = MathF.Max(0f, SandboxHooks.TreeShakeTimer - dt);
            _placeCooldown -= dt;
            _rightPress.Track(mouse.RightButton == ButtonState.Pressed);
            UpdateHeldMotion(dt, local.HeldItem, mouse.LeftButton == ButtonState.Pressed && !DioramaMode && !Mount3D.BlocksItems, lookDelta);
            _torchCooldown -= dt;
            _dioramaCooldown -= dt;
            if (Mount3D.UpdateAbility(dt, local, Player, eye, dir, mouse.LeftButton == ButtonState.Pressed, mouse.RightButton == ButtonState.Pressed, DioramaMode))
                _mineCooldown = _placeCooldown = 0.05f; // the drill owns both buttons

            if (mouse.LeftButton == ButtonState.Pressed && _mineCooldown <= 0f)
            {
                bool broke = local.HeldItem is { IsAir: false } tool && (tool.pick > 0 || tool.axe > 0 || tool.hammer > 0)
                    && Breakables3D.Swing(eye, dir, 3f) > 0;
                Vector3 meleeOrigin = DioramaMode ? Player.Position + new Vector3(0f, Player3D.EyeHeight, 0f) : eye;
                Vector3 meleeDir = dir;
                if (DioramaMode)
                {
                    if (CurrentTarget.HasValue)
                    {
                        Vector3 hitCenter = new Vector3(CurrentTarget.Value.Tx + 0.5f, -(CurrentTarget.Value.Ty + 0.5f), CurrentTarget.Value.Z + 0.5f);
                        Vector3 delta = hitCenter - meleeOrigin;
                        meleeDir = delta.LengthSquared() > 1e-4f ? Vector3.Normalize(delta) : new Vector3(-MathF.Sin(Player.FacingYaw), 0f, -MathF.Cos(Player.FacingYaw));
                    }
                    else
                    {
                        meleeDir = new Vector3(-MathF.Sin(Player.FacingYaw), 0f, -MathF.Cos(Player.FacingYaw));
                    }
                }

                if (Melee3D.TryAttack(local, Player, meleeOrigin, meleeDir, out float meleeCooldown))
                {
                    PlayerBillboard3D.Use(local.HeldItem, meleeDir, meleeCooldown);
                    _mineCooldown = meleeCooldown;
                }
                else if (RangedMagic3D.IsCustom3D(local.HeldItem)
                    && RangedMagic3D.TryUse(local, Player, meleeOrigin, meleeDir, out float rangedCooldown))
                {
                    PlayerBillboard3D.Use(local.HeldItem, meleeDir, rangedCooldown);
                    _mineCooldown = rangedCooldown;
                }
                else if (Placing3D.IsExtractinatorItem(local.HeldItem)
                    && Placing3D.TryFindExtractinator(eye, dir, reach, out int exX, out int exY, out int exZ, out ushort exType)
                    && Placing3D.TryUseExtractinator(local, local.HeldItem, exX, exY, exZ, exType))
                {
                    float mult = exType == TileID.ChlorophyteExtractinator ? 0.33f : 1f;
                    _mineCooldown = ToolCooldown(local, local.HeldItem, usePickSpeed: false, extraMultiplier: mult);
                    PlayerBillboard3D.Use(local.HeldItem, dir, _mineCooldown);
                }
                else if (local.HeldItem != null && local.HeldItem.axe > 0 && TryChopTree(eye, dir))
                {
                    PlayerBillboard3D.Use(local.HeldItem, dir, _mineCooldown);
                }
                else if (CurrentTarget.HasValue && local.HeldItem != null
                    && local.HeldItem.type is ItemID.StaffofRegrowth or ItemID.AcornAxe
                    && Placing3D.TryUseRegrowth(local, local.HeldItem, CurrentTarget.Value.Tx, CurrentTarget.Value.Ty, CurrentTarget.Value.Z))
                {
                    _mineCooldown = ToolCooldown(local, local.HeldItem, usePickSpeed: false);
                    PlayerBillboard3D.Use(local.HeldItem, dir, _mineCooldown);
                }
                else if (CurrentTarget.HasValue && local.HeldItem != null && Placing3D.IsGrassSeedTile(local.HeldItem.createTile)
                    && Placing3D.Place(local, local.HeldItem, CurrentTarget.Value.Tx, CurrentTarget.Value.Ty, CurrentTarget.Value.Z))
                {
                    _mineCooldown = ToolCooldown(local, local.HeldItem, usePickSpeed: false);
                    PlayerBillboard3D.Use(local.HeldItem, dir, _mineCooldown);
                }
                else if (local.HeldItem?.hammer > 0
                    && TryFindSpecialPropHit(eye, dir, TileID.DemonAltar, ToolReach(local, local.HeldItem, 7.2f), out Raycast3D.HitResult altarHit))
                {
                    UpdateMiningProgress(local, altarHit, dir);
                }
                else if (local.HeldItem?.hammer > 0
                    && TryFindSpecialPropHit(eye, dir, TileID.ShadowOrbs, ToolReach(local, local.HeldItem, 7.2f), out Raycast3D.HitResult orbHit))
                {
                    UpdateMiningProgress(local, orbHit, dir);
                }
                else if (local.HeldItem != null && local.HeldItem.pick > 0
                    && (Crafting3D.TryMine(eye, dir, toolLimit, SandboxHooks.InstantMine)
                        || Chest3D.TryMine(eye, dir, toolLimit, SandboxHooks.InstantMine)
                        || Door3D.TryMine(eye, dir, toolLimit, SandboxHooks.InstantMine)))
                {
                    _mineCooldown = ToolCooldown(local, local.HeldItem, usePickSpeed: true);
                    PlayerBillboard3D.Use(local.HeldItem, dir, _mineCooldown);
                }
                else if (local.HeldItem != null && local.HeldItem.pick > 0
                    && TryFindSpecialPropHit(eye, dir, TileID.Heart, ToolReach(local, local.HeldItem, 7.2f), out Raycast3D.HitResult heartHit))
                {
                    UpdateMiningProgress(local, heartHit, dir);
                }
                else if (CurrentTarget.HasValue && local.HeldItem != null && local.HeldItem.pick > 0)
                {
                    UpdateMiningProgress(local, CurrentTarget.Value, dir);
                }
                else if (CurrentTarget is { } aimedProp && !World3D.IsSolid(aimedProp.Tx, aimedProp.Ty, aimedProp.Z)
                    && local.HeldItem is { } propTool && (propTool.axe > 0 || propTool.hammer > 0))
                {
                    UpdateMiningProgress(local, aimedProp, dir);
                }
                else if (CurrentTarget.HasValue && local.HeldItem?.hammer > 0 && _poundRelease
                    && TryPoundBlock(local, CurrentTarget.Value, dir))
                {
                    _poundRelease = false;
                }
                else if (local.HeldItem?.hammer > 0 && Player.CurrentLayer == Player.HomeLayer + 1 && dir.Z > 0f)
                {
                    // Reach across the corridor depth, limiting aim in the Terraria plane.
                    float wallReach = ToolReach(local, local.HeldItem, 7f);
                    Vector3 offset = dir * ((Renderer3D.WallZ - eye.Z) / dir.Z);
                    int tx = (int)MathF.Floor(eye.X + offset.X);
                    int ty = (int)MathF.Floor(-eye.Y - offset.Y);
                    if (offset.X * offset.X + offset.Y * offset.Y <= wallReach * wallReach
                        && World3D.InBounds(tx, ty, 0) && Main.tile[tx, ty].WallType != WallID.None
                        && !Raycast3D.Cast(eye, dir, offset.Length(), out _))
                    {
                        TryHammerWallAt(local, tx, ty, dir);
                    }
                }
                if (broke && _mineCooldown <= 0f)
                {
                    _mineCooldown = ToolCooldown(local, local.HeldItem, usePickSpeed: true);
                    PlayerBillboard3D.Use(local.HeldItem, dir, _mineCooldown);
                }
            }

            if (mouse.RightButton == ButtonState.Pressed && _placeCooldown <= 0f && _rightPress.CanInteract && !Minecart3D.IsRiding)
            {
                bool holdingPlaceable = local.HeldItem != null && local.HeldItem.createTile >= TileID.Dirt;
                bool lookingAtTrack = false;
                for (float t = 1f; t <= 5f && !lookingAtTrack; t += 0.5f)
                {
                    Vector3 point = eye + dir * t;
                    lookingAtTrack = MathF.Abs(point.Z - World3D.HomeZAt(new Vector2(point.X, -point.Y) * 16f)) <= 1f
                        && Minecart3D.HasTrackAt((int)MathF.Floor(point.X), (int)MathF.Floor(-point.Y));
                }
                if ((!holdingPlaceable || lookingAtTrack) && Minecart3D.TryMountNear(Player, eye, dir))
                {
                    _placeCooldown = 0.35f;
                    _rightPress.Interacted();
                }
            }

            // Right-click NPC talk / rescue, before chest/door.
            if (mouse.RightButton == ButtonState.Pressed && _placeCooldown <= 0f && _rightPress.CanInteract && !Minecart3D.IsRiding
                && TryInteractNearbyNpc(local, eye, dir))
            {
                if (local.talkNPC >= 0)
                    _skipMouseRecenter = true;
                _placeCooldown = 0.35f;
                _rightPress.Interacted();
            }
            if (mouse.RightButton == ButtonState.Pressed && _placeCooldown <= 0f && _rightPress.CanInteract
                && TryInteractNearbyChestOrDoor(local, eye, dir))
            {
                _placeCooldown = 0.25f;
                _rightPress.Interacted();
            }
            else if (mouse.RightButton == ButtonState.Pressed && _placeCooldown <= 0f && _rightPress.CanPlace)
            {
                if (local.HeldItem != null && local.HeldItem.createTile >= TileID.Dirt
                    && TryFindPlaceCell(local, eye, dir, out SmartTools3D.Point3 cell))
                {
                    if (Placing3D.Place(local, local.HeldItem, cell.X, cell.Y, cell.Z))
                    {
                        float placeCd = SmartTools3D.IsPlatformItem(local.HeldItem)
                            ? ToolCooldown(local, local.HeldItem, usePickSpeed: false, extraMultiplier: MathF.Max(0.05f, local.tileSpeed))
                            : 0.18f;
                        placeCd = Building3D.Cooldown(placeCd, TerrariumConfig.Instance?.PlaceSpeed ?? 1);
                        PlayerBillboard3D.Use(local.HeldItem, dir, MathF.Max(placeCd, 0.12f)); // an arm that still reads as a swing
                        _placeCooldown = placeCd;
                        _rightPress.Placed();
                        _placeBounce = 1f;
                    }
                }
            }
        }

        private static bool IsLightItem(Item held)
        {
            if (held == null || held.IsAir)
                return false;
            return SmartTools3D.IsTorch(held) || ItemID.Sets.Glowsticks[held.type]
                || held.type is ItemID.Flare or ItemID.BlueFlare or ItemID.SpelunkerFlare
                    or ItemID.CursedFlare or ItemID.RainbowFlare or ItemID.ShimmerFlare
                || held.createTile is TileID.Campfire or TileID.Candles;
        }

        // True when the player carries a portable light source (torch, glowstick,
        // campfire, flare, candle, Mining Helmet, or Shine Potion).
        public static bool IsHoldingLightSource()
        {
            Player player = Main.LocalPlayer;
            if (player == null)
                return false;
            if (IsLightItem(player.HeldItem))
                return true;
            if (player.head == ArmorIDs.Head.MiningHelmet)
                return true;
            return player.HasBuff(BuffID.Shine);
        }

        public override void ModifyInterfaceLayers(List<GameInterfaceLayer> layers)
        {
            // Standard 2D mode is untouched: no cursor deactivation and no
            // "Terrarium3D: Scene" insertion, so vanilla UI runs as-is.
            if (!Active3D && !AutoBoss2D)
                return;
            if (Active3D && !Main.gameMenu)
                foreach (GameInterfaceLayer layer in layers)
                    if (FloatingHud3D.Marks2DWorld(layer.Name))
                        layer.Active = false;
            // Hide Terraria's red cursor in 1st/3rd person gameplay; UI,
            // Diorama and 2D modes keep it automatically.
            if (Active3D && !DioramaMode && !Main.gameMenu && !IsUiOpen(Main.LocalPlayer))
            {
                for (int i = 0; i < layers.Count; i++)
                {
                    if (layers[i].Name is "Vanilla: Cursor" or "Vanilla: Mouse Text" or "Vanilla: Mouse Over")
                        layers[i].Active = false;
                }
            }
            foreach (GameInterfaceLayer layer in layers)
            {
                if (layer.Name == "Terrarium3D: Scene")
                    return;
            }

            int index = layers.FindIndex(l => l.Name == "Vanilla: Interface Logic 1");
            if (index < 0)
                index = 0;

            layers.Insert(index, new LegacyGameInterfaceLayer(
                "Terrarium3D: Scene",
                () =>
                {
                    if (!Main.gameMenu && (Active3D || AutoBoss2D))
                        Draw3DScene(Main.spriteBatch);
                    return true;
                },
                InterfaceScaleType.None));
        }

        // Static, camera-independent real Terraria biome backdrop, drawn
        // while the caller's SpriteBatch is still begun (before End()).
        private static void DrawStaticBiomeBackground(SpriteBatch spriteBatch)
        {
            int width = Main.screenWidth;
            int height = Main.screenHeight;
            if (spriteBatch == null || width <= 0 || height <= 0)
                return;

            bool underground = Renderer3D.IsUnderground(Main.LocalPlayer);

            if (_backgroundPixel == null)
            {
                try
                {
                    GraphicsDevice gd = Main.graphics?.GraphicsDevice;
                    if (gd != null)
                    {
                        _backgroundPixel = new Texture2D(gd, 1, 1);
                        _backgroundPixel.SetData(new[] { Color.White });
                    }
                }
                catch { _backgroundPixel = null; }
            }

            if (_backgroundPixel != null)
            {
                Color skyBase = Main.dayTime ? new Color(181, 227, 255) : new Color(26, 34, 78);
                spriteBatch.Draw(_backgroundPixel, new Rectangle(0, 0, width, height),
                    underground ? new Color(5, 5, 8) : skyBase);
            }

        }
        internal static Texture2D GetUndergroundBiomeTexture(Player player)
        {
            Texture2D bg = null;
            if (player == null)
                return null;
            if (player.ZoneUnderworldHeight)
            {
                // DrawUnderworldBackground draws layer 4 first, behind all silhouettes.
                int index = Main.underworldBG[4];
                if ((uint)index < TextureAssets.Underworld.Length && TextureAssets.Underworld[index] is { } asset)
                {
                    try
                    {
                        if (!asset.IsLoaded)
                            Main.Assets.Request<Texture2D>(asset.Name, ReLogic.Content.AssetRequestMode.ImmediateLoad);
                        bg = asset.Value;
                    }
                    catch { bg = null; }
                }
            }
            if (bg == null || bg.IsDisposed)
            {
                int id = UndergroundTexture(player);
                if (!TryGetBackground(id, out bg) && !TryGetBackground(3, out bg))
                    return null;
            }
            return bg;
        }
        private static int UndergroundTexture(Player player)
        {
            // Main.DrawBackground uses slots 1 and 3 for continuous dirt and
            // rock textures. Slots 0, 2 and 4 are narrow transition strips.
            bool rock = player.ZoneRockLayerHeight || player.Center.Y / 16f >= Main.rockLayer;
            if (player.ZoneUnderworldHeight) return 125 + Main.hellBackStyle;
            if (player.ZoneGlowshroom) return rock ? 65 : 63;
            if (player.ZoneSnow)
            {
                if (rock && player.ZoneCorrupt) return 200;
                if (rock && player.ZoneCrimson) return 201 + Main.worldID % 2;
                if (rock && player.ZoneHallow) return 203 + Main.worldID % 4;
                return Main.iceBackStyle switch
                {
                    0 => rock ? 32 : 33, 1 => rock ? 117 : 118,
                    2 => rock ? 167 : 165, _ => rock ? 119 : 120
                };
            }
            if (player.ZoneJungle)
                return Main.jungleBackStyle == 0 ? (rock ? 149 : 147) : (rock ? 156 : 154);
            if (rock && player.ZoneCorrupt) return 193 + Main.worldID % 4;
            if (rock && player.ZoneCrimson) return 188 + Main.worldID % 5;
            if (rock && player.ZoneHallow) return 197 + Main.worldID % 3;
            return Main.undergroundBackground switch
            {
                3 => rock ? 69 : 67, 4 => rock ? 72 : 71,
                5 => rock ? 76 : 74, 6 => rock ? 80 : 78,
                7 => rock ? 82 : 81, 8 => rock ? 86 : 84,
                9 => rock ? 89 : 87, 10 => rock ? 124 : 122,
                18 => 291, 19 => 293, 20 => 295, 21 => 297,
                _ => rock ? 3 : 2
            };
        }

        private static bool TryGetBackground(int bgId, out Texture2D tex)
        {
            tex = null;
            if (bgId < 0 || bgId >= TextureAssets.Background.Length)
                return false;
            try
            {
                if (TextureAssets.Background[bgId] == null)
                    return false;
                if (!TextureAssets.Background[bgId].IsLoaded)
                    Main.instance?.LoadBackground(bgId);
                tex = TextureAssets.Background[bgId]?.Value;
            }
            catch
            {
                tex = null;
            }
            return tex != null;
        }

        private void Draw3DScene(SpriteBatch spriteBatch)
        {
            if (spriteBatch == null || Main.graphics?.GraphicsDevice == null)
                return;

            if (Active3D && !Main.gameMenu)
            {
                GraphicsDevice gd = Main.graphics.GraphicsDevice;
                DrawStaticBiomeBackground(spriteBatch);
                spriteBatch.End();
                try
                {
                    (_renderer ??= new Renderer3D()).Draw(gd, Player, CurrentTarget);
                }
                finally
                {
                    spriteBatch.Begin(
                        SpriteSortMode.Deferred,
                        BlendState.AlphaBlend,
                        SamplerState.PointClamp,
                        DepthStencilState.None,
                        RasterizerState.CullCounterClockwise,
                        null,
                        Matrix.Identity);
                }

                Vector3 camEye;
                if (DioramaMode)
                    camEye = new Vector3(Player.Position.X, Player.Position.Y + 6.5f, -19.5f);
                else if (ThirdPersonMode)
                    GetChaseCamera(Player, out camEye, out _);
                else
                    camEye = Player.Position + new Vector3(0f, Player3D.EyeHeight, 0f);
                Liquid3D.DrawUnderwaterOverlay(spriteBatch, Player, camEye);
                FloatingHud3D.Draw(spriteBatch);

                DrawCrosshairAndStatus(spriteBatch, _renderer?.SampleHandLight(Player) ?? Color.White);
                if (!Main.gameMenu && !IsUiOpen(Main.LocalPlayer))
                    Grapple3D.DrawAimMarker(spriteBatch, _backgroundPixel, Main.LocalPlayer, Player,
                        _renderer?.LastViewProjection ?? Matrix.Identity, Main.screenWidth, Main.screenHeight, !DioramaMode);
                Danger3D.DrawHud(spriteBatch);
                DebugCapture.SceneDrawn();
            }
            else if (AutoBoss2D)
            {
                DrawBossNotice(spriteBatch);
            }
        }

        private static void DrawCrosshairAndStatus(SpriteBatch spriteBatch, Color handLight)
        {
            DynamicSpriteFont font = FontAssets.MouseText?.Value;
            if (font == null)
                return;

            Vector2 center = new Vector2(Main.screenWidth / 2f, Main.screenHeight / 2f);
            if (!DioramaMode && !IsUiOpen(Main.LocalPlayer))
            {
                Vector2 plusSize = font.MeasureString("+");
                Vector2 plusOrigin = plusSize * 0.5f;

                // Crisp crosshair: dark outline pass, then white.
                spriteBatch.DrawString(font, "+", center + new Vector2(1f, 0f), Color.Black, 0f, plusOrigin, 1f, SpriteEffects.None, 0f);
                spriteBatch.DrawString(font, "+", center + new Vector2(-1f, 0f), Color.Black, 0f, plusOrigin, 1f, SpriteEffects.None, 0f);
                spriteBatch.DrawString(font, "+", center + new Vector2(0f, 1f), Color.Black, 0f, plusOrigin, 1f, SpriteEffects.None, 0f);
                spriteBatch.DrawString(font, "+", center + new Vector2(0f, -1f), Color.Black, 0f, plusOrigin, 1f, SpriteEffects.None, 0f);
                spriteBatch.DrawString(font, "+", center, SandboxHooks.SmartCursorActive ? SmartTools3D.Yellow : Color.White, 0f, plusOrigin, 1f, SpriteEffects.None, 0f);
            }
            if (Player.IsAirborneFlightActive && _backgroundPixel != null && !_backgroundPixel.IsDisposed)
            {
                float frac = Player.WingFuelFraction;
                Rectangle bar = new Rectangle((int)(center.X - 28f), (int)(center.Y + 18f), 56, 5);
                spriteBatch.Draw(_backgroundPixel, bar, Color.Black);
                if (frac > 0.001f)
                    spriteBatch.Draw(_backgroundPixel, new Rectangle(bar.X + 1, bar.Y + 1, (int)(54f * frac), 3), new Color(180, 240, 255));
            }

            if (Reach3D.Label is { } reachLabel)
            {
                Vector2 at = center + new Vector2(16f, -26f);
                spriteBatch.DrawString(font, reachLabel, at + Vector2.One, Color.Black);
                spriteBatch.DrawString(font, reachLabel, at, Color.White);
            }

            if (CurrentTarget.HasValue)
            {
                Raycast3D.HitResult h = CurrentTarget.Value;
                string tileName = "Bloco";
                if (PropTarget3D.TryGetType(h, out ushort tType) && tType != TileID.Dirt)
                {
                    string raw = TileID.Search.GetName(tType);
                    if (!string.IsNullOrWhiteSpace(raw))
                        tileName = raw.Trim();
                }
                string label = h.Z == World3D.Home(h.Tx, h.Ty) ? $"{tileName} (Meio)" : tileName;
                Vector2 labelSize = font.MeasureString(label);
                Vector2 labelPos = center + new Vector2(-labelSize.X * 0.5f, 18f);
                spriteBatch.DrawString(font, label, labelPos + new Vector2(1f, 1f), Color.Black, 0f, Vector2.Zero, 1f, SpriteEffects.None, 0f);
                spriteBatch.DrawString(font, label, labelPos, SmartTools3D.Tunnel.Count > 0 ? SmartTools3D.Yellow : Color.White, 0f, Vector2.Zero, 1f, SpriteEffects.None, 0f);
            }

            float fx = -MathF.Sin(Player.Yaw);
            float fz = -MathF.Cos(Player.Yaw);
            string cameraLabel = CurrentCameraMode switch
            {
                CameraMode.FirstPerson => "1a Pessoa",
                CameraMode.ThirdPersonBehind => "3a Pessoa",
                _ => "Diorama 2.5D",
            };
            string dirLabel = DioramaMode ? ""
                : MathF.Abs(fx) >= MathF.Abs(fz)
                    ? (fx >= 0f ? "Leste (->)" : "Oeste (<-)")
                    : (fz < 0f ? "Vidro Frente" : "Vidro Fundo");
            Renderer3D.GetBiomeColors(out _, out _, out string biomeName);
            string camKey = CameraKey().ToString();
            string status = DioramaMode
                ? $"3D | {cameraLabel} | Z {Player.CurrentLayer}/{World3D.Depth} | {biomeName} | [V] 2D  [{camKey}] Camera"
                : $"3D | {cameraLabel} | Z {Player.CurrentLayer}/{World3D.Depth} | {dirLabel} | {biomeName} | [V] 2D  [{camKey}] Camera";
            Vector2 statusPos = new Vector2(12f, Main.screenHeight - 36f);
            spriteBatch.DrawString(font, status, statusPos + new Vector2(1f, 1f), Color.Black, 0f, Vector2.Zero, 1f, SpriteEffects.None, 0f);
            spriteBatch.DrawString(font, status, statusPos, Color.White, 0f, Vector2.Zero, 1f, SpriteEffects.None, 0f);

            // Highlight the middle layer in the status bar.
            if (Player.CurrentLayer == Player.HomeLayer + 1)
            {
                Vector2 statusSize = font.MeasureString(status);
                Vector2 meioPos = statusPos + new Vector2(statusSize.X, 0f);
                spriteBatch.DrawString(font, " (Meio)", meioPos + new Vector2(1f, 1f), Color.Black, 0f, Vector2.Zero, 1f, SpriteEffects.None, 0f);
                spriteBatch.DrawString(font, " (Meio)", meioPos, Color.Goldenrod, 0f, Vector2.Zero, 1f, SpriteEffects.None, 0f);
            }
            bool holdingBlock = Main.LocalPlayer != null && Main.LocalPlayer.HeldItem != null && Main.LocalPlayer.HeldItem.createTile >= TileID.Dirt;
            if (Minecart3D.IsRiding || Mount3D.IsRiding || ((TerrariumConfig.Instance?.ShowControlsHint ?? true) && (holdingBlock || CurrentTarget.HasValue || _enemyInView != null)))
            {
                string hint = Minecart3D.IsRiding
                    ? "Carrinho | [R] Sair  [Espaco] Pular  [Olhar p/ cima ou baixo] Bifurcacao"
                    : Mount3D.IsRiding ? Mount3D.Hint
                    : "[Esq] Minerar/Atacar  [Dir] Colocar  [C] Descer plat.  [G] Meio  [F] Tocha";
                if (SandboxHooks.SmartCursorActive && !Minecart3D.IsRiding && !Mount3D.IsRiding)
                    hint += "  [Ctrl] Smart";
                // Right-aligned at the bottom-right, above the status line:
                // the bottom-left (x=12, y=screenHeight-60..140) is where
                // Terraria's Main.NewText chat messages stack.
                float hintWidth = font.MeasureString(hint).X;
                Vector2 hintPos = new Vector2(
                    Math.Max(12f, Main.screenWidth - hintWidth - 12f),
                    statusPos.Y - font.MeasureString("Ag").Y - 2f);
                spriteBatch.DrawString(font, hint, hintPos + new Vector2(1f, 1f), Color.Black, 0f, Vector2.Zero, 1f, SpriteEffects.None, 0f);
                spriteBatch.DrawString(font, hint, hintPos, new Color(255, 255, 255, 160), 0f, Vector2.Zero, 1f, SpriteEffects.None, 0f);
            }

            if ((TerrariumConfig.Instance?.ShowHeldItem ?? true) && CurrentCameraMode == CameraMode.FirstPerson && !Mount3D.BlocksItems)
                DrawHeldItemViewmodel(spriteBatch, handLight);
        }

        private static bool IsChopper(Item item) => item.pick > 0 || item.axe > 0 || item.hammer > 0;

        // Visual cadence only. Mining, damage and placement keep their own cooldowns.
        private static float CycleTicks(Item item)
        {
            int ticks = IsChopper(item) ? item.useTime : item.useAnimation;
            if (ticks <= 0)
                ticks = Math.Max(item.useTime, item.useAnimation);
            return Math.Clamp(ticks > 0 ? ticks : 15, 11, 27);
        }

        private static void UpdateHeldMotion(float dt, Item held, bool pressed, Vector2 lookDelta)
        {
            Vector3 v = Player.Velocity;
            float speed = Player.OnGround ? MathF.Sqrt(v.X * v.X + v.Z * v.Z) : 0f;
            _sway = MathHelper.Lerp(_sway, MathHelper.Clamp(speed / 14f, 0f, 1f), 0.18f);
            _jumpLag = MathHelper.Lerp(_jumpLag, Math.Clamp(v.Y, -14f, 14f), 0.22f);
            _lookLag = Vector2.Clamp(_lookLag * 0.81f - lookDelta * 85f,
                new Vector2(-21f, -13f), new Vector2(21f, 13f));
            _stride = (_stride + dt * (5f + 5f * _sway)) % MathHelper.TwoPi;
            _placeBounce = Math.Max(0f, _placeBounce - dt / 0.17f);

            int itemType = held?.type ?? ItemID.None;
            if (_motionItem != itemType || CurrentCameraMode != CameraMode.FirstPerson || itemType == ItemID.None)
            {
                _motionItem = itemType;
                _swingLoopPhase = 0f;
                _isAttacking = false;
                if (CurrentCameraMode != CameraMode.FirstPerson || itemType == ItemID.None)
                    return;
            }

            // Let the wrist return to rest even if the click was only one tick.
            if (!pressed && !_isAttacking)
                return;

            _isAttacking = true;
            _swingLoopPhase += dt * 60f / CycleTicks(held);
            if (_swingLoopPhase >= 1f - 0.00001f)
            {
                _slashParity = !_slashParity;
                _isAttacking = pressed;
                _swingLoopPhase = pressed ? Math.Max(0f, _swingLoopPhase - 1f) : 0f;
            }
        }

        private static float Ease(float phase, float from, float to)
            => MathHelper.SmoothStep(0f, 1f, (phase - from) / (to - from));

        private static void ApplyTap(float t, ref Vector2 pos, ref float rotation, ref float scale)
        {
            float push = Ease(t, 0.10f, 0.38f);
            float pull = Ease(t, 0f, 0.10f) * (1f - push);
            float tap = push * (1f - Ease(t, 0.38f, 1f));
            pos += new Vector2(10f, 7f) * pull + new Vector2(-61f, -28f) * tap;
            rotation += 0.11f * pull - 0.38f * tap;
            scale *= 1f + 0.14f * tap;
        }

        // First-person held-item viewmodel: bottom-right, walking bob, swing.
        private static void DrawHeldItemViewmodel(SpriteBatch spriteBatch, Color handLight)
        {
            Player local = Main.LocalPlayer;
            Item held = local?.HeldItem;
            if (held == null || held.type <= ItemID.None || held.type >= TextureAssets.Item.Length)
                return;

            var asset = TextureAssets.Item[held.type];
            if (asset == null || !asset.IsLoaded)
                return;
            Texture2D tex = asset.Value;
            if (tex == null)
                return;

            Rectangle frame = Renderer3D.ItemFrame(held.type, tex);
            float scale = Math.Min(4f, 140f / Math.Max(frame.Width, frame.Height));
            float breath = MathF.Sin(Main.GlobalTimeWrappedHourly * 2.2f);
            float step = MathF.Sin(_stride) * _sway;
            Vector2 pos = new Vector2(Main.screenWidth - 225f + 17f * step,
                Main.screenHeight - 86f + 3f * breath + 9f * _sway * MathF.Sin(2f * _stride));
            pos += _lookLag + new Vector2(0f, _jumpLag);
            float rotation = -0.78f + 0.055f * step + 0.015f * breath + _lookLag.X * 0.004f;

            float t = _swingLoopPhase;
            if (_isAttacking && IsChopper(held))
            {
                // Pull back, accelerate into contact, then kick back and settle.
                float slam = Ease(t * t, 0.27f * 0.27f, 0.49f * 0.49f);
                float pullRemaining = Math.Max(0f, 1f - t / 0.27f);
                float wind = (1f - pullRemaining * pullRemaining) * (1f - slam);
                float strike = slam * (1f - Ease(t, 0.65f, 1f));
                float recoil = Ease(t, 0.49f, 0.60f) * (1f - Ease(t, 0.60f, 0.76f));
                pos += new Vector2(38f, -54f) * wind + new Vector2(-115f, 23f) * strike
                    + new Vector2(17f, -24f) * recoil;
                rotation += 0.79f * wind - 1.49f * strike + 0.36f * recoil;
                scale *= 1f + 0.16f * strike - 0.06f * recoil;
            }
            else if (_isAttacking && held.useStyle == ItemUseStyleID.Rapier)
            {
                float jab = Ease(t, 0.15f, 0.37f);
                float pull = Ease(t, 0f, 0.15f) * (1f - jab);
                float reach = jab * (1f - Ease(t, 0.42f, 0.96f));
                pos += new Vector2(25f, 13f) * pull + new Vector2(-134f, -66f) * reach;
                rotation += 0.18f * pull - 0.94f * reach;
                scale *= 1f - 0.06f * pull + 0.19f * reach;
            }
            else if (_isAttacking && held.damage > 0 && held.CountsAsClass(DamageClass.Melee)
                && held.createTile < TileID.Dirt && !IsHoldingLightSource())
            {
                float direction = _slashParity ? -1f : 1f;
                float arc = direction * (Ease(t, 0f, 0.23f) - 2f * Ease(t, 0.23f, 0.57f) + Ease(t, 0.63f, 1f));
                float thrust = Ease(t, 0.17f, 0.41f) * (1f - Ease(t, 0.45f, 0.94f));
                pos += new Vector2(84f * arc - 91f * thrust, -54f * thrust - 24f * direction * arc);
                rotation += 1.15f * arc - 0.31f * thrust;
                scale *= 1f + 0.17f * thrust;
            }
            else if (_isAttacking && _placeBounce <= 0f)
                ApplyTap(t, ref pos, ref rotation, ref scale);

            // Quick-torch also taps the wrist when a different item is equipped.
            if (_placeBounce > 0f)
                ApplyTap(1f - _placeBounce, ref pos, ref rotation, ref scale);

            Vector2 grip = new Vector2(frame.Width * 0.14f, frame.Height * 0.86f);
            Color tint = IsLightItem(held) ? Color.White : handLight;
            spriteBatch.Draw(tex, pos, frame, tint, rotation, grip, scale, SpriteEffects.None, 0f);
        }

        // Cone check: closest hostile NPC within 6.5 tiles of the eye along dir.
        private static NPC FindEnemyInCone(Vector3 eye, Vector3 dir)
        {
            NPC best = null;
            float bestDist = 6.5f;
            for (int i = 0; i < Main.npc.Length; i++)
            {
                NPC npc = Main.npc[i];
                if (!npc.active || npc.friendly || npc.lifeMax <= 5 || npc.dontTakeDamage)
                    continue;

                Vector3 to = new Vector3(npc.Center.X / 16f, -npc.Center.Y / 16f, Enemy3D.GetZ(npc)) - eye;
                float dist = to.Length();
                if (dist > bestDist || dist < 0.001f)
                    continue;
                if (Vector3.Dot(to / dist, dir) <= 0.86f)
                    continue;

                best = npc;
                bestDist = dist;
            }
            return best;
        }

        internal bool TryInteractNearbyNpc(Player local, Vector3 eye, Vector3 dir)
            => Interact3D.TryInteractNpc(local, eye, dir);

        // Right-click tile and return-portal interaction in 3D: exact ray-voxel hits
        // routed through vanilla's TileInteractionsUse (so locked chests, temple doors,
        // dressers, beds, altars, switches, signs, and modded tiles all follow vanilla),
        // with a forgiving cone fallback for off-Home and Home chests/doors/props.
        private bool TryInteractNearbyChestOrDoor(Player local, Vector3 eye, Vector3 dir)
        {
            if (local == null || dir.LengthSquared() < 1e-6f)
                return false;
            Vector3 dirNorm = Vector3.Normalize(dir);
            const float maxReach = 6.5f;
            float solidDist = Raycast3D.Cast(eye, dirNorm, maxReach, out Raycast3D.HitResult solidHit)
                ? solidHit.Distance
                : maxReach;
            float rayLimit = MathF.Min(maxReach, solidDist + 0.05f);

            if (Interact3D.TryInteractReturnPortal(local, eye, dirNorm, rayLimit))
                return true;

            // Pass 1: exact ray-box hits across off-Home objects and all non-air Home tiles.
            bool rayDoor = Door3D.TryRayHit(eye, dirNorm, rayLimit, out Door3D.DoorRecord hitDoor, out float doorT);
            bool rayChest = Chest3D.TryRayHit(eye, dirNorm, rayLimit, out Chest3D.StoredChest hitChest, out int hitChestTy, out float chestT);
            bool rayProp = Interact3D.TryRayHitOffHome(eye, dirNorm, rayLimit, out Interact3D.Target hitProp, out float propT);
            bool rayBuff = Hazards3D.TryRayHitToggleableOffHome(eye, dirNorm, rayLimit, out int buffTx, out int buffTy, out int buffZ, out float buffT);
            float offHomeT = rayLimit + 1f;
            int offKind = 0; // 1=door, 2=chest, 3=prop, 4=toggleable buff prop
            if (rayDoor && doorT < offHomeT) { offHomeT = doorT; offKind = 1; }
            if (rayChest && chestT < offHomeT) { offHomeT = chestT; offKind = 2; }
            if (rayProp && propT < offHomeT) { offHomeT = propT; offKind = 3; }
            if (rayBuff && buffT < offHomeT) { offHomeT = buffT; offKind = 4; }

            Span<int> homeXs = stackalloc int[16];
            Span<int> homeYs = stackalloc int[16];
            Span<float> homeTs = stackalloc float[16];
            int homeCount = 0;

            int baseTx = (int)MathF.Floor(eye.X);
            int baseTy = (int)MathF.Floor(-eye.Y);
            for (int tx = Math.Max(0, baseTx - 7); tx <= Math.Min(Main.maxTilesX - 1, baseTx + 7); tx++)
            {
                for (int ty = Math.Max(0, baseTy - 7); ty <= Math.Min(Main.maxTilesY - 1, baseTy + 7); ty++)
                {
                    Tile t = Main.tile[tx, ty];
                    if (!t.HasTile || t.TileType == TileID.MinecartTrack)
                        continue;
                    float pz = World3D.GetPropZ(tx, ty, t.TileType);
                    if (MathF.Abs(pz - eye.Z) > rayLimit + 1f)
                        continue;
                    Vector3 min = new(tx, -(ty + 1), pz - 0.5f);
                    Vector3 max = new(tx + 1, -ty, pz + 0.5f);
                    if (!Interact3D.RayIntersectsBox(eye, dirNorm, min, max, out float tEnter) || tEnter > rayLimit)
                        continue;

                    // Insert sorted by ascending tEnter.
                    int pos = homeCount < homeTs.Length ? homeCount++ : homeTs.Length - 1;
                    if (pos == homeTs.Length - 1 && tEnter >= homeTs[pos])
                        continue;
                    while (pos > 0 && tEnter < homeTs[pos - 1])
                    {
                        homeXs[pos] = homeXs[pos - 1];
                        homeYs[pos] = homeYs[pos - 1];
                        homeTs[pos] = homeTs[pos - 1];
                        pos--;
                    }
                    homeXs[pos] = tx;
                    homeYs[pos] = ty;
                    homeTs[pos] = tEnter;
                }
            }

            int idx = 0;
            while (idx < homeCount && homeTs[idx] < offHomeT)
            {
                if (Interact3D.TryUseHome(local, homeXs[idx], homeYs[idx]))
                    return true;
                idx++;
            }
            if (offKind == 1)
                return Door3D.Toggle(hitDoor.Tx, hitDoor.TopY, hitDoor.Z, dirNorm.X >= 0f ? 1 : -1);
            if (offKind == 2)
                return Chest3D.Interact(local, hitChest, hitChestTy);
            if (offKind == 3)
                return Interact3D.UseOffHome(local, hitProp);
            if (offKind == 4)
                return Hazards3D.ToggleOffHomePropLit(buffTx, buffTy, buffZ);
            while (idx < homeCount)
            {
                if (Interact3D.TryUseHome(local, homeXs[idx], homeYs[idx]))
                    return true;
                idx++;
            }

            // Pass 2: forgiving cone fallback for off-Home and Home chests/dressers/doors/props.
            float bestDist = maxReach;
            int bestTx = 0, bestTy = 0;
            bool found = false;
            for (int tx = Math.Max(0, baseTx - 7); tx <= Math.Min(Main.maxTilesX - 1, baseTx + 7); tx++)
            {
                for (int ty = Math.Max(0, baseTy - 7); ty <= Math.Min(Main.maxTilesY - 1, baseTy + 7); ty++)
                {
                    Tile t = Main.tile[tx, ty];
                    if (!t.HasTile || !(Chest3D.IsChestTile(t.TileType) || Door3D.IsDoorTile(t.TileType)
                        || Interact3D.IsRightClickProp(t.TileType)))
                        continue;
                    Vector3 pos = new(tx + 0.5f, -(ty + 0.5f), World3D.GetPropZ(tx, ty, t.TileType));
                    Vector3 to = pos - eye;
                    float dist = to.Length();
                    if (dist > bestDist || dist < 0.001f)
                        continue;
                    if (Vector3.Dot(to / dist, dirNorm) <= 0.85f)
                        continue;
                    found = true;
                    bestDist = dist;
                    bestTx = tx;
                    bestTy = ty;
                }
            }
            bool has3DChest = Chest3D.TryFindClosestInCone(eye, dirNorm, bestDist, out Chest3D.StoredChest best3D, out int best3DTy, out float dist3D);
            float limitProp = has3DChest ? dist3D : bestDist;
            bool has3DProp = Interact3D.TryFindClosestOffHome(eye, dirNorm, limitProp,
                out Interact3D.Target prop3D, out float distProp);
            float limitDoor = has3DProp ? distProp : limitProp;
            bool has3DDoor = Door3D.TryFindClosestInCone(eye, dirNorm, limitDoor,
                out Door3D.DoorRecord door3D, out float distDoor);
            if (has3DDoor && (!found || distDoor < bestDist)
                && (!has3DChest || distDoor < dist3D)
                && (!has3DProp || distDoor < distProp))
                return Door3D.Toggle(door3D.Tx, door3D.TopY, door3D.Z, dirNorm.X >= 0f ? 1 : -1);
            if (has3DProp && (!found || distProp < bestDist) && (!has3DChest || distProp < dist3D))
                return Interact3D.UseOffHome(local, prop3D);
            if (has3DChest && (!found || dist3D < bestDist))
                return Chest3D.Interact(local, best3D, best3DTy);

            if (!found)
                return false;

            return Interact3D.TryUseHome(local, bestTx, bestTy);
        }

        private delegate int PickaxeDamageFn(Player player, int x, int y, int pickPower, int hitBufferIndex, Tile tileTarget);

        private static readonly PickaxeDamageFn VanillaPickaxeDamage = typeof(Player)
            .GetMethod("GetPickaxeDamage", BindingFlags.NonPublic | BindingFlags.Instance)
            .CreateDelegate<PickaxeDamageFn>();

        // Tool reach in tiles: base 3D reach adjusted by the item's tileBoost (and blockRange when placing).
        internal static float ToolReach(Player local, Item held, float baseReach, bool placing = false)
        {
            int boost = held?.tileBoost ?? 0;
            int extra = placing && local != null ? local.blockRange : 0;
            return MathF.Max(2f, baseReach + boost + extra);
        }

        // Vanilla swing interval in seconds. Non-channel pickaxes scale with pickSpeed; drills use useTime directly.
        internal static float ToolCooldown(Player local, Item held, bool usePickSpeed, float extraMultiplier = 1f)
        {
            int baseUseTime = held != null && held.useTime > 0 ? held.useTime : 15;
            float mult = extraMultiplier;
            if (usePickSpeed && held is { channel: false } && local != null)
                mult *= MathF.Max(0.05f, local.pickSpeed);
            int ticks;
            try
            {
                ticks = local != null && held != null
                    ? CombinedHooks.TotalUseTime(baseUseTime * mult, local, held)
                    : (int)(baseUseTime * mult);
            }
            catch
            {
                ticks = (int)(baseUseTime * mult);
            }
            return Math.Max(1, ticks) / 60f;
        }

        private static bool SafeCanKillTile(int tx, int ty, ushort tileType, bool homeSlice)
        {
            try
            {
                if (homeSlice)
                    return WorldGen.CanKillTile(tx, ty);
                bool blockDamaged = false;
                return TileLoader.CanKillTile(tx, ty, tileType, ref blockDamaged);
            }
            catch
            {
                return true;
            }
        }

        // Vanilla Player.GetPickaxeDamage rules on any depth layer, including modded MinPick/MineResist.
        internal static int GetPickaxeDamageAt(Player local, int tx, int ty, int z, int pickPower, ushort tileType)
        {
            if (pickPower <= 0 || tileType == TileID.MysticSnakeRope)
                return 0;
            if (tileType < Main.tileHammer.Length && Main.tileHammer[tileType])
                return 0;
            if (tileType < Main.tileAxe.Length && Main.tileAxe[tileType])
                return 0;
            if (!World3D.InBounds(tx, ty, z))
                return 0;

            int dmg;
            Tile cell = Main.tile[tx, ty];
            bool useLive = cell.HasTile && cell.TileType == tileType
                && (z == World3D.Home(tx, ty) || PropTarget3D.IsHomeProp(tx, ty) && PropTarget3D.LayerOf(tx, ty) == z);
            if (useLive)
            {
                int hitBuf = local.hitTile != null ? local.hitTile.HitObject(tx, ty, 1) : 0;
                dmg = VanillaPickaxeDamage(local, tx, ty, pickPower, hitBuf, cell);
                if (!SafeCanKillTile(tx, ty, tileType, homeSlice: true))
                    dmg = 0;
            }
            else
            {
                var (active, type, fx, fy) = (cell.HasTile, cell.TileType, cell.TileFrameX, cell.TileFrameY);
                try
                {
                    cell.HasTile = true;
                    (cell.TileType, cell.TileFrameX, cell.TileFrameY) = (tileType, 0, 0);
                    dmg = VanillaPickaxeDamage(local, tx, ty, pickPower, 0, cell);
                    if (!SafeCanKillTile(tx, ty, tileType, homeSlice: false))
                        dmg = 0;
                }
                finally
                {
                    cell.HasTile = active;
                    (cell.TileType, cell.TileFrameX, cell.TileFrameY) = (type, fx, fy);
                }
            }
            if (Main.getGoodWorld)
                dmg *= 2;
            return Math.Max(0, dmg);
        }

        // Vanilla axe damage per hit: trees use axe*1.2, cactus uses axe*3*1.2, modded tiles divide by MineResist.
        internal static int GetAxeDamageAt(int tx, int ty, int axePower, ushort tileType)
        {
            if (axePower <= 0 || !World3D.InBounds(tx, ty, 0))
                return 0;
            int dmg = tileType < Main.tileNoFail.Length && Main.tileNoFail[tileType] ? 100 : 0;
            ModTile mod = TileLoader.GetTile(tileType);
            if (mod != null)
            {
                dmg += (int)(axePower / mod.MineResist);
            }
            else
            {
                dmg += tileType == TileID.Cactus
                    ? (int)(axePower * 3 * 1.2f)
                    : (int)(axePower * 1.2f);
                if (Main.getGoodWorld)
                    dmg = (int)(dmg * 1.3);
            }
            if (!SafeCanKillTile(tx, ty, tileType, homeSlice: true))
                dmg = 0;
            return Math.Max(0, dmg);
        }

        // Vanilla hammer damage on Main.tileHammer tiles (Shadow Orbs, Demon/Crimson Altars, modded).
        internal static int GetHammerDamageAt(int tx, int ty, int z, int hammerPower, ushort tileType, out bool hurtAltar)
        {
            hurtAltar = false;
            if (hammerPower <= 0 || !World3D.InBounds(tx, ty, z))
                return 0;
            int dmg = tileType < Main.tileNoFail.Length && Main.tileNoFail[tileType] ? 100 : 0;
            ModTile mod = TileLoader.GetTile(tileType);
            dmg += mod != null ? (int)(hammerPower / mod.MineResist) : hammerPower;
            if (!SafeCanKillTile(tx, ty, tileType, z == World3D.HomeOf(tx, ty)))
                dmg = 0;
            if (tileType == TileID.DemonAltar && (hammerPower < 80 || !Main.hardMode))
            {
                dmg = 0;
                hurtAltar = true;
            }
            return Math.Max(0, dmg);
        }

        // Vanilla wall hammering: checks CanPlayerSmashWall and deals hammer * 1.5 per swing at useTime / 2.
        internal bool TryHammerWallAt(Player local, int tx, int ty, Vector3 aim)
        {
            Item held = local?.HeldItem;
            if (held == null || held.hammer <= 0 || !World3D.InBounds(tx, ty, 0))
                return false;
            if (Main.tile[tx, ty].WallType == WallID.None)
                return false;
            if (!Terraria.Player.CanPlayerSmashWall(tx, ty))
                return false;

            _mineCooldown = ToolCooldown(local, held, usePickSpeed: false, extraMultiplier: 0.5f);
            PlayerBillboard3D.Use(held, aim, _mineCooldown);
            if (_wallHitTx != tx || _wallHitTy != ty)
            {
                _wallHitTx = tx;
                _wallHitTy = ty;
                _wallDamage = 0f;
            }
            int damage = (int)(held.hammer * 1.5f);
            _wallDamage = SandboxHooks.InstantMine ? 100f : _wallDamage + damage;
            if (_wallDamage < 100f)
            {
                SoundEngine.PlaySound(SoundID.Dig);
                return true;
            }
            _wallDamage = 0f;
            _wallHitTx = _wallHitTy = -1;
            World3D.EditTiles(tx, ty, () => WorldGen.KillWall(tx, ty));
            SoundEngine.PlaySound(SoundID.Dig);
            return true;
        }

        // Vanilla block sloping/pounding on the vanilla 2D layer (where the 3D view renders half-blocks and wedges).
        internal bool TryPoundBlock(Player local, Raycast3D.HitResult h, Vector3 aim)
        {
            Item held = local?.HeldItem;
            if (held == null || held.hammer <= 0 || h.Z != World3D.Home(h.Tx, h.Ty) || !World3D.InBounds(h.Tx, h.Ty, h.Z))
                return false;
            int x = h.Tx, y = h.Ty;
            Tile tile = Main.tile[x, y];
            if (!tile.HasTile)
                return false;
            if (tile.TileType < Main.tileHammer.Length && Main.tileHammer[tile.TileType])
                return false;
            bool canPound = (tile.TileType < Main.tileSolid.Length && Main.tileSolid[tile.TileType])
                || tile.TileType is TileID.MinecartTrack or TileID.Traps or TileID.WirePipe or TileID.LogicSensor
                || (tile.TileType < TileID.Sets.CanBeSloped.Length && TileID.Sets.CanBeSloped[tile.TileType]);
            if (!canPound)
                return false;
            if (WorldGen.IsLockedDoor(x, y - 1) || WorldGen.IsLockedDoor(x, y + 1))
                return false;

            _mineCooldown = ToolCooldown(local, held, usePickSpeed: false);
            PlayerBillboard3D.Use(held, aim, _mineCooldown);

            bool changed = false;
            World3D.EditTiles(x, y, () =>
            {
                bool modHandled = false;
                try { modHandled = TileLoader.Slope(x, y, Main.tile[x, y].TileType); } catch { }
                if (modHandled)
                {
                    changed = true;
                    return;
                }
                Tile t = Main.tile[x, y];
                if (t.TileType < TileID.Sets.Platforms.Length && TileID.Sets.Platforms[t.TileType])
                {
                    if (t.IsHalfBlock)
                    {
                        WorldGen.PoundTile(x, y);
                    }
                    else
                    {
                        int first = 1, second = 2;
                        if ((x + 1 < Main.maxTilesX && y > 0 && Main.tile[x + 1, y - 1].TileType < TileID.Sets.Platforms.Length && TileID.Sets.Platforms[Main.tile[x + 1, y - 1].TileType])
                            || (x > 0 && y + 1 < Main.maxTilesY && Main.tile[x - 1, y + 1].TileType < TileID.Sets.Platforms.Length && TileID.Sets.Platforms[Main.tile[x - 1, y + 1].TileType])
                            || (WorldGen.SolidTile(x + 1, y) && !WorldGen.SolidTile(x - 1, y)))
                        {
                            first = 2;
                            second = 1;
                        }
                        if ((int)t.Slope == 0)
                            WorldGen.SlopeTile(x, y, first);
                        else if ((int)t.Slope == first)
                            WorldGen.SlopeTile(x, y, second);
                        else
                        {
                            WorldGen.SlopeTile(x, y, 0);
                            WorldGen.PoundTile(x, y);
                        }
                    }
                    changed = true;
                }
                else if (t.TileType == TileID.MinecartTrack)
                {
                    changed = Minecart.FrameTrack(x, y, pound: true);
                }
                else if ((t.IsHalfBlock || t.Slope != SlopeType.Solid)
                    && (t.TileType >= Main.tileSolidTop.Length || !Main.tileSolidTop[t.TileType]))
                {
                    int dir = 1, first = 1, second = 2;
                    if ((WorldGen.SolidTile(x + 1, y) || Main.tile[x + 1, y].Slope is SlopeType.SlopeDownLeft or SlopeType.SlopeUpLeft)
                        && !WorldGen.SolidTile(x - 1, y))
                    {
                        first = 2;
                        second = 1;
                    }
                    if (WorldGen.SolidTile(x, y - 1) && !WorldGen.SolidTile(x, y + 1))
                        dir = -1;
                    int cur = (int)t.Slope;
                    if (dir == 1)
                    {
                        if (cur == 0) WorldGen.SlopeTile(x, y, first);
                        else if (cur == first) WorldGen.SlopeTile(x, y, second);
                        else if (cur == second) WorldGen.SlopeTile(x, y, first + 2);
                        else if (cur == first + 2) WorldGen.SlopeTile(x, y, second + 2);
                        else WorldGen.SlopeTile(x, y, 0);
                    }
                    else
                    {
                        if (cur == 0) WorldGen.SlopeTile(x, y, first + 2);
                        else if (cur == first + 2) WorldGen.SlopeTile(x, y, second + 2);
                        else if (cur == second + 2) WorldGen.SlopeTile(x, y, first);
                        else if (cur == first) WorldGen.SlopeTile(x, y, second);
                        else WorldGen.SlopeTile(x, y, 0);
                    }
                    changed = true;
                }
                else
                {
                    changed = WorldGen.PoundTile(x, y);
                }
            });
            return changed;
        }

        // Ray-sphere probe for non-solid 2x2 interactive crystal/orb props
        // (Life Crystal, Shadow Orb, Crimson Heart) so pickaxes/hammers can
        // target them even though Raycast3D passes through non-solid tiles.
        private static bool TryFindSpecialPropHit(Vector3 eye, Vector3 dir, ushort targetType, float maxReach, out Raycast3D.HitResult result)
        {
            result = default;
            int cx = (int)MathF.Floor(eye.X);
            int cy = (int)MathF.Floor(-eye.Y);
            int range = Math.Max(7, (int)MathF.Ceiling(maxReach) + 1);
            int minX = Math.Max(1, cx - range);
            int maxX = Math.Min(Main.maxTilesX - 2, cx + range);
            int minY = Math.Max(1, cy - range);
            int maxY = Math.Min(Main.maxTilesY - 2, cy + range);
            float bestT = maxReach;
            bool found = false;
            for (int tx = minX; tx <= maxX; tx++)
            for (int ty = minY; ty <= maxY; ty++)
            {
                Tile t = Main.tile[tx, ty];
                if (!t.HasTile || t.TileType != targetType)
                    continue;
                float pz = World3D.GetPropZ(tx, ty, targetType);
                Vector3 center = new(tx + 0.5f, -(ty + 0.5f), pz);
                Vector3 to = center - eye;
                float proj = Vector3.Dot(to, dir);
                if (proj <= 0.15f || proj >= bestT)
                    continue;
                float perpSq = (to - dir * proj).LengthSquared();
                if (perpSq > 1.35f * 1.35f)
                    continue;
                bestT = proj;
                result = new Raycast3D.HitResult(tx, ty, (int)MathF.Floor(pz), 0, 1, 0, proj);
                found = true;
            }
            return found;
        }

        // Progressive mining: each swing deals vanilla GetPickaxeDamage (or hammer power on
        // hammer-only tiles) until accumulated damage reaches 100, then breaks. InstantMine = 1 hit.
        private void UpdateMiningProgress(Player local, Raycast3D.HitResult h, Vector3 aim)
        {
            Item held = local.HeldItem;
            bool isCrystal = World3D.InBounds(h.Tx, h.Ty, h.Z)
                && Main.tile[h.Tx, h.Ty].HasTile
                && Main.tile[h.Tx, h.Ty].TileType is TileID.Heart or TileID.ShadowOrbs or TileID.DemonAltar;
            // A prop the player placed has an override, which has to go with it.
            bool isSpecial = isCrystal || World3D.InBounds(h.Tx, h.Ty, h.Z) && PropTarget3D.IsHomeProp(h.Tx, h.Ty)
                && PropTarget3D.LayerOf(h.Tx, h.Ty) == h.Z && !World3D.TryGetOverride(h.Tx, h.Ty, h.Z, out _);
            bool isPlatform = World3D.TryGetPlatformType(h.Tx, h.Ty, h.Z, out ushort platType);
            bool isSolid = World3D.TryGetTileType(h.Tx, h.Ty, h.Z, out ushort solidType);
            ushort propType = 0;
            bool isProp = !isSpecial && !isPlatform && !isSolid
                && World3D.TryGetOverride(h.Tx, h.Ty, h.Z, out propType);
            ushort targetType = isSpecial ? Main.tile[h.Tx, h.Ty].TileType
                : isPlatform ? platType
                : isSolid ? solidType
                : isProp ? propType : (ushort)0;

            bool hammerTile = targetType < Main.tileHammer.Length && Main.tileHammer[targetType];
            _mineCooldown = ToolCooldown(local, held, usePickSpeed: !hammerTile);
            if (!_hasMineTarget || _mineTx != h.Tx || _mineTy != h.Ty || _mineZ != h.Z)
            {
                _hasMineTarget = true;
                _mineTx = h.Tx;
                _mineTy = h.Ty;
                _mineZ = h.Z;
                _mineDamage = 0f;
            }

            if (!isSpecial && !isPlatform && !isSolid && !isProp)
            {
                if (!World3D.MineBlock(h.Tx, h.Ty, h.Z)
                    && !World3D.MinePlatform(h.Tx, h.Ty, h.Z)
                    && !World3D.MineOverrideProp(h.Tx, h.Ty, h.Z)
                    && !World3D.MineOverrideProp(h.PlaceTx, h.PlaceTy, h.PlaceZ))
                    _mineCooldown = 0.16f;
                else
                    PlayerBillboard3D.Use(held, aim, _mineCooldown);
                _mineDamage = 0f;
                _hasMineTarget = false;
                SandboxHooks.HasMiningTarget = false;
                return;
            }

            PlayerBillboard3D.Use(held, aim, _mineCooldown);
            bool hurtAltar = false;
            bool axeTile = targetType < Main.tileAxe.Length && Main.tileAxe[targetType];
            int damage = axeTile ? SafeCanKillTile(h.Tx, h.Ty, targetType, isSpecial) ? (int)((held?.axe ?? 0) * 1.2f) : 0
                : hammerTile
                ? GetHammerDamageAt(h.Tx, h.Ty, h.Z, held?.hammer ?? 0, targetType, out hurtAltar)
                : GetPickaxeDamageAt(local, h.Tx, h.Ty, h.Z, held?.pick ?? 0, targetType);

            if (hurtAltar)
            {
                SandboxHooks.HasMiningTarget = false;
                SandboxHooks.MiningProgress = 0f;
                local.Hurt(PlayerDeathReason.ByOther(4), local.statLife / 2, -local.direction);
                SoundEngine.PlaySound(SoundID.Tink);
                return;
            }
            if (SandboxHooks.InstantMine)
            {
                _mineDamage = 100f;
            }
            else if (damage <= 0)
            {
                SandboxHooks.HasMiningTarget = false;
                SandboxHooks.MiningProgress = 0f;
                SoundEngine.PlaySound(SoundID.Tink);
                return;
            }
            else
            {
                _mineDamage += damage;
            }

            SandboxHooks.HasMiningTarget = true;
            SandboxHooks.MiningTx = h.Tx;
            SandboxHooks.MiningTy = h.Ty;
            SandboxHooks.MiningZ = h.Z;
            SandboxHooks.MiningProgress = Math.Clamp(_mineDamage / 100f, 0f, 1f);
            SandboxHooks.MiningHitTick = Main.GameUpdateCount;

            if (_mineDamage < 100f)
            {
                SoundEngine.PlaySound(SoundID.Tink);
                return;
            }
            _mineDamage = 0f;
            _hasMineTarget = false;
            SandboxHooks.HasMiningTarget = false;
            SandboxHooks.MiningProgress = 0f;
            if (isSpecial)
            {
                ushort specialType = Main.tile[h.Tx, h.Ty].TileType;
                float pz = World3D.GetPropZ(h.Tx, h.Ty, specialType);
                Item3D.RecordDropHint(h.Tx + 0.5f, -(h.Ty + 0.5f), pz);
                World3D.EditTiles(h.Tx, h.Ty, () => WorldGen.KillTile(h.Tx, h.Ty, noItem: false));
                if (isCrystal)
                    SoundEngine.PlaySound(SoundID.Shatter);
            }
            else if (isPlatform)
                World3D.MinePlatform(h.Tx, h.Ty, h.Z);
            else if (isSolid)
                World3D.MineBlock(h.Tx, h.Ty, h.Z);
            else
                World3D.MineOverrideProp(h.Tx, h.Ty, h.Z);
        }

        // Vanilla's Auto Select, asking the 3D crosshair what is being looked at. False: vanilla handles it,
        // which is also how letting go brings the old item back.
        private bool TrySmartSelect(Player local)
        {
            if (!local.controlTorch || local.selectedItem == 58 || local.itemAnimation != 0 || IsUiOpen(local))
                return false;
            int strategy = AimedStrategy(local, out int tx, out int ty);
            if (!World3D.InBounds(tx, ty, 0))
                return false;
            SmartTools3D.Select(local, tx, ty, strategy, keepTool: local.controlUseItem);
            return true;
        }

        private int AimedStrategy(Player local, out int tx, out int ty)
        {
            float reach = CurrentTarget?.Distance ?? 6.5f;
            tx = CurrentTarget?.Tx ?? (int)MathF.Floor(_aimEye.X);
            ty = CurrentTarget?.Ty ?? (int)MathF.Floor(-_aimEye.Y);
            int strategy = CurrentTarget.HasValue ? SmartTools3D.Pickaxe : local.wet ? SmartTools3D.WetLight : SmartTools3D.FarLight;
            if (Placing3D.TryFindExtractinator(_aimEye, _aimDir, reach, out int exX, out int exY, out _, out _))
                (tx, ty, strategy) = (exX, exY, SmartTools3D.Extractinator);
            else if (TryFindSpecialPropHit(_aimEye, _aimDir, TileID.DemonAltar, reach, out _)
                || TryFindSpecialPropHit(_aimEye, _aimDir, TileID.ShadowOrbs, reach, out _))
                strategy = SmartTools3D.Hammer;
            else if (TryFindSpecialPropHit(_aimEye, _aimDir, TileID.Heart, reach, out _))
                strategy = SmartTools3D.Pickaxe;
            else if (TryFindTree(_aimEye, _aimDir, MathF.Min(reach, 6.5f), 0.97f, out int treeX, out int treeY, out _))
                (tx, ty, strategy) = (treeX, treeY, SmartTools3D.Axe);
            return strategy;
        }

        // Where the held block goes: against the block under the crosshair, or where the Smart Cursor puts it.
        private bool TryFindPlaceCell(Player local, Vector3 eye, Vector3 dir, out SmartTools3D.Point3 cell)
        {
            bool found = FindPlaceCell(local, eye, dir, out cell);
            SmartTools3D.PlaceTarget = found && !DioramaMode && SmartTools3D.IsPlatformItem(local.HeldItem) ? cell : null;
            return found;
        }

        private bool FindPlaceCell(Player local, Vector3 eye, Vector3 dir, out SmartTools3D.Point3 cell)
        {
            Item held = local.HeldItem;
            float reach = ToolReach(local, held, 7f, placing: true);
            if (SandboxHooks.SmartCursorActive && !DioramaMode && SmartTools3D.IsTorch(held))
                return SmartTools3D.FindTorchCell(eye, dir, reach, out cell);
            if (SandboxHooks.SmartCursorActive && !DioramaMode && SmartTools3D.IsPlatformItem(held))
                return SmartTools3D.FindPlatformCell(eye, dir, reach, Player, out cell);
            if (SmartTools3D.FindPlatformFace(eye, dir, CurrentTarget?.Distance ?? reach, out cell))
                return SmartTools3D.IsPlatformItem(held) || Player.CanPlaceAt(cell.X, cell.Y, cell.Z); // a platform does not trap the player
            if (CurrentTarget is { } h)
            {
                cell = new(h.PlaceTx, h.PlaceTy, h.PlaceZ);
                return Player.CanPlaceAt(cell.X, cell.Y, cell.Z);
            }
            cell = default;
            if (!SandboxHooks.SmartCursorActive || DioramaMode)
                return false;
            bool platform = TileID.Sets.Platforms[held.createTile];
            return (platform || Main.tileSolid[held.createTile] && !Main.tileSolidTop[held.createTile] && !Main.tileFrameImportant[held.createTile])
                && SmartTools3D.FindBuildCell(eye, dir, reach, Player, platform, out cell);
        }

        // Vanilla's Smart Cursor for pickaxes: the next block of a tunnel the size of the player.
        private void ApplySmartCursor(Vector3 eye, Vector3 dir, float reach)
        {
            if (SmartTools3D.FindDigCell(Player, eye, dir, reach, out Raycast3D.HitResult next))
                CurrentTarget = next;
        }

        // The nearest tree or cactus tile within the cone around the crosshair (cone: cosine of its half angle).
        private static bool TryFindTree(Vector3 eye, Vector3 dir, float reach, float cone, out int bestTx, out int bestTy, out float bestDist)
        {
            int range = Math.Max(7, (int)MathF.Ceiling(reach) + 1);
            int baseTx = (int)MathF.Floor(eye.X);
            int baseTy = (int)MathF.Floor(-eye.Y);
            bestTx = bestTy = 0;
            bestDist = reach;
            bool found = false;
            for (int tx = baseTx - range; tx <= baseTx + range; tx++)
            {
                if (tx < 0 || tx >= Main.maxTilesX)
                    continue;
                for (int ty = baseTy - range; ty <= baseTy + range; ty++)
                {
                    if (ty < 0 || ty >= Main.maxTilesY)
                        continue;
                    Tile tile = Main.tile[tx, ty];
                    if (!tile.HasTile || (!World3D.IsTree(tile.TileType)
                        && (tile.TileType >= Main.tileAxe.Length || !Main.tileAxe[tile.TileType])))
                        continue;
                    Vector3 to = new Vector3(tx + 0.5f + World3D.TreeLean(tx, ty), -(ty + 0.5f),
                        World3D.GetPropZ(tx, ty, tile.TileType)) - eye;
                    float dist = to.Length();
                    if (dist > reach || dist < 0.001f)
                        continue;
                    if (Vector3.Dot(to / dist, dir) <= cone)
                        continue;
                    if (!found || dist < bestDist)
                    {
                        found = true;
                        bestDist = dist;
                        bestTx = tx;
                        bestTy = ty;
                    }
                }
            }
            return found;
        }

        // Chop a real Terraria tree/cactus where it is drawn when an axe is held
        // and a tree sits inside the look cone within reach.
        private bool TryChopTree(Vector3 eye, Vector3 dir)
        {
            Player local = Main.LocalPlayer;
            Item held = local?.HeldItem;
            int axePower = held != null && held.axe > 0 ? held.axe : 30;
            if (!TryFindTree(eye, dir, ToolReach(local, held, 6.5f), 0.88f, out int bestTx, out int bestTy, out _))
                return false;
            ushort treeType = Main.tile[bestTx, bestTy].TileType;
            _mineCooldown = ToolCooldown(local, held, usePickSpeed: false);
            int dmg = GetAxeDamageAt(bestTx, bestTy, axePower, treeType);
            if (!SandboxHooks.InstantMine && dmg <= 0)
            {
                SoundEngine.PlaySound(SoundID.Tink);
                return true;
            }
            if (_treeChopTx != bestTx || _treeChopTy != bestTy)
            {
                _treeChopTx = bestTx;
                _treeChopTy = bestTy;
                _treeChopDamage = 0f;
            }
            _treeChopDamage = SandboxHooks.InstantMine ? 100f : _treeChopDamage + dmg;
            if (_treeChopDamage < 100f)
            {
                SandboxHooks.ShakingTreeTx = bestTx;
                SandboxHooks.TreeShakeTimer = 0.25f;
                SoundEngine.PlaySound(SoundID.Dig);
                return true;
            }
            _treeChopDamage = 0f;
            // The whole tree above the cut drops, and a hint only reaches a few tiles.
            float treeZ = World3D.GetPropZ(bestTx, bestTy, treeType);
            for (int y = bestTy; y >= 0 && Main.tile[bestTx, y].HasTile && Main.tile[bestTx, y].TileType == treeType; y -= 3)
                Item3D.RecordDropHint(bestTx + 0.5f, -y - 0.5f, treeZ);
            World3D.EditTiles(bestTx, bestTy, () => WorldGen.KillTile(bestTx, bestTy, noItem: false));
            SoundEngine.PlaySound(SoundID.Dig);
            return true;
        }

        private void DrawBossNotice(SpriteBatch spriteBatch)
        {
            DynamicSpriteFont font = FontAssets.MouseText?.Value;
            if (font == null)
                return;

            string text = _announcedBossDead ? "Boss derrotado! [V] voltar ao 3D" : "Modo Boss 2D â€¢ [V] voltar ao 3D";
            Vector2 size = font.MeasureString(text);
            Vector2 pos = new Vector2(12f, Main.screenHeight - size.Y - 12f);
            spriteBatch.DrawString(font, text, pos + new Vector2(1f, 1f), new Color(0, 0, 0, 160), 0f, Vector2.Zero, 1f, SpriteEffects.None, 0f);
            spriteBatch.DrawString(font, text, pos, new Color(255, 255, 255, 180), 0f, Vector2.Zero, 1f, SpriteEffects.None, 0f);
        }
    }
}
