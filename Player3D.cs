using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Audio;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.ModLoader;

namespace Terrarium3D;

public partial class Player3D
{
    public const float HalfWidth = 0.35f;
    public const float BodyHeight = 2.5f; // on foot; mounts add to it
    public static float Height => BodyHeight + Mount3D.HeightBoost;
    public static float EyeHeight => 2.1f + Mount3D.EyeBoost;

    private const float WalkSpeed = 9f;
    private const float SprintSpeed = 14f;
    private const float Gravity = 40f;
    private const float JumpSpeed = 22.4f;
    // float32 ULP at X in [8192, 16384) is 0.000977f, so Eps must exceed it
    // (and Skin must exceed it too) or Position+HalfWidth-Eps rounds back
    // onto the integer voxel boundary and the wall still overlaps the AABB.
    private const float Eps = 0.002f;
    private const float Skin = 0.003f;
    // Vanilla rules below work in px/tick at 60 ticks/s with +Y down, as Terraria.Player does.
    private const float Tick = 1f / 60f;
    private const float Px = 3.75f;          // 1 px/tick in tiles/s
    private const float MaxSubStep = 0.4f;   // tiles; keeps top speeds from skipping collisions

    public Vector3 Position;
    public Vector3 Velocity;
    public float Yaw;
    public float Pitch;
    public float FacingYaw;
    public bool OnGround;
    internal bool DroppingThrough; // holding down, so platforms let the player pass

    private float _coyoteTimer;
    private float _stepCooldown;
    private bool _steppedThisTick;
    private bool _prevJump;
    private bool _availCloud, _availBlizzard, _availSandstorm, _availFart, _availTsunami, _availModJump;
    private float _extraJumpThrustTimer;
    private MobilityJumpKind _extraJumpThrustKind;
    private float _thrustPulseTimer;
    // Wing / rocket boot state, same meaning as the Terraria.Player fields of the same name.
    private float _wingTime, _wingTimeMax;
    private int _rocketTime, _rocketTimeMax, _rocketBoots, _wingsLogic;
    private int _jumpTicks, _rocketDelay, _rocketSoundDelay, _runSoundDelay;
    private bool _releaseJump = true, _rocketRelease = true, _canRocket, _flapSound;
    private int _wingFrame, _wingFrameCounter;
    internal int WingFrame => _wingFrame;
    internal int WingFrameCounter => _wingFrameCounter;
    private float _extraJumpDuration;
    private float _flightTrailTimer;
    private float _accumulator;
    private Vector3 _pendingDash;
    private float _dashTimer, _dashCooldown, _dashBounceTimer, _dashTrailTimer;
    private Vector3 _dashDir;
    private int _dashTypeActive;
    private bool _dashBashDone;
    private bool _solarDashConsumedFlare;
    private int _dashLastHitNpc;
    private float _fallPeakY;
    private bool _knockbackAir;
    private bool _wallSliding;
    private Vector2 _wallSlideNormal;

    private float FlightTimeMax => _wingsLogic > 0 ? _wingTimeMax + (_rocketBoots > 0 ? _rocketTimeMax * 6 : 0)
        : _rocketBoots > 0 ? _rocketTimeMax : 0f;
    private float FlightTimeLeft => _wingsLogic > 0 ? _wingTime + (_rocketBoots > 0 ? _rocketTime * 6 : 0) : _rocketTime;
    public float WingFuelFraction => FlightTimeMax > 0f ? Math.Clamp(FlightTimeLeft / FlightTimeMax, 0f, 1f) : 0f;
    public bool HasFlightGear => FlightTimeMax > 0f;
    public bool IsAirborneFlightActive => !OnGround && HasFlightGear;
    // Boots at sprint speed: Terraria's own run sound replaces the 3D footsteps.
    public bool IsBootRunning { get; private set; }

    // The vanilla layer where the player stands.
    internal int HomeLayer => World3D.Home((int)MathF.Floor(Position.X), (int)MathF.Floor(-Position.Y) - 1);

    internal void ResetFallPeak() => _fallPeakY = Position.Y;

    internal void ApplyKnockback(Vector2 horizontalDir, float knockbackPx)
    {
        if (knockbackPx <= 0f)
            return;
        if (horizontalDir.LengthSquared() > 1e-6f)
            horizontalDir.Normalize();
        else
            horizontalDir = Vector2.UnitX;
        Velocity.X = horizontalDir.X * knockbackPx * Px;
        Velocity.Z = horizontalDir.Y * knockbackPx * Px;
        Velocity.Y = knockbackPx * (7f / 9f) * Px;
        OnGround = false;
        _knockbackAir = true;
        _fallPeakY = Position.Y;
        _dashTimer = 0f;
    }

    public static bool CanUseItem(Player local, Item item)
    {
        if (local == null)
            return true;
        if (local.dead || local.CCed || local.frozen || local.webbed || local.stoned || local.cursed || local.noItems)
            return false;
        if (local.silence && item != null && !item.IsAir && local.GetManaCost(item) > 0)
            return false;
        return true;
    }

    private static bool HoldingUmbrella(Player local)
        => local?.HeldItem is { IsAir: false, type: ItemID.Umbrella or ItemID.TragicUmbrella };

    // Player.StickyMovement: a web or honey block lets through a crawl and part of a jump.
    private void HoldInSticky()
    {
        if (Hazards3D.Sticky < 0)
            return;
        float flat = MathF.Sqrt(Velocity.X * Velocity.X + Velocity.Z * Velocity.Z) / Px;
        if (flat > 0f)
        {
            // Vanilla walks up to speed over many ticks and is held back in each: about 0.2 px a tick. This walk
            // is at full speed at once, so it is held to that.
            float slow = MathF.Min(flat, 0.2f) / flat;
            Velocity.X *= slow;
            Velocity.Z *= slow;
        }
        float vy = -Velocity.Y / Px;
        Velocity.Y = -(vy < 0f ? MathF.Max(vy, -5f) * 0.96f : MathF.Min(vy, 1f) * 0.3f) * Px;
        _fallPeakY = Position.Y;
        if (Hazards3D.Sticky != TileID.HoneyBlock)
            _jumpTicks = 0;
    }

