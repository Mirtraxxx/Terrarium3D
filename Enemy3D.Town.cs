using System;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace Terrarium3D;

// Vanilla town NPC combat, Dryad's Blessing and Nurse healing (NPC.AI_007_TownEntities)
// in 3D: targets and patients are picked by 3D distance and voxel sight, projectiles
// fly in 3D through Projectile3D, and calm 3D walking, listening and home rules stay.
public static partial class Enemy3D
{
    private static NPC _townShotOwner;
    private static float _townShotZ, _townShotVz;
    private static bool? _npcLoaderReady;

    private static void ResetTown()
    {
        _townShotOwner = null;
        _townShotZ = _townShotVz = 0f;
    }

    internal static bool PlaceTownShot(NPC npc, out float z, out float vz)
    {
        if (_townShotOwner == npc)
        {
            z = _townShotZ;
            vz = _townShotVz;
            return true;
        }
        z = vz = 0f;
        return false;
    }

    private static bool IsTownLoaderReady()
    {
        if (_npcLoaderReady is { } ready)
            return ready;
        FieldInfo hook = typeof(NPCLoader).GetField("HookBuffTownNPC", BindingFlags.NonPublic | BindingFlags.Static);
        return (_npcLoaderReady = hook?.GetValue(null) != null).Value;
    }

    private static void CancelTownAttack(NPC npc)
    {
        if (npc.ai[0] is 10f or 12f or 13f or 14f or 15f)
        {
            npc.ai[0] = 0f;
            npc.ai[1] = 0f;
            npc.ai[2] = 0f;
            npc.localAI[3] = 0f;
        }
    }

    private static bool IsTownAttacking(NPC npc)
        => npc.ai[0] is 10f or 12f or 13f or 14f or 15f;

    // Runs one tick of vanilla's town defense and healing rules. Returns true while the
    // NPC is mid-attack or mid-heal so SteerTown holds position and faces the target.
    private static bool UpdateTownDefense(ref MobState s, NPC npc)
    {
        if (npc.aiStyle != NPCAIStyleID.Passive || !npc.isLikeATownNPC || Main.netMode == NetmodeID.MultiplayerClient)
            return false;

        ApplyTownStats(npc, out float damageMult);

        if (npc.type == NPCID.Mechanic)
        {
            int idx = NPC.lazyNPCOwnedProjectileSearchArray[npc.whoAmI];
            bool outNow = idx >= 0 && idx < Main.maxProjectiles
                && Main.projectile[idx].active
                && Main.projectile[idx].type == ProjectileID.MechanicWrench
                && Main.projectile[idx].ai[1] == npc.whoAmI;
            npc.localAI[0] = outNow ? 1f : 0f;
        }

        if (npc.direction == 0)
            npc.direction = 1;
        if (npc.spriteDirection == 0)
            npc.spriteDirection = npc.direction;

        int type = npc.type;
        float dangerRange = NPCID.Sets.DangerDetectRange[type] != -1 ? NPCID.Sets.DangerDetectRange[type] : 200f;
        Vector3 myCenter = GetWorldCenter(npc);
        int targetIdx = FindTownEnemy(npc, myCenter, dangerRange, out float targetDistPx, out bool anyDanger);

        if (npc.localAI[1] > 0f)
            npc.localAI[1] -= 1f;

        if (IsTownAttacking(npc))
        {
            StepTownAttack(ref s, npc, myCenter, targetIdx, targetDistPx, dangerRange, damageMult);
            return IsTownAttacking(npc);
        }

        if (!s.OnGround)
            return false;

        // Nurse heals the most injured town NPC (including herself) within 500 px in 3D.
        if (type == NPCID.Nurse && npc.breath > 0)
        {
            int patient = FindNursePatient(npc, myCenter);
            if (patient != -1)
            {
                npc.ai[0] = 13f;
                npc.ai[1] = 34f;
                npc.ai[2] = patient;
                npc.localAI[3] = 0f;
                FaceTownTarget(ref s, npc, myCenter, GetWorldCenter(Main.npc[patient]));
                return true;
            }
        }

        if (!anyDanger || npc.localAI[1] > 0f)
            return false;
        if (type == NPCID.Mechanic && npc.localAI[0] == 1f)
            return false;
        if (type == NPCID.Dryad && !NeedsDryadWard(myCenter))
            return false;

        int attackType = NPCID.Sets.AttackType[type];
        int chance = NPCID.Sets.AttackAverageChance[type];
        int attackTime = NPCID.Sets.AttackTime[type];
        if (attackType < 0 || attackTime <= 0 || chance <= 0 || Main.rand.Next(chance * 2) != 0)
            return false;

        switch (attackType)
        {
            case 0: // throwing
                if (targetIdx == -1)
                    return false;
                if (type == NPCID.BestiaryGirl && targetDistPx > 50f)
                    return false;
                npc.ai[0] = 10f;
                npc.ai[1] = attackTime;
                npc.ai[2] = 0f;
                npc.localAI[3] = 0f;
                FaceTownTarget(ref s, npc, myCenter, GetWorldCenter(Main.npc[targetIdx]));
                return true;

            case 1: // shooting
                if (targetIdx == -1)
                    return false;
                Vector3 toEnemy = GetWorldCenter(Main.npc[targetIdx]) - myCenter;
                float dist = toEnemy.Length();
                float dirY = dist > 0.001f ? -toEnemy.Y / dist : 0f;
                if (dirY > 0.5f || dirY < -0.5f)
                    return false;
                npc.ai[0] = 12f;
                npc.ai[1] = attackTime;
                npc.ai[2] = dirY;
                npc.localAI[3] = 0f;
                FaceTownTarget(ref s, npc, myCenter, GetWorldCenter(Main.npc[targetIdx]));
                return true;

            case 2: // magic / Dryad
                if (targetIdx == -1 && type != NPCID.Dryad)
                    return false;
                npc.ai[0] = 14f;
                npc.ai[1] = attackTime;
                npc.ai[2] = 0f;
                npc.localAI[3] = 0f;
                if (targetIdx != -1)
                    FaceTownTarget(ref s, npc, myCenter, GetWorldCenter(Main.npc[targetIdx]));
                else
                    s.Look = s.Yaw;
                return true;

            case 3: // melee
                if (targetIdx == -1)
                    return false;
                npc.ai[0] = 15f;
                npc.ai[1] = attackTime;
                npc.ai[2] = 0f;
                npc.localAI[3] = 0f;
                FaceTownTarget(ref s, npc, myCenter, GetWorldCenter(Main.npc[targetIdx]));
                return true;
        }
        return false;
    }

