using System.ComponentModel;
using Terraria.ModLoader;
using Terraria.ModLoader.Config;

namespace Terrarium3D;

public class TerrariumConfig : ModConfig
{
    public override ConfigScope Mode => ConfigScope.ClientSide;

    [DefaultValue(96)]
    [Range(18, 120)]
    public int Depth { get; set; } = 96;

    [DefaultValue(9)]
    [Range(7, 15)]
    public int StructureRoomDepth { get; set; } = 9;

    [DefaultValue(0.0024f)]
    [Range(0.0005f, 0.01f)]
    public float MouseSensitivity { get; set; } = 0.0024f;

    [DefaultValue(false)]
    public bool ShowGlassWalls { get; set; } = false;

    [DefaultValue(true)]
    public bool Auto2DOnBoss { get; set; } = true;

    [DefaultValue(75f)]
    [Range(60f, 100f)]
    public float FieldOfView { get; set; } = 75f;

    [DefaultValue(true)]
    public bool DynamicFieldOfView { get; set; } = true;

    [DefaultValue(true)]
    public bool CameraJolts { get; set; } = true;

    [DefaultValue(true)]
    public bool DangerArrows { get; set; } = true;

    [DefaultValue(true)]
    public bool ShowControlsHint { get; set; } = true;

    [DefaultValue(true)]
    public bool ShowHeldItem { get; set; } = true;

    [DefaultValue(true)]
    public bool OrganicDepth { get; set; } = true;

    [DefaultValue(true)]
    public bool AllowSprint { get; set; } = true;

    [DefaultValue(BackgroundStyle.TerracedBiomeRidges)]
    public BackgroundStyle BackgroundMode { get; set; } = BackgroundStyle.TerracedBiomeRidges;

    [DefaultValue(UndergroundBackgroundStyle.ReliefRock)]
    public UndergroundBackgroundStyle UndergroundBackgroundMode { get; set; } = UndergroundBackgroundStyle.ReliefRock;

    [DefaultValue(GrassStyle.Skin)]
    public GrassStyle GrassStyle { get; set; } = GrassStyle.Skin;

    [DefaultValue(GroundShape.Cubes)]
    public GroundShape GroundShape { get; set; } = GroundShape.Cubes;

    [DefaultValue(WebStyle.Tuft)]
    public WebStyle WebStyle { get; set; } = WebStyle.Tuft;

    [DefaultValue(BuffRangeStyle.GroundFootprint)]
    public BuffRangeStyle BuffRange { get; set; } = BuffRangeStyle.GroundFootprint;

    [DefaultValue(PlatformStyle.Wood)]
    public PlatformStyle PlatformStyle { get; set; } = PlatformStyle.Wood;

    [DefaultValue(2)]
    [Range(1, 3)]
    [Slider]
    public int PlaceSpeed { get; set; } = 2;

    [DefaultValue(2)]
    [Range(1, 3)]
    [Slider]
    public int MineSpeed { get; set; } = 2;

    [DefaultValue(CaveWidth.Larga)]
    public CaveWidth CaveWidth { get; set; } = CaveWidth.Larga;

    [DefaultValue(CaveLight3D.DefaultTorchStrength)]
    [Range(CaveLight3D.OldTorchStrength, CaveLight3D.MaxTorchStrength)]
    [Increment(0.25f)]
    public float TorchStrength { get; set; } = CaveLight3D.DefaultTorchStrength;

    [DefaultValue(CaveLight3D.DefaultCaveBrightness)]
    [Range(CaveLight3D.OldCaveBrightness, CaveLight3D.MaxCaveBrightness)]
    [Increment(0.1f)]
    public float CaveBrightness { get; set; } = CaveLight3D.DefaultCaveBrightness;

    [DefaultValue(LandShape.Round)]
    public LandShape LandShape { get; set; } = LandShape.Round;

    public override void OnChanged()
    {
        CaveDepth3D.SetWidth(CaveWidth);
        CaveLight3D.Apply(TorchStrength, CaveBrightness);
        Relief3D.SetShape(LandShape);
        CaveLight3D.Apply(TorchStrength, CaveBrightness);
    }

    // Read while a world is generated; existing worlds keep their caves.
    [DefaultValue(CaveHeight.Double)]
    public CaveHeight CaveHeight { get; set; } = CaveHeight.Double;

    private CameraMode _defaultCameraMode;

    [DefaultValue(CameraMode.FirstPerson)]
    public CameraMode DefaultCameraMode
    {
        get => _defaultCameraMode;
        set => _defaultCameraMode = System.Enum.IsDefined(value) ? value : CameraMode.FirstPerson; // a view that is gone
    }

    public static TerrariumConfig Instance => ModContent.GetInstance<TerrariumConfig>();
}
