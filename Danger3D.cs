using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.ModLoader;

namespace Terrarium3D;

// Screen-edge arrows for what first person cannot see: hostile things outside the view that are
// close or closing in, and where the last hit came from. No allocation per frame.
public static class Danger3D
{
    internal const int Slots = 3;
    private const float NpcNear = 12f, NpcFar = 45f, ShotNear = 7f, ShotFar = 40f;
    private const float NpcWarnSeconds = 1.6f, ShotWarnSeconds = 1.2f;
    internal const float HitSeconds = 1.6f;
    private const float HitTraceTiles = 6f;
    private const float SampleSeconds = 0.1f;
    private const float MergeCos = 0.92f; // arrows within ~23 degrees become one
    private const float PxTick = 3.75f;   // 1 px/tick in tiles/s

    internal struct Arrow
    {
        public int Key;       // 0 free; NPC 1 + index; projectile 1000 + index
        public float Alpha;   // 0..1
        public float Near;    // 0 far .. 1 touching, for size
        public Vector2 Direction; // on screen, +Y down, unit length
        public bool Behind;
        public Vector3 Target;
    }

    private struct Candidate
    {
        public int Key;
        public float Urgency; // seconds until it arrives, lower is worse
        public float Near;
        public Vector3 Target;
        public Vector2 Direction;
        public bool Behind;
    }

    private static readonly Arrow[] _arrows = new Arrow[Slots];
    private static readonly Candidate[] _candidates = new Candidate[Slots];
    private static int _candidateCount;

    // Closing speed of each NPC, from its distance sampled every SampleSeconds.
    private static readonly float[] _sampleDistance = new float[Main.maxNPCs];
    private static readonly double[] _sampleTime = new double[Main.maxNPCs];
    private static readonly float[] _closing = new float[Main.maxNPCs];
    private static readonly int[] _sampleType = new int[Main.maxNPCs];
    private static double _clock;

    private static Vector3 _hitSource;
    private static float _hitAge = HitSeconds;
    internal static Arrow HitArrow;

    internal static ReadOnlySpan<Arrow> Arrows => _arrows;

    // The camera of the last frame drawn.
    private static Vector3 _eye, _right = Vector3.UnitX, _up = Vector3.Up, _forward = -Vector3.UnitZ;
    private static Vector3 _playerVelocity;
    private static float _tanX = 1.36f, _tanY = 0.77f;
    private static bool _visible;

    internal static void Reset()
    {
        Array.Clear(_arrows);
        Array.Clear(_sampleType);
        Array.Clear(_closing);
        _clock = 0;
        _hitAge = HitSeconds;
        HitArrow = default;
        _visible = false;
    }

    internal static void SetCamera(Vector3 eye, Vector3 forward, float fovDegrees, float aspect, Vector3 playerVelocity, bool firstPerson)
    {
        _eye = eye;
        _forward = forward;
        _right = Renderer3D.BillboardRight(forward);
        _up = Vector3.Cross(_right, forward);
        _tanY = MathF.Tan(MathHelper.ToRadians(fovDegrees) * 0.5f);
        _tanX = _tanY * aspect;
        _playerVelocity = playerVelocity;
        _visible = firstPerson;
    }

    internal static bool InView(Vector3 target, float radius)
    {
        Vector3 rel = target - _eye;
        float depth = Vector3.Dot(rel, _forward);
        return depth > 0.3f
            && MathF.Abs(Vector3.Dot(rel, _right)) - radius <= depth * _tanX
            && MathF.Abs(Vector3.Dot(rel, _up)) - radius <= depth * _tanY;
    }

    // Left, right, above and below point that way; what is behind points down, leaning to its side.
    internal static Vector2 ScreenDirection(Vector3 target, out bool behind)
    {
        Vector3 rel = target - _eye;
        float x = Vector3.Dot(rel, _right), y = Vector3.Dot(rel, _up), depth = Vector3.Dot(rel, _forward);
        behind = depth < 0f;
        var direction = new Vector2(x, -(y + MathF.Min(0f, depth)));
        float length = direction.Length();
        return length <= 0.02f * rel.Length() || length < 1e-4f ? Vector2.UnitY : direction / length;
    }

