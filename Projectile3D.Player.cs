using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace Terrarium3D;

// Runs vanilla Player.ItemCheck and player-owned Projectile AI in a vertical
// plane through the shooter along the 3D aim or target direction. Vanilla
// handles ammo selection/saving, damage, speed, spread, multishot, mana,
// use time, sounds, piercing, bouncing and lifetime; this maps positions,
// velocities, line-of-sight, homing and hits into 3D space.
public static partial class Projectile3D
{
    private static bool _playerPlane;
    private static Vector3 _pAnchor; // tiles, +Y up: 3D point behind pixel column _pCx
    private static float _pCx;       // px
    private static float _pHx, _pHz; // unit horizontal heading in X/Z
    private static readonly int[] PlayerSpawns = new int[64];
    private static int _playerSpawnCount;

    // Saved NPC X positions while active hostile NPCs are swung into a projectile's plane.
    private static readonly int[] SwungNpcIds = new int[Main.maxNPCs];
    private static readonly float[] SwungNpcX = new float[Main.maxNPCs];
    private static int _swungNpcCount;

    // NPC currently being tested in Projectile.Damage -> CanNPCBeHitByPlayerOrPlayerProjectile -> Colliding.
    private static NPC _damageNpc;

    // Saved dropped-item X positions during Player.GrabItems 3D radial projection (zero allocations).
    private static readonly float[] SavedItemX = new float[Main.maxItems];
    private static readonly bool[] SavedItemValid = new bool[Main.maxItems];

    private static void ResetPlayer()
    {
        _playerPlane = false;
        _playerSpawnCount = 0;
        _swungNpcCount = 0;
        _damageNpc = null;
    }

    // ---- vertical plane helpers ----

    private static Vector3 UnswungPlayer(float px, float py)
    {
        float along = (px - _pCx) / 16f;
        return new Vector3(_pAnchor.X + _pHx * along, -py / 16f, _pAnchor.Z + _pHz * along);
    }

    private static bool TryCapturePlayerSpawn(int slot)
    {
        if (!_playerPlane)
            return false;
        if (_playerSpawnCount < PlayerSpawns.Length)
            PlayerSpawns[_playerSpawnCount++] = slot;
        // Initialize slot state so any immediate GetZ during the plane sees its depth.
        Projectile p = Main.projectile[slot];
        Vector3 at = UnswungPlayer(p.Center.X, p.Center.Y);
        States[slot] = new State
        {
            Set = true,
            PlayerShot = true,
            Z = Math.Clamp(at.Z, 0f, World3D.Depth - 0.01f),
            HeadingX = _pHx,
            HeadingZ = _pHz,
        };
        return true;
    }

    private static void TransformPlayerSpawns(int startCount)
    {
        for (int i = startCount; i < _playerSpawnCount; i++)
        {
            int slot = PlayerSpawns[i];
            if (slot < 0 || slot >= Main.maxProjectiles)
                continue;
            Projectile p = Main.projectile[slot];
            if (!p.active || Untouched(p))
                continue;
            Vector3 at = UnswungPlayer(p.Center.X, p.Center.Y);
            float z = Math.Clamp(at.Z, 0f, World3D.Depth - 0.01f);
            p.position.X = at.X * 16f - p.width * 0.5f;
            float along = p.velocity.X;
            p.velocity.X = along * _pHx;
            ref State s = ref States[slot];
            s.Set = true;
            s.PlayerShot = true;
            s.Z = z;
            s.Vz = along * _pHz;
            s.HeadingX = _pHx;
            s.HeadingZ = _pHz;
        }
        _playerSpawnCount = startCount;
    }

    private static bool PlayerPlaneSolid(Vector2 position, int width, int height, bool tops, out bool hit)
    {
        hit = false;
        if (!_playerPlane)
            return false;
        Vector3 at = UnswungPlayer(position.X + width * 0.5f, position.Y + height * 0.5f);
        hit = Overlaps(new Vector2(at.X * 16f - width * 0.5f, position.Y), width, height, (int)MathF.Floor(at.Z), tops);
        return true;
    }

    // ---- 3D crosshair aim -> vertical plane ----

    private static Vector3 PlayerOrigin(Player player)
        => new(player.MountedCenter.X / 16f, -player.MountedCenter.Y / 16f, TerrariumSystem.Player.Position.Z);

    private static void ComputeAimTarget(Player local, Vector3 eye, Vector3 aimDir, out Vector3 origin, out Vector3 toTarget)
    {
        origin = PlayerOrigin(local);
        Vector3 dir = aimDir.LengthSquared() > 1e-6f ? Vector3.Normalize(aimDir)
            : new Vector3(-MathF.Sin(TerrariumSystem.Player.Yaw), 0f, -MathF.Cos(TerrariumSystem.Player.Yaw));
        const float maxDist = 45f;
        float bestDist = Raycast3D.Cast(eye, dir, maxDist, out Raycast3D.HitResult hit) ? hit.Distance : maxDist;
        Vector3 target = bestDist < maxDist ? eye + dir * bestDist : eye + dir * 24f;

        if (Main.npc != null)
        {
            Vector3 seg = dir * bestDist;
            float segLenSq = MathF.Max(1e-5f, seg.LengthSquared());
            for (int i = 0; i < Main.maxNPCs; i++)
            {
                NPC n = Main.npc[i];
                if (n == null || !n.active || n.friendly || n.townNPC || n.dontTakeDamage || n.life <= 0)
                    continue;
                Vector3 center = Enemy3D.GetWorldCenter(n);
                float t = Math.Clamp(Vector3.Dot(center - eye, seg) / segLenSq, 0f, 1f);
                Vector3 closest = eye + seg * t;
                Vector3 half = new(MathF.Max(0.45f, n.width / 32f), MathF.Max(0.45f, n.height / 32f), Math.Clamp(n.width / 32f, 0.45f, 3.8f));
                Vector3 nearest = Vector3.Clamp(closest, center - half, center + half);
                if (Vector3.DistanceSquared(nearest, closest) > 0.35f * 0.35f)
                    continue;
                float d = Vector3.Distance(eye, nearest);
                if (d < bestDist)
                {
                    bestDist = d;
                    target = center;
                }
            }
        }

        float reach = Reach3D.Zenith(local, 0f);
        if (reach > 0f)
            target = eye + dir * reach;

        toTarget = target - origin;
        if (toTarget.LengthSquared() < 2.25f)
            toTarget = dir * 16f;
    }

