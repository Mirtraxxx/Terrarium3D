using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace Terrarium3D;

// Vanilla teleports move only the hidden 2D player, which every tick is put back where the 3D
// one stands: bring the 3D one along. Mirrors and recall potions go through Spawn; teleporters,
// pylons, conches, potions and portals go through Teleport; Rod of Discord and Rod of Harmony
// aim along the 3D crosshair and run vanilla's own teleport, temple and Chaos State logic.
public sealed class Teleport3D : ModSystem
{
    private static bool _hooksInstalled;
    private static Vector3? _rodTarget;
    private static float? _returnOriginZ;
    private static float? _returnHomeZ;

    public static float GetReturnHomeZ(Vector2 homeBottom)
        => _returnHomeZ ?? World3D.HomeZAt(homeBottom);

    public override void Load()
    {
        if (_hooksInstalled)
            return;
        _hooksInstalled = true;

        On_Player.Spawn += (orig, self, context) =>
        {
            orig(self, context);
            Arrive(self);
        };
        On_Player.DoPotionOfReturnTeleportationAndSetTheComebackPoint += (orig, self) =>
        {
            bool capture = TerrariumSystem.Active3D && !Main.gameMenu
                && self.whoAmI == Main.myPlayer && !self.dead;
            float originZ = TerrariumSystem.Player.Position.Z;
            orig(self);
            if (capture && self.PotionOfReturnHomePosition.HasValue)
            {
                _returnOriginZ = originZ;
                _returnHomeZ = TerrariumSystem.Player.Position.Z;
            }
        };
        On_Player.Teleport += (orig, self, to, style, extra) =>
        {
            orig(self, to, style, extra);
            if (style == TeleportationStyleID.RodOfDiscord)
            {
                if (_rodTarget is { } feet && TerrariumSystem.Active3D && !Main.gameMenu
                    && self.whoAmI == Main.myPlayer && !self.dead)
                {
                    TerrariumSystem.Player.TeleportTo(feet);
                    TerrariumSystem.Player.SyncToTerraria(self);
                    Minecart3D.Reset();
                }
                return;
            }
            if (style == TeleportationStyleID.PotionOfReturn)
            {
                Arrive(self);
                if (_returnOriginZ is { } oz && TerrariumSystem.Active3D && !Main.gameMenu
                    && self.whoAmI == Main.myPlayer && !self.dead)
                {
                    Vector3 p = TerrariumSystem.Player.Position;
                    TerrariumSystem.Player.TeleportTo(new Vector3(p.X, p.Y, oz));
                    TerrariumSystem.Player.SyncToTerraria(self);
                }
                _returnOriginZ = null;
                _returnHomeZ = null;
                return;
            }
            Arrive(self);
        };
        On_Collision.SolidCollision_Vector2_int_int += (orig, position, width, height) =>
        {
            if (_rodTarget is { } feet)
                return TerrariumSystem.Player.OverlapsSolidAt(feet);
            return orig(position, width, height);
        };
        On_Player.ItemCheck_UseTeleportRod += UseTeleportRod3D;
    }

    public override void Unload()
    {
        _hooksInstalled = false;
        _rodTarget = null;
        _returnOriginZ = null;
        _returnHomeZ = null;
    }

    private static void UseTeleportRod3D(On_Player.orig_ItemCheck_UseTeleportRod orig, Player self, Item sItem)
    {
        if (!TerrariumSystem.Active3D || Main.gameMenu || self.whoAmI != Main.myPlayer
            || (sItem.type != ItemID.RodofDiscord && sItem.type != ItemID.RodOfHarmony)
            || self.itemAnimation <= 0 || !self.ItemTimeIsZero)
        {
            orig(self, sItem);
            return;
        }

        TerrariumSystem.GetAimRay(out Vector3 eye, out Vector3 dir, out _);
        if (dir.LengthSquared() < 1e-6f)
            return;
        dir = Vector3.Normalize(dir);

        // Vanilla LimitPointToPlayerReachableArea: 960 px (60 tiles) horizontal, 600 px (37.5 tiles) vertical.
        float horiz = MathF.Sqrt(dir.X * dir.X + dir.Z * dir.Z);
        float vert = MathF.Abs(dir.Y);
        float maxDist = MathF.Min(
            horiz > 1e-5f ? 59.5f / horiz : float.PositiveInfinity,
            vert > 1e-5f ? 37f / vert : float.PositiveInfinity);

        Vector3 targetFeet = ResolveRodTarget(eye, dir, maxDist);

        int savedMouseX = Main.mouseX;
        int savedMouseY = Main.mouseY;
        _rodTarget = targetFeet;
        try
        {
            // Point vanilla's cursor math at targetFeet so vanilla runs bounds, temple,
            // CanBeTeleportedTo, Teleport VFX/sound, and Chaos State damage unchanged.
            Main.mouseX = (int)MathF.Round(targetFeet.X * 16f - Main.screenPosition.X);
            if (self.gravDir == 1f)
                Main.mouseY = (int)MathF.Round(-targetFeet.Y * 16f - Main.screenPosition.Y);
            else
                Main.mouseY = (int)MathF.Round(Main.screenPosition.Y + Main.screenHeight - (-targetFeet.Y * 16f - self.height));

            orig(self, sItem);
        }
        finally
        {
            _rodTarget = null;
            Main.mouseX = savedMouseX;
            Main.mouseY = savedMouseY;
        }
    }

    private static Vector3 ResolveRodTarget(Vector3 eye, Vector3 dir, float maxDist)
    {
        Player3D body = TerrariumSystem.Player;
        if (!Raycast3D.Cast(eye, dir, maxDist, out Raycast3D.HitResult hit))
        {
            Vector3 air = eye + dir * maxDist;
            return new Vector3(air.X, air.Y - Player3D.EyeHeight, air.Z);
        }

        Vector3 hitPoint = eye + dir * hit.Distance;
        Vector3 candidate;
        if (hit.NormalY > 0)
            candidate = new Vector3(hitPoint.X, -hit.Ty + 0.01f, hitPoint.Z);
        else if (hit.NormalY < 0)
            candidate = new Vector3(hitPoint.X, -(hit.Ty + 1) - Player3D.Height - 0.02f, hitPoint.Z);
        else
            candidate = hitPoint + new Vector3(hit.NormalX, 0f, hit.NormalZ) * (Player3D.HalfWidth + 0.05f);

        if (!body.OverlapsSolidAt(candidate))
            return candidate;

        // If the crosshair hit near a wall edge, center within the open adjacent voxel.
        Vector3 centered = new(hit.PlaceTx + 0.5f, candidate.Y, hit.PlaceZ + 0.5f);
        if (!body.OverlapsSolidAt(centered))
            return centered;

        // Return the blocked candidate so vanilla's SolidCollision check rejects the teleport cleanly.
        return candidate;
    }

    private static void Arrive(Player self)
    {
        if (!TerrariumSystem.Active3D || Main.gameMenu || self.whoAmI != Main.myPlayer || self.dead)
            return;
        Player3D body = TerrariumSystem.Player;
        (float yaw, float facing, float pitch) = (body.Yaw, body.FacingYaw, body.Pitch);
        body.SyncFromTerraria(self);
        (body.Yaw, body.FacingYaw, body.Pitch) = (yaw, facing, pitch);
        Minecart3D.Reset();
    }
}
