using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.Audio;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.ModLoader;

namespace Terrarium3D;

public static class Melee3D
{
    private enum Kind { None, Slash, Chop, Jab, Spear, Boomerang, Flail, Beam, Star, Spore, Wave, Burst }

    // Separate combat and cosmetic slots so a shower of sparks cannot evict a projectile.
    private sealed class Effect3D
    {
        public Kind Kind;
        public int Type, Damage, Crit, Side;
        public float Age, Life, Reach, Knock;
        public Vector3 Pos, Aim, Right, Up, Velocity;
        public Color Tint;
        public bool Returning, Triggered;
        public int HitCount;
        public readonly float[] NextHit = new float[Main.maxNPCs];
    }

    private const int CombatSlots = 48;
    private static readonly Effect3D[] Pool = new Effect3D[CombatSlots + 64];
    private static int _burstIndex, _side = 1;
    private static BasicEffect _effect;
    private static readonly VertexPositionColor[] Mesh = new VertexPositionColor[24576];
    private static readonly VertexPositionColorTexture[] Sprite = new VertexPositionColorTexture[6];
    private static int _count;
    private static Vector3 _cameraRight, _cameraUp, _cameraBack;

    static Melee3D()
    {
        for (int i = 0; i < Pool.Length; i++)
            Pool[i] = new Effect3D();
    }

    public static void Reset()
    {
        foreach (var e in Pool) e.Kind = Kind.None;
        _side = 1;
        _burstIndex = _count = 0;
    }

    public static void Dispose()
    {
        Reset();
        _effect?.Dispose();
        _effect = null;
    }

    private static Kind Profile(Item item)
    {
        if (item == null || item.IsAir || item.damage <= 0) return Kind.None;
        // Chop tools are melee even when their class is not Melee.
        if (item.pick > 0 || item.axe > 0 || item.hammer > 0) return Kind.Chop;
        // Only real melee weapons belong here: Magic/Ranged/Summon weapons
        // (e.g. Wand of Sparking) must fall through to RangedMagic3D.
        if (!item.CountsAsClass(DamageClass.Melee)) return Kind.None;
        // Consumable thrown weapons (Shuriken, Throwing Knife, Grenade...)
        // are handled by RangedMagic3D, never as a boomerang/slash.
        if (item.consumable && item.shoot != ProjectileID.None) return Kind.None;
        switch (item.type)
        {
            case ItemID.WoodenBoomerang or ItemID.EnchantedBoomerang or ItemID.IceBoomerang
                or ItemID.Flamarang or ItemID.ThornChakram: return Kind.Boomerang;
            case ItemID.Mace or ItemID.FlamingMace or ItemID.BallOHurt or ItemID.TheMeatball
                or ItemID.Sunfury or ItemID.BlueMoon: return Kind.Flail;
            case ItemID.Spear or ItemID.Trident or ItemID.DarkLance or ItemID.TheRottedFork:
                return Kind.Spear;
            case ItemID.Gladius or ItemID.Ruler: return Kind.Jab;
            case ItemID.Starfury or ItemID.EnchantedSword or ItemID.IceBlade or ItemID.BladeofGrass
                or ItemID.FieryGreatsword or ItemID.NightsEdge or ItemID.LightsBane
                or ItemID.BloodButcherer or ItemID.Muramasa: return Kind.Slash;
            case ItemID.TerraBlade: return Kind.Slash;
        }
        // Projectile-only melee weapons (other boomerangs, spears, flails, yoyos, thrown/held)
        // run through vanilla ItemCheck in 3D instead of faking a sword slash.
        if (item.noMelee && item.shoot > ProjectileID.None) return Kind.None;
        return item.useStyle switch
        {
            ItemUseStyleID.Rapier => Kind.Jab,
            ItemUseStyleID.Swing => Kind.Slash,
            _ => Kind.None
        };
    }

    private static bool IsKeptSpecial(int type) => type is ItemID.WoodenBoomerang or ItemID.EnchantedBoomerang
        or ItemID.IceBoomerang or ItemID.Flamarang or ItemID.ThornChakram
        or ItemID.Mace or ItemID.FlamingMace or ItemID.BallOHurt or ItemID.TheMeatball
        or ItemID.Sunfury or ItemID.BlueMoon
        or ItemID.Spear or ItemID.Trident or ItemID.DarkLance or ItemID.TheRottedFork
        or ItemID.Gladius or ItemID.Ruler
        or ItemID.Starfury or ItemID.EnchantedSword or ItemID.IceBlade or ItemID.BladeofGrass
        or ItemID.NightsEdge or ItemID.TerraBlade;

    public static bool IsMeleeWeapon(Item item) => Profile(item) != Kind.None;

    // True when Melee3D handles the entire attack (so vanilla ItemCheck is suppressed).
    // Swords with projectiles not in IsKeptSpecial return false so Melee3D swings the blade
    // while vanilla ItemCheck fires the real projectile in 3D.
    public static bool HandlesExclusively(Item item)
    {
        if (Profile(item) == Kind.None) return false;
        if (item.type == ItemID.StaffofRegrowth) return false; // plants grass on dirt via vanilla ItemCheck
        return item.shoot <= ProjectileID.None || item.pick > 0 || item.axe > 0 || item.hammer > 0 || IsKeptSpecial(item.type);
    }