    private static void ApplyTownStats(NPC npc, out float damageMult)
    {
        if (npc.type == NPCID.TaxCollector && npc.GivenName == "Andrew")
            npc.defDefense = 200;

        damageMult = 1f;
        int wardBonus = Main.masterMode ? 14 : Main.expertMode ? 10 : 6;
        npc.defense = npc.dryadWard ? npc.defDefense + wardBonus : npc.defDefense;

        if (NPC.combatBookWasUsed) { damageMult += 0.2f; npc.defense += 6; }
        if (NPC.combatBookVolumeTwoWasUsed) { damageMult += 0.2f; npc.defense += 6; }
        if (NPC.downedBoss1) { damageMult += 0.1f; npc.defense += 3; }
        if (NPC.downedBoss2) { damageMult += 0.1f; npc.defense += 3; }
        if (NPC.downedBoss3) { damageMult += 0.1f; npc.defense += 3; }
        if (NPC.downedQueenBee) { damageMult += 0.1f; npc.defense += 3; }
        if (Main.hardMode) { damageMult += 0.4f; npc.defense += 12; }
        if (NPC.downedQueenSlime) { damageMult += 0.15f; npc.defense += 6; }
        if (NPC.downedMechBoss1) { damageMult += 0.15f; npc.defense += 6; }
        if (NPC.downedMechBoss2) { damageMult += 0.15f; npc.defense += 6; }
        if (NPC.downedMechBoss3) { damageMult += 0.15f; npc.defense += 6; }
        if (NPC.downedPlantBoss) { damageMult += 0.15f; npc.defense += 8; }
        if (NPC.downedEmpressOfLight) { damageMult += 0.15f; npc.defense += 8; }
        if (NPC.downedGolemBoss) { damageMult += 0.15f; npc.defense += 8; }
        if (NPC.downedAncientCultist) { damageMult += 0.15f; npc.defense += 8; }
        if (IsTownLoaderReady())
            NPCLoader.BuffTownNPC(ref damageMult, ref npc.defense);
    }

    private static int FindTownEnemy(NPC npc, Vector3 myCenter, float rangePx, out float bestDistPx, out bool anyDanger)
    {
        bestDistPx = float.PositiveInfinity;
        anyDanger = false;
        int best = -1;
        bool loader = IsTownLoaderReady();
        for (int m = 0; m < Main.maxNPCs; m++)
        {
            NPC other = Main.npc[m];
            if (!other.active || other.friendly || other.damage <= 0)
                continue;
            if (npc.type == NPCID.SkeletonMerchant && NPCID.Sets.Skeletons[other.type])
                continue;
            Vector3 otherCenter = GetWorldCenter(other);
            float distPx = Vector3.Distance(myCenter, otherCenter) * 16f;
            if (distPx >= rangePx)
                continue;
            if (!other.noTileCollide && !InSight(myCenter, otherCenter))
                continue;
            if (loader && !NPCLoader.CanHitNPC(other, npc))
                continue;
            anyDanger = true;
            if (other.CanBeChasedBy(npc) && distPx < bestDistPx)
            {
                bestDistPx = distPx;
                best = m;
            }
        }
        return best;
    }