    private bool StandingOnFallNegatingTile()
    {
        int x0 = (int)MathF.Floor(Position.X - HalfWidth);
        int x1 = (int)MathF.Floor(Position.X + HalfWidth - Eps);
        int z0 = (int)MathF.Floor(Position.Z - HalfWidth);
        int z1 = (int)MathF.Floor(Position.Z + HalfWidth - Eps);
        int iyBelow = (int)MathF.Floor(Position.Y - 0.1f);
        int ty = -iyBelow - 1;
        for (int ix = x0; ix <= x1; ix++)
        for (int iz = z0; iz <= z1; iz++)
            if (World3D.TryGetTileType(ix, ty, iz, out ushort type)
                && type < TileID.Sets.NegatesFallDamage.Length
                && TileID.Sets.NegatesFallDamage[type])
                return true;
        return false;
    }

    public int CurrentLayer => Math.Clamp((int)MathF.Floor(Position.Z) + 1, 1, World3D.Depth);

    // World bounds in 3D coordinates: Position.Y is up-positive, so the
    // Terraria tile row is -Position.Y. Keep the feet at least a margin
    // inside the world (vanilla's top border is tile 41; small test
    // worlds get a smaller margin) and strictly inside [2, maxTilesX-2]
    // x [4, maxTilesY-4] tiles, so Player.GetFloorTile can never index
    // Main.tile out of bounds.
    internal static (float MinX, float MaxX, float MinY, float MaxY) WorldBounds()
    {
        float marginX = Math.Min(42f, Math.Max(2f, Main.maxTilesX / 10f));
        float marginY = Math.Min(42f, Math.Max(4f, Main.maxTilesY / 10f));
        float minX = marginX, maxX = Main.maxTilesX - marginX;
        if (Main.leftWorld < Main.rightWorld)
        {
            minX = Math.Max(minX, Main.leftWorld / 16f);
            maxX = Math.Min(maxX, Main.rightWorld / 16f);
        }
        if (maxX < minX)
        {
            float mid = (minX + maxX) * 0.5f;
            minX = maxX = mid;
        }
        float minY = -(Main.maxTilesY - marginY); // deepest tile row allowed
        float maxY = -marginY; // highest tile row allowed (closest to 0)
        if (maxY < minY)
        {
            float mid = (minY + maxY) * 0.5f;
            minY = maxY = mid;
        }
        return (minX, maxX, minY, maxY);
    }

    public void ClampToWorld()
    {
        if (Main.maxTilesX > 0 && Main.maxTilesY > 0)
        {
            var b = WorldBounds();
            Position.X = Math.Clamp(Position.X, b.MinX, b.MaxX);
            Position.Y = Math.Clamp(Position.Y, b.MinY, b.MaxY);
        }
    }

    // The rock changed shape around the body. The vanilla layer never does.
    internal void LeaveRock()
    {
        if (AabbHitsSolid(out _, out _, out _, out _, out _, out _))
            Position.Z = HomeLayer + 0.5f;
    }

    public bool OverlapsSolidAt(Vector3 feet)
    {
        float minZ = feet.Z - HalfWidth;
        float maxZ = feet.Z + HalfWidth;
        if (minZ < 0f || maxZ > World3D.Depth)
            return true;
        int x0 = (int)MathF.Floor(feet.X - HalfWidth);
        int x1 = (int)MathF.Floor(feet.X + HalfWidth - Eps);
        int y0 = (int)MathF.Floor(feet.Y);
        int y1 = (int)MathF.Floor(feet.Y + Height - Eps);
        int z0 = (int)MathF.Floor(minZ);
        int z1 = (int)MathF.Floor(maxZ - Eps);
        for (int ix = x0; ix <= x1; ix++)
            for (int iy = y0; iy <= y1; iy++)
                for (int iz = z0; iz <= z1; iz++)
                    if (World3D.IsSolid(ix, -iy - 1, iz))
                        return true;
        return false;
    }

    public void TeleportTo(Vector3 feet)
    {
        Position = feet;
        ClampToWorld();
        Position.Z = Math.Clamp(Position.Z, HalfWidth, World3D.Depth - HalfWidth);
        _fallPeakY = Position.Y;
        Velocity = Vector3.Zero;
        OnGround = false;
        _knockbackAir = false;
        _wallSliding = false;
    }

    public void SyncFromTerraria(Player player)
    {
        Position = new Vector3(player.Center.X / 16f, -player.Bottom.Y / 16f, World3D.HomeZAt(player.Center));
        ClampToWorld();
        _fallPeakY = Position.Y;
        Velocity = Vector3.Zero;
        Yaw = -MathF.PI * 0.5f;
        FacingYaw = Yaw;
        Pitch = 0f;
        OnGround = false;
        _knockbackAir = false;
        _wallSliding = false;
        _accumulator = 0f;
        _pendingDash = Vector3.Zero;
        _dashTimer = _dashCooldown = _dashBounceTimer = 0f;
        _dashBashDone = _solarDashConsumedFlare = false;
        _jumpTicks = _rocketDelay = _rocketTime = 0;
        _wingTime = 0f;
        _releaseJump = _rocketRelease = true;
        _canRocket = false;
    }

    public void SyncToTerraria(Player player)
    {
        // Clamp first: mounts, teleports and flight can push Position far
        // outside the world, and vanilla Player.GetFloorTile indexes
        // Main.tile[(int)position.X/16, (int)Bottom.Y/16] unguarded.
        ClampToWorld();
        player.Bottom = new Vector2(Position.X * 16f, -Position.Y * 16f);
        if (Main.maxTilesX > 0 && Main.maxTilesY > 0)
        {
            player.position = new Vector2(
                Math.Clamp(player.position.X, 32f, Math.Max(32f, (Main.maxTilesX - 3f) * 16f)),
                Math.Clamp(player.position.Y, 64f, Math.Max(64f, (Main.maxTilesY - 4f) * 16f)));
        }
        float horizSpeed = MathF.Sqrt(Velocity.X * Velocity.X + Velocity.Z * Velocity.Z);
        float vx = horizSpeed > 1e-4f
            ? (Velocity.X != 0f ? MathF.Sign(Velocity.X) : (player.direction != 0 ? player.direction : 1)) * (horizSpeed / Px)
            : 0f;
        float vy = OnGround ? 0f : -Velocity.Y / Px;
        player.velocity = new Vector2(vx, vy);
        player.sliding = _wallSliding;
        player.fallStart = player.fallStart2 = (int)(player.position.Y / 16f);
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
        Simulate(dt, wish, jump, sprint, dropThrough, local, dashWish, dropThrough || forwardInput < 0f, forwardInput > 0f && Pitch > 0.45f);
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
        Simulate(dt, wish, jump, sprint, dropThrough, local, dashWish, dropThrough || moveZ > 0f, moveZ < 0f && Pitch > 0.45f);
    }

