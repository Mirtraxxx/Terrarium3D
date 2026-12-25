using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace Terrarium3D;

public sealed class BillboardLayers : ModPlayer
{
    public override void HideDrawLayers(PlayerDrawSet drawInfo)
    {
        if (PlayerBillboard3D.Capturing == null || PlayerBillboard3D.Capturing != Player)
            return;
        PlayerDrawLayers.MountBack.Hide();
        PlayerDrawLayers.MountFront.Hide();
        if (PlayerBillboard3D.HideItem)
            PlayerDrawLayers.HeldItem.Hide();
    }
}

internal static class PlayerBillboard3D
{
    internal const int Size = 256;
    internal static readonly Vector2 Anchor = new(128, 160);
    internal const float Scale = 1f / 16f;
    internal static float BottomOffset => (Size - Anchor.Y) * Scale;
    internal static Player Capturing { get; private set; }
    internal static bool HideItem { get; private set; }
    internal static Texture2D Frame { get; private set; }
    // How far the sprite plane may turn from facing the camera towards the
    // heading, in degrees; anything from 45 to 80 works.
    internal const float TurnLimit = 45f;
    // sin 15 degrees: how far past the camera axis the heading goes before the sprite mirrors.
    private const float MirrorMargin = 0.2588f;
    internal static Vector3 Right { get; private set; } = Vector3.UnitX; // the sprite's width axis
    private static float _angle;
    private static int _turned;
    private static RenderTarget2D _target;
    private static readonly RenderTargetBinding[][] Targets = { null, new RenderTargetBinding[1],
        new RenderTargetBinding[2], new RenderTargetBinding[3], new RenderTargetBinding[4] };
    private static readonly Texture[] Textures = new Texture[16];
    private static readonly SamplerState[] Samplers = new SamplerState[16];
    private static int _direction, _row, _tick, _start, _duration, _itemType;
    private static float _walk;
    private static Vector3 _aim;
    private static bool _reported;

    internal static Matrix CartWorld(Vector3 feet, Vector3 contact, float pitch)
        => Matrix.CreateTranslation(Vector3.Up * 0.45f - feet) * Matrix.CreateRotationZ(pitch)
            * Matrix.CreateTranslation(contact);

    internal static int Facing(float yaw, Vector3 forward, int previous, int fallback, float margin = 0.08f)
    {
        float side = Vector3.Dot(new Vector3(-MathF.Sin(yaw), 0, -MathF.Cos(yaw)), Renderer3D.BillboardRight(forward));
        return side > margin ? 1 : side < -margin ? -1 : previous is 1 or -1 ? previous : fallback == -1 ? -1 : 1;
    }

    // Horizontal direction from the camera to the sprite: facing the camera means
    // facing along this, also off the middle of the screen.
    internal static Vector3 View(Vector3 camera, Vector3 feet, Vector3 forward)
    {
        Vector3 view = new(feet.X - camera.X, 0f, feet.Z - camera.Z);
        if (view.LengthSquared() < 0.25f)
            view = new(forward.X, 0f, forward.Z);
        return Vector3.Normalize(view);
    }

    // Mirrors the sprite to the side it walks to and eases its plane towards the
    // heading, never more than `limit` degrees from facing the camera. A new
    // sprite (facing 0) starts where it belongs. Returns the width axis.
    internal static Vector3 Turn(float yaw, Vector3 view, float limit, int ticks, ref int facing, ref float angle, int fallback)
    {
        bool fresh = facing == 0;
        facing = Facing(yaw, view, facing, fallback, MirrorMargin);
        Vector3 heading = new(-MathF.Sin(yaw), 0, -MathF.Cos(yaw));
        Vector3 right = Renderer3D.BillboardRight(view), ahead = Vector3.Cross(Vector3.Up, right);
        float max = MathHelper.ToRadians(limit);
        float target = Math.Clamp(MathF.Atan2(facing * Vector3.Dot(heading, ahead), facing * Vector3.Dot(heading, right)), -max, max);
        angle = fresh ? target : Math.Clamp(angle + (target - angle) * (1f - MathF.Pow(0.8f, ticks)), -max, max);
        return right * MathF.Cos(angle) + ahead * MathF.Sin(angle);
    }

    internal static void Reset()
    {
        _direction = _row = _tick = _duration = _itemType = 0;
        _walk = 0;
        _angle = 0;
        _turned = _tick;
        Frame = null;
    }

    internal static int Tick(Player3D body, Item held, bool riding)
    {
        _tick++;
        if (held?.type != _itemType || _tick - _start >= _duration)
            _duration = 0;
        float speed = new Vector2(body.Velocity.X, body.Velocity.Z).Length() * (16f / 60f);
        if (riding || !body.OnGround || speed < 0.01f)
        {
            _walk = 0;
            return _row = riding || body.OnGround ? 0 : 5;
        }
        if (_row < 7) _row = 7;
        _walk += speed * 1.3f;
        while (_walk > 8f)
        {
            _walk -= 8f;
            _row = _row == 19 ? 7 : _row + 1;
        }
        return _row;
    }

