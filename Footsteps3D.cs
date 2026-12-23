using System;
using Terraria;
using Terraria.Audio;
using Terraria.ID;

namespace Terrarium3D;

// Material-aware footstep ticks while walking/sprinting on the ground in 3D mode.
public static class Footsteps3D
{
    private static float _stepTimer;

    public static void Reset() => _stepTimer = 0f;

    public static void Update(float dt, Player3D player, bool sprinting)
    {
        if (player == null || !player.OnGround || player.IsBootRunning)
            return;

        float vx = player.Velocity.X;
        float vz = player.Velocity.Z;
        if (vx * vx + vz * vz <= 0.8f)
            return;

        _stepTimer += dt;
        // Fast without Shift too (boots still below their run speed): use the quick cadence.
        float interval = sprinting || vx * vx + vz * vz > 11.5f * 11.5f ? 0.27f : 0.40f;
        if (_stepTimer < interval)
            return;

        _stepTimer = 0f;

        int tx = (int)MathF.Floor(player.Position.X);
        int ty = (int)MathF.Floor(-player.Position.Y) + 1;
        int z = (int)MathF.Floor(player.Position.Z);

        if (!World3D.TryGetTileType(tx, ty, z, out ushort tileType))
            return;

        try
        {
            if (IsWood(tileType))
            {
                // Muted low thud.
                SoundEngine.PlaySound(SoundID.Dig.WithPitchOffset(-0.35f).WithVolumeScale(0.18f));
            }
            else if (IsSoft(tileType))
            {
                // Soft dirt/grass/snow/sand scuff.
                float pitch = Main.rand.NextFloat(0.15f, 0.35f);
                SoundEngine.PlaySound(SoundID.Dig.WithPitchOffset(pitch).WithVolumeScale(0.12f));
            }
            else
            {
                // Stone/ores/bricks/cavern: slightly sharper tick.
                float pitch = Main.rand.NextFloat(-0.2f, 0.2f);
                SoundEngine.PlaySound(SoundID.Tink.WithPitchOffset(pitch).WithVolumeScale(0.14f));
            }
        }
        catch
        {
            // Footsteps are cosmetic; never let audio break the 3D loop.
        }
    }

    private static bool IsWood(ushort t) => t is TileID.WoodBlock or TileID.RichMahogany or TileID.Ebonwood
        or TileID.Shadewood or TileID.Pearlwood or TileID.BorealWood or TileID.PalmWood or TileID.AshWood
        or TileID.SpookyWood or TileID.DynastyWood or TileID.LivingWood or TileID.LivingMahogany
        or TileID.Platforms;

    private static bool IsSoft(ushort t) => t is TileID.Dirt or TileID.Grass or TileID.JungleGrass
        or TileID.HallowedGrass or TileID.MushroomGrass or TileID.CorruptGrass or TileID.CrimsonGrass
        or TileID.AshGrass or TileID.SnowBlock or TileID.Sand or TileID.Ebonsand or TileID.Pearlsand
        or TileID.Crimsand or TileID.Mud or TileID.ClayBlock;
}