using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace Terrarium3D;

// Vanilla's doors and tall gates for mobs moved in 3D. They stand in the doorway
// layers (HomeZ +/- 1). Mobs that 3D steers run no vanilla AI, so the rules of
// AI_003 (fighters) and AI_007 (townsfolk) are repeated here; walkers on vanilla's
// AI (Enemy3D.Ranged.cs) use vanilla's own.
public static partial class Enemy3D
{
    private const float DoorProbe = 1.2f * 16f; // as far ahead as steering looks for walls

    private static float WalkerHalfWidth(NPC npc) => Math.Clamp(npc.width / 32f, 0.28f, 1.25f);

    private static bool UsesDoorsAsTownsfolk(NPC npc) => npc.townNPC || NPCID.Sets.AllowDoorInteraction[npc.type];

    private static bool UsesDoors(NPC npc)
        => UsesDoorsAsTownsfolk(npc) || (npc.aiStyle == NPCAIStyleID.Fighter && !LeavesDoorsAlone(npc.type));

    // AI_003's list of fighters that never touch a door.
    private static bool LeavesDoorsAlone(int type)
        => type is 47 or 67 or (>= 109 and <= 111) or 120 or 163 or 164 or 166 or 168 or 199 or 206
            or (>= 214 and <= 220) or 226 or 239 or 243 or 251 or 257 or 258 or (>= 290 and <= 293)
            or (>= 305 and <= 309) or 343 or (>= 348 and <= 351) or (>= 379 and <= 383) or 386 or 391
            or 409 or 411 or 415 or 419 or (>= 424 and <= 428) or (>= 430 and <= 436) or (>= 449 and <= 452)
            or 464 or 466 or (>= 468 and <= 471) or (>= 480 and <= 482) or (>= 494 and <= 506) or 508 or 520
            or (>= 524 and <= 530) or 532 or 580 or 582 or 591 or 624 or 631;

    // AI_003's list of those that only knock, except during a blood moon.
    private static bool OnlyKnocks(int type)
        => type is 3 or 21 or 44 or 77 or 132 or 161 or 167 or (>= 186 and <= 189) or 196 or 197
            or (>= 200 and <= 203) or 223 or (>= 319 and <= 324) or 331 or 332 or 430
            or (>= 449 and <= 452) or 481 or 590 or 635;

    private static bool OnDoorway(in MobState s, float halfW)
        => s.Pos.Z + halfW > World3D.HomeZ - 1 && s.Pos.Z - halfW < World3D.HomeZ + 2;

    // A closed door or tall gate within `reach` px ahead of a mob that uses them.
    private static bool DoorAhead(in MobState s, NPC npc, float reach, out int x, out int y)
    {
        x = y = 0;
        float headX = -MathF.Sin(s.Yaw);
        if (MathF.Abs(headX) <= 0.1f || !OnDoorway(s, WalkerHalfWidth(npc)) || !UsesDoors(npc))
            return false;
        x = (int)MathF.Floor(s.Pos.X + MathF.Sign(headX) * reach / 16f);
        y = (int)MathF.Floor(-s.Pos.Y - 15f / 16f) - 1; // vanilla's row: the door's middle
        if (!WorldGen.InWorld(x, y, 5))
            return false;
        Tile tile = Main.tile[x, y];
        return tile.HasUnactuatedTile && (TileLoader.IsClosedDoor(tile) || tile.TileType == TileID.TallGateClosed);
    }

    private static void UseDoors(ref MobState s, NPC npc)
    {
        if (s.ShutDoor)
            ShutBehind(ref s, npc);
        if (!s.OnGround)
            return;
        // Vanilla reaches 15 px from the centre; a wide body stops short of that.
        if (!DoorAhead(s, npc, MathF.Max(15f, WalkerHalfWidth(npc) * 16f + 2f), out int x, out int y))
        {
            s.DoorTimer = s.DoorHits = 0;
            return;
        }
        int direction = MathF.Sign(-MathF.Sin(s.Yaw));
        bool gate = Main.tile[x, y].TileType == TileID.TallGateClosed;
        if (UsesDoorsAsTownsfolk(npc))
        {
            bool hurried = Main.raining || !Main.dayTime || Main.eclipse || Main.slimeRain;
            if ((hurried || Main.rand.NextBool(10))
                && (gate ? Gate(x, y, closing: false) : OpenDoorAt(x, y, direction) || OpenDoorAt(x, y, -direction)))
            {
                s.ShutDoor = true;
                (s.DoorX, s.DoorY) = (x, y);
            }
            return;
        }
        if (++s.DoorTimer < 60)
            return;
        s.DoorTimer = 0;
        int type = npc.type;
        bool graveyard = Main.LocalPlayer.ZoneGraveyard && Main.rand.NextBool(60);
        if ((!Main.bloodMoon || Main.getGoodWorld) && !graveyard && OnlyKnocks(type))
            s.DoorHits = 0;
        s.DoorHits += (gate ? 2 : 5) + (type == NPCID.GoblinThief ? 1 : type is 31 or 294 or 295 or 296 ? 6 : 0);
        WorldGen.KillTile(x, y, fail: true); // the knock
        if (s.DoorHits < 10 && type != NPCID.Butcher)
            return;
        s.DoorHits = 10;
        if (type == NPCID.GoblinPeon)
            BreakDoor(x, y);
        else if (gate)
            Gate(x, y, closing: false);
        else
            OpenDoorAt(x, y, direction);
    }

    // AI_007: a townsperson shuts what it opened once past it.
    private static void ShutBehind(ref MobState s, NPC npc)
    {
        float x = s.Pos.X, y = -s.Pos.Y - npc.height / 32f;
        if (MathF.Abs(x - s.DoorX) <= 2f)
            return;
        Tile tile = Main.tile[s.DoorX, s.DoorY];
        bool gate = tile.TileType == TileID.TallGateOpen;
        if (!gate && TileLoader.CloseDoorID(tile) < 0)
            s.ShutDoor = false;
        else if ((gate ? Gate(s.DoorX, s.DoorY, closing: true) : CloseDoorAt(s.DoorX, s.DoorY))
            || MathF.Abs(x - s.DoorX) > 4f || MathF.Abs(y - s.DoorY) > 4f)
            s.ShutDoor = false;
    }

    // Through World3D, so the voxels and the mesh follow the 2D map. Each edit has its
    // own method so that its closure is only allocated when a door actually moves.
    private static bool OpenDoorAt(int x, int y, int direction)
    {
        bool done = false;
        World3D.EditTiles(x, y, () => done = WorldGen.OpenDoor(x, y, direction));
        return done;
    }

    private static bool CloseDoorAt(int x, int y)
    {
        bool done = false;
        World3D.EditTiles(x, y, () => done = WorldGen.CloseDoor(x, y));
        return done;
    }

    private static bool Gate(int x, int y, bool closing)
    {
        bool done = false;
        World3D.EditTiles(x, y, () => done = WorldGen.ShiftTallGate(x, y, closing));
        return done;
    }

    private static void BreakDoor(int x, int y) => World3D.EditTiles(x, y, () => WorldGen.KillTile(x, y));
}
