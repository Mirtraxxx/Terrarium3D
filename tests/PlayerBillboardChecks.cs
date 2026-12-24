using System;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using static Terrarium3D.PlayerBillboard3D;

namespace Terrarium3D.Tests;

internal static class PlayerBillboardChecks
{
    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    private static Player NewPlayer()
    {
        Headless.Init();
        Reset();
        return new Player { active = true, direction = -1 };
    }

    public static void Direction()
    {
        var chase = new Vector3(0, -0.2f, -1);
        TerrariumSystem.GetDioramaCamera(new Player3D { Position = new(0, 0, 32) }, out _, out Vector3 diorama);
        Require(Facing(-MathHelper.PiOver2, chase, 0, 0) == 1, "chase");
        Require(Facing(-MathHelper.PiOver2, diorama, 1, 1) == -1, "diorama reversal");
        Require(Facing(MathHelper.TwoPi - 0.3f, chase, -1, 0) == 1, "wrap");
        Require(Facing(0.079f, chase, 1, -1) == 1 && Facing(-0.079f, chase, -1, 1) == -1, "hysteresis");
        Require(Facing(0, chase, 0, -1) == -1 && Facing(0, chase, 0, 0) == 1, "fallback");
    }

    // The plane turns towards the heading without ever showing less than the
    // limit allows, snapping, or flipping back and forth.
    public static void Plane()
    {
        foreach (float limit in new[] { 45f, 60f, 80f, TurnLimit })
        {
            float max = MathHelper.ToRadians(limit), narrowest = MathF.Cos(max) - 0.0001f;
            int facing = 0;
            float angle = 0f;
            Vector3 View(float yaw) => new(-MathF.Sin(yaw), 0, -MathF.Cos(yaw));
            void Look(float heading, float camera)
            {
                float before = angle;
                bool fresh = facing == 0;
                Vector3 view = View(camera), right = Turn(heading, view, limit, 1, ref facing, ref angle, 1);
                float shown = Math.Abs(Vector3.Dot(right, Renderer3D.BillboardRight(view)));
                Require(shown >= narrowest && Math.Abs(right.Y) < 0.0001f, $"{limit}: shows {shown} of the width");
                Require(fresh || Math.Abs(angle - before) <= 0.4f * max + 0.0001f, $"{limit}: snapped {before} -> {angle}");
            }

            // Seen from the camera's side of things: whole sideways, turned to the limit away.
            Look(-MathHelper.PiOver2, 0);
            Require(Math.Abs(angle) < 0.01f && facing == 1, $"{limit}: sideways {angle}");
            facing = 0;
            Look(0, 0);
            Require(Math.Abs(Math.Abs(angle) - max) < 0.01f, $"{limit}: walking away turned {MathHelper.ToDegrees(angle)}");

            for (int h = 0; h < 360; h += 15)
            {
                float heading = MathHelper.ToRadians(h);
                facing = 0;
                Look(heading, 0);
                int flips = 0;
                for (int c = 1; c <= 720; c++) // two orbits, counting the second
                {
                    int was = facing;
                    Look(heading, MathHelper.ToRadians(c));
                    if (c > 360 && facing != was) flips++;
                }
                Require(flips == 2, $"{limit}: heading {h} mirrored {flips} times in one orbit");

                // Trembling over the camera axis, or where the limit is reached,
                // mirrors once at most: never back and forth.
                foreach (float around in new[] { 0f, 180f, 90f - limit, 90f + limit, 270f - limit, 270f + limit })
                {
                    float centre = heading + MathHelper.ToRadians(around);
                    for (int i = 0; i < 20; i++) Look(heading, centre);
                    int mirrored = 0, turns = 0, turned = Math.Sign(angle);
                    for (int i = 0; i < 40; i++)
                    {
                        int was = facing;
                        Look(heading, centre + MathHelper.ToRadians(i % 2 == 0 ? 10 : -10));
                        if (facing != was) mirrored++;
                        if (Math.Abs(angle) >= 0.5f * max && Math.Sign(angle) != turned) { turns++; turned = Math.Sign(angle); }
                    }
                    Require(mirrored <= 1 && turns <= 1, $"{limit}: heading {h} flips back and forth {around} degrees round");
                }
            }
        }
    }

