using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace Terrarium3D;

// Depth for vanilla projectiles while 3D is active. Terraria keeps simulating X/Y
// (AI, gravity, bouncing, piercing, lifetime); this adds Z and a Z velocity beside
// it, answers tile queries from the voxel layer the projectile is on, and lets a
// hostile one touch the player only when they also overlap in depth.
// Grappling hooks and bobbers are never touched. 2D mode falls through to vanilla.
public static class Projectile3D
{
    private struct State
    {
        public bool Set;    // depth known for the projectile now in this slot
        public bool Npc;    // fired by an NPC or its shot: only these aim or home in Z
        public bool Aim;    // point it at the player in 3D on its first tick
        public bool Homing; // vanilla AI turns it toward the player, so Z follows too
        public float Z;     // tiles
        public float Vz;    // px per update, like Projectile.velocity
        public float Turn;  // px per update, the homing strength seen in X/Y
        public float HeadingX, HeadingZ; // Drifts(): the plane its AI runs in
    }

    private const float AimCone = 0.707f;   // cos 45: beyond that the shot was not meant for the player
    private const float FollowSpeed = 0.25f; // tiles per tick, for minions and pets

    private static readonly State[] States = new State[Main.maxProjectiles + 1];
    private static int _moving = -1; // slot inside Projectile.Update right now
    private static bool _blockedZ;   // its Z step this tick ran into a voxel

    public static void Reset()
    {
        Array.Clear(States, 0, States.Length);
        _moving = -1;
        _blockedZ = false;
    }

    // The projectile the 3D update is moving right now, and its depth speed.
    internal static bool Moving(Projectile p) => _moving >= 0 && Main.projectile[_moving] == p;
    internal static ref float MovingVz => ref States[_moving].Vz;
    internal static ref float MovingZ => ref States[_moving].Z;

    private static bool In3D
        => TerrariumSystem.Active3D && !Main.gameMenu && Main.netMode == NetmodeID.SinglePlayer;

    private static float HomeZ => World3D.HomeZ + 0.5f;

    // Hooks belong to Grapple3D. A bobber looks for water on the vanilla slice, so it stays there.
    private static bool Untouched(Projectile p)
        => p.aiStyle == ProjAIStyleID.Hook || Main.projHook[p.type] || p.bobber;

    private static bool Owns(Projectile p)
        => p.whoAmI >= 0 && p.whoAmI < States.Length && Main.projectile[p.whoAmI] == p && !Untouched(p);

    private static bool Friendly(Projectile p)
        => p.friendly && !p.hostile && p.owner == Main.myPlayer;

    public static float GetZ(Projectile p)
    {
        if (!Owns(p))
            return HomeZ;
        return States[p.whoAmI].Set ? States[p.whoAmI].Z : Default(p).Z;
    }

    // Depth speed, in px per update like Projectile.velocity.
    internal static float GetVz(Projectile p) => Owns(p) && States[p.whoAmI].Set ? States[p.whoAmI].Vz : 0f;

    private static State Default(Projectile p)
        => new() { Set = true, Z = Friendly(p) ? TerrariumSystem.Player.Position.Z : HomeZ };

    // How to draw its sprite on a camera-facing quad: vanilla's rotation and flip,
    // turned so it points along the 3D travel as this camera sees it.
    // `angle` is clockwise on screen, like Projectile.rotation.
    public static void GetSpritePose(Projectile p, Vector3 right, out float angle, out bool flip)
    {
        angle = 0f;
        flip = false;
        if (!Owns(p))
            return;
        angle = p.rotation;
        flip = p.spriteDirection == -1;
        Vector2 v = p.velocity;
        float vz = States[p.whoAmI].Set ? States[p.whoAmI].Vz : 0f;
        float across = v.X * right.X + vz * right.Z; // px/tick to the camera's right
        if (p.minion || Main.projPet[p.type])
        {
            flip ^= across * v.X < 0f; // they stay upright; only mirror them
            return;
        }
        if (p.rotation == 0f || (v == Vector2.Zero && vz == 0f))
            return;
        // Coming straight at the camera there is no screen direction to point in.
        if (across * across + v.Y * v.Y < 0.04f * (v.LengthSquared() + vz * vz))
            return;
        angle += MathF.Atan2(v.Y, across) - MathF.Atan2(v.Y, v.X);
    }