    // How far off what the crosshair is on is, in tiles.
    internal static float AimDistance(Player local)
    {
        TerrariumSystem.GetAimRay(local, out Vector3 eye, out Vector3 dir, out _);
        ComputeAimTarget(local, eye, dir, out _, out Vector3 to);
        return to.Length();
    }

    // px
    internal static float DistanceToOwner(Projectile p, Player owner)
        => (new Vector3(p.Center.X / 16f, -p.Center.Y / 16f, GetZ(p)) - PlayerOrigin(owner)).Length() * 16f;

    private static void HeadingFrom(Vector3 toTarget, out float hx, out float hz)
    {
        float flat = MathF.Sqrt(toTarget.X * toTarget.X + toTarget.Z * toTarget.Z);
        if (flat > 0.05f)
        {
            hx = toTarget.X / flat;
            hz = toTarget.Z / flat;
            return;
        }
        hx = -MathF.Sin(TerrariumSystem.Player.Yaw);
        hz = -MathF.Cos(TerrariumSystem.Player.Yaw);
        float len = MathF.Sqrt(hx * hx + hz * hz);
        if (len > 1e-4f) { hx /= len; hz /= len; }
        else { hx = 1f; hz = 0f; }
    }

    private static bool IsLiquidPourItem(int type) => type is ItemID.WaterBucket or ItemID.LavaBucket
        or ItemID.HoneyBucket or ItemID.BottomlessBucket or ItemID.BottomlessLavaBucket
        or ItemID.BottomlessHoneyBucket or ItemID.BottomlessShimmerBucket;

    // Runs vanilla Player.ItemCheck in the vertical plane along the 3D crosshair
    // (or directly at the 3D crosshair tile/direction for tile tools and fishing rods).
    internal static int RunItemCheckIn3D(Action<Player> orig, Player self, Vector3 eye, Vector3 aimDir)
    {
        Item held = self.HeldItem;
        bool directWorld = held != null && !held.IsAir
            && (held.shoot <= ProjectileID.None || held.fishingPole > 0
                || (held.shoot > ProjectileID.None && Main.projHook[held.shoot]));

        if (directWorld)
        {
            Vector3 dir = aimDir.LengthSquared() > 1e-6f ? Vector3.Normalize(aimDir)
                : new Vector3(-MathF.Sin(TerrariumSystem.Player.Yaw), 0f, -MathF.Cos(TerrariumSystem.Player.Yaw));
            int tx, ty;
            float targetWorldX, targetWorldY;
            if (held.fishingPole <= 0 && Raycast3D.Cast(eye, dir, 12f, out Raycast3D.HitResult hit))
            {
                bool pour = IsLiquidPourItem(held.type);
                tx = Math.Clamp(pour ? hit.PlaceTx : hit.Tx, 1, Math.Max(1, Main.maxTilesX - 2));
                ty = Math.Clamp(pour ? hit.PlaceTy : hit.Ty, 1, Math.Max(1, Main.maxTilesY - 2));
                targetWorldX = tx * 16f + 8f;
                targetWorldY = ty * 16f + 8f;
            }
            else
            {
                ComputeAimTarget(self, eye, dir, out Vector3 dOrigin, out Vector3 dTo);
                targetWorldX = (dOrigin.X + dTo.X) * 16f;
                targetWorldY = -(dOrigin.Y + dTo.Y) * 16f;
                tx = Math.Clamp((int)MathF.Floor(targetWorldX / 16f), 1, Math.Max(1, Main.maxTilesX - 2));
                ty = Math.Clamp((int)MathF.Floor(targetWorldY / 16f), 1, Math.Max(1, Main.maxTilesY - 2));
            }

            Vector2 dSavedScreen = Main.screenPosition;
            int dSavedMouseX = Main.mouseX, dSavedMouseY = Main.mouseY;
            int dSavedTileX = Player.tileTargetX, dSavedTileY = Player.tileTargetY;
            Main.screenPosition = new Vector2(self.MountedCenter.X - Main.screenWidth * 0.5f, self.MountedCenter.Y - Main.screenHeight * 0.5f);
            Main.mouseX = (int)MathF.Round(targetWorldX - Main.screenPosition.X);
            Main.mouseY = self.gravDir < 0f
                ? (int)MathF.Round(Main.screenPosition.Y + Main.screenHeight - targetWorldY)
                : (int)MathF.Round(targetWorldY - Main.screenPosition.Y);
            Player.tileTargetX = tx;
            Player.tileTargetY = ty;
            try
            {
                if (held.shoot <= ProjectileID.None && (self.itemAnimation > 0 || self.controlUseItem))
                    World3D.EditTiles(tx, ty, () => orig(self));
                else
                    orig(self);
            }
            finally
            {
                Main.screenPosition = dSavedScreen;
                Main.mouseX = dSavedMouseX;
                Main.mouseY = dSavedMouseY;
                Player.tileTargetX = dSavedTileX;
                Player.tileTargetY = dSavedTileY;
            }
            return 0;
        }

        ComputeAimTarget(self, eye, aimDir, out Vector3 origin, out Vector3 toTarget);
        HeadingFrom(toTarget, out float hx, out float hz);
        float flat = MathF.Sqrt(toTarget.X * toTarget.X + toTarget.Z * toTarget.Z);
        float cx = self.MountedCenter.X;
        float cy = self.MountedCenter.Y;
        float targetPlaneX = cx + flat * 16f;
        float targetPlaneY = cy - toTarget.Y * 16f;

        Vector2 savedScreen = Main.screenPosition;
        int savedMouseX = Main.mouseX, savedMouseY = Main.mouseY;
        int savedTileX = Player.tileTargetX, savedTileY = Player.tileTargetY;
        bool outerPlane = _playerPlane;
        Vector3 outerAnchor = _pAnchor;
        float outerCx = _pCx, outerHx = _pHx, outerHz = _pHz;
        int spawnStart = _playerSpawnCount;

        Main.screenPosition = new Vector2(cx - Main.screenWidth * 0.5f, cy - Main.screenHeight * 0.5f);
        Main.mouseX = (int)MathF.Round(targetPlaneX - Main.screenPosition.X);
        Main.mouseY = self.gravDir < 0f
            ? (int)MathF.Round(Main.screenPosition.Y + Main.screenHeight - targetPlaneY)
            : (int)MathF.Round(targetPlaneY - Main.screenPosition.Y);
        Player.tileTargetX = Math.Clamp((int)MathF.Floor(targetPlaneX / 16f), 1, Math.Max(1, Main.maxTilesX - 2));
        Player.tileTargetY = Math.Clamp((int)MathF.Floor(targetPlaneY / 16f), 1, Math.Max(1, Main.maxTilesY - 2));

        _playerPlane = true;
        _pAnchor = origin;
        _pCx = cx;
        _pHx = hx;
        _pHz = hz;

        bool swungNpcs = self.altFunctionUse > 0;
        if (swungNpcs)
            SwingActiveNpcs(origin.X, origin.Z, cx, hx, hz);

        int spawned = 0;
        try
        {
            orig(self);
            spawned = _playerSpawnCount - spawnStart;
            TransformPlayerSpawns(spawnStart);
        }
        finally
        {
            if (swungNpcs)
                RestoreActiveNpcs();
            _playerPlane = outerPlane;
            _pAnchor = outerAnchor;
            _pCx = outerCx;
            _pHx = outerHx;
            _pHz = outerHz;
            _playerSpawnCount = spawnStart;
            Main.screenPosition = savedScreen;
            Main.mouseX = savedMouseX;
            Main.mouseY = savedMouseY;
            Player.tileTargetX = savedTileX;
            Player.tileTargetY = savedTileY;
        }
        return spawned;
    }

