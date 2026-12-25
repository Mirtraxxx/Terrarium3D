using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Audio;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;
using Terraria.ObjectData;
using Terraria.WorldBuilding;

namespace Terrarium3D;

// Routes vanilla player environmental hazards, liquid collisions, drowning,
// pressure plates, and cobwebs through the 3D world at the player's real depth.
public sealed class Hazards3D : ModSystem
{
    private const float TouchMargin = 0.035f; // ~0.56 px, matches vanilla HurtTiles +/-0.5 px + Skin
    private const float SuffocateInset = 0.125f; // 2 px inset, matches vanilla Suffocate
    internal const float BuffReachZ = 28f; // depth radius for 3D area buffs (covers arenas, blocks 40-layer leaks)
    private const long TyStride = 256L;
    private const long TxStride = 65536L * 256L;

    private static readonly Dictionary<long, ushort> WorldOverrides =
        (Dictionary<long, ushort>)typeof(World3D).GetField("Overrides", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
    private static readonly Dictionary<(int Tx, int Ty, int Z), int> PlacedItems =
        (Dictionary<(int Tx, int Ty, int Z), int>)typeof(Placing3D).GetField("PlacedItems", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
    private static Dictionary<int, int> _itemToBanner;

    private static readonly Action<Player> UseDiggerCart = typeof(Player)
        .GetMethod("TryUsingDiggerCart", BindingFlags.Instance | BindingFlags.NonPublic).CreateDelegate<Action<Player>>();

    private static bool _installed;
    private static bool _inLocalUpdate;
    private static Player _localPlayer;
    private static int _lastHurtZ = -1;
    private static Vector3 _prevSwitchPos;
    private static bool _hasPrevSwitchPos;
    private static Player _breathHandledPlayer;
    private static Vector2 _savedRealVel;

    // The web or honey block holding the player since the last vanilla update, -1 when free.
    internal static int Sticky { get; private set; } = -1;

    public override void Load() => InstallHooks();

    public override void Unload()
    {
        _installed = false;
        Reset();
    }

    public override void ClearWorld() => Reset();
    public override void OnWorldLoad() => ClearRuntimeState();
    public override void OnWorldUnload() => Reset();

    public override void SaveWorldData(TagCompound tag)
    {
        if (UnlitOffHomeProps.Count == 0)
            return;
        var data = new int[UnlitOffHomeProps.Count * 3];
        int idx = 0;
        foreach (var (tx, ty, z) in UnlitOffHomeProps)
        {
            if (!World3D.TryGetOverride(tx, ty, z, out ushort type) || !IsToggleableBuffProp(type))
                continue;
            data[idx++] = tx;
            data[idx++] = ty;
            data[idx++] = z;
        }
        if (idx > 0)
        {
            if (idx != data.Length)
                Array.Resize(ref data, idx);
            tag["unlitBuffProps"] = data;
        }
    }

    public override void LoadWorldData(TagCompound tag)
    {
        UnlitOffHomeProps.Clear();
        int[] data = tag.GetIntArray("unlitBuffProps");
        for (int i = 0; i + 2 < data.Length; i += 3)
            UnlitOffHomeProps.Add((data[i], data[i + 1], data[i + 2]));
    }

    private static void ClearRuntimeState()
    {
        _inLocalUpdate = false;
        _localPlayer = null;
        _lastHurtZ = -1;
        _hasPrevSwitchPos = false;
        _breathHandledPlayer = null;
        Sticky = -1;
        _buffVersion = -1;
        AreaBuffVfx3D.InvalidateCache();
    }

    internal static void Reset()
    {
        ClearRuntimeState();
        UnlitOffHomeProps.Clear();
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
            _lastHurtZ = Sticky = -1;
            Vector2 savedPos = self.position;
            Vector2 savedVel = self.velocity;
            Vector3 bodyPosBefore = TerrariumSystem.Player.Position;
            _savedRealVel = savedVel;
            self.gravDir = 1f;
            self.fallStart = self.fallStart2 = (int)(self.position.Y / 16f);
            try
            {
                orig(self, i);
                // Prevent vanilla from moving the player a second time while preserving teleports.
                if (Vector3.DistanceSquared(TerrariumSystem.Player.Position, bodyPosBefore) < 1e-4f)
                    self.position = savedPos;
                self.velocity = self.dead ? Vector2.Zero : savedVel;
                self.gravDir = 1f;
                self.fallStart = self.fallStart2 = (int)(self.position.Y / 16f);
                PostLocalUpdate(self);
            }
            finally
            {
                _inLocalUpdate = false;
                _localPlayer = null;
            }
        };

        // Vanilla runs stealth, Shiny Stone, life/mana regen and run-speed stats BEFORE
        // HorizontalMovement using the real synced velocity. Once movement begins, zero
        // velocity and skip vanilla's 2D physics/collision/floor dust so Player3D stays
        // the sole mover without bogus 2D dust or double wing-air scaling.
        On_Player.WingAirLogicTweaks += (orig, self) =>
        {
            if (_inLocalUpdate && self == _localPlayer)
                return;
            orig(self);
        };

        On_Player.HorizontalMovement += (orig, self) =>
        {
            if (_inLocalUpdate && self == _localPlayer)
            {
                self.velocity = Vector2.Zero;
                // Keep vanilla from flipping gravDir=-1 on W (controlUp) while 3D stays upright.
                self.gravControl = false;
                self.gravControl2 = false;
                self.forcedGravity = 0;
                self.gravDir = 1f;
                if (Minecart3D.IsRiding)
                    UseDiggerCart(self); // the one part of it that is not movement
                return;
            }
            orig(self);
        };

        On_Player.JumpMovement += (orig, self) =>
        {
            if (_inLocalUpdate && self == _localPlayer)
                return;
            orig(self);
        };

        On_Player.DashMovement += (orig, self) =>
        {
            if (_inLocalUpdate && self == _localPlayer)
                return;
            orig(self);
        };

        On_Player.WallslideMovement += (orig, self) =>
        {
            if (_inLocalUpdate && self == _localPlayer)
                return;
            orig(self);
        };

        On_Player.DryCollision += (orig, self, fallThrough, ignorePlats) =>
        {
            if (_inLocalUpdate && self == _localPlayer)
                return;
            orig(self, fallThrough, ignorePlats);
        };

        On_Player.WaterCollision += (orig, self, fallThrough, ignorePlats) =>
        {
            if (_inLocalUpdate && self == _localPlayer)
                return;
            orig(self, fallThrough, ignorePlats);
        };

        On_Player.HoneyCollision += (orig, self, fallThrough, ignorePlats) =>
        {
            if (_inLocalUpdate && self == _localPlayer)
                return;
            orig(self, fallThrough, ignorePlats);
        };

        On_Player.ShimmerCollision += (orig, self, fallThrough, ignorePlats, noCollision) =>
        {
            if (_inLocalUpdate && self == _localPlayer)
                return;
            orig(self, fallThrough, ignorePlats, noCollision);
        };

        On_Player.FloorVisuals += (orig, self, falling) =>
        {
            if (_inLocalUpdate && self == _localPlayer)
                return;
            orig(self, falling);
        };

        On_Player.PlayerFrame += (orig, self) =>
        {
            if (_inLocalUpdate && self == _localPlayer)
            {
                Vector2 v = self.velocity;
                self.velocity = _savedRealVel;
                try { orig(self); }
                finally { self.velocity = v; }
                return;
            }
            orig(self);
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
            if (_inLocalUpdate && self == _localPlayer && _lastHurtZ >= 0 && _lastHurtZ != World3D.Home(x, y)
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
                return StickyTiles3D(TerrariumSystem.Player, _localPlayer);
            return orig(position, velocity, width, height);
        };

        On_SceneMetrics.ScanAndExportToMain += (orig, self, settings) =>
        {
            orig(self, settings);
            if (TerrariumSystem.Active3D && !Main.gameMenu && Main.netMode == NetmodeID.SinglePlayer
                && settings.BiomeScanCenterPositionInWorld.HasValue)
                ApplyAreaBuffs3D(self, settings.BiomeScanCenterPositionInWorld.Value);
        };

        On_Player.Hurt_HurtInfo_bool += (orig, self, info, quiet) =>
        {
            orig(self, info, quiet);
            if (IsLocal3D(self) && !self.dead && info.Knockback != 0f && info.HitDirection != 0
                && (!self.mount.Active || !self.mount.Cart))
                ApplyKnockback3D(self, info);
        };
    }

    private static void ApplyKnockback3D(Player self, Player.HurtInfo info)
    {
        Player3D body = TerrariumSystem.Player;
        Vector2 dir = Vector2.Zero;
        if (info.DamageSource != null && info.DamageSource.TryGetCausingEntity(out Entity cause))
        {
            if (cause is NPC npc)
            {
                Vector3 enemyPos = Enemy3D.GetWorldCenter(npc);
                dir = new Vector2(body.Position.X - enemyPos.X, body.Position.Z - enemyPos.Z);
            }
            else if (cause is Projectile proj)
            {
                float px = proj.Center.X / 16f;
                float pz = Projectile3D.GetZ(proj);
                dir = new Vector2(body.Position.X - px, body.Position.Z - pz);
            }
        }
        if (dir.LengthSquared() < 1e-4f)
            dir = new Vector2(info.HitDirection, 0f);
        body.ApplyKnockback(dir, info.Knockback);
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
                    || maxZ - SuffocateInset < vz0 || minZ + SuffocateInset > vz1
                    || Ramps3D.StandsOver(p, ix, ty, iz))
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
                isHome = iz == World3D.Home(ix, ty) && Main.tile[ix, ty].HasTile && Main.tile[ix, ty].TileType == ov;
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

    // A cobweb around the body, or a honey block at its side. Player3D slows down in it; vanilla breaks the
    // web, by its map tile, so a web placed on another layer is broken here instead.
    private static Vector2 StickyTiles3D(Player3D body, Player player)
    {
        Vector3 p = body.Position;
        const float r = Player3D.HalfWidth;
        var free = new Vector2(-1f, -1f);
        int y1 = (int)MathF.Floor(p.Y + Player3D.Height - 0.001f);
        for (int ix = (int)MathF.Floor(p.X - r - TouchMargin); ix <= MathF.Floor(p.X + r + TouchMargin); ix++)
        for (int iy = (int)MathF.Floor(p.Y + 0.001f); iy <= y1; iy++)
        for (int iz = (int)MathF.Floor(p.Z - r - TouchMargin); iz <= MathF.Floor(p.Z + r + TouchMargin); iz++)
        {
            int ty = -iy - 1;
            if (!TryGetVoxelTile(ix, ty, iz, out ushort type) || type is not (TileID.Cobweb or TileID.HoneyBlock))
                continue;
            bool inside = p.X + r > ix && p.X - r < ix + 1 && p.Z + r > iz && p.Z - r < iz + 1;
            if (type == TileID.Cobweb && !inside)
                continue;
            Sticky = type;
            Tile tile = Main.tile[ix, ty];
            bool map = tile.HasTile && tile.TileType == type && (int)MathF.Floor(World3D.GetPropZ(ix, ty, type)) == iz;
            if (type == TileID.HoneyBlock)
                return free;
            if (map)
                return new Vector2(ix, ty);
            if (body.Velocity.LengthSquared() > 0.01f && ++player.stickyBreak > Main.rand.Next(20, 100))
            {
                player.stickyBreak = 0;
                World3D.MineOverrideProp(ix, ty, iz);
            }
            return free;
        }
        return free;
    }

    private static readonly List<(int Tx, int Ty, int Z, int Type)> _buffProps = new();
    private static readonly HashSet<(int Tx, int Ty, int Z)> UnlitOffHomeProps = new();
    private static int _buffVersion = -1;

    internal static bool IsBuffPropTile(int type) => GivesAreaBuff(type);

    internal static bool IsToggleableBuffProp(int type) => type is TileID.Campfire or TileID.Fireplace
        or TileID.WaterCandle or TileID.PeaceCandle or TileID.ShadowCandle;

    internal static bool IsOffHomePropLit(int tx, int ty, int z) => !UnlitOffHomeProps.Contains((tx, ty, z));

    internal static void ClearOffHomePropState(int tx, int ty, int z) => UnlitOffHomeProps.Remove((tx, ty, z));

    internal static IReadOnlyList<(int Tx, int Ty, int Z, int Type)> GetCachedBuffProps()
    {
        GatherBuffProps();
        return _buffProps;
    }

    internal static bool ToggleOffHomePropLit(int tx, int ty, int z)
    {
        if (!World3D.TryGetOverride(tx, ty, z, out ushort type) || !IsToggleableBuffProp(type))
            return false;
        var key = (tx, ty, z);
        if (!UnlitOffHomeProps.Remove(key))
            UnlitOffHomeProps.Add(key);
        World3D.NotifyExternalTileEdit(tx, ty);
        try { SoundEngine.PlaySound(SoundID.Mech, new Vector2(tx * 16f, ty * 16f)); } catch { }
        return true;
    }

    internal static bool TryRayHitToggleableOffHome(Vector3 eye, Vector3 dirNorm, float maxDist,
        out int bestTx, out int bestTy, out int bestZ, out float bestT)
    {
        bestTx = bestTy = bestZ = 0;
        bestT = maxDist;
        bool found = false;
        GatherBuffProps();
        for (int i = 0; i < _buffProps.Count; i++)
        {
            var (tx, ty, z, type) = _buffProps[i];
            if (!IsToggleableBuffProp(type))
                continue;
            if (z == World3D.HomeOf(tx, ty) && Main.tile[tx, ty].HasTile && Main.tile[tx, ty].TileType == type)
                continue;
            Vector3 min, max;
            if (type is TileID.Campfire or TileID.Fireplace)
            {
                min = new Vector3(tx - 0.5f, -(ty + 1.2f), z - 0.1f);
                max = new Vector3(tx + 1.5f, -(ty - 0.3f), z + 1.1f);
            }
            else
            {
                min = new Vector3(tx, -(ty + 1), z);
                max = new Vector3(tx + 1, -ty, z + 1);
            }
            if (!Interact3D.RayIntersectsBox(eye, dirNorm, min, max, out float tEnter) || tEnter > bestT)
                continue;
            found = true;
            bestT = tEnter;
            bestTx = tx;
            bestTy = ty;
            bestZ = z;
        }
        return found;
    }

    // Vanilla SceneMetrics scan rectangle in tile coords centered on a world position (px).
    internal static Rectangle GetBuffScanRect(Vector2 scanCenterWorld)
    {
        Point center = scanCenterWorld.ToTileCoordinates();
        return WorldUtils.ClampToWorld(new Rectangle(
            center.X - Main.buffScanAreaWidth / 2,
            center.Y - Main.buffScanAreaHeight / 2,
            Main.buffScanAreaWidth,
            Main.buffScanAreaHeight));
    }

    // Single source of truth: is `point` (blocks, +Y up) inside the active range of the buff object at (tx, ty, propZ)?
    // Matches vanilla's SceneMetrics rectangle in x/y and BuffReachZ in depth.
    internal static bool IsInAreaBuffRange(int tx, int ty, float propZ, Vector3 point)
    {
        Rectangle rect = GetBuffScanRect(new Vector2(point.X * 16f, -point.Y * 16f));
        return tx >= rect.Left && tx < rect.Right && ty >= rect.Top && ty < rect.Bottom
            && MathF.Abs(propZ - point.Z) <= BuffReachZ;
    }

    // Exact world-space bounds (blocks, +Y up) where an object at (tx, ty, propZ) grants its buff.
    // Derived from the same Main.buffScanAreaWidth/Height and BuffReachZ constants as IsInAreaBuffRange.
    internal static void GetObjectBuffBounds(int tx, int ty, float propZ, out Vector3 min, out Vector3 max)
    {
        int halfW = Main.buffScanAreaWidth / 2;
        int halfH = Main.buffScanAreaHeight / 2;
        int reachNegX = Main.buffScanAreaWidth - 1 - halfW;
        int reachPosX = halfW;
        int reachNegY = Main.buffScanAreaHeight - 1 - halfH;
        int reachPosY = halfH;
        min = new Vector3(tx - reachNegX, -(ty + reachPosY + 1), propZ - BuffReachZ);
        max = new Vector3(tx + reachPosX + 1, -(ty - reachNegY), propZ + BuffReachZ);
    }

    internal static bool IsHomeTileBuffActive(int tx, int ty, Tile tile) => tile.TileType switch
    {
        TileID.Campfire => tile.TileFrameY < 36,
        TileID.Fireplace => tile.TileFrameX < 54,
        TileID.WaterCandle or TileID.PeaceCandle or TileID.ShadowCandle => tile.TileFrameX < 18,
        TileID.CatBast => tile.TileFrameX < 72,
        TileID.HangingLanterns => (tile.TileFrameY >= 324 && tile.TileFrameY <= 358)
            || (tile.TileFrameY >= 252 && tile.TileFrameY <= 286),
        TileID.Banners => tile.TileFrameX >= 396 || tile.TileFrameY >= 54,
        TileID.Sunflower or TileID.GardenGnome => true,
        _ => false
    };

    private static bool GivesAreaBuff(int type) => type is TileID.Campfire or TileID.Fireplace or TileID.HangingLanterns
        or TileID.Sunflower or TileID.CatBast or TileID.Banners or TileID.WaterCandle or TileID.PeaceCandle
        or TileID.ShadowCandle or TileID.GardenGnome;

    // The placed ones among all edits of the world, gathered again only after an edit: this runs every tick.
    private static void GatherBuffProps()
    {
        if (_buffVersion == World3D.Version)
            return;
        _buffVersion = World3D.Version;
        _buffProps.Clear();
        if (WorldOverrides == null)
            return;
        foreach ((long key, ushort stored) in WorldOverrides)
            if (stored != 0 && GivesAreaBuff(stored - 1))
                _buffProps.Add(((int)(key / TxStride), (int)(key % TxStride / TyStride), (int)(key % TyStride), stored - 1));
    }

    // Recomputes SceneMetrics area buffs in 3D (depth included) while leaving
    // vanilla biome tile counts and visual scan outputs untouched.
    private static void ApplyAreaBuffs3D(SceneMetrics metrics, Vector2 scanCenterWorld)
    {
        float playerZ = TerrariumSystem.Player.Position.Z;
        Vector3 scanPoint = new(scanCenterWorld.X / 16f, -scanCenterWorld.Y / 16f, playerZ);
        Rectangle rect = GetBuffScanRect(scanCenterWorld);

        metrics.HasCampfire = false;
        metrics.HasHeartLantern = false;
        metrics.HasStarInBottle = false;
        metrics.HasSunflower = false;
        metrics.HasCatBast = false;
        metrics.HasGardenGnome = false;
        metrics.WaterCandleCount = 0;
        metrics.PeaceCandleCount = 0;
        metrics.ShadowCandleCount = 0;
        metrics.hasBanner = false;
        Array.Clear(metrics.NPCBannerBuff, 0, metrics.NPCBannerBuff.Length);

        int waterCandles = 0, peaceCandles = 0, shadowCandles = 0;

        // 1. Vanilla 2D tiles at their actual 3D prop Z (HomeZ for placed/interactive, scattered Z for plants).
        for (int i = rect.Left; i < rect.Right; i++)
        for (int j = rect.Top; j < rect.Bottom; j++)
        {
            Tile tile = Main.tile[i, j];
            if (!tile.HasTile)
                continue;
            ushort type = tile.TileType;
            if (!GivesAreaBuff(type))
                continue;

            float propZ = GetHomeTilePropZ(i, j, tile);
            if (!IsInAreaBuffRange(i, j, propZ, scanPoint))
                continue;

            switch (type)
            {
                case TileID.Campfire:
                    if (tile.TileFrameY < 36)
                        metrics.HasCampfire = true;
                    break;
                case TileID.Fireplace:
                    if (tile.TileFrameX < 54)
                        metrics.HasCampfire = true;
                    break;
                case TileID.WaterCandle:
                    if (tile.TileFrameX < 18)
                        waterCandles++;
                    break;
                case TileID.PeaceCandle:
                    if (tile.TileFrameX < 18)
                        peaceCandles++;
                    break;
                case TileID.ShadowCandle:
                    if (tile.TileFrameX < 18)
                        shadowCandles++;
                    break;
                case TileID.CatBast:
                    if (tile.TileFrameX < 72)
                        metrics.HasCatBast = true;
                    break;
                case TileID.HangingLanterns:
                    if (tile.TileFrameY >= 324 && tile.TileFrameY <= 358)
                        metrics.HasHeartLantern = true;
                    else if (tile.TileFrameY >= 252 && tile.TileFrameY <= 286)
                        metrics.HasStarInBottle = true;
                    break;
                case TileID.Banners:
                    if (tile.TileFrameX >= 396 || tile.TileFrameY >= 54)
                    {
                        int bannerId = tile.TileFrameX / 18 - 21;
                        for (int fy = tile.TileFrameY; fy >= 54; fy -= 54)
                            bannerId += 111;
                        GrantBannerBuff(metrics, bannerId);
                    }
                    break;
                case TileID.Sunflower:
                    metrics.HasSunflower = true;
                    break;
                case TileID.GardenGnome:
                    metrics.HasGardenGnome = true;
                    break;
            }
        }

        // 2. Sparse 3D overrides placed on any layer (including off-HomeZ).
        GatherBuffProps();
        {
            foreach ((int tx, int ty, int z, int type) in _buffProps)
            {
                if (!IsInAreaBuffRange(tx, ty, z + 0.5f, scanPoint))
                    continue;
                // Avoid double-counting vanilla-layer tiles already counted in the Main.tile pass.
                if (z == World3D.HomeOf(tx, ty) && Main.tile[tx, ty].HasTile && Main.tile[tx, ty].TileType == type)
                    continue;

                switch (type)
                {
                    case TileID.Campfire:
                    case TileID.Fireplace:
                        if (IsOffHomePropLit(tx, ty, z))
                            metrics.HasCampfire = true;
                        break;
                    case TileID.WaterCandle:
                        if (IsOffHomePropLit(tx, ty, z))
                            waterCandles++;
                        break;
                    case TileID.PeaceCandle:
                        if (IsOffHomePropLit(tx, ty, z))
                            peaceCandles++;
                        break;
                    case TileID.ShadowCandle:
                        if (IsOffHomePropLit(tx, ty, z))
                            shadowCandles++;
                        break;
                    case TileID.CatBast:
                        metrics.HasCatBast = true;
                        break;
                    case TileID.Sunflower:
                        metrics.HasSunflower = true;
                        break;
                    case TileID.GardenGnome:
                        metrics.HasGardenGnome = true;
                        break;
                    case TileID.HangingLanterns:
                        if (PlacedItems != null && PlacedItems.TryGetValue((tx, ty, z), out int lanternItem))
                        {
                            if (lanternItem == ItemID.HeartLantern)
                                metrics.HasHeartLantern = true;
                            else if (lanternItem == ItemID.StarinaBottle)
                                metrics.HasStarInBottle = true;
                        }
                        break;
                    case TileID.Banners:
                        if (PlacedItems != null && PlacedItems.TryGetValue((tx, ty, z), out int bannerItem))
                        {
                            int bannerId = ItemToBannerId(bannerItem, metrics.NPCBannerBuff.Length);
                            if (bannerId > 0)
                                GrantBannerBuff(metrics, bannerId);
                        }
                        break;
                }
            }
        }

        metrics.WaterCandleCount = waterCandles;
        metrics.PeaceCandleCount = peaceCandles;
        metrics.ShadowCandleCount = shadowCandles;
        if (metrics.GraveyardTileCount > SceneMetrics.GraveyardTileMin)
            metrics.HasSunflower = false;
    }

    private static float GetHomeTilePropZ(int tx, int ty, Tile tile)
    {
        int home = World3D.HomeOf(tx, ty);
        if (World3D.TryGetOverride(tx, ty, home, out ushort ov) && ov == tile.TileType)
            return home + 0.5f;
        if (Crafting3D.IsPlacedAtHome(tx, ty))
            return home + 0.5f;
        TileObjectData data = TileObjectData.GetTileData(tile);
        if (data != null)
        {
            tx -= tile.TileFrameX % data.CoordinateFullWidth / 18;
            ty -= tile.TileFrameY % data.CoordinateFullHeight / 18;
        }
        return World3D.GetPropZ(tx, ty, tile.TileType);
    }

    private static void GrantBannerBuff(SceneMetrics metrics, int bannerId)
    {
        if (bannerId <= 0 || bannerId >= metrics.NPCBannerBuff.Length)
            return;
        int itemType = Item.BannerToItem(bannerId);
        if (ItemID.Sets.BannerStrength.IndexInRange(itemType) && ItemID.Sets.BannerStrength[itemType].Enabled)
        {
            metrics.NPCBannerBuff[bannerId] = true;
            metrics.hasBanner = true;
        }
    }

    private static int ItemToBannerId(int itemId, int maxBanner)
    {
        if (_itemToBanner == null)
        {
            var map = new Dictionary<int, int>(maxBanner);
            for (int b = 1; b < maxBanner; b++)
            {
                int item = Item.BannerToItem(b);
                if (item > 0)
                    map[item] = b;
            }
            _itemToBanner = map;
        }
        return _itemToBanner.TryGetValue(itemId, out int id) ? id : 0;
    }
}