    // NewProjectile: the slot forgets its last owner and takes the source's depth.
    private static void Spawned(IEntitySource source, int slot)
    {
        States[slot] = default;
        Enemy3D.ForgetHand(slot);
        if (!In3D)
            return;
        Projectile p = Main.projectile[slot];
        p.whoAmI = slot; // vanilla only sets it on the first update
        if (Untouched(p))
            return;
        var s = new State { Set = true, Z = HomeZ }; // traps, falling tiles, the world itself
        Entity entity = (source as EntitySource_Parent)?.Entity ?? (source as EntitySource_TileInteraction)?.Entity;
        switch (entity)
        {
            case NPC npc:
                s.Npc = true;
                // Shot by vanilla's swung AI: already aimed, only needs swinging back.
                if (Enemy3D.PlaceShot(npc, p, out float z, out float vz))
                {
                    s.Z = z;
                    s.Vz = vz;
                    break;
                }
                s.Z = Enemy3D.GetZ(npc);
                s.Aim = source is not EntitySource_Death && npc.life > 0; // death bursts have no aim
                break;
            case Projectile parent when parent != p:
                s.Z = GetZ(parent);
                // An orb or sentry standing still fires; a moving shot splitting does not aim.
                s.Npc = Owns(parent) && States[parent.whoAmI].Npc;
                s.Aim = s.Npc && parent.velocity.LengthSquared() < 1f;
                break;
            case Player:
                s.Z = TerrariumSystem.Player.Position.Z;
                break;
        }
        States[slot] = s;
    }

    // Turns vanilla's X/Y shot at the player into the same speed toward the 3D
    // position. Spread and gravity lead stay as an elevation offset.
    private static void Aim(Projectile p, ref State s)
    {
        if (!p.hostile)
            return;
        Vector2 v = p.velocity;
        float speed = v.Length();
        Vector2 target = Main.player[Main.myPlayer].Center, from = p.Center;
        float dx = target.X - from.X, up = from.Y - target.Y;
        float flat = MathF.Sqrt(dx * dx + up * up);
        if (!(speed >= 1f) || flat < 0.01f || (v.X * dx - v.Y * up) < AimCone * speed * flat)
            return;

        float dz = (TerrariumSystem.Player.Position.Z - s.Z) * 16f;
        float run = MathF.Sqrt(dx * dx + dz * dz); // horizontal distance in X/Z
        float along = v.X * (dx >= 0f ? 1f : -1f);
        float pitch;
        if (MathF.Abs(dx) > 32f && along > 0.25f * MathF.Abs(v.Y))
        {
            // Lead is a height per tile of distance (vanilla's arrows use 0.1).
            float lead = -v.Y / along - up / MathF.Abs(dx);
            pitch = MathF.Atan(up / run + lead);
        }
        else
            pitch = MathF.Atan2(up, run) + MathF.Atan2(-v.Y, along) - MathF.Atan2(up, MathF.Abs(dx));
        float level = run < 0.01f ? 0f : speed * MathF.Cos(pitch);
        p.velocity = new Vector2(run < 0.01f ? 0f : level * dx / run, -speed * MathF.Sin(pitch));
        s.Vz = run < 0.01f ? 0f : level * dz / run;
    }

    // Shots that drift after the player without ever turning sharply: AfterAI cannot
    // see that in X/Y, so their AI runs in the plane through them and the player.
    private static bool Drifts(Projectile p)
        => p.type is ProjectileID.DesertDjinnCurse or ProjectileID.DandelionSeed
            || p.type == ProjectileID.SharknadoBolt && p.ai[1] > 0f; // the one that follows; it turns at once

    private static void Drift(On_Projectile.orig_VanillaAI orig, Projectile p, ref State s)
    {
        var at = new Vector3(p.Center.X / 16f, -p.Bottom.Y / 16f, s.Z);
        Vector2 real = Enemy3D.EnterPlane(p, at, p.Center.X, ref s.HeadingX, ref s.HeadingZ);
        float along = p.velocity.X * s.HeadingX + s.Vz * s.HeadingZ;
        var across = new Vector2(p.velocity.X - along * s.HeadingX, s.Vz - along * s.HeadingZ);
        p.velocity.X = along;
        try { orig(p); }
        finally { Enemy3D.LeavePlane(real); }
        across *= 0.9f; // the speed across the plane is not vanilla's to see: let it die out
        float after = p.velocity.X;
        p.velocity.X = after * s.HeadingX + across.X;
        s.Vz = after * s.HeadingZ + across.Y;
    }