    private static int FindNursePatient(NPC nurse, Vector3 myCenter)
    {
        int best = -1;
        int bestMissing = 0;
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC other = Main.npc[i];
            if (!other.active || !other.townNPC || other.life >= other.lifeMax)
                continue;
            int missing = other.lifeMax - other.life;
            if (best != -1 && missing <= bestMissing)
                continue;
            Vector3 otherCenter = GetWorldCenter(other);
            if (Vector3.Distance(myCenter, otherCenter) * 16f >= 500f)
                continue;
            if (other != nurse && !InSight(myCenter, otherCenter))
                continue;
            best = i;
            bestMissing = missing;
        }
        return best;
    }

    private static bool NeedsDryadWard(Vector3 dryadCenter)
    {
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC other = Main.npc[i];
            if (!other.active || !other.townNPC)
                continue;
            if (Vector3.Distance(dryadCenter, GetWorldCenter(other)) * 16f > 1200f)
                continue;
            if (other.FindBuffIndex(BuffID.DryadsWard) == -1)
                return true;
        }
        return false;
    }

    private static void FaceTownTarget(ref MobState s, NPC npc, Vector3 myCenter, Vector3 targetCenter)
    {
        float dx = targetCenter.X - myCenter.X;
        float dz = targetCenter.Z - myCenter.Z;
        if (dx * dx + dz * dz > 0.0004f)
        {
            s.Look = YawFromVector(dx, dz);
            s.Yaw = s.Look;
            if (MathF.Abs(dx) > 0.05f)
                npc.direction = npc.spriteDirection = dx >= 0f ? 1 : -1;
        }
        else
            s.Look = s.Yaw;
    }

    private static void StepTownAttack(ref MobState s, NPC npc, Vector3 myCenter, int targetIdx,
        float targetDistPx, float dangerRange, float damageMult)
    {
        if (npc.ai[0] == 10f)
            StepTownThrow(ref s, npc, myCenter, targetIdx, dangerRange, damageMult);
        else if (npc.ai[0] == 12f)
            StepTownShoot(ref s, npc, myCenter, targetIdx, targetDistPx, damageMult);
        else if (npc.ai[0] == 13f)
            StepNurseHeal(ref s, npc, myCenter);
        else if (npc.ai[0] == 14f)
            StepTownMagic(ref s, npc, myCenter, targetIdx, dangerRange, damageMult);
        else if (npc.ai[0] == 15f)
            StepTownMelee(ref s, npc, myCenter, targetIdx, damageMult);
    }

    private static int ScaleTownDamage(int damage, float damageMult)
    {
        if (Main.expertMode)
            damage = (int)(damage * Main.GameModeInfo.TownNPCDamageMultiplier);
        return (int)(damage * damageMult);
    }

    private static void FinishTownAttack(NPC npc, int cooldown, int randExtra)
    {
        npc.ai[0] = 0f;
        npc.ai[1] = cooldown + (randExtra > 0 ? Main.rand.Next(randExtra) : 0);
        npc.ai[2] = 0f;
        npc.localAI[1] = npc.localAI[3] = cooldown / 2 + (randExtra > 0 ? Main.rand.Next(randExtra) : 0);
        npc.netUpdate = true;
    }

    // Spawn a town NPC projectile aimed along the 3D line from myCenter to targetCenter.
    private static int SpawnTownProjectile(NPC npc, in MobState s, Vector3 myCenter, Vector3? targetCenter,
        float speed, float gravityCorrectionPx, float randomOffset, int projType, int damage, float knockback,
        float ai0 = 0f, float ai1 = 0f, float ai2 = 0f, bool defaultUp = false)
    {
        float hx = -MathF.Sin(s.Yaw), hz = -MathF.Cos(s.Yaw);
        float vx, vy, vz;
        if (targetCenter is { } dst)
        {
            Vector3 d = (dst - myCenter) * 16f; // tiles -> px (+Y up)
            float flat = MathF.Sqrt(d.X * d.X + d.Z * d.Z);
            if (flat > 0.5f)
            {
                hx = d.X / flat;
                hz = d.Z / flat;
            }
            // In Terraria's Y-down coordinates, aiming above the target subtracts gravityCorrectionPx.
            Vector2 aim2d = new(flat, -d.Y - gravityCorrectionPx);
            if (aim2d.LengthSquared() > 1e-4f)
                aim2d.Normalize();
            else
                aim2d = defaultUp ? new Vector2(1f, -1f) : Vector2.UnitX;
            aim2d *= speed;
            vx = aim2d.X * hx;
            vy = aim2d.Y;
            vz = aim2d.X * hz;
        }
        else
        {
            Vector2 fallback = (defaultUp ? new Vector2(1f, -1f) : Vector2.UnitX) * speed;
            vx = fallback.X * hx;
            vy = fallback.Y;
            vz = fallback.X * hz;
        }

        if (randomOffset > 0f)
        {
            vx += (Main.rand.NextFloat() * 2f - 1f) * randomOffset;
            vy += (Main.rand.NextFloat() * 2f - 1f) * randomOffset;
            vz += (Main.rand.NextFloat() * 2f - 1f) * randomOffset;
        }

        float spawnX = npc.Center.X + hx * 16f;
        float spawnY = npc.Center.Y - 2f;
        float spawnZ = Math.Clamp(myCenter.Z + hz, 0f, World3D.Depth - 0.01f);
        return SpawnPlacedTownProjectile(npc, spawnX, spawnY, spawnZ, vx, vy, vz, projType, damage, knockback, ai0, ai1, ai2);
    }

    private static int SpawnPlacedTownProjectile(NPC npc, float x, float y, float z, float vx, float vy, float vz,
        int projType, int damage, float knockback, float ai0 = 0f, float ai1 = 0f, float ai2 = 0f)
    {
        _townShotOwner = npc;
        _townShotZ = Math.Clamp(z, 0f, World3D.Depth - 0.01f);
        _townShotVz = vz;
        int idx;
        try
        {
            idx = Projectile.NewProjectile(npc.GetSource_FromAI(), x, y, vx, vy,
                projType, damage, knockback, Main.myPlayer, ai0, ai1, ai2);
        }
        finally
        {
            _townShotOwner = null;
        }
        if (idx >= 0 && idx < Main.maxProjectiles)
        {
            Main.projectile[idx].npcProj = true;
            Main.projectile[idx].noDropItem = true;
        }
        return idx;
    }

    private static void StepTownThrow(ref MobState s, NPC npc, Vector3 myCenter, int targetIdx,
        float dangerRange, float damageMult)
    {
        int type = npc.type;
        int projType = 0, damage = 0, attackDelay = 0, cooldown = 0, randExtra = 0;
        float speed = 0f, knockback = 0f, gravity = 0f, randomOffset = 0f;
        if (NPCID.Sets.AttackTime[type] == npc.ai[1])
        {
            npc.frameCounter = 0.0;
            npc.localAI[3] = 0f;
        }

        switch (type)
        {
            case NPCID.Demolitionist:
                projType = ProjectileID.Grenade; speed = 6f; damage = 20; attackDelay = 10; cooldown = 180; randExtra = 120; gravity = 16f; knockback = 7f; break;
            case NPCID.BestiaryGirl:
                projType = 880; speed = 24f; damage = 15; attackDelay = 1; cooldown = 15; randExtra = 10; knockback = 7f;
                if (npc.ShouldBestiaryGirlBeLycantrope()) { projType = 929; damage = (int)(damage * 1.5f); }
                break;
            case NPCID.DD2Bartender:
                projType = ProjectileID.Ale; speed = 6f; damage = 24; attackDelay = 10; cooldown = 120; randExtra = 60; gravity = 16f; knockback = 9f; break;
            case NPCID.Golfer:
                projType = 721; speed = 8f; damage = 15; attackDelay = 5; cooldown = 20; randExtra = 10; gravity = 16f; knockback = 9f; break;
            case NPCID.PartyGirl:
                projType = ProjectileID.PartyGirlGrenade; speed = 6f; damage = 30; attackDelay = 10; cooldown = 60; randExtra = 120; gravity = 16f; knockback = 6f; break;
            case NPCID.Merchant:
                projType = ProjectileID.ThrowingKnife; speed = 9f; damage = 12; attackDelay = 10; cooldown = 60; randExtra = 60; gravity = 16f; knockback = 1.5f; break;
            case NPCID.Angler:
                projType = ProjectileID.FrostDaggerfish; speed = 12f; damage = 10; attackDelay = 10; cooldown = 0; randExtra = 1; gravity = 16f; knockback = 3f; break;
            case NPCID.SkeletonMerchant:
                projType = ProjectileID.Bone; speed = 14f; damage = 14; attackDelay = 10; cooldown = 0; randExtra = 1; gravity = 16f; knockback = 3f; break;
            case NPCID.GoblinTinkerer:
                projType = ProjectileID.SpikyBall; speed = 5f; damage = 15; attackDelay = 10; cooldown = 60; randExtra = 60; gravity = 16f; knockback = 1f; break;
            case NPCID.Mechanic:
                projType = ProjectileID.MechanicWrench; speed = 10f; damage = 11; attackDelay = 1; cooldown = 30; randExtra = 30; knockback = 3.5f; break;
            case NPCID.Nurse:
                projType = ProjectileID.NurseSyringeHurt; speed = 8f; damage = 8; attackDelay = 1; cooldown = 15; randExtra = 10; gravity = 10f; knockback = 2f; break;
            case NPCID.SantaClaus:
                projType = ProjectileID.OrnamentFriendly; speed = 7f; damage = 22; attackDelay = 1; cooldown = 10; randExtra = 1; gravity = 10f; knockback = 2f; break;
        }

        if (IsTownLoaderReady())
        {
            NPCLoader.TownNPCAttackStrength(npc, ref damage, ref knockback);
            NPCLoader.TownNPCAttackCooldown(npc, ref cooldown, ref randExtra);
            NPCLoader.TownNPCAttackProj(npc, ref projType, ref attackDelay);
            NPCLoader.TownNPCAttackProjSpeed(npc, ref speed, ref gravity, ref randomOffset);
        }
        damage = ScaleTownDamage(damage, damageMult);

        npc.ai[1] -= 1f;
        npc.localAI[3] += 1f;
        if (targetIdx != -1)
            FaceTownTarget(ref s, npc, myCenter, GetWorldCenter(Main.npc[targetIdx]));

        if (npc.localAI[3] == attackDelay && projType > 0)
        {
            Vector3? dst = targetIdx != -1 ? GetWorldCenter(Main.npc[targetIdx]) : null;
            float grav = dst is { } d ? gravity * MathHelper.Clamp(Vector3.Distance(myCenter, d) * 16f / dangerRange, 0f, 1f) : 0f;
            float ai1 = type == NPCID.Mechanic ? npc.whoAmI : type == NPCID.SantaClaus ? Main.rand.Next(5) : 0f;
            float ai2 = type == NPCID.Mechanic ? npc.townNpcVariationIndex : 0f;
            int idx = SpawnTownProjectile(npc, in s, myCenter, dst, speed, grav, randomOffset, projType, damage, knockback, 0f, ai1, ai2, defaultUp: true);
            if (type == NPCID.Golfer && idx >= 0 && idx < Main.maxProjectiles)
                Main.projectile[idx].timeLeft = 480;
        }

        if (npc.ai[1] <= 0f)
            FinishTownAttack(npc, cooldown, randExtra);
    }

    private static void StepTownShoot(ref MobState s, NPC npc, Vector3 myCenter, int targetIdx,
        float targetDistPx, float damageMult)
    {
        int type = npc.type;
        int projType = 0, damage = 0, attackDelay = 0, cooldown = 0, randExtra = 0;
        float speed = 0f, knockback = 0f, gravity = 0f, randomOffset = 0f;
        bool inBetweenShots = false;
        if (NPCID.Sets.AttackTime[type] == npc.ai[1])
        {
            npc.frameCounter = 0.0;
            npc.localAI[3] = 0f;
        }

        switch (type)
        {
            case NPCID.ArmsDealer:
                projType = ProjectileID.Bullet; speed = 13f; damage = 24; cooldown = 14; randExtra = 4; knockback = 3f; attackDelay = 1; randomOffset = 0.5f;
                if (Main.hardMode)
                {
                    damage = 15;
                    if (npc.localAI[3] > attackDelay) { attackDelay = 10; inBetweenShots = true; }
                    if (npc.localAI[3] > attackDelay) { attackDelay = 20; inBetweenShots = true; }
                    if (npc.localAI[3] > attackDelay) { attackDelay = 30; inBetweenShots = true; }
                }
                break;
            case NPCID.Painter:
                projType = ProjectileID.PainterPaintball; speed = 10f; damage = Main.hardMode ? 10 : 8; cooldown = 10; randExtra = 1; knockback = 1.75f; attackDelay = 1; randomOffset = 0.5f;
                if (npc.localAI[3] > attackDelay) { attackDelay = 12; inBetweenShots = true; }
                if (npc.localAI[3] > attackDelay) { attackDelay = 24; inBetweenShots = true; }
                break;
            case NPCID.TravellingMerchant:
                projType = Main.hardMode ? ProjectileID.PulseBolt : ProjectileID.Bullet;
                speed = 13f; damage = Main.hardMode ? 30 : 24; cooldown = 12; randExtra = 5; knockback = 2f; attackDelay = 1; randomOffset = 0.2f;
                break;
            case NPCID.Guide:
                speed = 10f; attackDelay = 1; knockback = 2.75f; gravity = 4f; randomOffset = 0.7f;
                if (Main.hardMode) { projType = ProjectileID.FireArrow; damage = 14; cooldown = 15; randExtra = 10; }
                else { projType = ProjectileID.WoodenArrowFriendly; damage = 8; cooldown = 30; randExtra = 20; }
                break;
            case NPCID.WitchDoctor:
                projType = ProjectileID.PoisonDartBlowgun; speed = 14f; damage = 20; attackDelay = 1; cooldown = 10; randExtra = 1; knockback = 3f; gravity = 6f; randomOffset = 0.4f;
                break;
            case NPCID.Steampunker:
                projType = ProjectileID.GreenLaser; speed = 13f; damage = Main.hardMode ? 15 : 11; cooldown = 10; randExtra = 1; knockback = 2f; attackDelay = 1; randomOffset = 0.3f;
                if (npc.localAI[3] > attackDelay) { attackDelay = 8; inBetweenShots = true; }
                if (npc.localAI[3] > attackDelay) { attackDelay = 16; inBetweenShots = true; }
                break;
            case NPCID.Pirate:
                projType = ProjectileID.Bullet; speed = 14f; damage = 24; cooldown = 10; randExtra = 1; knockback = 2f; attackDelay = 1; randomOffset = 0.7f;
                if (npc.localAI[3] > attackDelay) { attackDelay = 16; inBetweenShots = true; }
                if (npc.localAI[3] > attackDelay) { attackDelay = 24; inBetweenShots = true; }
                if (npc.localAI[3] > attackDelay) { attackDelay = 32; inBetweenShots = true; }
                if (npc.localAI[3] > attackDelay) { attackDelay = 40; inBetweenShots = true; }
                if (npc.localAI[3] > attackDelay) { attackDelay = 48; inBetweenShots = true; }
                if (npc.localAI[3] == 0f && targetIdx != -1 && targetDistPx < NPCID.Sets.PrettySafe[type])
                {
                    randomOffset = 0.1f; projType = ProjectileID.CannonballFriendly; damage = 50; knockback = 10f; speed = 24f;
                }
                break;
            case NPCID.Cyborg:
                projType = Utils.SelectRandom(Main.rand, ProjectileID.RocketI, ProjectileID.ProximityMineI, ProjectileID.GrenadeI);
                attackDelay = 1;
                if (projType == ProjectileID.GrenadeI) { speed = 12f; damage = 30; cooldown = 30; randExtra = 10; knockback = 7f; randomOffset = 0.2f; }
                else if (projType == ProjectileID.ProximityMineI) { speed = 10f; damage = 25; cooldown = 10; randExtra = 1; knockback = 6f; randomOffset = 0.2f; }
                else { speed = 13f; damage = 20; cooldown = 20; randExtra = 10; knockback = 4f; randomOffset = 0.1f; }
                break;
        }

        if (IsTownLoaderReady())
        {
            NPCLoader.TownNPCAttackStrength(npc, ref damage, ref knockback);
            NPCLoader.TownNPCAttackCooldown(npc, ref cooldown, ref randExtra);
            NPCLoader.TownNPCAttackProj(npc, ref projType, ref attackDelay);
            NPCLoader.TownNPCAttackProjSpeed(npc, ref speed, ref gravity, ref randomOffset);
            NPCLoader.TownNPCAttackShoot(npc, ref inBetweenShots);
        }
        damage = ScaleTownDamage(damage, damageMult);

        npc.ai[1] -= 1f;
        npc.localAI[3] += 1f;
        if (targetIdx != -1)
            FaceTownTarget(ref s, npc, myCenter, GetWorldCenter(Main.npc[targetIdx]));

        if (npc.localAI[3] == attackDelay && projType > 0)
        {
            Vector3? dst = targetIdx != -1 ? GetWorldCenter(Main.npc[targetIdx]) : null;
            float ai1 = type == NPCID.Painter ? Main.rand.Next(12) / 6f : 0f;
            SpawnTownProjectile(npc, in s, myCenter, dst, speed, gravity, randomOffset, projType, damage, knockback, 0f, ai1);
            if (inBetweenShots && dst is { } d)
            {
                Vector3 to = d - myCenter;
                float dist = to.Length();
                float dirY = dist > 0.001f ? -to.Y / dist : 0f;
                if (dirY is >= -0.5f and <= 0.5f)
                    npc.ai[2] = dirY;
            }
        }

        if (npc.ai[1] <= 0f)
            FinishTownAttack(npc, cooldown, randExtra);
    }

    private static void StepNurseHeal(ref MobState s, NPC npc, Vector3 myCenter)
    {
        if (NPCID.Sets.AttackTime[npc.type] == npc.ai[1])
            npc.frameCounter = 0.0;
        npc.ai[1] -= 1f;
        npc.localAI[3] += 1f;
        int patientIdx = (int)npc.ai[2];
        bool valid = patientIdx >= 0 && patientIdx < Main.maxNPCs && Main.npc[patientIdx].active;
        if (valid)
            FaceTownTarget(ref s, npc, myCenter, GetWorldCenter(Main.npc[patientIdx]));

        if (npc.localAI[3] == 1f && valid)
        {
            NPC patient = Main.npc[patientIdx];
            if (patient == npc)
                SpawnPlacedTownProjectile(npc, npc.Center.X, npc.Center.Y - 2f, myCenter.Z, 0f, -8f, 0f,
                    ProjectileID.NurseSyringeHeal, 0, 0f, patientIdx);
            else
                SpawnTownProjectile(npc, in s, myCenter, GetWorldCenter(patient), 8f, 20f, 0f,
                    ProjectileID.NurseSyringeHeal, 0, 0f, patientIdx, defaultUp: true);
        }

        if (npc.ai[1] <= 0f)
        {
            npc.ai[0] = 0f;
            npc.ai[1] = 10 + Main.rand.Next(10);
            npc.ai[2] = 0f;
            npc.localAI[3] = 5 + Main.rand.Next(10);
            npc.netUpdate = true;
        }
    }

    private static void StepTownMagic(ref MobState s, NPC npc, Vector3 myCenter, int targetIdx,
        float dangerRange, float damageMult)
    {
        int type = npc.type;
        int projType = 0, damage = 0, attackDelay = 0, cooldown = 0, randExtra = 0;
        float speed = 0f, knockback = 0f, gravity = 0f, randomOffset = 0f, auraLight = 1f;
        if (NPCID.Sets.AttackTime[type] == npc.ai[1])
        {
            npc.frameCounter = 0.0;
            npc.localAI[3] = 0f;
        }

        switch (type)
        {
            case NPCID.Clothier:
                projType = ProjectileID.ClothiersCurse; speed = 10f; damage = 16; attackDelay = 30; cooldown = 20; randExtra = 15; knockback = 2f; randomOffset = 1f; break;
            case NPCID.Wizard:
                projType = ProjectileID.BallofFire; speed = 6f; damage = 18; attackDelay = 15; cooldown = 15; randExtra = 5; knockback = 3f; gravity = 20f; break;
            case NPCID.Truffle:
                projType = ProjectileID.TruffleSpore; damage = 40; attackDelay = 15; cooldown = 10; randExtra = 1; knockback = 3f;
                while (npc.localAI[3] > attackDelay) attackDelay += 15;
                break;
            case NPCID.Princess:
                projType = ProjectileID.PrincessWeapon; damage = Main.hardMode ? 20 : 15; attackDelay = 15; cooldown = 0; randExtra = 0; knockback = 3f;
                while (npc.localAI[3] > attackDelay) attackDelay += 10;
                break;
            case NPCID.Dryad:
                projType = ProjectileID.DryadsWardCircle; attackDelay = 24; cooldown = 10; randExtra = 1; knockback = 3f; break;
        }

        if (IsTownLoaderReady())
        {
            NPCLoader.TownNPCAttackStrength(npc, ref damage, ref knockback);
            NPCLoader.TownNPCAttackCooldown(npc, ref cooldown, ref randExtra);
            NPCLoader.TownNPCAttackProj(npc, ref projType, ref attackDelay);
            NPCLoader.TownNPCAttackProjSpeed(npc, ref speed, ref gravity, ref randomOffset);
            NPCLoader.TownNPCAttackMagic(npc, ref auraLight);
        }
        damage = ScaleTownDamage(damage, damageMult);

        npc.ai[1] -= 1f;
        npc.localAI[3] += 1f;
        if (targetIdx != -1)
            FaceTownTarget(ref s, npc, myCenter, GetWorldCenter(Main.npc[targetIdx]));

        if (npc.localAI[3] == attackDelay && projType > 0)
        {
            Vector3? dst = targetIdx != -1 ? GetWorldCenter(Main.npc[targetIdx]) : null;
            float grav = dst is { } d ? gravity * MathHelper.Clamp(Vector3.Distance(myCenter, d) * 16f / dangerRange, 0f, 1f) : 0f;
            if (type == NPCID.Wizard)
            {
                int count = Utils.SelectRandom(Main.rand, 1, 1, 1, 1, 2, 2, 3);
                for (int k = 0; k < count; k++)
                    SpawnTownProjectile(npc, in s, myCenter, dst, speed, grav, 3.4f, projType, damage, knockback, 0f, 0f, npc.townNpcVariationIndex);
            }
            else if (type is NPCID.Truffle or NPCID.Princess)
            {
                if (targetIdx != -1)
                {
                    NPC target = Main.npc[targetIdx];
                    float tz = GetZ(target);
                    Vector2 at = target.Center;
                    int tries = type == NPCID.Truffle ? 10 : 5;
                    for (int k = 0; k < tries; k++)
                    {
                        Vector2 cand = type == NPCID.Truffle
                            ? target.position - target.Size * 2f + target.Size * Utils.RandomVector2(Main.rand, 0f, 1f) * 5f
                            : target.position + target.Size * Utils.RandomVector2(Main.rand, 0f, 1f);
                        float cz = Math.Clamp(tz + (Main.rand.NextFloat() - 0.5f) * (type == NPCID.Truffle ? 4f : 1.5f), 0.5f, World3D.Depth - 0.5f);
                        if (!World3D.IsSolid((int)(cand.X / 16f), (int)(cand.Y / 16f), (int)cz))
                        {
                            at = cand;
                            tz = cz;
                            break;
                        }
                    }
                    SpawnPlacedTownProjectile(npc, at.X, at.Y, tz, 0f, 0f, 0f, projType, damage, knockback, 0f, 0f, npc.townNpcVariationIndex);
                }
            }
            else if (type == NPCID.Dryad)
            {
                SpawnPlacedTownProjectile(npc, npc.Center.X, npc.Center.Y - 2f, myCenter.Z, 0f, 0f, 0f,
                    projType, damage, knockback, 0f, npc.whoAmI, npc.townNpcVariationIndex);
            }
            else
            {
                SpawnTownProjectile(npc, in s, myCenter, dst, speed, grav, randomOffset, projType, damage, knockback);
            }
        }

        if (auraLight > 0f)
        {
            try
            {
                Vector3 light = npc.GetMagicAuraColor().ToVector3() * auraLight;
                Lighting.AddLight(npc.Center, light.X, light.Y, light.Z);
            }
            catch { }
        }

        if (npc.ai[1] <= 0f)
            FinishTownAttack(npc, cooldown, randExtra);
    }

    private static void StepTownMelee(ref MobState s, NPC npc, Vector3 myCenter, int targetIdx, float damageMult)
    {
        int type = npc.type;
        int damage = 0, itemW = 0, itemH = 0, cooldown = 0, randExtra = 0;
        float knockback = 0f;
        if (NPCID.Sets.AttackTime[type] == npc.ai[1])
        {
            npc.frameCounter = 0.0;
            npc.localAI[3] = 0f;
        }

        switch (type)
        {
            case NPCID.DyeTrader:
                damage = 11; itemW = itemH = 32; cooldown = 12; randExtra = 6; knockback = 4.25f; break;
            case NPCID.TaxCollector:
                damage = 9; itemW = itemH = 28; cooldown = 9; randExtra = 3; knockback = 3.5f;
                if (npc.GivenName == "Andrew") { damage *= 2; knockback *= 2f; }
                break;
            case NPCID.Stylist:
                damage = 10; itemW = itemH = 32; cooldown = 15; randExtra = 8; knockback = 5f; break;
            default:
                if (NPCID.Sets.IsTownPet[type])
                {
                    damage = 10; itemW = itemH = 32; cooldown = 15; randExtra = 8; knockback = 3f;
                }
                break;
        }

        if (IsTownLoaderReady())
        {
            NPCLoader.TownNPCAttackStrength(npc, ref damage, ref knockback);
            NPCLoader.TownNPCAttackCooldown(npc, ref cooldown, ref randExtra);
            NPCLoader.TownNPCAttackSwing(npc, ref itemW, ref itemH);
        }
        damage = ScaleTownDamage(damage, damageMult);

        npc.ai[1] -= 1f;
        if (targetIdx != -1)
            FaceTownTarget(ref s, npc, myCenter, GetWorldCenter(Main.npc[targetIdx]));

        if (itemW > 0 && itemH > 0)
        {
            int swingMax = NPCID.Sets.AttackTime[type] * 2;
            int dir = npc.spriteDirection == 0 ? 1 : npc.spriteDirection;
            Tuple<Vector2, float> swing = npc.GetSwingStats(swingMax, (int)npc.ai[1], dir, itemW, itemH);
            var itemRect = new Rectangle((int)swing.Item1.X, (int)swing.Item1.Y, itemW, itemH);
            if (dir == -1)
                itemRect.X -= itemW;
            itemRect.Y -= itemH;
            npc.TweakSwingStats(swingMax, (int)npc.ai[1], dir, ref itemRect);

            float hx = -MathF.Sin(s.Yaw), hz = -MathF.Cos(s.Yaw);
            int myPlayer = Main.myPlayer;
            for (int m = 0; m < Main.maxNPCs; m++)
            {
                NPC other = Main.npc[m];
                if (!other.active || other.immune[myPlayer] != 0 || other.dontTakeDamage || other.friendly || other.damage <= 0)
                    continue;
                Vector3 otherCenter = GetWorldCenter(other);
                Vector3 d = (otherCenter - myCenter) * 16f;
                float along = d.X * hx + d.Z * hz;
                float perp = MathF.Abs(-d.X * hz + d.Z * hx);
                if (perp > (npc.width + other.width) * 0.5f + 12f)
                    continue;
                var projected = new Rectangle(
                    (int)(npc.Center.X + dir * along - other.width * 0.5f),
                    (int)other.position.Y, other.width, other.height);
                if (!itemRect.Intersects(projected))
                    continue;
                if (!other.noTileCollide && !InSight(myCenter, otherCenter))
                    continue;

                other.SimpleStrikeNPC(damage, dir, false, knockback, noPlayerInteraction: true);
                other.netUpdate = true;
                other.immune[myPlayer] = (int)npc.ai[1] + 2;
                ApplyKnockback(other, new Vector3(hx * knockback * 1.5f, 4f, hz * knockback * 1.5f));
            }
        }

        if (npc.ai[1] <= 0f)
            FinishTownAttack(npc, cooldown, randExtra);
    }
}