    // Fixed 60 Hz steps, so the result does not depend on the frame rate.
    private void Simulate(float dt, Vector3 wish, bool jump, bool sprint, bool dropThrough, Player local, Vector3 dashWish, bool ropeDown, bool ropeUpByLook)
    {
        if (dashWish.LengthSquared() > 0.01f)
            _pendingDash = dashWish;
        for (_accumulator += dt; _accumulator >= Tick - 1e-5f; _accumulator -= Tick)
        {
            UpdatePhysics(Tick, wish, jump, sprint, dropThrough, local, _pendingDash, ropeDown, ropeUpByLook);
            _pendingDash = Vector3.Zero;
        }
    }

    private void UpdatePhysics(float dt, Vector3 wish, bool jump, bool sprint, bool dropThrough, Player local, Vector3 dashWish, bool ropeDown, bool ropeUpByLook)
    {
        _wallSliding = false;
        DroppingThrough = dropThrough;
        if (Enemy3D.Tongue(local, ref Position, out Vector3 pull))
        {
            Velocity = pull;
            OnGround = false;
            ClampToWorld();
            return;
        }
        if (local is { shimmering: true })
        {
            Velocity = new Vector3(0f, -3.75f, 0f);
            Position.Y += Velocity.Y * dt;
            OnGround = false;
            _fallPeakY = Position.Y;
            ClampToWorld();
            Position.Z = Math.Clamp(Position.Z, HalfWidth, World3D.Depth - HalfWidth);
            return;
        }
        if (local is { webbed: true })
        {
            Velocity = Vector3.Zero;
            _dashTimer = 0f;
            _prevJump = jump;
            ClampToWorld();
            return;
        }
        bool immobilized = local is { frozen: true } or { stoned: true } or { CCed: true };
        if (immobilized)
        {
            wish = Vector3.Zero;
            jump = false;
            dropThrough = false;
            dashWish = Vector3.Zero;
            ropeDown = false;
            ropeUpByLook = false;
            _dashTimer = 0f;
        }
        else if (local is { confused: true })
        {
            wish = -wish;
            dashWish = -dashWish;
        }
        if (!immobilized && MoveGrappled(dt, local, wish, jump, dropThrough, ropeUpByLook))
            return;
        if (Mount3D.UpdateRide(this, local, wish, jump, dropThrough, out Mount3D.Ride ride))
        {
            _prevJump = jump;
            MoveMounted(dt, local, ride);
            ClampToWorld();
            return;
        }
        bool jumpJustPressed = jump && !_prevJump;
        _prevJump = jump;
        bool onRope = !immobilized && IsTouchingRope();
        float effectiveJump = ComputeEffectiveJump(local);
        _wingsLogic = local?.wingsLogic ?? 0;
        _wingTimeMax = _wingsLogic > 0 ? local.wingTimeMax : 0;
        _rocketBoots = local?.rocketBoots ?? 0;
        _rocketTimeMax = local?.rocketTimeMax ?? 0;
        if (_wingsLogic == 0) _wingTime = 0f;
        if (_rocketBoots == 0) _rocketTime = _rocketDelay = 0;
        bool hasGear = _wingsLogic > 0 || _rocketBoots > 0 || local != null && (_jumpTicks > 0 || GrappleFling); // vanilla arc after a hook
        if (OnGround || onRope)
            RefreshExtraJumps(local);

        UpdateHorizontal(wish, jump, sprint, dropThrough, local);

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
            // Ropes restore flight time, as in vanilla.
            _wingTime = _wingTimeMax;
            _rocketTime = _rocketTimeMax;
            _jumpTicks = _rocketDelay = 0;
            _releaseJump = !jump;
            _canRocket = _rocketRelease = false;
        }
        else if (!OnGround && !immobilized && local is { spikedBoots: > 0 } && Velocity.Y <= 0.05f
            && TryFindClimbWall(wish, out Vector2 wallNormal))
        {
            RefreshExtraJumps(local);
            _wingTime = _wingTimeMax;
            _rocketTime = _rocketTimeMax;
            _fallPeakY = Position.Y;
            if (jumpJustPressed)
            {
                Velocity.Y = effectiveJump;
                Velocity.X = wallNormal.X * 3f * Px;
                Velocity.Z = wallNormal.Y * 3f * Px;
                _knockbackAir = true;
                _jumpTicks = hasGear ? Player.jumpHeight : 0;
                _releaseJump = false;
                _canRocket = _rocketRelease = false;
                _wallSliding = false;
            }
            else
            {
                _wallSliding = true;
                _wallSlideNormal = wallNormal;
                _jumpTicks = _rocketDelay = 0;
                _releaseJump = !jump;
                if (dropThrough)
                    Velocity.Y = -4f * Px;
                else if (local.spikedBoots >= 2)
                    Velocity.Y = 0f;
                else
                    Velocity.Y = MathF.Max(Velocity.Y - Gravity * dt, -0.5f * Px);
            }
        }
        else if (hasGear)
        {
            UpdateGearVertical(dt, wish, jump, jumpJustPressed, dropThrough, ropeUpByLook, local, effectiveJump);
        }
        else
        {
            _jumpTicks = 0;
            _releaseJump = !jump;
            if (jump && _coyoteTimer > 0f && (jumpJustPressed || local == null || local.autoJump))
            {
                Velocity.Y = effectiveJump;
                OnGround = false;
                _coyoteTimer = 0f;
            }
            else if (jumpJustPressed && !OnGround && _coyoteTimer <= 0f && TryExtraJump(local, effectiveJump))
            {
                // Extra jump consumed; gravity still applies below.
            }
            else if (_extraJumpThrustTimer > 0f)
            {
                if (jump)
                {
                    Velocity.Y = MathF.Max(Velocity.Y, _extraJumpThrustKind == MobilityJumpKind.Sandstorm ? 17.5f : 15.5f);
                    PulseExtraJumpVfx(dt);
                }
                else
                    _extraJumpThrustTimer = 0f;
            }
            else if (!jump && Velocity.Y > 9.5f)
            {
                // Variable jump height (tap = short hop, hold Space = full ~6.2 block Terraria leap).
                Velocity.Y = MathF.Max(9.5f, Velocity.Y - Gravity * 1.4f * dt);
            }
            if (local is { slowFall: true } && !dropThrough)
            {
                float grav = (local.gravity > 0f ? local.gravity : Player.defaultGravity) / (ropeUpByLook ? 10f : 3f);
                Velocity.Y -= grav * Px * (dt / Tick);
                float maxFall = (local.maxFallSpeed > 0f ? local.maxFallSpeed : 10f) / (ropeUpByLook ? 10f : 3f) * Px;
                if (Velocity.Y < -maxFall)
                    Velocity.Y = -maxFall;
                _fallPeakY = Position.Y;
            }
            else
                Velocity.Y -= Gravity * dt;

            if (HoldingUmbrella(local))
            {
                _fallPeakY = Position.Y;
                if (!dropThrough && Velocity.Y < -2f * Px)
                    Velocity.Y = -2f * Px;
            }
        }

