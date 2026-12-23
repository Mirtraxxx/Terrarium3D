using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Audio;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.ModLoader;

namespace Terrarium3D;

public class Player3D
{
    public const float HalfWidth = 0.35f;
    public const float Height = 2.5f;
    public const float EyeHeight = 2.1f;

    private const float WalkSpeed = 9f;
    private const float SprintSpeed = 14f;
    private const float Gravity = 40f;
    private const float JumpSpeed = 22.4f;
    // float32 ULP at X in [8192, 16384) is 0.000977f, so Eps must exceed it
    // (and Skin must exceed it too) or Position+HalfWidth-Eps rounds back
    // onto the integer voxel boundary and the wall still overlaps the AABB.
    private const float Eps = 0.002f;
    private const float Skin = 0.003f;

    public Vector3 Position;
    public Vector3 Velocity;
    public float Yaw;
    public float Pitch;
    public float FacingYaw;
    public bool OnGround;

    private float _coyoteTimer;
    private float _stepCooldown;
    private bool _steppedThisTick;
    private bool _prevJump;
    private bool _availCloud, _availBlizzard, _availSandstorm, _availFart, _availTsunami, _availModJump;
    private float _extraJumpThrustTimer;
    private MobilityJumpKind _extraJumpThrustKind;
    private float _thrustPulseTimer;
    private float _wingFuel, _wingFuelMax;
    private bool _canUseFlight;
    private bool _isWingFlying;
    private float _flightSoundTimer, _flightTrailTimer;
    private float _dashTimer, _dashCooldown, _dashBounceTimer, _dashTrailTimer;
    private Vector3 _dashDir;
    private int _dashTypeActive;
    private bool _dashBashDone;
    private int _dashLastHitNpc;
    private float _fallPeakY;
    private float _runTimer, _runSpeed;

    public float WingFuelFraction => _wingFuelMax > 0.01f ? Math.Clamp(_wingFuel / _wingFuelMax, 0f, 1f) : 0f;
    public bool HasFlightGear => _wingFuelMax > 0.01f;
    public bool IsAirborneFlightActive => !OnGround && HasFlightGear;

    public int CurrentLayer => Math.Clamp((int)MathF.Floor(Position.Z) + 1, 1, World3D.Depth);

    public void SyncFromTerraria(Player player)
    {
        Position = new Vector3(player.Center.X / 16f, -player.Bottom.Y / 16f, World3D.HomeZ + 0.5f);
        Velocity = Vector3.Zero;
        Yaw = -MathF.PI * 0.5f;
        FacingYaw = Yaw;
        Pitch = 0f;
        OnGround = false;
    }

    public void SyncToTerraria(Player player)
    {
        player.Bottom = new Vector2(Position.X * 16f, -Position.Y * 16f);
        player.velocity = Vector2.Zero;
        player.fallStart = (int)(player.position.Y / 16f);
    }

    public void Update(float dt, float forwardInput, float rightInput, bool jump, bool sprint, bool dropThrough = false, Player local = null, Vector3 dashWish = default)
    {
        dt = Math.Clamp(dt, 0f, 0.05f);
        if (dt <= 0f)
            return;
        Vector3 forward = new(-MathF.Sin(Yaw), 0f, -MathF.Cos(Yaw));
        Vector3 right = new(MathF.Cos(Yaw), 0f, -MathF.Sin(Yaw));
        Vector3 wish = forward * forwardInput + right * rightInput;
        if (wish.LengthSquared() > 1f)
            wish.Normalize();
        if (wish.Length() > 0.05f)
            TurnFacingToward(MathF.Atan2(-wish.X, -wish.Z), dt);
        else
            TurnFacingToward(Yaw, dt);
        UpdatePhysics(dt, wish, jump, sprint, dropThrough, local, dashWish, dropThrough || forwardInput < 0f, forwardInput > 0f && Pitch > 0.45f);
    }

