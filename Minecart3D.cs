using System;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Audio;
using Terraria.ID;

namespace Terrarium3D;

// 3D rollercoaster minecart riding on real TileID.MinecartTrack tiles,
// on the middle layer z = World3D.HomeZ + 0.5f. +Y is up; tile (tx, ty)
// spans world Y from -(ty + 1) (bottom) to -ty (top).
public static class Minecart3D
{
    private const float PxTick = 3.75f; // 1 px/tick (16 px/tile * 60 ticks/s) in tiles/s
    private const float AccelScale = 60f * PxTick; // 1 px/tick^2 in tiles/s^2
    private const float DefaultRunSpeed = 13f * PxTick; // 48.75 t/s
    private const float DefaultAccel = 0.04f * AccelScale; // 9.0 t/s^2
    private const float DefaultJumpSpeed = 5.15f * PxTick;
    private const float DefaultJumpHoldTime = 15f / 60f;
    private const float Gravity = 0.4f * AccelScale; // Player.defaultGravity = 0.4
    private const float MaxFallSpeed = 10f * PxTick;
    private const float BoosterSpeed = 4f * PxTick; // Minecart.BoosterSpeed = 4f px/tick
    private const float SlopeGravity = 18f;
    private const float CoastingDragPer60HzTick = 0.985f;
    private const float RamMinSpeed = 4f * PxTick;
    private const float RamRange = 1.6f;
    private const int RamCooldownTicks = 30;
    private const float ClackInterval = 0.18f;

    private static readonly int[] _ramHitTick = new int[Main.maxNPCs];
    private static float _clackTimer;
    private static bool _airborne;
    private static float _velY;
    private static float _jumpHoldTime;
    private static bool _wasJump;
    private static int _lastBoostX = -1;
    private static int _lastBoostY = -1;
    private static int _lastPressureX = -1;
    private static int _lastPressureY = -1;

    private static int[] _trackType;
    private static bool[] _boostLeft;
    private static int[][] _tileHeight;
    private static bool _trackTablesAttempted;

    public static bool IsRiding { get; private set; }
    public static float SpeedX { get; private set; }
    // Radians: + when rising toward +X, - when descending toward +X.
    public static float SlopePitch { get; private set; }

    private static void EnsureTrackTables()
    {
        if (_trackType != null || _trackTablesAttempted)
            return;
        _trackTablesAttempted = true;
        try
        {
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
            Type t = typeof(Minecart);
            _trackType = (int[])t.GetField("_trackType", flags)?.GetValue(null);
            if (_trackType == null)
            {
                Minecart.Initialize();
                _trackType = (int[])t.GetField("_trackType", flags)?.GetValue(null);
            }
            _boostLeft = (bool[])t.GetField("_boostLeft", flags)?.GetValue(null);
            _tileHeight = (int[][])t.GetField("_tileHeight", flags)?.GetValue(null);
        }
        catch
        {
            // Fall back to plain track geometry if vanilla internals are unavailable.
        }
    }

    private static int GetFrame(Tile tile) => tile.TileFrameX;

    private static int GetTrackType(Tile tile)
    {
        EnsureTrackTables();
        int frame = GetFrame(tile);
        return _trackType != null && frame >= 0 && frame < _trackType.Length ? _trackType[frame] : 0;
    }

    private static bool IsBoostLeft(Tile tile)
    {
        EnsureTrackTables();
        int frame = GetFrame(tile);
        return _boostLeft != null && frame >= 0 && frame < _boostLeft.Length && _boostLeft[frame];
    }

    private static int GetSubTileHeight(Tile tile, float fracX)
    {
        EnsureTrackTables();
        int frame = GetFrame(tile);
        if (_tileHeight == null || frame < 0 || frame >= _tileHeight.Length || _tileHeight[frame] == null)
            return 0;
        int sub = Math.Clamp((int)(Math.Clamp(fracX, 0f, 0.9999f) * 8f), 0, 7);
        return _tileHeight[frame][sub];
    }

