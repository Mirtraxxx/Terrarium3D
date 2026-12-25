using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.UI;

namespace Terrarium3D.Tests;

public static class FloatingHudChecks
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private const int Width = 1920, Height = 1080;

    public static void Run()
    {
        ProjectileChecks.Setup();
        foreach (NPC n in Main.npc)
            if (n != null) n.active = false;
        typeof(TerrariumSystem).GetProperty("Active3D", Any).SetValue(null, true);
        try
        {
            Bars();
            Numbers();
            Layers();
        }
        finally { typeof(TerrariumSystem).GetProperty("Active3D", Any).SetValue(null, false); }
    }

    private static NPC Mob(int slot, int tx)
    {
        var npc = Main.npc[slot] = new NPC { whoAmI = slot, active = true, type = NPCID.Zombie, life = 40, lifeMax = 100, width = 24, height = 40 };
        npc.Bottom = new Vector2(tx * 16 + 8, 150 * 16);
        return npc;
    }

    private static void LookAt(Vector3 eye, Vector3 at)
        => FloatingHud3D.SetCamera(eye, Matrix.CreateLookAt(eye, at, Vector3.Up),
            Matrix.CreatePerspectiveFieldOfView(MathHelper.ToRadians(75f), Width / (float)Height, 0.1f, 720f));

    private static void Numbers()
    {
        NPC npc = Mob(5, 150);
        Vector3 body = Enemy3D.GetWorldCenter(npc), eye = body + new Vector3(0f, 0f, 12f);
        LookAt(eye, body);
        // The hit lands while the enemy stands in the attack's plane, far from its real place in X.
        Rectangle box = npc.Hitbox;
        FloatingHud3D.Spawned(box, 0);
        var middle = new Vector2(box.X + box.Width / 2f, box.Y + box.Height / 2f);
        Checks.Assert(FloatingHud3D.Place(0, middle, Width, Height, out Vector2 screen, out float near)
            && Vector2.Distance(screen, new Vector2(Width, Height) / 2f) < 3f, $"a number starts on the enemy it is for, not at {screen}");
        FloatingHud3D.Place(0, middle - new Vector2(0f, 30f), Width, Height, out Vector2 risen, out _);
        Checks.Assert(risen.Y < screen.Y - 20f, "the number rises as vanilla moves it");

        LookAt(eye + new Vector3(0f, 0f, 40f), body);
        FloatingHud3D.Place(0, middle, Width, Height, out _, out float far);
        Checks.Assert(far < near && far > 0.5f, $"far numbers are smaller but readable ({near} then {far})");
        LookAt(eye, eye + Vector3.UnitZ);
        Checks.Assert(!FloatingHud3D.Place(0, middle, Width, Height, out _, out _), "no number for an enemy behind the camera");

        Player player = Main.LocalPlayer;
        TerrariumSystem.Player.Position = new Vector3(140.5f, -150f, World3D.HomeZ + 0.5f);
        TerrariumSystem.Player.SyncToTerraria(player);
        FloatingHud3D.Spawned(player.Hitbox, 1);
        Checks.Assert(FloatingHud3D.Place(1, new Vector2(player.Hitbox.Center.X, player.Hitbox.Center.Y), Width, Height, out Vector2 own, out _)
            && own.X > Width * 0.4f && own.X < Width * 0.6f && own.Y > Height * 0.55f && own.Y < Height * 0.8f,
            "the player's own damage shows below the crosshair whatever they look at");
    }

    private static void Bars()
    {
        NPC npc = Mob(6, 155);
        Checks.Assert(FloatingHud3D.HasBar(npc), "a hurt enemy has a bar");
        npc.life = npc.lifeMax;
        Checks.Assert(!FloatingHud3D.HasBar(npc), "an unhurt one has none");
        npc.life = 40;
        npc.realLife = 5;
        Checks.Assert(!FloatingHud3D.HasBar(npc), "a worm's body shares its head's bar");
        npc.realLife = -1;
        Vector3 at = FloatingHud3D.BarPoint(npc), feet = Enemy3D.GetWorldBottom(npc);
        Checks.Assert(at.X == feet.X && at.Z == feet.Z && at.Y > feet.Y + npc.height / 16f && at.Y < feet.Y + npc.height / 16f + 2f,
            $"the bar stands just above the head, not at {at}");
    }

    private static void Layers()
    {
        var layers = new List<GameInterfaceLayer>();
        foreach (string name in new[] { "Vanilla: Interface Logic 1", "Vanilla: Entity Health Bars", "Vanilla: Emote Bubbles", "Vanilla: Inventory", "Vanilla: Hotbar" })
            layers.Add(new LegacyGameInterfaceLayer(name, () => true));
        new TerrariumSystem().ModifyInterfaceLayers(layers);
        foreach (GameInterfaceLayer layer in layers)
            Checks.Assert(layer.Active == layer.Name is not ("Vanilla: Entity Health Bars" or "Vanilla: Emote Bubbles"), $"{layer.Name} active: {layer.Active}");
    }
}
