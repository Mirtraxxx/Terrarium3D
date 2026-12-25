using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Audio;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace Terrarium3D;

// Vanilla mounts in 3D: movement, contact damage and the drill (models are in
// Mount3D.Draw.cs). Numbers come from the live Mount data and formulas from
// Player/Mount.Hover; speeds inside this class are vanilla px/tick
// (1 px/tick = 3.75 blocks/s) and vy is positive downwards, as in vanilla.
public static partial class Mount3D
{
    private const float UnitsPerPx = 3.75f;
    private const float FallThreshold = 25f;

    private static int _state;          // Mount._frameState we drive: 0 idle, 1 run, 2 air, 3 flap, 4 swim
    private static int _flyTime;
    private static float _fatigue;
    private static int _jump;           // ticks of held-jump thrust left
    private static bool _prevJump;
    private static bool _grounded;
    private static bool _wet;
    private static int _wetSlime;
    private static int _lastType = -1;
    private static float _lastVy;
    private static Vector2 _planar;     // X/Z velocity
    private static float _fallPeak;
    private static uint _toggleTick;

    public static bool IsRiding
    {
        get
        {
            if (!TerrariumSystem.Active3D || Main.gameMenu || Minecart3D.IsRiding)
                return false;
            Player p = Main.LocalPlayer;
            return p?.mount is { Active: true } m && !p.dead && !IsCart(m);
        }
    }

    public static bool IsDrill => IsRiding && Main.LocalPlayer.mount.Type == MountID.Drill;

    // The drill leaves no hands free: vanilla sets Player.noItems while on it.
    public static bool BlocksItems => IsDrill;

    // Taller hitbox, and a camera at the rider's head.
    public static float HeightBoost => IsRiding ? Main.LocalPlayer.mount.HeightBoost / 16f : 0f;

    public static float EyeBoost
    {
        get
        {
            if (!IsRiding)
                return 0f;
            Mount m = Main.LocalPlayer.mount;
            int[] offsets = m._data.playerYOffsets;
            int px = offsets is { Length: > 0 } ? offsets[0] : m.HeightBoost;
            return Math.Clamp(px, 0, m.HeightBoost) / 16f;
        }
    }

    public static string Hint => IsDrill
        ? "Escavadora | [R] Sair  [Espaco/C] Subir/Descer  [Esq] Blocos  [Dir] Paredes"
        : Main.LocalPlayer.mount.CanHover() ? "Montaria | [R] Sair  [Espaco/C] Subir/Descer"
        : "Montaria | [R] Sair  [Espaco] Pular";

    private static bool IsCart(Mount m) => m.Cart
        || m.Type >= 0 && m.Type < MountID.Sets.Cart.Length && MountID.Sets.Cart[m.Type];

    private static bool In3D(Player p)
        => TerrariumSystem.Active3D && !Main.gameMenu && p != null && p.whoAmI == Main.myPlayer;

    // R is both vanilla's quick-mount key and the mod's cart key; when vanilla
    // used the press for a mount the cart must not take it as well.
    public static bool TookMountKey() => IsRiding || Main.GameUpdateCount - _toggleTick < 2;

    public static void Reset()
    {
        _state = _flyTime = _jump = _wetSlime = 0;
        _fatigue = _lastVy = _tilt = _lift = 0f;
        _prevJump = _wet = _grounded = false;
        _planar = Vector2.Zero;
        _lastType = -1;
        VoxelDamage.Clear();
        _beamCount = 0;
        Array.Clear(Sparks, 0, Sparks.Length);
        _shoulder = _shoulderBoost = 0f;
        _ghost = 1f;
        ClearOutline();
    }

    // ------------------------------------------------------------------
    // Movement
    // ------------------------------------------------------------------

    private static bool IgnoresPlatforms(int type) => type is 7 or 8 or 12 or 23 or 44 or 48;
    private static bool NoAutoStep(int type) => type is 7 or 8 or 12 or 44 or 49;
    private static bool IsSlime(int type) => type is 3 or 50;

    public readonly record struct Ride(bool DropThrough, bool AutoStep, int VerticalSteps, float MoveScale);

