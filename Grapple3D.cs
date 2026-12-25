using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReLogic.Content;
using Terraria;
using Terraria.Audio;
using Terraria.GameContent;
using Terraria.GameInput;
using Terraria.ID;
using Terraria.ModLoader;

namespace Terrarium3D;

// Vanilla grappling hooks in 3D. Each hook is a real vanilla projectile, so hook counting and tML's
// grapple hooks see it; its depth and 3D motion live here. While 3D is on, Player.QuickGrapple and the
// hook's Projectile.Update are replaced by the ports below (Projectile.AI_007_GrapplingHooks and
// Player.GrappleMovement). Positions are in blocks (+Y up), speeds in vanilla px per update.
public static partial class Grapple3D
{
    private const float LatchHalf = 5f / 16f;   // AI_007 latches with a 10x10 px box
    private const float TeleportJump = 8f;      // blocks in one tick: no hook or pull moves that fast
    private const float AimReach = 80f;

    internal sealed class Hook
    {
        public Projectile Projectile;
        public int Type;
        public Vector3 Position, Velocity;      // blocks, blocks per update
        public Vector3 Head;                    // where an attached head is drawn
        public Vector3 Body;                    // the 3D player at the last update
        public (int X, int Y, int Z) Anchor;
        public bool Attached => Projectile.ai[0] == 2f;
    }

    private static readonly List<Hook> Hooks = new();
    private static readonly HashSet<(int, int, int)> Blacklist = new();
    private static string _warnedKey;
    private static readonly Func<Player, Item, bool> CanUseItem = typeof(Player)
        .GetMethod("ItemCheck_CheckCanUse", BindingFlags.NonPublic | BindingFlags.Instance)
        .CreateDelegate<Func<Player, Item, bool>>();

    internal static IReadOnlyList<Hook> Live
    {
        get
        {
            Prune();
            return Hooks;
        }
    }

    internal static void Reset()
    {
        Hooks.Clear();
        Blacklist.Clear();
        _warnedKey = null;
    }

    private static bool In3D(Player p) => TerrariumSystem.Active3D && !Main.gameMenu
        && Main.netMode == NetmodeID.SinglePlayer && p != null && p.whoAmI == Main.myPlayer;

    internal static Vector3 Center(Player3D body) => body.Position + new Vector3(0f, Player3D.Height * 0.5f, 0f);

    private static void Prune() => Hooks.RemoveAll(h => !h.Projectile.active || h.Projectile.type != h.Type);

    private static Hook Find(Projectile p)
    {
        foreach (Hook h in Hooks)
            if (h.Projectile == p && h.Type == p.type)
                return h;
        return null;
    }

    // Modded hooks with an AIType behave as that vanilla hook.
    private static int Kind(Projectile p) => p.ModProjectile is { AIType: > 0 } modded ? modded.AIType : p.type;

    internal static void InstallHooks()
    {
        // Vanilla still reads the Grapple key on the hidden player: whatever it is bound to lands here.
        On_Player.QuickGrapple += (orig, self) =>
        {
            if (In3D(self))
                Fire(self);
            else
                orig(self);
        };
        On_Projectile.Update += (orig, self, i) =>
        {
            if (!self.active || self.aiStyle != ProjAIStyleID.Hook || self.owner != Main.myPlayer)
            {
                orig(self, i);
                return;
            }
            Hook hook = Find(self);
            bool in3D = In3D(Main.player[self.owner]);
            if (hook != null && in3D)
                Step(hook);
            else if (hook != null || in3D)
                self.Kill(); // hooks do not cross between 2D and 3D
            else
                orig(self, i);
        };
    }

    // ------------------------------------------------------------------
    // Firing (Player.QuickGrapple)
    // ------------------------------------------------------------------

    private static void Fire(Player player)
    {
        if (player.frozen || player.tongued || player.webbed || player.stoned || player.dead || player.noItems)
            return;
        if (player.mount.Active)
            player.mount.Dismount(player);
        Item item = player.QuickGrapple_GetItemToUse();
        if (item == null || !CanUseItem(player, item))
            return;
        WarnKeyClash();
        Prune();
        int type = item.shoot;
        if (!(ProjectileLoader.CanUseGrapple(type, player) ?? UnderLimit(player, item)))
            return;
        UpdateBlacklist();
        SoundEngine.PlaySound(item.UseSound, player.position);
        if (ProjectileID.Sets.SingleGrappleHook[type])
            foreach (Projectile p in Owned(player))
                if (ProjectileID.Sets.SingleGrappleHook[p.type])
                    p.Kill();
        if (type is 256 or 652 && Count(player, type, type) > 1)
            Oldest(player, type)?.Kill();
        if (type == ProjectileID.DualHookBlue && Count(player, type, type) > 0)
            type = ProjectileID.DualHookRed;
        if (item.type == ItemID.LunarHook)
            type = NextLunar(player);
        ProjectileLoader.UseGrapple(player, ref type);

        Player3D body = TerrariumSystem.Player;
        if (Minecart3D.IsRiding)
        {
            // Vanilla dismounts the cart and keeps its speed.
            Vector3 velocity = body.Velocity;
            Minecart3D.Dismount(body, jumpOff: false);
            body.Velocity = velocity;
        }
        Vector3 center = Center(body);
        Vector3 dir = Aim(body, center, type);
        int index = Projectile.NewProjectile(player.GetSource_ItemUse(item), center.X * 16f, -center.Y * 16f,
            dir.X * item.shootSpeed, -dir.Y * item.shootSpeed, type, item.damage, item.knockBack, player.whoAmI);
        Projectile shot = Main.projectile[index];
        Hooks.RemoveAll(h => h.Projectile == shot);
        Hooks.Add(new Hook
        {
            Projectile = shot, Type = shot.type, Position = center, Velocity = dir * (item.shootSpeed / 16f),
            Head = center, Body = body.Position,
        });
        Hooks.Sort(static (a, b) => a.Projectile.whoAmI.CompareTo(b.Projectile.whoAmI)); // vanilla's grappling[] order
    }