    // ---- vertical-plane simulation for player projectiles ----

    private static bool HeldInPlane(Projectile p, Player owner)
        => p.whoAmI == owner.heldProj
            || p.aiStyle is ProjAIStyleID.Spear or ProjAIStyleID.Flail or ProjAIStyleID.Yoyo
                or ProjAIStyleID.ShortSword or ProjAIStyleID.HeldProjectile or ProjAIStyleID.Drill
                or ProjAIStyleID.Whip or 190
            || ProjectileID.Sets.IsAWhip[p.type]
            || (p.aiStyle == ProjAIStyleID.MagicMissile && owner.channel)
            || p.type is ProjectileID.Arkhalis or ProjectileID.Terragrim or ProjectileID.FinalFractal
                or ProjectileID.SolarWhipSword or ProjectileID.SolarWhipSwordExplosion
                or ProjectileID.JoustingLance or ProjectileID.HallowJoustingLance or ProjectileID.ShadowJoustingLance
                or ProjectileID.MonkStaffT3 or ProjectileID.MonkStaffT3_Alt or ProjectileID.MonkStaffT1
                or ProjectileID.PiercingStarlight or ProjectileID.ChargedBlasterLaser or ProjectileID.LastPrismLaser;

    // Projectiles whose Colliding() computes a line, arc or whip in the 2D plane around their anchor.
    internal static bool FriendlyPlanar(Projectile p)
        => ProjectileID.Sets.IsAWhip[p.type]
            || p.aiStyle is ProjAIStyleID.Spear or 190
            || (p.aiStyle == ProjAIStyleID.Flail && p.ai[0] == 0f)
            || (p.minion && !IsDragon(p)) // reaches as far in depth as sideways: tongues, claws
            || p.type is ProjectileID.ChargedBlasterLaser or ProjectileID.LastPrismLaser
                or ProjectileID.MoonlordTurretLaser or ProjectileID.SolarWhipSword
                or ProjectileID.JoustingLance or ProjectileID.HallowJoustingLance or ProjectileID.ShadowJoustingLance
                or ProjectileID.MonkStaffT3 or ProjectileID.MonkStaffT3_Alt or ProjectileID.MonkStaffT1
                or ProjectileID.PiercingStarlight or ProjectileID.FinalFractal or ProjectileID.TerraBlade2Shot
                or 684 or 697 or 699 or 707 or 756 or 961
                or 802 or 842 or 938 or 939 or 940 or 941 or 942 or 943 or 944 or 945
                or 919 or 932 or 923 or 974 or 985;