    // One 1/60 s tick of vanilla mount movement. False when no mount is ridden.
    public static bool UpdateRide(Player3D body, Player local, Vector3 wish, bool jump, bool down, out Ride ride)
    {
        ride = default;
        if (!IsRiding || local == null || SandboxHooks.FlyMode)
        {
            _lastType = -1;
            return false;
        }
        Mount mount = local.mount;
        int type = mount.Type;
        if (_lastType != type)
        {
            Reset();
            _lastType = type;
            _prevJump = jump;
            _lastVy = -body.Velocity.Y / UnitsPerPx;
            _fallPeak = body.Position.Y;
            _flyTime = mount._data.flightTimeMax;
        }

        // Liquid3D pushes Velocity.Y for a walking player; mounts have their own rules.
        bool wasWet = _wet;
        _wet = Liquid3D.IsPlayerInLiquid(body, out int liquid);
        float vy = _wet || wasWet ? _lastVy : -body.Velocity.Y / UnitsPerPx;
        _planar = new Vector2(body.Velocity.X, body.Velocity.Z) / UnitsPerPx;
        _grounded = body.OnGround;

        if (_wet && type is 5 or 7)
        {
            mount.Dismount(local); // bee and UFO shut off in liquid
            _lastType = -1;
            return false;
        }

        int savedState = mount._frameState;
        mount._frameState = _state;
        mount._flyTime = _flyTime;
        mount._fatigue = _fatigue;
        try
        {
            StepHorizontal(local, mount, wish);
            vy = StepVertical(local, mount, body, vy, jump, down, liquid);
            UpdateState(mount, jump, vy);
        }
        finally
        {
            mount._frameState = savedState; // UpdateFrame must still see the change
        }

        if (mount.CanHover() && MathF.Abs(vy) < 0.002f)
            vy = 0f; // vanilla's "not standing" epsilon
        body.Velocity = new Vector3(_planar.X, -vy, _planar.Y) * UnitsPerPx;
        // Slime and pogo mounts run vanilla's vertical collision twice in dry air.
        bool twice = !_grounded && !_wet && (IsSlime(type) && !(_wetSlime > 0 && !jump) || type == 43);
        float scale = !_wet || local.ignoreWater || local.merman ? 1f
            : liquid == LiquidID.Honey ? 0.25f : liquid == LiquidID.Shimmer ? 0.375f : 0.5f;
        ride = new Ride(down || IgnoresPlatforms(type), !NoAutoStep(type), twice ? 2 : 1, scale);
        UpdateTilt(mount);
        return true;
    }

    private static void StepHorizontal(Player local, Mount mount, Vector3 wish)
    {
        const float slow = 0.2f;
        float run = mount.RunSpeed, dash = mount.DashSpeed, acc = mount.Acceleration;
        if (mount.Type == MountID.CuteFishron && !local.MountFishronSpecial)
        {
            run /= 2f;
            dash /= 2f;
        }
        float drag = _grounded ? slow : slow * 0.5f;
        Vector2 dir = new(wish.X, wish.Z);
        float length = dir.Length();
        if (length < 0.05f)
        {
            _planar = Brake(_planar, drag);
            return;
        }
        dir /= length;
        float along = Vector2.Dot(_planar, dir);
        Vector2 side = _planar - dir * along;
        if (along < run)
        {
            if (along < -slow)
                along += slow;
            along += acc;
        }
        else if (along < dash && (_grounded || mount.CanFly()))
            along += acc * 0.2f;
        else
            along = MathF.Max(0f, along - drag);
        _planar = dir * along + Brake(side, slow);
    }

    private static Vector2 Brake(Vector2 v, float step)
    {
        float l = v.Length();
        return l <= step ? Vector2.Zero : v * ((l - step) / l);
    }

    private static float StepVertical(Player local, Mount mount, Player3D body, float vy, bool jump, bool down, int liquid)
    {
        int type = mount.Type;
        float speed = _planar.Length();
        bool pressed = jump && !_prevJump;
        _prevJump = jump;

        if (_grounded)
        {
            mount.ResetFlightTime(speed);
            _flyTime = mount._flyTime;
            _fatigue = mount._fatigue = 0f;
        }

        if (_wetSlime > 0)
            _wetSlime--;
        if (_wet && IsSlime(type))
        {
            // Slimes float up.
            _wetSlime = 30;
            if (vy > 2f)
                vy *= 0.9f;
            vy = MathF.Max(-4f, vy - 0.5f);
        }

        float jumpSpeed = mount.JumpSpeed(local, speed);
        bool swim = _wet && local.accFlipper;
        if (!jump)
            _jump = 0;
        else if (_jump > 0)
        {
            if (vy == 0f)
                _jump = 0;
            else
            {
                vy = -jumpSpeed;
                _jump--;
            }
        }
        else if ((_grounded || IsSlime(type) && _wetSlime > 0 || swim) && (pressed || mount.AutoJump))
        {
            _wetSlime = 0;
            vy = -jumpSpeed;
            _jump = mount.JumpHeight(local, speed);
            if (type == MountID.PogoStick)
                Play(SoundID.Item168, local);
        }

        (float gravity, float maxFall) = !_wet ? (0.4f, 10.01f) : liquid switch
        {
            LiquidID.Honey => (0.1f, 3.01f),
            LiquidID.Shimmer => (0.15f, 10.01f),
            _ => (0.2f, 5.01f)
        };

        if (mount.CanHover())
            return Hover(local, mount, body, vy, jump, down, gravity);

        if (mount.CanFly() && jump && _jump == 0)
        {
            if (_flyTime > 0)
            {
                _flyTime--;
                float lift = type == MountID.QueenSlime ? jumpSpeed * 0.5f : jumpSpeed;
                if (down)
                    vy *= 0.9f;
                else if (vy > 0f)
                    vy -= 0.5f;
                else if (vy > -lift * 1.5f)
                    vy -= 0.1f;
                return MathF.Max(vy, -lift * 1.5f);
            }
            if (!down)
            {
                gravity /= 3f;
                maxFall /= 3f;
            }
        }
        else if (local.slowFall && !down)
            gravity = jump ? gravity / 10f : gravity / 3f;
        return MathF.Min(vy + gravity, maxFall);
    }

