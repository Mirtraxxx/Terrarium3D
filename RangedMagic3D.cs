using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.Audio;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.ModLoader;

namespace Terrarium3D;

public static class RangedMagic3D
{
    private enum Kind { None, Spark, Bolt, Arrow, Bullet, Throw, Grenade, Burst }

    private struct Proj3D
    {
        public bool Active;
        public Kind Kind;
        public int Type, Damage, Crit, Buff, Pierce, Bounces;
        public float Age, Life, Gravity, Radius, Fuse, Knock, Spin;
        public Vector3 Pos, PrevPos, Vel;
        public Color Tint;
        public float[] NextHit;
        public bool Stuck;
    }

    private const int MaxProjectiles = 96;
    private static readonly Proj3D[] Pool = new Proj3D[MaxProjectiles];
    private static BasicEffect _effect;
    private static readonly VertexPositionColor[] Mesh = new VertexPositionColor[16384];
    private static readonly VertexPositionColorTexture[] _spriteQuad = new VertexPositionColorTexture[6];
    private static int _count;
    private static Vector3 _cameraRight, _cameraUp, _cameraBack;
    private static float _prismManaTimer, _prismHitTimer;

    static RangedMagic3D()
    {
        for (int i = 0; i < Pool.Length; i++)
            Pool[i].NextHit = new float[Main.maxNPCs];
    }

    public static void Reset()
    {
        for (int i = 0; i < Pool.Length; i++)
        {
            Pool[i].Active = false;
            Pool[i].Kind = Kind.None;
        }
        _count = 0;
    }

    public static void Dispose()
    {
        Reset();
        _effect?.Dispose();
        _effect = null;
    }

    private static Vector3 Unit(Vector3 v, Vector3 fallback) =>
        v.LengthSquared() > 0.00001f ? Vector3.Normalize(v) : fallback;

    private static Vector3 Facing(Player3D p) => new(-MathF.Sin(p.FacingYaw), 0, -MathF.Cos(p.FacingYaw));

    private static bool Solid(Vector3 v) => World3D.IsSolid((int)MathF.Floor(v.X),
        -(int)MathF.Floor(v.Y) - 1, (int)MathF.Floor(v.Z));

    private static bool Enemy(NPC n, Player local) => n != null && n.active && !n.friendly && !n.townNPC && !n.dontTakeDamage
        && n.life > 0 && n.lifeMax > 0 && !n.immortal
        && !(local != null && local.dontHurtCritters && Enemy3D.IsPassive(n));

    private static bool Contact(NPC n, Vector3 a, Vector3 b, float radius, out Vector3 point)
    {
        Vector3 center = Enemy3D.GetWorldCenter(n);
        Vector3 half = new(MathF.Max(.45f, n.width / 32f), MathF.Max(.45f, n.height / 32f), Math.Clamp(n.width / 32f, .45f, 3.8f));
        Vector3 delta = b - a;
        float length = MathF.Max(.00001f, delta.LengthSquared());
        point = a + delta * Math.Clamp(Vector3.Dot(center - a, delta) / length, 0f, 1f);
        Vector3 nearest = Vector3.Clamp(point, center - half, center + half);
        point = a + delta * Math.Clamp(Vector3.Dot(nearest - a, delta) / length, 0f, 1f);
        return Vector3.DistanceSquared(nearest, point) <= radius * radius;
    }

    private static void AddLightAt(Vector3 pos, Color tint)
    {
        Lighting.AddLight((int)MathF.Floor(pos.X), -(int)MathF.Floor(pos.Y) - 1,
            tint.R / 255f * .95f, tint.G / 255f * .95f, tint.B / 255f * .95f);
    }

    private static bool SmashBreakable(Vector3 pos, bool potsAndWebsOnly = false)
    {
        int tx = (int)MathF.Floor(pos.X);
        int ty = -(int)MathF.Floor(pos.Y) - 1;
        if (tx < 1 || tx >= Main.maxTilesX - 1 || ty < 1 || ty >= Main.maxTilesY - 1) return false;
        Tile t = Main.tile[tx, ty];
        if (!t.HasTile) return false;
        ushort tt = t.TileType;
        bool match = tt == TileID.Pots || tt == TileID.Cobweb
            || (!potsAndWebsOnly && tt < Main.tileCut.Length && Main.tileCut[tt]);
        if (match)
        {
            World3D.EditTiles(tx, ty, () => WorldGen.KillTile(tx, ty, noItem: false));
            return true;
        }
        return false;
    }