    // Diorama (2.5D side-view) movement: direct world X/Z input independent of
    // Yaw. Same physics, collisions and one-way platform landing as Update.
    public void UpdateDiorama(float dt, float moveX, float moveZ, bool jump, bool sprint, bool dropThrough = false, Player local = null, Vector3 dashWish = default)
    {
        dt = Math.Clamp(dt, 0f, 0.05f);
        if (dt <= 0f)
            return;
        Vector3 wish = new Vector3(moveX, 0f, moveZ);
        if (wish.LengthSquared() > 1f)
            wish.Normalize();
        if (wish.Length() > 0.05f)
            TurnFacingToward(MathF.Atan2(-wish.X, -wish.Z), dt);
        UpdatePhysics(dt, wish, jump, sprint, dropThrough, local, dashWish, dropThrough || moveZ > 0f, moveZ < 0f && Pitch > 0.45f);
    }

    private void UpdatePhysics(float dt, Vector3 wish, bool jump, bool sprint, bool dropThrough, Player local, Vector3 dashWish, bool ropeDown, bool ropeUpByLook)
    {
        bool jumpJustPressed = jump && !_prevJump;
        _prevJump = jump;
        bool onRope = IsTouchingRope();
        float effectiveJump = ComputeEffectiveJump(local);
        ComputeFlightGear(local, out bool hasWings, out bool hasRockets, out float maxFuel);
        if (OnGround || onRope)
        {
            RefreshExtraJumps(local);
            _wingFuel = maxFuel;
            _wingFuelMax = maxFuel;
            _canUseFlight = false;
            _isWingFlying = false;
        }
        else if (!jump)
        {
            _canUseFlight = true;
        }
        if (!OnGround && !onRope && !HasAnyExtraJumpAvailable() && Velocity.Y <= 4f)
            _canUseFlight = true;

        float speed = ComputeHorizontalSpeed(dt, wish, sprint, local, hasWings);
        Velocity.X = wish.X * speed;
        Velocity.Z = wish.Z * speed;

        if (OnGround)
            _coyoteTimer = 0.08f;
        else
            _coyoteTimer = MathF.Max(0f, _coyoteTimer - dt);
        _stepCooldown = MathF.Max(0f, _stepCooldown - dt);
        _steppedThisTick = false;
        _dashCooldown = MathF.Max(0f, _dashCooldown - dt);
        _dashBounceTimer = MathF.Max(0f, _dashBounceTimer - dt);

        TryStartDash(dt, local, dashWish);

        if (SandboxHooks.FlyMode)
        {
            Velocity.Y = jump ? 12f : dropThrough ? -12f : 0f;
            _isWingFlying = false;
        }
        else if (onRope)
        {
            if (jump)
                Velocity.Y = 7.5f;
            else if (ropeDown)
                Velocity.Y = -7.5f;
            else if (ropeUpByLook)
                Velocity.Y = 7.5f;
            else
                Velocity.Y = 0f;
            _isWingFlying = false;
        }
        else
        {
            bool flying = false;
            if (jump && _coyoteTimer > 0f && (jumpJustPressed || local == null || local.autoJump))
            {
                Velocity.Y = effectiveJump;
                OnGround = false;
                _coyoteTimer = 0f;
            }
            else if (jumpJustPressed && !OnGround && _coyoteTimer <= 0f && !SandboxHooks.FlyMode && TryExtraJump(local, effectiveJump))
            {
                // Extra jump consumed; gravity still applies below.
            }
            else if (_extraJumpThrustTimer > 0f)
            {
                if (jump)
                {
                    Velocity.Y = MathF.Max(Velocity.Y, _extraJumpThrustKind == MobilityJumpKind.Sandstorm ? 17.5f : 15.5f);
                    _thrustPulseTimer -= dt;
                    if (_thrustPulseTimer <= 0f)
                    {
                        _thrustPulseTimer = 0.09f;
                        MobilityVfx3D.SpawnDoubleJump(Position, _extraJumpThrustKind);
                    }
                    _extraJumpThrustTimer -= dt;
                }
                else
                    _extraJumpThrustTimer = 0f;
            }
            else if (jump && !OnGround && _extraJumpThrustTimer <= 0f && _canUseFlight && !HasAnyExtraJumpAvailable())
            {
                if (_wingFuel > 0f)
                {
                    float climbSpeed = hasWings && local != null
                        ? Math.Clamp(11.5f + local.wingTimeMax * 0.038f, 13f, 20f)
                        : 13f;
                    Velocity.Y = MathF.Min(climbSpeed, Velocity.Y + (Gravity + 52f) * dt);
                    _wingFuel = MathF.Max(0f, _wingFuel - dt);
                    _fallPeakY = Position.Y;
                    _isWingFlying = true;
                    flying = true;
                    _flightSoundTimer -= dt;
                    if (_flightSoundTimer <= 0f)
                    {
                        _flightSoundTimer = hasWings ? 0.26f : 0.22f;
                        if (local != null)
                            SoundEngine.PlaySound(hasWings ? SoundID.Item32 : SoundID.Item13, local.Center);
                    }
                    _flightTrailTimer -= dt;
                    if (_flightTrailTimer <= 0f)
                    {
                        _flightTrailTimer = 0.045f;
                        MobilityVfx3D.SpawnFlightTrail(Position, Velocity, hasWings, hasRockets && !hasWings);
                    }
                }
                else if (hasWings)
                {
                    // Wing slow-fall glide: out of wing time, still holding Space.
                    if (Velocity.Y < -6.2f)
                        Velocity.Y = -6.2f;
                    _fallPeakY = Position.Y;
                    _isWingFlying = true;
                }
            }
            else if (!jump && Velocity.Y > 9.5f)
            {
                // Variable jump height (tap = short hop, hold Space = full ~6.2 block Terraria leap).
                Velocity.Y = MathF.Max(9.5f, Velocity.Y - Gravity * 1.4f * dt);
            }
            if (!flying)
                Velocity.Y -= Gravity * dt;
            if (!flying && !(_extraJumpThrustTimer > 0f))
                _isWingFlying = false;
        }

        UpdateDash(dt, local);

        float prevY = Position.Y;
        bool wasOnGround = OnGround;
        MoveAxis(ref Velocity.X, dt, axis: 0, wasOnGround);
        MoveAxis(ref Velocity.Z, dt, axis: 2, wasOnGround);
        MoveAxis(ref Velocity.Y, dt, axis: 1, wasOnGround);
        if (!dropThrough && Velocity.Y <= 0f)
            TryLandOnPlatform(prevY);

        if (!wasOnGround && OnGround)
        {
            float fallBlocks = _fallPeakY - Position.Y;
            if (local != null && fallBlocks > 25f && !local.noFallDmg && local.wingTimeMax <= 0 && !local.slowFall
                && !SandboxHooks.GodMode && !SandboxHooks.FlyMode)
            {
                int dmg = (int)MathF.Round((fallBlocks - 25f) * 10f);
                if (dmg > 0)
                {
                    try { local.Hurt(Terraria.DataStructures.PlayerDeathReason.ByOther(0), dmg, 0); } catch { }
                }
            }
            RefreshExtraJumps(local);
            ComputeFlightGear(local, out _, out _, out float landedFuel);
            _wingFuel = landedFuel;
            _wingFuelMax = landedFuel;
            _canUseFlight = false;
            _isWingFlying = false;
        }
        if (OnGround)
            _fallPeakY = Position.Y;
        else if (!IsTouchingRope())
            _fallPeakY = MathF.Max(_fallPeakY, Position.Y);

        if (Main.maxTilesX > 0)
            Position.X = Math.Clamp(Position.X, HalfWidth, Main.maxTilesX - HalfWidth);
        Position.Z = Math.Clamp(Position.Z, HalfWidth, World3D.Depth - HalfWidth);
    }