    private static IEnumerable<Projectile> Owned(Player player)
    {
        for (int i = 0; i < Main.maxProjectiles; i++)
            if (Main.projectile[i] is { active: true } p && p.owner == player.whoAmI)
                yield return p;
    }

    private static int Count(Player player, int from, int to)
    {
        int count = 0;
        foreach (Projectile p in Owned(player))
            if (p.type >= from && p.type <= to)
                count++;
        return count;
    }

    private static Projectile Oldest(Player player, int type)
    {
        Projectile oldest = null;
        foreach (Projectile p in Owned(player))
            if ((type < 0 ? p.aiStyle == ProjAIStyleID.Hook : p.type == type) && (oldest == null || p.timeLeft < oldest.timeLeft))
                oldest = p;
        return oldest;
    }

    // Vanilla's per-hook rule for whether another one may be thrown.
    private static bool UnderLimit(Player player, Item item)
    {
        int type = item.shoot;
        if (type == 73)
            return Count(player, 73, 74) <= 1;
        if (type == 165)
            return Count(player, type, type) <= 8;
        if (type == 372)
            return Count(player, type, type) <= 2;
        if (type == 652)
            return Count(player, type, type) <= 1;
        if (item.type == ItemID.LunarHook)
        {
            int thrown = Count(player, 646, 649);
            bool attached = false;
            foreach (Projectile p in Owned(player))
                attached |= p.type is >= 646 and <= 649 && p.ai[0] == 2f;
            return !(thrown > 4 || !attached && thrown > 3);
        }
        foreach (Projectile p in Owned(player))
            if (p.type == type && p.ai[0] != 2f)
                return false; // still flying
        return true;
    }

    private static int NextLunar(Player player)
    {
        int last = -1, time = -1;
        foreach (Projectile p in Owned(player))
            if (p.type is >= 646 and <= 649 && (time == -1 || time < p.timeLeft))
                (last, time) = (p.type, p.timeLeft);
        return last is >= 646 and < 649 ? last + 1 : 646;
    }

    // The open cells around attached hooks: a new shot does not catch the same platform again.
    private static void UpdateBlacklist()
    {
        Blacklist.Clear();
        foreach (Hook h in Hooks)
        {
            if (!h.Attached)
                continue;
            var (x, y, z) = h.Anchor;
            for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
            for (int dz = -1; dz <= 1; dz++)
                if (!World3D.IsSolid(x + dx, y + dy, z + dz))
                    Blacklist.Add((x + dx, y + dy, z + dz));
        }
    }

    // From the player toward whatever is under the crosshair (or the diorama cursor).
    private static Vector3 Aim(Player3D body, Vector3 center, int type)
    {
        Vector3 eye = body.Position + new Vector3(0f, Player3D.EyeHeight, 0f);
        Vector3 look = new(-MathF.Sin(body.Yaw) * MathF.Cos(body.Pitch), MathF.Sin(body.Pitch),
            -MathF.Cos(body.Yaw) * MathF.Cos(body.Pitch));
        if (TerrariumSystem.DioramaMode)
        {
            TerrariumSystem.GetDioramaCamera(body, out eye, out Vector3 forward);
            Vector3 right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
            float tan = MathF.Tan(MathHelper.ToRadians(28f));
            look = Vector3.Normalize(forward
                + right * ((PlayerInput.MouseX - Main.screenWidth * 0.5f) * tan / Math.Max(1f, Main.screenWidth * 0.5f))
                - Vector3.UnitY * ((PlayerInput.MouseY - Main.screenHeight * 0.5f) * tan / Math.Max(1f, Main.screenHeight * 0.5f)));
        }
        else if (TerrariumSystem.ThirdPersonMode)
        {
            TerrariumSystem.GetChaseCamera(body, out Vector3 camera, out look);
            eye = camera + look * MathF.Max(0f, Vector3.Dot(center - camera, look));
        }
        Vector3 target = TerrariumSystem.DioramaMode && MathF.Abs(look.Z) > 1e-3f
            ? eye + look * ((center.Z - eye.Z) / look.Z)
            : eye + look * AimReach;
        for (float t = 0f; t < AimReach; t += 0.1f)
        {
            Vector3 point = eye + look * t;
            var (x, y, z) = Cell(point);
            if (TryGetVoxel(x, y, z, out ushort tile) && Holds(tile, type))
            {
                target = point;
                break;
            }
        }
        Vector3 dir = target - center;
        return dir.LengthSquared() > 1e-4f ? Vector3.Normalize(dir) : look;
    }