    private static bool HasBackTrack(Tile tile)
    {
        EnsureTrackTables();
        int back = tile.TileFrameY;
        return back >= 0 && _tileHeight != null && back < _tileHeight.Length;
    }

    private static int PickCartType(Player local)
    {
        Item item = local?.miscEquips != null && local.miscEquips.Length > 2 ? local.miscEquips[2] : null;
        if (item != null && !item.IsAir && item.mountType >= 0
            && item.mountType < MountID.Sets.Cart.Length && MountID.Sets.Cart[item.mountType])
            return item.mountType;
        return MountID.Minecart;
    }

    private static void EnsureCartMount(Player local)
    {
        if (local?.mount == null || Mount.mounts == null)
            return;
        int cartType = PickCartType(local);
        if (cartType < 0 || cartType >= Mount.mounts.Length || Mount.mounts[cartType] == null)
            return;
        if (!local.mount.Active || local.mount.Type != cartType)
        {
            try
            {
                local.mount.SetMount(cartType, local);
            }
            catch
            {
                // Headless setups may lack audio/dust state.
            }
        }
        bool superCart = local.mount.Active && local.mount.Type >= 0
            && local.mount.Type < MountID.Sets.Cart.Length && MountID.Sets.Cart[local.mount.Type]
            && local.UsingSuperCart;
        local.mount._shouldSuperCart = superCart;
    }

    private static void GetCartStats(Player local, out float maxSpeed, out float accel, out float jumpSpeed, out float jumpHoldTime)
    {
        if (local?.mount is { Active: true } m && m.Cart)
        {
            m._shouldSuperCart = m.Type >= 0 && m.Type < MountID.Sets.Cart.Length
                && MountID.Sets.Cart[m.Type] && local.UsingSuperCart;
            float speedPx = MathF.Abs(SpeedX) / PxTick;
            maxSpeed = MathF.Max(1f, m.RunSpeed * PxTick);
            accel = MathF.Max(0.5f, m.Acceleration * AccelScale);
            jumpSpeed = m.JumpSpeed(local, speedPx) * PxTick;
            jumpHoldTime = Math.Max(1, m.JumpHeight(local, speedPx)) / 60f;
            return;
        }
        maxSpeed = DefaultRunSpeed;
        accel = DefaultAccel;
        jumpSpeed = DefaultJumpSpeed;
        jumpHoldTime = DefaultJumpHoldTime;
    }

    private static float GetLiquidSpeedScale(Player local, int tx, int ty, int z)
    {
        if (local != null && (local.ignoreWater || local.merman))
            return 1f;
        if (!Liquid3D.TryGetFill(tx, ty, z, out int liqType, out float fill) || fill <= 0.1f)
            return 1f;
        return liqType switch
        {
            LiquidID.Shimmer => 0.25f,
            LiquidID.Honey => 0.25f,
            LiquidID.Water => 0.5f,
            _ => 1f,
        };
    }

    // The cart's speed as vanilla counts it, px per tick with Y down.
    internal static Vector2 Motion => IsRiding ? new Vector2(SpeedX, -_velY) / PxTick : Vector2.Zero;

    // Which way it takes a junction and digs, from the last update.
    internal static bool SteersUp { get; private set; }
    internal static bool SteersDown { get; private set; }

    private static void SyncFacing(Player local)
    {
        if (local == null)
            return;
        if (SpeedX > 0.05f)
            local.direction = 1;
        else if (SpeedX < -0.05f)
            local.direction = -1;
    }

    private static void ClearTrackTriggers()
    {
        _lastBoostX = -1;
        _lastBoostY = -1;
        _lastPressureX = -1;
        _lastPressureY = -1;
    }

    public static bool HasTrackAt(int tx, int ty)
    {
        if (tx < 0 || tx >= Main.maxTilesX || ty < 0 || ty >= Main.maxTilesY)
            return false;
        Tile tile = Main.tile[tx, ty];
        return tile.HasTile && tile.TileType == TileID.MinecartTrack;
    }

