using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;

namespace Terrarium3D;

// Off-Home falling block physics (sand, silt, slush, ebonsand, crimsand, pearlsand,
// shell pile, and modded TileID.Sets.Falling tiles). Reacts only to voxel edits near
// falling blocks: settled worlds do zero work and zero allocations.
public static class FallingBlocks3D
{
    private const int FrontierCap = 4096;

    public struct Block
    {
        public int Tx, Z;
        public ushort TileType;
        public float Y;   // tile center Y in Terraria pixels (+down)
        public float Vy;  // pixels per tick
        public int Damage;
        public bool StopOnPlatform;
        public byte NpcHitCooldown;
    }

    private static readonly Queue<(int Tx, int Ty, int Z)> _checkQueue = new();
    private static readonly HashSet<long> _inQueue = new();
    private static readonly List<Block> _active = new();
    private static readonly List<(NPC Npc, float Z, Rectangle Rect)> _npcTargets = new();

    public static int ActiveCount => _active.Count;
    public static int PendingCount => _checkQueue.Count;
    public static IReadOnlyList<Block> Active => _active;

    public static bool IsFallingTile(ushort type)
        => type < TileID.Sets.Falling.Length && TileID.Sets.Falling[type];

    public static void Reset()
    {
        _checkQueue.Clear();
        _inQueue.Clear();
        _active.Clear();
    }

    private static void Enqueue(int tx, int ty, int z)
    {
        if (ty < 1 || ty >= Main.maxTilesY - 2 || !World3D.InBounds(tx, ty, z))
            return;
        if (z == World3D.Home(tx, ty))
            return;
        long key = World3D.VoxelKey(tx, ty, z);
        if (_checkQueue.Count >= FrontierCap || !_inQueue.Add(key))
            return;
        _checkQueue.Enqueue((tx, ty, z));
    }

    // A voxel at (tx, ty, z) was mined or blasted: check whether the block directly above it can fall.
    public static void NotifyEdit(int tx, int ty, int z)
    {
        if (z != World3D.Home(tx, ty))
            Enqueue(tx, ty - 1, z);
    }

    // A block was placed at (tx, ty, z): if it is a falling tile with no support, schedule it to fall.
    public static void NotifyPlaced(int tx, int ty, int z, ushort tileType)
    {
        if (IsFallingTile(tileType) && z != World3D.Home(tx, ty))
            Enqueue(tx, ty, z);
    }

    private static bool AllowsFallFrom(int tx, int ty, int z)
    {
        if (World3D.IsSolid(tx, ty + 1, z) || World3D.IsPlatform(tx, ty + 1, z))
            return false;
        if (ty > 0)
        {
            if (Chest3D.TryFindAt(tx, ty - 1, z, out _) || Crafting3D.TryFindAt(tx, ty - 1, z, out _))
                return false;
            if (World3D.TryGetOverride(tx, ty - 1, z, out ushort aboveOv)
                && aboveOv < TileID.Sets.PreventsSandfall.Length && TileID.Sets.PreventsSandfall[aboveOv])
                return false;
        }
        return true;
    }