    private static float ComputeEffectiveJump(Player local)
    {
        float effectiveJump = JumpSpeed;
        if (local != null)
        {
            if (local.jumpBoost)
                effectiveJump *= 1.22f;
            if (local.jumpSpeedBoost > 0f)
                effectiveJump += Math.Clamp(local.jumpSpeedBoost * 1.45f, 0f, 6.5f);
        }
        return effectiveJump;
    }

    private static void ComputeFlightGear(Player local, out bool hasWings, out bool hasRockets, out float maxFuel)
    {
        hasWings = local != null && local.wingTimeMax > 0;
        hasRockets = local != null && local.rocketBoots > 0 && local.rocketTimeMax > 0;
        maxFuel = (hasWings ? local.wingTimeMax / 60f : 0f) + (hasRockets ? local.rocketTimeMax / 60f : 0f);
    }

    private void RefreshExtraJumps(Player local)
    {
        if (local == null)
        {
            _availCloud = _availBlizzard = _availSandstorm = _availFart = _availTsunami = _availModJump = false;
            return;
        }
        try
        {
            _availCloud = local.GetJumpState(ExtraJump.CloudInABottle).Enabled;
            _availBlizzard = local.GetJumpState(ExtraJump.BlizzardInABottle).Enabled;
            _availSandstorm = local.GetJumpState(ExtraJump.SandstormInABottle).Enabled;
            _availFart = local.GetJumpState(ExtraJump.FartInAJar).Enabled;
            _availTsunami = local.GetJumpState(ExtraJump.TsunamiInABottle).Enabled;
            _availModJump = false;
        }
        catch { }
    }