    // Tile row containing world Y (same convention as Enemy3D/Player3D).
    private static int TileFromY(float y) => -(int)MathF.Floor(y) - 1;

    // The rail's height at both edges of a track tile, shared by the drawn track and the cart. Each
    // edge follows the neighbour on its own side, so the rails of two joined tiles always meet.
    internal static void RailEdges(int tx, int ty, out float leftY, out float rightY, out bool left, out bool right)
    {
        float Edge(int side, out bool joined)
        {
            bool up = HasTrackAt(tx + side, ty - 1);
            joined = up || HasTrackAt(tx + side, ty) || HasTrackAt(tx + side, ty + 1);
            return -ty + (up ? 0.18f : -0.82f);
        }
        leftY = Edge(-1, out left);
        rightY = Edge(1, out right);
    }

    private static bool TryGetRail(int tx, int ty, float fracX, out float railY, out float slope)
    {
        railY = 0f;
        slope = 0f;
        if (!HasTrackAt(tx, ty))
            return false;
        RailEdges(tx, ty, out float leftY, out float rightY, out _, out _);
        railY = MathHelper.Lerp(leftY, rightY, Math.Clamp(fracX, 0f, 1f));
        slope = MathF.Atan(rightY - leftY);
        return true;
    }

    private static void PlaySound(SoundStyle sound, Vector3 worldPos)
    {
        try
        {
            SoundEngine.PlaySound(sound, new Vector2(worldPos.X * 16f, -worldPos.Y * 16f));
        }
        catch
        {
            // Best-effort: audio must never break riding.
        }
    }

    private static void TurnFacingToward(Player3D player, float target, float dt)
    {
        float delta = target - player.FacingYaw;
        while (delta > MathF.PI)
            delta -= MathHelper.TwoPi;
        while (delta < -MathF.PI)
            delta += MathHelper.TwoPi;
        float maxStep = 10f * dt;
        delta = Math.Clamp(delta, -maxStep, maxStep);
        player.FacingYaw += delta;
        while (player.FacingYaw > MathF.PI)
            player.FacingYaw -= MathHelper.TwoPi;
        while (player.FacingYaw < -MathF.PI)
            player.FacingYaw += MathHelper.TwoPi;
    }

    private const int NearReach = 3;      // tiles, on every axis
    private const float AimReach = 6f;

    // The track's depth along a tile: it runs on where the vanilla layer winds.
    internal static float RailZ(int tx, int ty, float along)
    {
        int home = World3D.Home(tx, ty), next = World3D.Home(along < 0.5f ? tx - 1 : tx + 1, ty);
        return home + 0.5f + (next - home) * MathF.Abs(along - 0.5f);
    }

    // The nearest track the cart key would board: beside the player or under the
    // crosshair. Tracks only lie on the middle layer, so depth counts too.
    internal static bool TryFindTrack(Player3D player, Vector3 aimOrigin, Vector3 aimDir, out int trackX, out int trackY)
    {
        int bestTx = -1;
        int bestTy = -1;
        float bestDistSq = float.PositiveInfinity;
        float dz = player.Position.Z - World3D.HomeZAt(new Vector2(player.Position.X, -player.Position.Y) * 16f);

        void Consider(int tx, int ty)
        {
            if (!HasTrackAt(tx, ty))
                return;
            float dx = (tx + 0.5f) - player.Position.X;
            float dy = -(ty + 0.5f) - player.Position.Y;
            float distSq = dx * dx + dy * dy;
            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                bestTx = tx;
                bestTy = ty;
            }
        }

        if (MathF.Abs(dz) <= NearReach)
        {
            int centerTx = (int)MathF.Floor(player.Position.X);
            int centerTy = TileFromY(player.Position.Y);
            for (int dx = -NearReach; dx <= NearReach; dx++)
            for (int dy = -NearReach; dy <= NearReach; dy++)
                Consider(centerTx + dx, centerTy + dy);
        }