    // Whatever vanilla AI did to the horizontal speed, Z gets too.
    private static void AfterAI(Projectile p, ref State s, Vector2 before)
    {
        if (!p.hostile)
            return;
        if (p.type == ProjectileID.Skull) return; // homed in Enemy3D.SkullAI
        if (Enemy3D.IsPlacedHand(p)) return; // turned in Enemy3D.HandAI
        Vector2 after = p.velocity;
        if (after == Vector2.Zero)
        {
            if (before != Vector2.Zero)
                s.Vz = 0f;
            return;
        }
        if (before == Vector2.Zero)
        {
            if (s.Npc)
                Aim(p, ref s); // launched from rest
            return;
        }
        float cross = before.X * after.Y - before.Y * after.X;
        float lengths = before.Length() * after.Length();
        Vector2 to = Main.player[Main.myPlayer].Center - p.Center;
        if (MathF.Abs(cross) <= 0.001f * lengths && Vector2.Dot(before, after) > 0f)
            s.Vz *= after.Length() / before.Length();
        else
        {
            bool drag = MathF.Abs(after.X) < MathF.Abs(before.X) && after.X * before.X >= 0f;
            float gain = (after.X - before.X) * (to.X >= 0f ? 1f : -1f);
            bool turned = Vector2.Dot(after, to) / after.Length() > Vector2.Dot(before, to) / before.Length();
            if (s.Npc && !drag && turned && gain > 0.02f)
            {
                float change = (after - before).Length();
                if (change > 0.5f * after.Length())
                    Aim(p, ref s); // a fresh shot, not a steer
                else
                {
                    s.Homing = true;
                    s.Turn = MathF.Max(s.Turn, change);
                }
            }
            else if (drag && MathF.Abs(before.X) > 0.5f)
                s.Vz *= after.X / before.X;
        }
        if (s.Homing)
        {
            float dz = (TerrariumSystem.Player.Position.Z - s.Z) * 16f;
            float distance = MathF.Sqrt(to.LengthSquared() + dz * dz);
            if (distance > 0.01f)
                s.Vz += Math.Clamp(after.Length() * dz / distance - s.Vz, -s.Turn, s.Turn);
        }
    }

    // Friendly hits stay as vanilla decides them in X/Y; this is where they are
    // drawn and what they collide with. Minions go to their target's depth.
    private static void Follow(Projectile p, ref State s)
    {
        if (!Friendly(p))
            return;
        float player = TerrariumSystem.Player.Position.Z;
        if (p.minion || Main.projPet[p.type])
        {
            float goal = player;
            if (p.minion && Target(p) is { } npc)
                goal = Enemy3D.GetZ(npc);
            s.Z += Math.Clamp(goal - s.Z, -FollowSpeed, FollowSpeed);
        }
        else if (p.ownerHitCheck || p.aiStyle is ProjAIStyleID.Spear or ProjAIStyleID.Drill or ProjAIStyleID.HeldProjectile)
            s.Z = player; // held in the hand
    }