    private bool HasAnyExtraJumpAvailable() => _availCloud || _availBlizzard || _availSandstorm || _availFart || _availTsunami || _availModJump;

    private bool TryExtraJump(Player local, float effectiveJump)
    {
        // Classic Terraria priority: Sandstorm -> Blizzard -> Fart -> Tsunami -> Cloud.
        if (_availSandstorm)
        {
            _availSandstorm = false;
            Velocity.Y = MathF.Max(Velocity.Y, effectiveJump * 0.88f);
            _extraJumpThrustTimer = 0.40f;
            _extraJumpThrustKind = MobilityJumpKind.Sandstorm;
            _thrustPulseTimer = 0f;
            _fallPeakY = Position.Y;
            if (local != null) SoundEngine.PlaySound(SoundID.DoubleJump, local.Center);
            MobilityVfx3D.SpawnDoubleJump(Position, MobilityJumpKind.Sandstorm);
            return true;
        }
        if (_availBlizzard)
        {
            _availBlizzard = false;
            Velocity.Y = MathF.Max(Velocity.Y, effectiveJump * 0.90f);
            _extraJumpThrustTimer = 0.22f;
            _extraJumpThrustKind = MobilityJumpKind.Blizzard;
            _thrustPulseTimer = 0f;
            _fallPeakY = Position.Y;
            if (local != null) SoundEngine.PlaySound(SoundID.DoubleJump, local.Center);
            MobilityVfx3D.SpawnDoubleJump(Position, MobilityJumpKind.Blizzard);
            return true;
        }
        if (_availFart)
        {
            _availFart = false;
            Velocity.Y = effectiveJump * 1.18f;
            _fallPeakY = Position.Y;
            if (local != null) SoundEngine.PlaySound(SoundID.Item16, local.Center);
            MobilityVfx3D.SpawnDoubleJump(Position, MobilityJumpKind.Fart);
            return true;
        }
        if (_availTsunami)
        {
            _availTsunami = false;
            Velocity.Y = effectiveJump * 1.05f;
            _fallPeakY = Position.Y;
            if (local != null) SoundEngine.PlaySound(SoundID.DoubleJump, local.Center);
            MobilityVfx3D.SpawnDoubleJump(Position, MobilityJumpKind.Tsunami);
            return true;
        }
        if (_availCloud)
        {
            _availCloud = false;
            Velocity.Y = effectiveJump * 0.96f;
            _fallPeakY = Position.Y;
            if (local != null) SoundEngine.PlaySound(SoundID.DoubleJump, local.Center);
            MobilityVfx3D.SpawnDoubleJump(Position, MobilityJumpKind.Cloud);
            return true;
        }
        return false;
    }

