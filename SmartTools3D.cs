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
