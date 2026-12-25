using Microsoft.Xna.Framework;

namespace Terrarium3D;

/// <summary>
/// Clean hook surface used by the optional TerrariumDevTools sandbox mod
/// (and automated QA/showcase runs) without cluttering normal survival play.
/// </summary>
public static class SandboxHooks
{
    public static bool GodMode { get; set; }
    public static bool FlyMode { get; set; }
    public static bool InstantMine { get; set; }

    // Mining & tree-chopping progress exposed for 3D crack & tree-shake visuals.
    public static bool HasMiningTarget { get; set; }
    public static int MiningTx { get; set; }
    public static int MiningTy { get; set; }
    public static int MiningZ { get; set; }
    public static float MiningProgress { get; set; } // 0..1
    public static uint MiningHitTick { get; set; }   // Main.GameUpdateCount of the last hit

    // Tree chop shake feedback for Renderer3D.
    public static int ShakingTreeTx { get; set; } = -1;
    public static float TreeShakeTimer { get; set; } // counts down from 0.25f to 0

    // Vanilla's own Smart Cursor switch, so its key, its hold/toggle setting and 2D mode all agree.
    public static bool SmartCursorActive
    {
        get => Terraria.Main.SmartCursorWanted_Mouse;
        set => Terraria.Main.SmartCursorWanted_Mouse = value;
    }

    // Active Last Prism continuous beam state for both Original3D and Astra3D VFX.
    public static bool LastPrismActive { get; set; }
    public static float LastPrismCharge { get; set; } // 0..1 convergence
    public static Vector3 LastPrismOrigin { get; set; }
    public static Vector3 LastPrismDir { get; set; }
    public static float LastPrismLength { get; set; }
}
