using System;
using System.Reflection;
using Microsoft.Xna.Framework;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.ID;
using static Terrarium3D.Tests.Checks;
using static Terrarium3D.Tests.HorizonChecks;
using Layer = Terrarium3D.Renderer3D.Layer;

namespace Terrarium3D.Tests;

// What is drawn far from the 2D viewport, where Terraria computes no light: outdoor
// daylight, or the 0.35 floor (89) where none reaches.
internal static class DaylightChecks
{
    // Plants, trees, furniture, sprites and walls in open air get the ground's daylight.
    internal static void Props()
    {
        Flat();
        foreach (int x in new[] { 1020, 1074 })
            Stone(x, 107, x, 107, TileID.Plants);
        Stone(1023, 100, 1023, 107, TileID.Trees);
        Air(1040, 98, 1055, 107, WallID.Wood);                          // wall standing outdoors
        Stone(1062, 101, 1078, 106); Stone(1062, 107, 1062, 107); Stone(1078, 107, 1078, 107);
        Air(1063, 102, 1077, 106, WallID.Wood);                         // walled house
        Air(1063, 107, 1073, 107, WallID.Wood);
        Air(1075, 107, 1077, 107, WallID.Wood);
        Main.tile[1074, 107].WallType = WallID.Wood;
        Table(1030, 106); Table(1066, 106); Table(1042, 106);           // yard, house, open-sided room
        Air(1030, 114, 1040, 117, WallID.DirtUnsafe);                   // sealed cave
        Stone(1035, 117, 1035, 117, TileID.Plants);
        World3D.Reset();

        Far((renderer, view) =>
        {
            Color Plant(int x, int y) => Brightest(renderer, x, y, 1, 1, Layer.Prop);
            Color trunk = Brightest(renderer, 1023, 104, 1, 1, Layer.Trunk);
            // Far off, a background wall shows as the blocks World3D puts behind it, or as quads.
            Color Wall(int x, int y) => Brightest(renderer, x, y, 1, 1, Layer.Opaque, Layer.WallBack, Layer.WallFront);
            Assert(Plant(1020, 107).R > 200, $"outdoor plant is dark ({Plant(1020, 107).R})");
            Assert(trunk.R > 200, $"outdoor tree trunk is dark ({trunk.R})");
            Color yard = Brightest(renderer, 1030, 106, 3, 2, Layer.Models);
            Color inside = Brightest(renderer, 1066, 106, 3, 2, Layer.Models);
            Assert(yard.R > 150, $"outdoor table is dark ({yard.R})");
            Color open = Brightest(renderer, 1042, 106, 3, 2, Layer.Models);
            Assert(open.R > inside.R + 15, $"table just inside an open walled room gets none of the wall's daylight ({open.R}, shut room {inside.R})");
            Assert(Wall(1040, 102).R > 150, $"edge of an outdoor wall is dark ({Wall(1040, 102).R})");
            Assert(Wall(1047, 102).R < 100, $"no fade into a wide wall ({Wall(1047, 102).R})");
            Assert(Plant(1074, 107).R <= 90, "plant indoors has daylight");
            Assert(inside.R <= 80, $"table indoors has daylight ({inside.R})");
            Assert(Wall(1070, 104).R <= 90, $"house wall has daylight ({Wall(1070, 104).R})");
            Assert(Plant(1035, 117).R <= 90, "plant in a sealed cave has daylight");

            var sprite = typeof(Renderer3D).GetMethod("EntityLight", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert(sprite != null, "sprites get no daylight");
            Color Sprite(int x, int y) => (Color)sprite.Invoke(renderer, new object[] { x, y, 0.35f, 48f });
            Assert(Sprite(1020, 107).R > 200, "outdoor sprite is dark");
            Assert(Sprite(1074, 107).R <= 90 && Sprite(1035, 117).R <= 90, "sprite indoors has daylight");

            Main.dayTime = false; Main.bloodMoon = true; Main.ColorOfTheSkies = Color.Black;
            RendererChecks.Settle(renderer, view);
            Color red = Plant(1020, 107), shut = Plant(1074, 107);
            Assert(red.R > red.G * 3 / 2, $"outdoor plant ignores the Blood Moon ({red})");
            Assert(Sprite(1020, 107) == red, $"sprite and plant differ under the Blood Moon ({Sprite(1020, 107)}, {red})");
            Assert(shut.R == shut.G && shut.R <= 90, $"Blood Moon reaches indoors ({shut})");
        });
    }

    // Daylight fades and turns blue with the depth of water above, like vanilla's.
    internal static void Water()
    {
        Flat();
        Main.worldSurface = 140;
        Stone(1030, 108, 1080, 135, TileID.Sand);
        Pool(1032, 108, 1045, 127);                                     // 20 deep
        Pool(1050, 108, 1057, 113);                                     // 6 deep
        Pool(1062, 108, 1069, 109);                                     // 2 deep
        foreach (var (x, y) in new[] { (1022, 107), (1038, 127) })
            Stone(x, y, x, y, TileID.Coral);
        World3D.Reset();

        Far((renderer, view) =>
        {
            // The half-tile offset picks the top face of the block and no side face.
            Color Top(int x, int y) => Brightest(renderer, x, y - 0.5f, 1, 1, Layer.Opaque, Layer.GrassTop);
            Color beach = Top(1020, 108), shelf = Top(1065, 110), middle = Top(1053, 114), bed = Top(1041, 128);
            Console.WriteLine($"  top face: beach {beach}, 2 deep {shelf}, 6 deep {middle}, 20 deep {bed}");
            Assert(beach.R > 200, "beach is dark");
            Assert(shelf.R > 130 && shelf.R < 190, $"2 deep: {shelf.R}");
            Assert(middle.B > middle.R + 40 && middle.G > middle.R, $"6 deep is not dim blue: {middle}");
            Assert(bed.R <= 100 && bed.B < middle.B, $"20 deep has full daylight: {bed}");
            Assert(bed.G >= 100, $"20 deep is too dark to see: {bed}");
            Color Coral(int x, int y) => Brightest(renderer, x, y, 1, 1, Layer.Prop);
            Assert(Coral(1022, 107).R > 200 && Coral(1038, 127).R <= 100, "coral ignores the water above");

            var sprite = typeof(Renderer3D).GetMethod("EntityLight", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert(sprite != null, "sprites get no daylight");
            Color Sprite(int x, int y) => (Color)sprite.Invoke(renderer, new object[] { x, y, 0.35f, 48f });
            Assert(Sprite(1038, 126).R <= 100 && Sprite(1038, 108).R > 170, "sprite ignores the water above");
        });
    }

    // A fallen star lit the ground under it at every depth: a stripe across the land.
    internal static void StarLight()
    {
        RangedChecks.Setup();
        StrayLight3D.InstallHooks();
        ProjectileChecks.MuteLight(false);
        const BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        var engine = new Terraria.Graphics.Light.LightingEngine();
        typeof(Lighting).GetField("_activeEngine", any).SetValue(null, engine);
        var lights = (System.Collections.ICollection)typeof(Terraria.Graphics.Light.LightingEngine).GetField("_perFrameLights", any).GetValue(engine);
        (Main.dayTime, Main.gamePaused) = (false, false);
        int Lit(bool threeD, double surface)
        {
            engine.Clear();
            typeof(Terraria.Graphics.Light.LightingEngine).GetField("_perFrameLights", any).FieldType.GetMethod("Clear").Invoke(lights, null);
            RangedChecks.Mode(threeD);
            Main.worldSurface = surface;
            var star = new Item(ItemID.FallenStar) { whoAmI = 0, position = new Vector2(160 * 16, 100 * 16), playerIndexTheItemIsReservedFor = 255 };
            Main.item[0] = star;
            star.UpdateItem(0);
            Assert(star.active && star.type == ItemID.FallenStar, "the star is gone");
            return lights.Count;
        }
        try
        {
            Assert(Lit(false, 200) > 0, "a star no longer lights the 2D game");
            Assert(Lit(true, 200) == 0, "a star lights the ground at every depth");
            Assert(Lit(true, 50) > 0, "a star lights nothing underground");
            Assert(new Item(ItemID.FallenStar).GetAlpha(Color.Black).R > 100, "the star itself is dark at night");
        }
        finally { RangedChecks.Mode(false); ProjectileChecks.MuteLight(true); }
    }

    private static void Flat()
    {
        Wide();
        if (typeof(Terraria.ObjectData.TileObjectData).GetField("_data", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null) == null)
            Terraria.ObjectData.TileObjectData.Initialize();
        Air(990, 0, 1100, 107);
        Stone(990, 108, 1100, 135);
    }

    private static void Table(int left, int top)
    {
        for (int column = 0; column < 3; column++)
            for (int row = 0; row < 2; row++)
            {
                Stone(left + column, top + row, left + column, top + row, TileID.Tables);
                Tile t = Main.tile[left + column, top + row];
                t.TileFrameX = (short)(column * 18); t.TileFrameY = (short)(row * 18);
                t.WallType = Main.tile[left - 1, top].WallType;
            }
    }

    private static void Pool(int left, int top, int right, int bottom)
    {
        Air(left, top, right, bottom);
        for (int x = left; x <= right; x++)
            for (int y = top; y <= bottom; y++)
            {
                Tile t = Main.tile[x, y];
                t.LiquidType = LiquidID.Water;
                t.LiquidAmount = 255;
            }
    }

    // Day, white sky, and no vanilla light anywhere.
    internal static void Far(Action<Renderer3D, Renderer3D.ChunkView> body, int x = 1040, int y = 100)
    {
        var sky = Main.ColorOfTheSkies;
        bool day = Main.dayTime, blood = Main.bloodMoon;
        var lighting = typeof(Lighting).GetMethod("GetColor", new[] { typeof(int), typeof(int) });
        using var unlit = new Hook(lighting, new Func<Func<int, int, Color>, int, int, Color>((_, _, _) => Color.Black));
        try
        {
            Main.dayTime = true; Main.bloodMoon = false; Main.ColorOfTheSkies = Color.White;
            using var renderer = RendererChecks.NewRenderer();
            var view = RendererChecks.View(x, y, false);
            RendererChecks.Settle(renderer, view);
            body(renderer, view);
        }
        finally { Main.dayTime = day; Main.bloodMoon = blood; Main.ColorOfTheSkies = sky; }
    }

    // Brightest vertex of the quads centred in the w x h tiles from tx,ty, at any depth.
    internal static Color Brightest(Renderer3D renderer, int tx, float ty, int w, int h, params Layer[] layers)
    {
        Color best = default;
        int found = 0;
        foreach (var chunk in renderer.Chunks)
            foreach (var range in chunk.Ranges)
            {
                if (Array.IndexOf(layers, range.Layer) < 0)
                    continue;
                for (int i = range.Start; i < range.Start + range.Count; i += 6)
                {
                    Vector3 min = new(float.MaxValue), max = new(float.MinValue);
                    for (int k = i; k < i + 6; k++)
                    {
                        min = Vector3.Min(min, chunk.CpuVertices[k].Position);
                        max = Vector3.Max(max, chunk.CpuVertices[k].Position);
                    }
                    Vector3 centre = (min + max) / 2f;
                    if (centre.X <= tx || centre.X >= tx + w || centre.Y <= -ty - h || centre.Y >= -ty)
                        continue;
                    for (int k = i; k < i + 6; k++)
                    {
                        Color c = chunk.CpuVertices[k].Color;
                        found++;
                        if (c.R + c.G + c.B > best.R + best.G + best.B)
                            best = c;
                    }
                }
            }
        Assert(found > 0, $"nothing drawn at {tx},{ty} in {layers[0]}");
        return best;
    }

    // Caves stay readable without losing cave mood; torches (placed, held, natural) reach farther
    // in all three axes with smooth falloff; settings apply live; blocks, walls, props, enemies,
    // items, water and player hands agree; surface lighting is unchanged.
    internal static void CaveLighting()
    {
        var lightingMethod = typeof(Lighting).GetMethod("GetColor", new[] { typeof(int), typeof(int) });
        Color mockLight = Color.Black;
        using var hook = new Hook(lightingMethod, new Func<Func<int, int, Color>, int, int, Color>((_, _, _) => mockLight));
        try
        {
            // 1. Old look preserved vs Default vs Strongest (vanilla 0.91^d decay + natural hue + cutoff smoothness).
            CaveLight3D.SetOverride(CaveLight3D.OldTorchStrength, CaveLight3D.OldCaveBrightness);
            CaveLight3D.UndergroundFog(out float oldFogStart, out float oldFogEnd, out Vector3 oldFogCol);
            Assert(oldFogStart == 38f && oldFogEnd == 74f && oldFogCol == Vector3.Zero, "old underground fog changed");
            mockLight = Color.Black;
            Color oldDark = World3D.GetTileLight(100, 200, CaveLight3D.OldBlockFloor, underground: true);
            Assert(oldDark.R <= 8 && oldDark.G <= 8 && oldDark.B <= 8, $"old dark cave too bright: {oldDark}");

            // At 18 tiles in air (0.91^18 = 0.183), default and strongest stretch vanilla light smoothly.
            byte at18 = (byte)MathF.Round(MathF.Pow(0.91f, 18) * 255f);
            mockLight = new Color(at18, (byte)(at18 * 0.9f), (byte)(at18 * 0.75f));
            Color oldAt18 = World3D.GetTileLight(100, 200, CaveLight3D.OldBlockFloor, underground: true);
            CaveLight3D.SetOverride(CaveLight3D.DefaultTorchStrength, CaveLight3D.OldCaveBrightness);
            Color defAt18 = World3D.GetTileLight(100, 200, CaveLight3D.OldBlockFloor, underground: true);
            CaveLight3D.SetOverride(CaveLight3D.MaxTorchStrength, CaveLight3D.OldCaveBrightness);
            Color maxAt18 = World3D.GetTileLight(100, 200, CaveLight3D.OldBlockFloor, underground: true);
            Assert(defAt18.R > oldAt18.R + 30 && maxAt18.R > defAt18.R + 20,
                $"torch boost at 18 tiles too small: old {oldAt18.R}, def {defAt18.R}, max {maxAt18.R}");

            // Smooth toe across vanilla's 0.0185 (~5/255) cutoff: no hard jump even in dark caves.
            mockLight = new Color(5, 5, 5);
            Color atCut = World3D.GetTileLight(100, 200, CaveLight3D.OldBlockFloor, underground: true);
            mockLight = new Color(4, 4, 4);
            Color belowCut = World3D.GetTileLight(100, 200, CaveLight3D.OldBlockFloor, underground: true);
            Assert(Math.Abs(atCut.R - belowCut.R) <= 4, $"cutoff step at 0.0185: {belowCut.R} -> {atCut.R}");

            // Natural glowing mushroom hue (blue) stays blue and reaches farther.
            CaveLight3D.SetOverride(CaveLight3D.DefaultTorchStrength, CaveLight3D.DefaultCaveBrightness);
            mockLight = new Color(25, 68, 112);
            Color mush = World3D.GetTileLight(100, 200, CaveLight3D.OldBlockFloor, underground: true);
            Assert(mush.B > mush.G + 30 && mush.G > mush.R + 25 && mush.B > 140, $"natural mushroom light lost hue or boost: {mush}");

            // 2. Cave brightness progression + fog progression (with no light at all).
            mockLight = Color.Black;
            CaveLight3D.SetOverride(CaveLight3D.DefaultTorchStrength, CaveLight3D.DefaultCaveBrightness);
            Color defDark = World3D.GetTileLight(100, 200, CaveLight3D.OldBlockFloor, underground: true);
            CaveLight3D.UndergroundFog(out float defFogStart, out float defFogEnd, out Vector3 defFogCol);
            CaveLight3D.SetOverride(CaveLight3D.MaxTorchStrength, CaveLight3D.MaxCaveBrightness);
            Color maxDark = World3D.GetTileLight(100, 200, CaveLight3D.OldBlockFloor, underground: true);
            CaveLight3D.UndergroundFog(out float maxFogStart, out float maxFogEnd, out Vector3 maxFogCol);
            Assert(defDark.B > oldDark.B + 25 && maxDark.B > defDark.B + 25 && maxDark.B < 140,
                $"cave brightness progression wrong: old {oldDark}, def {defDark}, max {maxDark}");
            Assert(defFogStart > oldFogStart && defFogEnd > oldFogEnd && defFogCol.Z > 0.02f && defFogCol.Z < 0.2f,
                $"default cave fog wrong: {defFogStart}..{defFogEnd} {defFogCol}");
            Assert(maxFogStart > defFogStart && maxFogEnd > defFogEnd && maxFogCol.Z > defFogCol.Z,
                $"strongest cave fog wrong: {maxFogStart}..{maxFogEnd} {maxFogCol}");

            // 3. Surface lighting is completely unaffected by cave settings.
            Color surf = World3D.GetTileLight(100, 100, 0.35f, underground: false);
            Assert(surf.R == 89 && surf.G == 89 && surf.B == 89, $"surface floor changed: {surf}");

            // 4. 3D Warm reach along X, Y, and Z + live settings relight + agreement across blocks/walls/props/entities/items/water/hands.
            mockLight = Color.Black;
            Flat();
            // Carve an underground chamber with cabin walls, a plant, and water below it.
            Air(1030, 140, 1060, 155, WallID.Wood);
            Stone(1030, 156, 1060, 162);
            Pool(1042, 154, 1046, 155);
            Stone(1040, 155, 1040, 155, TileID.Plants);
            World3D.Reset();
            World3D.MineBlock(1045, 148, World3D.RoomZMax + 1); // expose WallBack quad inside the underground room
            Liquid3D.Reset();
            Waterfall3D.Reset();

            var spriteLight = typeof(Renderer3D).GetMethod("SpriteLight", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert(spriteLight != null, "SpriteLight missing");
            Color Sprite(Renderer3D r, int tx, int ty, float z)
                => (Color)spriteLight.Invoke(r, new object[] { tx, ty, z, CaveLight3D.OldBlockFloor });

            using var renderer = RendererChecks.NewRenderer();
            var view = RendererChecks.View(1045, 148, underground: true);
            CaveLight3D.SetOverride(CaveLight3D.OldTorchStrength, CaveLight3D.OldCaveBrightness);
            RendererChecks.Settle(renderer, view);

            // At Old dark with no torch: blocks, hands, entities, and water all stay dark (nothing glows!).
            int home = World3D.Home(1045, 154);
            Color oldBlock = Brightest(renderer, 1045, 155.5f, 1, 1, Layer.Opaque);
            var player = new Player3D { Position = new Vector3(1045.5f, -154f, home + 0.5f) };
            Color oldHand = renderer.SampleHandLight(player);
            Color oldMob = Sprite(renderer, 1045, 154, home + 0.5f);
            Color oldWaterLight = World3D.GetTileLight(1044, 155, CaveLight3D.OldBlockFloor, underground: true);
            Assert(oldBlock.R <= 10 && oldHand.R <= 10 && oldMob.R <= 10 && oldWaterLight.R <= 10,
                $"something glows in old dark cave: block {oldBlock}, hand {oldHand}, mob {oldMob}, water {oldWaterLight}");

            // Switch live to Default WITHOUT resetting world or renderer: chunks relight on next Settle!
            int liveBefore = CaveLight3D.LiveVersion;
            CaveLight3D.SetOverride(CaveLight3D.DefaultTorchStrength, CaveLight3D.DefaultCaveBrightness);
            Assert(CaveLight3D.LiveVersion > liveBefore, "LiveVersion did not bump on setting change");
            RendererChecks.Settle(renderer, view);
            Color defBlock = Brightest(renderer, 1045, 155.5f, 1, 1, Layer.Opaque);
            Color defWall = Brightest(renderer, 1045, 148, 1, 1, Layer.WallBack, Layer.WallFront);
            Color defProp = Brightest(renderer, 1040, 155, 1, 1, Layer.Prop);
            Color defHand = renderer.SampleHandLight(player);
            Color defMob = Sprite(renderer, 1045, 154, home + 0.5f);
            Color defWater = World3D.GetTileLight(1044, 155, CaveLight3D.OldBlockFloor, underground: true);
            Assert(defBlock.B > oldBlock.B + 25, $"live setting change did not relight blocks: {oldBlock} -> {defBlock}");
            Assert(Math.Abs(defBlock.B - defHand.B) <= 5 && Math.Abs(defBlock.B - defMob.B) <= 5
                && Math.Abs(defBlock.B - defProp.B) <= 5 && Math.Abs(defBlock.B - defWater.B) <= 5,
                $"cave objects disagree in dark: block {defBlock}, prop {defProp}, mob {defMob}, water {defWater}, hand {defHand}");
            Assert(defWall.B > 25 && defWall.B < defBlock.B, $"wall should sit slightly recessed behind block: wall {defWall}, block {defBlock}");

            // Place a 3D torch off HomeZ inside the room and verify reach in X, Y, Z AND agreement of mob/hand/water/blocks!
            int tz = home + 3;
            Assert(World3D.PlaceProp(1045, 155, tz, TileID.Torches), "failed to place 3D torch");
            RendererChecks.Settle(renderer, view);

            var torchPt = new Vector3(1045.5f, -155.5f, tz + 0.5f);
            var list = new System.Collections.Generic.List<Vector3> { torchPt };
            var oldP = new CaveLight3D.WarmParams(CaveLight3D.OldTorchStrength, CaveLight3D.OldCaveBrightness);
            var defP = new CaveLight3D.WarmParams(CaveLight3D.DefaultTorchStrength, CaveLight3D.DefaultCaveBrightness);
            var maxP = new CaveLight3D.WarmParams(CaveLight3D.MaxTorchStrength, CaveLight3D.MaxCaveBrightness);
            Color baseDark = new(10, 10, 10);
            // 16 blocks away along X, Y, and Z: Old is 0 (radius 10), Default clearly warms, Strongest warms more!
            foreach (var offset in new[] { new Vector3(16, 0, 0), new Vector3(0, 16, 0), new Vector3(0, 0, 16) })
            {
                Vector3 q = torchPt + offset;
                Color cOld = CaveLight3D.Warm(baseDark, q.X, q.Y, q.Z, false, default, list, in oldP);
                Color cDef = CaveLight3D.Warm(baseDark, q.X, q.Y, q.Z, false, default, list, in defP);
                Color cMax = CaveLight3D.Warm(baseDark, q.X, q.Y, q.Z, false, default, list, in maxP);
                Assert(cOld.R == baseDark.R && cDef.R > baseDark.R + 60 && cMax.R > cDef.R + 40,
                    $"3D torch reach along {offset}: old {cOld.R}, def {cDef.R}, max {cMax.R}");
            }

            // Beside the 3D torch, mob, hand, and water warm up together with blocks!
            Color litBlock = Brightest(renderer, 1045, 155.5f, 1, 1, Layer.Opaque);
            Color litMob = Sprite(renderer, 1045, 154, tz + 0.5f);
            Color litHand = renderer.SampleHandLight(new Player3D { Position = new Vector3(1045.5f, -154f, tz + 0.5f) });
            Color litWater = CaveLight3D.WarmLive(World3D.GetTileLight(1044, 155, CaveLight3D.OldBlockFloor, underground: true),
                1044.5f, -155.5f, tz + 0.5f);
            Assert(litBlock.R > 200 && litMob.R > 200 && litHand.R > 200 && litWater.R > 200,
                $"objects beside 3D torch did not warm together: block {litBlock}, mob {litMob}, hand {litHand}, water {litWater}");

            // Remove the placed torch, then verify a held torch lights chunks and cleans up completely when put away!
            Assert(World3D.MineOverrideProp(1045, 155, tz), "failed to remove 3D torch");
            int heldHome = World3D.Home(1032, 148);
            var heldView = new Renderer3D.ChunkView(1032, 148, new Vector3(1032.5f, -148f, heldHome + 0.5f), true, true, null);
            RendererChecks.Settle(renderer, heldView);
            Color withHeld = Brightest(renderer, 1032, 155.5f, 1, 1, Layer.Opaque);
            RendererChecks.Settle(renderer, heldView with { HoldingLight = false });
            Color withoutHeld = Brightest(renderer, 1032, 155.5f, 1, 1, Layer.Opaque);
            Assert(withHeld.R > withoutHeld.R + 80 && Math.Abs(withoutHeld.B - defBlock.B) <= 2,
                $"held torch did not light and clear cleanly: on {withHeld}, off {withoutHeld}, ambient {defBlock}");

            // 5. 3D light stops at solid 2-tile walls in X, Y, and Z (both placed and held) while keeping open-hall reach.
            // Build two separate chambers in X (wall at x=1050..1051), a lower chamber in Y (floor at y=156..157),
            // and a separate pocket in Z (2-tile Z wall carved via overrides).
            mockLight = Color.Black;
            Flat();
            // Left open hall: x=1025..1049, y=144..155 (25 tiles wide)
            Air(1025, 144, 1049, 155, WallID.Wood);
            // Solid 2-tile dividing wall at x=1050..1051 (left solid across all Z)
            Stone(1050, 142, 1051, 158);
            // Right dark neighbor cave: x=1052..1064, y=144..155
            Air(1052, 144, 1064, 155, WallID.Wood);
            // Solid 2-tile floor separating lower dark cave in Y: y=156..157 solid, y=158..164 dark air
            Stone(1025, 156, 1064, 157);
            Air(1025, 158, 1064, 164, WallID.Wood);
            Stone(1025, 165, 1064, 168);
            World3D.Reset();
            int wallHome = World3D.Home(1048, 150);
            // Seal the 2-tile dividing wall in X and 2-tile floor in Y across all Z,
            // and carve a separate dark pocket behind a 2-tile Z-wall at z = wallHome + 6..9 (solid at wallHome + 4..5).
            for (int ty = 144; ty <= 155; ty++)
                for (int tx = 1046; tx <= 1049; tx++)
                    for (int z = wallHome + 4; z <= wallHome + 5; z++)
                        World3D.PlaceBlock(tx, ty, z, TileID.Stone);
            for (int ty = 147; ty <= 154; ty++)
                for (int tx = 1046; tx <= 1049; tx++)
                    for (int z = wallHome + 6; z <= wallHome + 9; z++)
                        World3D.MineBlock(tx, ty, z);
            // Ensure the Z-pocket is completely walled off from x=1045 too.
            for (int ty = 144; ty <= 155; ty++)
                for (int z = wallHome + 4; z <= wallHome + 10; z++)
                    World3D.PlaceBlock(1045, ty, z, TileID.Stone);
            // Place a placed torch in the left hall, 2 tiles from the X dividing wall, 1 tile above floor, at wallHome.
            Assert(World3D.PlaceProp(1048, 154, wallHome, TileID.Torches), "failed to place occlusion test torch");
            CaveLight3D.SetOverride(CaveLight3D.DefaultTorchStrength, CaveLight3D.DefaultCaveBrightness);
            using var occRenderer = RendererChecks.NewRenderer();
            var occView = RendererChecks.View(1050, 150, underground: true);
            RendererChecks.Settle(occRenderer, occView);

            // (a) Open-hall reach kept: 16 tiles away in the SAME left hall (x=1032) is clearly warmed!
            Color hallFar = Brightest(occRenderer, 1032, 155.5f, 1, 1, Layer.Opaque);
            Assert(hallFar.R > defBlock.R + 40,
                $"open-hall reach lost with occlusion: 16 tiles away {hallFar}, ambient {defBlock}");
            // (b) Torch-facing west side of the dividing wall (x=1050.0) is brightly lit;
            //     dark-cave-facing east side (x=1052.0) stays at ambient!
            Color wallLitSide = Brightest(occRenderer, 1049, 153, 2, 1, Layer.Opaque);
            Color wallDarkSide = Brightest(occRenderer, 1051, 153, 2, 1, Layer.Opaque);
            Assert(wallLitSide.R > 160, $"dividing wall torch-facing side stayed dark: {wallLitSide}");
            Assert(wallDarkSide.R <= defBlock.R + 3, $"dividing wall dark-cave side leaked light: {wallDarkSide}, ambient {defBlock}");
            // (c) X-occlusion: neighbor cave right behind the 2-tile wall (x=1054, only 6 tiles from torch!) stays at ambient!
            Color neighborXBlock = Brightest(occRenderer, 1054, 155.5f, 1, 1, Layer.Opaque);
            Color neighborXMob = Sprite(occRenderer, 1054, 154, wallHome + 0.5f);
            Color neighborXHand = occRenderer.SampleHandLight(new Player3D { Position = new Vector3(1054.5f, -154f, wallHome + 0.5f) });
            Color neighborXWater = CaveLight3D.WarmLive(World3D.GetTileLight(1054, 154, CaveLight3D.OldBlockFloor, underground: true),
                1054.5f, -154.5f, wallHome + 0.5f);
            Assert(Math.Abs(neighborXBlock.R - defBlock.R) <= 3 && Math.Abs(neighborXMob.R - defBlock.R) <= 3
                && Math.Abs(neighborXHand.R - defBlock.R) <= 3 && Math.Abs(neighborXWater.R - defBlock.R) <= 3,
                $"placed torch leaked through 2-tile X wall: block {neighborXBlock}, mob {neighborXMob}, hand {neighborXHand}, water {neighborXWater}, ambient {defBlock}");
            // (d) Y-occlusion: lower cave behind the 2-tile floor (y=160, 6 tiles below torch!) stays at ambient!
            Color neighborYMob = Sprite(occRenderer, 1048, 160, wallHome + 0.5f);
            Color neighborYFloor = Brightest(occRenderer, 1048, 164.5f, 1, 1, Layer.Opaque);
            Assert(Math.Abs(neighborYMob.R - defBlock.R) <= 3 && Math.Abs(neighborYFloor.R - defBlock.R) <= 3,
                $"placed torch leaked through 2-tile Y floor: mob {neighborYMob}, floor {neighborYFloor}, ambient {defBlock}");
            // (e) Z-occlusion: pocket behind the 2-tile Z wall (z = wallHome + 7, 7 tiles away!) stays at ambient!
            Color neighborZMob = Sprite(occRenderer, 1048, 152, wallHome + 7.5f);
            Assert(Math.Abs(neighborZMob.R - defBlock.R) <= 3,
                $"placed torch leaked through 2-tile Z wall: mob {neighborZMob}, ambient {defBlock}");

            // (f) Held torch behind the same 2-tile X wall: lights left hall, leaks 0% into right neighbor cave!
            Assert(World3D.MineOverrideProp(1048, 154, wallHome), "failed to remove occlusion test torch");
            var occHeldView = new Renderer3D.ChunkView(1050, 150, new Vector3(1048.5f, -153.5f, wallHome + 0.5f), true, true, null);
            RendererChecks.Settle(occRenderer, occHeldView);
            Color heldHallFar = Brightest(occRenderer, 1034, 155.5f, 1, 1, Layer.Opaque);
            Color heldNeighborXBlock = Brightest(occRenderer, 1054, 155.5f, 1, 1, Layer.Opaque);
            Color heldNeighborXMob = Sprite(occRenderer, 1054, 154, wallHome + 0.5f);
            Color heldNeighborZMob = Sprite(occRenderer, 1048, 152, wallHome + 7.5f);
            Assert(heldHallFar.R > defBlock.R + 50, $"held torch open-hall reach lost: {heldHallFar}, ambient {defBlock}");
            Assert(Math.Abs(heldNeighborXBlock.R - defBlock.R) <= 3 && Math.Abs(heldNeighborXMob.R - defBlock.R) <= 3
                && Math.Abs(heldNeighborZMob.R - defBlock.R) <= 3,
                $"held torch leaked through 2-tile wall: blockX {heldNeighborXBlock}, mobX {heldNeighborXMob}, mobZ {heldNeighborZMob}, ambient {defBlock}");

            // 6. GrassStyle.Wild (top + blades) takes cave ambient and occluded 3D torchlight properly.
            mockLight = Color.Black;
            Flat();
            Air(1030, 146, 1050, 155, WallID.Wood);
            Stone(1030, 156, 1050, 156, TileID.Grass);
            Stone(1030, 157, 1050, 160);
            World3D.Reset();
            using var wildRenderer = RendererChecks.NewRenderer();
            wildRenderer.WantedGrass = () => GrassStyle.Wild;
            int wildHome = World3D.Home(1040, 155);
            var wildView = new Renderer3D.ChunkView(1040, 152, new Vector3(1040.5f, -154f, wildHome + 0.5f), false, true, null);
            RendererChecks.Settle(wildRenderer, wildView);
            Color wildAmbient = Brightest(wildRenderer, 1040, 155.8f, 1, 1, Layer.GrassTop);
            RendererChecks.Settle(wildRenderer, wildView with { HoldingLight = true });
            Color wildHeld = Brightest(wildRenderer, 1040, 155.8f, 1, 1, Layer.GrassTop);
            Assert(wildAmbient.B >= 30 && wildHeld.R > wildAmbient.R + 100,
                $"GrassStyle.Wild did not take cave ambient + held torchlight: ambient {wildAmbient}, held {wildHeld}");
            // Placed torch also lights GrassStyle.Wild!
            Assert(World3D.PlaceProp(1040, 155, wildHome, TileID.Torches), "failed to place wild grass torch");
            RendererChecks.Settle(wildRenderer, wildView with { HoldingLight = false });
            Color wildPlaced = Brightest(wildRenderer, 1040, 155.8f, 1, 1, Layer.GrassTop);
            Assert(wildPlaced.R > wildAmbient.R + 100,
                $"GrassStyle.Wild did not take placed torchlight: ambient {wildAmbient}, placed {wildPlaced}");
        }
        finally
        {
            CaveLight3D.ClearOverride();
            World3D.Reset();
            Liquid3D.Reset();
            Waterfall3D.Reset();
        }
    }
}