    // Port of Mount.Hover.
    private static float Hover(Player local, Mount mount, Player3D body, float vy, bool jump, bool down, float gravity)
    {
        int type = mount.Type;
        bool tireless = type is 7 or 8 or 12 or 23 or 44 or 49;
        bool airborne = _state == 4 || _state == 2 && type != 49;
        if (!airborne)
        {
            if (!tireless)
                return vy + gravity;
            return vy == 0f && (!_grounded || down) ? 0.001f : vy;
        }

        float acc = mount.Acceleration;
        float power = type == 12 && !local.MountFishronSpecial ? 0.5f : 1f;
        bool canRise = true;
        if (!tireless)
        {
            if (_flyTime > 0)
                _flyTime--;
            else if (_fatigue < mount._fatigueMax)
                _fatigue += MathF.Max(0.25f, gravity / 0.4f / (local.slowFall ? 3f : 1f));
            else
                canRise = false;
        }
        float tired = tireless || mount._fatigueMax <= 0f ? 0f : _fatigue / mount._fatigueMax;
        bool book = type == MountID.DarkMageBook; // drifts level, then drops
        float lo = book ? 0f : 4f * tired;
        float hi = book ? down ? 8f : 0f : 4f * tired;
        if (lo == 0f)
            lo = -0.001f;
        if (hi == 0f)
            hi = -0.001f;
        if (!book && jump && canRise)
        {
            lo = -2f - 6f * (1f - tired);
            vy -= acc * power;
        }
        else if (down)
        {
            vy += acc * power;
            hi = 8f;
        }
        else if (book && !canRise)
        {
            vy += gravity;
            hi = 4f;
        }
        if (vy < lo)
            vy = lo - vy < acc ? lo : vy + acc * power;
        else if (vy > hi)
            vy = vy - hi < acc ? hi : vy - acc * power;
        _fallPeak = body.Position.Y;
        return vy;
    }

    private static void UpdateState(Mount mount, bool jump, float vy)
    {
        bool air = !_grounded || vy < -0.002f; // Hover idles at -0.001
        if (!air)
            _state = _planar.LengthSquared() > 1e-4f ? 1 : 0;
        else if (!mount.CanHover() && _flyTime > 0 && _jump == 0 && jump && mount.CanFly())
            _state = 3;
        else
            _state = _wet ? 4 : 2;
        if (air && mount.Type == MountID.QueenSlime && _flyTime > 0)
            _flyTime--; // vanilla's wing animation burns flight time too
    }

    // Called by Player3D.MoveMounted once collision has been resolved.
    public static void AfterMove(Player3D body, Player local, bool wasOnGround, bool onLiquid)
    {
        Mount mount = local.mount;
        _lastVy = -body.Velocity.Y / UnitsPerPx;
        if (_wet || onLiquid || mount.CanFly())
            _fallPeak = body.Position.Y;
        if (body.OnGround)
        {
            float fall = _fallPeak - body.Position.Y - FallThreshold - local.extraFall;
            if (!wasOnGround && fall > 0f && mount.Type != MountID.Bunny
                && !local.noFallDmg && !local.slowFall && !SandboxHooks.GodMode)
            {
                int damage = (int)(fall * 10f * mount.FallDamage);
                if (damage > 0)
                    local.Hurt(PlayerDeathReason.ByOther(0), damage, 0);
            }
            _fallPeak = body.Position.Y;
            if (mount.Type == MountID.PogoStick && !_prevJump && _planar.LengthSquared() > 0.01f)
            {
                body.Velocity.Y = MathF.Max(2f, mount.JumpSpeed(local, _planar.Length()) * 0.5f) * UnitsPerPx;
                body.OnGround = false;
                Play(SoundID.Item168, local);
            }
        }
        else
            _fallPeak = MathF.Max(_fallPeak, body.Position.Y);
        ContactAttacks(body, local, mount);
    }

    private static void Play(SoundStyle style, Player local)
    {
        try { SoundEngine.PlaySound(style, local.Center); }
        catch { /* audio is optional */ }
    }