    private static int Spawn(Kind kind, int type, Vector3 pos, Vector3 vel, float life,
        int damage, int crit, float knock, Color tint, float gravity, float radius,
        int pierce, int bounces, int buff)
    {
        int index = -1;
        float oldest = -1f;
        for (int i = 0; i < Pool.Length; i++)
        {
            if (!Pool[i].Active) { index = i; break; }
            if (Pool[i].Age > oldest) { oldest = Pool[i].Age; index = i; }
        }
        if (index < 0) return -1;
        ref Proj3D p = ref Pool[index];
        p.Active = true;
        p.Kind = kind;
        p.Type = type;
        p.Damage = Math.Max(1, damage);
        p.Crit = crit;
        p.Knock = knock;
        p.Tint = tint;
        p.Pos = pos;
        p.PrevPos = pos;
        p.Vel = vel;
        p.Age = 0f;
        p.Life = life;
        p.Gravity = gravity;
        p.Radius = radius;
        p.Pierce = pierce;
        p.Bounces = bounces;
        p.Buff = buff;
        p.Fuse = kind != Kind.Grenade ? 0f : type is ItemID.Dynamite or ItemID.StickyDynamite or ItemID.BouncyDynamite ? 4.0f
            : type is ItemID.Bomb or ItemID.StickyBomb or ItemID.BouncyBomb ? 3.0f : 2.5f;
        if (kind == Kind.Grenade && p.Life <= p.Fuse) p.Life = p.Fuse + 0.6f;
        p.Spin = 0f;
        p.Stuck = false;
        Array.Clear(p.NextHit);
        return index;
    }

    private static void SpawnBurst(Vector3 pos, Color tint, float size, float life = .35f)
    {
        int i = Spawn(Kind.Burst, ItemID.None, pos, Vector3.Zero, life, 1, 0, 0f, tint, 0f, size, 0, 0, 0);
        if (i >= 0) Pool[i].Radius = size;
    }

    private static void Damage(Player local, Proj3D p, NPC n, Vector3 point)
    {
        int sign = n.Center.X >= local.Center.X ? 1 : -1;
        bool crit = Main.rand.Next(100) < p.Crit;
        int beforeLife = n.life;
        DamageClass dc = p.Kind is Kind.Spark or Kind.Bolt ? DamageClass.Magic : DamageClass.Ranged;
        try { local.ApplyDamageToNPC(n, p.Damage, p.Knock, sign, crit, dc, true); } catch { }
        if (n.active && n.life >= beforeLife)
        {
            try { n.SimpleStrikeNPC(p.Damage, sign, crit, p.Knock, dc, true); } catch { }
            if (n.active && n.life <= 0) { try { n.checkDead(); } catch { } }
        }
        Enemy3D.ApplyKnockback(n, Unit(p.Vel, Vector3.UnitX) * Math.Clamp(p.Knock * 1.5f, 2.5f, 10f) + Vector3.Up * 1.5f);
        if (p.Buff != 0 && n.active) n.AddBuff(p.Buff, 180);
        if (n.HitSound is { } sound) SoundEngine.PlaySound(sound, n.Center);
        SpawnBurst(point, p.Tint, .7f, .25f);
        Vector3 c = Enemy3D.GetWorldCenter(n);
        Item3D.RecordDropHint(c.X, c.Y, c.Z);
    }