    internal static void Use(Item item, Vector3 aim, float seconds)
    {
        if (item == null || item.IsAir) return;
        _itemType = item.type;
        _start = _tick;
        _duration = Math.Max(1, (int)MathF.Round(seconds * 60f));
        _aim = aim;
    }

    // Only the draw call sees these fields. ItemLocation is relative to the real
    // player position in PlayerDrawSet, even when drawing at a different origin.
    internal static void Pose(Player p, Player3D body, int direction, bool riding, bool blocked)
    {
        p.direction = direction;
        p.velocity = new Vector2(direction * new Vector2(body.Velocity.X, body.Velocity.Z).Length(), -body.Velocity.Y) * (16f / 60f);
        p.heldProj = -1;
        p.headRotation = 0;
        p.legFrame.Y = (riding ? 0 : _row) * p.legFrame.Height;
        p.bodyFrame.Y = (riding ? 0 : _row) * p.bodyFrame.Height;
        p.legFrameCounter = p.bodyFrameCounter = _walk;
        if (p.wings != 45)
        {
            p.wingFrame = body.WingFrame;
            p.wingFrameCounter = body.WingFrameCounter;
        }
        Item item = p.HeldItem;
        p.lastVisualizedSelectedItem = item;
        p.itemAnimation = p.itemAnimationMax = 0;
        p.itemRotation = 0;
        p.itemLocation = p.Center;
        HideItem = blocked || item == null || item.IsAir || item.noUseGraphic;
        if (HideItem) return;
        int remaining = item.type == _itemType ? _duration - (_tick - _start) : 0;
        int row;
        if (remaining <= 0)
        {
            if (item.holdStyle == 0) return;
            row = item.holdStyle == ItemHoldStyleID.HoldFront ? 3 : 2;
            p.itemLocation += row == 3 ? new Vector2(direction * 7, 4) : new Vector2(direction * 5, -10);
        }
        else
        {
            p.itemAnimationMax = _duration;
            p.itemAnimation = remaining;
            float progress = 1f - remaining / (float)_duration;
            if (item.useStyle is ItemUseStyleID.Shoot or ItemUseStyleID.Rapier)
            {
                float angle = MathF.Atan2(-_aim.Y, new Vector2(_aim.X, _aim.Z).Length());
                bool thrust = item.useStyle == ItemUseStyleID.Rapier;
                float reach = thrust ? 12 + 12 * MathF.Sin(progress * MathF.PI) : 10;
                p.itemLocation += new Vector2(direction * MathF.Cos(angle), MathF.Sin(angle)) * reach;
                p.itemRotation = direction * (angle + (thrust ? MathHelper.PiOver4 : 0));
                row = angle < -0.8f ? 2 : angle > 0.8f ? 4 : 3;
            }
            else
            {
                row = progress < 0.33f ? 1 : progress < 0.66f ? 2 : 3;
                p.itemRotation = direction * (progress * 3.5f - 1.75f);
                p.itemLocation += row switch
                {
                    1 => new Vector2(-direction * 6, -12),
                    2 => new Vector2(direction * 6, -12),
                    _ => new Vector2(direction * 8, 4)
                };
            }
        }
        p.bodyFrame.Y = row * p.bodyFrame.Height;
    }

    internal readonly struct CaptureScope(Player p) : IDisposable
    {
        // PlayerDrawSet reads this cache even when ItemCheck was suppressed.
        private readonly Item visualItem = p.lastVisualizedSelectedItem;
        private readonly bool menu = Main.gameMenu;
        private readonly int shader = Mount.currentShader;
        private readonly int direction = p.direction, held = p.heldProj, animation = p.itemAnimation, max = p.itemAnimationMax;
        private readonly int wing = p.wingFrame, counter = p.wingFrameCounter;
        private readonly float head = p.headRotation, rotation = p.itemRotation;
        private readonly Vector2 velocity = p.velocity, location = p.itemLocation;
        private readonly Rectangle legs = p.legFrame, body = p.bodyFrame;
        private readonly bool cart = p.mount is { Active: true, Cart: true };
        private readonly double legCounter = p.legFrameCounter, bodyCounter = p.bodyFrameCounter;

        internal void Begin(Player3D model, int facing, bool riding, bool blocked)
        {
            Pose(p, model, facing, riding, blocked);
            Capturing = p;
            Main.gameMenu = true;
            if (cart) // Renderer3D draws the cart and CartWorld seats the rider: vanilla's seat would lift it twice
                p.mount._active = false;
        }

        public void Dispose()
        {
            Main.gameMenu = menu;
            Mount.currentShader = shader;
            Capturing = null;
            HideItem = false;
            if (cart)
                p.mount._active = true;
            p.direction = direction;
            p.velocity = velocity;
            p.headRotation = head;
            p.legFrame = legs;
            p.bodyFrame = body;
            p.legFrameCounter = legCounter;
            p.bodyFrameCounter = bodyCounter;
            p.wingFrame = wing;
            p.wingFrameCounter = counter;
            p.itemLocation = location;
            p.itemRotation = rotation;
            p.itemAnimation = animation;
            p.itemAnimationMax = max;
            p.heldProj = held;
            p.lastVisualizedSelectedItem = visualItem;
        }
    }