    // ------------------------------------------------------------------
    // One projectile tick (Projectile.Update + AI_007_GrapplingHooks)
    // ------------------------------------------------------------------

    private static void Step(Hook hook)
    {
        Projectile p = hook.Projectile;
        Player player = Main.player[p.owner];
        Player3D body = TerrariumSystem.Player;
        // Death, a 3D cart, or the player being moved elsewhere ends every hook.
        if (player.dead || player.stoned || player.webbed || player.frozen || Minecart3D.IsRiding
            || Vector3.DistanceSquared(body.Position, hook.Body) > TeleportJump * TeleportJump)
        {
            player.RemoveAllGrapplingHooks();
            return;
        }
        hook.Body = body.Position;
        for (int update = p.extraUpdates; update >= 0 && p.active; update--)
        {
            AI(hook, player, body);
            if (!p.active)
                break;
            if (!hook.Attached)
                hook.Position += hook.Velocity * (p.ignoreWater ? 1f : LiquidScale(hook.Position));
            p.Center = new Vector2(hook.Position.X * 16f, -hook.Position.Y * 16f);
            p.velocity = new Vector2(hook.Velocity.X, -hook.Velocity.Y) * 16f;
            if (--p.timeLeft <= 0)
                p.Kill();
        }
    }

    private static void AI(Hook hook, Player player, Player3D body)
    {
        Projectile p = hook.Projectile;
        int kind = Kind(p);
        Vector3 center = Center(body), to = center - hook.Position;
        float distance = to.Length() * 16f;
        p.rotation = MathF.Atan2(-to.Y, to.X) - 1.57f;
        Ambience(hook, center, kind);
        if (distance > 2500f)
        {
            p.Kill();
            return;
        }
        if (p.ai[0] == 0f)
        {
            float range = Range(kind);
            // Ranges are whole multiples of some launch speeds, where the unit aim vector's
            // rounding would otherwise turn the hook back a tick before vanilla's.
            if (range > 0f ? distance > range + 0.01f : ProjectileLoader.GrappleOutOfRange(distance, p))
                p.ai[0] = 1f;
            TryLatch(hook, player, body, kind);
        }
        else if (p.ai[0] == 1f)
        {
            float speed = RetreatSpeed(kind);
            ProjectileLoader.GrappleRetreatSpeed(p, player, ref speed);
            if (distance < 24f)
                p.Kill();
            else
                hook.Velocity = to * (speed / distance);
        }
        else if (p.ai[0] == 2f && !CanLatch(p, player, kind, hook.Anchor))
            p.ai[0] = 1f; // the block is gone
    }

    // AI_007's range in px, 0 when vanilla leaves it to ModProjectile.GrappleRange.
    private static float Range(int type) => type switch
    {
        13 or 396 or 865 => 300f,
        32 or 331 or 372 => 400f,
        73 or 74 => 440f,
        165 => 375f,
        256 => 350f,
        315 or 446 or 935 => 500f,
        322 or 332 or >= 646 and <= 649 => 550f,
        652 => 600f,
        >= 486 and <= 489 => 480f,
        >= 230 and <= 235 => 300 + (type - 230) * 30,
        753 => 420f,
        _ => 0f
    };

    private static float RetreatSpeed(int type) => type switch
    {
        32 or 753 => 15f,
        73 or 74 or 332 => 17f,
        315 or 446 => 20f,
        322 => 22f,
        >= 230 and <= 235 => 11f + (type - 230) * 0.75f,
        >= 486 and <= 489 => 18f,
        >= 646 and <= 649 or 652 => 24f,
        _ => 11f
    };

    private static (int X, int Y, int Z) Cell(Vector3 p)
        => ((int)MathF.Floor(p.X), -(int)MathF.Floor(p.Y) - 1, (int)MathF.Floor(p.Z));

    private static Vector3 Middle((int X, int Y, int Z) c) => new(c.X + 0.5f, -(c.Y + 0.5f), c.Z + 0.5f);

    // What fills this voxel: a block, a platform, something placed in 3D, or a rail / trunk on its prop layer.
    private static bool TryGetVoxel(int x, int y, int z, out ushort type)
    {
        type = 0;
        if (!World3D.InBounds(x, y, z))
            return false;
        Tile tile = Main.tile[x, y];
        if (!World3D.TryGetTileType(x, y, z, out type) && !World3D.TryGetPlatformType(x, y, z, out type)
            && !World3D.TryGetOverride(x, y, z, out type))
        {
            if (!tile.HasTile || Main.tileSolid[tile.TileType]
                || (int)MathF.Floor(World3D.GetPropZ(x, y, tile.TileType)) != z)
                return false;
            type = tile.TileType;
        }
        return !(tile.HasTile && tile.IsActuated && tile.TileType == type && !World3D.TryGetOverride(x, y, z, out _));
    }

    private static bool Holds(ushort tile, int hookType) => Main.tileSolid[tile] || tile == TileID.MinecartTrack
        || hookType == 865 && (TileID.Sets.IsATreeTrunk[tile] || tile == TileID.PalmTree);