    // Vanilla's mount rams and slime stomps, on the 3D hitboxes.
    private static void ContactAttacks(Player3D body, Player local, Mount mount)
    {
        float speed = _planar.Length(), run = mount.RunSpeed, dash = mount.DashSpeed;
        if (IsSlime(mount.Type))
        {
            if (_lastVy > 0f && _wetSlime == 0
                && Ram(body, local, body.Position, new Vector3(18f, 6f, 18f) / 16f, 40f, 5f, 10, 6))
            {
                body.Velocity.Y = 10f * UnitsPerPx;
                _lastVy = -10f;
                _fallPeak = body.Position.Y;
            }
            return;
        }
        (float min, float damage, float knock, int immune) = mount.Type switch
        {
            10 or 47 => (dash - run / 2f, 60f, 10f, 6),
            40 or 41 or 42 => (dash - run / 2f, 30f, 7f, 6),
            44 => (dash - run / 4f, 100f, 12f, 6),
            45 => (dash * 0.9f, 120f, 12f, 6),
            14 => (run / 2f, 90f, 10f, 6),
            17 => (run / 2f, 40f, 10f, 12),
            _ => (float.MaxValue, 0f, 0f, 0)
        };
        if (speed <= min)
            return;
        Vector3 front = new(_planar.X / speed, 0f, _planar.Y / speed);
        float half = Player3D.Height * 0.5f;
        Ram(body, local, body.Position + front * Player3D.HalfWidth + Vector3.Up * half,
            new Vector3(0.45f, half + 0.75f, 0.45f), damage, knock, 30, immune);
    }

    private static bool Ram(Player3D body, Player local, Vector3 center, Vector3 half, float baseDamage,
        float knockback, int npcImmune, int playerImmune)
    {
        foreach (NPC npc in Main.ActiveNPCs)
        {
            if (npc.dontTakeDamage || npc.friendly || npc.immune[local.whoAmI] != 0 || Enemy3D.IsPassive(npc))
                continue;
            Vector3 d = Enemy3D.GetWorldCenter(npc) - center;
            float w = npc.width / 32f, h = npc.height / 32f;
            if (MathF.Abs(d.X) > half.X + w || MathF.Abs(d.Y) > half.Y + h || MathF.Abs(d.Z) > half.Z + w
                || !local.CanNPCBeHitByPlayerOrPlayerProjectile(npc))
                continue;
            int damage = (int)local.GetTotalDamage(DamageClass.Summon).ApplyTo(baseDamage);
            local.ApplyDamageToNPC(npc, damage, knockback, d.X >= 0f ? 1 : -1, false, DamageClass.Summon);
            Vector3 push = new(body.Velocity.X, 0f, body.Velocity.Z);
            if (push.LengthSquared() > 0.01f)
                Enemy3D.ApplyKnockback(npc, Vector3.Normalize(push) * knockback);
            npc.immune[local.whoAmI] = npcImmune;
            local.GiveImmuneTimeForCollisionAttack(playerImmune);
            return true;
        }
        return false;
    }

    // ------------------------------------------------------------------
    // Drill Containment Unit
    // ------------------------------------------------------------------

    private const int HitsPerTick = 2;       // Mount.amountOfBeamsAtOnce with a one-tick cooldown
    private const float BlockReach = 14f, BlockOvershoot = 2f, BlockRadius = 65.6f / 32f;
    private const float WallOvershoot = 3f, WallRadius = 97.6f / 32f;

    private static readonly Dictionary<(int X, int Y, int Z), int> VoxelDamage = new();
    private static readonly List<(float Key, int X, int Y, int Z)> Candidates = new(512);
    private static readonly Vector3[] Beams = new Vector3[HitsPerTick * 2];
    private static int _beamCount;
    private static Vector3 _aim = Vector3.UnitX;
    private static Vector3 _target;      // where the drill's ray meets the crosshair's

    private enum Voxel { None, Block, Platform, PlacedProp, TileProp }

    private static Vector3 Center(Player3D body)
        => body.Position + new Vector3(0f, (42 + Main.LocalPlayer.mount.HeightBoost) / 32f, 0f);

    // Runs every tick; true while the drill owns the mouse buttons.
    public static bool UpdateAbility(float dt, Player local, Player3D body, Vector3 eye, Vector3 dir, bool left, bool right, bool diorama)
    {
        UpdateSparks(dt);
        _beamCount = 0;
        if (Minecart3D.IsRiding && local?.mount is { Active: true } m && !IsCart(m))
            m.Dismount(local); // a rail cart was boarded from the saddle
        if (!IsDrill)
        {
            UpdateView(body, false, false, default);
            ClearOutline();
            return false;
        }

        Vector3 center = Center(body);
        Vector3 aim = DrillAim(center, eye, dir, diorama, out float length, out _);
        Vector3 smooth = _aim * 0.85f + aim * 0.15f;
        _aim = smooth.LengthSquared() > 1e-4f ? Vector3.Normalize(smooth) : aim;

        if (left)
            DrillBlocks(local, center, aim, length);
        else
            VoxelDamage.Clear();
        if (right)
            DrillWalls(local, center, eye, dir);
        // Aimed again: the outline is of what the next tick would break.
        aim = DrillAim(center, eye, dir, diorama, out length, out _target);
        UpdateOutline(local, center, aim, length, eye, dir);
        UpdateView(body, true, left || right, _target);
        return true;
    }