    internal static void RegisterHit(Vector3? source, int damage, int lifeMax)
    {
        int side = 1;
        if (source is { } from)
        {
            _hitSource = from;
            _hitAge = 0f;
            side = Vector3.Dot(from - _eye, _right) < 0f ? -1 : 1;
        }
        FirstPerson3D.Hit(damage, lifeMax, side);
    }

    internal static void Update(float dt)
    {
        _clock += dt;
        _hitAge = MathF.Min(HitSeconds, _hitAge + dt);
        bool enabled = _visible && (FirstPerson3D.Config?.DangerArrows ?? true);
        if (!enabled)
        {
            Array.Clear(_arrows);
            HitArrow = default;
            return;
        }

        _candidateCount = 0;
        ScanNpcs();
        ScanProjectiles();

        // Keep chosen arrows in their slot, fade the others, then give free slots to newcomers.
        int held = 0; // bit per slot taken this frame
        for (int i = 0; i < Slots; i++)
        {
            ref Arrow arrow = ref _arrows[i];
            if (arrow.Key == 0)
                continue;
            for (int c = 0; c < _candidateCount; c++)
                if (_candidates[c].Key == arrow.Key)
                {
                    Take(ref arrow, _candidates[c], dt);
                    _candidates[c].Key = 0;
                    held |= 1 << i;
                    break;
                }
            if ((held & (1 << i)) != 0)
                continue;
            arrow.Alpha -= dt * 2.5f;
            if (arrow.Alpha <= 0f)
                arrow = default;
            else
                arrow.Direction = ScreenDirection(arrow.Target, out arrow.Behind);
        }
        for (int c = 0; c < _candidateCount; c++)
        {
            if (_candidates[c].Key == 0)
                continue;
            // A free slot, else the faintest arrow that lost its place.
            int slot = -1;
            float faintest = float.MaxValue;
            for (int i = 0; i < Slots; i++)
                if ((held & (1 << i)) == 0 && _arrows[i].Alpha < faintest)
                {
                    faintest = _arrows[i].Alpha;
                    slot = i;
                }
            if (slot < 0)
                continue;
            _arrows[slot] = default;
            _arrows[slot].Key = _candidates[c].Key;
            Take(ref _arrows[slot], _candidates[c], dt);
            held |= 1 << slot;
        }

        HitArrow = default;
        if (_hitAge < HitSeconds && !InView(_hitSource, 0.5f))
        {
            float left = 1f - _hitAge / HitSeconds;
            HitArrow.Key = -1;
            HitArrow.Alpha = MathF.Min(1f, left * 1.6f);
            HitArrow.Near = 1f;
            HitArrow.Target = _hitSource;
            HitArrow.Direction = ScreenDirection(_hitSource, out HitArrow.Behind);
        }
    }

    private static void Take(ref Arrow arrow, in Candidate candidate, float dt)
    {
        arrow.Alpha = MathF.Min(1f, arrow.Alpha + dt * 8f);
        arrow.Target = candidate.Target;
        arrow.Near = candidate.Near;
        arrow.Direction = candidate.Direction;
        arrow.Behind = candidate.Behind;
    }