    private static bool CanLatch(Projectile p, Player player, int kind, (int X, int Y, int Z) c)
    {
        if (!World3D.InBounds(c.X, c.Y, c.Z))
            return false;
        bool holds = TryGetVoxel(c.X, c.Y, c.Z, out ushort tile) && Holds(tile, kind);
        return ProjectileLoader.GrappleCanLatchOnTo(p, player, c.X, c.Y) ?? holds;
    }

    private static bool IsRailOrPlatform((int X, int Y, int Z) c)
        => TryGetVoxel(c.X, c.Y, c.Z, out ushort tile) && (tile == TileID.MinecartTrack || TileID.Sets.Platforms[tile]);

    // Hooks on a rail or platform keep the next ones two cells away from it.
    private static bool NextToRailHook((int X, int Y, int Z) c)
    {
        foreach (Hook h in Hooks)
            if (h.Projectile.active && h.Attached && Math.Abs(c.X - h.Anchor.X) <= 2 && Math.Abs(c.Y - h.Anchor.Y) <= 2
                && Math.Abs(c.Z - h.Anchor.Z) <= 2 && IsRailOrPlatform(h.Anchor) && IsRailOrPlatform(c))
                return true;
        return false;
    }

    private static void TryLatch(Hook hook, Player player, Player3D body, int kind)
    {
        Vector3 at = hook.Position;
        Vector3 along = hook.Velocity.LengthSquared() > 0f ? Vector3.Normalize(hook.Velocity) : Vector3.Zero;
        var (x0, y0, z0) = Cell(at - new Vector3(LatchHalf, -LatchHalf, LatchHalf));
        var (x1, y1, z1) = Cell(at + new Vector3(LatchHalf, -LatchHalf, LatchHalf));
        (int X, int Y, int Z) best = default;
        float first = float.MaxValue;
        for (int x = x0; x <= x1; x++)
        for (int y = y0; y <= y1; y++)
        for (int z = z0; z <= z1; z++)
        {
            var c = (x, y, z);
            float order = Vector3.Dot(Middle(c) - at, along); // the face the hook reaches first
            if (order < first && CanLatch(hook.Projectile, player, kind, c) && !Blacklist.Contains(c) && !NextToRailHook(c))
                (best, first) = (c, order);
        }
        if (first < float.MaxValue)
            Latch(hook, player, body, kind, best);
    }

    private static void Latch(Hook hook, Player player, Player3D body, int kind, (int X, int Y, int Z) c)
    {
        Projectile p = hook.Projectile;
        if (kind is 73 or 74)
        {
            foreach (Projectile other in Owned(player))
                if (other != p && other.aiStyle == ProjAIStyleID.Hook && other.ai[0] == 2f)
                    other.Kill();
        }
        else
        {
            int allowed = kind switch { 165 => 8, 256 or 372 => 2, 652 => 1, >= 646 and <= 649 => 4, _ => 3 };
            ProjectileLoader.NumGrappleHooks(p, player, ref allowed);
            int count = 0;
            foreach (Projectile other in Owned(player))
                if (other.aiStyle == ProjAIStyleID.Hook)
                    count++;
            if (count > allowed)
                Oldest(player, -1)?.Kill();
        }

        Vector3 target = Middle(c);
        Tile tile = Main.tile[c.X, c.Y];
        if (TryGetVoxel(c.X, c.Y, c.Z, out ushort type) && tile.HasTile && tile.TileType == type
            && WorldGen.GetTileVisualHitbox(c.X, c.Y) is { } box)
        {
            target.X = box.Center.X / 16f;
            target.Y = -box.Center.Y / 16f;
        }
        hook.Head = Surface(c, hook.Position - hook.Velocity * 2f, target);
        hook.Anchor = c;
        hook.Position = target;
        hook.Velocity = Vector3.Zero;
        p.ai[0] = 2f;
        p.damage = 0;
        SoundEngine.PlaySound(SoundID.Dig, new Vector2(c.X * 16, c.Y * 16));
        if (kind == ProjectileID.QueenSlimeHook)
        {
            body.GrappleTeleport(target);
            foreach (Hook h in Hooks)
                h.Body = body.Position;
        }
    }

    // Where the flight meets the voxel, a little outside it so the head sprite is not buried.
    private static Vector3 Surface((int X, int Y, int Z) c, Vector3 from, Vector3 to)
    {
        Vector3 d = to - from, min = new(c.X, -(c.Y + 1), c.Z);
        if (d.LengthSquared() < 1e-6f)
            return to;
        static float Entry(float start, float delta, float low)
            => delta == 0f ? 0f : ((delta > 0f ? low : low + 1f) - start) / delta;
        float t = Math.Clamp(MathF.Max(Entry(from.X, d.X, min.X), MathF.Max(Entry(from.Y, d.Y, min.Y), Entry(from.Z, d.Z, min.Z))), 0f, 1f);
        return from + d * t - Vector3.Normalize(d) * 0.35f;
    }