    // The drill's ray from the machine towards the crosshair, and how far it digs.
    private static Vector3 DrillAim(Vector3 center, Vector3 eye, Vector3 dir, bool diorama, out float length, out Vector3 target)
    {
        float reach = BlockReach;
        Vector3 aim;
        if (diorama)
        {
            // The cursor ray starts at the far camera: aim at what it points to.
            target = TerrariumSystem.CurrentTarget is { } hit
                ? new Vector3(hit.Tx + 0.5f, -(hit.Ty + 0.5f), hit.Z + 0.5f)
                : eye + dir * (MathF.Abs(dir.Z) > 0.01f ? (center.Z - eye.Z) / dir.Z : 20f);
            aim = target - center;
            reach = MathF.Min(BlockReach, aim.Length());
        }
        else
        {
            // Over the shoulder the two rays meet on the block under the crosshair;
            // from the rider's own eye they meet at full reach.
            target = eye + dir * (ThirdPerson && Raycast3D.Cast(eye, dir, BlockReach, out var hit) ? hit.Distance + 0.05f : BlockReach);
            aim = target - center;
        }
        length = reach + BlockOvershoot;
        return aim.LengthSquared() > 1e-4f ? Vector3.Normalize(aim) : Vector3.UnitX;
    }

    // Every voxel within the beam's width, keyed nearest slice first.
    private static void CollectBlocks(Vector3 center, Vector3 aim, float length)
    {
        Candidates.Clear();
        Vector3 end = center + aim * length, pad = new(BlockRadius);
        Vector3 min = Vector3.Min(center, end) - pad, max = Vector3.Max(center, end) + pad;
        for (int x = (int)MathF.Floor(min.X); x <= max.X; x++)
        for (int y = (int)MathF.Floor(min.Y); y <= max.Y; y++)
        for (int z = (int)MathF.Floor(min.Z); z <= max.Z; z++)
        {
            Vector3 d = new Vector3(x + 0.5f, y + 0.5f, z + 0.5f) - center;
            float t = Vector3.Dot(d, aim);
            if (t < 0f || t > length)
                continue;
            float r = (d - aim * t).Length();
            if (r <= BlockRadius)
                Candidates.Add((MathF.Floor(t) * 8f + r, x, -y - 1, z));
        }
    }

    private static void DrillBlocks(Player local, Vector3 center, Vector3 aim, float length)
    {
        CollectBlocks(center, aim, length);
        Candidates.Sort(static (a, b) => a.Key.CompareTo(b.Key));

        int hits = 0;
        bool altar = false;
        foreach (var (_, tx, ty, z) in Candidates)
        {
            Voxel kind = Classify(tx, ty, z, out ushort type);
            if (kind == Voxel.None)
                continue;
            if (Spared(tx, ty, type, kind))
            {
                // It takes no beam, so it cannot stall the drill; an altar still bites.
                if (!altar && type == TileID.DemonAltar && !Main.hardMode)
                {
                    altar = true;
                    HitBlock(local, tx, ty, z, type, kind);
                }
                continue;
            }
            HitBlock(local, tx, ty, z, type, kind);
            AddBeam(center, new Vector3(tx + 0.5f, -(ty + 0.5f), z + 0.5f));
            if (++hits == HitsPerTick)
                break;
        }
    }

    // Hit or not, this voxel never breaks under the drill.
    private static bool Spared(int tx, int ty, ushort type, Voxel kind)
        => type == TileID.DemonAltar && !Main.hardMode
            || kind == Voxel.TileProp && HoldsItems(tx, ty, type) || PickDamage(type) <= 0;

    // What the drill can hit in this voxel; None for air and tiles vanilla refuses.
    private static Voxel Classify(int tx, int ty, int z, out ushort type)
    {
        type = 0;
        if (!World3D.InBounds(tx, ty, z) || !WorldGen.InWorld(tx, ty))
            return Voxel.None;
        Tile tile = Main.tile[tx, ty];
        Voxel kind;
        if (World3D.TryGetTileType(tx, ty, z, out type))
            kind = Voxel.Block;
        else if (World3D.TryGetPlatformType(tx, ty, z, out type))
            kind = Voxel.Platform;
        else if (z != World3D.HomeOf(tx, ty) && World3D.TryGetOverride(tx, ty, z, out type))
            kind = Voxel.PlacedProp;
        else if (tile.HasTile && !Main.tileSolid[tile.TileType] && !Main.tileSolidTop[tile.TileType]
            && (int)MathF.Floor(World3D.GetPropZ(tx, ty, tile.TileType)) == z)
        {
            type = tile.TileType;
            kind = Voxel.TileProp;
        }
        else
            return Voxel.None;
        // Only voxels backed by the real tile can hold up a chest or be actuated.
        bool real = tile.HasTile && (z == World3D.Home(tx, ty) || kind == Voxel.TileProp);
        return real && (tile.IsActuated || !WorldGen.CanKillTile(tx, ty)) ? Voxel.None : kind;
    }

