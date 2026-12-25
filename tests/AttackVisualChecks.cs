using System;
using System.Diagnostics;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.Graphics;
using Terraria.ID;

namespace Terrarium3D.Tests;

public static class AttackVisualChecks
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    private static void EnsureWorld()
    {
        SyntheticWorld.Build();
        Main.SceneMetrics ??= new SceneMetrics();
        Main.tile = Headless.NewTilemap(Main.maxTilesX + 1, Main.maxTilesY + 1);
        for (int i = 0; i < Main.maxProjectiles; i++) Main.projectile[i] ??= new Projectile();
        for (int i = 0; i < Main.maxDust; i++) Main.dust[i] ??= new Dust();
        for (int i = 0; i < Main.gore.Length; i++) Main.gore[i] ??= new Gore(); // Starfury sheds one now and then
        Projectile3D.InstallHooks();
        VanillaDraw3D.InstallHooks();
        Dust3D.InstallHooks();
        Projectile3D.Reset();
        Dust3D.Reset();
    }

    private static void SeedPlayer(float z)
    {
        var p = Main.player[0] ??= new Player();
        p.whoAmI = 0;
        p.active = true;
        p.position = new Vector2(100 * 16f, 100 * 16f);
        Main.myPlayer = 0;
        TerrariumSystem.Player.Position = new Vector3(100.5f, -103f, z);
    }

    private static void SetProjState(int slot, float z, float hx, float hz, float[] depths)
    {
        var st = typeof(Projectile3D).GetField("States", Any).GetValue(null) as Array;
        var trail = (float[,])typeof(Projectile3D).GetField("Trail", Any).GetValue(null);
        var state = st.GetValue(slot);
        var t = state.GetType();
        t.GetField("Set").SetValue(state, true);
        t.GetField("PlayerShot").SetValue(state, true);
        t.GetField("Z").SetValue(state, z);
        t.GetField("HeadingX").SetValue(state, hx);
        t.GetField("HeadingZ").SetValue(state, hz);
        t.GetField("TrailCount").SetValue(state, depths.Length);
        st.SetValue(state, slot);
        for (int i = 0; i < depths.Length; i++) trail[slot, i] = depths[i];
    }

    // Fails on c77aa4d (no VanillaDraw3D / no strip or trail capture / squeezed to 1.2 tiles).
    public static void ZenithAndBetsyCapture()
    {
        EnsureWorld();
        using var active = new MonoMod.RuntimeDetour.Hook(
            typeof(TerrariumSystem).GetProperty("Active3D", Any).GetGetMethod(true),
            new Func<Func<bool>, bool>(_ => true));

        float pz = World3D.HomeZ + 12f;
        SeedPlayer(pz);

        // Give Terraria fake textures for Zenith sword, projectile 933, Extra[98], and Betsy 711
        void SeedProjTex(int id, int w, int h)
        {
            var tex = RendererChecks.FakeTexture(w, h);
            var asset = (ReLogic.Content.Asset<Texture2D>)Activator.CreateInstance(typeof(ReLogic.Content.Asset<Texture2D>), Any, null, new object[] { "p" + id }, null);
            typeof(ReLogic.Content.Asset<Texture2D>).GetField("ownValue", Any).SetValue(asset, tex);
            typeof(ReLogic.Content.Asset<Texture2D>).GetProperty("State").GetSetMethod(true).Invoke(asset, new object[] { ReLogic.Content.AssetState.Loaded });
            Terraria.GameContent.TextureAssets.Projectile[id] = asset;
        }
        void SeedItemTex(int id, int w, int h)
        {
            var tex = RendererChecks.FakeTexture(w, h);
            var asset = (ReLogic.Content.Asset<Texture2D>)Activator.CreateInstance(typeof(ReLogic.Content.Asset<Texture2D>), Any, null, new object[] { "i" + id }, null);
            typeof(ReLogic.Content.Asset<Texture2D>).GetField("ownValue", Any).SetValue(asset, tex);
            typeof(ReLogic.Content.Asset<Texture2D>).GetProperty("State").GetSetMethod(true).Invoke(asset, new object[] { ReLogic.Content.AssetState.Loaded });
            Terraria.GameContent.TextureAssets.Item[id] = asset;
        }
        void SeedExtraTex(int id, int w, int h)
        {
            var tex = RendererChecks.FakeTexture(w, h);
            var asset = (ReLogic.Content.Asset<Texture2D>)Activator.CreateInstance(typeof(ReLogic.Content.Asset<Texture2D>), Any, null, new object[] { "e" + id }, null);
            typeof(ReLogic.Content.Asset<Texture2D>).GetField("ownValue", Any).SetValue(asset, tex);
            typeof(ReLogic.Content.Asset<Texture2D>).GetProperty("State").GetSetMethod(true).Invoke(asset, new object[] { ReLogic.Content.AssetState.Loaded });
            Terraria.GameContent.TextureAssets.Extra[id] = asset;
        }

        SeedProjTex(ProjectileID.FinalFractal, 32, 32);
        SeedItemTex(ItemID.Zenith, 76, 76);
        SeedExtraTex(98, 72, 72);
        SeedProjTex(711, 30, 90);
        ProjectileID.Sets.TrailCacheLength[ProjectileID.FinalFractal] = 60;
        ProjectileID.Sets.TrailCacheLength[711] = 20;
        Main.projFrames[ProjectileID.FinalFractal] = 1;
        Main.projFrames[711] = 1;

        // 1. Zenith (933)
        int zSlot = 0;
        Projectile zp = Main.projectile[zSlot];
        zp.SetDefaults(ProjectileID.FinalFractal);
        zp.whoAmI = zSlot;
        zp.active = true;
        zp.owner = 0;
        zp.ai[1] = ItemID.Zenith;
        zp.localAI[0] = 30f;
        zp.Opacity = 1f;
        zp.scale = 1f;
        zp.position = new Vector2(100 * 16f, 100 * 16f);
        zp.oldPos = new Vector2[60];
        zp.oldRot = new float[60];
        float[] zDepths = new float[60];
        for (int i = 0; i < 60; i++)
        {
            zp.oldPos[i] = zp.position + new Vector2(i * 4f, MathF.Sin(i * 0.2f) * 24f);
            zp.oldRot[i] = i * 0.1f;
            zDepths[i] = pz - i * 0.25f;
        }
        SetProjState(zSlot, zDepths[0], 0f, -1f, zDepths);

        if (!VanillaDraw3D.Capture(zp, Color.White))
            throw new Exception("Zenith capture produced nothing");
        if (VanillaDraw3D.LastSpriteCount < 2)
            throw new Exception($"Zenith expected multiple sprite quads (sword + ghosts + overlay + sparkle), got {VanillaDraw3D.LastSpriteCount}");
        if (VanillaDraw3D.LastStripCount < 1)
            throw new Exception($"Zenith expected VertexStrip ribbon, got {VanillaDraw3D.LastStripCount}");
        // Verify real size (76 px = 4.75 tiles, never squeezed to 1.2)
        bool foundFullSize = false;
        foreach (var sp in VanillaDraw3D.CapturedSprites)
            if (sp.Texture?.Width == 76 && sp.Scale.X >= 0.99f) foundFullSize = true;
        if (!foundFullSize)
            throw new Exception("Zenith sword sprite was not captured at full 76 px scale");
        // Verify distinct old depths in Projectile3D trail
        float d20 = 0f;
        if (!Projectile3D.TryGetOldDepth(zp, 0, out float d0) || !Projectile3D.TryGetOldDepth(zp, 20, out d20) || MathF.Abs(d0 - d20) < 1f)
            throw new Exception($"Zenith trail depths did not preserve old depth ({d0} vs {d20})");

        // 2. Betsy's Wrath (711)
        int bSlot = 1;
        Projectile bp = Main.projectile[bSlot];
        bp.SetDefaults(711);
        bp.whoAmI = bSlot;
        bp.active = true;
        bp.owner = 0;
        bp.alpha = 0;
        bp.scale = 0.7f;
        bp.position = new Vector2(110 * 16f, 98 * 16f);
        bp.oldPos = new Vector2[20];
        bp.oldRot = new float[20];
        float[] bDepths = new float[20];
        for (int i = 0; i < 20; i++)
        {
            bp.oldPos[i] = bp.position - new Vector2(i * 6f, i * 2f);
            bp.oldRot[i] = 0.4f;
            bDepths[i] = pz - i * 0.35f;
        }
        SetProjState(bSlot, bDepths[0], 1f, 0f, bDepths);

        if (!VanillaDraw3D.Capture(bp, Color.White))
            throw new Exception("Betsy's Wrath capture produced nothing");
        if (VanillaDraw3D.LastSpriteCount < 4)
            throw new Exception($"Betsy's Wrath expected multiple trail quads, got {VanillaDraw3D.LastSpriteCount}");
        bool hasPurple = false;
        foreach (var sp in VanillaDraw3D.CapturedSprites)
            if (sp.Color.B > sp.Color.G + 30 && sp.Color.R > 40) hasPurple = true;
        if (!hasPurple)
            throw new Exception("Betsy's Wrath trail lacked purple colour ramp");
        float bd12 = 0f;
        if (!Projectile3D.TryGetOldDepth(bp, 0, out float bd0) || !Projectile3D.TryGetOldDepth(bp, 12, out bd12) || MathF.Abs(bd0 - bd12) < 1f)
            throw new Exception($"Betsy's Wrath trail depths did not preserve old depth ({bd0} vs {bd12})");
    }

    // Fails on c77aa4d (Melee3D.HandlesExclusively took over Terra Blade, Night's Edge, Starfury, Spear, etc.)
    // Passes now: they route through vanilla ItemCheck -> Projectile3D -> VanillaDraw3D and hit once.
    public static void TakenOverWeaponsUseVanillaPath()
    {
        EnsureWorld();
        Enemy3D.Reset();
        Main.dedServ = true;
        Main.gameMenu = false;
        Main.screenWidth = 1920; Main.screenHeight = 1080;
        Main.projFrames[ProjectileID.TerraBlade2] = 4;
        Main.projFrames[ProjectileID.TerraBlade2Shot] = 4;
        if (Terraria.GameContent.TextureAssets.Extra[98]?.Value == null)
        {
            var tex = RendererChecks.FakeTexture(32, 32);
            var asset = (ReLogic.Content.Asset<Texture2D>)Activator.CreateInstance(typeof(ReLogic.Content.Asset<Texture2D>), Any, null, new object[] { "e98" }, null);
            typeof(ReLogic.Content.Asset<Texture2D>).GetField("ownValue", Any).SetValue(asset, tex);
            typeof(ReLogic.Content.Asset<Texture2D>).GetProperty("State").GetSetMethod(true).Invoke(asset, new object[] { ReLogic.Content.AssetState.Loaded });
            Terraria.GameContent.TextureAssets.Extra[98] = asset;
        }
        using var active = new MonoMod.RuntimeDetour.Hook(
            typeof(TerrariumSystem).GetProperty("Active3D", Any).GetGetMethod(true),
            new Func<Func<bool>, bool>(_ => true));
        using var particlesHook = new MonoMod.RuntimeDetour.Hook(
            typeof(Terraria.GameContent.Drawing.ParticleOrchestrator).GetMethod("SpawnParticlesDirect", Any),
            new Action<Action<Terraria.GameContent.Drawing.ParticleOrchestraType, Terraria.GameContent.Drawing.ParticleOrchestraSettings>, Terraria.GameContent.Drawing.ParticleOrchestraType, Terraria.GameContent.Drawing.ParticleOrchestraSettings>((_, _, _) => { }));
        using var addLightHook = new MonoMod.RuntimeDetour.Hook(
            typeof(Lighting).GetMethod("AddLight", new[] { typeof(int), typeof(int), typeof(float), typeof(float), typeof(float) }),
            new Action<Action<int, int, float, float, float>, int, int, float, float, float>((_, _, _, _, _, _) => { }));
        using var addLightVecHook = new MonoMod.RuntimeDetour.Hook(
            typeof(Lighting).GetMethod("AddLight", new[] { typeof(Vector2), typeof(float), typeof(float), typeof(float) }),
            new Action<Action<Vector2, float, float, float>, Vector2, float, float, float>((_, _, _, _, _) => { }));
        using var getLightHook = new MonoMod.RuntimeDetour.Hook(
            typeof(Lighting).GetMethod("GetColor", new[] { typeof(int), typeof(int) }),
            new Func<Func<int, int, Color>, int, int, Color>((_, _, _) => Color.White));
        using var getLightPtHook = new MonoMod.RuntimeDetour.Hook(
            typeof(Lighting).GetMethod("GetColor", new[] { typeof(Point), typeof(Color) }),
            new Func<Func<Point, Color, Color>, Point, Color, Color>((_, _, c) => c));

        int[] pureVanilla = {
            ItemID.TerraBlade, ItemID.NightsEdge, ItemID.Zenith,
            ItemID.Spear, ItemID.DarkLance, ItemID.Sunfury, ItemID.WoodenBoomerang
        };
        foreach (int id in pureVanilla)
        {
            var item = new Item();
            item.SetDefaults(id);
            if (Melee3D.HandlesExclusively(item))
                throw new Exception($"Item {id} (noMelee) is still exclusively intercepted by Melee3D");
            if (Melee3D.IsMeleeWeapon(item))
                throw new Exception($"Item {id} (noMelee) still returns true from Melee3D.IsMeleeWeapon (would double-swing)");
        }

        // Swords whose blade also hits in vanilla (noMelee == false) MUST keep Melee3D's 3D swing
        // and depth-correct blade hit, while HandlesExclusively returns false so vanilla fires the projectile once.
        int[] hybridSwords = { ItemID.Starfury, ItemID.EnchantedSword, ItemID.IceBlade, ItemID.BladeofGrass };
        foreach (int id in hybridSwords)
        {
            var item = new Item();
            item.SetDefaults(id);
            if (Melee3D.HandlesExclusively(item))
                throw new Exception($"Hybrid sword {id} must NOT be exclusively intercepted (vanilla must fire projectile)");
            if (!Melee3D.IsMeleeWeapon(item))
                throw new Exception($"Hybrid sword {id} lost Melee3D 3D swing / depth-correct blade hitbox");
        }

        // Fire real Terra Blade along -Z through Projectile3D.RunItemCheckIn3D and verify it spawns vanilla proj
        // and hits a target in depth via vanilla projectile update (not Melee3D).
        var player = Main.player[0] ??= new Player();
        player.whoAmI = 0; player.active = true; player.dead = false;
        player.statLife = player.statLifeMax2 = 400;
        player.gravDir = 1f;
        player.position = new Vector2(100 * 16f, 100 * 16f);
        Main.myPlayer = 0;
        float pz = World3D.HomeZ + 10f;
        TerrariumSystem.Player.Position = new Vector3(100.5f, -103f, pz);
        TerrariumSystem.Player.Yaw = 0f;
        TerrariumSystem.Player.Pitch = 0f;
        Vector3 eye = TerrariumSystem.Player.Position + new Vector3(0f, Player3D.EyeHeight, 0f);

        var tb = new Item();
        tb.SetDefaults(ItemID.TerraBlade);
        player.inventory[0] = tb;
        player.selectedItem = 0;
        Terraria.ID.ContentSamples.ItemsByType[tb.type] = tb;
        player.controlUseItem = true;
        player.releaseUseItem = true;
        player.itemAnimation = 0;
        player.itemTime = 0;

        using var previewHook = new MonoMod.RuntimeDetour.Hook(
            typeof(Player).GetMethod("UpdatePlacementPreview", Any),
            new Action<Action<Player, Item>, Player, Item>((_, _, _) => { }));
        using var instrHook = new MonoMod.RuntimeDetour.Hook(
            typeof(Player).GetMethod("ItemCheck_PlayInstruments", Any),
            new Action<Action<Player, Item>, Player, Item>((_, _, _) => { }));
        using var switchTilesHook = new MonoMod.RuntimeDetour.Hook(
            typeof(Main).Assembly.GetType("Terraria.ModLoader.TileLoader").GetMethod("SwitchTiles", Any),
            new Func<Func<int, int, int, Entity, Vector2, int, int, Vector2, int, bool>, int, int, int, Entity, Vector2, int, int, Vector2, int, bool>((_, _, _, _, _, _, _, _, _, _) => false));
        using var combatTextHook = new MonoMod.RuntimeDetour.Hook(
            typeof(CombatText).GetMethod("NewText", new[] { typeof(Rectangle), typeof(Color), typeof(string), typeof(bool), typeof(bool) }),
            new Func<Func<Rectangle, Color, string, bool, bool, int>, Rectangle, Color, string, bool, bool, int>((_, _, _, _, _, _) => 0));
        using var achieveHook = new MonoMod.RuntimeDetour.Hook(
            typeof(Terraria.GameContent.Achievements.AchievementsHelper).GetMethod("HandleSpecialEvent", Any),
            new Action<Action<Player, int>, Player, int>((_, _, _) => { }));

        for (int i = 0; i < Main.projectile.Length; i++) { Main.projectile[i] ??= new Projectile(); Main.projectile[i].active = false; }
        for (int i = 0; i < Main.maxNPCs; i++) Main.npc[i] = new NPC { whoAmI = i };
        Enemy3D.Reset(); Projectile3D.Reset(); Melee3D.Reset();

        int npcIdx = 0;
        var npc = Main.npc[npcIdx];
        npc.SetDefaults(NPCID.BlueSlime);
        npc.whoAmI = npcIdx; npc.active = true; npc.friendly = false; npc.dontTakeDamage = false;
        npc.life = npc.lifeMax = 500;
        npc.defense = 0;
        npc.width = 48; npc.height = 48;
        Vector3 targetCenter = new(100.5f, -100.9f, pz - 4f);
        npc.Center = new Vector2(targetCenter.X * 16f, -targetCenter.Y * 16f);
        var states = (Array)typeof(Enemy3D).GetField("States", Any).GetValue(null);
        object st = states.GetValue(npcIdx);
        Type stType = st.GetType();
        stType.GetField("Active").SetValue(st, true);
        stType.GetField("Pos").SetValue(st, new Vector3(targetCenter.X, targetCenter.Y - npc.height / 32f, targetCenter.Z));
        states.SetValue(st, npcIdx);

        bool meleeTook = Melee3D.TryAttack(player, TerrariumSystem.Player, eye, -Vector3.UnitZ, out _);
        if (meleeTook)
            throw new Exception("Melee3D.TryAttack must NOT take over Terra Blade");

        int spawned = Projectile3D.RunItemCheckIn3D(static p => p.ItemCheck(), player, eye, -Vector3.UnitZ);
        if (spawned <= 0)
            throw new Exception("Terra Blade via vanilla ItemCheck spawned 0 projectiles");

        // Prove the spawned projectile goes through vanilla capture drawing AND hits the enemy once in depth.
        VanillaDraw3D.InstallHooks();
        int capturedCount = 0;
        int lifeBefore = npc.life;
        int hits = 0;
        for (int t = 0; t < 25; t++)
        {
            int prev = npc.life;
            for (int i = 0; i < Main.maxProjectiles; i++)
            {
                var pr = Main.projectile[i];
                if (!pr.active) continue;
                pr.Update(i);
                if (!pr.active || pr.owner != player.whoAmI) continue;
                var cur = Terraria.GameContent.TextureAssets.Projectile[pr.type];
                if (cur == null || !cur.IsLoaded || cur.Value == null)
                {
                    var tex = RendererChecks.FakeTexture(64, 64);
                    var asset = (ReLogic.Content.Asset<Texture2D>)Activator.CreateInstance(typeof(ReLogic.Content.Asset<Texture2D>), Any, null, new object[] { "p" + pr.type }, null);
                    typeof(ReLogic.Content.Asset<Texture2D>).GetField("ownValue", Any).SetValue(asset, tex);
                    typeof(ReLogic.Content.Asset<Texture2D>).GetProperty("State").GetSetMethod(true).Invoke(asset, new object[] { ReLogic.Content.AssetState.Loaded });
                    Terraria.GameContent.TextureAssets.Projectile[pr.type] = asset;
                }
                bool savedDed = Main.dedServ;
                Main.dedServ = false;
                try
                {
                    if (VanillaDraw3D.Capture(pr, Color.White))
                        capturedCount += VanillaDraw3D.LastSpriteCount + VanillaDraw3D.LastStripCount;
                }
                finally { Main.dedServ = savedDed; }
            }
            if (npc.life < prev) hits++;
        }
        if (capturedCount <= 0)
            throw new Exception("Terra Blade vanilla projectile produced 0 captured draws");
        if (npc.life >= lifeBefore)
            throw new Exception($"Terra Blade vanilla projectile did not hit enemy at -Z (life {lifeBefore})");
        if (hits > 2)
            throw new Exception($"Terra Blade hit unexpectedly many times in one swing: {hits}");

        // Prove a hybrid sword (Starfury: noMelee == false, shoot > 0) hits an enemy on the player's
        // depth layer, does NOT hit an enemy far off in depth, and spawns the real projectile exactly once.
        foreach (var pr in Main.projectile) pr.active = false;
        Enemy3D.Reset(); Projectile3D.Reset(); Melee3D.Reset();
        var sf = new Item();
        sf.SetDefaults(ItemID.Starfury);
        player.inventory[0] = sf;
        player.selectedItem = 0;
        ContentSamples.ItemsByType[sf.type] = sf;
        player.controlUseItem = true;
        player.releaseUseItem = true;
        player.itemAnimation = 0;
        player.itemTime = 0;

        var nearNpc = Main.npc[0];
        nearNpc.SetDefaults(NPCID.BlueSlime);
        nearNpc.whoAmI = 0; nearNpc.active = true; nearNpc.friendly = false; nearNpc.dontTakeDamage = false;
        nearNpc.life = nearNpc.lifeMax = 500; nearNpc.defense = 0; nearNpc.width = 40; nearNpc.height = 40;
        Vector3 nearCenter = new(100.5f, -101.5f, pz - 2.5f);
        nearNpc.Center = new Vector2(nearCenter.X * 16f, -nearCenter.Y * 16f);
        st = states.GetValue(0);
        stType.GetField("Active").SetValue(st, true);
        stType.GetField("Pos").SetValue(st, new Vector3(nearCenter.X, nearCenter.Y - nearNpc.height / 32f, nearCenter.Z));
        states.SetValue(st, 0);

        // Far-depth enemy sits right in front of the player in 2D X/Y, but 14 tiles away in Z
        var farNpc = Main.npc[1];
        farNpc.SetDefaults(NPCID.BlueSlime);
        farNpc.whoAmI = 1; farNpc.active = true; farNpc.friendly = false; farNpc.dontTakeDamage = false;
        farNpc.life = farNpc.lifeMax = 500; farNpc.defense = 0; farNpc.width = 40; farNpc.height = 40;
        Vector3 farCenter = new(100.5f, -101.5f, pz - 14f);
        farNpc.Center = new Vector2(nearCenter.X * 16f, -nearCenter.Y * 16f);
        st = states.GetValue(1);
        stType.GetField("Active").SetValue(st, true);
        stType.GetField("Pos").SetValue(st, new Vector3(farCenter.X, farCenter.Y - farNpc.height / 32f, farCenter.Z));
        states.SetValue(st, 1);

        if (!Melee3D.TryAttack(player, TerrariumSystem.Player, eye, -Vector3.UnitZ, out _))
            throw new Exception("Melee3D.TryAttack must swing Starfury (noMelee == false)");
        int sfSpawned = Projectile3D.RunItemCheckIn3D(static p => p.ItemCheck(), player, eye, -Vector3.UnitZ);
        if (sfSpawned != 1)
            throw new Exception($"Starfury vanilla ItemCheck must spawn exactly 1 projectile, got {sfSpawned}");
        for (int t = 0; t < 20; t++) Melee3D.Update(1f / 60f, player, TerrariumSystem.Player);
        if (nearNpc.life >= 500)
            throw new Exception($"Starfury 3D swing failed to hit enemy in front on player's layer (life {nearNpc.life})");
        if (farNpc.life < 500)
            throw new Exception($"Starfury wrongly hit enemy 14 tiles off in depth (life {farNpc.life})");
    }

    // A sword's arc lies along the aim in the world, not on a sheet facing the camera; the wave it throws flies edge first.
    public static void SlashLiesAlongAim()
    {
        EnsureWorld();
        var plane = typeof(VanillaDraw3D).GetMethod("SlashPlane", Any);
        var states = (Array)typeof(Projectile3D).GetField("States", Any).GetValue(null);
        Projectile p = Main.projectile[5];
        foreach (Vector3 way in new Vector3[] { new(0, 0, -1), new(1, 0, 0), new(-0.6f, 0.4f, 0.7f), new(0.1f, -0.6f, 0.8f) })
            foreach (bool swing in new[] { true, false })
            {
                Vector3 aim = Vector3.Normalize(way), right = Vector3.Normalize(Vector3.Cross(aim, Vector3.Up));
                p.SetDefaults(swing ? ProjectileID.TerraBlade2 : ProjectileID.TerraBlade2Shot);
                (p.whoAmI, p.active, p.velocity) = (5, true, new Vector2(aim.X, -aim.Y));
                p.ai[0] = 1f;
                object state = states.GetValue(5);
                state.GetType().GetField("Set").SetValue(state, true);
                state.GetType().GetField("Vz").SetValue(state, aim.Z);
                states.SetValue(state, 5);
                object[] args = { p, swing, true, null, null, null };
                plane.Invoke(null, args);
                Vector3 along = (Vector3)args[3], side = (Vector3)args[4];
                Checks.Assert(MathF.Abs(Vector3.Dot(along, side)) < 0.001f && Vector3.Dot(side, right) > 0.9f, $"slash at {way} is not from the right: {side}");
                Checks.Assert(Vector3.Dot(along, aim) > (swing ? 0.95f : 0.9f) && along.Y > aim.Y - 0.01f, $"slash at {way} points to {along}");
            }
        p.active = false;
        Projectile3D.Reset();
    }

    public static void DustUsesSpawnerDepth()
    {
        EnsureWorld();
        using var active = new MonoMod.RuntimeDetour.Hook(
            typeof(TerrariumSystem).GetProperty("Active3D", Any).GetGetMethod(true),
            new Func<Func<bool>, bool>(_ => true));

        float homeZ = World3D.HomeZ;
        float spawnerZ = Math.Clamp(homeZ + 18f, 2f, World3D.Depth - 2f);
        SeedPlayer(spawnerZ);

        Main.maxDustToDraw = 6000;
        Main.gameMenu = false;
        Main.gamePaused = false;
        WorldGen.gen = false;
        bool savedDed = Main.dedServ;
        Vector2 savedScreen = Main.screenPosition;
        int savedW = Main.screenWidth, savedH = Main.screenHeight;
        Main.dedServ = false;
        Main.screenWidth = 1920; Main.screenHeight = 1080;
        Main.screenPosition = new Vector2(100 * 16f - 960f, 100 * 16f - 540f);
        try
        {
            // Dust spawned with NO active spawner falls back to HomeZAt
            int freeIdx = Dust.NewDust(new Vector2(100 * 16f, 100 * 16f), 8, 8, 6);
            if (freeIdx >= Main.maxDust)
                throw new Exception($"Free dust failed to spawn (idx={freeIdx})");
            float freeZ = Dust3D.GetZ(freeIdx);
            float expectedHome = World3D.HomeZAt(new Vector2(100 * 16f, 100 * 16f));
            if (MathF.Abs(freeZ - expectedHome) > 1.5f)
                throw new Exception($"Free dust should use HomeZAt ({expectedHome}), got {freeZ}");

            // Betsy's Wrath (711) spawns Dust 55 inside its real VanillaAI on tick 0 (localAI[0] == 0).
            int slot = 2;
            Projectile p = Main.projectile[slot];
            p.SetDefaults(711);
            p.whoAmI = slot;
            p.active = true;
            p.owner = 0;
            p.localAI[0] = 0f;
            p.position = new Vector2(102 * 16f, 100 * 16f);
            p.velocity = new Vector2(8f, 0f);
            SetProjState(slot, spawnerZ, 0f, -1f, new[] { spawnerZ });
            Array.ForEach(Main.dust, d => d.active = false);

            p.Update(slot);

            int spawnedIdx = -1;
            for (int i = 0; i < Main.maxDust; i++)
                if (Main.dust[i] is { active: true, type: 55 }) { spawnedIdx = i; break; }

            if (spawnedIdx < 0)
                throw new Exception("Real Betsy's Wrath Update did not spawn Dust 55");
            float gotZ = Dust3D.GetZ(spawnedIdx);
            if (MathF.Abs(gotZ - spawnerZ) > 0.5f)
                throw new Exception($"Spawner-depth dust expected {spawnerZ:0.00}, got {gotZ:0.00}");
        }
        finally
        {
            Main.dedServ = savedDed;
            Main.screenPosition = savedScreen;
            Main.screenWidth = savedW;
            Main.screenHeight = savedH;
        }
    }

    public static void StateRestoredOnThrow()
    {
        EnsureWorld();
        Vector2 savedScreen = new(123f, 456f);
        Main.screenPosition = savedScreen;
        Main.gameMenu = false;
        Entity savedEntity = Main.projectile[0];
        Main.CurrentDrawnEntity = savedEntity;
        Main.CurrentDrawnEntityShader = 7;

        var p = Main.projectile[0];
        p.active = true;
        p.owner = 0;
        Main.player[0] ??= new Player();

        bool threw = false;
        try
        {
            VanillaDraw3D.CaptureWith(p, Color.White, _ => throw new InvalidOperationException("boom"));
        }
        catch (InvalidOperationException)
        {
            threw = true;
        }
        if (!threw) throw new Exception("Expected forced exception to propagate");
        if (Main.screenPosition != savedScreen)
            throw new Exception($"screenPosition leaked: {Main.screenPosition} vs {savedScreen}");
        if (Main.gameMenu)
            throw new Exception("gameMenu leaked");
        if (!ReferenceEquals(Main.CurrentDrawnEntity, savedEntity))
            throw new Exception("CurrentDrawnEntity leaked");
        if (Main.CurrentDrawnEntityShader != 7)
            throw new Exception($"CurrentDrawnEntityShader leaked: {Main.CurrentDrawnEntityShader}");
    }

    // CPU benchmark: 200 trailing projectiles captured + 3000 active dust scanned
    public static void BenchAttackVfx()
    {
        EnsureWorld();
        using var active = new MonoMod.RuntimeDetour.Hook(
            typeof(TerrariumSystem).GetProperty("Active3D", Any).GetGetMethod(true),
            new Func<Func<bool>, bool>(_ => true));

        float pz = World3D.HomeZ;
        SeedPlayer(pz);

        var tex = RendererChecks.FakeTexture(30, 90);
        var asset = (ReLogic.Content.Asset<Texture2D>)Activator.CreateInstance(typeof(ReLogic.Content.Asset<Texture2D>), Any, null, new object[] { "b711" }, null);
        typeof(ReLogic.Content.Asset<Texture2D>).GetField("ownValue", Any).SetValue(asset, tex);
        typeof(ReLogic.Content.Asset<Texture2D>).GetProperty("State").GetSetMethod(true).Invoke(asset, new object[] { ReLogic.Content.AssetState.Loaded });
        Terraria.GameContent.TextureAssets.Projectile[711] = asset;
        ProjectileID.Sets.TrailCacheLength[711] = 20;
        Main.projFrames[711] = 1;

        for (int i = 0; i < 200; i++)
        {
            var pr = Main.projectile[i];
            pr.SetDefaults(711);
            pr.whoAmI = i;
            pr.active = true;
            pr.owner = 0;
            pr.alpha = 0;
            pr.scale = 0.7f;
            pr.position = new Vector2((90 + (i % 20)) * 16f, (95 + (i / 20)) * 16f);
            pr.oldPos = new Vector2[20];
            pr.oldRot = new float[20];
            float[] ds = new float[20];
            for (int k = 0; k < 20; k++) { pr.oldPos[k] = pr.position - new Vector2(k * 4f, 0f); ds[k] = pz - k * 0.1f; }
            SetProjState(i, pz, 1f, 0f, ds);
        }
        for (int i = 0; i < 3000; i++)
        {
            var d = Main.dust[i];
            d.active = true;
            d.position = new Vector2((90 + (i % 40)) * 16f, (90 + (i / 40)) * 16f);
            d.scale = 0.9f;
            d.alpha = 50;
            d.type = 55;
            d.frame = new Rectangle(0, 0, 8, 8);
            Dust3D.SetTestDepth(i, pz);
        }

        // Warmup
        for (int i = 0; i < 200; i++) VanillaDraw3D.Capture(Main.projectile[i], Color.White);

        var sw = Stopwatch.StartNew();
        int sprites = 0;
        for (int frame = 0; frame < 5; frame++)
        {
            for (int i = 0; i < 200; i++)
            {
                VanillaDraw3D.Capture(Main.projectile[i], Color.White);
                sprites += VanillaDraw3D.LastSpriteCount;
            }
        }
        double captureMs = sw.Elapsed.TotalMilliseconds / 5.0;

        sw.Restart();
        int visibleDust = 0;
        for (int frame = 0; frame < 20; frame++)
        {
            for (int i = 0; i < 3000; i++)
            {
                var d = Main.dust[i];
                if (!d.active || d.alpha >= 255) continue;
                _ = Dust3D.GetZ(i);
                _ = d.GetAlpha(Color.White);
                visibleDust++;
            }
        }
        double dustMs = sw.Elapsed.TotalMilliseconds / 20.0;
        Console.WriteLine($"  200 trailing projs capture: {captureMs:0.00} ms/frame ({sprites / 5} quads/frame) | 3000 dust CPU prep: {dustMs:0.00} ms/frame");
    }
}