        if (aimDir.LengthSquared() > 1e-6f)
        {
            Vector3 dir = Vector3.Normalize(aimDir);
            for (float t = 0.25f; t <= AimReach + 0.001f; t += 0.25f)
            {
                Vector3 point = aimOrigin + dir * t;
                if (MathF.Abs(point.Z - World3D.HomeZAt(new Vector2(point.X, -point.Y) * 16f)) > 1f)
                    continue;
                int tx = (int)MathF.Floor(point.X);
                int ty = TileFromY(point.Y);
                // Eye-height aim usually sits 1-2 rows above the rail;
                // check the row and its neighbours so the rail is found.
                Consider(tx, ty - 1);
                Consider(tx, ty);
                Consider(tx, ty + 1);
            }
        }

        trackX = bestTx;
        trackY = bestTy;
        return bestTx >= 0;
    }

    // Whether the cart key would board a track from where the player stands and looks.
    internal static bool WouldBoard(Player3D player)
        => player != null && TryFindTrack(player, Eye(player), Look(player), out _, out _);

    private static Vector3 Eye(Player3D player) => player.Position + new Vector3(0f, Player3D.EyeHeight, 0f);

    private static Vector3 Look(Player3D player)
    {
        float pitch = Math.Clamp(player.Pitch, -1.52f, 1.52f);
        return new Vector3(
            -MathF.Sin(player.Yaw) * MathF.Cos(pitch),
            MathF.Sin(pitch),
            -MathF.Cos(player.Yaw) * MathF.Cos(pitch));
    }

    public static bool TryMountNear(Player3D player, Vector3 aimOrigin, Vector3 aimDir)
    {
        if (player == null || !TryFindTrack(player, aimOrigin, aimDir, out int bestTx, out int bestTy))
            return false;
        if (!TryGetRail(bestTx, bestTy, 0.5f, out float railY, out float slope))
            return false;

        player.Position = new Vector3(bestTx + 0.5f, railY, World3D.Home(bestTx, bestTy) + 0.5f);
        IsRiding = true;
        SpeedX = player.Velocity.X;
        SlopePitch = slope;
        _clackTimer = 0f;
        _airborne = false;
        _velY = 0f;
        _jumpHoldTime = 0f;
        _wasJump = false;
        ClearTrackTriggers();
        PlaySound(SoundID.Item52, player.Position);
        return true;
    }

    private static void LeaveCartMount(Player local)
    {
        if (local?.mount is not { Active: true, Cart: true })
            return;
        try
        {
            local.mount.Dismount(local);
        }
        catch
        {
            // Headless setups may lack audio/dust state.
        }
    }

    public static void Dismount(Player3D player, bool jumpOff)
        => Dismount(Main.LocalPlayer, player, jumpOff);

    private static void Dismount(Player local, Player3D player, bool jumpOff)
    {
        IsRiding = false;
        SlopePitch = 0f;
        _clackTimer = 0f;
        _airborne = false;
        _velY = 0f;
        _jumpHoldTime = 0f;
        _wasJump = false;
        ClearTrackTriggers();
        LeaveCartMount(local);
        if (player != null)
        {
            if (jumpOff)
            {
                player.Velocity = new Vector3(SpeedX * 0.85f, 18.5f, 0f);
                player.OnGround = false;
            }
            else
            {
                player.Velocity = new Vector3(SpeedX * 0.4f, 0f, 0f);
            }
        }
        SpeedX = 0f;
    }

    public static bool Update(float dt, Player local, Player3D player, float accelInput, bool jump, bool toggleMount, bool up = false, bool down = false)
    {
        if (player == null)
            return false;

        if (toggleMount)
        {
            if (IsRiding)
            {
                Dismount(local, player, jumpOff: false);
                return false;
            }
            bool mounted = TryMountNear(player, Eye(player), Look(player));
            if (mounted)
            {
                EnsureCartMount(local);
                SyncFacing(local);
            }
            return mounted;
        }

        if (!IsRiding)
        {
            _wasJump = jump;
            return false;
        }

        SteersUp = up;
        SteersDown = down;
        EnsureCartMount(local);
        GetCartStats(local, out float maxSpeed, out float accel, out float jumpSpeed, out float jumpHoldTime);

        dt = Math.Clamp(dt, 0f, 0.05f);
        if (dt <= 0f)
        {
            SyncFacing(local);
            return true;
        }

        bool jumpPressed = jump && !_wasJump;
        _wasJump = jump;

        // Start a vanilla minecart jump while staying inside the cart.
        if (!_airborne && jumpPressed)
        {
            _airborne = true;
            _velY = jumpSpeed;
            _jumpHoldTime = jumpHoldTime;
            SlopePitch = 0f;
            player.OnGround = false;
            PlaySound(SoundID.Item52, player.Position);
        }

        int curTx = (int)MathF.Floor(player.Position.X);
        int curTy = TileFromY(player.Position.Y);
        int curZ = (int)MathF.Floor(player.Position.Z);
        float liquidScale = GetLiquidSpeedScale(local, curTx, curTy, curZ);

        if (_airborne)
        {
            if (jump && _jumpHoldTime > 0f)
            {
                _velY = jumpSpeed;
                _jumpHoldTime = MathF.Max(0f, _jumpHoldTime - dt);
            }
            else
            {
                _jumpHoldTime = 0f;
                _velY = MathF.Max(_velY - Gravity * dt, -MaxFallSpeed);
            }

            float airNextX = player.Position.X + SpeedX * liquidScale * dt;
            float airNextY = player.Position.Y + _velY * dt;
            int airTx = (int)MathF.Floor(airNextX);
            int airTy = TileFromY(airNextY);
            int airZ = World3D.Home(airTx, airTy);

            // Solid wall ahead in air.
            if (World3D.IsSolid(airTx, airTy, airZ) || World3D.IsSolid(airTx, airTy - 1, airZ))
            {
                SpeedX = 0f;
                airNextX = player.Position.X;
                airTx = (int)MathF.Floor(airNextX);
            }

            // Solid ceiling overhead.
            if (_velY > 0f && World3D.IsSolid(airTx, TileFromY(airNextY + 1.8f), airZ))
            {
                _velY = 0f;
                _jumpHoldTime = 0f;
                airNextY = player.Position.Y;
            }

            // Land back onto a minecart track when descending across its rail surface.
            if (_velY <= 0f)
            {
                float airFrac = airNextX - airTx;
                int prevTy = TileFromY(player.Position.Y);
                for (int ty = Math.Min(prevTy, airTy) - 1; ty <= Math.Max(prevTy, airTy) + 1; ty++)
                {
                    if (!HasTrackAt(airTx, ty))
                        continue;
                    if (!TryGetRail(airTx, ty, airFrac, out float landRailY, out float landSlope))
                        continue;
                    if (player.Position.Y >= landRailY - 0.25f && airNextY <= landRailY + 0.15f)
                    {
                        player.Position = new Vector3(airNextX, landRailY, RailZ(airTx, ty, airFrac));
                        SlopePitch = landSlope;
                        _airborne = false;
                        _velY = 0f;
                        _jumpHoldTime = 0f;
                        player.Velocity = new Vector3(SpeedX, MathF.Sin(SlopePitch) * SpeedX, 0f);
                        player.OnGround = true;
                        SyncFacing(local);
                        PlaySound(SoundID.Item52, player.Position);
                        return true;
                    }
                }

                // Solid ground without a track: settle while staying in the cart so R leaves cleanly.
                int floorTy = TileFromY(airNextY - 0.05f);
                if (World3D.IsSolid(airTx, floorTy, airZ))
                {
                    float groundY = -floorTy;
                    player.Position = new Vector3(airNextX, groundY, airZ + 0.5f);
                    _airborne = false;
                    _velY = 0f;
                    _jumpHoldTime = 0f;
                    SpeedX *= MathF.Pow(0.85f, dt * 60f);
                    player.Velocity = new Vector3(SpeedX, 0f, 0f);
                    player.OnGround = true;
                    SyncFacing(local);
                    return true;
                }
            }

            player.Position = new Vector3(airNextX, airNextY, airZ + 0.5f);
            player.Velocity = new Vector3(SpeedX, _velY, 0f);
            player.OnGround = false;
            if (MathF.Abs(SpeedX) > RamMinSpeed)
                RamEnemies(local, player, maxSpeed);
            SyncFacing(local);
            return true;
        }

        accelInput = Math.Clamp(accelInput, -1f, 1f);
        SpeedX += accelInput * accel * dt;
        SpeedX += -MathF.Sin(SlopePitch) * SlopeGravity * dt;
        if (MathF.Abs(accelInput) < 0.01f)
            SpeedX *= MathF.Pow(CoastingDragPer60HzTick, dt * 60f);
        SpeedX = Math.Clamp(SpeedX, -maxSpeed, maxSpeed);

        float nextX = player.Position.X + SpeedX * liquidScale * dt;
        int ntx = (int)MathF.Floor(nextX);
        int currentTx = (int)MathF.Floor(player.Position.X);
        int currentTy = TileFromY(player.Position.Y);
        if (!HasTrackAt(currentTx, currentTy) && HasTrackAt(currentTx, currentTy + 1))
            currentTy++; // the high end of a ramp rises into the row above

        // Junction/switch preference via controlUp / controlDown, otherwise connected diagonal first.
        bool followUp = SteersUp, followDown = SteersDown;
        bool isJunction = HasTrackAt(currentTx, currentTy) && HasBackTrack(Main.tile[currentTx, currentTy]);
        int multiNext = (HasTrackAt(ntx, currentTy - 1) ? 1 : 0)
            + (HasTrackAt(ntx, currentTy) ? 1 : 0)
            + (HasTrackAt(ntx, currentTy + 1) ? 1 : 0);
        int[] order;
        if (ntx == currentTx || SpeedX == 0f)
        {
            order = new[] { currentTy, currentTy - 1, currentTy + 1 };
        }
        else if ((isJunction || multiNext > 1) && followUp && !followDown)
        {
            order = new[] { currentTy - 1, currentTy, currentTy + 1 };
        }
        else if ((isJunction || multiNext > 1) && followDown && !followUp)
        {
            order = new[] { currentTy + 1, currentTy, currentTy - 1 };
        }
        else if (SpeedX > 0f)
        {
            if (HasTrackAt(currentTx + 1, currentTy - 1))
                order = new[] { currentTy - 1, currentTy, currentTy + 1 };
            else if (HasTrackAt(currentTx + 1, currentTy + 1))
                order = new[] { currentTy + 1, currentTy, currentTy - 1 };
            else
                order = new[] { currentTy, currentTy - 1, currentTy + 1 };
        }
        else
        {
            if (HasTrackAt(currentTx - 1, currentTy - 1))
                order = new[] { currentTy - 1, currentTy, currentTy + 1 };
            else if (HasTrackAt(currentTx - 1, currentTy + 1))
                order = new[] { currentTy + 1, currentTy, currentTy - 1 };
            else
                order = new[] { currentTy, currentTy - 1, currentTy + 1 };
        }

        int foundTy = -1;
        for (int i = 0; i < order.Length; i++)
        {
            if (HasTrackAt(ntx, order[i]))
            {
                foundTy = order[i];
                break;
            }
        }

        if (foundTy >= 0)
        {
            Tile trackTile = Main.tile[ntx, foundTy];
            float fracX = nextX - ntx;
            int subHeight = GetSubTileHeight(trackTile, fracX);

            // Regular bumper (-1): stop cleanly at bumper face while staying in the cart.
            if (subHeight == -1)
            {
                SpeedX = 0f;
                player.Velocity = Vector3.Zero;
                player.OnGround = true;
                SyncFacing(local);
                PlaySound(SoundID.Dig, player.Position);
                return true;
            }

            // Bouncy bumper (-2): reverse speed and step back off the bumper sub-tile.
            if (subHeight == -2)
            {
                SpeedX = -SpeedX;
                nextX = player.Position.X + MathF.Sign(SpeedX) * 0.05f;
                ntx = (int)MathF.Floor(nextX);
                player.Velocity = new Vector3(SpeedX, MathF.Sin(SlopePitch) * SpeedX, 0f);
                player.OnGround = true;
                SyncFacing(local);
                PlaySound(SoundID.Item52, player.Position);
                return true;
            }

            // Ramp end (-3): launch airborne while staying in the cart.
            if (subHeight == -3 && MathF.Abs(SpeedX) >= 6f)
            {
                _airborne = true;
                _velY = MathF.Abs(SpeedX);
                _jumpHoldTime = 0f;
                player.OnGround = false;
                SyncFacing(local);
                PlaySound(SoundID.Item52, player.Position);
                return true;
            }

            // Solid wall blocking head/body above the next rail tile.
            if (World3D.IsSolid(ntx, foundTy - 1, World3D.Home(ntx, foundTy))
                || World3D.IsSolid(ntx, foundTy - 2, World3D.Home(ntx, foundTy)))
            {
                SpeedX = -SpeedX * 0.4f;
                player.Velocity = new Vector3(SpeedX, MathF.Sin(SlopePitch) * SpeedX, 0f);
                player.OnGround = true;
                SyncFacing(local);
                PlaySound(SoundID.Dig, player.Position);
                return true;
            }

            // Special track triggers: booster (type 2) and pressure plate (type 1), once per tile visit.
            int trackType = GetTrackType(trackTile);
            if (trackType == 2)
            {
                if (_lastBoostX != ntx || _lastBoostY != foundTy)
                {
                    _lastBoostX = ntx;
                    _lastBoostY = foundTy;
                    float boost = IsBoostLeft(trackTile) ? -BoosterSpeed : BoosterSpeed;
                    SpeedX = Math.Clamp(SpeedX + boost, -maxSpeed, maxSpeed);
                }
            }
            else if (_lastBoostX != ntx || _lastBoostY != foundTy)
            {
                _lastBoostX = -1;
                _lastBoostY = -1;
            }

            if (trackType == 1)
            {
                if (_lastPressureX != ntx || _lastPressureY != foundTy)
                {
                    _lastPressureX = ntx;
                    _lastPressureY = foundTy;
                    try
                    {
                        Wiring.HitSwitch(ntx, foundTy);
                    }
                    catch
                    {
                        // Best-effort wiring in headless tests.
                    }
                }
            }
            else if (_lastPressureX != ntx || _lastPressureY != foundTy)
            {
                _lastPressureX = -1;
                _lastPressureY = -1;
            }

            if (!TryGetRail(ntx, foundTy, fracX, out float railY, out float newSlope))
            {
                // Race: tile changed under us; treat as track end below.
                foundTy = -1;
            }
            else
            {
                // At a junction or parallel track while choosing the flat/lower branch, keep the rail flat
                // instead of spiking up toward the unused upper branch.
                int dirSign = SpeedX >= 0f ? 1 : -1;
                if (followDown && !followUp && foundTy == currentTy
                    && (HasBackTrack(trackTile) || HasTrackAt(ntx + dirSign, foundTy)))
                {
                    railY = -foundTy - 0.82f;
                    newSlope = 0f;
                }
                player.Position = new Vector3(nextX, railY, RailZ(ntx, foundTy, fracX));
                SlopePitch = MathHelper.Lerp(SlopePitch, newSlope, Math.Clamp(dt * 12f, 0f, 1f));
                player.Velocity = new Vector3(SpeedX, MathF.Sin(SlopePitch) * SpeedX, 0f);
                player.OnGround = true;

                if (SpeedX > 0.5f)
                    TurnFacingToward(player, -MathF.PI * 0.5f, dt);
                else if (SpeedX < -0.5f)
                    TurnFacingToward(player, MathF.PI * 0.5f, dt);

                if (MathF.Abs(SpeedX) > RamMinSpeed)
                    RamEnemies(local, player, maxSpeed);

                SyncFacing(local);

                if (MathF.Abs(SpeedX) > 4f)
                {
                    _clackTimer -= dt;
                    if (_clackTimer <= 0f)
                    {
                        PlaySound(SoundID.Item52, player.Position);
                        _clackTimer = ClackInterval;
                    }
                }
                else
                {
                    _clackTimer = 0f;
                }
                return true;
            }
        }

        // Track ends at ntx.
        if (MathF.Abs(SpeedX) < 6f)
        {
            SpeedX = -SpeedX * 0.5f;
            player.Velocity = new Vector3(SpeedX, MathF.Sin(SlopePitch) * SpeedX, 0f);
            player.OnGround = true;
            SyncFacing(local);
            return true;
        }

        float launchX = SpeedX;
        float launchY = MathF.Max(6f, MathF.Sin(SlopePitch) * MathF.Abs(launchX) + 5f);
        Dismount(local, player, jumpOff: false);
        player.Velocity = new Vector3(launchX, launchY, 0f);
        player.OnGround = false;
        return false;
    }

    private static void RamEnemies(Player local, Player3D player, float maxSpeed)
    {
        if (Main.npc == null)
            return;
        float speed = MathF.Sqrt(SpeedX * SpeedX + _velY * _velY);
        float speedFrac = maxSpeed > 0.01f ? Math.Clamp(speed / maxSpeed, 0f, 1.5f) : 0f;
        int cartType = local?.mount is { Active: true } m ? m.Type : MountID.Minecart;
        float baseDamage = local != null && local.UsingSuperCart
            ? 50f + 100f * speedFrac
            : cartType == MountID.MinecartWood
                ? 15f + 30f * speedFrac
                : 25f + 55f * speedFrac;
        int damage = Main.DamageVar(baseDamage, local?.luck ?? 0f);
        if (Main.hardMode)
            damage = (int)(damage * 1.5);
        if (Main.expertMode)
            damage = (int)(damage * 1.5);
        float knock = 10f + 40f * speedFrac;
        int sign = SpeedX >= 0f ? 1 : -1;

        for (int i = 0; i < Main.npc.Length && i < _ramHitTick.Length; i++)
        {
            NPC npc = Main.npc[i];
            if (npc == null || !npc.active || npc.friendly || npc.dontTakeDamage
                || npc.life <= 0 || npc.lifeMax <= 5 || npc.immortal)
                continue;
            if (Main.GameUpdateCount - _ramHitTick[i] < RamCooldownTicks)
                continue;

            Vector3 center = Enemy3D.GetWorldCenter(npc);
            if ((center - player.Position).LengthSquared() > RamRange * RamRange)
                continue;

            _ramHitTick[i] = (int)Main.GameUpdateCount;
            float hitKnock = npc.knockBackResist is > 0f and < 1f ? knock / npc.knockBackResist : knock;
            try
            {
                if (local != null)
                    local.ApplyDamageToNPC(npc, damage, hitKnock, sign, Main.rand.Next(100) < 5);
                else
                    npc.SimpleStrikeNPC(damage, sign, false, hitKnock);
            }
            catch
            {
                npc.SimpleStrikeNPC(damage, sign, false, hitKnock);
            }
            Enemy3D.ApplyKnockback(npc, new Vector3(SpeedX * 0.5f, 2.5f, 0f));
            PlaySound(SoundID.Item52, player.Position);
        }
    }

    public static void Reset()
    {
        // A teleport ends the ride; going back to 2D keeps the cart, on the same track.
        if (IsRiding && TerrariumSystem.Active3D && !Main.gameMenu)
            LeaveCartMount(Main.LocalPlayer);
        IsRiding = false;
        SteersUp = SteersDown = false;
        SpeedX = 0f;
        SlopePitch = 0f;
        _clackTimer = 0f;
        _airborne = false;
        _velY = 0f;
        _jumpHoldTime = 0f;
        _wasJump = false;
        ClearTrackTriggers();
        Array.Clear(_ramHitTick, 0, _ramHitTick.Length);
    }
}