    // Lights, animation frames and cracked dungeon bricks, as in AI_007.
    private static void Ambience(Hook hook, Vector3 center, int kind)
    {
        Projectile p = hook.Projectile;
        var (x, y, z) = Cell(hook.Position);
        if (World3D.InBounds(x, y, z) && World3D.TryGetTileType(x, y, z, out ushort tile)
            && TileID.Sets.CrackedBricks[tile] && Main.rand.Next(16) == 0)
            World3D.MineBlock(x, y, z);
        if (kind == 446 && ++p.localAI[0] >= 28f)
            p.localAI[0] = 0f;
        if (kind == 652 && ++p.frameCounter >= 7)
        {
            p.frameCounter = 0;
            p.frame = (p.frame + 1) % Math.Max(1, Main.projFrames[p.type]);
        }
        Vector3 glow = kind switch
        {
            446 => new(0f, 0.4f, 0.3f),
            646 => new(0.7f, 0.5f, 0.1f),
            647 => new(0f, 0.6f, 0.7f),
            648 => new(0.6f, 0.2f, 0.6f),
            649 => new(0.6f, 0.6f, 0.9f),
            _ => Vector3.Zero
        };
        if (glow == Vector3.Zero)
            return;
        Lighting.AddLight(new Vector2(hook.Position.X, -hook.Position.Y) * 16f, glow);
        Lighting.AddLight(new Vector2(center.X, -center.Y) * 16f, glow);
    }

    // Liquids slow what moves through them, as in vanilla.
    private static float LiquidScale(Vector3 point) => !Liquid3D.IsPointSubmerged(point, out int type) ? 1f
        : type == LiquidID.Honey ? 0.25f : type == LiquidID.Shimmer ? 0.375f : 0.5f;

    // ------------------------------------------------------------------
    // The pull (Player.GetGrapplingForces), px per tick with +Y up
    // ------------------------------------------------------------------

    internal static bool TryGetPull(Player local, Player3D body, Vector3 input, out Vector3 pull)
    {
        pull = Vector3.Zero;
        if (!In3D(local))
            return false;
        Prune();
        Vector3 center = Center(body) * 16f, sum = Vector3.Zero;
        Projectile first = null;
        int count = 0;
        foreach (Hook hook in Hooks)
        {
            Projectile p = hook.Projectile;
            if (!hook.Attached || p.owner != local.whoAmI)
                continue;
            first ??= p;
            Vector3 point = hook.Position * 16f;
            sum += point;
            count++;
            sum += Offset(Kind(p), point, center, input);
            float x = sum.X, y = -sum.Y;
            ProjectileLoader.GrappleTargetPoint(p, local, ref x, ref y);
            (sum.X, sum.Y) = (x, -y);
        }
        if (count == 0)
            return false;
        float speed = first.type switch { 315 => 14f, 487 => 12f, >= 646 and <= 649 => 16f, _ => 11f };
        ProjectileLoader.GrapplePullSpeed(first, local, ref speed);
        pull = sum / count - center;
        float length = pull.Length();
        if (length > speed)
            pull *= speed / length;
        else if (length < 0.05f)
            pull = Vector3.Zero;
        return true;
    }

    // The hooks that do not simply pull to their anchor. `input` is the movement the player holds.
    private static Vector3 Offset(int kind, Vector3 point, Vector3 center, Vector3 input)
    {
        if (input.LengthSquared() > 1e-4f)
            input.Normalize();
        else
            input = Vector3.Zero;
        switch (kind)
        {
            case 446: // Anti-Gravity Hook: float on a ring around the anchor
                Vector3 away = center - point + input * 100f;
                return (away.LengthSquared() > 1e-4f ? Vector3.Normalize(away) : Vector3.Up) * 200f;
            case 652: // Static Hook: stay put, reel along the chain with the movement keys
                Vector3 toHook = point - center;
                Vector3 along = toHook.LengthSquared() > 1e-4f
                    ? Vector3.Normalize(toHook) * Vector3.Dot(Vector3.Normalize(toHook), input) : Vector3.Zero;
                float reel = Vector3.Dot(along, toHook) < 0f && toHook.Length() >= 600f ? 0f : 6f;
                return -toHook + along * reel;
            case 865: // Squirrel Hook: hang beside the trunk, on the side the player came from
                Vector3 side = center - point, abs = new(MathF.Abs(side.X), MathF.Abs(side.Y), MathF.Abs(side.Z));
                return abs.X >= abs.Y && abs.X >= abs.Z ? new Vector3(MathF.Sign(side.X) * 28f, 0f, 0f)
                    : abs.Y >= abs.Z ? new Vector3(0f, MathF.Sign(side.Y) * 28f, 0f)
                    : new Vector3(0f, 0f, MathF.Sign(side.Z) * 28f);
            default:
                return Vector3.Zero;
        }
    }

    // ------------------------------------------------------------------
    // Key clash
    // ------------------------------------------------------------------

    private static readonly (string Key, string Use)[] ModKeys =
    {
        ("W", "andar"), ("A", "andar"), ("S", "andar"), ("D", "andar"), ("Space", "pular"),
        ("LeftShift", "correr"), ("RightShift", "correr"), ("LeftControl", "descer"), ("C", "descer"),
        (TerrariumSystem.CameraKey().ToString(), "camera"), ("LeftAlt", "smart cursor"), ("Tab", "smart cursor"), ("F", "tocha rapida"),
        ("G", "voltar a camada do meio"), ("R", "montaria e carrinho"), ("X", "dash"),
        ("Up", "olhar"), ("Down", "olhar"), ("Left", "olhar"), ("Right", "olhar"),
        ("Mouse1", "atacar e minerar"), ("Mouse2", "usar e colocar blocos"),
    };