        if (local is { vortexDebuff: true } && !SandboxHooks.FlyMode)
            Velocity.Y = Velocity.Y * 0.8f - MathF.Cos((Position.X * 16f) % 120f / 120f * MathHelper.TwoPi) * 5f * 0.2f * Px;

        UpdateDash(dt, local);
        if (!SandboxHooks.FlyMode)
            HoldInSticky();

        float prevY = Position.Y;
        bool wasOnGround = OnGround;
        float rise = Velocity.Y;
        Move(ref Velocity.X, dt, axis: 0, wasOnGround);
        Move(ref Velocity.Z, dt, axis: 2, wasOnGround);
        Move(ref Velocity.Y, dt, axis: 1, wasOnGround);
        if (rise > 0f && Velocity.Y == 0f)
            _jumpTicks = 0; // head hit a ceiling
        if (!dropThrough && Velocity.Y <= 0f)
            Land(prevY, local);

        bool inLiquid = Liquid3D.IsPlayerInLiquid(this, out _);
        bool umbrella = HoldingUmbrella(local);
        if (inLiquid || local is { slowFall: true } || umbrella)
            _fallPeakY = Position.Y;

        if (!wasOnGround && OnGround)
        {
            float fallBlocks = StandingOnFallNegatingTile() ? 0f : _fallPeakY - Position.Y;
            if (local != null && !SandboxHooks.GodMode && !SandboxHooks.FlyMode)
            {
                if (local.stoned)
                {
                    int dmg = (int)MathF.Round((fallBlocks - 2f) * 20f);
                    if (dmg > 0)
                    {
                        try { local.Hurt(Terraria.DataStructures.PlayerDeathReason.ByOther(5), dmg, 0); } catch { }
                        local.immune = false;
                    }
                }
                else if (!local.noFallDmg && local.equippedWings == null && local.wingTimeMax <= 0
                    && !local.slowFall && !umbrella)
                {
                    float safeFall = 25f + local.extraFall;
                    if (fallBlocks > safeFall)
                    {
                        int dmg = (int)MathF.Round((fallBlocks - safeFall) * 10f);
                        if (dmg > 0)
                        {
                            local.immune = false;
                            try { local.Hurt(Terraria.DataStructures.PlayerDeathReason.ByOther(0), dmg, 0); } catch { }
                        }
                    }
                }
            }
            RefreshExtraJumps(local);
        }
        if (OnGround || inLiquid || local is { slowFall: true } || umbrella || _wallSliding)
            _fallPeakY = Position.Y;
        else if (!IsTouchingRope())
            _fallPeakY = MathF.Max(_fallPeakY, Position.Y);

        ClampToWorld();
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

    // Terraria.Player.Update with wings or rocket boots equipped, in vanilla's order: JumpMovement,
    // flight time, WingMovement, rocket boots, then boost / slow fall / glide / gravity.
    private void UpdateGearVertical(float dt, Vector3 wish, bool jump, bool jumpJustPressed, bool down, bool up, Player local, float effectiveJump)
    {
        // The ceiling case: airborne with no vertical speed is not "standing" (vanilla leaves 0.01 there).
        bool grounded = OnGround || (_coyoteTimer > 0f && jumpJustPressed);
        float vy = grounded ? 0f : Velocity.Y == 0f ? 0.01f : -Velocity.Y / Px;
        float jumpSpeed = Player.jumpSpeed;
        bool justJumped = false;

        if (!jump)
        {
            _jumpTicks = 0;
            _releaseJump = _rocketRelease = true;
            _extraJumpThrustTimer = 0f;
        }
        else
        {
            if (_jumpTicks > 0)
            {
                if (vy == 0f) _jumpTicks = 0;
                else { vy = -jumpSpeed; _jumpTicks--; }
            }
            else if (grounded && (_releaseJump || local.autoJump))
            {
                vy = -jumpSpeed;
                _jumpTicks = Player.jumpHeight;
                _canRocket = _rocketRelease = false;
                _coyoteTimer = 0f;
                OnGround = false;
                justJumped = true;
            }
            else if (!grounded && _releaseJump && TryExtraJump(local, effectiveJump))
            {
                // Vanilla extra jumps hold jumpSpeed for a fraction of a normal jump.
                vy = -jumpSpeed;
                _jumpTicks = (int)(Player.jumpHeight * _extraJumpDuration);
                _canRocket = _rocketRelease = false;
            }
            _releaseJump = false;
            if (_extraJumpThrustTimer > 0f)
                PulseExtraJumpVfx(dt);
        }

        if (vy > -jumpSpeed && vy != 0f)
            _canRocket = true;
        if ((vy == 0f && _releaseJump) || (local.autoJump && justJumped))
            _wingTime = _wingTimeMax;

        bool hovering = down && jump && _wingTime > 0f;
        bool flying = _wingsLogic > 0 && jump && _wingTime > 0f && _jumpTicks == 0 && vy != 0f;
        if (hovering && _wingsLogic is 22 or 28 or 29 or 30 or 32 or 33 or 35 or 37 or 45)
            flying = true;

        // Modded wing hooks read the vanilla player, which otherwise stands still in 3D mode.
        Vector2 savedVelocity = local.velocity;
        local.velocity = new Vector2(Velocity.X / Px, vy);
        bool customWings = false;
        try { customWings = ItemLoader.WingUpdate(local, flying); } catch { }
        if (flying)
            WingMovement(ref vy, wish, jump, down, up, local);
        if (_wingsLogic > 0)
            AnimateWings(flying, customWings, vy, local);
        local.velocity = savedVelocity;

        if (_wingsLogic > 0 && _rocketBoots != 0 && vy != 0f && _rocketTime != 0)
        {
            int bonus = _rocketTime * 6;
            _wingTime = MathF.Min(_wingTime + bonus, _wingTimeMax + bonus);
            _rocketTime = 0;
        }
        if (vy == 0f || (local.autoJump && justJumped) || local.empressBrooch)
            _rocketTime = _rocketTimeMax;
        if ((_wingTime == 0f || _wingsLogic == 0) && _rocketBoots != 0 && jump && _rocketDelay == 0
            && _canRocket && _rocketRelease && !HasAnyExtraJumpAvailable())
        {
            if (_rocketTime > 0)
            {
                _rocketTime--;
                _rocketDelay = 10;
                if (_rocketSoundDelay <= 0)
                    PlayRocketSound(local);
            }
            else
                _canRocket = false;
        }
        if (_rocketSoundDelay > 0)
            _rocketSoundDelay--;

        bool boosting = _rocketDelay > 0;
        bool gliding = false;
        if (boosting)
        {
            _rocketDelay--;
            vy -= 0.1f;
            if (vy > 0f) vy -= 0.5f;
            else if (vy > -jumpSpeed * 0.5f) vy -= 0.1f;
            if (vy < -jumpSpeed * 1.5f) vy = -jumpSpeed * 1.5f;
        }
        else if (!flying)
        {
            if (local.slowFall && !down)
                vy += Player.defaultGravity / (up ? 10f : 3f);
            else if (_wingsLogic > 0 && jump && vy > 0f)
            {
                gliding = true;
                float gravityMultiplier = 1f / 3f, maxSpeedMultiplier = 1f / 3f;
                bool apply = true;
                try { apply = ItemLoader.WingGlidingSpeeds(local, ref gravityMultiplier, ref maxSpeedMultiplier); } catch { }
                if (apply)
                {
                    vy += local.gravity * gravityMultiplier;
                    if (vy > local.maxFallSpeed * maxSpeedMultiplier && !down)
                        vy = local.maxFallSpeed * maxSpeedMultiplier;
                }
            }
            else
                vy += local.gravity;
        }
        vy = MathF.Min(vy, local.maxFallSpeed);
        if (local.slowFall && !down)
            vy = MathF.Min(vy, local.maxFallSpeed / (up ? 5f : 3f));
        if (HoldingUmbrella(local))
        {
            _fallPeakY = Position.Y;
            if (!down && vy > 2f)
                vy = 2f;
        }

        if (_wingsLogic is 22 or 28 or 30 or 31 or 33 or 35 or 37 or 45 && hovering)
        {
            vy *= _wingsLogic == 45 ? 0.8f : 0.9f;
            if (vy > -2f && vy < 1f) vy = 1e-5f;
            if (_wingsLogic == 37)
            {
                vy *= 0.92f;
                if (vy > -2f && vy < 1f) vy = 1e-5f;
            }
        }
        Velocity.Y = -vy * Px;

        if (flying || boosting || gliding)
        {
            _fallPeakY = Position.Y;
            _flightTrailTimer -= dt;
            if ((flying || boosting) && _flightTrailTimer <= 0f)
            {
                _flightTrailTimer = 0.045f;
                MobilityVfx3D.SpawnFlightTrail(Position, Velocity, flying, boosting && !flying);
            }
        }
    }