    public static void Walk()
    {
        var body = new Player3D { OnGround = true };
        int[] Rows(Vector3 velocity)
        {
            Reset();
            body.Velocity = velocity;
            int[] rows = new int[80];
            for (int i = 0; i < rows.Length; i++) rows[i] = Tick(body, null, false);
            return rows;
        }
        int[] x = Rows(new(10, 0, 0));
        Require(x.AsSpan().SequenceEqual(Rows(new(0, 0, 10))) && x.AsSpan().SequenceEqual(Rows(new(6, 0, 8))), "planar cadence");
        Require(x[0] == 7 && x[2] == 8 && Array.IndexOf(x, 19) >= 0, "walk cycle");
        body.Velocity = Vector3.Zero;
        Require(Tick(body, null, false) == 0, "stand");
        body.OnGround = false;
        Require(Tick(body, null, false) == 5 && Tick(body, null, true) == 0, "apex/rider");
        body.OnGround = true;
        body.Velocity = Vector3.UnitZ;
        Require(Tick(body, null, false) == 7, "landing");
    }

    public static void Wings()
    {
        Player p = NewPlayer();
        var model = new Player3D();
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        typeof(Player3D).GetField("_wingFrame", flags).SetValue(model, 3);
        typeof(Player3D).GetField("_wingFrameCounter", flags).SetValue(model, 2);
        var fuel = typeof(Player3D).GetField("_wingTime", flags);
        fuel.SetValue(model, 42f);
        p.wingFrame = 1;
        p.wingFrameCounter = 4;
        p.wings = 1;
        using (var scope = new CaptureScope(p))
        {
            scope.Begin(model, 1, false, false);
            Require(p.wingFrame == 3 && p.wingFrameCounter == 2, "simulated frames");
        }
        Require(p.wingFrame == 1 && p.wingFrameCounter == 4 && model.WingFrameCounter == 2
            && model.WingFrame == 3 && (float)fuel.GetValue(model) == 42, "wing state");
        p.wings = 45;
        using var continuous = new CaptureScope(p);
        continuous.Begin(model, 1, false, false);
        Require(p.wingFrame == 1 && p.wingFrameCounter == 4, "continuous wing");
    }

    public static void Items()
    {
        Player p = NewPlayer();
        var model = new Player3D { OnGround = true };
        Item item = p.HeldItem;
        item.type = ItemID.WoodenSword;
        item.stack = 1;
        item.useStyle = ItemUseStyleID.Swing;
        void Advance(int ticks, bool blocked = false)
        {
            for (int i = 0; i < ticks; i++) Tick(model, item, false);
            Pose(p, model, 1, false, blocked);
        }
        using var scope = new CaptureScope(p);
        Use(item, Vector3.UnitX, 0.5f);
        Advance(0);
        Require(p.itemAnimation == 30 && p.itemRotation < -1, "start");
        Advance(15);
        Require(p.itemAnimation == 15 && Math.Abs(p.itemRotation) < 0.01f, "middle");
        Advance(14);
        Require(p.itemAnimation == 1 && p.itemRotation > 1, "end");
        Advance(1);
        Require(p.itemAnimation == 0, "expired");
        item.type = ItemID.Torch;
        item.holdStyle = ItemHoldStyleID.HoldFront;
        Advance(0);
        Require(p.itemLocation.X > p.Center.X && p.bodyFrame.Y != 0, "torch");
        item.type = ItemID.Musket;
        item.holdStyle = 0;
        item.useStyle = ItemUseStyleID.Shoot;
        Use(item, Vector3.Up + Vector3.UnitZ, 1);
        Advance(0);
        Require(Math.Abs(p.itemRotation + MathHelper.PiOver4) < 0.001f, "ranged aim");
        item.useStyle = ItemUseStyleID.Rapier;
        Use(item, Vector3.UnitX, 0.5f);
        Advance(15);
        Require(p.itemLocation.X > p.Center.X + 20, "thrust");
        item.noUseGraphic = true;
        Advance(0);
        Require(HideItem && p.itemAnimation == 0, "no graphic");
        item.noUseGraphic = false;
        Advance(0, true);
        Require(HideItem && p.itemAnimation == 0, "drill");
        item.type = ItemID.WoodenSword;
        Advance(1);
        Require(p.itemAnimation == 0 && !HideItem, "item swap");
    }

