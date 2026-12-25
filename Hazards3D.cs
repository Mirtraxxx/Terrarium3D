using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace Terrarium3D;

// Routes vanilla player environmental hazards, liquid collisions, drowning,
// pressure plates, and cobwebs through the 3D world at the player's real depth.
public sealed class Hazards3D : ModSystem
{
    private const float TouchMargin = 0.035f; // ~0.56 px, matches vanilla HurtTiles +/-0.5 px + Skin
    private const float SuffocateInset = 0.125f; // 2 px inset, matches vanilla Suffocate

    private static bool _installed;
    private static bool _inLocalUpdate;
    private static Player _localPlayer;
    private static int _lastHurtZ = -1;
    private static Vector3 _prevSwitchPos;
    private static bool _hasPrevSwitchPos;
    private static Player _breathHandledPlayer;

    public override void Load() => InstallHooks();

    public override void OnWorldLoad() => Reset();

    public override void OnWorldUnload() => Reset();

    internal static void Reset()
    {
        _inLocalUpdate = false;
        _localPlayer = null;
        _lastHurtZ = -1;
        _hasPrevSwitchPos = false;
        _breathHandledPlayer = null;
    }

    internal static bool ConsumeVanillaBreathHandled(Player local, Player3D body)
    {
        if (_breathHandledPlayer != null && _breathHandledPlayer == local && body == TerrariumSystem.Player)
        {
            _breathHandledPlayer = null;
            return true;
        }
        return false;
    }

    private static bool IsLocal3D(Player self)
        => TerrariumSystem.Active3D && !Main.gameMenu && Main.netMode == NetmodeID.SinglePlayer
            && self != null && self.whoAmI == Main.myPlayer;

    internal static void InstallHooks()
    {
        if (_installed)
            return;
        _installed = true;

        On_Player.Update += (orig, self, i) =>
        {
            if (!IsLocal3D(self))
            {
                orig(self, i);
                return;
            }
            _inLocalUpdate = true;
            _localPlayer = self;
            _lastHurtZ = -1;
            try
            {
                orig(self, i);
                PostLocalUpdate(self);
            }
            finally
            {
                _inLocalUpdate = false;
                _localPlayer = null;
            }
        };

        // Prevent vanilla's 2D TouchedTiles (HomeZ) from leaking into GetHurtTile().
        On_Player.UpdateTouchingTiles += (orig, self) =>
        {
            if (_inLocalUpdate && self == _localPlayer)
            {
                self.TouchedTiles.Clear();
                return;
            }
            orig(self);
        };

        On_Collision.HurtTiles += (orig, position, width, height, player) =>
        {
            if (_inLocalUpdate && player == _localPlayer)
                return HurtTiles3D(TerrariumSystem.Player, player, height);
            return orig(position, width, height, player);
        };

        On_Player.ApplyTouchDamage += (orig, self, tileId, x, y) =>
        {
            if (_inLocalUpdate && self == _localPlayer && _lastHurtZ >= 0 && _lastHurtZ != World3D.HomeZ
                && tileId >= 0 && tileId < TileID.Sets.TouchDamageDestroyTile.Length
                && TileID.Sets.TouchDamageDestroyTile[tileId])
            {
                ApplyTouchDamageOffHome(self, tileId, x, y, _lastHurtZ);
                return;
            }
            orig(self, tileId, x, y);
        };

        On_Collision.LavaCollision += (orig, position, width, height) =>
        {
            if (_inLocalUpdate)
                return LavaCollision3D(TerrariumSystem.Player, _localPlayer, height);
            return orig(position, width, height);
        };

        On_Collision.WetCollision += (orig, position, width, height) =>
        {
            if (_inLocalUpdate)
                return WetCollision3D(TerrariumSystem.Player);
            return orig(position, width, height);
        };

        On_Collision.DrownCollision += (orig, position, width, height, gravDir, includeSlopes) =>
        {
            if (_inLocalUpdate)
            {
                _breathHandledPlayer = _localPlayer;
                return DrownCollision3D(TerrariumSystem.Player, _localPlayer);
            }
            return orig(position, width, height, gravDir, includeSlopes);
        };

        On_Collision.SwitchTiles_Entity_Vector2_int_int_Vector2_int += (orig, entity, position, width, height, oldPosition, objType) =>
        {
            if (_inLocalUpdate && objType == 1 && entity == _localPlayer)
                return SwitchTiles3D(TerrariumSystem.Player, _localPlayer);
            return orig(entity, position, width, height, oldPosition, objType);
        };

        On_Collision.StickyTiles += (orig, position, velocity, width, height) =>
        {
            if (_inLocalUpdate)
                return StickyTiles3D(TerrariumSystem.Player);
            return orig(position, velocity, width, height);
        };
    }

