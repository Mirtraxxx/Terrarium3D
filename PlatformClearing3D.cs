using System;
using Microsoft.Xna.Framework;
using Terraria;

namespace Terrarium3D;

// How solid a platform is drawn at a point. It clears where it hides an enemy from the camera, where the
// player is jumping up or dropping through it, and in a circle where they look down or up at it. That circle works like an eye
// focusing: thin while the aim sweeps past, nearly glass once it rests. Everything moves smoothly with place and time, so nothing pops: the renderer asks for one value per corner of a platform and blends between them.
internal sealed class PlatformClearing3D
{
    private const int MaxWindows = 8;
    private const float Soft = 1.5f;          // blocks from clear to solid, more far away; wider than the corners are apart
    private const float WindowAlpha = 0.18f, PassAlpha = 0.12f;
    // The look circle, first at a glance and then focused: how solid its middle and its rim are.
    private const float GlanceMiddle = 0.4f, GlanceRim = 0.8f, FocusMiddle = 0.05f, FocusRim = 0.2f;
    private const float LookCore = 0.1f, LookRim = 0.38f, LookEdge = 0.88f; // tangents off the crosshair: as wide on screen near and far
    private const float BossRange = 90f, EnemyRange = 36f;

    private struct Window
    {
        public Vector3 Way;                   // unit, from the eye to the enemy
        public float Length, Radius, Bottom, Top, Strength;
    }

    private readonly float[] _strength = new float[Main.maxNPCs];
    private readonly bool[] _seen = new bool[Main.maxNPCs];
    private readonly (int Npc, float Rank)[] _wanted = new (int, float)[MaxWindows];
    private readonly Window[] _windows = new Window[MaxWindows * 2]; // those fading out as well
    private int _count, _frame;
    private bool _boss; // one is near: seeing it matters more than seeing the floor
    private float _rise, _drop, _look, _focus, _turn;
    private Vector3 _eye, _feet, _forward;

    public bool Any => _count > 0 || _rise > 0f || _drop > 0f || _look > 0f;

    // `forward`: where the camera looks. `building`: the floor being laid only thins under the crosshair, so what is there stays visible.
    public void Update(Vector3 eye, Vector3 forward, Player3D player, bool building, float seconds)
    {
        float turned = Vector3.Distance(forward, _forward) / Math.Max(seconds, 0.001f); // radians a second
        (_eye, _feet, _forward) = (eye, player.Position, forward);
        _frame++;
        static void Move(ref float value, bool on, float seconds, float up, float down)
            => value = on ? Math.Min(1f, value + seconds * up) : Math.Max(0f, value - seconds * down);
        Move(ref _rise, !player.OnGround && player.Velocity.Y > 1f, seconds, 10f, 5f);
        Move(ref _drop, player.DroppingThrough, seconds, 10f, 5f);
        // Looking ahead while walking leaves the floor whole; from 8 to 21 degrees it comes in.
        float steep = Ease((MathF.Abs(forward.Y) - 0.14f) / 0.22f);
        _look += Math.Clamp(steep - _look, -seconds * 6f, seconds * 6f);
        _turn += (Math.Min(turned, 6f) - _turn) * (1f - MathF.Exp(-seconds * 12f)); // the mouse moves in jerks
        float rest = steep <= 0f ? 0f : _boss ? 1f : building ? 0f : 1f - Ease((_turn - 0.4f) / 1.8f);
        _focus += Math.Clamp(rest - _focus, -seconds * 2.5f, seconds * (_boss ? 6f : 1.6f));

        int wanted = 0;
        _boss = false;
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC npc = Main.npc[i];
            if (npc is not { active: true } || npc.friendly || npc.townNPC || npc.lifeMax <= 5 || npc.hide)
                continue;
            Vector3 centre = Enemy3D.GetWorldCenter(npc);
            float distance = Vector3.Distance(eye, centre);
            if (distance > (npc.boss ? BossRange : EnemyRange))
                continue;
            _boss |= npc.boss;
            if (_strength[i] == 0f && !_seen[i] || (_frame + i) % 8 == 0)
                _seen[i] = Enemy3D.InSight(eye, centre);
            if (!_seen[i])
                continue;
            float rank = distance - (npc.boss ? 1000f : 0f);
            int at = wanted;
            if (wanted == MaxWindows)
            {
                at = 0;
                for (int k = 1; k < wanted; k++)
                    if (_wanted[k].Rank > _wanted[at].Rank) at = k;
                if (_wanted[at].Rank <= rank) continue;
            }
            else wanted++;
            _wanted[at] = (i, rank);
        }