    private static void HitBlock(Player local, int tx, int ty, int z, ushort type, Voxel kind)
    {
        if (type == TileID.DemonAltar && !Main.hardMode)
        {
            local.Hurt(PlayerDeathReason.ByOther(4), local.statLife / 2, -local.direction);
            return;
        }
        if (local.noBuilding || kind == Voxel.TileProp && HoldsItems(tx, ty, type))
            return;
        var key = (tx, ty, z);
        if (VoxelDamage.Count > 1000)
            VoxelDamage.Clear();
        VoxelDamage.TryGetValue(key, out int damage);
        damage += PickDamage(type);
        if (damage < 100)
        {
            VoxelDamage[key] = damage;
            return;
        }
        VoxelDamage.Remove(key);
        switch (kind)
        {
            case Voxel.Block:
                World3D.MineBlock(tx, ty, z);
                break;
            case Voxel.Platform:
                World3D.MinePlatform(tx, ty, z);
                break;
            case Voxel.PlacedProp:
                World3D.MineOverrideProp(tx, ty, z);
                break;
            case Voxel.TileProp:
                Item3D.RecordDropHint(tx + 0.5f, -(ty + 0.5f), World3D.GetPropZ(tx, ty, type));
                World3D.EditTiles(tx, ty, () => WorldGen.KillTile(tx, ty, noItem: false));
                break;
        }
    }

    // Dressed mannequins and loaded weapon racks do not break.
    private static bool HoldsItems(int tx, int ty, ushort type)
    {
        int loaded = type is TileID.Mannequin or TileID.Womannequin ? 100 : type == TileID.WeaponsRack ? 5000 : 0;
        if (loaded == 0)
            return false;
        for (int x = tx - 2; x <= tx + 2; x++)
        for (int y = ty - 2; y <= ty + 2; y++)
            if (WorldGen.InWorld(x, y) && Main.tile[x, y].TileType == type && Main.tile[x, y].TileFrameX >= loaded)
                return true;
        return false;
    }

    // Player.GetPickaxeDamage at the drill's 210% pick power, for a 3D voxel's
    // type (which may differ from the 2D tile). Every vanilla gate passes at 210.
    private static int PickDamage(ushort type)
    {
        int pick = Mount.drillPickPower;
        if (type is TileID.Stalactite or TileID.VineFlowers || Main.tileRope[type])
            return 100;
        int damage = Main.tileNoFail[type] ? 100 : 0;
        if (TileLoader.GetTile(type) is { } modTile)
            return modTile.MinPick > pick ? 0 : damage + (int)(pick / modTile.MineResist);
        damage += type switch
        {
            TileID.Ebonstone or TileID.Hellstone or TileID.Pearlstone or TileID.Crimstone => pick / 2,
            _ when Main.tileDungeon[type] => pick / 2,
            TileID.Tombstones => pick * 2,
            TileID.Spikes or TileID.WoodenSpikes => pick / (Main.getGoodWorld ? 4 : 3),
            TileID.LihzahrdBrick or TileID.Adamantite or TileID.Titanium => pick / 4,
            TileID.Cobalt or TileID.Palladium => pick / 2,
            TileID.Mythril or TileID.Orichalcum => pick / 3,
            TileID.Chlorophyte => pick / 5,
            _ => pick
        };
        return type == TileID.DesertFossil ? damage + 5 : damage;
    }

    // Every wall cell within the beam's width, keyed nearest first.
    private static void CollectWalls(Vector3 center, Vector3 eye, Vector3 dir)
    {
        // Walls are the 2D back plane, so the beam sweeps the X/Y plane, like
        // vanilla, toward the spot on that plane where the player looks.
        Vector2 start = new(center.X, -center.Y);
        Vector2 delta;
        if (dir.Z > 0.001f)
        {
            Vector3 hit = eye + dir * ((Renderer3D.WallZ - eye.Z) / dir.Z);
            delta = new Vector2(hit.X, -hit.Y) - start;
        }
        else
            delta = new Vector2(dir.X, -dir.Y) * 1000f;
        float dist = delta.Length();
        Vector2 aim = dist > 1e-3f ? delta / dist : Vector2.UnitX;
        float length = MathF.Min(dist, BlockReach) + WallOvershoot;
        Vector2 end = start + aim * length;

        Candidates.Clear();
        Vector2 min = Vector2.Min(start, end) - new Vector2(WallRadius), max = Vector2.Max(start, end) + new Vector2(WallRadius);
        for (int x = (int)MathF.Floor(min.X); x <= max.X; x++)
        for (int y = (int)MathF.Floor(min.Y); y <= max.Y; y++)
        {
            Vector2 d = new Vector2(x + 0.5f, y + 0.5f) - start;
            float t = Vector2.Dot(d, aim), r = MathF.Abs(d.X * aim.Y - d.Y * aim.X);
            // The slice the drill floats in counts, or looking straight ahead finds nothing.
            if (t >= -0.71f && t <= length && r <= WallRadius)
                Candidates.Add((MathF.Floor(t) * 8f + r, x, y, 0));
        }
    }