    private static void PostLocalUpdate(Player self)
    {
        Player3D body = TerrariumSystem.Player;

        // Vanilla Player.Update checks Main.tile[x, y].shimmer() directly for BuffID.Shimmer,
        // so off-HomeZ shimmer needs the 3D head check here.
        if (self.shimmerWet && !self.shimmerImmune && !self.shimmerUnstuckHelper.ShouldUnstuck
            && self.position.Y / 16f < Main.UnderworldLayer)
        {
            Vector3 head = body.Position + new Vector3(0f, Player3D.Height - 0.1f, 0f);
            int hx = (int)MathF.Floor(head.X);
            int hy = (int)MathF.Floor(-head.Y);
            int hz = (int)MathF.Floor(head.Z);
            if (Liquid3D.TryGetFill(hx, hy, hz, out int lt, out _) && lt == LiquidID.Shimmer)
                self.AddBuff(BuffID.Shimmer, 60);
        }

        // Keep/clear Shimmer phasing based on 3D solidity instead of HomeZ WorldGen.SolidTile3.
        if (self.shimmering && !self.shimmerWet)
        {
            bool inSolid3D = OverlapsAnySolid3D(body);
            if (inSolid3D)
                self.AddBuff(BuffID.Shimmer, 6);
            else
            {
                int idx = self.FindBuffIndex(BuffID.Shimmer);
                if (idx >= 0)
                    self.DelBuff(idx);
                self.shimmering = false;
            }
        }

        _prevSwitchPos = body.Position;
        _hasPrevSwitchPos = true;
    }

    private static bool OverlapsAnySolid3D(Player3D body)
    {
        Vector3 p = body.Position;
        const float eps = 0.002f;
        int x0 = (int)MathF.Floor(p.X - Player3D.HalfWidth);
        int x1 = (int)MathF.Floor(p.X + Player3D.HalfWidth - eps);
        int y0 = (int)MathF.Floor(p.Y);
        int y1 = (int)MathF.Floor(p.Y + Player3D.Height - eps);
        int z0 = (int)MathF.Floor(p.Z - Player3D.HalfWidth);
        int z1 = (int)MathF.Floor(p.Z + Player3D.HalfWidth - eps);
        for (int ix = x0; ix <= x1; ix++)
        for (int iy = y0; iy <= y1; iy++)
        for (int iz = z0; iz <= z1; iz++)
            if (World3D.IsSolid(ix, -iy - 1, iz))
                return true;
        return false;
    }

    // Returns the tile occupying voxel (ix, ty, iz) for touch hazards (solid blocks,
    // placed prop overrides, or vanilla non-solid props at their 3D prop Z).
    private static bool TryGetVoxelTile(int ix, int ty, int iz, out ushort tileType)
    {
        tileType = 0;
        if (!World3D.InBounds(ix, ty, iz))
            return false;
        if (World3D.TryGetOverride(ix, ty, iz, out tileType))
            return true;
        if (World3D.TryGetTileType(ix, ty, iz, out tileType))
            return true;
        Tile t = Main.tile[ix, ty];
        if (!t.HasTile || t.IsActuated)
            return false;
        ushort type = t.TileType;
        if (type < Main.tileSolid.Length && type < Main.tileSolidTop.Length
            && Main.tileSolid[type] && !Main.tileSolidTop[type])
            return false; // solid HomeZ tiles are already owned by TryGetTileType above
        if ((int)MathF.Floor(World3D.GetPropZ(ix, ty, type)) == iz)
        {
            tileType = type;
            return true;
        }
        return false;
    }

