using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Terraria;
using Terraria.Audio;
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
        private static NPC _enemyInView;

        private Renderer3D _renderer;
        private static Texture2D _backgroundPixel;

        private bool _skipMouseRecenter;
        private float _mineCooldown;
        private float _placeCooldown;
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
        private int _treeChopHits, _treeChopTx, _treeChopTy;
        private float _smartCooldown;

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
                    if (!IsUiOpen(self))
                    {
                        GetAimRay(self, out Vector3 eye, out Vector3 dir, out _);
                        int spawned = Projectile3D.RunItemCheckIn3D(p => orig(p), self, eye, dir);
                        if (spawned > 0 && held != null && !held.IsAir && !Melee3D.IsMeleeWeapon(held))
                            PlayerBillboard3D.Use(held, dir, Math.Clamp(Math.Max(held.useAnimation, held.useTime) / 60f, 0.12f, 0.55f));
                        return;
                    }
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
            _treeChopHits = 0;
            _smartCooldown = 0f;
            SandboxHooks.HasMiningTarget = false;
            SandboxHooks.LastPrismActive = false;
            WeaponVfx3D.Reset();
            MobilityVfx3D.Reset();
            CurrentCameraMode = TerrariumConfig.Instance?.DefaultCameraMode ?? CameraMode.FirstPerson;
            Enemy3D.Reset();
            Footsteps3D.Reset();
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
            Footsteps3D.Reset();
            Melee3D.Reset();
            RangedMagic3D.Reset();
            Item3D.Reset();
            World3D.Reset();
            SkyIsland3D.Reset();
            Minecart3D.Reset();
            _wasDead = false;
            _mineDamage = 0f;
            _hasMineTarget = false;
            _treeChopHits = 0;
            _smartCooldown = 0f;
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

        // K is Cheat Sheet's ToggleCheatSheetHotbar keybind; J is free.
        internal static Keys CameraKey()
            => ModLoader.TryGetMod("CheatSheet", out _) ? Keys.J : Keys.K;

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
            bool sprint = keyboard.IsKeyDown(Keys.LeftShift) || keyboard.IsKeyDown(Keys.RightShift);
            bool dropThrough = keyboard.IsKeyDown(Keys.LeftControl) || keyboard.IsKeyDown(Keys.C);

            // [K] / [J] Cycle FirstPerson -> ThirdPersonBehind -> Diorama25D -> FirstPerson.
            // Cheat Sheet's CheatSheetPlayer.ProcessTriggers toggles its hotbar
            // on its ToggleCheatSheetHotbar keybind, which is also K, so with
            // Cheat Sheet loaded every K press would flip both. Camera uses J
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
            // [Alt] / [Tab] Smart Cursor 3D toggle (0.3s cooldown).
            if ((keyboard.IsKeyDown(Keys.LeftAlt) || keyboard.IsKeyDown(Keys.Tab)) && _smartCooldown <= 0f)
            {
                _smartCooldown = 0.3f;
                SandboxHooks.SmartCursorActive = !SandboxHooks.SmartCursorActive;
                Main.NewText(SandboxHooks.SmartCursorActive ? "Smart Cursor 3D ON" : "Smart Cursor 3D OFF", 140, 255, 160);
            }

            // [F] Quick-torch: place a real torch at the targeted spot.
            if (keyboard.IsKeyDown(Keys.F) && _torchCooldown <= 0f)
            {
                Item torch = null;
                for (int i = 0; i < local.inventory.Length; i++)
                {
                    Item item = local.inventory[i];
                    if (item != null && !item.IsAir && item.type == ItemID.Torch && item.stack > 0)
                    {
                        torch = item;
                        break;
                    }
                }

                if (torch != null && CurrentTarget.HasValue)
                {
                    Raycast3D.HitResult h = CurrentTarget.Value;
                    if (Placing3D.Place(local, torch, h.PlaceTx, h.PlaceTy, h.PlaceZ))
                    {
                        PlayerBillboard3D.Use(torch, Vector3.Zero, 0.25f);
                        _placeBounce = 1f;
                    }
                    _torchCooldown = 0.25f;
                }
                else if (torch == null)
                {
                    Main.NewText("Sem tochas no inventario!", 255, 190, 120);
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
            bool ridingCart = Minecart3D.Update(dt, local, Player, cartAccel, jump, mountPressed);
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
            PlayerBillboard3D.Tick(Player, local.HeldItem, ridingCart || Mount3D.IsRiding);
            Player.SyncToTerraria(local);
            if (!SandboxHooks.GodMode)
                Liquid3D.UpdatePlayerBreath(local, Player);
            Enemy3D.Update(dt, Player);
            if (!ridingCart)
                Footsteps3D.Update(dt, Player, sprint);
            Melee3D.Update(dt, local, Player);
            RangedMagic3D.Update(dt, local, Player);
            Item3D.Update(dt, Player);
            WeaponVfx3D.Update(dt);
            MobilityVfx3D.Update(dt);

            GetAimRay(out Vector3 eye, out Vector3 dir, out float reach, mouse.X, mouse.Y);
            CurrentTarget = Raycast3D.Cast(eye, dir, reach, out Raycast3D.HitResult hit) ? hit : null;
            if (SandboxHooks.SmartCursorActive && !DioramaMode && local.HeldItem != null && local.HeldItem.pick > 0)
                ApplySmartCursor(local, eye);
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
            _smartCooldown -= dt;
            if (mouse.LeftButton != ButtonState.Pressed)
            {
                _mineIdle += dt;
                if (_mineIdle > 0.35f)
                {
                    _mineDamage = 0f;
                    _hasMineTarget = false;
                    SandboxHooks.HasMiningTarget = false;
                }
            }
            else
                _mineIdle = 0f;
            if (SandboxHooks.TreeShakeTimer > 0f)
                SandboxHooks.TreeShakeTimer = MathF.Max(0f, SandboxHooks.TreeShakeTimer - dt);
            _placeCooldown -= dt;
            UpdateHeldMotion(dt, local.HeldItem, mouse.LeftButton == ButtonState.Pressed && !DioramaMode && !Mount3D.BlocksItems, lookDelta);
            _torchCooldown -= dt;
            _dioramaCooldown -= dt;
            if (Mount3D.UpdateAbility(dt, local, Player, eye, dir, mouse.LeftButton == ButtonState.Pressed, mouse.RightButton == ButtonState.Pressed, DioramaMode))
                _mineCooldown = _placeCooldown = 0.05f; // the drill owns both buttons

            if (mouse.LeftButton == ButtonState.Pressed && _mineCooldown <= 0f)
            {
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
                else if (local.HeldItem != null && local.HeldItem.axe > 0 && TryChopTree(eye, dir))
                {
                    PlayerBillboard3D.Use(local.HeldItem, dir, _mineCooldown);
                }
                else if (local.HeldItem != null && local.HeldItem.pick > 0
                    && (Crafting3D.TryMine(eye, dir, CurrentTarget?.Distance ?? reach, SandboxHooks.InstantMine)
                        || Chest3D.TryMine(eye, dir, CurrentTarget?.Distance ?? reach, SandboxHooks.InstantMine)
                        || Door3D.TryMine(eye, dir, CurrentTarget?.Distance ?? reach, SandboxHooks.InstantMine)))
                {
                    _mineCooldown = Math.Clamp(local.HeldItem.useTime / 60f, 0.12f, 0.35f);
                    PlayerBillboard3D.Use(local.HeldItem, dir, _mineCooldown);
                }
                else if (local.HeldItem != null && local.HeldItem.pick > 0
                    && TryFindSpecialPropHit(eye, dir, TileID.Heart, out Raycast3D.HitResult heartHit))
                {
                    UpdateMiningProgress(local, heartHit, dir);
                }
                else if (CurrentTarget.HasValue && local.HeldItem != null && local.HeldItem.pick > 0)
                {
                    UpdateMiningProgress(local, CurrentTarget.Value, dir);
                }
                else if (local.HeldItem?.hammer > 0
                    && TryFindSpecialPropHit(eye, dir, TileID.ShadowOrbs, out Raycast3D.HitResult orbHit))
                {
                    UpdateMiningProgress(local, orbHit, dir);
                }
                else if (local.HeldItem?.hammer > 0 && Player.CurrentLayer == Player.HomeLayer + 1 && dir.Z > 0f)
                {
                    // Reach across the corridor depth, limiting aim in the Terraria plane.
                    Vector3 offset = dir * ((Renderer3D.WallZ - eye.Z) / dir.Z);
                    int tx = (int)MathF.Floor(eye.X + offset.X);
                    int ty = (int)MathF.Floor(-eye.Y - offset.Y);
                    if (offset.X * offset.X + offset.Y * offset.Y <= 49f
                        && World3D.InBounds(tx, ty, 0) && Main.tile[tx, ty].WallType != WallID.None
                        && !Raycast3D.Cast(eye, dir, offset.Length(), out _))
                    {
                        World3D.EditTiles(tx, ty, () => WorldGen.KillWall(tx, ty));
                        if (Main.tile[tx, ty].WallType == WallID.None)
                            PlayerBillboard3D.Use(local.HeldItem, dir, 0.16f);
                        _mineCooldown = 0.16f;
                    }
                }
            }

            if (mouse.RightButton == ButtonState.Pressed && _placeCooldown <= 0f && !Minecart3D.IsRiding)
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
                    _placeCooldown = 0.35f;
            }

            // Right-click Town NPC talk: closest town NPC within 6.8 blocks
            // in front of the crosshair (dot > 0.86), before chest/door.
            if (mouse.RightButton == ButtonState.Pressed && _placeCooldown <= 0f && !Minecart3D.IsRiding && Main.npc != null)
            {
                NPC bestNpc = null;
                float bestDist = float.MaxValue;
                for (int i = 0; i < Main.npc.Length; i++)
                {
                    NPC n = Main.npc[i];
                    if (!n.active || !n.townNPC)
                        continue;
                    Vector3 delta = Enemy3D.GetWorldCenter(n) - eye;
                    float dist = delta.Length();
                    if (dist > 6.8f || dist < 0.01f || Vector3.Dot(delta / dist, dir) <= 0.86f)
                        continue;
                    if (dist < bestDist)
                    {
                        bestDist = dist;
                        bestNpc = n;
                    }
                }
                if (bestNpc != null)
                {
                    local.SetTalkNPC(bestNpc.whoAmI);
                    Main.npcChatText = bestNpc.GetChat();
                    Main.playerInventory = false;
                    SoundEngine.PlaySound(SoundID.MenuOpen);
                    _skipMouseRecenter = true;
                    _placeCooldown = 0.35f;
                }
            }
            if (mouse.RightButton == ButtonState.Pressed && _placeCooldown <= 0f
                && TryInteractNearbyChestOrDoor(local, eye, dir))
            {
                _placeCooldown = 0.25f;
            }
            else if (mouse.RightButton == ButtonState.Pressed && _placeCooldown <= 0f && CurrentTarget.HasValue)
            {
                Raycast3D.HitResult h = CurrentTarget.Value;
                ushort tileType = 0;
                bool interactive = World3D.TryGetTileType(h.Tx, h.Ty, h.Z, out tileType)
                    && (Door3D.IsDoorTile(tileType)
                        || (h.Z == World3D.HomeOf(h.Tx, h.Ty) && (tileType == TileID.Containers || tileType == TileID.Containers2)));

                if (interactive)
                {
                    if (h.Z != World3D.HomeOf(h.Tx, h.Ty) && Door3D.IsDoorTile(tileType))
                        Door3D.Toggle(h.Tx, h.Ty, h.Z, dir.X >= 0f ? 1 : -1);
                    else if (tileType == TileID.ClosedDoor)
                        World3D.EditTiles(h.Tx, h.Ty, () => WorldGen.OpenDoor(h.Tx, h.Ty, 1));
                    else if (tileType == TileID.OpenDoor)
                        World3D.EditTiles(h.Tx, h.Ty, () => WorldGen.CloseDoor(h.Tx, h.Ty));
                    else if (tileType is TileID.TallGateClosed or TileID.TallGateOpen)
                        World3D.EditTiles(h.Tx, h.Ty, () => WorldGen.ShiftTallGate(h.Tx, h.Ty, tileType == TileID.TallGateOpen));
                    else
                    {
                        int chestIndex = Chest.FindChest(h.Tx, h.Ty);
                        if (chestIndex >= 0)
                        {
                            Chest3D.BeforeOpenVanilla(local);
                            local.OpenChest(h.Tx, h.Ty, chestIndex);
                        }
                    }
                    _placeCooldown = 0.25f;
                }
                else if (local.HeldItem != null && local.HeldItem.createTile >= TileID.Dirt
                    && Player.CanPlaceAt(h.PlaceTx, h.PlaceTy, h.PlaceZ))
                {
                    if (Placing3D.Place(local, local.HeldItem, h.PlaceTx, h.PlaceTy, h.PlaceZ))
                    {
                        PlayerBillboard3D.Use(local.HeldItem, dir, 0.18f);
                        _placeCooldown = 0.18f;
                        _placeBounce = 1f;
                    }
                }
            }
            // Right-click weapon alt-fire (Tome of Infinite Wisdom, Sky Dragon's Fury,
            // Brand of the Inferno / Sergeant United Shield, Portal Gun, minion targetting, etc.)
            if (mouse.RightButton == ButtonState.Pressed && _placeCooldown <= 0f
                && !Mount3D.BlocksItems && !Minecart3D.IsRiding && !uiOpen
                && local.HeldItem != null && !local.HeldItem.IsAir
                && local.HeldItem.createTile < TileID.Dirt)
            {
                local.controlUseTile = true;
                try { local.ItemCheck_ManageRightClickFeatures(); } catch { }
            }
        }

        // True when the held item is a portable light source (torch, glowstick,
        // sticky glowstick, campfire, flare, or anything that places torches).
        public static bool IsHoldingLightSource()
        {
            Item held = Main.LocalPlayer?.HeldItem;
            if (held == null || held.IsAir)
                return false;
            return held.type == ItemID.Torch
                || held.type == ItemID.Glowstick
                || held.type == ItemID.StickyGlowstick
                || held.type == ItemID.Campfire
                || held.type == ItemID.Flare
                || held.createTile == TileID.Torches;
        }

        public override void ModifyInterfaceLayers(List<GameInterfaceLayer> layers)
        {
            // Standard 2D mode is untouched: no cursor deactivation and no
            // "Terrarium3D: Scene" insertion, so vanilla UI runs as-is.
            if (!Active3D && !AutoBoss2D)
                return;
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

                DrawCrosshairAndStatus(spriteBatch);
                Danger3D.DrawHud(spriteBatch);
                DebugCapture.SceneDrawn();
            }
            else if (AutoBoss2D)
            {
                DrawBossNotice(spriteBatch);
            }
        }

        private static void DrawCrosshairAndStatus(SpriteBatch spriteBatch)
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
                spriteBatch.DrawString(font, "+", center, Color.White, 0f, plusOrigin, 1f, SpriteEffects.None, 0f);
            }
            if (Player.IsAirborneFlightActive && _backgroundPixel != null && !_backgroundPixel.IsDisposed)
            {
                float frac = Player.WingFuelFraction;
                Rectangle bar = new Rectangle((int)(center.X - 28f), (int)(center.Y + 18f), 56, 5);
                spriteBatch.Draw(_backgroundPixel, bar, Color.Black);
                if (frac > 0.001f)
                    spriteBatch.Draw(_backgroundPixel, new Rectangle(bar.X + 1, bar.Y + 1, (int)(54f * frac), 3), new Color(180, 240, 255));
            }

            if (CurrentTarget.HasValue)
            {
                Raycast3D.HitResult h = CurrentTarget.Value;
                string tileName = "Bloco";
                if (World3D.TryGetTileType(h.Tx, h.Ty, h.Z, out ushort tType) && tType != TileID.Dirt)
                {
                    string raw = TileID.Search.GetName(tType);
                    if (!string.IsNullOrWhiteSpace(raw))
                        tileName = raw.Trim();
                }
                string label = h.Z == World3D.Home(h.Tx, h.Ty) ? $"{tileName} (Meio)" : tileName;
                Vector2 labelSize = font.MeasureString(label);
                Vector2 labelPos = center + new Vector2(-labelSize.X * 0.5f, 18f);
                spriteBatch.DrawString(font, label, labelPos + new Vector2(1f, 1f), Color.Black, 0f, Vector2.Zero, 1f, SpriteEffects.None, 0f);
                spriteBatch.DrawString(font, label, labelPos, Color.White, 0f, Vector2.Zero, 1f, SpriteEffects.None, 0f);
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
            string camKey = CameraKey() == Keys.J ? "J" : "K";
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
                    ? "Carrinho | [R] Sair  [Espaco] Pular"
                    : Mount3D.IsRiding ? Mount3D.Hint
                    : "[Esq] Minerar/Atacar  [Dir] Colocar  [Ctrl/C] Descer plat.  [G] Meio  [F] Tocha";
                if (SandboxHooks.SmartCursorActive && !Minecart3D.IsRiding && !Mount3D.IsRiding)
                    hint += "  [Alt] Smart";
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
                DrawHeldItemViewmodel(spriteBatch);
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
        private static void DrawHeldItemViewmodel(SpriteBatch spriteBatch)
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
            spriteBatch.Draw(tex, pos, frame, Color.White, rotation, grip, scale, SpriteEffects.None, 0f);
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

        // Chests/doors hugging a room wall sit at World3D.GetPropZ, not on
        // the solid HomeZ raycast, so cone-scan their real 3D positions.
        private bool TryInteractNearbyChestOrDoor(Player local, Vector3 eye, Vector3 dir)
        {
            if (dir.LengthSquared() < 1e-6f)
                return false;
            Vector3 dirNorm = Vector3.Normalize(dir);
            int baseTx = (int)MathF.Floor(eye.X);
            int baseTy = (int)MathF.Floor(-eye.Y);
            float bestDist = 6.5f;
            int bestTx = 0;
            int bestTy = 0;
            ushort bestType = 0;
            bool found = false;
            for (int tx = baseTx - 7; tx <= baseTx + 7; tx++)
            {
                if (tx < 0 || tx >= Main.maxTilesX)
                    continue;
                for (int ty = baseTy - 7; ty <= baseTy + 7; ty++)
                {
                    if (ty < 0 || ty >= Main.maxTilesY)
                        continue;
                    Tile t = Main.tile[tx, ty];
                    if (!t.HasTile || (t.TileType is not (TileID.Containers or TileID.Containers2
                        or TileID.ClosedDoor or TileID.OpenDoor) && !Interact3D.IsRightClickProp(t.TileType)))
                        continue;
                    Vector3 pos = new(tx + 0.5f, -(ty + 0.5f), World3D.GetPropZ(tx, ty, t.TileType));
                    Vector3 to = pos - eye;
                    float dist = to.Length();
                    if (dist > 6.5f || dist < 0.001f)
                        continue;
                    if (Vector3.Dot(to / dist, dirNorm) <= 0.85f)
                        continue;
                    if (!found || dist < bestDist)
                    {
                        found = true;
                        bestDist = dist;
                        bestTx = tx;
                        bestTy = ty;
                        bestType = t.TileType;
                    }
                }
            }
            bool has3DChest = Chest3D.TryFindClosestInCone(eye, dirNorm, bestDist, out Chest3D.StoredChest best3D, out float dist3D);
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
                return Chest3D.OpenOrToggle(local, best3D);

            if (!found)
                return false;

            if (Interact3D.IsRightClickProp(bestType))
                return Interact3D.UseHome(local, bestTx, bestTy);

            if (bestType == TileID.ClosedDoor)
            {
                World3D.EditTiles(bestTx, bestTy, () => WorldGen.OpenDoor(bestTx, bestTy, 1));
                return true;
            }
            if (bestType == TileID.OpenDoor)
            {
                World3D.EditTiles(bestTx, bestTy, () => WorldGen.CloseDoor(bestTx, bestTy));
                return true;
            }

            // The chest is filed under its top-left tile, whichever one was aimed at.
            Tile hit = Main.tile[bestTx, bestTy];
            int cx = bestTx - (hit.TileFrameX % 36 >= 18 ? 1 : 0);
            int cy = bestTy - (hit.TileFrameY % 36 >= 18 ? 1 : 0);
            int chestIdx = Chest.FindChest(cx, cy);
            if (chestIdx < 0)
                return false;
            Chest3D.BeforeOpenVanilla(local);
            local.OpenChest(cx, cy, chestIdx);
            Main.playerInventory = true;
            return true;
        }

        private static float GetHardness(ushort type) => type switch
        {
            TileID.Dirt or TileID.Sand or TileID.SnowBlock or TileID.Mud or TileID.Grass
                or TileID.ClayBlock or TileID.Ash or TileID.LeafBlock => 50f,
            TileID.WoodBlock or TileID.LivingWood or TileID.Stone or TileID.IceBlock
                or TileID.Copper or TileID.Tin or TileID.Iron or TileID.Lead => 100f,
            TileID.Silver or TileID.Tungsten or TileID.Gold or TileID.Platinum or TileID.GrayBrick or TileID.RedBrick => 150f,
            TileID.Meteorite or TileID.Demonite or TileID.Crimtane or TileID.Obsidian => 220f,
            _ => 100f
        };

        // Ray-sphere probe for non-solid 2x2 interactive crystal/orb props
        // (Life Crystal, Shadow Orb, Crimson Heart) so pickaxes/hammers can
        // target them even though Raycast3D passes through non-solid tiles.
        private static bool TryFindSpecialPropHit(Vector3 eye, Vector3 dir, ushort targetType, out Raycast3D.HitResult result)
        {
            result = default;
            int cx = (int)MathF.Floor(eye.X);
            int cy = (int)MathF.Floor(-eye.Y);
            int minX = Math.Max(1, cx - 7);
            int maxX = Math.Min(Main.maxTilesX - 2, cx + 7);
            int minY = Math.Max(1, cy - 7);
            int maxY = Math.Min(Main.maxTilesY - 2, cy + 7);
            float bestT = 7.2f;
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

        // Progressive mining: each pickaxe swing deals pickPower damage until
        // the block's hardness is reached, then it breaks. InstantMine = 1 hit.
        private void UpdateMiningProgress(Player local, Raycast3D.HitResult h, Vector3 aim)
        {
            Item held = local.HeldItem;
            int pickPower = Math.Max(20, held?.pick ?? 20);
            _mineCooldown = Math.Clamp((held?.useTime ?? 15) / 60f, 0.12f, 0.35f);
            if (!_hasMineTarget || _mineTx != h.Tx || _mineTy != h.Ty || _mineZ != h.Z)
            {
                _hasMineTarget = true;
                _mineTx = h.Tx;
                _mineTy = h.Ty;
                _mineZ = h.Z;
                _mineDamage = 0f;
            }

            bool isHeart = World3D.InBounds(h.Tx, h.Ty, h.Z)
                && Main.tile[h.Tx, h.Ty].HasTile
                && (Main.tile[h.Tx, h.Ty].TileType == TileID.Heart
                    || Main.tile[h.Tx, h.Ty].TileType == TileID.ShadowOrbs);
            bool isPlatform = World3D.TryGetPlatformType(h.Tx, h.Ty, h.Z, out _);
            bool isSolid = World3D.TryGetTileType(h.Tx, h.Ty, h.Z, out ushort solidType);
            bool isProp = !isHeart && !isPlatform && !isSolid
                && World3D.TryGetOverride(h.Tx, h.Ty, h.Z, out _);
            if (!isHeart && !isPlatform && !isSolid && !isProp)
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
            float hardness = isHeart ? pickPower * 2f
                : isPlatform ? 50f
                : isSolid ? GetHardness(solidType) : 50f;
            if (SandboxHooks.InstantMine)
                _mineDamage = hardness;
            else
                _mineDamage += pickPower;

            SandboxHooks.HasMiningTarget = true;
            SandboxHooks.MiningTx = h.Tx;
            SandboxHooks.MiningTy = h.Ty;
            SandboxHooks.MiningZ = h.Z;
            SandboxHooks.MiningProgress = Math.Clamp(_mineDamage / hardness, 0f, 1f);
            SandboxHooks.MiningHitTick = Main.GameUpdateCount;

            if (_mineDamage < hardness)
            {
                SoundEngine.PlaySound(SoundID.Tink);
                return;
            }
            _mineDamage = 0f;
            _hasMineTarget = false;
            SandboxHooks.HasMiningTarget = false;
            SandboxHooks.MiningProgress = 0f;
            if (isHeart)
            {
                ushort specialType = Main.tile[h.Tx, h.Ty].TileType;
                float pz = World3D.GetPropZ(h.Tx, h.Ty, specialType);
                Item3D.RecordDropHint(h.Tx + 0.5f, -(h.Ty + 0.5f), pz);
                World3D.EditTiles(h.Tx, h.Ty, () => WorldGen.KillTile(h.Tx, h.Ty, noItem: false));
                SoundEngine.PlaySound(SoundID.Shatter);
            }
            else if (isPlatform)
                World3D.MinePlatform(h.Tx, h.Ty, h.Z);
            else if (isSolid)
                World3D.MineBlock(h.Tx, h.Ty, h.Z);
            else
                World3D.MineOverrideProp(h.Tx, h.Ty, h.Z);
        }

        // Smart Cursor 3D: pick the next solid block to dig based on pitch.
        private void ApplySmartCursor(Player local, Vector3 eye)
        {
            int feetTx = (int)MathF.Floor(Player.Position.X);
            int feetTy = -(int)MathF.Floor(Player.Position.Y) - 1;
            int feetZ = (int)MathF.Floor(Player.Position.Z);
            float fwdX = -MathF.Sin(Player.Yaw);
            float fwdZ = -MathF.Cos(Player.Yaw);
            int stepX = MathF.Abs(fwdX) > 0.5f ? (fwdX > 0f ? 1 : -1) : 0;
            int stepZ = MathF.Abs(fwdZ) > 0.5f ? (fwdZ > 0f ? 1 : -1) : 0;
            if (Player.Pitch < -0.55f)
            {
                // Looking down: dig a straight shaft beneath/in front of feet.
                for (int dy = 1; dy <= 2; dy++)
                {
                    if (World3D.IsSolid(feetTx, feetTy + dy, feetZ))
                    {
                        CurrentTarget = new Raycast3D.HitResult(feetTx, feetTy + dy, feetZ, 0, 1, 0,
                            Vector3.Distance(eye, new Vector3(feetTx + .5f, -(feetTy + dy + .5f), feetZ + .5f)));
                        return;
                    }
                }
            }
            else if (Player.Pitch > 0.45f)
            {
                // Looking up: dig clean upward stairs ahead & above.
                for (int dy = 1; dy <= 2; dy++)
                {
                    if (World3D.IsSolid(feetTx + stepX, feetTy - dy, feetZ + stepZ))
                    {
                        CurrentTarget = new Raycast3D.HitResult(feetTx + stepX, feetTy - dy, feetZ + stepZ,
                            -stepX, -1, -stepZ,
                            Vector3.Distance(eye, new Vector3(feetTx + stepX + .5f, -(feetTy - dy + .5f), feetZ + stepZ + .5f)));
                        return;
                    }
                }
            }
            else
            {
                // Looking level: next solid block in front, 3 tall (feet to head).
                for (int dy = 0; dy <= 2; dy++)
                {
                    if (World3D.IsSolid(feetTx + stepX, feetTy - dy, feetZ + stepZ))
                    {
                        CurrentTarget = new Raycast3D.HitResult(feetTx + stepX, feetTy - dy, feetZ + stepZ,
                            -stepX, 0, -stepZ,
                            Vector3.Distance(eye, new Vector3(feetTx + stepX + .5f, -(feetTy - dy + .5f), feetZ + stepZ + .5f)));
                        return;
                    }
                }
            }
        }

        // Chop a real Terraria tree where it is drawn when an axe is held
        // and a tree sits inside the look cone within reach.
        private bool TryChopTree(Vector3 eye, Vector3 dir)
        {
            const float reach = 6.5f;
            int baseTx = (int)MathF.Floor(eye.X);
            int baseTy = (int)MathF.Floor(-eye.Y);
            int bestTx = 0;
            int bestTy = 0;
            float bestDist = reach;
            bool found = false;
            for (int tx = baseTx - 7; tx <= baseTx + 7; tx++)
            {
                if (tx < 0 || tx >= Main.maxTilesX)
                    continue;
                for (int ty = baseTy - 7; ty <= baseTy + 7; ty++)
                {
                    if (ty < 0 || ty >= Main.maxTilesY)
                        continue;
                    Tile tile = Main.tile[tx, ty];
                    if (!tile.HasTile || !World3D.IsTree(tile.TileType))
                        continue;
                    Vector3 to = new Vector3(tx + 0.5f + World3D.TreeLean(tx, ty), -(ty + 0.5f),
                        World3D.GetPropZ(tx, ty, tile.TileType)) - eye;
                    float dist = to.Length();
                    if (dist > reach || dist < 0.001f)
                        continue;
                    if (Vector3.Dot(to / dist, dir) <= 0.88f)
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
            if (!found)
                return false;
            int required = SandboxHooks.InstantMine ? 1 : 3;
            if (_treeChopTx != bestTx || _treeChopTy != bestTy)
            {
                _treeChopTx = bestTx;
                _treeChopTy = bestTy;
                _treeChopHits = 0;
            }
            _treeChopHits++;
            if (_treeChopHits < required)
            {
                SandboxHooks.ShakingTreeTx = bestTx;
                SandboxHooks.TreeShakeTimer = 0.25f;
                SoundEngine.PlaySound(SoundID.Dig);
                _mineCooldown = 0.22f;
                return true;
            }
            _treeChopHits = 0;
            // The whole tree above the cut drops, and a hint only reaches a few tiles.
            ushort treeType = Main.tile[bestTx, bestTy].TileType;
            float treeZ = World3D.GetPropZ(bestTx, bestTy, treeType);
            for (int y = bestTy; y >= 0 && Main.tile[bestTx, y].HasTile && Main.tile[bestTx, y].TileType == treeType; y -= 3)
                Item3D.RecordDropHint(bestTx + 0.5f, -y - 0.5f, treeZ);
            World3D.EditTiles(bestTx, bestTy, () => WorldGen.KillTile(bestTx, bestTy, noItem: false));
            SoundEngine.PlaySound(SoundID.Dig);
            _mineCooldown = 0.22f;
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