    private static void DrillWalls(Player local, Vector3 center, Vector3 eye, Vector3 dir)
    {
        CollectWalls(center, eye, dir);
        Candidates.Sort(static (a, b) => a.Key.CompareTo(b.Key));

        int hits = 0;
        foreach (var (_, tx, ty, _) in Candidates)
        {
            if (!WorldGen.InWorld(tx, ty) || Main.tile[tx, ty].WallType == WallID.None || !Player.CanPlayerSmashWall(tx, ty))
                continue;
            if (!local.noBuilding)
                World3D.EditTiles(tx, ty, () => WorldGen.KillWall(tx, ty));
            AddBeam(center, new Vector3(tx + 0.5f, -(ty + 0.5f), Renderer3D.WallZ));
            if (++hits == HitsPerTick)
                break;
        }
    }

    private static void AddBeam(Vector3 center, Vector3 target)
    {
        if (_beamCount < Beams.Length)
            Beams[_beamCount++] = target;
        // Two blue sparks thrown sideways per hit (dust 230 in vanilla).
        Basis(Vector3.Normalize(target - center), out Vector3 up, out Vector3 right);
        for (int i = 0; i < 2; i++)
        {
            float a = Random.Shared.NextSingle() * MathF.Tau;
            Vector3 v = (up * MathF.Sin(a) + right * MathF.Cos(a)) * (2f + 2f * Random.Shared.NextSingle()) * UnitsPerPx;
            Sparks[_nextSpark++ % Sparks.Length] = new Spark { Pos = target, Vel = v, Life = 0.45f };
        }
    }

    private struct Spark { public Vector3 Pos, Vel; public float Life; }
    private static readonly Spark[] Sparks = new Spark[192];
    private static uint _nextSpark;

    private static void UpdateSparks(float dt)
    {
        float drag = MathF.Pow(0.92f, dt * 60f);
        foreach (ref Spark s in Sparks.AsSpan())
        {
            if (s.Life <= 0f)
                continue;
            s.Life -= dt;
            s.Pos += s.Vel * dt;
            s.Vel *= drag;
        }
    }

    private static void Basis(Vector3 dir, out Vector3 up, out Vector3 right)
    {
        right = Vector3.Normalize(Vector3.Cross(dir, MathF.Abs(dir.Y) > 0.98f ? Vector3.UnitX : Vector3.UnitY));
        up = Vector3.Cross(right, dir);
    }

    // ------------------------------------------------------------------
    // Hooks on the vanilla mount code
    // ------------------------------------------------------------------

    internal static void InstallHooks()
    {
        // The 2D drill and mount guns would act on the hidden 2D plane.
        On_Mount.UseDrill += (orig, self, player) =>
        {
            if (!In3D(player))
                orig(self, player);
        };
        On_Mount.UseAbility += (orig, self, player, mouse, on) =>
        {
            if (!In3D(player) || IsCart(self))
                orig(self, player, mouse, on);
        };
        On_Player.CollideWithNPCs += (orig, self, rect, damage, knockback, npcImmune, playerImmune, damageType) =>
            In3D(self) ? 0 : orig(self, rect, damage, knockback, npcImmune, playerImmune, damageType);
        // The 2D body stands still between syncs: animate from the 3D motion.
        On_Mount.UpdateFrame += (orig, self, player, state, velocity) =>
        {
            if (In3D(player) && IsCart(self))
            {
                orig(self, player, state, Minecart3D.Motion);
                return;
            }
            if (!In3D(player) || _lastType != self.Type)
            {
                orig(self, player, state, velocity);
                return;
            }
            Vector2 saved = player.velocity;
            player.velocity = new Vector2(_planar.Length() * player.direction, _lastVy);
            self._flyTime = _flyTime;
            self._fatigue = _fatigue;
            try { orig(self, player, _state, player.velocity); }
            finally { player.velocity = saved; }
        };
        On_Player.CanFitSpace += (orig, self, boost) =>
            In3D(self) ? TerrariumSystem.Player.HasRoom(Player3D.BodyHeight + boost / 16f) : orig(self, boost);
        On_Player.QuickMount += (orig, self) =>
        {
            if (!In3D(self))
            {
                orig(self);
                return;
            }
            if (Minecart3D.IsRiding || !self.mount.Active && Minecart3D.WouldBoard(TerrariumSystem.Player))
                return; // the same key boards and leaves the 3D cart
            bool was = self.mount.Active;
            orig(self);
            if (self.mount.Active != was)
                _toggleTick = Main.GameUpdateCount;
        };
        // Minecart3D rides, rams and presses plates. Vanilla's own cart, on the 2D body under it, would do all
        // of it again without knowing the depth; it only keeps the effects, which want the cart's real speed.
        On_Mount.UpdateEffects += (orig, self, player) =>
        {
            if (!In3D(player) || !IsCart(self))
            {
                orig(self, player);
                return;
            }
            Vector2 saved = player.velocity;
            player.velocity = Minecart3D.Motion;
            try { orig(self, player); }
            finally { player.velocity = saved; }
        };
        On_Player.JumpMovement += (orig, self) =>
        {
            if (!In3D(self) || !Minecart3D.IsRiding)
                orig(self);
        };
        On_Minecart.TrackCollision += (On_Minecart.orig_TrackCollision orig, Player player, ref Vector2 position, ref Vector2 velocity,
            ref Vector2 lastBoost, int width, int height, bool down, bool up, int fallStart, bool trackOnly, Mount.MountDelegatesData sounds) =>
            In3D(player) ? default : orig(player, ref position, ref velocity, ref lastBoost, width, height, down, up, fallStart, trackOnly, sounds);
        // Off the track vanilla lets go of the cart at the first step, also in the middle of a jump.
        On_Minecart.OnTrack += (orig, position, width, height) =>
            TerrariumSystem.Active3D && Minecart3D.IsRiding || orig(position, width, height);
        // The Digging Molecart digs where the cart is steered.
        On_Player.TryUsingDiggerCart += (orig, self) =>
        {
            if (!In3D(self) || !Minecart3D.IsRiding)
            {
                orig(self);
                return;
            }
            (bool up, bool down) = (self.controlUp, self.controlDown);
            (self.controlUp, self.controlDown) = (Minecart3D.SteersUp, Minecart3D.SteersDown);
            try { orig(self); }
            finally { (self.controlUp, self.controlDown) = (up, down); }
        };
        On_Player.QuickMinecart += (orig, self) =>
        {
            if (!In3D(self))
                orig(self);
        };
        On_Player.QuickMinecartSnap += (orig, self) => !In3D(self) && orig(self);
    }
}