    private static Collision.HurtTile HurtTiles3D(Player3D body, Player player, int heightPx)
    {
        Vector3 p = body.Position;
        float bodyH = MathF.Min(Player3D.Height, heightPx / 16f);
        float minX = p.X - Player3D.HalfWidth;
        float maxX = p.X + Player3D.HalfWidth;
        float minY = p.Y;
        float maxY = p.Y + bodyH;
        float minZ = p.Z - Player3D.HalfWidth;
        float maxZ = p.Z + Player3D.HalfWidth;

        int x0 = (int)MathF.Floor(minX - TouchMargin);
        int x1 = (int)MathF.Floor(maxX + TouchMargin);
        int y0 = (int)MathF.Floor(minY - TouchMargin);
        int y1 = (int)MathF.Floor(maxY + TouchMargin);
        int z0 = (int)MathF.Floor(minZ - TouchMargin);
        int z1 = (int)MathF.Floor(maxZ + TouchMargin);

        for (int ix = x0; ix <= x1; ix++)
        for (int iy = y0; iy <= y1; iy++)
        for (int iz = z0; iz <= z1; iz++)
        {
            int ty = -iy - 1;
            if (!TryGetVoxelTile(ix, ty, iz, out ushort type))
                continue;
            if (!Collision.CanTileHurt(type, ix, ty, player))
                continue;

            bool suffocate = type < TileID.Sets.Suffocate.Length && TileID.Sets.Suffocate[type];
            float vx0 = ix, vx1 = ix + 1f;
            float vy0 = iy, vy1 = iy + 1f;
            float vz0 = iz, vz1 = iz + 1f;

            if (suffocate)
            {
                if (maxX - SuffocateInset < vx0 || minX + SuffocateInset > vx1
                    || maxY - SuffocateInset < vy0 || minY + SuffocateInset > vy1
                    || maxZ - SuffocateInset < vz0 || minZ + SuffocateInset > vz1)
                    continue;
            }
            else
            {
                if (maxX + TouchMargin < vx0 || minX - TouchMargin > vx1
                    || maxY + TouchMargin < vy0 || minY - TouchMargin > vy1
                    || maxZ + TouchMargin < vz0 || minZ - TouchMargin > vz1)
                    continue;
            }

            _lastHurtZ = iz;
            return new Collision.HurtTile { type = type, x = ix, y = ty };
        }

        return new Collision.HurtTile { type = -1 };
    }

    // Mirrors vanilla Player.ApplyTouchDamage, destroying the off-HomeZ override
    // instead of calling WorldGen.KillTile on HomeZ.
    private static void ApplyTouchDamageOffHome(Player self, int tileId, int x, int y, int z)
    {
        if (TileID.Sets.TouchDamageHot[tileId])
            self.AddBuff(BuffID.Burning, 20);
        if (TileID.Sets.Suffocate[tileId])
        {
            if (self.suffocateDelay < 5)
                self.suffocateDelay++;
            else
                self.AddBuff(BuffID.Suffocation, 1);
        }
        else
            self.suffocateDelay = 0;
        if (TileID.Sets.TouchDamageBleeding[tileId])
            self.AddBuff(BuffID.Bleeding, Main.rand.Next(240, 600));
        int dmg = TileID.Sets.TouchDamageImmediate[tileId];
        if (dmg > 0)
        {
            dmg = Main.DamageVar(dmg, -self.luck);
            self.Hurt(PlayerDeathReason.ByOther(3), dmg, 0, pvp: false, quiet: false, cooldownCounter: 0);
        }
        World3D.MineOverrideProp(x, y, z);
    }

