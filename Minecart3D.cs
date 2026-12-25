using System;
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
    private const float MaxSpeed = 28f;
    private const float Accel = 28f;
    private const float SlopeGravity = 18f;
    private const float CoastingDragPer60HzTick = 0.985f;
    private const float RamSpeed = 10f;
    private const float RamRange = 1.6f;
    private const int RamCooldownTicks = 30;
    private const float ClackInterval = 0.18f;

    private static readonly int[] _ramHitTick = new int[Main.maxNPCs];
    private static float _clackTimer;

    public static bool IsRiding { get; private set; }
    public static float SpeedX { get; private set; }
    // Radians: + when rising toward +X, - when descending toward +X.
    public static float SlopePitch { get; private set; }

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
        PlaySound(SoundID.Item52, player.Position);
        return true;
    }

    public static void Dismount(Player3D player, bool jumpOff)
    {
        IsRiding = false;
        SlopePitch = 0f;
        _clackTimer = 0f;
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

    public static bool Update(float dt, Player local, Player3D player, float accelInput, bool jump, bool toggleMount)
    {
        if (player == null)
            return false;

        if (toggleMount)
        {
            if (IsRiding)
            {
                Dismount(player, jumpOff: false);
                return false;
            }
            return TryMountNear(player, Eye(player), Look(player));
        }

        if (!IsRiding)
            return false;

        if (jump)
        {
            Dismount(player, jumpOff: true);
            return false;
        }

        dt = Math.Clamp(dt, 0f, 0.05f);
        if (dt <= 0f)
            return true;

        accelInput = Math.Clamp(accelInput, -1f, 1f);
        SpeedX += accelInput * Accel * dt;
        SpeedX += -MathF.Sin(SlopePitch) * SlopeGravity * dt;
        if (MathF.Abs(accelInput) < 0.01f)
            SpeedX *= MathF.Pow(CoastingDragPer60HzTick, dt * 60f);
        SpeedX = Math.Clamp(SpeedX, -MaxSpeed, MaxSpeed);

        float nextX = player.Position.X + SpeedX * dt;
        int ntx = (int)MathF.Floor(nextX);
        int currentTx = (int)MathF.Floor(player.Position.X);
        int currentTy = TileFromY(player.Position.Y);
        if (!HasTrackAt(currentTx, currentTy) && HasTrackAt(currentTx, currentTy + 1))
            currentTy++; // the high end of a ramp rises into the row above

        // Prefer the diagonal connected to the current tile, then flat,
        // then the other diagonal. Within the same tile, stay on its row.
        int[] order;
        if (ntx == currentTx || SpeedX == 0f)
        {
            order = new[] { currentTy, currentTy - 1, currentTy + 1 };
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
            // Solid wall blocking head/body above the next rail tile.
            if (World3D.IsSolid(ntx, foundTy - 1, World3D.Home(ntx, foundTy))
                || World3D.IsSolid(ntx, foundTy - 2, World3D.Home(ntx, foundTy)))
            {
                SpeedX = -SpeedX * 0.4f;
                player.Velocity = new Vector3(SpeedX, MathF.Sin(SlopePitch) * SpeedX, 0f);
                player.OnGround = true;
                PlaySound(SoundID.Dig, player.Position);
                return true;
            }

            float fracX = nextX - ntx;
            if (!TryGetRail(ntx, foundTy, fracX, out float railY, out float newSlope))
            {
                // Race: tile changed under us; treat as track end below.
                foundTy = -1;
            }
            else
            {
                player.Position = new Vector3(nextX, railY, RailZ(ntx, foundTy, fracX));
                SlopePitch = MathHelper.Lerp(SlopePitch, newSlope, Math.Clamp(dt * 12f, 0f, 1f));
                player.Velocity = new Vector3(SpeedX, MathF.Sin(SlopePitch) * SpeedX, 0f);
                player.OnGround = true;

                if (SpeedX > 0.5f)
                    TurnFacingToward(player, -MathF.PI * 0.5f, dt);
                else if (SpeedX < -0.5f)
                    TurnFacingToward(player, MathF.PI * 0.5f, dt);

                if (MathF.Abs(SpeedX) > RamSpeed)
                    RamEnemies(local, player);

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
            return true;
        }

        float launchX = SpeedX;
        float launchY = MathF.Max(6f, MathF.Sin(SlopePitch) * MathF.Abs(launchX) + 5f);
        Dismount(player, jumpOff: false);
        player.Velocity = new Vector3(launchX, launchY, 0f);
        player.OnGround = false;
        return false;
    }

    private static void RamEnemies(Player local, Player3D player)
    {
        if (Main.npc == null)
            return;
        float speed = MathF.Abs(SpeedX);
        int damage = (int)Math.Round(20f + (speed - RamSpeed) / (MaxSpeed - RamSpeed) * 25f);
        damage = Math.Clamp(damage, 20, 45);
        float knock = Math.Clamp(speed * 0.4f, 4f, 12f);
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
            try
            {
                if (local != null)
                    local.ApplyDamageToNPC(npc, damage, knock, sign, Main.rand.Next(100) < 5);
                else
                    npc.SimpleStrikeNPC(damage, sign, false, knock);
            }
            catch
            {
                npc.SimpleStrikeNPC(damage, sign, false, knock);
            }
            Enemy3D.ApplyKnockback(npc, new Vector3(SpeedX * 0.5f, 2.5f, 0f));
            PlaySound(SoundID.Item52, player.Position);
        }
    }

    public static void Reset()
    {
        IsRiding = false;
        SpeedX = 0f;
        SlopePitch = 0f;
        _clackTimer = 0f;
        Array.Clear(_ramHitTick, 0, _ramHitTick.Length);
    }
}