    // The first bound key that 3D mode also reads, with what it does there; null when none.
    internal static (string Key, string Use)? Clash(IEnumerable<string> bound, IEnumerable<string> toggle)
    {
        foreach (string key in bound)
        {
            foreach (var entry in ModKeys)
                if (entry.Key == key)
                    return entry;
            foreach (string other in toggle)
                if (other == key)
                    return (key, "alternar 2D/3D");
        }
        return null;
    }

    // Both keys stay as the player set them; this only says so.
    private static void WarnKeyClash()
    {
        if (PlayerInput.CurrentProfile?.InputModes is not { } modes
            || !modes.TryGetValue(InputMode.Keyboard, out var keys)
            || !keys.KeyStatus.TryGetValue("Grapple", out var bound))
            return;
        IEnumerable<string> toggle = Terrarium3D.Toggle3DKey?.GetAssignedKeys() ?? new List<string>();
        if (Clash(bound, toggle) is not { } clash || clash.Key == _warnedKey)
            return;
        _warnedKey = clash.Key;
        Main.NewText($"Gancho: a tecla {clash.Key} tambem faz \"{clash.Use}\" no modo 3D. As duas acoes acontecem juntas.", 255, 200, 90);
    }

    // ------------------------------------------------------------------
    // Drawing: vanilla's chain and head sprites, facing the camera
    // ------------------------------------------------------------------

    private readonly record struct ChainStyle(Asset<Texture2D> Texture, float Spacing = 0f, float Stop = 0f,
        int Frames = 1, float Offset = 0f, bool SkipFirst = false, Asset<Texture2D> Glow = null);

    // Main.DrawProj's chain per hook. Spacing 0 = the frame's height, Stop 0 = that plus 1.
    private static ChainStyle Chain(int type) => type switch
    {
        32 => new(TextureAssets.Chain5, 28f, 28f, Offset: -8f),
        73 => new(TextureAssets.Chain8, 12f, 25f),
        74 => new(TextureAssets.Chain9, 12f, 25f),
        165 => new(TextureAssets.Chain15, 24f, 25f),
        >= 230 and <= 235 => new(TextureAssets.GemChain[type - 229], 0f, 25f),
        256 => new(TextureAssets.Chain20, 26f, 26f),
        315 => new(TextureAssets.Chain28, 40f, 50f),
        322 => new(TextureAssets.Chain29, 22f, 22f),
        331 => new(TextureAssets.Chain30, 24f, 30f),
        332 => new(TextureAssets.Chain31, 16f, 30f, 4, Glow: TextureAssets.Chain32),
        372 => new(TextureAssets.Chain33),
        396 => new(TextureAssets.Chain35),
        403 => new(TextureAssets.Chain36),
        446 => new(TextureAssets.Extra[3], Frames: 4, Offset: 20f),
        >= 486 and <= 489 => new(TextureAssets.Chains[type - 486], Offset: type == 487 ? 8f : type == 489 ? 10f : 0f),
        >= 646 and <= 649 => new(TextureAssets.Chains[type - 646 + 8], Glow: TextureAssets.Chains[type - 646 + 12]),
        652 => new(TextureAssets.Chains[16]),
        753 => new(TextureAssets.Extra[95], 0f, 25f),
        865 => new(TextureAssets.Extra[154], 0f, 25f, SkipFirst: true),
        935 => new(TextureAssets.Extra[208], 0f, 8f, SkipFirst: true),
        _ => new(TextureAssets.Chain, 12f, 25f)
    };

    private static AlphaTestEffect _effect;
    private static readonly VertexPositionColorTexture[] Quad = new VertexPositionColorTexture[6];

    private static bool _underground;

    internal static void Draw(GraphicsDevice gd, Matrix view, Matrix projection, Player3D body, float lightFloor,
        float fogStart, float fogEnd, Vector3 fogColor, bool underground = false)
    {
        _underground = underground;
        Prune();
        if (Hooks.Count == 0)
            return;
        var blend = gd.BlendState;
        var depth = gd.DepthStencilState;
        var raster = gd.RasterizerState;
        var sampler = gd.SamplerStates[0];
        if (_effect == null || _effect.IsDisposed || _effect.GraphicsDevice != gd)
        {
            _effect?.Dispose();
            _effect = new AlphaTestEffect(gd) { VertexColorEnabled = true, AlphaFunction = CompareFunction.Greater };
        }
        _effect.View = view;
        _effect.Projection = projection;
        _effect.FogEnabled = true;
        _effect.FogStart = fogStart;
        _effect.FogEnd = fogEnd;
        _effect.FogColor = fogColor;
        gd.BlendState = BlendState.AlphaBlend;
        gd.DepthStencilState = DepthStencilState.Default;
        gd.RasterizerState = RasterizerState.CullNone;
        gd.SamplerStates[0] = SamplerState.PointClamp;
        try
        {
            Vector3 camera = Matrix.Invert(view).Translation;
            Vector3 center = Center(body);
            foreach (Hook hook in Hooks)
            {
                DrawChain(gd, hook, center, camera, lightFloor);
                DrawHead(gd, hook, center, camera, lightFloor);
            }
        }
        finally
        {
            gd.BlendState = blend;
            gd.DepthStencilState = depth;
            gd.RasterizerState = raster;
            gd.SamplerStates[0] = sampler;
        }
    }