    private static bool LavaCollision3D(Player3D body, Player player, int heightPx)
    {
        Vector3 p = body.Position;
        // Vanilla reduces height by 6 px when waterWalk is active so standing on lava doesn't burn.
        float lift = player != null ? MathF.Max(0f, (player.height - heightPx) / 16f) : 0f;
        const float r = Player3D.HalfWidth - 0.001f;
        float minY = p.Y + lift;
        float maxY = p.Y + Player3D.Height;

        int x0 = (int)MathF.Floor(p.X - r);
        int x1 = (int)MathF.Floor(p.X + r);
        int z0 = (int)MathF.Floor(p.Z - r);
        int z1 = (int)MathF.Floor(p.Z + r);
        int tyBot = (int)MathF.Floor(-minY - 0.001f);
        int tyTop = (int)MathF.Floor(-maxY + 0.001f);

        for (int ty = tyBot; ty >= tyTop; ty--)
        for (int ix = x0; ix <= x1; ix++)
        for (int iz = z0; iz <= z1; iz++)
        {
            if (!Liquid3D.TryGetFill(ix, ty, iz, out int type, out float fill) || type != LiquidID.Lava)
                continue;
            float liqBot = -ty - 1f;
            float liqTop = liqBot + fill;
            if (minY < liqTop && maxY > liqBot)
                return true;
        }
        return false;
    }

    private static bool WetCollision3D(Player3D body)
    {
        Collision.honey = false;
        Collision.shimmer = false;

        Vector3 p = body.Position;
        const float r = Player3D.HalfWidth - 0.001f;
        // Matches vanilla WetCollision's central half-height box (waist/torso).
        float minY = p.Y + Player3D.Height * 0.25f;
        float maxY = p.Y + Player3D.Height * 0.75f;

        int x0 = (int)MathF.Floor(p.X - r);
        int x1 = (int)MathF.Floor(p.X + r);
        int z0 = (int)MathF.Floor(p.Z - r);
        int z1 = (int)MathF.Floor(p.Z + r);
        int tyBot = (int)MathF.Floor(-minY - 0.001f);
        int tyTop = (int)MathF.Floor(-maxY + 0.001f);

        for (int ty = tyBot; ty >= tyTop; ty--)
        for (int ix = x0; ix <= x1; ix++)
        for (int iz = z0; iz <= z1; iz++)
        {
            if (!Liquid3D.TryGetFill(ix, ty, iz, out int type, out float fill))
                continue;
            float liqBot = -ty - 1f;
            float liqTop = liqBot + fill;
            if (minY < liqTop && maxY > liqBot)
            {
                if (type == LiquidID.Honey)
                    Collision.honey = true;
                else if (type == LiquidID.Shimmer)
                    Collision.shimmer = true;
                return true;
            }
        }
        return false;
    }

    private static bool DrownCollision3D(Player3D body, Player player)
    {
        bool submerged = Liquid3D.IsHeadSubmerged(body, out int headType)
            && headType != LiquidID.Lava && headType != LiquidID.Shimmer;
        if (!submerged)
            return false;

        // Breathing Reed checks 2.75 tiles above the head in 3D instead of HomeZ.
        if (player != null && player.HeldItem?.type == ItemID.BreathingReed && player.itemAnimation == 0)
        {
            Vector3 tip = body.Position + new Vector3(0f, Player3D.EyeHeight + 2.75f, 0f);
            int tx = (int)MathF.Floor(tip.X);
            int ty = (int)MathF.Floor(-tip.Y);
            int tz = (int)MathF.Floor(tip.Z);
            if (!World3D.IsSolid(tx, ty, tz)
                && (!Liquid3D.TryGetFill(tx, ty, tz, out _, out float fill) || fill < 0.5f))
                return false;
        }
        return true;
    }