    private static Color Palette(int type) => type switch
    {
        ItemID.Starfury => new Color(255, 113, 195),
        ItemID.TerraBlade => new Color(72, 255, 130),
        ItemID.IceBlade or ItemID.IceBoomerang => new Color(143, 224, 255),
        ItemID.EnchantedSword or ItemID.EnchantedBoomerang => new Color(49, 255, 235),
        ItemID.BladeofGrass or ItemID.ThornChakram => new Color(111, 247, 57),
        ItemID.FieryGreatsword or ItemID.Flamarang or ItemID.FlamingMace or ItemID.Sunfury => new Color(255, 91, 19),
        ItemID.NightsEdge or ItemID.DarkLance => new Color(159, 68, 255),
        ItemID.LightsBane => new Color(111, 76, 200),
        ItemID.BloodButcherer or ItemID.TheMeatball or ItemID.TheRottedFork => new Color(255, 35, 66),
        ItemID.Muramasa or ItemID.BlueMoon => new Color(39, 169, 255),
        _ => new Color(218, 227, 255)
    };

    private static Vector3 Unit(Vector3 v, Vector3 fallback) =>
        v.LengthSquared() > 0.00001f ? Vector3.Normalize(v) : fallback;

    private static Vector3 Facing(Player3D p) => new(-MathF.Sin(p.FacingYaw), 0, -MathF.Cos(p.FacingYaw));
    private static Vector3 Hand(Player3D p) => p.Position + Vector3.Up * 1.48f
        + Vector3.Cross(Facing(p), Vector3.Up) * .39f + Facing(p) * .22f;

    private static Effect3D Spawn(Kind kind, int type, Vector3 pos, Vector3 aim, float life)
    {
        int index = 0;
        if (kind == Kind.Burst)
        {
            index = CombatSlots + _burstIndex;
            _burstIndex = (_burstIndex + 1) % (Pool.Length - CombatSlots);
        }
        else
        {
            for (int i = 0; i < CombatSlots; i++)
            {
                if (Pool[i].Kind == Kind.None) { index = i; break; }
                if (Pool[i].Age > Pool[index].Age) index = i;
            }
        }
        var e = Pool[index];
        e.Kind = kind;
        e.Type = type;
        e.Pos = pos;
        e.Aim = aim;
        e.Right = Unit(Vector3.Cross(aim, Vector3.Up), Vector3.UnitX);
        e.Up = Vector3.Cross(e.Right, aim);
        e.Velocity = Vector3.Zero;
        e.Life = life;
        e.Age = 0;
        e.Side = _side;
        e.Tint = Palette(type);
        e.Returning = e.Triggered = false;
        e.HitCount = 0;
        e.Reach = 1;
        if (kind != Kind.Burst) Array.Clear(e.NextHit);
        return e;
    }

    private static void Burst(Vector3 pos, int type, float size)
    {
        var b = Spawn(Kind.Burst, type, pos, Vector3.Up, size > 1 ? .38f : .21f);
        b.Reach = size;
    }

    private static bool Solid(Vector3 v) => World3D.IsSolid((int)MathF.Floor(v.X),
        -(int)MathF.Floor(v.Y) - 1, (int)MathF.Floor(v.Z));

    private static Vector3 Center(NPC n) => Enemy3D.GetWorldCenter(n);
    private static bool Enemy(NPC n, Player local) => n != null && n.active && !n.friendly && !n.townNPC && !n.dontTakeDamage
        && n.life > 0 && n.lifeMax > 0 && !n.immortal
        && !(local != null && local.dontHurtCritters && Enemy3D.IsPassive(n));

    // Nearest point on a swept shaft/projectile to the enemy's world-space hit box.
    private static bool Contact(NPC n, Vector3 a, Vector3 b, float radius, out Vector3 point)
    {
        Vector3 center = Center(n);
        Vector3 half = new(MathF.Max(.45f, n.width / 32f), MathF.Max(.45f, n.height / 32f), Math.Clamp(n.width / 32f, .45f, 3.8f));
        Vector3 delta = b - a;
        float length = MathF.Max(.00001f, delta.LengthSquared());
        point = a + delta * Math.Clamp(Vector3.Dot(center - a, delta) / length, 0f, 1f);
        Vector3 nearest = Vector3.Clamp(point, center - half, center + half);
        point = a + delta * Math.Clamp(Vector3.Dot(nearest - a, delta) / length, 0f, 1f);
        return Vector3.DistanceSquared(nearest, point) <= radius * radius;
    }

    private static Vector3 Trace(Vector3 start, Vector3 dir, float distance)
    {
        for (float d = .15f; d < distance; d += .15f)
            if (Solid(start + dir * d)) return start + dir * (d - .15f);
        return start + dir * distance;
    }