    internal static void Dispose()
    {
        _effect?.Dispose();
        _effect = null;
    }

    private static Texture2D Load(Asset<Texture2D> asset)
    {
        if (asset == null)
            return null;
        if (!asset.IsLoaded)
            try { Main.Assets.Request<Texture2D>(asset.Name, AssetRequestMode.ImmediateLoad); }
            catch { return null; }
        return asset.IsLoaded ? asset.Value : null;
    }

    private static Color Shade(Vector3 p, float floor)
    {
        Color c = World3D.GetTileLight((int)MathF.Floor(p.X), (int)MathF.Floor(-p.Y), floor, _underground);
        return CaveLight3D.WarmLive(c, p.X, p.Y, p.Z);
    }

    // Centres of the links from the hook toward the player, with vanilla's spacing in px.
    internal static List<Vector3> Links(Vector3 hook, Vector3 player, float spacing, float stop, float offset = 0f)
    {
        var links = new List<Vector3>();
        Vector3 to = player - hook;
        if (spacing <= 0f || to.LengthSquared() < 1e-6f)
            return links;
        Vector3 dir = Vector3.Normalize(to), at = hook + dir * (offset / 16f);
        while (Vector3.Dot(player - at, dir) * 16f >= stop && links.Count < 400)
        {
            at += dir * (spacing / 16f);
            links.Add(at);
        }
        return links;
    }

    private static void DrawChain(GraphicsDevice gd, Hook hook, Vector3 center, Vector3 camera, float floor)
    {
        Projectile p = hook.Projectile;
        ChainStyle style = Chain(p.type);
        Texture2D texture = Load(style.Texture);
        if (texture == null)
            return;
        Texture2D glow = Load(style.Glow);
        int height = texture.Height / style.Frames;
        float spacing = style.Spacing > 0f ? style.Spacing : height;
        float stop = style.Stop > 0f ? style.Stop : height + 1f;
        float offset = style.Offset > 0f ? style.Offset - height * 0.5f : style.Offset;
        Vector3 from = hook.Attached ? hook.Head : hook.Position;
        Vector3 dir = center - from;
        if (dir.LengthSquared() < 1e-6f)
            return;
        dir.Normalize();
        List<Vector3> links = Links(from, center, spacing, stop, offset);
        for (int i = style.SkipFirst ? 1 : 0; i < links.Count; i++)
        {
            Vector3 toCamera = Vector3.Normalize(camera - links[i]);
            Vector3 side = Vector3.Cross(dir, toCamera);
            if (side.LengthSquared() < 1e-6f)
                continue;
            side.Normalize();
            Vector3 down = dir;
            if (p.type == 256) // its link sprite is drawn on the diagonal
            {
                Matrix turn = Matrix.CreateFromAxisAngle(toCamera, 0.785f);
                side = Vector3.TransformNormal(side, turn);
                down = Vector3.TransformNormal(down, turn);
            }
            int frame = p.type == 332 ? i % 4 : p.type == 446 ? (int)p.localAI[0] / 7 : 0;
            Rectangle source = new(0, height * Math.Min(frame, style.Frames - 1), texture.Width, height);
            Vector3 right = -side * (texture.Width / 32f), up = -down * (height / 32f);
            Color shade = p.type == 488 || p.type is >= 646 and <= 649 ? Color.White : Shade(links[i], floor);
            DrawQuad(gd, texture, source, links[i], right, up, shade);
            if (glow != null)
            {
                // Premultiplied colour with no alpha adds light, as in vanilla's draw.
                _effect.AlphaFunction = CompareFunction.Always;
                gd.DepthStencilState = DepthStencilState.DepthRead;
                DrawQuad(gd, glow, source, links[i], right, up, new Color(200, 200, 200, 0));
                _effect.AlphaFunction = CompareFunction.Greater;
                gd.DepthStencilState = DepthStencilState.Default;
            }
        }
    }

    private static void DrawHead(GraphicsDevice gd, Hook hook, Vector3 center, Vector3 camera, float floor)
    {
        Projectile p = hook.Projectile;
        Main.instance?.LoadProjectile(p.type);
        Texture2D texture = Load(TextureAssets.Projectile[p.type]);
        if (texture == null)
            return;
        Vector3 at = hook.Attached ? hook.Head : hook.Position;
        Vector3 toCamera = Vector3.Normalize(camera - at);
        // The sprite points away from the player, like the 2D rotation.
        Vector3 away = at - center;
        Vector3 up = away - toCamera * Vector3.Dot(away, toCamera);
        if (up.LengthSquared() < 1e-6f)
            up = Vector3.Up - toCamera * toCamera.Y;
        if (up.LengthSquared() < 1e-6f)
            up = Vector3.UnitX;
        up.Normalize();
        Vector3 right = Vector3.Normalize(Vector3.Cross(up, toCamera));
        int frames = Math.Max(1, Main.projFrames[p.type]), height = texture.Height / frames;
        Rectangle source = new(0, height * Math.Clamp(p.frame, 0, frames - 1), texture.Width, height);
        Color shade = p.type is >= 646 and <= 649 ? Color.White : Shade(at, floor);
        DrawQuad(gd, texture, source, at, right * (texture.Width * p.scale / 32f), up * (height * p.scale / 32f), shade);
    }