    public static void Restore()
    {
        Player p = NewPlayer();
        var model = new Player3D { Velocity = Vector3.One };
        Item original = p.lastVisualizedSelectedItem = new Item();
        p.headRotation = 0.3f;
        p.itemRotation = 0.6f;
        p.itemAnimation = 3;
        p.itemAnimationMax = 10;
        p.heldProj = 22;
        p.legFrame.Y = 56;
        p.bodyFrame.Y = 112;
        p.legFrameCounter = 4.5;
        p.bodyFrameCounter = 3.5;
        p.velocity = new(3, 4);
        p.position = new(21, 52);
        p.itemLocation = new(35, 48);
        bool menu = Main.gameMenu;
        int shader = Mount.currentShader;
        Vector2 screen = Main.screenPosition;
        try
        {
            Main.gameMenu = false;
            Mount.currentShader = 23;
            try
            {
                using var scope = new CaptureScope(p);
                scope.Begin(model, 1, true, true);
                Require(Main.gameMenu && Capturing == p && HideItem && p.heldProj == -1 && p.lastVisualizedSelectedItem == p.HeldItem, "scope");
                Mount.currentShader = 11;
                throw new InvalidOperationException("forced");
            }
            catch (InvalidOperationException e) when (e.Message == "forced") { }
            Require(!Main.gameMenu && Capturing == null && !HideItem && Mount.currentShader == 23
                && screen == Main.screenPosition && p.position == new Vector2(21, 52) && p.direction == -1
                && p.velocity == new Vector2(3, 4) && p.itemLocation == new Vector2(35, 48)
                && p.headRotation == 0.3f && p.itemRotation == 0.6f && p.itemAnimation == 3 && p.itemAnimationMax == 10
                && p.lastVisualizedSelectedItem == original && p.heldProj == 22 && p.legFrame.Y == 56 && p.bodyFrame.Y == 112
                && p.legFrameCounter == 4.5 && p.bodyFrameCounter == 3.5, "restoration");
        }
        finally { Main.gameMenu = menu; Mount.currentShader = shader; }
    }

    public static void Placement()
    {
        Require(Anchor == new Vector2(128, 160) && Scale == 1f / 16 && BottomOffset == 6, "foot anchor");
        Vector3 feet = new(22, -100, 8), rail = feet + Vector3.Up * 0.2f;
        Vector3 seated = Vector3.Transform(feet, CartWorld(feet, rail, MathHelper.PiOver4));
        Require(Vector3.Distance(seated, rail + new Vector3(-1, 1, 0) * (0.45f / MathF.Sqrt(2))) < 0.0001f, "cart pitch");
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        typeof(MountChecks).GetMethod("Setup", flags).Invoke(null, null);
        int previous = Main.myPlayer;
        var rider = (Player)typeof(MountChecks).GetMethod("Rider", flags).Invoke(null, new object[] { MountID.Bunny });
        try
        {
            Main.myPlayer = 0;
            Require(Mount3D.IsRiding && rider.mount.PlayerOffset != 0, "mount fixture");
            Require(Vector3.Transform(feet, Mount3D.BillboardWorld(new Player3D { Position = feet })) == feet, "double seat offset");
        }
        finally { Main.myPlayer = previous; rider.mount.Dismount(rider); Mount3D.Reset(); }
    }
}
