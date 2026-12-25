using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace Terrarium3D
{
    // Vanilla's Auto Select (hold Shift) and Smart Cursor (Ctrl), answered by the 3D crosshair instead of
    // the mouse on the 2D map. The keys, the toggle and the choice of item stay vanilla's own.
    internal static class SmartTools3D
    {
        // Player.SmartSelect_GetToolStrategy's numbers.
        internal const int Hammer = 1, Axe = 2, Pickaxe = 3, WetLight = 4, FarLight = 5, Extractinator = 7;
        // Vanilla's smart cursor keeps torches this far apart.
        internal const int TorchSpacing = 8;
        private const float SnapReach = 2f;

        private delegate void PickTool(Player player, int tx, int ty, int strategy, bool wetTile);

        private static readonly PickTool VanillaPickTool = typeof(Player)
            .GetMethod("SmartSelect_PickToolForStrategy", BindingFlags.NonPublic | BindingFlags.Instance)
            .CreateDelegate<PickTool>();

        private static readonly List<Point3> Torches = new();

        internal readonly record struct Point3(int X, int Y, int Z);

        // Holds the tool for what the crosshair is on. keepTool: the attack button is down, so the gap left by
        // a broken block does not swap the pickaxe for a torch in the middle of digging.
        internal static void Select(Player player, int tx, int ty, int strategy, bool keepTool)
        {
            bool light = strategy is WetLight or FarLight;
            if (light && keepTool && player.nonTorch >= 0)
                return;
            VanillaPickTool(player, tx, ty, strategy, strategy == WetLight);
        }

        internal static bool IsTorch(Item item) => item is { IsAir: false, createTile: >= TileID.Dirt }
            && item.createTile < TileID.Sets.Torch.Length && TileID.Sets.Torch[item.createTile];

        // The torch in hand, else the first in the bag, like vanilla; under water only the ones that stay lit.
        internal static Item FindTorch(Player player, bool wet)
        {
            bool Fits(Item item) => IsTorch(item) && (!wet || ItemID.Sets.WaterTorches[item.type]);
            if (Fits(player.HeldItem))
                return player.HeldItem;
            for (int i = 0; i < 50; i++)
                if (Fits(player.inventory[i]))
                    return player.inventory[i];
            return null;
        }

        internal static bool DrownsAt(Item item, int tx, int ty, int z)
            => IsTorch(item) && !ItemID.Sets.WaterTorches[item.type] && World3D.InBounds(tx, ty, z)
                && z == World3D.Home(tx, ty) && Main.tile[tx, ty].LiquidAmount > 0;

        // The frame row a torch at this cell is drawn and lit with.
        internal static int TorchStyle(int tx, int ty, int z)
        {
            Tile tile = Main.tile[tx, ty];
            if (z == World3D.HomeOf(tx, ty) && tile.HasTile && tile.TileType == TileID.Torches)
                return tile.TileFrameY / 22;
            int item = Placing3D.PlacedItem(tx, ty, z);
            return item > 0 && ContentSamples.ItemsByType.TryGetValue(item, out Item torch) ? torch.placeStyle : 0;
        }

        // The yellow of vanilla's Smart Cursor square.
        internal static readonly Color Yellow = new(255, 235, 60);

        // The blocks in the way of the tunnel being dug, the next one first. Empty when it is not digging.
        internal static readonly List<Point3> Tunnel = new();
        private static Point3 _next;

        // Vanilla looks from every tile of the player's front to the mouse and takes the nearest block in the way,
        // so what it digs is always as big as the player. Here the body itself is moved along the crosshair's line.
        // A direction under a third of the main one counts as straight, as in vanilla.
        internal static bool FindDigCell(Player3D body, Vector3 eye, Vector3 dir, float reach, out Raycast3D.HitResult next)
        {
            const float gap = 0.02f, step = 0.1f;
            next = default;
            Tunnel.Clear();
            float main = MathF.Max(MathF.Abs(dir.X), MathF.Max(MathF.Abs(dir.Y), MathF.Abs(dir.Z)));
            Vector3 way = new(Straight(dir.X), Straight(dir.Y), Straight(dir.Z));
            if (way == Vector3.Zero)
                return false;
            way.Normalize();
            float Straight(float part) => MathF.Abs(part) * 3f < main ? 0f : part;

            Vector3 feet = body.Position;
            if (way.Y == 0f && body.OnGround)
                feet.Y = MathF.Round(feet.Y); // on a ramp the floor still ends at a whole block
            int first = 0;
            for (float t = 0f; t <= reach; t += step)
            {
                Vector3 at = feet + way * t;
                for (int ty = (int)MathF.Floor(-at.Y - Player3D.Height + gap); ty <= (int)MathF.Floor(-at.Y - gap); ty++)
                for (int tx = (int)MathF.Floor(at.X - Player3D.HalfWidth + gap); tx <= (int)MathF.Floor(at.X + Player3D.HalfWidth - gap); tx++)
                for (int tz = (int)MathF.Floor(at.Z - Player3D.HalfWidth + gap); tz <= (int)MathF.Floor(at.Z + Player3D.HalfWidth - gap); tz++)
                {
                    var cell = new Point3(tx, ty, tz);
                    if (World3D.InBounds(tx, ty, tz) && World3D.IsSolid(tx, ty, tz) && !Tunnel.Contains(cell)
                        && Vector3.Distance(Centre(cell), eye) <= reach + 0.5f
                        && (tz != World3D.Home(tx, ty) || WorldGen.CanKillTile(tx, ty)))
                        Tunnel.Add(cell);
                }
                if (first == 0)
                    first = Tunnel.Count; // what the body meets first
            }
            if (first == 0)
                return false;

            // Of those the nearest; but a block already begun is finished, for its cracks are lost otherwise.
            Vector3 middle = feet + Vector3.Up * (Player3D.Height * 0.5f);
            int best = Tunnel.IndexOf(_next);
            if (best < 0 || best >= first)
            {
                best = 0;
                for (int i = 1; i < first; i++)
                    if (Vector3.DistanceSquared(Centre(Tunnel[i]), middle) < Vector3.DistanceSquared(Centre(Tunnel[best]), middle))
                        best = i;
            }
            _next = Tunnel[best];
            (Tunnel[0], Tunnel[best]) = (Tunnel[best], Tunnel[0]);
            bool alongX = MathF.Abs(way.X) >= MathF.Abs(way.Y) && MathF.Abs(way.X) >= MathF.Abs(way.Z), alongY = !alongX && MathF.Abs(way.Y) >= MathF.Abs(way.Z);
            next = new Raycast3D.HitResult(_next.X, _next.Y, _next.Z, alongX ? -Math.Sign(way.X) : 0, alongY ? -Math.Sign(way.Y) : 0,
                alongX || alongY ? 0 : -Math.Sign(way.Z), Vector3.Distance(eye, Centre(_next)));
            return true;
        }

        // Aiming past an edge builds onto it: the empty cell against the world nearest the crosshair's line.
        internal static bool FindBuildCell(Vector3 eye, Vector3 dir, float reach, Player3D body, bool platform, out Point3 cell)
        {
            cell = default;
            float best = SnapReach * SnapReach;
            foreach (Point3 at in Reachable(eye, reach))
            {
                Vector3 to = Centre(at) - eye;
                float along = Vector3.Dot(to, dir);
                if (along < 0.5f || along > reach)
                    continue;
                float off = (to - dir * along).LengthSquared() + along * 0.001f;
                if (off >= best || !IsEmpty(at) || !body.CanPlaceAt(at.X, at.Y, at.Z)
                    || !(Touches(at, below: true, above: true) || platform && TouchesPlatform(at)))
                    continue;
                best = off;
                cell = at;
            }
            return best < SnapReach * SnapReach;
        }

        // The spot nearest the crosshair that can hold a torch, in sight, and is not already lit by another.
        internal static bool FindTorchCell(Vector3 eye, Vector3 dir, float reach, out Point3 cell)
        {
            cell = default;
            Vector3 aim = eye + dir * (Raycast3D.Cast(eye, dir, reach, out Raycast3D.HitResult hit) ? hit.Distance : reach);
            World3D.CollectTorches((int)MathF.Floor(eye.X), (int)MathF.Floor(-eye.Y), (int)MathF.Ceiling(reach) + TorchSpacing + 1, Torches);
            float best = float.MaxValue;
            foreach (Point3 at in Reachable(eye, reach))
            {
                float off = Vector3.DistanceSquared(Centre(at), aim);
                if (off >= best || !IsEmpty(at) || !Touches(at, below: true, above: false) || NearTorch(at))
                    continue;
                Vector3 to = Centre(at) - eye;
                float distance = to.Length();
                if (distance > 0.01f && Raycast3D.Cast(eye, to / distance, distance, out _))
                    continue;
                best = off;
                cell = at;
            }
            return best < float.MaxValue;
        }

        private static bool NearTorch(Point3 at)
        {
            foreach (Point3 torch in Torches)
                if (Math.Abs(torch.X - at.X) <= TorchSpacing && Math.Abs(torch.Y - at.Y) <= TorchSpacing
                    && Math.Abs(torch.Z - at.Z) <= TorchSpacing)
                    return true;
            return false;
        }

        private static IEnumerable<Point3> Reachable(Vector3 eye, float reach)
        {
            int r = (int)MathF.Ceiling(reach), x = (int)MathF.Floor(eye.X), y = (int)MathF.Floor(-eye.Y), z = (int)MathF.Floor(eye.Z);
            for (int tx = x - r; tx <= x + r; tx++)
            for (int ty = y - r; ty <= y + r; ty++)
            for (int tz = z - r; tz <= z + r; tz++)
            {
                var at = new Point3(tx, ty, tz);
                if (World3D.InBounds(tx, ty, tz) && Vector3.DistanceSquared(Centre(at), eye) <= reach * reach)
                    yield return at;
            }
        }

        private static Vector3 Centre(Point3 at) => new(at.X + 0.5f, -at.Y - 0.5f, at.Z + 0.5f);

        private static bool IsEmpty(Point3 at) => !World3D.IsSolid(at.X, at.Y, at.Z)
            && !World3D.IsPlatform(at.X, at.Y, at.Z) && !World3D.TryGetOverride(at.X, at.Y, at.Z, out _);

        private static bool Touches(Point3 at, bool below, bool above)
            => World3D.IsSolid(at.X - 1, at.Y, at.Z) || World3D.IsSolid(at.X + 1, at.Y, at.Z)
                || World3D.IsSolid(at.X, at.Y, at.Z - 1) || World3D.IsSolid(at.X, at.Y, at.Z + 1)
                || below && World3D.IsSolid(at.X, at.Y + 1, at.Z) || above && World3D.IsSolid(at.X, at.Y - 1, at.Z);

        private static bool TouchesPlatform(Point3 at)
            => World3D.IsPlatform(at.X - 1, at.Y, at.Z) || World3D.IsPlatform(at.X + 1, at.Y, at.Z)
                || World3D.IsPlatform(at.X, at.Y, at.Z - 1) || World3D.IsPlatform(at.X, at.Y, at.Z + 1);
    }
}