    private static bool SwitchTiles3D(Player3D body, Player player)
    {
        Vector3 p = body.Position;
        const float r = Player3D.HalfWidth;
        float minX = p.X - r, maxX = p.X + r;
        float minY = p.Y, maxY = p.Y + Player3D.Height;
        float minZ = p.Z - r, maxZ = p.Z + r;

        int x0 = (int)MathF.Floor(minX);
        int x1 = (int)MathF.Floor(maxX);
        int y0 = (int)MathF.Floor(minY);
        int y1 = (int)MathF.Floor(maxY);
        int z0 = (int)MathF.Floor(minZ);
        int z1 = (int)MathF.Floor(maxZ);

        for (int ix = x0; ix <= x1; ix++)
        for (int iy = y0; iy <= y1; iy++)
        for (int iz = z0; iz <= z1; iz++)
        {
            int ty = -iy - 1;
            if (!World3D.InBounds(ix, ty, iz))
                continue;

            int type = -1;
            int plateKind = 0;
            bool isHome = false;
            if (World3D.TryGetOverride(ix, ty, iz, out ushort ov))
            {
                type = ov;
                isHome = iz == World3D.HomeZ && Main.tile[ix, ty].HasTile && Main.tile[ix, ty].TileType == ov;
                if (isHome)
                    plateKind = Main.tile[ix, ty].TileFrameY / 18;
            }
            else
            {
                Tile t = Main.tile[ix, ty];
                if (t.HasTile && !t.IsActuated && (int)MathF.Floor(World3D.GetPropZ(ix, ty, t.TileType)) == iz)
                {
                    type = t.TileType;
                    plateKind = t.TileFrameY / 18;
                    isHome = true;
                }
            }
            if (type < 0 || type >= TileID.Sets.PressurePlate.Length)
                continue;

            int ppSet = TileID.Sets.PressurePlate[type];
            if ((ppSet == -1 || ppSet == -3 || ppSet == -4) && type != TileID.LandMine && type != TileID.GeyserTrap)
                continue;

            // Plate sits on the bottom 4 px (0.25 tiles) of the voxel.
            float plateBot = iy;
            float plateTop = iy + 0.2506f;
            if (!(maxX > ix && minX < ix + 1f && maxY > plateBot && minY < plateTop && maxZ > iz && minZ < iz + 1f))
                continue;

            if (type == TileID.LandMine)
            {
                if (isHome)
                    WorldGen.ExplodeMine(ix, ty, fromWiring: false);
                else
                {
                    World3D.MineOverrideProp(ix, ty, iz);
                    WorldGen.ExplodeMine(ix, ty, fromWiring: false);
                }
                return true;
            }

            // Edge-trigger: skip if the player was already overlapping this plate on the previous tick.
            if (_hasPrevSwitchPos)
            {
                Vector3 op = _prevSwitchPos;
                if (op.X + r > ix && op.X - r < ix + 1f
                    && op.Y + Player3D.Height > plateBot && op.Y < iy + 1.001f
                    && op.Z + r > iz && op.Z - r < iz + 1f)
                    continue;
            }

            if (type == TileID.GeyserTrap)
            {
                Wiring.HitSwitch(ix, ty);
                continue;
            }

            if (ppSet >= 0)
                plateKind = ppSet;
            if (plateKind == 5) // enemy-only pressure plate
                continue;

            Wiring.HitSwitch(ix, ty);
            if (plateKind == 7)
            {
                if (isHome)
                    WorldGen.KillTile(ix, ty);
                else
                    World3D.MineOverrideProp(ix, ty, iz);
            }
            return true;
        }
        return false;
    }

    private static Vector2 StickyTiles3D(Player3D body)
    {
        Vector3 p = body.Position;
        const float r = Player3D.HalfWidth - 0.001f;
        int x0 = (int)MathF.Floor(p.X - r);
        int x1 = (int)MathF.Floor(p.X + r);
        int y0 = (int)MathF.Floor(p.Y);
        int y1 = (int)MathF.Floor(p.Y + Player3D.Height - 0.001f);
        int z0 = (int)MathF.Floor(p.Z - r);
        int z1 = (int)MathF.Floor(p.Z + r);

        for (int ix = x0; ix <= x1; ix++)
        for (int iy = y0; iy <= y1; iy++)
        for (int iz = z0; iz <= z1; iz++)
        {
            int ty = -iy - 1;
            if (!TryGetVoxelTile(ix, ty, iz, out ushort type))
                continue;
            if (type is TileID.Cobweb or TileID.HoneyBlock)
                return new Vector2(ix, ty);
        }
        return new Vector2(-1f, -1f);
    }
}