    private static void Explode(Player local, int index, Vector3 pos)
    {
        var p = Pool[index]; // Snapshot: SpawnBurst below may reuse this slot.
        Pool[index].Active = false;
        Pool[index].Kind = Kind.None;
        bool isBomb = p.Type is ItemID.Bomb or ItemID.StickyBomb or ItemID.BouncyBomb
            or ItemID.Dynamite or ItemID.StickyDynamite or ItemID.BouncyDynamite;
        bool isDynamite = p.Type is ItemID.Dynamite or ItemID.StickyDynamite or ItemID.BouncyDynamite;
        float blast = isDynamite ? 4.2f : 3.2f;
        SpawnBurst(pos, new Color(255, 140, 40), blast, .45f);
        SpawnBurst(pos, new Color(255, 220, 100), blast * .65f, .35f);
        SpawnBurst(pos, new Color(200, 180, 160), blast * .85f, .6f);
        SoundEngine.PlaySound(SoundID.Item14, new Vector2(pos.X, -pos.Y) * 16);
        AddLightAt(pos, p.Tint);
        if (isBomb)
        {
            int cx = (int)MathF.Floor(pos.X);
            int cy = (int)MathF.Floor(-pos.Y);
            int cz = (int)MathF.Floor(pos.Z);
            World3D.CarveSphereCrater(cx, cy, cz, isDynamite ? 5.6f : 3.4f);
        }
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC n = Main.npc[i];
            if (Enemy(n, local) && Contact(n, pos, pos, blast, out _))
                Damage(local, p, n, Enemy3D.GetWorldCenter(n));
        }
    }

    private static Color MagicTint(int type) => type switch
    {
        ItemID.WandofSparking => new Color(255, 160, 40),
        ItemID.WandofFrosting => new Color(120, 220, 255),
        ItemID.AmethystStaff => new Color(190, 130, 255),
        ItemID.TopazStaff => new Color(255, 200, 90),
        ItemID.SapphireStaff => new Color(90, 150, 255),
        ItemID.EmeraldStaff => new Color(60, 220, 110),
        ItemID.RubyStaff => new Color(255, 70, 70),
        ItemID.DiamondStaff => new Color(180, 240, 255),
        ItemID.AmberStaff => new Color(255, 170, 50),
        ItemID.WaterBolt => new Color(80, 180, 255),
        ItemID.SpaceGun => new Color(170, 110, 255),
        ItemID.BookofSkulls => new Color(200, 90, 160),
        ItemID.DemonScythe => new Color(230, 60, 50),
        ItemID.Vilethorn => new Color(140, 230, 90),
        _ => new Color(180, 200, 255)
    };

    private static bool IsArrowType(int type) => type is ItemID.WoodenArrow or ItemID.FlamingArrow
        or ItemID.FrostburnArrow or ItemID.JestersArrow or ItemID.HolyArrow or ItemID.CursedArrow;

    private static bool IsGrenadeType(int type) => type is ItemID.Grenade or ItemID.BouncyGrenade or ItemID.StickyGrenade;

    private static bool IsExplosiveTileBreaker(int type) => type is ItemID.Bomb or ItemID.StickyBomb or ItemID.BouncyBomb
        or ItemID.Dynamite or ItemID.StickyDynamite or ItemID.BouncyDynamite;

    private static float FireCooldown(Item item) => Math.Clamp(item.useAnimation / 60f, .12f, .55f);

    public static bool TryUse(Player local, Player3D player, Vector3 eye, Vector3 aimDir, out float cooldown)
    {
        cooldown = 0f;
        if (local == null || player == null || !Player3D.CanUseItem(local, local.HeldItem)) return false;
        Item item = local.HeldItem;
        bool isExplosive = item != null && item.type is ItemID.Bomb or ItemID.StickyBomb or ItemID.BouncyBomb
            or ItemID.Dynamite or ItemID.StickyDynamite or ItemID.BouncyDynamite;
        bool isDynamite = item != null && item.type is ItemID.Dynamite or ItemID.StickyDynamite or ItemID.BouncyDynamite;
        if (item == null || item.IsAir || (!isExplosive && item.damage <= 0)) return false;
        if (item.pick > 0 || item.axe > 0 || item.hammer > 0) return false;
        if (item.CountsAsClass(DamageClass.Melee) || item.CountsAsClass(DamageClass.Summon)) return false;
        if (item.type == ItemID.LastPrism) return false; // channeled in UpdateChanneling

        Vector3 aim = Unit(aimDir, Facing(player));
        Vector3 origin = player.Position + Vector3.Up * 1.48f + aim * .5f;
        int damage = isExplosive ? (isDynamite ? 250 : 100) : Math.Max(1, local.GetWeaponDamage(item));
        int crit = local.GetWeaponCrit(item);
        float knock = item.knockBack;

        if (item.type is ItemID.Bomb or ItemID.StickyBomb or ItemID.BouncyBomb
            or ItemID.Dynamite or ItemID.StickyDynamite or ItemID.BouncyDynamite)
        {
            if (item.stack <= 0) return false;
            cooldown = Math.Clamp(item.useAnimation / 60f, .12f, .4f);
            SoundEngine.PlaySound(item.UseSound ?? SoundID.Item1, local.Center);
            bool sticky = item.type is ItemID.StickyBomb or ItemID.StickyDynamite;
            Color bombTint = item.type is ItemID.Dynamite or ItemID.StickyDynamite or ItemID.BouncyDynamite
                ? new Color(255, 180, 60) : new Color(200, 180, 120);
            float speed = item.type is ItemID.BouncyBomb ? 18f
                : item.type is ItemID.Dynamite or ItemID.StickyDynamite or ItemID.BouncyDynamite ? 13.5f : 16f;
            float life = item.type is ItemID.Dynamite or ItemID.StickyDynamite or ItemID.BouncyDynamite ? 4.5f : 3.5f;
            Vector3 vel = aim * speed + (aim.Y > -0.5f ? Vector3.Up * 2.5f : Vector3.Zero);
            // Bounces == 0 marks sticky (stops on first solid); otherwise bounces.
            Spawn(Kind.Grenade, item.type, origin, vel, life,
                damage, crit, knock, bombTint, 20f, .6f, 0, sticky ? 0 : 1, 0);
            item.stack--;
            if (item.stack <= 0) item.TurnToAir();
            return true;
        }
        if (item.CountsAsClass(DamageClass.Magic))
        {
            if (!local.CheckMana(item, pay: true))
            {
                cooldown = .18f;
                return true;
            }
            cooldown = FireCooldown(item);
            SoundEngine.PlaySound(item.UseSound ?? SoundID.Item1, local.Center);
            if (item.type == ItemID.WandofSparking)
            {
                Spawn(Kind.Spark, item.type, origin, aim * 20f, 1.5f, damage, crit, knock,
                    new Color(255, 160, 40), 14f, .55f, 0, 0, BuffID.OnFire);
            }
            else if (item.type == ItemID.WandofFrosting)
            {
                Spawn(Kind.Spark, item.type, origin, aim * 20f, 1.5f, damage, crit, knock,
                    new Color(120, 220, 255), 8f, .55f, 0, 0, BuffID.Frostburn);
            }
            else if (item.type == ItemID.WaterBolt)
            {
                Spawn(Kind.Bolt, item.type, origin, aim * Math.Clamp(item.shootSpeed * 2.4f, 26f, 46f), 1.6f,
                    damage, crit, knock, MagicTint(item.type), 0f, .45f, 0, 4, 0);
            }
            else
            {
                int pierce = item.type is ItemID.EmeraldStaff or ItemID.RubyStaff or ItemID.DiamondStaff ? 1 : 0;
                float gravity = item.type is ItemID.DemonScythe or ItemID.Vilethorn or ItemID.BookofSkulls ? 8f : 0f;
                int buff = item.type == ItemID.Vilethorn ? BuffID.Poisoned : 0;
                Spawn(Kind.Bolt, item.type, origin, aim * Math.Clamp(item.shootSpeed * 2.4f, 26f, 46f), 1.6f,
                    damage, crit, knock, MagicTint(item.type), gravity, .45f, pierce, 0, buff);
            }
            return true;
        }

        if (item.CountsAsClass(DamageClass.Ranged) && item.useAmmo > 0)
        {
            Item ammo = null;
            for (int slot = 54; slot <= 57 && slot < local.inventory.Length; slot++)
            {
                var candidate = local.inventory[slot];
                if (candidate != null && !candidate.IsAir && candidate.stack > 0 && candidate.ammo == item.useAmmo)
                { ammo = candidate; break; }
            }
            if (ammo == null)
            {
                for (int slot = 0; slot <= 49 && slot < local.inventory.Length; slot++)
                {
                    var candidate = local.inventory[slot];
                    if (candidate != null && !candidate.IsAir && candidate.stack > 0 && candidate.ammo == item.useAmmo)
                    { ammo = candidate; break; }
                }
            }
            if (ammo == null) { cooldown = .2f; return true; }
            if (item.type == ItemID.DaedalusStormbow)
            {
                // Only arrow ammo counts; find one even if it isn't the bow's default ammo.
                Item arrow = null;
                for (int slot = 54; slot <= 57 && slot < local.inventory.Length && arrow == null; slot++)
                {
                    var c = local.inventory[slot];
                    if (c != null && !c.IsAir && c.stack > 0 && IsArrowType(c.type)) arrow = c;
                }
                if (arrow == null)
                {
                    for (int slot = 0; slot <= 49 && slot < local.inventory.Length && arrow == null; slot++)
                    {
                        var c = local.inventory[slot];
                        if (c != null && !c.IsAir && c.stack > 0 && IsArrowType(c.type)) arrow = c;
                    }
                }
                if (arrow == null) { cooldown = .2f; return true; }
                Vector3 targetPos = eye + aim * 18f;
                for (float d = 1f; d <= 38f; d += .5f)
                {
                    if (Solid(eye + aim * d)) { targetPos = eye + aim * d; break; }
                }
                Vector3 skyOrigin = targetPos + new Vector3(0f, 22f, 0f);
                Color arrowTint = arrow.type switch
                {
                    ItemID.FlamingArrow => new Color(255, 140, 40),
                    ItemID.FrostburnArrow => new Color(120, 220, 255),
                    ItemID.JestersArrow => new Color(255, 255, 220),
                    ItemID.HolyArrow => new Color(255, 255, 230),
                    _ => new Color(230, 220, 190)
                };
                int arrowBuff = arrow.type switch
                {
                    ItemID.FlamingArrow => BuffID.OnFire,
                    ItemID.FrostburnArrow => BuffID.Frostburn,
                    _ => 0
                };
                cooldown = FireCooldown(item);
                SoundEngine.PlaySound(item.UseSound ?? SoundID.Item1, local.Center);
                for (int i = 0; i < 4; i++)
                {
                    Vector3 spread = new Vector3((i - 1.5f) * .7f, 0f, ((i % 2) * 2 - 1) * .7f);
                    Vector3 start = targetPos + new Vector3(spread.X, 22f, spread.Z);
                    Vector3 dir = Unit(targetPos - start, Vector3.Down);
                    float travel = (targetPos - start).Length();
                    Spawn(Kind.Arrow, arrow.type, start, dir * 38f, Math.Max(.1f, travel / 38f),
                        damage + arrow.damage, crit, knock, arrowTint, 0f, .5f, 0, 0, arrowBuff);
                }
                WeaponVfx3D.SpawnDaedalusVolley(skyOrigin, targetPos, Unit(targetPos - skyOrigin, Vector3.Down), arrow.type);
                arrow.stack--;
                if (arrow.stack <= 0) arrow.TurnToAir();
                return true;
            }

            bool isArrow = IsArrowType(ammo.type);
            float speed = Math.Clamp(item.shootSpeed * 2.4f, 22f, 46f);
            Color tint = ammo.type switch
            {
                ItemID.FlamingArrow => new Color(255, 140, 40),
                ItemID.FrostburnArrow => new Color(120, 220, 255),
                ItemID.JestersArrow => new Color(255, 255, 220),
                _ => isArrow ? new Color(230, 220, 190) : new Color(255, 230, 160)
            };
            int buff = ammo.type switch
            {
                ItemID.FlamingArrow => BuffID.OnFire,
                ItemID.FrostburnArrow => BuffID.Frostburn,
                _ => 0
            };
            float gravity = ammo.type == ItemID.JestersArrow ? 0f : (isArrow ? 16f : 0f);
            int pierce = ammo.type == ItemID.JestersArrow ? 2 : 0;
            if (ammo.consumable && !Main.rand.NextBool(5))
            {
                ammo.stack--;
                if (ammo.stack <= 0) ammo.TurnToAir();
            }
            cooldown = FireCooldown(item);
            SoundEngine.PlaySound(item.UseSound ?? SoundID.Item1, local.Center);
            Spawn(isArrow ? Kind.Arrow : Kind.Bullet, ammo.type, origin, aim * speed, 1.8f,
                damage + ammo.damage, crit, knock, tint, gravity, isArrow ? .5f : .4f, pierce, 0, buff);
            return true;
        }

        if (item.consumable && item.shoot != ProjectileID.None)
        {
            if (item.stack <= 0) return false;
            cooldown = Math.Clamp(item.useAnimation / 60f, .12f, .4f);
            SoundEngine.PlaySound(item.UseSound ?? SoundID.Item1, local.Center);
            Color tint = item.type switch
            {
                ItemID.Grenade or ItemID.BouncyGrenade or ItemID.StickyGrenade => new Color(200, 180, 120),
                ItemID.MolotovCocktail => new Color(255, 140, 40),
                ItemID.PoisonedKnife => new Color(120, 220, 90),
                ItemID.Shuriken => new Color(220, 230, 255),
                _ => new Color(210, 210, 210)
            };
            int buff = item.type switch
            {
                ItemID.MolotovCocktail => BuffID.OnFire,
                ItemID.PoisonedKnife => BuffID.Poisoned,
                _ => 0
            };
            if (IsGrenadeType(item.type))
            {
                Vector3 vel = aim * 20f + (aim.Y > -0.5f ? Vector3.Up * 2.5f : Vector3.Zero);
                Spawn(Kind.Grenade, item.type, origin, vel, 3.0f,
                    damage, crit, knock, tint, 20f, .6f, 0, item.type == ItemID.StickyGrenade ? 0 : 1, 0);
            }
            else
            {
                Spawn(Kind.Throw, item.type, origin, aim * Math.Clamp(item.shootSpeed * 2.4f, 18f, 36f), 1.6f,
                    damage, crit, knock, tint, 16f, .45f, 0, 0, buff);
            }
            item.stack--;
            if (item.stack <= 0) item.TurnToAir();
            return true;
        }

        return false;
    }

    public static void UpdateChanneling(float dt, Player local, Player3D player, Vector3 eye, Vector3 aimDir, bool leftHeld)
    {
        if (local == null || player == null || dt <= 0f)
            return;
        Item item = local.HeldItem;
        if (item == null || item.type != ItemID.LastPrism || !leftHeld || local.dead)
        {
            SandboxHooks.LastPrismActive = false;
            SandboxHooks.LastPrismCharge = MathF.Max(0f, SandboxHooks.LastPrismCharge - dt * 2.5f);
            _prismManaTimer = 0f;
            _prismHitTimer = 0f;
            return;
        }
        _prismManaTimer -= dt;
        if (_prismManaTimer <= 0f)
        {
            _prismManaTimer = 0.18f;
            if (!local.CheckMana(item, pay: true))
            {
                SandboxHooks.LastPrismActive = false;
                SandboxHooks.LastPrismCharge = MathF.Max(0f, SandboxHooks.LastPrismCharge - dt * 2.5f);
                return;
            }
        }
        SandboxHooks.LastPrismCharge = MathF.Min(1f, SandboxHooks.LastPrismCharge + dt / 1.4f);
        Vector3 dir = Unit(aimDir, Facing(player));
        float length = 48f;
        for (float d = 1f; d <= 48f; d += .5f)
        {
            if (Solid(eye + dir * d)) { length = d; break; }
        }
        SandboxHooks.LastPrismActive = true;
        SandboxHooks.LastPrismLength = length;
        SandboxHooks.LastPrismOrigin = eye + dir * 0.6f - Vector3.Up * 0.25f;
        SandboxHooks.LastPrismDir = dir;
        _prismHitTimer -= dt;
        if (_prismHitTimer <= 0f)
        {
            _prismHitTimer = 0.10f;
            float scale = 0.5f + 1.3f * SandboxHooks.LastPrismCharge; // 0.5x diverging to 1.8x focused
            int dmg = Math.Max(1, (int)MathF.Round(MathF.Max(1, local.GetWeaponDamage(item)) * scale));
            int crit = local.GetWeaponCrit(item);
            Vector3 origin = SandboxHooks.LastPrismOrigin;
            Vector3 end = origin + dir * length;
            for (int i = 0; i < Main.maxNPCs; i++)
            {
                NPC n = Main.npc[i];
                if (!Enemy(n, local) || !Contact(n, origin, end, 1.25f, out Vector3 point)) continue;
                int sign = n.Center.X >= local.Center.X ? 1 : -1;
                bool isCrit = Main.rand.Next(100) < crit;
                int beforeLife = n.life;
                try { local.ApplyDamageToNPC(n, dmg, item.knockBack, sign, isCrit, DamageClass.Magic, true); } catch { }
                if (n.active && n.life >= beforeLife)
                {
                    try { n.SimpleStrikeNPC(dmg, sign, isCrit, item.knockBack, DamageClass.Magic, true); } catch { }
                    if (n.active && n.life <= 0) { try { n.checkDead(); } catch { } }
                }
                Enemy3D.ApplyKnockback(n, dir * Math.Clamp(item.knockBack * 1.5f, 2.5f, 10f) + Vector3.Up * 1.5f);
                if (n.HitSound is { } sound) SoundEngine.PlaySound(sound, n.Center);
                SpawnBurst(point, new Color(190, 130, 255), .7f, .25f);
                Vector3 c = Enemy3D.GetWorldCenter(n);
                Item3D.RecordDropHint(c.X, c.Y, c.Z);
            }
            for (float d = 1f; d < length; d += 1.5f)
                if (SmashBreakable(origin + dir * d, potsAndWebsOnly: true)) break;
            if (Main.GameUpdateCount % 12 < 6)
                SoundEngine.PlaySound(SandboxHooks.LastPrismCharge >= 0.8f ? SoundID.Item67 : SoundID.Item15, local.Center);
        }
    }

    public static void Update(float dt, Player local, Player3D player)
    {
        if (local == null || local.dead) { Reset(); return; }
        for (float remaining = Math.Clamp(dt, 0f, .25f); remaining > 0; remaining -= 1f / 90)
        {
            float step = Math.Min(remaining, 1f / 90);
            for (int idx = 0; idx < Pool.Length; idx++)
            {
                if (!Pool[idx].Active) continue;
                ref Proj3D p = ref Pool[idx];
                p.Age += step;
                p.PrevPos = p.Pos;
                if (p.Kind != Kind.Burst)
                {
                    if (p.Kind == Kind.Grenade)
                    {
                        if (p.Fuse > 0 && p.Age >= p.Fuse)
                        {
                            Explode(local, idx, p.Pos);
                            continue;
                        }
                        const float r = 0.32f;
                        bool stuck = p.Bounces == 0 && p.Vel == Vector3.Zero;
                        if (!stuck) p.Vel.Y -= p.Gravity * step;
                        bool isBouncy = p.Type is ItemID.BouncyBomb or ItemID.BouncyDynamite or ItemID.BouncyGrenade;
                        bool isSticky = p.Bounces == 0;
                        float bounce = isBouncy ? 0.85f : 0.45f;
                        float nx = p.Pos.X + p.Vel.X * step;
                        if (p.Vel.X != 0f && Solid(new Vector3(nx + MathF.Sign(p.Vel.X) * r, p.Pos.Y, p.Pos.Z)))
                        {
                            if (isSticky) { p.Vel = Vector3.Zero; p.Stuck = true; }
                            else p.Vel.X = -p.Vel.X * bounce;
                        }
                        else p.Pos.X = nx;
                        float nz = p.Pos.Z + p.Vel.Z * step;
                        if (p.Vel.Z != 0f && Solid(new Vector3(p.Pos.X, p.Pos.Y, nz + MathF.Sign(p.Vel.Z) * r)))
                        {
                            if (isSticky) { p.Vel = Vector3.Zero; p.Stuck = true; }
                            else p.Vel.Z = -p.Vel.Z * bounce;
                        }
                        else p.Pos.Z = nz;
                        float ny = p.Pos.Y + p.Vel.Y * step;
                        if (p.Vel.Y < 0f && Solid(new Vector3(p.Pos.X, ny - r, p.Pos.Z)))
                        {
                            if (isSticky)
                            {
                                p.Vel = Vector3.Zero;
                                p.Stuck = true;
                            }
                            else
                            {
                                int hitTy = (int)MathF.Floor(-(ny - r));
                                p.Pos.Y = -hitTy + r + 0.01f;
                                if (!isBouncy && MathF.Abs(p.Vel.Y) < 3.0f) p.Vel.Y = 0f;
                                else p.Vel.Y = -p.Vel.Y * bounce;
                                float drag = isBouncy ? 0.992f : 0.90f;
                                p.Vel.X *= MathF.Pow(drag, step * 60f);
                                p.Vel.Z *= MathF.Pow(drag, step * 60f);
                                if (MathF.Abs(p.Vel.X) < 0.15f) p.Vel.X = 0f;
                                if (MathF.Abs(p.Vel.Z) < 0.15f) p.Vel.Z = 0f;
                            }
                        }
                        else if (p.Vel.Y > 0f && Solid(new Vector3(p.Pos.X, ny + r, p.Pos.Z)))
                        {
                            if (isSticky) { p.Vel = Vector3.Zero; p.Stuck = true; }
                            else p.Vel.Y = -p.Vel.Y * bounce;
                        }
                        else p.Pos.Y = ny;
                        p.Spin += step * Math.Clamp(p.Vel.Length() * 1.4f, 0f, 18f);
                        if (p.Fuse > 0 && p.Age < p.Fuse)
                            AddLightAt(p.Pos, new Color(255, 180, 80));
                        if (!IsExplosiveTileBreaker(p.Type))
                        {
                            for (int i = 0; i < Main.maxNPCs; i++)
                            {
                                NPC n = Main.npc[i];
                                if (p.NextHit[i] > p.Age || !Enemy(n, local) || !Contact(n, p.PrevPos, p.Pos, p.Radius, out Vector3 point)) continue;
                                p.NextHit[i] = float.PositiveInfinity;
                                Explode(local, idx, point);
                                break;
                            }
                        }
                    }
                    else
                    {
                        p.Spin += step * 15f;
                        p.Vel.Y -= p.Gravity * step;
                        Vector3 next = p.Pos + p.Vel * step;
                        if (Solid(next))
                        {
                            if (p.Kind == Kind.Bolt && p.Type == ItemID.WaterBolt && p.Bounces > 0)
                            {
                                p.Bounces--;
                                Vector3 normal = Solid(new Vector3(next.X, p.Pos.Y, p.Pos.Z)) ? Vector3.UnitX :
                                    Solid(new Vector3(p.Pos.X, next.Y, p.Pos.Z)) ? Vector3.UnitY : Vector3.UnitZ;
                                p.Vel = Vector3.Reflect(p.Vel, normal);
                                p.Pos = p.Pos + p.Vel * step * .5f;
                            }
                            else
                            {
                                SmashBreakable(next);
                                if (p.Kind == Kind.Spark || p.Kind == Kind.Bolt)
                                    SpawnBurst(p.Pos, p.Tint, .8f, .3f);
                                Pool[idx].Active = false;
                                Pool[idx].Kind = Kind.None;
                            }
                        }
                        bool hit = false;
                        for (int i = 0; i < Main.maxNPCs; i++)
                        {
                            NPC n = Main.npc[i];
                            if (p.NextHit[i] > p.Age || !Enemy(n, local) || !Contact(n, p.Pos, next, p.Radius, out Vector3 point)) continue;
                            p.NextHit[i] = float.PositiveInfinity;
                            Damage(local, p, n, point);
                            if (p.Kind == Kind.Spark || p.Kind == Kind.Throw)
                            {
                                Pool[idx].Active = false;
                                Pool[idx].Kind = Kind.None;
                                hit = true;
                                break;
                            }
                            if (p.Pierce > 0) { p.Pierce--; }
                            else if (p.Kind != Kind.Bolt && p.Kind != Kind.Arrow)
                            {
                                Pool[idx].Active = false;
                                Pool[idx].Kind = Kind.None;
                                hit = true;
                                break;
                            }
                            else if (p.Kind == Kind.Bolt || p.Kind == Kind.Arrow)
                            {
                                if (p.Pierce < 0 || (p.Kind == Kind.Arrow && p.Pierce == 0 && p.Type != ItemID.JestersArrow))
                                {
                                    if (p.Kind == Kind.Arrow || p.Pierce == 0)
                                    {
                                        Pool[idx].Active = false;
                                        Pool[idx].Kind = Kind.None;
                                        hit = true;
                                        break;
                                    }
                                }
                            }
                        }
                        if (!hit) p.Pos = next;
                    }
                }
                if (p.Kind == Kind.Spark || p.Kind == Kind.Bolt || p.Kind == Kind.Arrow)
                    AddLightAt(p.Pos, p.Tint);
                if (Pool[idx].Active && p.Age >= p.Life)
                {
                    Pool[idx].Active = false;
                    Pool[idx].Kind = Kind.None;
                }
            }
        }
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


    private static void DrawGrenadeSprite(GraphicsDevice gd, Proj3D p)
    {
        if ((uint)p.Type >= TextureAssets.Item.Length) return;
        var asset = TextureAssets.Item[p.Type];
        if (!asset.IsLoaded)
        {
            try { Main.instance?.LoadItem(p.Type); } catch { }
        }
        if (!asset.IsLoaded || asset.Value == null || asset.Value.IsDisposed) return;
        Texture2D tex = asset.Value;
        Rectangle f = Renderer3D.ItemFrame(p.Type, tex);
        float left = f.Left / (float)tex.Width, right = f.Right / (float)tex.Width;
        float top = f.Top / (float)tex.Height, bottom = f.Bottom / (float)tex.Height;
        float angle = p.Vel.LengthSquared() < 0.25f ? 0f : p.Spin;
        const float half = 0.52f;
        Vector3 x = (_cameraRight * MathF.Cos(angle) + _cameraUp * MathF.Sin(angle)) * half;
        Vector3 y = (_cameraUp * MathF.Cos(angle) - _cameraRight * MathF.Sin(angle)) * half;
        Color tint = Color.White;
        if (p.Fuse > 0 && p.Fuse - p.Age < 0.8f)
            tint = Color.Lerp(Color.Red, Color.White, 0.5f + 0.5f * MathF.Sin(p.Age * 30f));
        _spriteQuad[0] = new(p.Pos - x + y, tint, new Vector2(left, top));
        _spriteQuad[1] = new(p.Pos + x + y, tint, new Vector2(right, top));
        _spriteQuad[2] = new(p.Pos + x - y, tint, new Vector2(right, bottom));
        _spriteQuad[3] = _spriteQuad[0];
        _spriteQuad[4] = _spriteQuad[2];
        _spriteQuad[5] = new(p.Pos - x - y, tint, new Vector2(left, bottom));
        _effect.TextureEnabled = true;
        _effect.Texture = tex;
        _effect.CurrentTechnique.Passes[0].Apply();
        gd.DrawUserPrimitives(PrimitiveType.TriangleList, _spriteQuad, 0, 2);
    }
    public static void DrawWorldProjectiles(GraphicsDevice gd, Matrix view, Matrix projection)
    {
        if (Main.dedServ) return;
        bool any = false;
        for (int i = 0; i < Pool.Length; i++)
            if (Pool[i].Active) { any = true; break; }
        if (!any) return;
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
            for (int i = 0; i < Pool.Length; i++)
            {
                if (!Pool[i].Active) continue;
                var p = Pool[i];
                float t = p.Life > 0 ? Math.Clamp(p.Age / p.Life, 0f, 1f) : 1f;
                switch (p.Kind)
                {
                    case Kind.Burst:
                        Glow(p.Pos, Math.Max(.1f, p.Radius * (1f - t)), p.Tint * (1f - t));
                        break;
                    case Kind.Spark:
                        Streak(p.PrevPos, p.Pos, .14f, Color.Transparent, p.Tint);
                        Glow(p.Pos, .9f, p.Tint * .75f);
                        break;
                    case Kind.Bolt:
                        Streak(p.PrevPos, p.Pos, .12f, Color.Transparent, p.Tint);
                        Glow(p.Pos, .5f, p.Tint * .8f);
                        break;
                    case Kind.Bullet:
                        Streak(p.PrevPos, p.Pos, .06f, Color.Transparent, p.Tint);
                        Glow(p.Pos, .25f, p.Tint * .6f);
                        break;
                    case Kind.Arrow:
                    {
                        Vector3 dir = Unit(p.Vel, Vector3.UnitX);
                        Vector3 tail = p.Pos - dir * 1.6f;
                        Vector3 head = p.Pos + dir * .4f;
                        Streak(tail, head, .05f, p.Tint, Color.White);
                        Vector3 edge = Vector3.Cross(dir, _cameraBack);
                        if (edge.LengthSquared() > .001f)
                        {
                            edge = Vector3.Normalize(edge) * .22f;
                            Triangle(p.Pos - edge, p.Pos + edge, head, p.Tint, p.Tint, Color.White);
                            Streak(tail - edge * .5f, tail + edge * .5f, .04f, p.Tint, p.Tint);
                        }
                        if (p.Type == ItemID.JestersArrow)
                            Streak(p.PrevPos, p.Pos, .1f, Color.Transparent, new Color(255, 255, 220));
                        break;
                    }
                    case Kind.Throw:
                    {
                        for (int k = 0; k < 4; k++)
                        {
                            float a = p.Spin + k * MathHelper.Pi / 2f;
                            Vector3 axis = _cameraRight * MathF.Cos(a) + _cameraUp * MathF.Sin(a);
                            Triangle(p.Pos - axis * .5f, p.Pos + axis * .5f, p.Pos + axis * .7f,
                                p.Tint, p.Tint, Color.White);
                        }
                        Glow(p.Pos, .4f, p.Tint * .5f);
                        break;
                    }
                    case Kind.Grenade:
                    {
                        if (p.Type is ItemID.Bomb or ItemID.StickyBomb or ItemID.BouncyBomb
                            or ItemID.Dynamite or ItemID.StickyDynamite or ItemID.BouncyDynamite)
                        {
                            Glow(p.Pos + Vector3.Up * .42f, .28f + .12f * MathF.Sin(p.Age * 40f), new Color(255, 200, 60));
                        }
                        else
                        {
                            for (int k = 0; k < 4; k++)
                            {
                                float a = p.Spin + k * MathHelper.Pi / 2f;
                                Vector3 axis = _cameraRight * MathF.Cos(a) + _cameraUp * MathF.Sin(a);
                                Triangle(p.Pos - axis * .5f, p.Pos + axis * .5f, p.Pos + axis * .7f,
                                    p.Tint, p.Tint, Color.White);
                            }
                            Glow(p.Pos, .5f, p.Tint * .5f);
                        }
                        break;
                    }
                }
            }
            gd.BlendState = BlendState.AlphaBlend;
            gd.SamplerStates[0] = SamplerState.PointClamp;
            for (int i = 0; i < Pool.Length; i++)
            {
                if (!Pool[i].Active || Pool[i].Kind != Kind.Grenade) continue;
                try { DrawGrenadeSprite(gd, Pool[i]); } catch { }
            }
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