    // Terraria.Player.WingMovement.
    private void WingMovement(ref float vy, Vector3 wish, bool jump, bool down, bool up, Player local)
    {
        float jumpSpeed = Player.jumpSpeed;
        if (_wingsLogic == 4 && up)
        {
            vy -= 0.2f;
            if (vy > 0f) vy -= 1f;
            else if (vy > -jumpSpeed) vy -= 0.2f;
            if (vy < -jumpSpeed * 3f) vy = -jumpSpeed * 3f;
            _wingTime -= 2f;
        }
        else
        {
            float ascentWhenFalling = 0.5f, ascentWhenRising = 0.1f, maxCanAscend = 0.5f, maxAscent = 1.5f, constantAscend = 0.1f;
            switch (_wingsLogic)
            {
                case 26 or 37:
                    ascentWhenFalling = 0.75f; ascentWhenRising = 0.15f; maxCanAscend = 1f; maxAscent = 2.5f; constantAscend = 0.125f;
                    break;
                case 8 or 11 or 24 or 27 or 22:
                    maxAscent = 1.66f;
                    break;
                case 21 or 12 or 20 or 23:
                    maxAscent = 1.805f;
                    break;
                case 44:
                    ascentWhenFalling = 0.85f; ascentWhenRising = 0.15f; maxCanAscend = 1f; maxAscent = 2.75f; constantAscend = 0.125f;
                    break;
                case 45:
                    ascentWhenFalling = 0.95f; ascentWhenRising = 0.15f; maxCanAscend = 1f; maxAscent = 4.5f;
                    break;
                case 29 or 32:
                    ascentWhenFalling = 0.85f; ascentWhenRising = 0.15f; maxCanAscend = 1f; maxAscent = 3f; constantAscend = 0.135f;
                    break;
                case 30 or 31:
                    maxCanAscend = 1f; maxAscent = 2.45f;
                    if (!down) constantAscend = 0.15f;
                    break;
            }
            if (_wingsLogic is 44 or 45 && up)
            {
                vy -= 0.4f;
                if (vy > 0f) vy -= 1f;
                else if (vy > -jumpSpeed) vy -= 0.2f;
                if (vy < -jumpSpeed * 3f) vy = -jumpSpeed * 3f;
            }
            try { ItemLoader.VerticalWingSpeeds(local, ref ascentWhenFalling, ref ascentWhenRising, ref maxCanAscend, ref maxAscent, ref constantAscend); } catch { }
            vy -= constantAscend;
            if (vy > 0f) vy -= ascentWhenFalling;
            else if (vy > -jumpSpeed * maxCanAscend) vy -= ascentWhenRising;
            if (vy < -jumpSpeed * maxAscent) vy = -jumpSpeed * maxAscent;
            bool hoverStill = down && wish.LengthSquared() < 0.0025f && _wingsLogic is 22 or 28 or 30 or 31 or 37 or 45;
            _wingTime -= hoverStill ? 0.5f : 1f;
        }
        if (local.empressBrooch && _wingTime != 0f)
            _wingTime = _wingTimeMax;
        _wingTime = MathF.Max(0f, _wingTime);
    }

