using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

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

    public void Update(float dt, float forwardInput, float rightInput, bool jump, bool sprint, bool dropThrough = false)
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

        float speed = SandboxHooks.FlyMode ? 18f
            : (sprint && (TerrariumConfig.Instance?.AllowSprint ?? true) ? SprintSpeed : WalkSpeed);
        Velocity.X = wish.X * speed;
        Velocity.Z = wish.Z * speed;

        if (OnGround)
            _coyoteTimer = 0.08f;
        else
            _coyoteTimer = MathF.Max(0f, _coyoteTimer - dt);
        _stepCooldown = MathF.Max(0f, _stepCooldown - dt);
        _steppedThisTick = false;

        if (SandboxHooks.FlyMode)
        {
            Velocity.Y = jump ? 12f : dropThrough ? -12f : 0f;
        }
        else if (IsTouchingRope())
        {
            if (jump)
                Velocity.Y = 7.5f;
            else if (dropThrough || forwardInput < 0f)
                Velocity.Y = -7.5f;
            else if (forwardInput > 0f && Pitch > 0.45f)
                Velocity.Y = 7.5f;
            else
                Velocity.Y = 0f;
        }
        else
        {
            if (jump && _coyoteTimer > 0f)
            {
                Velocity.Y = JumpSpeed;
                OnGround = false;
                _coyoteTimer = 0f;
            }
            else if (!jump && Velocity.Y > 9.5f)
            {
                // Variable jump height (tap = short hop, hold Space = full ~6.2 block Terraria leap).
                Velocity.Y = MathF.Max(9.5f, Velocity.Y - Gravity * 1.4f * dt);
            }

            Velocity.Y -= Gravity * dt;
        }

        float prevY = Position.Y;
        bool wasOnGround = OnGround;
        MoveAxis(ref Velocity.X, dt, axis: 0, wasOnGround);
        MoveAxis(ref Velocity.Z, dt, axis: 2, wasOnGround);
        MoveAxis(ref Velocity.Y, dt, axis: 1, wasOnGround);

        // One-way platform landing: snap to the highest platform top crossed while falling.
        if (!dropThrough && Velocity.Y <= 0f)
            TryLandOnPlatform(prevY);

        if (Main.maxTilesX > 0)
            Position.X = Math.Clamp(Position.X, HalfWidth, Main.maxTilesX - HalfWidth);
        Position.Z = Math.Clamp(Position.Z, HalfWidth, World3D.Depth - HalfWidth);
    }

    // Diorama (2.5D side-view) movement: direct world X/Z input independent of
    // Yaw. Same physics, collisions and one-way platform landing as Update.
    public void UpdateDiorama(float dt, float moveX, float moveZ, bool jump, bool sprint, bool dropThrough = false)
    {
        dt = Math.Clamp(dt, 0f, 0.05f);
        if (dt <= 0f)
            return;

        Vector3 wish = new Vector3(moveX, 0f, moveZ);
        if (wish.LengthSquared() > 1f)
            wish.Normalize();
        if (wish.Length() > 0.05f)
            TurnFacingToward(MathF.Atan2(-wish.X, -wish.Z), dt);

        float speed = SandboxHooks.FlyMode ? 18f
            : (sprint && (TerrariumConfig.Instance?.AllowSprint ?? true) ? SprintSpeed : WalkSpeed);
        Velocity.X = wish.X * speed;
        Velocity.Z = wish.Z * speed;

        if (OnGround)
            _coyoteTimer = 0.08f;
        else
            _coyoteTimer = MathF.Max(0f, _coyoteTimer - dt);
        _stepCooldown = MathF.Max(0f, _stepCooldown - dt);
        _steppedThisTick = false;

        if (SandboxHooks.FlyMode)
        {
            Velocity.Y = jump ? 12f : dropThrough ? -12f : 0f;
        }
        else if (IsTouchingRope())
        {
            // In Diorama, W/S move into/out of Z, so climbing uses Space or
            // looking up while moving into the screen (W); S/dropThrough slides down.
            if (jump)
                Velocity.Y = 7.5f;
            else if (dropThrough || moveZ > 0f)
                Velocity.Y = -7.5f;
            else if (moveZ < 0f && Pitch > 0.45f)
                Velocity.Y = 7.5f;
            else
                Velocity.Y = 0f;
        }
        else
        {
            if (jump && _coyoteTimer > 0f)
            {
                Velocity.Y = JumpSpeed;
                OnGround = false;
                _coyoteTimer = 0f;
            }
            else if (!jump && Velocity.Y > 9.5f)
            {
                // Variable jump height (tap = short hop, hold Space = full ~6.2 block Terraria leap).
                Velocity.Y = MathF.Max(9.5f, Velocity.Y - Gravity * 1.4f * dt);
            }

            Velocity.Y -= Gravity * dt;
        }

        float prevY = Position.Y;
        bool wasOnGround = OnGround;
        MoveAxis(ref Velocity.X, dt, axis: 0, wasOnGround);
        MoveAxis(ref Velocity.Z, dt, axis: 2, wasOnGround);
        MoveAxis(ref Velocity.Y, dt, axis: 1, wasOnGround);

        // One-way platform landing: snap to the highest platform top crossed while falling.
        if (!dropThrough && Velocity.Y <= 0f)
            TryLandOnPlatform(prevY);

        if (Main.maxTilesX > 0)
            Position.X = Math.Clamp(Position.X, HalfWidth, Main.maxTilesX - HalfWidth);
        Position.Z = Math.Clamp(Position.Z, HalfWidth, World3D.Depth - HalfWidth);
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
