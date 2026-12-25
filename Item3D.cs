using System;
using Terraria;

namespace Terrarium3D;

// Tracks a true 3D Z for each dropped Terraria item so Renderer3D.DrawItems
// does not collapse every drop onto World3D.HomeZ + 0.5f. Allocation-free:
// fixed arrays indexed by Item.whoAmI, plus a 24-entry ring of recent drop
// hints recorded by mining / explosions / NPC kills / tree chops.
public static class Item3D
{
    private struct Hint
    {
        public float X, Y, Z, Time;
    }

    private const int MaxHints = 24;

    private static readonly float[] _z = new float[Main.maxItems];
    private static readonly float[] _settled = new float[Main.maxItems];
    private static readonly byte[] _still = new byte[Main.maxItems];
    private static readonly bool[] _tracked = new bool[Main.maxItems];
    private static readonly Hint[] _hints = new Hint[MaxHints];
    private static int _hintNext;
    private static int _hintCount;
    private static float _time;

    public static void Reset()
    {
        Array.Clear(_tracked, 0, _tracked.Length);
        Array.Clear(_hints, 0, _hints.Length);
        _hintNext = 0;
        _hintCount = 0;
        _time = 0f;
    }

    public static void RecordDropHint(float x, float y, float z)
    {
        _hints[_hintNext] = new Hint { X = x, Y = y, Z = z, Time = _time };
        _hintNext = (_hintNext + 1) % MaxHints;
        if (_hintCount < MaxHints) _hintCount++;
    }

    public static float GetZ(Item item)
    {
        if (item != null && item.whoAmI >= 0 && item.whoAmI < _tracked.Length && _tracked[item.whoAmI])
            return _z[item.whoAmI];
        return item != null ? World3D.HomeZAt(item.Center) : World3D.HomeZ + 0.5f;
    }

    // How far above or below its 2D height the item is drawn, to lie on the 3D ground.
    internal static float Settled(Item item)
        => item.whoAmI >= 0 && item.whoAmI < _tracked.Length && _tracked[item.whoAmI] ? _settled[item.whoAmI] : 0f;

    // On a 2D slope a lying item twitches between speed 0 and one tick of gravity, so one
    // tick's speed can't tell lying from falling: a falling item is slow for 3 ticks at most.
    private static void Settle(int i, Item it, float x)
    {
        if (it.velocity.Y is < 0f or > 0.11f)
            _still[i] = 0;
        else if (_still[i] < 4)
            _still[i]++;
        float want = _still[i] < 4 ? 0f : Ramps3D.Settle(x, -it.Bottom.Y / 16f, _z[i]);
        _settled[i] += (want - _settled[i]) * 0.3f;
    }

    internal static void NudgeZ(int slot, float targetZ, float frac)
    {
        if (slot < 0 || slot >= _tracked.Length)
            return;
        if (!_tracked[slot])
        {
            Item it = Main.item[slot];
            _z[slot] = it != null ? World3D.HomeZAt(it.Center) : World3D.HomeZ + 0.5f;
            _tracked[slot] = true;
        }
        _z[slot] += (Math.Clamp(targetZ, 0.5f, World3D.Depth - 0.5f) - _z[slot]) * Math.Clamp(frac, 0f, 1f);
    }

    public static void Update(float dt, Player3D player)
    {
        _time += dt;
        int count = Math.Min(Main.maxItems, Main.item.Length);
        for (int i = 0; i < count; i++)
        {
            Item it = Main.item[i];
            if (it == null || !it.active || it.IsAir)
            {
                _tracked[i] = false;
                continue;
            }
            float ix = it.Center.X / 16f;
            float iy = -it.Center.Y / 16f;
            if (!_tracked[i])
            {
                float bestDistSq = 20.25f; // 4.5 tiles
                float bestZ = float.NaN;
                for (int h = 0; h < _hintCount; h++)
                {
                    Hint hint = _hints[h];
                    if (_time - hint.Time > 0.45f) continue;
                    float dx = ix - hint.X;
                    float dy = iy - hint.Y;
                    float distSq = dx * dx + dy * dy;
                    if (distSq <= bestDistSq)
                    {
                        bestDistSq = distSq;
                        bestZ = hint.Z;
                    }
                }
                if (!float.IsNaN(bestZ))
                {
                    _z[i] = Math.Clamp(bestZ, 0.5f, World3D.Depth - 0.5f);
                }
                else if (player != null)
                {
                    float dx = ix - player.Position.X;
                    float dy = iy - player.Position.Y;
                    if (dx * dx + dy * dy <= 36f) // within 6 tiles of the player
                        _z[i] = Math.Clamp(player.Position.Z, 0.5f, World3D.Depth - 0.5f);
                    else
                        _z[i] = World3D.HomeZAt(it.Center);
                }
                else
                {
                    _z[i] = World3D.HomeZAt(it.Center);
                }
                _tracked[i] = true;
                (_settled[i], _still[i]) = (0f, 0);
            }
            else if (player != null)
            {
                float dx = ix - player.Position.X;
                float dy = iy - player.Position.Y;
                float dz = _z[i] - player.Position.Z;
                if (dx * dx + dy * dy + dz * dz <= 20.25f) // within ~4.5 tiles in 3D: close pickup
                {
                    float t = Math.Min(1f, dt * 8f);
                    _z[i] += (Math.Clamp(player.Position.Z, 0.5f, World3D.Depth - 0.5f) - _z[i]) * t;
                }
            }
            Settle(i, it, ix);
        }
    }
}
