using System;
using Terraria;
using Terraria.GameInput;
using Terraria.ID;
using Terraria.ModLoader;

namespace Terrarium3D;

// The wheel is the distance the mouse has in 2D and a crosshair has not: the string of the yoyo in play,
// and how far out the Zenith's blades meet.
public static class Reach3D
{
    private const float Shortest = 40f; // px
    private const float Steps = 10f;
    // What vanilla's LimitPointToPlayerReachableArea lets a mouse reach, in tiles.
    internal const float ZenithNearest = 6f, ZenithFarthest = 60f;
    private const float ZenithStep = 4f;

    private static float _out = 1f; // share of the full string
    private static float _zenith; // tiles, 0 until the wheel sets it: up to what the crosshair is on
    private static uint _scrolledAt;

    // AI_099_2's own range, px.
    internal static float FullString(Player owner, int type)
    {
        float range = ProjectileID.Sets.YoyosMaximumRange[type];
        if (owner.yoyoString)
            range = range * 1.25f + 30f;
        return range / ((1f + 3f / owner.GetTotalAttackSpeed(DamageClass.Melee)) / 4f);
    }

    internal static float String(Player owner, int type)
    {
        float full = FullString(owner, type);
        return Math.Max(Math.Min(Shortest, full), full * _out);
    }

    internal static Projectile InPlay(Player owner)
    {
        if (!owner.channel)
            return null;
        foreach (Projectile p in Main.projectile)
            if (p is { active: true } && p.owner == owner.whoAmI && p.aiStyle == ProjAIStyleID.Yoyo && p.ai[0] >= 0f
                && ProjectileID.Sets.YoyosMaximumRange[p.type] > 0f)
                return p;
        return null;
    }

    private static bool SwingsZenith(Player owner) => owner.HeldItem.type == ItemID.Zenith && owner.itemAnimation > 0;

    // The distance the wheel chose for what is held, in tiles; `auto` while it chose none.
    internal static float Zenith(Player owner, float auto)
        => owner.HeldItem.type == ItemID.Zenith && _zenith > 0f ? _zenith : auto;

    // `notches`: up, away from the player, is positive. False: the wheel is the hotbar's.
    internal static bool Scroll(Player owner, float notches)
    {
        if (InPlay(owner) is { } yoyo)
        {
            // Pulled in from where it is: it may hang on a wall well short of its string.
            float at = notches < 0f ? Projectile3D.DistanceToOwner(yoyo, owner) / FullString(owner, yoyo.type) : 1f;
            _out = Math.Clamp(Math.Min(_out, at) + notches / Steps, 1f / Steps, 1f);
        }
        else if (SwingsZenith(owner))
            _zenith = Math.Clamp((_zenith > 0f ? _zenith : Projectile3D.AimDistance(owner)) + notches * ZenithStep, ZenithNearest, ZenithFarthest);
        else
            return false;
        _scrolledAt = Main.GameUpdateCount;
        return true;
    }

    // Shown by the crosshair for a moment after a scroll.
    internal static string Label
    {
        get
        {
            if (_scrolledAt == 0 || Main.GameUpdateCount - _scrolledAt > 60 || Main.LocalPlayer is not { } owner)
                return null;
            if (InPlay(owner) is { } yoyo)
                return $"{String(owner, yoyo.type) / 16f:0} / {FullString(owner, yoyo.type) / 16f:0}";
            return SwingsZenith(owner) && _zenith > 0f ? $"{_zenith:0} / {ZenithFarthest:0}" : null;
        }
    }

    internal static void Reset() => (_out, _zenith, _scrolledAt) = (1f, 0f, 0);
}

public sealed class Reach3DPlayer : ModPlayer
{
    // Player.Update gives the hotbar the wheel only between uses, and a yoyo is one long use. This runs before
    // it either way.
    public override void SetControls()
    {
        if (TerrariumSystem.Active3D && Player.whoAmI == Main.myPlayer && PlayerInput.ScrollWheelDelta != 0
            && !Main.playerInventory && !Main.mapFullscreen && !Main.inFancyUI && !Main.ingameOptionsWindow
            && Reach3D.Scroll(Player, PlayerInput.ScrollWheelDelta / 120f))
            PlayerInput.ScrollWheelDelta = 0;
    }

    public override void OnEnterWorld() => Reach3D.Reset();
}