    private float ComputeHorizontalSpeed(float dt, Vector3 wish, bool sprint, Player local, bool hasWings)
    {
        if (SandboxHooks.FlyMode)
        {
            _runTimer = 0f;
            _runSpeed = 18f;
            return 18f;
        }
        float moveMult = local != null ? Math.Clamp(local.moveSpeed, 0.7f, 1.85f) : 1f;
        float baseSpeed = sprint && (TerrariumConfig.Instance?.AllowSprint ?? true)
            ? SprintSpeed * Math.Clamp(moveMult, 0.9f, 1.45f)
            : WalkSpeed * moveMult;
        bool moving = wish.Length() > 0.05f;
        _runTimer = moving ? _runTimer + dt : 0f;
        float speed = baseSpeed;
        if (local != null && local.accRunSpeed > 4f && moving && (sprint || _runTimer > 0.25f))
        {
            float target = Math.Clamp(local.accRunSpeed * 2.25f * Math.Clamp(moveMult, 0.85f, 1.4f), 13.5f, 22.5f);
            _runSpeed = _runSpeed < target ? MathF.Min(target, _runSpeed + 30f * dt) : MathF.Max(target, _runSpeed - 40f * dt);
            speed = _runSpeed;
        }
        else
            _runSpeed = baseSpeed;
        if (_isWingFlying && !OnGround && hasWings && local != null)
            speed *= 1.25f + 0.13f * Math.Clamp(local.wingTimeMax / 180f, 0f, 1f);
        return speed;
    }

    private void TryStartDash(float dt, Player local, Vector3 dashWish)
    {
        int dashType = local?.dashType ?? 0;
        if (dashWish.LengthSquared() <= 0.01f || dashType <= 0 || _dashCooldown > 0f || SandboxHooks.FlyMode)
            return;
        Vector3 dir = dashWish;
        dir.Y = 0f;
        if (dir.LengthSquared() <= 0.01f)
            return;
        _dashDir = Vector3.Normalize(dir);
        _dashTypeActive = dashType;
        _dashTimer = dashType is 1 or 3 ? 0.24f : 0.22f;
        _dashCooldown = dashType switch { 3 => 0.45f, 1 => 0.48f, 5 => 0.50f, _ => 0.55f };
        _dashBashDone = false;
        _dashTrailTimer = 0f;
        _dashLastHitNpc = -1;
        _fallPeakY = Position.Y;
        if (local != null) SoundEngine.PlaySound(SoundID.Item1, local.Center);
        MobilityVfx3D.SpawnDashBurst(Position + Vector3.Up * 1.1f, _dashDir, dashType);
    }