    public static void Step(Player local, Player3D player3D, int budget = 32)
    {
        if (_checkQueue.Count == 0 && _active.Count == 0)
            return;

        // Drain only cells already queued before this tick so stacked columns detach 1 tick apart.
        int toCheck = Math.Min(budget, _checkQueue.Count);
        for (int n = 0; n < toCheck; n++)
        {
            var (tx, ty, z) = _checkQueue.Dequeue();
            _inQueue.Remove(World3D.VoxelKey(tx, ty, z));
            if (z == World3D.Home(tx, ty))
                continue;
            if (!World3D.TryGetTileType(tx, ty, z, out ushort tileType) || !IsFallingTile(tileType))
                continue;
            if (!AllowsFallFrom(tx, ty, z))
                continue;

            World3D.DetachFallingVoxel(tx, ty, z);
            TileID.Sets.FallingBlockProjectileInfo info = tileType < TileID.Sets.FallingBlockProjectile.Length
                ? TileID.Sets.FallingBlockProjectile[tileType] : null;
            int dmg = info?.FallingProjectileDamage ?? 10;
            bool stopOnPlatform = info != null && info.FallingProjectileType >= 0
                && info.FallingProjectileType < ProjectileID.Sets.FallingBlockDoesNotFallThroughPlatforms.Length
                && ProjectileID.Sets.FallingBlockDoesNotFallThroughPlatforms[info.FallingProjectileType];

            _active.Add(new Block
            {
                Tx = tx,
                Z = z,
                TileType = tileType,
                Y = ty * 16f + 8f,
                Vy = 0.41f,
                Damage = dmg,
                StopOnPlatform = stopOnPlatform
            });
            Enqueue(tx, ty - 1, z);
        }

        // Advance active falling blocks with vanilla AI_010 gravity, entity contact damage, and stacking.
        _npcTargets.Clear();
        if (_active.Count > 0 && Main.npc != null)
        {
            for (int n = 0; n < Main.maxNPCs; n++)
            {
                NPC npc = Main.npc[n];
                if (npc == null || !npc.active || npc.friendly || npc.dontTakeDamage || npc.life <= 0)
                    continue;
                _npcTargets.Add((npc, Enemy3D.GetZ(npc), npc.getRect()));
            }
        }
        for (int i = _active.Count - 1; i >= 0; i--)
        {
            Block b = _active[i];
            b.Vy = MathF.Min(10f, b.Vy + 0.41f);
            b.Y += b.Vy;
            if (b.NpcHitCooldown > 0)
                b.NpcHitCooldown--;

            HitEntities(ref b, local, player3D);

            int bottomTy = (int)MathF.Floor((b.Y + 7.5f) / 16f);
            bool blocked = bottomTy >= Main.maxTilesY - 1
                || World3D.IsSolid(b.Tx, bottomTy, b.Z)
                || (b.StopOnPlatform && World3D.IsPlatform(b.Tx, bottomTy, b.Z));
            if (blocked)
            {
                int landTy = bottomTy - 1;
                bool canPlace = landTy >= 0 && landTy < Main.maxTilesY
                    && !World3D.IsSolid(b.Tx, landTy, b.Z)
                    && !World3D.IsPlatform(b.Tx, landTy, b.Z)
                    && !World3D.TryGetOverride(b.Tx, landTy, b.Z, out _)
                    && !Crafting3D.TryFindAt(b.Tx, landTy, b.Z, out _)
                    && !Chest3D.TryFindAt(b.Tx, landTy, b.Z, out _)
                    && !Door3D.TryFindAt(b.Tx, landTy, b.Z, out _);
                if (canPlace)
                    World3D.LandFallingVoxel(b.Tx, landTy, b.Z, b.TileType);
                else
                    Placing3D.Drop(b.Tx, Math.Max(0, landTy), b.Z, b.TileType);

                int last = _active.Count - 1;
                if (i < last) _active[i] = _active[last];
                _active.RemoveAt(last);
            }
            else
            {
                _active[i] = b;
            }
        }
    }

    private static void HitEntities(ref Block b, Player local, Player3D player3D)
    {
        float byTop = -(b.Y - 7f) / 16f;
        float byBot = -(b.Y + 7f) / 16f;

        if (local != null && player3D != null && !local.dead && !local.immune)
        {
            Vector3 pp = player3D.Position;
            bool overlap = pp.X + Player3D.HalfWidth > b.Tx && pp.X - Player3D.HalfWidth < b.Tx + 1f
                && pp.Z + Player3D.HalfWidth > b.Z && pp.Z - Player3D.HalfWidth < b.Z + 1f
                && pp.Y + Player3D.Height > byBot && pp.Y < byTop;
            if (overlap)
            {
                int mult = Main.masterMode ? 3 : Main.expertMode ? 2 : 1;
                local.Hurt(PlayerDeathReason.ByOther(3), b.Damage * 2 * mult, 0);
            }
        }

        if (b.NpcHitCooldown == 0 && _npcTargets.Count > 0)
        {
            Rectangle box = new(b.Tx * 16, (int)(b.Y - 7f), 16, 14);
            float bz = b.Z + 0.5f;
            for (int n = 0; n < _npcTargets.Count; n++)
            {
                var target = _npcTargets[n];
                if (!target.Npc.active || target.Npc.life <= 0 || MathF.Abs(target.Z - bz) > 0.85f)
                    continue;
                if (!box.Intersects(target.Rect))
                    continue;
                target.Npc.SimpleStrikeNPC(b.Damage, 0);
                b.NpcHitCooldown = 10;
                break;
            }
        }
    }
}