    private static NPC BestTarget3D(Projectile p, Player owner, float z)
    {
        if ((p.minion || p.sentry || ProjectileID.Sets.MinionShot[p.type] || ProjectileID.Sets.SentryShot[p.type])
            && owner.HasMinionAttackTargetNPC)
        {
            NPC forced = Main.npc[owner.MinionAttackTargetNPC];
            if (forced.active && forced.CanBeChasedBy(p))
                return forced;
        }
        NPC best = null;
        float bestDistSq = 1200f * 1200f;
        Vector3 from = new(p.Center.X, p.Center.Y, z * 16f);
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC n = Main.npc[i];
            if (!n.active || n.friendly || n.dontTakeDamage || n.life <= 0 || !n.CanBeChasedBy(p))
                continue;
            Vector3 to = new(n.Center.X - from.X, n.Center.Y - from.Y, Enemy3D.GetZ(n) * 16f - from.Z);
            float dSq = to.LengthSquared();
            if (dSq < bestDistSq)
            {
                bestDistSq = dSq;
                best = n;
            }
        }
        return best;
    }

    private static void AlignHeading(ref float hx, ref float hz, float dx, float dz)
    {
        float flat = MathF.Sqrt(dx * dx + dz * dz);
        if (flat > 0.8f)
        {
            float along = hx == 0f && hz == 0f ? dx : dx * hx + dz * hz;
            float side = along < 0f ? -1f : 1f;
            hx = side * dx / flat;
            hz = side * dz / flat;
        }
        else if (hx == 0f && hz == 0f)
            hx = 1f;
    }

    private static void SwingActiveNpcs(float anchorX, float anchorZ, float cx, float hx, float hz)
    {
        _swungNpcCount = 0;
        if (Main.npc == null)
            return;
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC n = Main.npc[i];
            if (n == null || !n.active || n.friendly)
                continue;
            SwungNpcIds[_swungNpcCount] = i;
            SwungNpcX[_swungNpcCount] = n.position.X;
            _swungNpcCount++;
            float dx = n.Center.X - anchorX * 16f;
            float dz = (Enemy3D.GetZ(n) - anchorZ) * 16f;
            float distXZ = MathF.Sqrt(dx * dx + dz * dz);
            float sign = dx * hx + dz * hz < 0f ? -1f : 1f;
            n.position.X = cx + sign * distXZ - n.width * 0.5f;
        }
    }

    private static void RestoreActiveNpcs()
    {
        for (int i = 0; i < _swungNpcCount; i++)
            Main.npc[SwungNpcIds[i]].position.X = SwungNpcX[i];
        _swungNpcCount = 0;
    }

    // Some AI (explosions, mostly) strike in the middle of the plane: the shot and the
    // NPCs go back to their real places first, or hits and loot would land in the plane.
    private static void DamageFromAI(On_Projectile.orig_Damage orig, Projectile p)
    {
        ref State s = ref States[p.whoAmI];
        Vector3 at = UnswungPlayer(p.Center.X, p.Center.Y);
        (float shift, float along, float z, float vz) = (at.X * 16f - p.Center.X, p.velocity.X, s.Z, s.Vz);
        p.position.X += shift;
        p.velocity.X = along * _pHx;
        (s.Z, s.Vz) = (Math.Clamp(at.Z, 0f, World3D.Depth - 0.01f), along * _pHz);
        SwapSwungNpcs();
        _playerPlane = false;
        try { orig(p); }
        finally
        {
            _playerPlane = true;
            SwapSwungNpcs();
            p.position.X -= shift;
            p.velocity.X = along;
            (s.Z, s.Vz) = (z, vz);
        }
    }

    private static void SwapSwungNpcs()
    {
        for (int i = 0; i < _swungNpcCount; i++)
            (SwungNpcX[i], Main.npc[SwungNpcIds[i]].position.X) = (Main.npc[SwungNpcIds[i]].position.X, SwungNpcX[i]);
    }

    // The Stardust Dragon's body: vanilla hangs each piece on the one ahead of it, in X/Y only.
    private static bool IsDragonBody(Projectile p)
        => p.type is ProjectileID.StardustDragon2 or ProjectileID.StardustDragon3 or ProjectileID.StardustDragon4;

    internal static bool IsDragon(Projectile p) => p.type == ProjectileID.StardustDragon1 || IsDragonBody(p);

    // Unit, +Y up.
    internal static Vector3 DragonAhead(Projectile p)
    {
        if (!Owns(p))
            return Vector3.UnitX;
        Vector3 way = IsDragonBody(p) ? States[p.whoAmI].Ahead : new Vector3(p.velocity.X, -p.velocity.Y, States[p.whoAmI].Vz);
        return way.LengthSquared() > 1e-6f ? Vector3.Normalize(way) : Vector3.UnitX;
    }

    private static void UpdateDragonBody(On_Projectile.orig_VanillaAI orig, Projectile p, ref State s)
    {
        Vector2 before = p.Center;
        orig(p); // life, links, size and fading
        s.PlayerShot = true;
        int slot = p.active ? Projectile.GetByUUID(p.owner, (int)p.ai[0]) : -1;
        if (slot < 0 || slot >= Main.maxProjectiles || Main.projectile[slot] is not { active: true } front || !IsDragon(front))
            return;
        var joint = new Vector3(front.Center.X / 16f, -front.Center.Y / 16f, GetZ(front));
        Vector3 ahead = DragonAhead(front), way = joint - new Vector3(before.X / 16f, -before.Y / 16f, s.Z);
        way = way.LengthSquared() > 1e-6f ? Vector3.Normalize(way) : ahead;
        way = Vector3.Lerp(way, ahead, 0.1f); // vanilla too straightens a tenth of the bend
        way = way.LengthSquared() > 1e-6f ? Vector3.Normalize(way) : ahead;
        Vector3 at = joint - way * p.scale; // 16 px at scale 1
        p.Center = new Vector2(at.X * 16f, -at.Y * 16f);
        s.Z = Math.Clamp(at.Z, 0f, World3D.Depth - 0.01f);
        s.Ahead = way;
        s.Vz = 0f;
    }

    // The speed along the plane its AI runs in: what vanilla turned its sprite by.
    internal static float PlaneSpeed(Projectile p)
    {
        if (!Owns(p) || !States[p.whoAmI].Set || !States[p.whoAmI].PlayerShot)
            return p.velocity.X;
        ref State s = ref States[p.whoAmI];
        return s.HeadingX == 0f && s.HeadingZ == 0f ? p.velocity.X : p.velocity.X * s.HeadingX + s.Vz * s.HeadingZ;
    }

    // Sanguine bats and Terraprismas remember where an attack began (localAI[0], in X only) and
    // pick their own target; with none they belong at the player's side.
    private static bool Circles(Projectile p) => p.type is ProjectileID.BatOfLight or ProjectileID.EmpressBlade;

    private static NPC CircledNpc(Projectile p)
        => p.ai[0] > 0f && p.ai[1] >= 0f && p.ai[1] < Main.maxNPCs && Main.npc[(int)p.ai[1]] is { active: true } npc ? npc : null;

    private static void UpdatePlayerAI(On_Projectile.orig_VanillaAI orig, Projectile p, ref State s)
    {
        if (IsDragonBody(p))
        {
            UpdateDragonBody(orig, p, ref s);
            return;
        }
        Player owner = p.owner >= 0 && p.owner < Main.player.Length ? Main.player[p.owner] : Main.player[Main.myPlayer];
        Vector3 ownerOrigin = PlayerOrigin(owner);

        bool held = HeldInPlane(p, owner);
        bool returningToOwner = !held && ((p.aiStyle == ProjAIStyleID.Boomerang && p.ai[0] != 0f)
            || p.type is ProjectileID.SpiritHeal or ProjectileID.VampireHeal);

        Vector3 anchor;
        float cx;
        Vector2 acrossPos = Vector2.Zero;
        Vector2 acrossVel;
        bool overrideMouse = false;
        Vector2 targetPlane = default;

        if (held)
        {
            anchor = ownerOrigin;
            cx = owner.MountedCenter.X;
            if (owner.channel || p.whoAmI == owner.heldProj)
            {
                TerrariumSystem.GetAimRay(owner, out Vector3 eye, out Vector3 aimDir, out _);
                ComputeAimTarget(owner, eye, aimDir, out _, out Vector3 toTarget);
                HeadingFrom(toTarget, out float nhx, out float nhz);
                s.HeadingX = nhx;
                s.HeadingZ = nhz;
                float flat = MathF.Sqrt(toTarget.X * toTarget.X + toTarget.Z * toTarget.Z);
                if (p.aiStyle == ProjAIStyleID.Yoyo)
                {
                    float share = MathF.Min(1f, Reach3D.String(owner, p.type) / (toTarget.Length() * 16f));
                    toTarget *= share;
                    flat *= share;
                }
                targetPlane = new Vector2(cx + flat * 16f, owner.MountedCenter.Y - toTarget.Y * 16f);
                overrideMouse = true;
            }
            else if (p.aiStyle is ProjAIStyleID.Yoyo or ProjAIStyleID.Flail)
            {
                float dx = p.Center.X - cx;
                float dz = (s.Z - anchor.Z) * 16f;
                AlignHeading(ref s.HeadingX, ref s.HeadingZ, dx, dz);
            }
            if (s.HeadingX == 0f && s.HeadingZ == 0f)
                s.HeadingX = 1f;
        }
        else
        {
            anchor = new Vector3(p.Center.X / 16f, -p.Center.Y / 16f, s.Z);
            cx = p.Center.X;
            if (returningToOwner)
            {
                float dx = ownerOrigin.X * 16f - cx;
                float dz = (ownerOrigin.Z - s.Z) * 16f;
                AlignHeading(ref s.HeadingX, ref s.HeadingZ, dx, dz);
            }
            else
            {
                bool follower = p.minion || Main.projPet[p.type] || IsLightPetOrCrystal(p.type);
                NPC target = Circles(p) ? CircledNpc(p)
                    : p.minion || p.sentry || s.Homing || p.type == ProjectileID.CrystalLeaf
                    ? BestTarget3D(p, owner, s.Z) : null;
                if (target != null)
                {
                    float dx = target.Center.X - cx;
                    float dz = (Enemy3D.GetZ(target) - s.Z) * 16f;
                    AlignHeading(ref s.HeadingX, ref s.HeadingZ, dx, dz);
                }
                else if (follower)
                {
                    float dx = ownerOrigin.X * 16f - cx;
                    float dz = (ownerOrigin.Z - s.Z) * 16f;
                    AlignHeading(ref s.HeadingX, ref s.HeadingZ, dx, dz);
                }
                else if (!p.sentry && MathF.Sqrt(p.velocity.X * p.velocity.X + s.Vz * s.Vz) is > 0.05f and var speedXZ)
                {
                    // Re-align free-flying shots (arrows, bullets, rockets, bouncing bolts)
                    // with their current horizontal velocity so diagonal bounces stay in-plane.
                    s.HeadingX = p.velocity.X / speedXZ;
                    s.HeadingZ = s.Vz / speedXZ;
                }
            }
            if (s.HeadingX == 0f && s.HeadingZ == 0f)
                s.HeadingX = 1f;
        }

        float hx = s.HeadingX, hz = s.HeadingZ;
        float origCenterX = p.Center.X;
        if (held)
        {
            float dxTiles = p.Center.X / 16f - anchor.X;
            float dzTiles = s.Z - anchor.Z;
            float alongTiles = dxTiles * hx + dzTiles * hz;
            acrossPos = new Vector2(dxTiles - alongTiles * hx, dzTiles - alongTiles * hz);
            p.position.X = cx + alongTiles * 16f - p.width * 0.5f;
        }

        float alongVel = p.velocity.X * hx + s.Vz * hz;
        acrossVel = new Vector2(p.velocity.X - alongVel * hx, s.Vz - alongVel * hz);
        p.velocity.X = alongVel;

        Vector2 savedOwnerPos = owner.position;
        if (!held)
        {
            float odx = (ownerOrigin.X - anchor.X) * 16f;
            float odz = (ownerOrigin.Z - anchor.Z) * 16f;
            owner.position.X = cx + (odx * hx + odz * hz) - owner.width * 0.5f;
        }

        Vector2 savedScreen = Main.screenPosition;
        int savedMouseX = Main.mouseX, savedMouseY = Main.mouseY;
        if (overrideMouse)
        {
            Main.screenPosition = new Vector2(cx - Main.screenWidth * 0.5f, owner.MountedCenter.Y - Main.screenHeight * 0.5f);
            Main.mouseX = (int)MathF.Round(targetPlane.X - Main.screenPosition.X);
            Main.mouseY = owner.gravDir < 0f
                ? (int)MathF.Round(Main.screenPosition.Y + Main.screenHeight - targetPlane.Y)
                : (int)MathF.Round(targetPlane.Y - Main.screenPosition.Y);
        }

        bool outerPlane = _playerPlane;
        Vector3 outerAnchor = _pAnchor;
        float outerCx = _pCx, outerHx = _pHx, outerHz = _pHz;
        int spawnStart = _playerSpawnCount;

        _playerPlane = true;
        _pAnchor = anchor;
        _pCx = cx;
        _pHx = hx;
        _pHz = hz;

        SwingActiveNpcs(anchor.X, anchor.Z, cx, hx, hz);
        float planeCenterBefore = p.Center.X;
        float startX = 0f;
        if (Circles(p))
            startX = p.localAI[0] = cx + ((s.Start.X - anchor.X) * hx + (s.Start.Z - anchor.Z) * hz) * 16f;

        try
        {
            orig(p);
            TransformPlayerSpawns(spawnStart);
            if (Circles(p) && p.localAI[0] != startX)
            {
                float along = (p.localAI[0] - cx) / 16f;
                s.Start = new Vector3(anchor.X + along * hx, 0f, anchor.Z + along * hz);
            }
        }
        finally
        {
            RestoreActiveNpcs();
            owner.position = savedOwnerPos;
            if (overrideMouse)
            {
                Main.screenPosition = savedScreen;
                Main.mouseX = savedMouseX;
                Main.mouseY = savedMouseY;
            }
            _playerPlane = outerPlane;
            _pAnchor = outerAnchor;
            _pCx = outerCx;
            _pHx = outerHx;
            _pHz = outerHz;
            _playerSpawnCount = spawnStart;
        }

        if (!p.active)
            return;

        s.PlayerShot = true;
        float keepAcross = held ? (owner.channel ? 0.72f : 0.85f)
            : (s.Homing || returningToOwner || p.minion || Main.projPet[p.type] || IsLightPetOrCrystal(p.type)) ? 0.82f : 1f;
        acrossVel *= keepAcross;

        if (held)
        {
            acrossPos *= owner.channel ? 0.72f : 0.85f;
            float newAlongTiles = (p.Center.X - cx) / 16f;
            float worldX = anchor.X + newAlongTiles * hx + acrossPos.X;
            float worldZ = Math.Clamp(anchor.Z + newAlongTiles * hz + acrossPos.Y, 0f, World3D.Depth - 0.01f);
            p.position.X = worldX * 16f - p.width * 0.5f;
            s.Z = worldZ;
        }
        else if (MathF.Abs(p.Center.X - planeCenterBefore) > 1e-4f)
        {
            float deltaX = p.Center.X - planeCenterBefore;
            p.position.X = origCenterX + deltaX * hx - p.width * 0.5f;
            s.Z = Math.Clamp(s.Z + deltaX * hz / 16f, 0f, World3D.Depth - 0.01f);
        }
        else
        {
            p.position.X = origCenterX - p.width * 0.5f;
        }

        float afterVel = p.velocity.X;
        p.velocity.X = afterVel * hx + acrossVel.X;
        s.Vz = afterVel * hz + acrossVel.Y;
    }

    // ---- friendly depth overlap & planar collision ----

    private static bool FriendlyDepthOverlaps(Projectile p, NPC target)
    {
        float halfZ = MathF.Max(0.35f, Enemy3D.ShotDepth(p) / 32f);
        float npcHalfZ = Math.Clamp(target.width / 32f, 0.45f, 3.8f);
        return MathF.Abs(GetZ(p) - Enemy3D.GetZ(target)) <= halfZ + npcHalfZ;
    }

    private static bool FriendlyPlanarOverlaps(Projectile p, NPC target, out float alongPx, out float selfAlongPx, out float anchorCx, out Vector3 anchorWorld)
    {
        ref State s = ref States[p.whoAmI];
        float hx = s.HeadingX, hz = s.HeadingZ;
        if (hx == 0f && hz == 0f) { hx = 1f; hz = 0f; }
        Player owner = p.owner >= 0 && p.owner < Main.player.Length ? Main.player[p.owner] : Main.player[Main.myPlayer];
        bool ownerAnchored = ProjectileID.Sets.IsAWhip[p.type] || (p.aiStyle == ProjAIStyleID.Flail && p.ai[0] == 0f) || p.aiStyle == ProjAIStyleID.Spear;
        float anchorX = ownerAnchored ? owner.MountedCenter.X : p.Center.X;
        float anchorY = ownerAnchored ? owner.MountedCenter.Y : p.Center.Y;
        float anchorZ = ownerAnchored ? TerrariumSystem.Player.Position.Z : GetZ(p);
        anchorCx = anchorX;
        anchorWorld = new Vector3(anchorX / 16f, -anchorY / 16f, anchorZ);
        float dx = target.Center.X - anchorX;
        float dz = (Enemy3D.GetZ(target) - anchorZ) * 16f;
        // Spinning flails orbit 360 degrees around the player, so check true 3D radial distance.
        if (p.aiStyle == ProjAIStyleID.Flail && p.ai[0] == 0f)
        {
            alongPx = MathF.Sqrt(dx * dx + dz * dz);
            selfAlongPx = 0f;
            return true;
        }
        float perp = MathF.Abs(dx * hz - dz * hx);
        float halfThick = Math.Clamp(target.width * 0.5f, 8f, 60f) + MathF.Max(14f, Enemy3D.ShotDepth(p) * 0.5f);
        alongPx = dx * hx + dz * hz;
        selfAlongPx = ownerAnchored
            ? (p.Center.X - anchorX) * hx + (GetZ(p) - anchorZ) * 16f * hz
            : 0f;
        return perp <= halfThick;
    }

    private static bool FriendlyColliding(On_Projectile.orig_Colliding orig, Projectile self, Rectangle mine, Rectangle target)
    {
        NPC npc = _damageNpc;
        if (npc == null || !npc.active)
            return orig(self, mine, target);
        if (FriendlyPlanar(self))
        {
            if (!FriendlyPlanarOverlaps(self, npc, out float alongPx, out float selfAlongPx, out float anchorCx, out Vector3 anchorWorld))
                return false;
            target.X = (int)(anchorCx + alongPx) - target.Width / 2;
            ref State s = ref States[self.whoAmI];
            float hx = s.HeadingX, hz = s.HeadingZ;
            if (hx == 0f && hz == 0f) { hx = 1f; hz = 0f; }
            float savedPosX = self.position.X;
            float savedVx = self.velocity.X;
            if (selfAlongPx != 0f)
            {
                self.position.X = anchorCx + selfAlongPx - self.width * 0.5f;
                mine.X = (int)self.position.X;
            }
            self.velocity.X = savedVx * hx + s.Vz * hz;

            bool outerPlane = _playerPlane;
            Vector3 outerAnchor = _pAnchor;
            float outerCx = _pCx, outerHx = _pHx, outerHz = _pHz;
            _playerPlane = true;
            _pAnchor = anchorWorld;
            _pCx = anchorCx;
            _pHx = hx;
            _pHz = hz;
            try { return orig(self, mine, target); }
            finally
            {
                _playerPlane = outerPlane;
                _pAnchor = outerAnchor;
                _pCx = outerCx;
                _pHx = outerHx;
                _pHz = outerHz;
                self.position.X = savedPosX;
                self.velocity.X = savedVx;
            }
        }
        return FriendlyDepthOverlaps(self, npc) && orig(self, mine, target);
    }

    private static Vector3 RealOrUnswung(float px, float py, int width, int height)
    {
        // When a swung NPC's box is passed to Collision.CanHit, resolve its real 3D center.
        for (int i = 0; i < _swungNpcCount; i++)
        {
            NPC n = Main.npc[SwungNpcIds[i]];
            if (n.width == width && n.height == height && MathF.Abs(n.Center.X - px) < 2f && MathF.Abs(n.Center.Y - py) < 2f)
                return new Vector3((SwungNpcX[i] + n.width * 0.5f) / 16f, -n.Center.Y / 16f, Enemy3D.GetZ(n));
        }
        return UnswungPlayer(px, py);
    }

    internal static void SetPlayerOrbDepth(int slot, float z)
    {
        if (slot < 0 || slot >= States.Length)
            return;
        States[slot] = new State
        {
            Set = true,
            PlayerShot = true,
            Homing = true,
            Z = Math.Clamp(z, 0f, World3D.Depth - 0.01f),
            HeadingX = 1f,
        };
    }

    private static bool TryCaptureOnHitOrbSpawn(Terraria.DataStructures.IEntitySource source, int slot)
    {
        NPC victim = (source as Terraria.DataStructures.EntitySource_OnHit)?.Victim as NPC ?? _damageNpc;
        if (victim == null || !victim.active)
            return false;
        Projectile p = Main.projectile[slot];
        if (!Friendly(p) && p.type is not (ProjectileID.SpiritHeal or ProjectileID.SpectreWrath or ProjectileID.VampireHeal))
            return false;
        SetPlayerOrbDepth(slot, Enemy3D.GetZ(victim));
        return true;
    }

    private static void InstallPlayerHooks()
    {
        On_Player.CanNPCBeHitByPlayerOrPlayerProjectile += (orig, self, npc, projectile) =>
        {
            if (In3D && self.whoAmI == Main.myPlayer)
            {
                if (projectile != null && projectile.friendly && !projectile.hostile
                    && projectile.owner == Main.myPlayer && Owns(projectile))
                {
                    _damageNpc = npc;
                    if (!FriendlyPlanar(projectile) && !FriendlyDepthOverlaps(projectile, npc))
                        return false;
                }
                else if (projectile == null && npc != null && npc.active)
                {
                    float dz = (Enemy3D.GetZ(npc) - TerrariumSystem.Player.Position.Z) * 16f;
                    if (self.inferno)
                    {
                        float dx = npc.Center.X - self.Center.X;
                        float dy = npc.Center.Y - self.Center.Y;
                        if (dx * dx + dy * dy + dz * dz > 200f * 200f)
                            return false;
                    }
                    else if (MathF.Abs(dz) > MathF.Max(200f, npc.width))
                    {
                        return false;
                    }
                }
            }
            return orig(self, npc, projectile);
        };

        On_NPC.CheckCatchNPC += (orig, n, hitbox, item, catcher, lavaProof) =>
        {
            if (In3D && catcher != null && catcher.whoAmI == Main.myPlayer && n != null && n.active)
            {
                Vector3 from = PlayerOrigin(catcher);
                Vector3 to = Enemy3D.GetWorldCenter(n);
                if (MathF.Abs(to.Z - from.Z) > 3.5f + n.width / 32f || !Enemy3D.InSight(from, to))
                    return false;
            }
            return orig(n, hitbox, item, catcher, lavaProof);
        };

        On_Player.GrabItems += (orig, self, i) =>
        {
            if (!In3D || i != Main.myPlayer || Main.item == null)
            {
                orig(self, i);
                return;
            }
            float playerZ = TerrariumSystem.Player.Position.Z;
            int count = Math.Min(Main.maxItems, Main.item.Length);
            for (int j = 0; j < count; j++)
            {
                Item it = Main.item[j];
                if (it == null || !it.active || it.IsAir)
                {
                    SavedItemValid[j] = false;
                    continue;
                }
                SavedItemValid[j] = true;
                SavedItemX[j] = it.position.X;
                float dx = it.Center.X - self.Center.X;
                float dz = (Item3D.GetZ(it) - playerZ) * 16f;
                float distXZ = MathF.Sqrt(dx * dx + dz * dz);
                float sign = dx < 0f ? -1f : 1f;
                it.position.X = self.Center.X + sign * distXZ - it.width * 0.5f;
            }
            try { orig(self, i); }
            finally
            {
                for (int j = 0; j < count; j++)
                {
                    if (!SavedItemValid[j])
                        continue;
                    SavedItemValid[j] = false;
                    Item it = Main.item[j];
                    if (it != null && it.active && !it.IsAir)
                    {
                        it.position.X = SavedItemX[j];
                        if (it.beingGrabbed)
                            Item3D.NudgeZ(j, playerZ, 0.25f);
                    }
                }
            }
        };

        On_Projectile.Damage += (orig, self) =>
        {
            NPC prev = _damageNpc;
            _damageNpc = null;
            bool inPlane = _swungNpcCount > 0 && _moving == self.whoAmI && Owns(self);
            try
            {
                if (inPlane) DamageFromAI(orig, self);
                else orig(self);
            }
            finally { _damageNpc = prev; }
        };

        On_Projectile.Kill += (orig, self) =>
        {
            if (In3D && Owns(self) && (States[self.whoAmI].PlayerShot || Friendly(self)) && !_playerPlane)
            {
                ref State s = ref States[self.whoAmI];
                float hx = s.HeadingX, hz = s.HeadingZ;
                if (hx == 0f && hz == 0f) { hx = 1f; hz = 0f; }
                bool outerPlane = _playerPlane;
                Vector3 outerAnchor = _pAnchor;
                float outerCx = _pCx, outerHx = _pHx, outerHz = _pHz;
                int spawnStart = _playerSpawnCount;
                _playerPlane = true;
                _pAnchor = new Vector3(self.Center.X / 16f, -self.Center.Y / 16f, GetZ(self));
                _pCx = self.Center.X;
                _pHx = hx;
                _pHz = hz;
                try
                {
                    orig(self);
                    TransformPlayerSpawns(spawnStart);
                }
                finally
                {
                    _playerPlane = outerPlane;
                    _pAnchor = outerAnchor;
                    _pCx = outerCx;
                    _pHx = outerHx;
                    _pHz = outerHz;
                    _playerSpawnCount = spawnStart;
                }
                return;
            }
            orig(self);
        };

        On_Projectile.PrepareBombToBlow += (orig, self) =>
        {
            orig(self);
            if (In3D && Owns(self) && !Main.dedServ)
            {
                float blast = Math.Clamp(self.width / 32f, 2.2f, 6.5f);
                RangedMagic3D.SpawnExplosionBurst(new Vector3(self.Center.X / 16f, -self.Center.Y / 16f, GetZ(self)), blast);
            }
        };

        On_NPC.CanBeChasedBy += (orig, self, attacker, ignoreDontTakeDamage) =>
        {
            if (In3D && _moving >= 0 && attacker is Projectile p && Main.projectile[_moving] == p && Friendly(p))
                States[_moving].Homing = true;
            return orig(self, attacker, ignoreDontTakeDamage);
        };

        On_NPC.StrikeNPC_HitInfo_bool_bool += (orig, self, hit, fromNet, noPlayerInteraction) =>
        {
            int dealt = orig(self, hit, fromNet, noPlayerInteraction);
            if (In3D && dealt > 0 && _moving >= 0 && _moving < Main.maxProjectiles)
            {
                Projectile p = Main.projectile[_moving];
                if (p.active && p.friendly && !p.hostile && p.owner == Main.myPlayer && Owns(p))
                {
                    Vector3 center = Enemy3D.GetWorldCenter(self);
                    Item3D.RecordDropHint(center.X, center.Y, center.Z);
                    if (hit.Knockback > 0.01f)
                    {
                        Vector3 dir = new(p.velocity.X, -p.velocity.Y, States[_moving].Vz);
                        if (dir.LengthSquared() < 0.01f)
                            dir = center - new Vector3(p.Center.X / 16f, -p.Center.Y / 16f, GetZ(p));
                        if (dir.LengthSquared() > 0.0001f)
                            dir = Vector3.Normalize(dir);
                        else
                            dir = Vector3.UnitX * hit.HitDirection;
                        Enemy3D.ApplyKnockback(self, dir * Math.Clamp(hit.Knockback * 1.2f, 1.5f, 8f) + Vector3.Up * 1.2f);
                    }
                }
            }
            return dealt;
        };

        // Melee3D swings swords in 3D; skip vanilla's 2D blade hitbox so projectile
        // swords do not double-hit or hit NPCs on another depth layer.
        On_Player.ItemCheck_MeleeHitNPCs += (orig, self, sItem, itemRectangle, originalDamage, knockBack) =>
        {
            if (In3D && self.whoAmI == Main.myPlayer && Melee3D.IsMeleeWeapon(sItem))
                return;
            orig(self, sItem, itemRectangle, originalDamage, knockBack);
        };

        // 3D voxel answers while a player weapon or projectile runs in its vertical plane.
        On_Collision.CanHit_Point_int_int_Point_int_int += (orig, a, aw, ah, b, bw, bh) =>
            !_playerPlane ? orig(a, aw, ah, b, bw, bh)
                : Enemy3D.InSight(UnswungPlayer(a.X + aw * 0.5f, a.Y + ah * 0.5f),
                    RealOrUnswung(b.X + bw * 0.5f, b.Y + bh * 0.5f, bw, bh));
        On_Collision.CanHitLine += (orig, a, aw, ah, b, bw, bh) =>
            !_playerPlane ? orig(a, aw, ah, b, bw, bh)
                : Enemy3D.InSight(UnswungPlayer(a.X + aw * 0.5f, a.Y + ah * 0.5f),
                    RealOrUnswung(b.X + bw * 0.5f, b.Y + bh * 0.5f, bw, bh));
        On_Collision.SolidTiles_Vector2_int_int += (orig, position, width, height) =>
            PlayerPlaneSolid(position, width, height, false, out bool hit) ? hit : orig(position, width, height);
        On_Collision.LaserScan += (orig, from, way, width, most, samples) =>
        {
            if (!_playerPlane)
            {
                orig(from, way, width, most, samples);
                return;
            }
            const float step = 8f;
            for (int i = 0; i < samples.Length; i++)
            {
                float frac = samples.Length > 1 ? i / (samples.Length - 1f) - 0.5f : 0f;
                Vector2 start = from + new Vector2(-way.Y, way.X) * (frac * width), next = start + way * step;
                Vector3 at = UnswungPlayer(start.X, start.Y), along = UnswungPlayer(next.X, next.Y) - at;
                float far = 0f;
                for (; far < most && !World3D.IsSolid((int)MathF.Floor(at.X), -(int)MathF.Floor(at.Y) - 1, (int)MathF.Floor(at.Z)); far += step)
                    at += along;
                samples[i] = MathF.Min(far, most);
            }
        };
        On_WorldGen.SolidTile2_int_int += (orig, i, j) =>
        {
            if (!_playerPlane)
                return orig(i, j);
            Vector3 at = UnswungPlayer(i * 16f + 8f, j * 16f + 8f);
            return World3D.IsSolid((int)MathF.Floor(at.X), j, (int)MathF.Floor(at.Z));
        };
        On_WorldGen.SolidTile_int_int_bool += (orig, i, j, noDoors) =>
        {
            if (!_playerPlane)
                return orig(i, j, noDoors);
            Vector3 at = UnswungPlayer(i * 16f + 8f, j * 16f + 8f);
            return World3D.IsSolid((int)MathF.Floor(at.X), j, (int)MathF.Floor(at.Z));
        };
    }
}