    private static Vector3 Target(Player local, Vector3 eye, Vector3 aim, float distance, bool external)
    {
        Vector3 end = external ? eye + aim * distance : Trace(eye, aim, distance);
        Vector3 target = end;
        float best = Vector3.DistanceSquared(eye, end);
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC n = Main.npc[i];
            if (!Enemy(n, local) || !Contact(n, eye, end, .32f, out Vector3 hit)) continue;
            float d = Vector3.DistanceSquared(eye, hit);
            if (d >= best) continue;
            best = d;
            target = Center(n);
        }
        return target;
    }

    public static bool TryAttack(Player local, Player3D player, Vector3 eye, Vector3 aimDir, out float cooldown)
    {
        cooldown = 0;
        Item item = local.HeldItem;
        Kind kind = Profile(item);
        if (kind == Kind.None || local.dead || local.frozen || local.webbed || local.stoned || local.cursed || local.noItems) return false;
        Vector3 hand = Hand(player);
        Vector3 aim = Unit(aimDir, Facing(player));
        bool external = Vector3.DistanceSquared(eye, hand) > 9;
        Vector3 target;
        if (external)
        {
            float plane = MathF.Abs(aim.Z) > .001f ? (player.Position.Z - eye.Z) / aim.Z : 20;
            target = Target(local, eye, aim, 60, true);
            if (Vector3.DistanceSquared(eye, target) >= 3599)
                target = eye + aim * Math.Clamp(plane, 0f, 60f);
            aim = Unit(target - hand, Facing(player));
        }
        else target = Target(local, eye, aim, 16, false);

        float reach = kind switch
        {
            Kind.Chop => 3.2f,
            Kind.Jab => 3.65f,
            Kind.Spear => 6.8f,
            _ => item.type == ItemID.TerraBlade ? 5.4f :
                item.type is ItemID.FieryGreatsword or ItemID.NightsEdge ? 5.1f :
                Math.Clamp(2.4f + item.width * .035f, 3f, 4.45f)
        } * item.scale;
        if (kind == Kind.Chop)
        {
            Vector3 end = Trace(hand, aim, reach);
            bool found = false;
            for (int i = 0; i < Main.maxNPCs && !found; i++)
            {
                NPC n = Main.npc[i];
                found = Enemy(n, local) && Vector3.Dot(Center(n) - hand, aim) > 0
                    && Contact(n, hand, end, .56f, out _);
            }
            if (!found) return false;
        }

        cooldown = Math.Clamp(item.useAnimation / 60f, .14f, .55f);
        if (kind == Kind.Jab) cooldown = Math.Clamp(item.useTime / 70f, .12f, .24f);
        if (item.type == ItemID.Muramasa) cooldown *= .8f;
        if (item.type == ItemID.TerraBlade) cooldown *= .7f;
        if (kind is Kind.Flail or Kind.Boomerang) cooldown = Math.Max(cooldown, .47f);
        float meleeSpeed = MathF.Max(0.25f, local.GetAttackSpeed(DamageClass.Melee));
        cooldown = Math.Clamp(cooldown / meleeSpeed, 0.05f, 1.2f);
        _side = -_side;
        int damage = Math.Max(1, local.GetWeaponDamage(item));
        int crit = local.GetWeaponCrit(item);
        float knock = local.GetWeaponKnockback(item, item.knockBack);
        int type = item.type;
        Effect3D Attack(Kind k, Vector3 pos, Vector3 dir, float life, float multiplier)
        {
            var e = Spawn(k, type, pos, dir, life);
            e.Damage = Math.Max(1, (int)MathF.Round(damage * multiplier));
            e.Knock = k == Kind.Flail ? Math.Max(8f, knock * 1.5f) : knock;
            e.Crit = crit;
            e.Reach = reach;
            return e;
        }

        var swing = Attack(kind, hand, aim, kind is Kind.Boomerang or Kind.Flail ? 1.65f : cooldown, 1);
        swing.Velocity = aim * (kind == Kind.Flail ? 22f : 26f);
        if (kind == Kind.Chop) Strike(local, swing, hand, Trace(hand, aim, reach), .56f);
        SmashBreakableProps(hand, aim, reach);
        switch (type)
        {
            case ItemID.Starfury:
                Vector3 offset = target - hand;
                if (offset.LengthSquared() > 400) target = hand + aim * 20;
                Attack(Kind.Star, target + Vector3.Up * 13, Vector3.Down, .43f, 1.15f).Velocity = Vector3.Down * (13 / .43f);
                break;
            case ItemID.EnchantedSword or ItemID.IceBlade:
                Attack(Kind.Beam, external ? hand : eye, aim, 1.25f, .82f).Velocity = aim * 24;
                break;
            case ItemID.BladeofGrass:
                for (int i = -1; i <= 1; i++)
                    Attack(Kind.Spore, hand, aim, 1.55f, .25f).Velocity = aim * 5 + swing.Right * (i * 1.65f) + Vector3.Up * .45f;
                break;
            case ItemID.NightsEdge:
                for (int i = -1; i <= 1; i += 2)
                {
                    var wave = Attack(Kind.Wave, hand, aim, .52f, .4f);
                    wave.Side = i;
                    wave.Velocity = aim * 13 + swing.Right * (i * 2.5f);
                }
                break;
            case ItemID.TerraBlade:
                var terraWave = Attack(Kind.Wave, hand, aim, 2.2f, 1f);
                terraWave.Velocity = aim * 30f;
                WeaponVfx3D.SpawnTerraWave(hand, aim, 30f);
                SoundEngine.PlaySound(SoundID.Item60, local.Center);
                break;
        }
        SoundEngine.PlaySound(item.UseSound ?? SoundID.Item1, local.Center);
        return true;
    }

    // Break pots, cobwebs, grass, vines, thorns and icicles in the swing arc
    // so holding left-click with any melee weapon continuously smashes props.
    private static void SmashBreakableProps(Vector3 origin, Vector3 aim, float reach)
    {
        float maxReach = MathF.Max(reach + 1.2f, 4.5f);
        int cx = (int)MathF.Floor(origin.X);
        int cy = (int)MathF.Floor(-origin.Y);
        int r = (int)MathF.Ceiling(maxReach);
        int minX = Math.Max(1, cx - r);
        int maxX = Math.Min(Main.maxTilesX - 2, cx + r);
        int minY = Math.Max(1, cy - r);
        int maxY = Math.Min(Main.maxTilesY - 2, cy + r);
        int smashed = 0;

        for (int tx = minX; tx <= maxX && smashed < 4; tx++)
        for (int ty = minY; ty <= maxY && smashed < 4; ty++)
        {
            Tile t = Main.tile[tx, ty];
            if (!t.HasTile)
                continue;
            ushort tt = t.TileType;
            bool breakable = tt == TileID.Pots || tt == TileID.Cobweb
                || (tt < Main.tileCut.Length && Main.tileCut[tt]);
            if (!breakable)
                continue;

            float propZ = World3D.GetPropZ(tx, ty, tt);
            Vector3 tilePos = new(tx + 0.5f, -(ty + 0.5f), propZ);
            Vector3 to = tilePos - origin;
            float distSq = to.LengthSquared();
            if (distSq > maxReach * maxReach || distSq < 0.0001f)
                continue;
            float dist = MathF.Sqrt(distSq);
            if (dist > 2.2f && Vector3.Dot(to / dist, aim) < 0.55f)
                continue;

            int killX = tx, killY = ty; // the loop variables move on
            World3D.EditTiles(killX, killY, () => WorldGen.KillTile(killX, killY, noItem: false));
            Burst(tilePos, ItemID.CopperBroadsword, 0.7f);
            smashed++;
        }
    }

    private static void Damage(Player local, Effect3D e, NPC n, Vector3 point, float scale)
    {
        int sign = n.Center.X >= local.Center.X ? 1 : -1;
        bool crit = Main.rand.Next(100) < e.Crit;
        int damage = Math.Max(1, (int)(e.Damage * scale));
        int beforeLife = n.life;
        try { local.ApplyDamageToNPC(n, damage, e.Knock, sign, crit, DamageClass.Melee, true); } catch { }
        if (n.active && n.life >= beforeLife)
        {
            try { n.SimpleStrikeNPC(damage, sign, crit, e.Knock, DamageClass.Melee, true); } catch { }
            if (n.active && n.life <= 0) { try { n.checkDead(); } catch { } }
        }
        int dealt = Math.Max(0, beforeLife - n.life);
        if (dealt > 0)
        {
            try { local.StatusToNPC(e.Type, n.whoAmI); } catch { }
            if (n.active && n.life > 5)
                try { local.OnHit(n.Center.X, n.Center.Y, n); } catch { }
            if (local.beetleOffense && !n.immortal && n.CanBeChasedBy())
            {
                local.beetleCounter += local.beetleOrbs == 0 ? dealt * 3 : local.beetleOrbs == 1 ? dealt * 2 : dealt;
                local.beetleCountdown = 0;
            }
            if (local.meleeEnchant == 7)
                try { Projectile.NewProjectile(local.GetSource_OnHit(n), n.Center.X, n.Center.Y, n.velocity.X, n.velocity.Y, ProjectileID.ConfettiMelee, 0, 0f, local.whoAmI); } catch { }
        }
        Enemy3D.ApplyKnockback(n, Unit(e.Aim, Vector3.UnitX) * Math.Clamp(e.Knock * 1.5f, 2.5f, 10f) + Vector3.Up * 1.5f);
        int buff = e.Type switch
        {
            ItemID.IceBlade or ItemID.IceBoomerang => BuffID.Frostburn,
            ItemID.BladeofGrass or ItemID.ThornChakram => BuffID.Poisoned,
            ItemID.FieryGreatsword or ItemID.FlamingMace or ItemID.Flamarang or ItemID.Sunfury => BuffID.OnFire,
            _ => 0
        };
        if (n.active && buff != 0) n.AddBuff(buff, 180);
        if (n.HitSound is { } sound) SoundEngine.PlaySound(sound, n.Center);
        Burst(point, e.Type, e.Kind == Kind.Chop ? .93f : .66f);
        Vector3 c = Enemy3D.GetWorldCenter(n);
        Item3D.RecordDropHint(c.X, c.Y, c.Z);
    }

    private static void Explode(Player local, Effect3D e, Vector3 pos, float radius, float scale)
    {
        Burst(pos, e.Type, radius);
        SoundEngine.PlaySound(SoundID.Item14, new Vector2(pos.X, -pos.Y) * 16);
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC n = Main.npc[i];
            if (Enemy(n, local) && Contact(n, pos, pos, radius, out _))
                Damage(local, e, n, Center(n), scale);
        }
    }

    private static void Strike(Player local, Effect3D e, Vector3 a, Vector3 b, float radius)
    {
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC n = Main.npc[i];
            if (e.NextHit[i] > e.Age || !Enemy(n, local) || !Contact(n, a, b, radius, out Vector3 point)) continue;
            if ((e.Kind is Kind.Chop or Kind.Slash or Kind.Jab or Kind.Spear) &&
                Vector3.Dot(Center(n) - a, e.Aim) <= 0) continue;
            if (e.Kind == Kind.Wave && e.Type == ItemID.TerraBlade)
            {
                if (e.HitCount >= 3) continue;
                e.HitCount++;
            }
            e.NextHit[i] = e.Kind switch
            {
                Kind.Spore => e.Age + .55f,
                Kind.Spear => e.Age + e.Life * .46f,
                _ => float.PositiveInfinity
            };
            Damage(local, e, n, point, 1);
            if (e.Type == ItemID.FieryGreatsword && !e.Triggered)
            {
                e.Triggered = true;
                Explode(local, e, point, 3.15f, .65f);
            }
        }
    }

    private static float Extension(float t) => .14f + .86f * MathF.Sin(MathF.Pow(t, .72f) * MathHelper.Pi);

    private static Vector3 Blade(Effect3D e, float t, float tilt = 0)
    {
        float angle = (Math.Clamp(t / .78f, 0f, 1f) * 2 - 1) * e.Side * 1.19f;
        float slope = (e.Kind == Kind.Chop ? -1.2f : -.31f) * e.Side + tilt;
        Vector3 axis = e.Right * MathF.Cos(slope) + e.Up * MathF.Sin(slope);
        return e.Aim * MathF.Cos(angle) + axis * MathF.Sin(angle);
    }

    public static void Update(float dt, Player local, Player3D player)
    {
        if (local.dead) { Reset(); return; }
        Vector3 hand = Hand(player);
        // Substep fast moving tips even when the game skips frames.
        for (float remaining = Math.Clamp(dt, 0f, .25f); remaining > 0; remaining -= 1f / 90)
        {
            float step = Math.Min(remaining, 1f / 90);
            foreach (var e in Pool)
            {
                if (e.Kind == Kind.None) continue;
                float old = e.Age;
                e.Age = Math.Min(e.Age + step, e.Life);
                float t = e.Age / e.Life;
                float elapsed = e.Age - old;
                switch (e.Kind)
                {
                    case Kind.Slash:
                    case Kind.Chop:
                        e.Pos = hand;
                        if (e.Kind == Kind.Slash && old < e.Life * .78f)
                        {
                            int samples = 1 + (int)(elapsed * 21 / e.Life);
                            for (int j = 0; j <= samples; j++)
                            {
                                Vector3 dir = Blade(e, (old + elapsed * j / samples) / e.Life);
                                Strike(local, e, hand, Trace(hand, dir, e.Reach), .54f);
                            }
                        }
                        break;
                    case Kind.Jab:
                    case Kind.Spear:
                        e.Pos = hand;
                        Strike(local, e, hand, Trace(hand, e.Aim, Extension(t) * e.Reach), e.Kind == Kind.Jab ? .42f : .5f);
                        break;
                    case Kind.Star:
                        e.Pos += e.Velocity * elapsed;
                        if (t >= 1) Explode(local, e, e.Pos, 2.8f, 1);
                        break;
                    case Kind.Beam:
                    case Kind.Spore:
                    case Kind.Wave:
                    case Kind.Boomerang:
                    case Kind.Flail:
                        Fly(local, e, hand, elapsed);
                        break;
                }
                if (t >= 1) e.Kind = Kind.None;
            }
        }
    }

    private static void Fly(Player local, Effect3D e, Vector3 hand, float dt)
    {
        bool thrown = e.Kind is Kind.Boomerang or Kind.Flail;
        bool flail = e.Kind == Kind.Flail;
        if (thrown)
        {
            float turn = flail ? .31f : .42f;
            if (!e.Returning && e.Age >= turn)
            {
                e.Returning = true;
                Array.Clear(e.NextHit);
            }
            if (e.Returning)
            {
                Vector3 home = hand - e.Pos;
                if (home.LengthSquared() < .28f) { e.Kind = Kind.None; return; }
                Vector3 desired = Unit(home, -e.Aim) * 32;
                e.Velocity = Vector3.Lerp(e.Velocity, desired, Math.Min(1, dt * (flail ? 21 : 14)));
            }
            else
            {
                e.Velocity += e.Right * (dt * e.Side * (flail ? 37 : 23));
                if (flail) e.Velocity.Y -= 25 * dt;
            }
        }
        if (e.Kind == Kind.Spore)
        {
            e.Velocity *= MathF.Exp(-dt * 1.4f);
            e.Velocity.Y += MathF.Sin(e.Age * 8) * dt;
        }
        Vector3 next = e.Pos + e.Velocity * dt;
        if (!e.Returning && Solid(next))
        {
            Burst(e.Pos, e.Type, .9f);
            if (!thrown) { e.Kind = Kind.None; return; }
            Vector3 normal = Solid(new Vector3(next.X, e.Pos.Y, e.Pos.Z)) ? Vector3.UnitX :
                Solid(new Vector3(e.Pos.X, next.Y, e.Pos.Z)) ? Vector3.UnitY : Vector3.UnitZ;
            e.Velocity = Vector3.Reflect(e.Velocity, normal) * .72f;
            e.Returning = true;
            Array.Clear(e.NextHit);
            return;
        }
        float radius = e.Kind switch
        {
            Kind.Spore => 1.18f,
            Kind.Wave => 1.55f,
            Kind.Flail => .72f,
            _ => .47f
        };
        Strike(local, e, e.Pos, next, radius);
        e.Pos = next;
    }

    private static void Triangle(Vector3 a, Vector3 b, Vector3 c, Color ca, Color cb, Color cc)
    {
        if (_count + 3 > Mesh.Length) return;
        Mesh[_count++] = new VertexPositionColor(a, ca);
        Mesh[_count++] = new VertexPositionColor(b, cb);
        Mesh[_count++] = new VertexPositionColor(c, cc);
    }

    private static void Streak(Vector3 a, Vector3 b, float width, Color start, Color end)
    {
        Vector3 edge = Unit(Vector3.Cross(b - a, _cameraBack), _cameraRight) * width;
        Triangle(a - edge, a + edge, b + edge, start, start, end);
        Triangle(a - edge, b + edge, b - edge, start, end, end);
    }

    private static void Ring(Vector3 p, Vector3 x, Vector3 y, float radius, float width, Color color, int segments = 20)
    {
        Vector3 last = p + x * radius;
        for (int i = 1; i <= segments; i++)
        {
            float angle = i * MathHelper.TwoPi / segments;
            Vector3 next = p + (x * MathF.Cos(angle) + y * MathF.Sin(angle)) * radius;
            Streak(last, next, width, color, color);
            last = next;
        }
    }

    private static void Glow(Vector3 p, float size, Color tint)
    {
        Vector3 last = p + _cameraRight * size;
        for (int i = 1; i <= 12; i++)
        {
            float a = i * MathHelper.TwoPi / 12;
            Vector3 next = p + (_cameraRight * MathF.Cos(a) + _cameraUp * MathF.Sin(a)) * size;
            Triangle(p, last, next, tint, Color.Transparent, Color.Transparent);
            last = next;
        }
    }

    private static void Crescent(Effect3D e, float progress, float tilt, float strength)
    {
        float head = Math.Min(progress, .78f);
        float tail = Math.Max(0, progress - .54f);
        if (tail >= head) return;
        Vector3 last = e.Pos + Blade(e, tail, tilt) * e.Reach;
        Vector3 inner = last;
        Color previous = Color.Transparent;
        for (int i = 1; i <= 22; i++)
        {
            float u = i / 22f;
            Vector3 dir = Blade(e, MathHelper.Lerp(tail, head, u), tilt);
            float width = MathF.Sin(u * MathHelper.Pi) * e.Reach * .26f;
            Vector3 tip = e.Pos + dir * e.Reach;
            Vector3 basePoint = tip - dir * width;
            Color tint = e.Tint * (strength * MathF.Sqrt(u));
            Triangle(last, tip, basePoint, previous, tint, Color.Transparent);
            Triangle(last, basePoint, inner, previous, Color.Transparent, Color.Transparent);
            Streak(last, tip, .012f + u * .028f, previous, tint);
            Streak(last + e.Up * .075f, tip + e.Up * .075f, .013f, previous * .55f, tint * .55f);
            inner = basePoint;
            last = tip;
            previous = tint;
        }
        Glow(last, .34f, previous);
    }

    private static void DrawBurst(Effect3D e, float t)
    {
        float r = e.Reach * (1 - (1 - t) * (1 - t));
        Color tint = e.Tint * (1 - t);
        bool big = e.Reach > 1;
        Glow(e.Pos, e.Reach * (1 - t), tint);
        if (big)
        {
            Ring(e.Pos, Vector3.UnitX, Vector3.UnitZ, r, .062f, tint);
            Ring(e.Pos, _cameraRight, _cameraUp, r * .72f, .03f, tint);
        }
        int rays = big ? 26 : 10;
        for (int i = 0; i < rays; i++)
        {
            float y = 2 * (i + .5f) / rays - 1;
            float angle = i * 2.39996f;
            float h = MathF.Sqrt(1 - y * y);
            Vector3 dir = new(MathF.Cos(angle) * h, y, MathF.Sin(angle) * h);
            if (e.Type == ItemID.LightsBane) dir.Y *= 1.9f;
            Vector3 tip = e.Pos + dir * r - Vector3.Up * (t * t * .36f);
            Streak(tip - dir * (.24f * e.Reach), tip, big ? .038f : .022f, Color.Transparent, tint);
        }
    }

    private static void DrawFlight(Effect3D e, Vector3 hand, float t)
    {
        Vector3 p = e.Pos;
        Color c = e.Tint;
        Vector3 dir = Unit(e.Velocity, e.Aim);
        if (e.Kind == Kind.Spore)
        {
            for (int i = 0; i < 8; i++)
            {
                float a = i * 2.4f + e.Age * 3;
                Vector3 mote = p + new Vector3(MathF.Sin(a), MathF.Sin(2 * a), MathF.Cos(a)) * .56f;
                Glow(mote, .34f, c * ((1 - t) * .75f));
            }
            Glow(p, 1.3f, c * ((1 - t) * .36f));
            return;
        }
        if (e.Kind == Kind.Wave)
        {
            if (e.Type == ItemID.TerraBlade) return;
            Vector3 side = (e.Right + e.Up * e.Side) * .7071f;
            Vector3 last = p - e.Aim - side * 1.6f;
            for (int i = 1; i <= 16; i++)
            {
                float u = i / 8f - 1;
                Vector3 next = p - e.Aim * (u * u) + side * (u * 1.6f);
                Streak(last, next, .025f + .16f * (1 - u * u), c * (1 - t), c * (1 - t));
                last = next;
            }
            return;
        }
        Glow(p, .94f, c * .75f);
        Streak(p - dir * (e.Kind == Kind.Star ? 5 : 2.3f), p, .14f, Color.Transparent, c);
        if (e.Kind == Kind.Star)
        {
            for (int i = 0; i < 5; i++)
            {
                float a = i * MathHelper.TwoPi / 5 + t * 5;
                Vector3 ray = _cameraRight * MathF.Sin(a) + _cameraUp * MathF.Cos(a);
                Vector3 edge = Vector3.Cross(ray, _cameraBack) * .22f;
                Triangle(p - edge, p + edge, p + ray * .78f, Color.White, Color.White, Color.Gold);
            }
        }
        else if (e.Kind == Kind.Beam)
        {
            Vector3 edge = e.Right * MathF.Cos(t * 12) + e.Up * MathF.Sin(t * 12);
            Vector3 hilt = p - dir * .94f;
            Triangle(hilt - edge * .19f, hilt + edge * .19f, p + dir * .92f, c, c, Color.White);
            Streak(hilt - edge * .45f, hilt + edge * .45f, .055f, c, c);
            Streak(hilt - dir * .44f, p + dir * .92f, .045f, c, Color.White);
            Ring(p, e.Right, e.Up, .32f, .016f, c * .8f);
        }
        else if (e.Kind == Kind.Flail)
        {
            Vector3 shaft = Unit(p - hand, e.Aim);
            Vector3 cross = Unit(Vector3.Cross(shaft, _cameraBack), _cameraRight);
            int links = Math.Clamp((int)(Vector3.Distance(p, hand) * 4), 1, 60);
            for (int i = 0; i < links; i++)
            {
                Vector3 center = Vector3.Lerp(hand, p, (i + .5f) / links);
                Ring(center, shaft, cross * (i % 2 == 0 ? .56f : .28f), .154f, .021f, Color.LightSlateGray, 8);
            }
            Ring(p, _cameraRight, _cameraUp, .45f, .09f, c);
            for (int i = 0; i < 9; i++)
            {
                float a = e.Age * 15 + i * MathHelper.TwoPi / 9;
                Vector3 axis = _cameraRight * MathF.Cos(a) + _cameraUp * MathF.Sin(a);
                Vector3 edge = Vector3.Cross(axis, _cameraBack) * .13f;
                Triangle(p + axis * .35f - edge, p + axis * .35f + edge, p + axis * .74f, c, c, Color.White);
            }
        }
    }

    private static void ItemQuad(GraphicsDevice gd, int type, Vector3 center, Vector3 x, Vector3 y)
    {
        if ((uint)type >= TextureAssets.Item.Length) return;
        Main.instance.LoadItem(type);
        Texture2D tex = TextureAssets.Item[type].Value;
        Rectangle f = Renderer3D.ItemFrame(type, tex);
        float left = f.Left / (float)tex.Width, right = f.Right / (float)tex.Width;
        float top = f.Top / (float)tex.Height, bottom = f.Bottom / (float)tex.Height;
        Sprite[0] = new(center - x + y, Color.White, new Vector2(left, top));
        Sprite[1] = new(center + x + y, Color.White, new Vector2(right, top));
        Sprite[2] = new(center + x - y, Color.White, new Vector2(right, bottom));
        Sprite[3] = Sprite[0];
        Sprite[4] = Sprite[2];
        Sprite[5] = new(center - x - y, Color.White, new Vector2(left, bottom));
        _effect.TextureEnabled = true;
        _effect.Texture = tex;
        _effect.CurrentTechnique.Passes[0].Apply();
        gd.DrawUserPrimitives(PrimitiveType.TriangleList, Sprite, 0, 2);
    }

    private static void Held(GraphicsDevice gd, Item item, Player3D player, Effect3D swing)
    {
        if (!IsMeleeWeapon(item)) return;
        Vector3 hand = Hand(player);
        Vector3 blade = Unit(Facing(player) * .65f + Vector3.Up, Vector3.Up);
        float length = Math.Clamp(item.width * .053f, 1.28f, 2.85f) * item.scale;
        if (swing != null)
        {
            float t = swing.Age / swing.Life;
            if (swing.Kind is Kind.Flail or Kind.Boomerang) return;
            if (swing.Kind is Kind.Jab or Kind.Spear)
            {
                blade = swing.Aim;
                length = Math.Max(length * .68f, swing.Reach * Extension(t));
            }
            else
            {
                blade = Blade(swing, t);
                length = MathHelper.Lerp(length, swing.Reach, .72f);
            }
        }
        // Vanilla inventory art generally runs from lower-left grip to upper-right tip.
        Vector3 transverse = Unit(Vector3.Cross(_cameraBack, blade), _cameraRight);
        Vector3 x = (blade - transverse) * (length * .25f);
        Vector3 y = (blade + transverse) * (length * .25f);
        ItemQuad(gd, item.type, hand + blade * (length * .39f), x, y);
    }

    public static void DrawWorldEffects(GraphicsDevice gd, Matrix view, Matrix projection,
        Player local, Player3D player, bool drawCharacterWeapon)
    {
        if (Main.dedServ || local.dead) return;
        if (_effect == null || _effect.IsDisposed || _effect.GraphicsDevice != gd)
        {
            _effect?.Dispose();
            _effect = new BasicEffect(gd) { VertexColorEnabled = true, World = Matrix.Identity };
        }
        _effect.View = view;
        _effect.Projection = projection;
        Matrix camera = Matrix.Transpose(view);
        _cameraRight = camera.Right;
        _cameraUp = camera.Up;
        _cameraBack = camera.Backward;
        BlendState blend = gd.BlendState;
        DepthStencilState depth = gd.DepthStencilState;
        RasterizerState rasterizer = gd.RasterizerState;
        SamplerState sampler = gd.SamplerStates[0];
        Texture texture = gd.Textures[0];
        try
        {
            gd.DepthStencilState = DepthStencilState.DepthRead;
            gd.RasterizerState = RasterizerState.CullNone;
            gd.SamplerStates[0] = SamplerState.PointClamp;
            gd.BlendState = BlendState.AlphaBlend;
            _count = 0;
            Effect3D swing = null;
            Vector3 hand = Hand(player);
            foreach (var e in Pool)
            {
                if (e.Kind == Kind.None) continue;
                float t = e.Age / e.Life;
                if (e.Type == local.HeldItem.type && (e.Kind is Kind.Slash or Kind.Chop or Kind.Spear
                    or Kind.Jab or Kind.Boomerang or Kind.Flail) && (swing == null || e.Age < swing.Age))
                    swing = e;
                switch (e.Kind)
                {
                    case Kind.Burst:
                        DrawBurst(e, t);
                        break;
                    case Kind.Slash:
                    case Kind.Chop:
                        float fade = Math.Clamp((1 - t) * 4, 0, 1);
                        Crescent(e, t, 0, fade);
                        if (e.Type == ItemID.Muramasa)
                        {
                            Crescent(e, t - .1f, .52f, fade * .78f);
                            Crescent(e, t - .2f, -.62f, fade * .68f);
                        }
                        else if (e.Type == ItemID.BloodButcherer)
                            Crescent(e, t - .08f, 1.15f, fade * .86f);
                        else if (e.Type == ItemID.Starfury)
                        {
                            Vector3 tip = e.Pos + Blade(e, t) * e.Reach;
                            Glow(tip, .65f, Color.Gold * fade);
                        }
                        break;
                    case Kind.Spear:
                    case Kind.Jab:
                        Vector3 end = e.Pos + e.Aim * (e.Reach * Extension(t));
                        Streak(e.Pos, end, e.Kind == Kind.Jab ? .042f : .079f, e.Tint * .3f, Color.White);
                        Glow(end, .38f, e.Tint);
                        for (int i = 1; i <= 3; i++)
                            Ring(Vector3.Lerp(e.Pos, end, i * .29f), e.Right, e.Up,
                                (.55f - i * .12f) * (.5f + t), .018f, e.Tint * (1 - t));
                        break;
                    default:
                        if (e.Kind == Kind.Boomerang)
                        {
                            float a = e.Age * 25;
                            Vector3 x = _cameraRight * MathF.Cos(a) + _cameraUp * MathF.Sin(a);
                            Vector3 y = _cameraUp * MathF.Cos(a) - _cameraRight * MathF.Sin(a);
                            ItemQuad(gd, e.Type, e.Pos, x * .68f, y * .68f);
                        }
                        DrawFlight(e, hand, t);
                        break;
                }
            }
            if (drawCharacterWeapon) Held(gd, local.HeldItem, player, swing);
            if (_count > 0)
            {
                gd.BlendState = BlendState.Additive;
                _effect.TextureEnabled = false;
                _effect.CurrentTechnique.Passes[0].Apply();
                gd.DrawUserPrimitives(PrimitiveType.TriangleList, Mesh, 0, _count / 3);
            }
        }
        finally
        {
            gd.Textures[0] = texture;
            gd.SamplerStates[0] = sampler;
            gd.RasterizerState = rasterizer;
            gd.DepthStencilState = depth;
            gd.BlendState = blend;
        }
    }
}