        _count = 0;
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            bool on = false;
            for (int k = 0; k < wanted; k++) on |= _wanted[k].Npc == i;
            if (!on && _strength[i] == 0f)
                continue;
            NPC npc = Main.npc[i];
            if (npc is not { active: true })
            {
                _strength[i] = 0f; // nothing left to look at
                continue;
            }
            Move(ref _strength[i], on, seconds, 5f, 3f);
            if (_strength[i] == 0f || _count == _windows.Length)
                continue;
            Vector3 bottom = Enemy3D.GetWorldBottom(npc), to = Enemy3D.GetWorldCenter(npc) - eye;
            float length = to.Length();
            if (length < 1f)
                continue;
            _windows[_count++] = new Window
            {
                Way = to / length, Length = length, Strength = _strength[i],
                Radius = Math.Max(npc.width, npc.height) / (npc.boss ? 20f : 32f), // room for a boss to move in
                Bottom = bottom.Y, Top = bottom.Y + npc.height / 16f
            };
        }
    }

    // `rim`: 1 on the platform's outline, which the look circle leaves whole so its shape stays readable.
    public float Alpha(Vector3 at, float rim = 0f)
    {
        float alpha = 1f;
        for (int i = 0; i < _count; i++)
        {
            ref readonly Window w = ref _windows[i];
            Vector3 to = at - _eye;
            float along = Vector3.Dot(to, w.Way);
            if (along <= 0f || along >= w.Length)
                continue;
            float soft = Math.Max(Soft, along * 0.15f), outer = w.Radius * along / w.Length + soft, off2 = to.LengthSquared() - along * along;
            if (off2 >= outer * outer)
                continue;
            // A level floor is in the way only when the sight line has to cross it.
            float crossed = at.Y < _eye.Y ? at.Y - w.Bottom : w.Top - at.Y;
            float edge = Math.Min(Math.Min(crossed, MathF.Abs(at.Y - _eye.Y) * 1.5f), (w.Length - along) * 0.5f);
            if (edge <= 0f)
                continue;
            float inside = Ease((outer - MathF.Sqrt(Math.Max(0f, off2))) / soft) * Ease(edge) * w.Strength;
            alpha *= 1f - (1f - WindowAlpha) * inside;
        }
        alpha = Math.Max(alpha, WindowAlpha);
        if (_look > 0f && rim < 1f)
        {
            Vector3 to = at - _eye;
            float along = Vector3.Dot(to, _forward);
            if (along > 0f)
            {
                float off = MathF.Sqrt(Math.Max(0f, to.LengthSquared() - along * along)) / along;
                float focus = Ease(_focus), middle = MathHelper.Lerp(GlanceMiddle, FocusMiddle, focus), ring = MathHelper.Lerp(GlanceRim, FocusRim, focus);
                float spot = off < LookRim ? MathHelper.Lerp(ring, middle, Ease((LookRim - off) / (LookRim - LookCore)))
                    : MathHelper.Lerp(1f, ring, Ease((LookEdge - off) / (LookEdge - LookRim)));
                alpha = Math.Min(alpha, 1f - (1f - spot) * _look * (1f - rim));
            }
        }
        if (_rise > 0f || _drop > 0f)
        {
            float dx = at.X - _feet.X, dz = at.Z - _feet.Z, high = at.Y - _feet.Y;
            float near = Ease((5f - MathF.Sqrt(dx * dx + dz * dz)) / 2.5f);
            float above = Ease(high / 0.7f) * Ease((9f - high) / 2f), below = Ease((2.5f - high) / 0.7f) * Ease((high + 4f) / 2f); // not the next floor to land on
            alpha = Math.Min(alpha, 1f - (1f - PassAlpha) * near * Math.Max(above * _rise, below * _drop));
        }
        return alpha;
    }

    private static float Ease(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}