    // Flap sound timing follows vanilla's own wing animation frames (modded wings decide in WingUpdate).
    private void AnimateWings(bool flying, bool customWings, float vy, Player local)
    {
        if (local.wings == 45)
            return; // vanilla plays these even while standing
        int frame = local.wingFrame, counter = local.wingFrameCounter, jumpTicks = local.jump;
        bool controlJump = local.controlJump;
        local.wingFrame = _wingFrame;
        local.wingFrameCounter = _wingFrameCounter;
        local.jump = _jumpTicks;
        local.controlJump = !_releaseJump;
        try { local.WingFrame(flying, customWings); } catch { }
        _wingFrame = local.wingFrame;
        _wingFrameCounter = local.wingFrameCounter;
        local.wingFrame = frame;
        local.wingFrameCounter = counter;
        local.jump = jumpTicks;
        local.controlJump = controlJump;

        if (customWings || !flying || local.wings is 0 or 4 or 22 or 24 or 28 or 30 or 33)
            return;
        if (_wingFrame != (local.wings is 43 or 44 ? 4 : 3))
            _flapSound = false;
        else
        {
            if (!_flapSound)
                PlayAt(SoundID.Item32, local);
            _flapSound = true;
        }
    }

    private void PlayRocketSound(Player local)
    {
        if (local.vanityRocketBoots is 1 or 5)
        {
            _rocketSoundDelay = 30;
            PlayAt(SoundID.Item13, local);
        }
        else if (local.vanityRocketBoots is 2 or 3 or 4)
        {
            _rocketSoundDelay = 15;
            PlayAt(SoundID.Item24, local);
        }
    }

    private static void PlayAt(SoundStyle style, Player local)
    {
        try { SoundEngine.PlaySound(style, local.Center); }
        catch { /* Audio is cosmetic and may be unavailable. */ }
    }