    private void UpdateDash(float dt, Player local)
    {
        if (_dashTimer <= 0f)
            return;
        _dashTimer -= dt;
        float dashSpeed = _dashTypeActive switch { 1 or 3 => 34f, 5 => 30f, _ => 27f };
        Velocity.X = _dashDir.X * dashSpeed;
        Velocity.Z = _dashDir.Z * dashSpeed;
        if (Velocity.Y < 0f)
            Velocity.Y *= 0.4f;
        _dashTrailTimer -= dt;
        if (_dashTrailTimer <= 0f)
        {
            _dashTrailTimer = 0.06f;
            MobilityVfx3D.SpawnDashBurst(Position + Vector3.Up * 1.1f, _dashDir, _dashTypeActive);
        }
        if (_dashBounceTimer <= 0f && !_dashBashDone && local != null && (_dashTypeActive == 2 || _dashTypeActive == 3) && Main.npc != null)
        {
            Vector3 origin = Position + Vector3.Up * 1.2f;
            for (int i = 0; i < Main.npc.Length; i++)
            {
                NPC n = Main.npc[i];
                if (!n.active || n.friendly || n.townNPC || n.dontTakeDamage || Enemy3D.IsPassive(n))
                    continue;
                Vector3 center = Enemy3D.GetWorldCenter(n);
                float reach = 1.7f + Math.Clamp(n.width / 32f, 0.3f, 3.2f);
                if ((center - origin).Length() > reach)
                    continue;
                _dashBashDone = true;
                _dashTimer = 0f;
                _dashLastHitNpc = n.whoAmI;
                int baseDmg = _dashTypeActive == 3 ? 150 : 30;
                int dmg = Math.Max(1, (int)MathF.Round(baseDmg * local.GetTotalDamage(DamageClass.Melee).Additive));
                int beforeLife = n.life;
                try { local.ApplyDamageToNPC(n, dmg, 9f, n.Center.X >= local.Center.X ? 1 : -1, false, DamageClass.Melee, true); } catch { }
                if (n.active && n.life >= beforeLife)
                {
                    try { n.SimpleStrikeNPC(dmg, n.Center.X >= local.Center.X ? 1 : -1, false, 9f, DamageClass.Melee, true); } catch { }
                    if (n.active && n.life <= 0) { try { n.checkDead(); } catch { } }
                }
                Enemy3D.ApplyKnockback(n, _dashDir * 9f + Vector3.Up * 3f);
                Velocity.X = -_dashDir.X * 10f;
                Velocity.Z = -_dashDir.Z * 10f;
                Velocity.Y = MathF.Max(Velocity.Y, 7f);
                _dashBounceTimer = 0.14f;
                local.immune = true;
                local.immuneTime = Math.Max(local.immuneTime, 18);
                SoundEngine.PlaySound(SoundID.NPCHit1, n.Center);
                MobilityVfx3D.SpawnBashImpact(center, _dashTypeActive);
                break;
            }
        }
    }

    // Smoothly turn FacingYaw toward target along the shortest arc, normalized to [-PI, PI].
    private void TurnFacingToward(float target, float dt)
    {
        float delta = target - FacingYaw;
        while (delta > MathF.PI)
            delta -= MathHelper.TwoPi;
        while (delta < -MathF.PI)
            delta += MathHelper.TwoPi;
        float maxStep = 10f * dt;
        delta = Math.Clamp(delta, -maxStep, maxStep);
        FacingYaw += delta;
        while (FacingYaw > MathF.PI)
            FacingYaw -= MathHelper.TwoPi;
        while (FacingYaw < -MathF.PI)
            FacingYaw += MathHelper.TwoPi;
    }

    // One-way platform landing: while falling, snap feet to the highest platform
    // top they crossed, only if they were already at or above it (no side teleport).
    private void TryLandOnPlatform(float prevY)
    {
        float minX = Position.X - HalfWidth;
        float maxX = Position.X + HalfWidth;
        float minZ = Position.Z - HalfWidth;
        float maxZ = Position.Z + HalfWidth;

        int x0 = (int)MathF.Floor(minX);
        int x1 = (int)MathF.Floor(maxX - Eps);
        int z0 = (int)MathF.Floor(minZ);
        int z1 = (int)MathF.Floor(maxZ - Eps);

        int iyTop = (int)MathF.Floor(prevY);
        int iyBot = (int)MathF.Floor(Position.Y);

        float bestTop = float.MinValue;
        for (int ix = x0; ix <= x1; ix++)
        for (int iy = iyBot; iy <= iyTop; iy++)
        for (int iz = z0; iz <= z1; iz++)
        {
            if (!World3D.TryGetPlatformType(ix, -iy - 1, iz, out _))
                continue;

            float top = iy + 1f;
            if (prevY >= top - 0.1f && Position.Y < top && top > bestTop)
                bestTop = top;
        }

        if (bestTop > float.MinValue)
        {
            Position.Y = bestTop;
            Velocity.Y = 0f;
            OnGround = true;
        }
    }