    private static NPC Target(Projectile p)
    {
        Player owner = Main.player[p.owner];
        if (owner.HasMinionAttackTargetNPC)
            return Main.npc[owner.MinionAttackTargetNPC];
        NPC best = null;
        float nearest = 800f * 800f;
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC npc = Main.npc[i];
            if (!npc.active || npc.friendly || npc.dontTakeDamage || npc.damage <= 0)
                continue;
            float d = Vector2.DistanceSquared(npc.Center, p.Center);
            if (d < nearest)
            {
                nearest = d;
                best = npc;
            }
        }
        return best;
    }

    // ---- damage ----

    private static bool TouchesPlayer(Projectile p)
    {
        float half = Math.Max(0.25f, Enemy3D.ShotDepth(p) / 32f); // explosions grow in Z too
        return MathF.Abs(GetZ(p) - TerrariumSystem.Player.Position.Z) <= Player3D.HalfWidth + half;
    }

    // ---- movement and voxels ----

    private static float WetScale(Projectile p)
        => !p.wet ? 1f : p.honeyWet ? 0.25f : p.shimmerWet ? 0.375f : 0.5f;

    // True when the moving projectile is on a layer other than vanilla's own.
    private static bool OffSlice(out int layer)
    {
        layer = _moving < 0 ? World3D.HomeZ : (int)MathF.Floor(States[_moving].Z);
        return layer != World3D.HomeZ;
    }

    private static bool OffSlice(Projectile p, out int layer)
    {
        layer = (int)MathF.Floor(GetZ(p));
        return In3D && layer != World3D.HomeZ;
    }

    // Stops the Z step short of a solid layer; TileCollision then reports a wall,
    // so vanilla bounces, sticks or dies exactly as it would against a side wall.
    private static void BlockZ(Projectile p, ref State s)
    {
        float next = s.Z + s.Vz * WetScale(p) / 16f;
        int from = (int)MathF.Floor(s.Z), to = (int)MathF.Floor(next);
        if (from == to)
            return;
        int width = Math.Min(p.width, 16), height = Math.Min(p.height, 16);
        Vector2 box = p.Center - new Vector2(width, height) * 0.5f;
        if (Overlaps(box, width, height, from, false))
            return; // already inside: vanilla lets it out
        int step = Math.Sign(to - from);
        for (int layer = from + step; layer != to + step; layer += step)
        {
            if (!Overlaps(box, width, height, layer, false))
                continue;
            s.Z = step > 0 ? layer - 0.01f : layer + 1.01f;
            _blockedZ = true;
            return;
        }
    }

    internal static bool Overlaps(Vector2 position, int width, int height, int z, bool platforms)
    {
        int x1 = (int)MathF.Ceiling((position.X + width) / 16f) - 1;
        int y1 = (int)MathF.Ceiling((position.Y + height) / 16f) - 1;
        for (int x = (int)MathF.Floor(position.X / 16f); x <= x1; x++)
            for (int y = (int)MathF.Floor(position.Y / 16f); y <= y1; y++)
                if (World3D.IsSolid(x, y, z) || (platforms && World3D.IsPlatform(x, y, z)))
                    return true;
        return false;
    }

    // Collision.TileCollision over one voxel layer: full cubes and one-way platforms.
    private static Vector2 VoxelTileCollision(Vector2 position, Vector2 velocity, int width, int height,
        bool fallThrough, bool fall2, int gravDir, int z)
    {
        Collision.up = false;
        Collision.down = false;
        Vector2 result = velocity, next = position + velocity;
        int x0 = Math.Clamp((int)(position.X / 16f) - 1, 0, Main.maxTilesX - 1);
        int x1 = Math.Clamp((int)((position.X + width) / 16f) + 2, 0, Main.maxTilesX - 1);
        int y0 = Math.Clamp((int)(position.Y / 16f) - 1, 0, Main.maxTilesY - 1);
        int y1 = Math.Clamp((int)((position.Y + height) / 16f) + 2, 0, Main.maxTilesY - 1);
        int sideX = -1, sideY = -1, landX = -1, landY = -1;
        float floor = (y1 + 3) * 16;
        for (int x = x0; x < x1; x++)
        {
            for (int y = y0; y < y1; y++)
            {
                float left = x * 16, roof = y * 16;
                if (!(next.X + width > left && next.X < left + 16f && next.Y + height > roof && next.Y < roof + 16f))
                    continue; // only cells the projectile would be inside: a solid read can allocate
                bool solid = World3D.IsSolid(x, y, z), top = !solid && World3D.IsPlatform(x, y, z);
                if (!solid && !top)
                    continue;
                if (position.Y + height <= roof)
                {
                    Collision.down = true;
                    if ((!(top && fallThrough) || !(velocity.Y <= 1f || fall2)) && floor > roof)
                    {
                        landX = x;
                        landY = y;
                        if (landX != sideX)
                        {
                            result.Y = roof - (position.Y + height) + (gravDir == -1 ? -0.01f : 0f);
                            floor = roof;
                        }
                    }
                }
                else if (top)
                    continue;
                else if (position.X + width <= left)
                {
                    sideX = x;
                    sideY = y;
                    if (sideY != landY)
                        result.X = left - (position.X + width);
                    if (landX == sideX)
                        result.Y = velocity.Y;
                }
                else if (position.X >= left + 16f)
                {
                    sideX = x;
                    sideY = y;
                    if (sideY != landY)
                        result.X = left + 16f - position.X;
                    if (landX == sideX)
                        result.Y = velocity.Y;
                }
                else if (position.Y >= roof + 16f)
                {
                    Collision.up = true;
                    landX = x;
                    landY = y;
                    result.Y = roof + 16f - position.Y + (gravDir == 1 ? 0.01f : 0f);
                    if (landY == sideY)
                        result.X = velocity.X;
                }
            }
        }
        return result;
    }

    private static bool VoxelSolidTiles(int startX, int endX, int startY, int endY, int z, bool platforms)
    {
        for (int x = startX; x <= endX; x++)
            for (int y = startY; y <= endY; y++)
                if (World3D.IsSolid(x, y, z) || (platforms && World3D.IsPlatform(x, y, z)))
                    return true;
        return false;
    }

    // ---- hooks on the vanilla code ----

    private static void OnUpdate(On_Projectile.orig_Update orig, Projectile self, int i)
    {
        if (!self.active)
        {
            States[i].Set = false;
            orig(self, i);
            return;
        }
        if (!In3D || Main.projectile[i] != self || Untouched(self))
        {
            orig(self, i);
            return;
        }
        ref State s = ref States[i];
        if (!s.Set)
            s = Default(self);
        if (s.Aim)
        {
            s.Aim = false;
            self.whoAmI = i;
            Aim(self, ref s);
        }
        int outer = _moving;
        _moving = i;
        try { orig(self, i); }
        finally
        {
            _moving = outer;
            _blockedZ = false;
        }
        if (self.active)
            Follow(self, ref s);
    }

    private static void OnVanillaAI(On_Projectile.orig_VanillaAI orig, Projectile self)
    {
        if (_moving < 0 || Main.projectile[_moving] != self)
        {
            orig(self);
            return;
        }
        ref State s = ref States[_moving];
        if (s.Npc && self.hostile && Drifts(self))
        {
            Drift(orig, self, ref s);
            return;
        }
        Vector2 before = self.velocity;
        orig(self);
        if (self.active)
            AfterAI(self, ref s, before);
    }

    private static void OnHandleMovement(On_Projectile.orig_HandleMovement orig, Projectile self,
        Vector2 wetVelocity, out int overrideWidth, out int overrideHeight)
    {
        if (_moving < 0 || Main.projectile[_moving] != self)
        {
            orig(self, wetVelocity, out overrideWidth, out overrideHeight);
            return;
        }
        int slot = _moving;
        ref State s = ref States[slot];
        _blockedZ = false;
        if (s.Vz != 0f && self.tileCollide)
            BlockZ(self, ref s);
        Vector2 before = self.velocity;
        orig(self, wetVelocity, out overrideWidth, out overrideHeight);
        if (_blockedZ)
        {
            _blockedZ = false;
            if (self.active && self.velocity != Vector2.Zero)
            {
                // Vanilla answered as if the wall were in X: give that answer to Z.
                if (MathF.Abs(before.X) > 0.01f)
                {
                    float response = self.velocity.X / before.X;
                    if (response < 1f)
                        s.Vz *= response;
                }
                else
                    s.Vz *= -0.5f;
                self.velocity.X = before.X;
            }
        }
        if (self.velocity == Vector2.Zero && before != Vector2.Zero)
            s.Vz = 0f;
    }

    private static void OnUpdatePosition(On_Projectile.orig_UpdatePosition orig, Projectile self, Vector2 wetVelocity)
    {
        Vector2 before = self.position;
        orig(self, wetVelocity);
        if (_moving < 0 || Main.projectile[_moving] != self || _blockedZ)
            return;
        ref State s = ref States[_moving];
        // Vines, held beams and the like never move by their velocity.
        if (self.position != before || self.velocity == Vector2.Zero)
            s.Z = Math.Clamp(s.Z + s.Vz * WetScale(self) / 16f, 0f, World3D.Depth - 0.01f);
    }

    private static int OnNewProjectile(On_Projectile.orig_NewProjectile_IEntitySource_float_float_float_float_int_int_float_int_float_float_float orig,
        IEntitySource source, float x, float y, float speedX, float speedY, int type, int damage, float knockBack,
        int owner, float ai0, float ai1, float ai2)
    {
        int slot = orig(source, x, y, speedX, speedY, type, damage, knockBack, owner, ai0, ai1, ai2);
        if (slot >= 0 && slot < Main.maxProjectiles)
            Spawned(source, slot);
        return slot;
    }

    internal static void InstallHooks()
    {
        On_Projectile.NewProjectile_IEntitySource_float_float_float_float_int_int_float_int_float_float_float += OnNewProjectile;
        On_Projectile.Update += OnUpdate;
        // Not AI(): it is small enough to be inlined into an Update hook compiled before
        // this one (Grapple3D has one), which left the hook dead.
        On_Projectile.VanillaAI += OnVanillaAI;
        On_Projectile.VanillaAI += Enemy3D.SkullAI;
        On_NPC.StrikeNPC_HitInfo_bool_bool += Enemy3D.StrikeBrain;
        On_Projectile.HandleMovement += OnHandleMovement;
        On_Projectile.UpdatePosition += OnUpdatePosition;

        // Every hostile hit on the player asks Colliding first, before any side effect.
        On_Projectile.Colliding += (orig, self, mine, target) =>
            self.type == ProjectileID.DeerclopsIceSpike && self.hostile && In3D && Owns(self)
                && target == Main.player[Main.myPlayer].getRect() ? Enemy3D.SpikeTouches(self) :
            !(self.hostile && In3D && Owns(self) && target == Main.player[Main.myPlayer].getRect() && !TouchesPlayer(self))
            && orig(self, mine, target);
        // Your own bombs skip Colliding.
        On_Projectile.BombsHurtPlayers += (orig, self, area, j) =>
        {
            if (In3D && Owns(self) && j == Main.myPlayer && !TouchesPlayer(self))
                return;
            orig(self, area, j);
        };

        On_Collision.TileCollision += (orig, position, velocity, width, height, fallThrough, fall2, gravDir) =>
        {
            Vector2 result = OffSlice(out int z)
                ? VoxelTileCollision(position, velocity, width, height, fallThrough, fall2, gravDir, z)
                : orig(position, velocity, width, height, fallThrough, fall2, gravDir);
            if (_blockedZ)
                result.X = MathF.Abs(velocity.X) > 0.001f ? 0f : 0.001f;
            return result;
        };
        On_Collision.SlopeCollision += (orig, position, velocity, width, height, gravity, fall) =>
            OffSlice(out _) ? new Vector4(position.X, position.Y, velocity.X, velocity.Y)
                : orig(position, velocity, width, height, gravity, fall);
        On_Collision.SolidCollision_Vector2_int_int += (orig, position, width, height) =>
            OffSlice(out int z) ? Overlaps(position, width, height, z, false) : orig(position, width, height);
        On_Collision.SolidCollision_Vector2_int_int_bool += (orig, position, width, height, tops) =>
            OffSlice(out int z) ? Overlaps(position, width, height, z, tops) : orig(position, width, height, tops);
        On_Collision.SolidTiles_int_int_int_int += (orig, x0, x1, y0, y1) =>
            OffSlice(out int z) ? VoxelSolidTiles(x0, x1, y0, y1, z, false) : orig(x0, x1, y0, y1);
        On_Collision.SolidTiles_int_int_int_int_bool += (orig, x0, x1, y0, y1, tops) =>
            OffSlice(out int z) ? VoxelSolidTiles(x0, x1, y0, y1, z, tops) : orig(x0, x1, y0, y1, tops);

        // Nothing on another layer may press plates, cut pots or dig the vanilla slice.
        On_Collision.SwitchTiles_Entity_Vector2_int_int_Vector2_int += (orig, entity, position, width, height, old, kind) =>
            !(entity is Projectile p && OffSlice(p, out _)) && orig(entity, position, width, height, old, kind);
        On_Projectile.CanCutTiles += (orig, self) => !OffSlice(self, out _) && orig(self);
        On_Projectile.ExplodeCrackedTiles += (orig, self, spot, radius, x0, x1, y0, y1) =>
        {
            if (!OffSlice(self, out _))
                orig(self, spot, radius, x0, x1, y0, y1);
        };
        On_Projectile.ExplodeTiles += (orig, self, spot, radius, x0, x1, y0, y1, walls) =>
        {
            if (OffSlice(self, out int z))
                World3D.CarveSphereCrater((int)(spot.X / 16f), (int)(spot.Y / 16f), z, radius);
            else
                orig(self, spot, radius, x0, x1, y0, y1, walls);
        };
    }
}

public class Projectile3DSystem : ModSystem
{
    public override void Load() => Projectile3D.InstallHooks();
    public override void OnWorldLoad() => Projectile3D.Reset();
    public override void OnWorldUnload() => Projectile3D.Reset();
}
