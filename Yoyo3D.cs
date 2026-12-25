using System;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace Terrarium3D;

// The wheel lets out or pulls in the string of the yoyo in play, up to that yoyo's own range.
public static class Yoyo3D
{
    private const float Shortest = 40f; // px
    private const float Steps = 10f;

    private static float _out = 1f; // share of the full string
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

    // `offset` as the hotbar takes it: positive is the wheel pulled back.
    internal static bool Scroll(Player owner, int offset)
    {
        if (InPlay(owner) == null)
            return false;
        if (offset != 0)
        {
            _out = Math.Clamp(_out - offset / Steps, 1f / Steps, 1f);
            _scrolledAt = Main.GameUpdateCount;
        }
        return true;
    }

    // Shown by the crosshair for a moment after a scroll.
    internal static string Label
    {
        get
        {
            if (_scrolledAt == 0 || Main.GameUpdateCount - _scrolledAt > 60 || Main.LocalPlayer is not { } owner || InPlay(owner) is not { } yoyo)
                return null;
            return $"{String(owner, yoyo.type) / 16f:0} / {FullString(owner, yoyo.type) / 16f:0}";
        }
    }

    internal static void Reset() => (_out, _scrolledAt) = (1f, 0);
}

public sealed class Yoyo3DSystem : ModSystem
{
    public override void Load()
        => On_Player.ScrollHotbar += (orig, self, offset) =>
        {
            if (!(TerrariumSystem.Active3D && self.whoAmI == Main.myPlayer && Yoyo3D.Scroll(self, offset)))
                orig(self, offset);
        };

    public override void OnWorldLoad() => Yoyo3D.Reset();
}