    // Scans the player AABB for solid voxels.
    // AABB: x [X-HalfWidth, X+HalfWidth], y [Y, Y+Height] (feet at Y), z [Z-HalfWidth, Z+HalfWidth].
    // Returns colliding voxel index ranges (ix, iy, iz) if any solid voxel overlaps.
    private bool AabbHitsSolid(out int minIx, out int maxIx, out int minIy, out int maxIy, out int minIz, out int maxIz)
    {
        minIx = int.MaxValue; maxIx = int.MinValue;
        minIy = int.MaxValue; maxIy = int.MinValue;
        minIz = int.MaxValue; maxIz = int.MinValue;

        float minX = Position.X - HalfWidth;
        float maxX = Position.X + HalfWidth;
        float minY = Position.Y;
        float maxY = Position.Y + Height;
        float minZ = Position.Z - HalfWidth;
        float maxZ = Position.Z + HalfWidth;

        int x0 = (int)MathF.Floor(minX);
        int x1 = (int)MathF.Floor(maxX - Eps);
        int y0 = (int)MathF.Floor(minY);
        int y1 = (int)MathF.Floor(maxY - Eps);
        int z0 = (int)MathF.Floor(minZ);
        int z1 = (int)MathF.Floor(maxZ - Eps);

        bool hit = false;
        for (int ix = x0; ix <= x1; ix++)
        for (int iy = y0; iy <= y1; iy++)
        for (int iz = z0; iz <= z1; iz++)
        {
            if (!World3D.IsSolid(ix, -iy - 1, iz))
                continue;
            hit = true;
            if (ix < minIx) minIx = ix;
            if (ix > maxIx) maxIx = ix;
            if (iy < minIy) minIy = iy;
            if (iy > maxIy) maxIy = iy;
            if (iz < minIz) minIz = iz;
            if (iz > maxIz) maxIz = iz;
        }

        return hit;
    }

    private bool HasSolidSupportAt(float feetY)
    {
        int x0 = (int)MathF.Floor(Position.X - HalfWidth);
        int x1 = (int)MathF.Floor(Position.X + HalfWidth - Eps);
        int z0 = (int)MathF.Floor(Position.Z - HalfWidth);
        int z1 = (int)MathF.Floor(Position.Z + HalfWidth - Eps);
        int iyBelow = (int)MathF.Floor(feetY - 0.1f);
        int ty = -iyBelow - 1;
        for (int ix = x0; ix <= x1; ix++)
        for (int iz = z0; iz <= z1; iz++)
            if (World3D.IsSolid(ix, ty, iz))
                return true;
        return false;
    }

    private void MoveAxis(ref float velocity, float dt, int axis, bool onGround)
    {
        if (velocity == 0f && axis != 1)
            return;

        float prevY = Position.Y;
        switch (axis)
        {
            case 0: Position.X += velocity * dt; break;
            case 2: Position.Z += velocity * dt; break;
            case 1: Position.Y += velocity * dt; break;
        }

        if (!AabbHitsSolid(out int minIx, out int maxIx, out int minIy, out int maxIy, out int minIz, out int maxIz))
        {
            if (axis == 1)
                OnGround = false;
            return;
        }

        // Smooth 1-tile auto-step: while grounded, at most once per tick (with a
        // short cooldown so staircases/bark never elevator-teleport the player),
        // step onto a single-block ledge only when headroom AND footing are valid.
        if ((axis == 0 || axis == 2) && onGround && !_steppedThisTick && _stepCooldown <= 0f)
        {
            float baseY = Position.Y;
            float steppedY = MathF.Floor(baseY + 0.05f) + 1f;
            if (steppedY - baseY <= 1.05f)
            {
                Position.Y = steppedY + 0.01f;
                bool clear = !AabbHitsSolid(out _, out _, out _, out _, out _, out _);
                Position.Y = steppedY;
                if (clear && HasSolidSupportAt(steppedY))
                {
                    _steppedThisTick = true;
                    _stepCooldown = 0.14f;
                    return;
                }
            }
            Position.Y = baseY;
        }

        switch (axis)
        {
            case 0:
                if (velocity > 0f)
                    Position.X = minIx - HalfWidth - Skin;
                else if (velocity < 0f)
                    Position.X = maxIx + 1f + HalfWidth + Skin;
                Velocity.X = 0f;
                break;
            case 2:
                if (velocity > 0f)
                    Position.Z = minIz - HalfWidth - Skin;
                else if (velocity < 0f)
                    Position.Z = maxIz + 1f + HalfWidth + Skin;
                Velocity.Z = 0f;
                break;
            case 1:
                if (velocity > 0f)
                {
                    // Head hit voxel below its top: place head at voxel bottom.
                    Position.Y = minIy - Height;
                    OnGround = false;
                }
                else if (velocity < 0f)
                {
                    float landingY = maxIy + 1f;
                    if (landingY > prevY + 0.5f)
                    {
                        // Still horizontally overlapping a side voxel (e.g. a
                        // Living Tree trunk): its top is up to Height above
                        // the feet, not a floor. Snapping to it would climb
                        // the wall ~2.5 blocks per tick. Reject the vertical
                        // move; the next horizontal pass pushes out first.
                        Position.Y = prevY;
                        OnGround = false;
                    }
                    else
                    {
                        Position.Y = landingY;
                        OnGround = true;
                    }
                }
                Velocity.Y = 0f;
                break;
        }
    }

