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
    private static float _prismManaTimer, _prismHitTimer, _prismHeld, _prismSound; // seconds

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

    internal static void SpawnExplosionBurst(Vector3 pos, float blast)
    {
        SpawnBurst(pos, new Color(255, 140, 40), blast, .45f);
        SpawnBurst(pos, new Color(255, 220, 100), blast * .65f, .35f);
        SpawnBurst(pos, new Color(200, 180, 160), blast * .85f, .6f);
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
        if (dc == DamageClass.Ranged && local.frostBurn && n.active)
            n.AddBuff(BuffID.Frostburn2, 60 * Main.rand.Next(5, 15));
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
        // Vanilla BombsHurtPlayers: Bombs, Dynamite and Grenades damage their thrower in 3D blast range.
        if (local != null && !local.dead && !local.immune && !SandboxHooks.GodMode)
        {
            Vector3 playerCenter = TerrariumSystem.Player.Position + new Vector3(0f, Player3D.Height * 0.5f, 0f);
            if (Vector3.Distance(playerCenter, pos) <= blast + 0.7f)
            {
                int selfDmg = isDynamite ? 250 : isBomb ? 100 : 60;
                int hitDir = playerCenter.X >= pos.X ? 1 : -1;
                try
                {
                    local.Hurt(Terraria.DataStructures.PlayerDeathReason.ByOther(6),
                        Main.DamageVar(selfDmg, -local.luck), hitDir, pvp: true);
                }
                catch { }
            }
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

    public static bool IsCustom3D(Item item) => item != null && !item.IsAir
        && (IsExplosiveTileBreaker(item.type) || IsGrenadeType(item.type) || item.type == ItemID.DaedalusStormbow);

    private static float FireCooldown(Item item) => Math.Clamp(item.useAnimation / 60f, .12f, .55f);

    public static bool TryUse(Player local, Player3D player, Vector3 eye, Vector3 aimDir, out float cooldown)
    {
        cooldown = 0f;
        if (local == null || player == null || !Player3D.CanUseItem(local, local.HeldItem)) return false;
        Item item = local.HeldItem;
        if (item == null || item.IsAir) return false;
        if (item.pick > 0 || item.axe > 0 || item.hammer > 0) return false;
        if (item.type == ItemID.LastPrism) return false; // channeled in UpdateChanneling

        bool isExplosive = IsExplosiveTileBreaker(item.type);
        bool isDynamite = item.type is ItemID.Dynamite or ItemID.StickyDynamite or ItemID.BouncyDynamite;
        if (!isExplosive && item.damage <= 0 && item.shoot <= ProjectileID.None) return false;

        Vector3 aim = Unit(aimDir, Facing(player));
        Vector3 origin = player.Position + Vector3.Up * 1.48f + aim * .5f;
        int damage = isExplosive ? (isDynamite ? 250 : 100) : Math.Max(1, local.GetWeaponDamage(item));
        int crit = local.GetWeaponCrit(item);
        float knock = item.knockBack;

        if (isExplosive)
        {
            if (item.stack <= 0) return false;
            cooldown = Math.Clamp(item.useAnimation / 60f, .12f, .4f);
            SoundEngine.PlaySound(item.UseSound ?? SoundID.Item1, local.Center);
            bool sticky = item.type is ItemID.StickyBomb or ItemID.StickyDynamite;
            Color bombTint = isDynamite ? new Color(255, 180, 60) : new Color(200, 180, 120);
            float speed = item.type is ItemID.BouncyBomb ? 18f : isDynamite ? 13.5f : 16f;
            float life = isDynamite ? 4.5f : 3.5f;
            Vector3 vel = aim * speed + (aim.Y > -0.5f ? Vector3.Up * 2.5f : Vector3.Zero);
            // Bounces == 0 marks sticky (stops on first solid); otherwise bounces.
            Spawn(Kind.Grenade, item.type, origin, vel, life,
                damage, crit, knock, bombTint, 20f, .6f, 0, sticky ? 0 : 1, 0);
            item.stack--;
            if (item.stack <= 0) item.TurnToAir();
            return true;
        }

        if (IsGrenadeType(item.type))
        {
            if (item.stack <= 0) return false;
            cooldown = Math.Clamp(item.useAnimation / 60f, .12f, .4f);
            SoundEngine.PlaySound(item.UseSound ?? SoundID.Item1, local.Center);
            Vector3 vel = aim * 20f + (aim.Y > -0.5f ? Vector3.Up * 2.5f : Vector3.Zero);
            Spawn(Kind.Grenade, item.type, origin, vel, 3.0f,
                damage, crit, knock, new Color(200, 180, 120), 20f, .6f, 0, item.type == ItemID.StickyGrenade ? 0 : 1, 0);
            item.stack--;
            if (item.stack <= 0) item.TurnToAir();
            return true;
        }

        if (item.type == ItemID.DaedalusStormbow)
        {
            Item arrow = null;
            for (int slot = 54; slot <= 57 && slot < local.inventory.Length && arrow == null; slot++)
            {
                var c = local.inventory[slot];
                if (c != null && !c.IsAir && c.stack > 0 && c.ammo == AmmoID.Arrow) arrow = c;
            }
            if (arrow == null)
            {
                for (int slot = 0; slot <= 49 && slot < local.inventory.Length && arrow == null; slot++)
                {
                    var c = local.inventory[slot];
                    if (c != null && !c.IsAir && c.stack > 0 && c.ammo == AmmoID.Arrow) arrow = c;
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
            int arrowDmg = damage + arrow.damage;
            float arrowSpeed = 38f;
            if (local.archery)
            {
                arrowDmg = (int)MathF.Round(arrowDmg * 1.1f);
                arrowSpeed *= 1.2f;
            }
            for (int i = 0; i < 4; i++)
            {
                Vector3 spread = new Vector3((i - 1.5f) * .7f, 0f, ((i % 2) * 2 - 1) * .7f);
                Vector3 start = targetPos + new Vector3(spread.X, 22f, spread.Z);
                Vector3 dir = Unit(targetPos - start, Vector3.Down);
                float travel = (targetPos - start).Length();
                Spawn(Kind.Arrow, arrow.type, start, dir * arrowSpeed, Math.Max(.1f, travel / arrowSpeed),
                    arrowDmg, crit, knock, arrowTint, 0f, .5f, 0, 0, arrowBuff);
            }
            WeaponVfx3D.SpawnDaedalusVolley(skyOrigin, targetPos, Unit(targetPos - skyOrigin, Vector3.Down), arrow.type);
            if (arrow.consumable && !local.IsAmmoFreeThisShot(item, arrow, arrow.shoot))
            {
                arrow.stack--;
                if (arrow.stack <= 0) arrow.TurnToAir();
            }
            return true;
        }

        return false; // everything else fires through Player.ItemCheck (Projectile3D.RunItemCheckIn3D)
    }

    public static void UpdateChanneling(float dt, Player local, Player3D player, Vector3 eye, Vector3 aimDir, bool leftHeld)
    {
        if (local == null || player == null || dt <= 0f)
            return;
        Item item = local.HeldItem;
        if (item == null || item.type != ItemID.LastPrism || !leftHeld || !Player3D.CanUseItem(local, item))
        {
            SandboxHooks.LastPrismActive = false;
            SandboxHooks.LastPrismCharge = MathF.Max(0f, SandboxHooks.LastPrismCharge - dt * 2.5f);
            _prismManaTimer = _prismHitTimer = _prismHeld = _prismSound = 0f;
            return;
        }
        _prismManaTimer -= dt;
        if (_prismManaTimer <= 0f)
        {
            // Projectile.AI_075: every 30 ticks, 15 after 90 and 5 after 120.
            _prismManaTimer += _prismHeld > 2f ? 5f / 60f : _prismHeld > 1.5f ? 15f / 60f : 30f / 60f;
            if (!local.CheckMana(item, pay: true))
            {
                _prismHeld = 0f;
                SandboxHooks.LastPrismActive = false;
                SandboxHooks.LastPrismCharge = MathF.Max(0f, SandboxHooks.LastPrismCharge - dt * 2.5f);
                return;
            }
        }
        // In vanilla the item stays in use while channeled, and that holds mana regeneration back.
        local.manaRegenDelay = (int)local.maxRegenDelay;
        _prismHeld += dt;
        _prismSound -= dt;
        if (_prismSound <= 0f)
        {
            _prismSound = 20f / 60f;
            SoundEngine.PlaySound(SoundID.Item15, local.Center);
        }
        SandboxHooks.LastPrismCharge = MathF.Min(1f, SandboxHooks.LastPrismCharge + dt / 3f);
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
            float charge = SandboxHooks.LastPrismCharge;
            float ticks = charge * 180f;
            float spreadFrac = 1f - charge;
            float scale = charge >= 0.995f ? 3f : MathF.Max(0.25f, 1.4f * (1f - spreadFrac)); // vanilla Projectile.cs:36031-36035
            int dmg = Math.Max(1, (int)MathF.Round(MathF.Max(1, local.GetWeaponDamage(item)) * scale));
            int crit = local.GetWeaponCrit(item);
            Vector3 origin = SandboxHooks.LastPrismOrigin;
            Vector3 right = Vector3.Normalize(Vector3.Cross(dir, Math.Abs(dir.Y) > 0.96f ? Vector3.UnitX : Vector3.Up));
            Vector3 up = Vector3.Cross(dir, right);
            float coneAngle = (MathF.PI / 6f) * spreadFrac;
            float cosC = MathF.Cos(coneAngle), sinC = MathF.Sin(coneAngle);
            float spinPeriod = ticks < 120f ? 20f - 4f * (ticks / 120f)
                : ticks < 180f ? 16f - 10f * ((ticks - 120f) / 60f) : 1.75f;
            int beamCount = charge >= 0.995f ? 1 : 6;
            for (int i = 0; i < Main.maxNPCs; i++)
            {
                NPC n = Main.npc[i];
                if (!Enemy(n, local)) continue;
                Vector3 hitPoint = default;
                bool hitAny = false;
                for (int b = 0; b < beamCount; b++)
                {
                    Vector3 bDir = dir;
                    if (beamCount > 1)
                    {
                        float theta = (ticks + (b - 2.5f) * spinPeriod) / (spinPeriod * 6f) * MathF.Tau;
                        bDir = Unit(dir * cosC + (right * MathF.Cos(theta) + up * MathF.Sin(theta)) * sinC, dir);
                    }
                    if (Contact(n, origin, origin + bDir * length, 1.25f, out hitPoint)) { hitAny = true; break; }
                }
                if (!hitAny) continue;
                Vector3 point = hitPoint;
                int sign = n.Center.X >= local.Center.X ? 1 : -1;
                bool isCrit = Main.rand.Next(100) < crit;
                int beforeLife = n.life;
                try { local.ApplyDamageToNPC(n, dmg, item.knockBack, sign, isCrit, DamageClass.Magic, true); } catch { }
                if (n.active && n.life >= beforeLife)
                {
                    try { n.SimpleStrikeNPC(dmg, sign, isCrit, item.knockBack, DamageClass.Magic, true); } catch { }
                    if (n.active && n.life <= 0) { try { n.checkDead(); } catch { } }
                }
                int dealt = Math.Max(0, beforeLife - n.life);
                Vector3 c = Enemy3D.GetWorldCenter(n);
                Item3D.RecordDropHint(c.X, c.Y, c.Z);
                if (dealt > 0 && n.canGhostHeal)
                {
                    if (local.ghostHeal && !local.moonLeech && local.lifeSteal > 0f)
                    {
                        float heal = dealt * 0.2f;
                        if ((int)heal > 0)
                        {
                            local.lifeSteal -= heal;
                            try
                            {
                                int orb = Projectile.NewProjectile(local.GetSource_OnHit(n), n.Center.X, n.Center.Y, 0f, 0f, ProjectileID.SpiritHeal, 0, 0f, local.whoAmI, local.whoAmI, (int)heal);
                                if (orb >= 0 && orb < Main.maxProjectiles) Projectile3D.SetPlayerOrbDepth(orb, c.Z);
                            }
                            catch { }
                        }
                    }
                    if (local.ghostHurt && local.ghostDmg <= 1500f && dealt > 1)
                    {
                        local.ghostDmg += dmg;
                        try
                        {
                            int orb = Projectile.NewProjectile(local.GetSource_OnHit(n), n.Center.X, n.Center.Y, 0f, 0f, ProjectileID.SpectreWrath, dmg / 2, 0f, local.whoAmI);
                            if (orb >= 0 && orb < Main.maxProjectiles) Projectile3D.SetPlayerOrbDepth(orb, c.Z);
                        }
                        catch { }
                    }
                    if (local.setNebula && local.nebulaCD == 0 && Main.rand.Next(3) == 0)
                    {
                        local.nebulaCD = 30;
                        int pickup = Utils.SelectRandom(Main.rand, ItemID.NebulaPickup1, ItemID.NebulaPickup2, ItemID.NebulaPickup3);
                        try
                        {
                            int idx = Item.NewItem(local.GetSource_OnHit(n), (int)n.position.X, (int)n.position.Y, n.width, n.height, pickup);
                            if (idx >= 0 && idx < Main.maxItems)
                            {
                                Main.item[idx].velocity.Y = Main.rand.Next(-20, 1) * 0.2f;
                                Main.item[idx].velocity.X = Main.rand.Next(10, 31) * 0.2f * sign;
                            }
                        }
                        catch { }
                    }
                }
                Enemy3D.ApplyKnockback(n, dir * Math.Clamp(item.knockBack * 1.5f, 2.5f, 10f) + Vector3.Up * 1.5f);
                if (n.HitSound is { } sound) SoundEngine.PlaySound(sound, n.Center);
                SpawnBurst(point, new Color(190, 130, 255), .7f, .25f);
            }
            for (float d = 1f; d < length; d += 1.5f)
                if (SmashBreakable(origin + dir * d, potsAndWebsOnly: true)) break;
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