public sealed class Mount3DSystem : ModSystem
{
    public override void Load()
    {
        if (!Main.dedServ)
            Mount3D.InstallHooks();
    }

    public override void OnWorldLoad() => Mount3D.Reset();
    public override void OnWorldUnload() => Mount3D.Reset();

    public override void Unload()
    {
        if (!Main.dedServ)
            Main.QueueMainThreadAction(Mount3D.Dispose);
    }
}

public partial class Player3D
{
    // Room for a standing body of this height at the current feet position.
    public bool HasRoom(float height)
    {
        if (Ramps3D.On)
            return !Ramps3D.Hits(Position, Position, HalfWidth, height, -1, out _, out _, out _, out _, out _, out _);
        int y1 = (int)MathF.Floor(Position.Y + height - 0.01f);
        for (int x = (int)MathF.Floor(Position.X - HalfWidth); x <= (int)MathF.Floor(Position.X + HalfWidth - Eps); x++)
        for (int y = (int)MathF.Floor(Position.Y + 0.05f); y <= y1; y++)
        for (int z = (int)MathF.Floor(Position.Z - HalfWidth); z <= (int)MathF.Floor(Position.Z + HalfWidth - Eps); z++)
            if (World3D.IsSolid(x, -y - 1, z))
                return false;
        return true;
    }

    // Collision for one mounted tick; replaces walking, boots, wings and dashes.
    private void MoveMounted(float dt, Player local, Mount3D.Ride ride)
    {
        _coyoteTimer = _dashTimer = _extraJumpThrustTimer = _wingTimeMax = 0f;
        _rocketTimeMax = 0; // hides the wing fuel bar
        IsBootRunning = false;
        _jumpTicks = 0;
        _stepCooldown = MathF.Max(0f, _stepCooldown - dt);
        _steppedThisTick = false;

        bool wasOnGround = OnGround, onLiquid = false;
        float move = dt * ride.MoveScale;
        Move(ref Velocity.X, move, axis: 0, wasOnGround && ride.AutoStep);
        Move(ref Velocity.Z, move, axis: 2, wasOnGround && ride.AutoStep);
        for (int i = 0; i < ride.VerticalSteps; i++)
        {
            float prevY = Position.Y;
            Move(ref Velocity.Y, move, axis: 1, wasOnGround);
            if (!ride.DropThrough && Velocity.Y <= 0f && !OnGround)
                onLiquid = Land(prevY, local);
        }
        // A hovering mount parked on the floor has no downward speed to land with.
        if (!OnGround && Velocity.Y <= 0f && Position.Y - MathF.Floor(Position.Y) < 0.02f && HasSolidSupportAt(Position.Y))
        {
            OnGround = true;
            Velocity.Y = 0f;
        }
        if (Main.maxTilesX > 0)
            Position.X = Math.Clamp(Position.X, HalfWidth, Main.maxTilesX - HalfWidth);
        Position.Z = Math.Clamp(Position.Z, HalfWidth, World3D.Depth - HalfWidth);
        _fallPeakY = Position.Y;
        Mount3D.AfterMove(this, local, wasOnGround, onLiquid);
    }
}