    private static void ScanNpcs()
    {
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC npc = Main.npc[i];
            if (npc == null || !npc.active || npc.friendly || npc.townNPC || npc.damage <= 0 || npc.life <= 0
                || Enemy3D.IsPassive(npc) || Enemy3D.CopyStrength(npc) > 0f) // which Brain is real is the player's to find
                continue;
            Vector3 target = Enemy3D.GetWorldCenter(npc);
            float radius = Math.Clamp(Math.Max(npc.width, npc.height) / 32f, 0.4f, 6f);
            float distance = MathF.Max(0f, Vector3.Distance(target, _eye) - radius);
            if (distance > NpcFar)
            {
                _sampleType[i] = 0;
                continue;
            }
            if (_sampleType[i] != npc.type || _clock - _sampleTime[i] > 1.0)
            {
                _sampleType[i] = npc.type;
                _sampleDistance[i] = distance;
                _sampleTime[i] = _clock;
                _closing[i] = 0f;
            }
            else if (_clock - _sampleTime[i] >= SampleSeconds)
            {
                _closing[i] = (float)((_sampleDistance[i] - distance) / (_clock - _sampleTime[i]));
                _sampleDistance[i] = distance;
                _sampleTime[i] = _clock;
            }
            float closing = _closing[i];
            if (distance > NpcNear && !(closing > 4f && distance / closing < NpcWarnSeconds))
                continue;
            if (InView(target, radius))
                continue;
            Offer(1 + i, target, distance / MathF.Max(closing, 6f), 1f - distance / NpcFar);
        }
    }

    private static void ScanProjectiles()
    {
        for (int i = 0; i < Main.maxProjectiles; i++)
        {
            Projectile shot = Main.projectile[i];
            if (shot == null || !shot.active || !shot.hostile || shot.friendly || shot.damage <= 0)
                continue;
            Flight(shot, out Vector3 target, out Vector3 velocity);
            Vector3 rel = target - _eye;
            float distance = rel.Length();
            if (distance > ShotFar)
                continue;
            float closing = distance > 0.01f ? Vector3.Dot(_playerVelocity - velocity, rel / distance) : 0f;
            if (distance > ShotNear && !(closing > 4f && distance / closing < ShotWarnSeconds))
                continue;
            if (InView(target, 0.3f))
                continue;
            Offer(1000 + i, target, distance / MathF.Max(closing, 6f), 1f - distance / ShotFar);
        }
    }

    // Where a projectile is, depth included, and how fast it flies in tiles/s.
    private static void Flight(Projectile shot, out Vector3 position, out Vector3 velocity)
    {
        position = new Vector3(shot.Center.X / 16f, -shot.Center.Y / 16f, Projectile3D.GetZ(shot));
        velocity = new Vector3(shot.velocity.X, -shot.velocity.Y, Projectile3D.GetVz(shot)) * (PxTick * (1 + shot.extraUpdates));
    }

    // Where a shot that hit came from: at impact it is inside the player, so step back along its flight.
    internal static Vector3 HitFrom(Projectile shot)
    {
        Flight(shot, out Vector3 position, out Vector3 velocity);
        float speed = velocity.Length();
        return speed > 1f ? position - velocity * (HitTraceTiles / speed) : position;
    }

    // Keeps the most urgent few, one per direction.
    private static void Offer(int key, Vector3 target, float urgency, float near)
    {
        var candidate = new Candidate { Key = key, Target = target, Urgency = urgency, Near = near };
        candidate.Direction = ScreenDirection(target, out candidate.Behind);
        for (int i = 0; i < _candidateCount; i++)
            if (Vector2.Dot(_candidates[i].Direction, candidate.Direction) > MergeCos
                && _candidates[i].Behind == candidate.Behind)
            {
                if (urgency < _candidates[i].Urgency)
                    _candidates[i] = candidate;
                return;
            }
        if (_candidateCount < Slots)
        {
            _candidates[_candidateCount++] = candidate;
            return;
        }
        int worst = 0;
        for (int i = 1; i < Slots; i++)
            if (_candidates[i].Urgency > _candidates[worst].Urgency)
                worst = i;
        if (urgency < _candidates[worst].Urgency)
            _candidates[worst] = candidate;
    }

    // ---- placement and drawing ----

    // Vanilla's hotbar and buffs; life, mana and minimap; and the 3D status line with the control hints
    // right-aligned above it, which TerrariumSystem draws unscaled across the whole bottom.
    internal static void Reserved(int width, int height, float uiScale, Span<Rectangle> into)
    {
        int S(float v) => (int)(v * uiScale);
        // The minimap first: passing it sideways can lead under the hotbar, which then pushes down.
        into[0] = new Rectangle(width - S(300), 0, S(300), S(360));
        into[1] = new Rectangle(0, 0, S(580), S(150));
        into[2] = new Rectangle(0, height - 80, width, 80);
    }

    // On an ellipse near the screen edge; where the HUD is, it slides past it by the shorter way.
    internal static Vector2 Place(Vector2 direction, int width, int height, float uiScale, float radius)
    {
        Span<Rectangle> reserved = stackalloc Rectangle[3];
        Reserved(width, height, uiScale, reserved);
        var position = new Vector2(width * (0.5f + 0.42f * direction.X), height * (0.5f + 0.40f * direction.Y));
        foreach (Rectangle r in reserved)
        {
            if (position.X + radius <= r.Left || position.X - radius >= r.Right
                || position.Y + radius <= r.Top || position.Y - radius >= r.Bottom)
                continue;
            float y = r.Top <= 0 ? r.Bottom + radius + 1f : r.Top - radius - 1f;
            float x = r.Left - radius - 1f;
            // Only the minimap has room beside it: the hotbar and status lines are passed vertically.
            if (r.Left > 0 && MathF.Abs(x - position.X) < MathF.Abs(y - position.Y))
                position.X = x;
            else
                position.Y = y;
        }
        return position;
    }

    private static readonly Color EnemyColor = new(255, 96, 56), ShotColor = new(255, 206, 64), HitColor = new(255, 36, 44);

    // In the caller's screen-space AlphaBlend batch.
    internal static void DrawHud(SpriteBatch spriteBatch)
    {
        Update(FirstPerson3D.Dt);
        if (spriteBatch == null || TextureAssets.MagicPixel?.Value is not { } pixel)
            return;
        Draw(spriteBatch, pixel, Main.screenWidth, Main.screenHeight, Main.UIScale);
    }

    internal static void Draw(SpriteBatch spriteBatch, Texture2D pixel, int width, int height, float uiScale)
    {
        float unit = height / 1080f * 1.25f + 0.25f;
        foreach (ref readonly Arrow arrow in Arrows)
            if (arrow.Alpha > 0f)
                Chevron(spriteBatch, pixel, width, height, uiScale, arrow,
                    arrow.Key >= 1000 ? ShotColor : EnemyColor, unit * (20f + 16f * arrow.Near), unit * 5f);
        if (HitArrow.Alpha > 0f)
            Chevron(spriteBatch, pixel, width, height, uiScale, HitArrow, HitColor, unit * 52f, unit * 9f);
    }

    private static void Chevron(SpriteBatch spriteBatch, Texture2D pixel, int width, int height, float uiScale,
        in Arrow arrow, Color color, float size, float thickness)
    {
        Vector2 direction = arrow.Direction;
        Vector2 position = Place(direction, width, height, uiScale, size);
        float angle = MathF.Atan2(direction.Y, direction.X);
        int count = arrow.Behind ? 2 : 1; // a double chevron means behind
        for (int pass = 0; pass < 2; pass++)
        {
            Color paint = (pass == 0 ? Color.Black * 0.75f : color) * arrow.Alpha;
            float grow = pass == 0 ? thickness * 0.8f : 0f;
            for (int c = 0; c < count; c++)
            {
                Vector2 tip = position + direction * (size * 0.4f - c * size * 0.55f);
                for (int wing = -1; wing <= 1; wing += 2)
                {
                    float bend = angle + wing * MathHelper.ToRadians(137f);
                    var along = new Vector2(MathF.Cos(bend), MathF.Sin(bend));
                    spriteBatch.Draw(pixel, tip + along * (size * 0.36f), new Rectangle(0, 0, 1, 1), paint, bend,
                        new Vector2(0.5f, 0.5f), new Vector2(size * 0.72f + grow, thickness + grow), SpriteEffects.None, 0f);
                }
            }
        }
    }
}

public sealed class DangerPlayer : ModPlayer
{
    public override void PostHurt(Player.HurtInfo info)
    {
        if (!TerrariumSystem.Active3D || Player.whoAmI != Main.myPlayer)
            return;
        Vector3? source = null;
        if (info.DamageSource.TryGetCausingEntity(out Entity entity))
            source = entity switch
            {
                NPC npc => Enemy3D.GetWorldCenter(npc),
                Projectile shot => Danger3D.HitFrom(shot),
                Player other when other.whoAmI != Player.whoAmI
                    => new Vector3(other.Center.X / 16f, -other.Center.Y / 16f, World3D.HomeZAt(other.Center)),
                _ => null
            };
        Danger3D.RegisterHit(source, info.Damage, Player.statLifeMax2);
    }
}