    internal static void Prepare(GraphicsDevice gd)
    {
        Frame = null;
        if (Main.gameMenu || !TerrariumSystem.Active3D || TerrariumSystem.CurrentCameraMode == CameraMode.FirstPerson
            || Main.LocalPlayer is not { active: true, dead: false } p)
            return;
        try
        {
            Player3D body = TerrariumSystem.Player;
            Vector3 camera, forward;
            if (TerrariumSystem.ThirdPersonMode)
            {
                TerrariumSystem.GetChaseCamera(body, out camera, out forward);
                Right = Turn(body.FacingYaw, View(camera, body.Position, forward), TurnLimit, Math.Min(_tick - _turned, 10),
                    ref _direction, ref _angle, p.direction);
            }
            else
            {
                // The diorama sees from too far for a turned plane to read as
                // depth: it only looked thinner, so the sprite faces it.
                TerrariumSystem.GetDioramaCamera(body, out _, out forward);
                _direction = Facing(body.FacingYaw, forward, _direction, p.direction);
                Right = Renderer3D.BillboardRight(forward);
                _angle = 0;
            }
            _turned = _tick;
            if (_target == null || _target.IsDisposed || _target.GraphicsDevice != gd || _target.IsContentLost)
            {
                Dispose();
                _target = new RenderTarget2D(gd, Size, Size, false, SurfaceFormat.Color, DepthFormat.None, 0, RenderTargetUsage.DiscardContents);
                gd.DeviceResetting += ResetDevice;
            }
            Capture(gd, p, body);
            Frame = _target;
            _reported = false;
        }
        catch (Exception ex)
        {
            if (!_reported) ModContent.GetInstance<TerrariumSystem>()?.Mod?.Logger.Warn("Player billboard capture failed", ex);
            _reported = true;
        }
    }

    private static void Capture(GraphicsDevice gd, Player p, Player3D body)
    {
        // FNA requires an exactly sized array for the non-allocating overload.
        var targets = Targets[gd.GetRenderTargetsNoAllocEXT(null)];
        if (targets != null) gd.GetRenderTargetsNoAllocEXT(targets);
        var viewport = gd.Viewport;
        var scissor = gd.ScissorRectangle;
        var blend = gd.BlendState;
        var raster = gd.RasterizerState;
        var depth = gd.DepthStencilState;
        for (int i = 0; i < Textures.Length; i++)
        {
            Textures[i] = gd.Textures[i];
            Samplers[i] = gd.SamplerStates[i];
        }
        using var scope = new CaptureScope(p);
        scope.Begin(body, _direction, Mount3D.IsRiding || Minecart3D.IsRiding, Mount3D.BlocksItems);
        try
        {
            gd.SetRenderTarget(_target);
            gd.Clear(Color.Transparent);
            Main.spriteBatch.Begin(SpriteSortMode.Immediate, BlendState.AlphaBlend, SamplerState.PointClamp,
                DepthStencilState.None, RasterizerState.CullNone, null, Matrix.Identity);
            try
            {
                Main.PlayerRenderer.DrawPlayer(Main.Camera, p, Main.screenPosition + Anchor - new Vector2(p.width / 2f, p.height),
                    0f, Vector2.Zero, 0f, 1f);
            }
            finally { Main.spriteBatch.End(); }
        }
        finally
        {
            try { gd.SetRenderTargets(targets); }
            finally
            {
                if (targets != null) Array.Clear(targets);
                gd.Viewport = viewport;
                gd.ScissorRectangle = scissor;
                gd.BlendState = blend;
                gd.RasterizerState = raster;
                gd.DepthStencilState = depth;
                for (int i = 0; i < Textures.Length; i++)
                {
                    gd.Textures[i] = Textures[i];
                    gd.SamplerStates[i] = Samplers[i];
                    Textures[i] = null;
                    Samplers[i] = null;
                }
            }
        }
    }

    private static void ResetDevice(object sender, EventArgs args) => Dispose();

    internal static void Dispose()
    {
        Frame = null;
        if (_target == null) return;
        _target.GraphicsDevice.DeviceResetting -= ResetDevice;
        _target.Dispose();
        _target = null;
    }
}