    private static void DrawQuad(GraphicsDevice gd, Texture2D texture, Rectangle source, Vector3 at,
        Vector3 right, Vector3 up, Color color)
    {
        float u0 = source.Left / (float)texture.Width, u1 = source.Right / (float)texture.Width;
        float v0 = source.Top / (float)texture.Height, v1 = source.Bottom / (float)texture.Height;
        Quad[0] = Quad[3] = new(at - right - up, color, new Vector2(u0, v1));
        Quad[1] = new(at + right - up, color, new Vector2(u1, v1));
        Quad[2] = Quad[4] = new(at + right + up, color, new Vector2(u1, v0));
        Quad[5] = new(at - right + up, color, new Vector2(u0, v0));
        _effect.Texture = texture;
        foreach (EffectPass pass in _effect.CurrentTechnique.Passes)
        {
            pass.Apply();
            gd.DrawUserPrimitives(PrimitiveType.TriangleList, Quad, 0, 2);
        }
    }
}

public sealed class Grapple3DSystem : ModSystem
{
    public override void Load()
    {
        if (!Main.dedServ)
            Grapple3D.InstallHooks();
    }

    public override void OnWorldLoad() => Grapple3D.Reset();
    public override void OnWorldUnload() => Grapple3D.Reset();

    public override void Unload()
    {
        if (!Main.dedServ)
            Main.QueueMainThreadAction(Grapple3D.Dispose);
    }
}

public partial class Player3D
{
    private bool _grappleFling; // released from a hook: keeps its momentum until landing
    private bool GrappleFling => _grappleFling && !OnGround;

    // One 1/60 s tick of Player.GrappleMovement and collision; false when no hook holds.
    private bool MoveGrappled(float dt, Player local, Vector3 wish, bool jump, bool down, bool up)
    {
        _grappleFling &= !OnGround;
        Vector3 input = new(wish.X, (up ? 1f : 0f) - (down ? 1f : 0f), wish.Z);
        if (local == null || !Grapple3D.TryGetPull(local, this, input, out Vector3 pull))
            return false;
        if (local.mount.Active)
            local.mount.Dismount(local);

        _coyoteTimer = _dashTimer = _extraJumpThrustTimer = 0f;
        _jumpTicks = _rocketDelay = 0;
        IsBootRunning = _grappleFling = _canRocket = _rocketRelease = false;
        // Player.RefreshMovementAbilities: flight time and double jumps come back.
        _wingsLogic = local.wingsLogic;
        _wingTime = _wingTimeMax = _wingsLogic > 0 ? local.wingTimeMax : 0;
        _rocketBoots = local.rocketBoots;
        _rocketTime = _rocketTimeMax = local.rocketTimeMax;
        RefreshExtraJumps(local);

        Velocity = pull * Px;
        if (!jump)
            _releaseJump = true;
        else if (_releaseJump)
        {
            _releaseJump = false;
            if (pull.Y == 0f && !down)
            {
                Velocity.Y = Player.jumpSpeed * Px;
                _jumpTicks = Player.jumpHeight / 2;
            }
            else
                Velocity.Y -= 0.01f * Px;
            _grappleFling = true;
            local.RemoveAllGrapplingHooks();
        }
        _prevJump = jump;

        // Platforms are passed through (no TryLandOnPlatform), as vanilla does while grappling.
        float move = dt * (local.ignoreWater || local.merman ? 1f : LiquidSpeed());
        bool wasOnGround = OnGround;
        Move(ref Velocity.X, move, axis: 0, wasOnGround);
        Move(ref Velocity.Z, move, axis: 2, wasOnGround);
        Move(ref Velocity.Y, move, axis: 1, wasOnGround);
        if (Main.maxTilesX > 0)
            Position.X = Math.Clamp(Position.X, HalfWidth, Main.maxTilesX - HalfWidth);
        Position.Z = Math.Clamp(Position.Z, HalfWidth, World3D.Depth - HalfWidth);
        _fallPeakY = Position.Y; // no fall damage from before the hook
        return true;
    }

    private float LiquidSpeed() => !Liquid3D.IsPlayerInLiquid(this, out int type) ? 1f
        : type == LiquidID.Honey ? 0.25f : type == LiquidID.Shimmer ? 0.375f : 0.5f;

    // Player.DoQueenSlimeHookTeleport: up to 150 steps of 12 px toward the anchor, stopping at walls.
    internal void GrappleTeleport(Vector3 target)
    {
        Vector3 velocity = Velocity;
        for (int i = 0; i < 150; i++)
        {
            Vector3 to = target - Grapple3D.Center(this);
            float distance = to.Length();
            if (distance < 0.01f)
                break;
            Velocity = to * MathF.Min(1f, 0.75f / distance);
            Move(ref Velocity.X, 1f, axis: 0, false);
            Move(ref Velocity.Z, 1f, axis: 2, false);
            Move(ref Velocity.Y, 1f, axis: 1, false);
        }
        Velocity = velocity;
        _fallPeakY = Position.Y;
    }
}