    private void PulseExtraJumpVfx(float dt)
    {
        _thrustPulseTimer -= dt;
        if (_thrustPulseTimer <= 0f)
        {
            _thrustPulseTimer = 0.09f;
            MobilityVfx3D.SpawnDoubleJump(Position, _extraJumpThrustKind);
        }
        _extraJumpThrustTimer -= dt;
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
            _extraJumpDuration = 3f;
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
            _extraJumpDuration = 1.5f;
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
            _extraJumpDuration = 2f;
            Velocity.Y = effectiveJump * 1.18f;
            _fallPeakY = Position.Y;
            if (local != null) SoundEngine.PlaySound(SoundID.Item16, local.Center);
            MobilityVfx3D.SpawnDoubleJump(Position, MobilityJumpKind.Fart);
            return true;
        }
        if (_availTsunami)
        {
            _availTsunami = false;
            _extraJumpDuration = 1.25f;
            Velocity.Y = effectiveJump * 1.05f;
            _fallPeakY = Position.Y;
            if (local != null) SoundEngine.PlaySound(SoundID.DoubleJump, local.Center);
            MobilityVfx3D.SpawnDoubleJump(Position, MobilityJumpKind.Tsunami);
            return true;
        }
        if (_availCloud)
        {
            _availCloud = false;
            _extraJumpDuration = 0.75f;
            Velocity.Y = effectiveJump * 0.96f;
            _fallPeakY = Position.Y;
            if (local != null) SoundEngine.PlaySound(SoundID.DoubleJump, local.Center);
            MobilityVfx3D.SpawnDoubleJump(Position, MobilityJumpKind.Cloud);
            return true;
        }
        return false;
    }

    private void UpdateHorizontal(Vector3 wish, bool jump, bool sprint, bool down, Player local)
    {
        IsBootRunning = false;
        if (_runSoundDelay > 0)
            _runSoundDelay--;
        if (OnGround)
            _knockbackAir = false;
        bool moving = wish.Length() > 0.05f;
        // Running shoes anywhere, or wings in the air, move the vanilla way. Otherwise: instant walk/sprint.
        bool boots = local != null && local.accRunSpeed > 4f;
        bool winged = _wingsLogic > 0 && !OnGround;
        if (SandboxHooks.FlyMode || !(boots || winged || (GrappleFling || _knockbackAir) && local != null))
        {
            float speed = 18f;
            if (!SandboxHooks.FlyMode)
            {
                float moveMult = local != null ? Math.Clamp(local.moveSpeed, 0.15f, 1.85f) : 1f;
                if (local is { vortexStealthActive: true })
                    moveMult *= 0.3f;
                bool slowed = local is { slow: true } or { chilled: true } or { slowOgreSpit: true }
                    or { dazed: true } or { shieldRaised: true } or { vortexStealthActive: true };
                speed = sprint && !slowed && (TerrariumConfig.Instance?.AllowSprint ?? true)
                    ? SprintSpeed * Math.Clamp(moveMult, 0.9f, 1.45f)
                    : WalkSpeed * moveMult;
            }
            Velocity.X = wish.X * speed;
            Velocity.Z = wish.Z * speed;
            return;
        }

        float max = local.maxRunSpeed, acc = local.accRunSpeed, accel = local.runAcceleration, slow = local.runSlowdown;
        // When vanilla saw standing velocity.Y == 0 (e.g. non-3D test harness), undo Magiluminescence in the air.
        if (!OnGround && local.hasMagiluminescence && local.velocity.Y == 0f)
        {
            accel /= 1.75f; max /= 1.15f; acc /= 1.15f; slow /= 1.75f;
        }
        if (winged)
            WingRunSpeeds(local, jump && down && _wingTime > 0f, ref acc, ref accel, ref slow);
        if (local.chilled || local.slow || local.slowOgreSpit || local.dazed || local.shieldRaised)
            acc = MathF.Min(acc, max);

        var velocity = new Vector2(Velocity.X, Velocity.Z) / Px;
        float current = velocity.Length();
        if (moving)
        {
            Vector2 dir = Vector2.Normalize(new Vector2(wish.X, wish.Z));
            // Looking around keeps the speed; only a turn of 90 degrees or more sheds it.
            float along = Vector2.Dot(velocity, dir);
            float p = along > 0.01f * current ? current : along;
            if (p < max)
            {
                if (p < -slow) p += slow;
                p += accel;
            }
            else if (p < acc)
            {
                if (OnGround || _wingsLogic > 0)
                    p += accel * (_wingsLogic > 0 ? 0.4f : 0.2f);
            }
            else
                p = MathF.Max(0f, p - (OnGround ? slow : slow * 0.5f));
            velocity = dir * p;
            if (OnGround && boots && p > (acc + max) * 0.5f)
                RunSound(local);
        }
        else if (current > 0f)
            velocity *= MathF.Max(0f, current - (OnGround ? slow : slow * 0.5f)) / current;
        Velocity.X = velocity.X * Px;
        Velocity.Z = velocity.Y * Px;
    }

    // Terraria.Player.WingAirLogicTweaks, including modded HorizontalWingSpeeds.
    private void WingRunSpeeds(Player local, bool hoverDown, ref float acc, ref float accel, ref float slow)
    {
        float savedAcc = local.accRunSpeed, savedAccel = local.runAcceleration;
        try
        {
            var stats = local.GetWingStats(_wingsLogic);
            if (stats.HasDownHoverStats && hoverDown)
            {
                if (stats.DownHoverSpeedOverride != -1f)
                    acc = stats.DownHoverSpeedOverride;
                accel *= stats.DownHoverAccelerationMult;
            }
            else
            {
                if (stats.AccRunSpeedOverride != -1f && stats.AccRunSpeedOverride > acc)
                    acc = stats.AccRunSpeedOverride;
                accel *= stats.AccRunAccelerationMult;
            }
            if (_wingsLogic == 45)
                slow *= 6f;
            local.accRunSpeed = acc;
            local.runAcceleration = accel;
            ItemLoader.HorizontalWingSpeeds(local);
            acc = local.accRunSpeed;
            accel = local.runAcceleration;
        }
        catch { }
        local.accRunSpeed = savedAcc;
        local.runAcceleration = savedAccel;
    }

    private void RunSound(Player local)
    {
        IsBootRunning = true;
        if (_runSoundDelay > 0)
            return;
        _runSoundDelay = local.hermesStepSound.IntendedCooldown;
        PlayAt(local.hermesStepSound.Style ?? SoundID.Run, local);
    }

    private void TryStartDash(float dt, Player local, Vector3 dashWish)
    {
        int dashType = local?.dashType ?? 0;
        if (dashWish.LengthSquared() <= 0.01f || dashType <= 0 || _dashCooldown > 0f || SandboxHooks.FlyMode)
            return;
        if (dashType == 3 && local.solarShields <= 0)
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
        _solarDashConsumedFlare = false;
        _dashTrailTimer = 0f;
        _dashLastHitNpc = -1;
        _fallPeakY = Position.Y;
        if (local != null)
        {
            local.vortexStealthActive = false;
            if (dashType == 3)
            {
                local.solarDashing = true;
                local.solarDashConsumedFlare = false;
            }
            SoundEngine.PlaySound(SoundID.Item1, local.Center);
        }
        MobilityVfx3D.SpawnDashBurst(Position + Vector3.Up * 1.1f, _dashDir, dashType);
    }

    private static void StrikeDashTarget(Player local, NPC n, int dmg, float kb, int hitDir, bool crit)
    {
        int beforeLife = n.life;
        try { local.ApplyDamageToNPC(n, dmg, kb, hitDir, crit, DamageClass.Melee); } catch { }
        if (n.active && n.life >= beforeLife)
        {
            try { n.SimpleStrikeNPC(dmg, hitDir, crit, kb, DamageClass.Melee); } catch { }
            if (n.active && n.life <= 0) { try { n.checkDead(); } catch { } }
        }
    }

    private void UpdateDash(float dt, Player local)
    {
        if (_dashTimer <= 0f)
        {
            if (local != null && _dashTypeActive == 3 && local.solarDashing)
                local.solarDashing = false;
            return;
        }
        _dashTimer -= dt;
        if (_dashTimer <= 0f && local != null && _dashTypeActive == 3)
            local.solarDashing = false;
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
        if (local == null || Main.npc == null)
            return;

        Vector3 origin = Position + Vector3.Up * 1.2f;
        if (_dashTypeActive == 2 && _dashBounceTimer <= 0f && !_dashBashDone)
        {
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
                int dmg = Math.Max(1, (int)local.GetTotalDamage(DamageClass.Melee).ApplyTo(30f));
                float kb = local.GetTotalKnockback(DamageClass.Melee).ApplyTo(9f);
                bool crit = Main.rand.Next(100) < local.GetTotalCritChance(DamageClass.Melee);
                int hitDir = _dashDir.X != 0f ? MathF.Sign(_dashDir.X) : (n.Center.X >= local.Center.X ? 1 : -1);
                StrikeDashTarget(local, n, dmg, kb, hitDir, crit);
                Enemy3D.ApplyKnockback(n, _dashDir * kb + Vector3.Up * 3f);
                Velocity.X = -_dashDir.X * 10f;
                Velocity.Z = -_dashDir.Z * 10f;
                Velocity.Y = MathF.Max(Velocity.Y, 7f);
                _dashBounceTimer = 0.14f;
                local.GiveImmuneTimeForCollisionAttack(4);
                SoundEngine.PlaySound(SoundID.NPCHit1, n.Center);
                MobilityVfx3D.SpawnBashImpact(center, _dashTypeActive);
                break;
            }
        }
        else if (_dashTypeActive == 3)
        {
            for (int i = 0; i < Main.npc.Length; i++)
            {
                NPC n = Main.npc[i];
                if (!n.active || n.friendly || n.townNPC || n.dontTakeDamage || n.immune[local.whoAmI] > 0 || Enemy3D.IsPassive(n))
                    continue;
                Vector3 center = Enemy3D.GetWorldCenter(n);
                float reach = 1.7f + Math.Clamp(n.width / 32f, 0.3f, 3.2f);
                if ((center - origin).Length() > reach)
                    continue;
                if (!_solarDashConsumedFlare)
                {
                    _solarDashConsumedFlare = true;
                    local.solarDashConsumedFlare = true;
                    local.ConsumeSolarFlare();
                }
                int dmg = Math.Max(1, (int)local.GetTotalDamage(DamageClass.Melee).ApplyTo(150f));
                float kb = local.GetTotalKnockback(DamageClass.Melee).ApplyTo(9f);
                bool crit = Main.rand.Next(100) < local.GetTotalCritChance(DamageClass.Melee);
                int hitDir = _dashDir.X != 0f ? MathF.Sign(_dashDir.X) : (n.Center.X >= local.Center.X ? 1 : -1);
                StrikeDashTarget(local, n, dmg, kb, hitDir, crit);
                Enemy3D.ApplyKnockback(n, _dashDir * kb + Vector3.Up * 3f);

                // 3D Solar Flare explosion AoE (matches ProjectileID.SolarWhipSwordExplosion 160x160 px reach).
                for (int j = 0; j < Main.npc.Length; j++)
                {
                    if (j == i)
                        continue;
                    NPC other = Main.npc[j];
                    if (!other.active || other.friendly || other.townNPC || other.dontTakeDamage
                        || other.immune[local.whoAmI] > 0 || Enemy3D.IsPassive(other))
                        continue;
                    Vector3 otherCenter = Enemy3D.GetWorldCenter(other);
                    float expReach = 5.5f + Math.Clamp(other.width / 32f, 0.3f, 3.2f);
                    if (Vector3.Distance(otherCenter, origin) > expReach)
                        continue;
                    bool expCrit = Main.rand.Next(100) < local.GetTotalCritChance(DamageClass.Melee);
                    Vector3 push = otherCenter - origin;
                    push.Y = 0f;
                    Vector3 pushDir = push.LengthSquared() > 1e-4f ? Vector3.Normalize(push) : _dashDir;
                    int expDir = pushDir.X != 0f ? MathF.Sign(pushDir.X) : hitDir;
                    StrikeDashTarget(local, other, dmg, 15f, expDir, expCrit);
                    Enemy3D.ApplyKnockback(other, pushDir * 15f + Vector3.Up * 3f);
                    other.immune[local.whoAmI] = 6;
                }

                n.immune[local.whoAmI] = 6;
                local.GiveImmuneTimeForCollisionAttack(4);
                SoundEngine.PlaySound(SoundID.Item14, local.Center);
                MobilityVfx3D.SpawnBashImpact(center, _dashTypeActive);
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

    // One-way landing: while falling, snap feet to the highest platform top they crossed,
    // only if they were already at or above it (no side teleport). With water walking
    // (Collision.WaterCollision) the surface of a liquid is one too, and breaks the fall.
    // True on a liquid.
    private bool Land(float prevY, Player local)
    {
        bool lavaWalk = local is { waterWalk: true, gravDir: not -1f };
        bool waterWalk = lavaWalk || local is { waterWalk2: true, gravDir: not -1f };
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
        bool onLiquid = false;
        for (int ix = x0; ix <= x1; ix++)
        for (int iy = iyBot; iy <= iyTop; iy++)
        for (int iz = z0; iz <= z1; iz++)
        {
            float top = iy + 1f;
            bool liquid = false;
            if (!World3D.TryGetPlatformType(ix, -iy - 1, iz, out _))
            {
                if (!waterWalk || !Liquid3D.TryGetFill(ix, -iy - 1, iz, out int type, out float fill)
                    || type == LiquidID.Lava && !lavaWalk
                    || Liquid3D.TryGetFill(ix, -iy - 2, iz, out _, out _))
                    continue;
                top = iy + fill;
                liquid = true;
            }
            if (prevY >= top - 0.1f && Position.Y < top && top > bestTop)
            {
                bestTop = top;
                onLiquid = liquid;
            }
        }

        if (bestTop > float.MinValue)
        {
            if (onLiquid)
                _fallPeakY = bestTop;
            Position.Y = bestTop;
            Velocity.Y = 0f;
            OnGround = true;
        }
        return onLiquid;
    }

    // Scans the player AABB for solid voxels.
    // AABB: x [X-HalfWidth, X+HalfWidth], y [Y, Y+Height] (feet at Y), z [Z-HalfWidth, Z+HalfWidth].
    // Returns colliding voxel index ranges (ix, iy, iz) if any solid voxel overlaps.
    private bool AabbHitsSolid(out int minIx, out int maxIx, out int minIy, out int maxIy, out int minIz, out int maxIz,
        Vector3 from = default, int axis = -1)
    {
        if (Ramps3D.On)
            return Ramps3D.Hits(from, Position, HalfWidth, Height, axis, out minIx, out maxIx, out minIy, out maxIy, out minIz, out maxIz);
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

    private void Move(ref float velocity, float dt, int axis, bool onGround)
    {
        int steps = Math.Max(1, (int)MathF.Ceiling(MathF.Abs(velocity) * dt / MaxSubStep));
        for (int i = 0; i < steps; i++)
        {
            MoveAxis(ref velocity, dt / steps, axis, onGround);
            if (velocity == 0f)
                break; // blocked
        }
    }

    private void MoveAxis(ref float velocity, float dt, int axis, bool onGround)
    {
        if (velocity == 0f && axis != 1)
            return;

        float prevY = Position.Y;
        Vector3 from = Position;
        switch (axis)
        {
            case 0: Position.X += velocity * dt; break;
            case 2: Position.Z += velocity * dt; break;
            case 1: Position.Y += velocity * dt; break;
        }

        if (axis != 1 && Ramps3D.On)
        {
            Ramps3D.Follow(ref Position, HalfWidth, MathF.Abs(velocity * dt), onGround && Velocity.Y <= 0f);
            if (Position.Y != prevY && AabbHitsSolid(out _, out _, out _, out _, out _, out _, from, axis))
                Position.Y = prevY; // no room up there
        }

        if (!AabbHitsSolid(out int minIx, out int maxIx, out int minIy, out int maxIy, out int minIz, out int maxIz, from, axis))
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
                    // Above sprint speed, stairs come faster than the cooldown and would act as walls.
                    _stepCooldown = MathF.Abs(velocity) > SprintSpeed + 0.5f ? 0f : 0.14f;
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
                    float landingY = Ramps3D.On ? Ramps3D.LandTop : maxIy + 1f;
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

    private bool TryFindClimbWall(Vector3 wish, out Vector2 normal)
    {
        normal = Vector2.Zero;
        int iy0 = (int)MathF.Floor(Position.Y + 0.1f);
        int ty0 = -iy0 - 1;
        int ty1 = ty0 - 1;
        const float probe = HalfWidth + 0.08f;

        bool CheckX(int sx)
        {
            int wx = (int)MathF.Floor(Position.X + sx * probe);
            int wz = (int)MathF.Floor(Position.Z);
            return World3D.IsSolid(wx, ty0, wz) && World3D.IsSolid(wx, ty1, wz);
        }
        bool CheckZ(int sz)
        {
            int wx = (int)MathF.Floor(Position.X);
            int wz = (int)MathF.Floor(Position.Z + sz * probe);
            return World3D.IsSolid(wx, ty0, wz) && World3D.IsSolid(wx, ty1, wz);
        }

        bool tryX = MathF.Abs(wish.X) > 0.1f;
        bool tryZ = MathF.Abs(wish.Z) > 0.1f;
        if (tryX && (!tryZ || MathF.Abs(wish.X) >= MathF.Abs(wish.Z)))
        {
            int sx = MathF.Sign(wish.X);
            if (CheckX(sx)) { normal = new Vector2(-sx, 0f); return true; }
        }
        if (tryZ)
        {
            int sz = MathF.Sign(wish.Z);
            if (CheckZ(sz)) { normal = new Vector2(0f, -sz); return true; }
        }
        if (tryX)
        {
            int sx = MathF.Sign(wish.X);
            if (CheckX(sx)) { normal = new Vector2(-sx, 0f); return true; }
        }
        return false;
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