    // True when a rope tile overlaps the player AABB on X/Y and sits on the
    // same 3D layer as the player (within 0.85 tiles of the prop's Z).
    public bool IsTouchingRope()
    {
        bool IsRopeTile(ushort tt) => tt is TileID.Rope or TileID.SilkRope or TileID.VineRope or TileID.WebRope or TileID.MysticSnakeRope;
        int x0 = (int)MathF.Floor(Position.X - HalfWidth);
        int x1 = (int)MathF.Floor(Position.X + HalfWidth - Eps);
        int y0 = (int)MathF.Floor(Position.Y);
        int y1 = (int)MathF.Floor(Position.Y + Height - Eps);
        int z0 = (int)MathF.Floor(Position.Z - HalfWidth);
        int z1 = (int)MathF.Floor(Position.Z + HalfWidth - Eps);
        for (int ix = x0; ix <= x1; ix++)
        for (int iy = y0; iy <= y1; iy++)
        for (int iz = z0; iz <= z1; iz++)
        {
            int ty = -iy - 1;
            if (ty < 0 || ty >= Main.maxTilesY || ix < 0 || ix >= Main.maxTilesX)
                continue;
            if (iz >= 0 && iz < World3D.Depth && World3D.TryGetOverride(ix, ty, iz, out ushort ov) && IsRopeTile(ov))
                return true;
            Tile tile = Main.tile[ix, ty];
            if (!tile.HasTile || !IsRopeTile(tile.TileType))
                continue;
            if (MathF.Abs(Position.Z - World3D.GetPropZ(ix, ty, tile.TileType)) <= 0.85f)
                return true;
        }
        return false;
    }

    public bool CanPlaceAt(int tx, int ty, int z)
    {
        if (!World3D.InBounds(tx, ty, z))
            return false;

        // Voxel box: x [tx, tx+1], y [-(ty+1), -ty], z [z, z+1].
        float voxMinX = tx;
        float voxMaxX = tx + 1f;
        float voxMinY = -(ty + 1f);
        float voxMaxY = -ty;
        float voxMinZ = z;
        float voxMaxZ = z + 1f;

        float minX = Position.X - HalfWidth;
        float maxX = Position.X + HalfWidth;
        float minY = Position.Y;
        float maxY = Position.Y + Height;
        float minZ = Position.Z - HalfWidth;
        float maxZ = Position.Z + HalfWidth;

        bool overlaps = voxMinX < maxX && voxMaxX > minX
                     && voxMinY < maxY && voxMaxY > minY
                     && voxMinZ < maxZ && voxMaxZ > minZ;
        return !overlaps;
    }
}
