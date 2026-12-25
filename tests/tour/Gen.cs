using System; using System.IO; using System.Linq; using System.Reflection; using System.Diagnostics;
using Terraria; using Terraria.ID; using Terraria.IO; using Terraria.WorldBuilding; using Terrarium3D.Tests; using MonoMod.RuntimeDetour;
// Generates a small world with the game's own generator and saves its tiles.
internal static class Gen
{
    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    static readonly System.Collections.Generic.List<Hook> hooks = new(); static int chances;
    static string NameOf(Type t) { try { return t.FullName ?? ""; } catch { return ""; } }
    static void Try(string what, Action a) { try { a(); Console.WriteLine("ok " + what); } catch (Exception e) { Console.WriteLine("!! " + what + ": " + (e.InnerException ?? e)); } }
    delegate void Modify(System.Collections.Generic.List<GenPass> list, ref double total);
    delegate void ModifyHook(Modify orig, System.Collections.Generic.List<GenPass> list, ref double total);
    internal static int Run(string[] args)
    {
        int seed = int.Parse(args[1]);
        Headless.Init();
        foreach (var f in new[] { "killHook", "placeHook" }) ((Hook)typeof(Headless).GetField(f, Any).GetValue(null)).Dispose();
        Try("lang", () => Terraria.Localization.LanguageManager.Instance.SetLanguage(Terraria.Localization.GameCulture.DefaultCulture));
        Try("langinit", () => typeof(Lang).GetMethod("InitializeLegacyLocalization", Any).Invoke(null, null));
        Try("samples", () => ContentSamples.Initialize());
        Try("objdata", () => { if (typeof(Terraria.ObjectData.TileObjectData).GetField("_data", Any).GetValue(null) == null) Terraria.ObjectData.TileObjectData.Initialize(); });
        for (int i = 0; i < Terraria.Main.npc.Length; i++) Terraria.Main.npc[i] ??= new NPC();
        for (int i = 0; i < Terraria.Main.projectile.Length; i++) Terraria.Main.projectile[i] ??= new Projectile();
        for (int i = 0; i < Terraria.Main.player.Length; i++) Terraria.Main.player[i] ??= new Player();
        Terraria.Main.maxTilesX = 4200; Terraria.Main.maxTilesY = 1200;
        Terraria.Main.rand = new Terraria.Utilities.UnifiedRandom(seed);
        Terraria.Main.gameMenu = true;
        Try("file", () => { var d = new WorldFileData(Path.Combine(Path.GetTempPath(), "Terrarium3D.Tests", "none.wld"), false) { Name = "gen" }; d.SetSeed(seed.ToString()); d.SetWorldSize(4200, 1200);
            typeof(Terraria.Main).GetField("ActiveWorldFileData", Any).SetValue(null, d); });
        Terraria.Main.instance ??= (Terraria.Main)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Terraria.Main));
        hooks.Add(new Hook(typeof(Terraria.Main).GetMethod("ClearCachedTileDraws", Any), new Action<Action<Terraria.Main>, Terraria.Main>((_, _) => { })));
        AppDomain.CurrentDomain.FirstChanceException += (_, e) => { if (chances++ < 12) Console.WriteLine("chance " + e.Exception.GetType().Name + " " + e.Exception.Message + "\n" + string.Join("\n", new StackTrace(1).ToString().Split('\n').Take(9))); };
        Try("loaders", () => {
            Type[] all; try { all = typeof(Terraria.Main).Assembly.GetTypes(); } catch (ReflectionTypeLoadException e) { all = e.Types; }
            foreach (var type in all)
                if (type != null && NameOf(type).StartsWith("Terraria.ModLoader.") && type.Name.EndsWith("Loader") && !type.ContainsGenericParameters)
                    foreach (var f in type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                        if (f.FieldType.IsArray && !f.IsLiteral && f.GetValue(null) == null)
                            f.SetValue(null, Array.CreateInstance(f.FieldType.GetElementType(), 0));
        });
        hooks.Add(new Hook(typeof(Terraria.Main).GetMethod("ShouldShowInvisibleWalls", Any), new Func<Func<bool>, bool>(_ => false)));
        hooks.Add(new Hook(typeof(Terraria.Main).GetMethod("UpdateTimeRate", Any), new Action<Action>(_ => { })));
        Try("framing", () => Terraria.Framing.Initialize());
        Try("wiring", () => Wiring.Initialize());
        Try("passes", () => typeof(WorldGen).GetMethod("AddGenPasses", Any).Invoke(null, null));
        hooks.Add(new Hook(typeof(Terraria.ModLoader.SystemLoader).GetMethod("ModifyWorldGenTasks", Any), new ModifyHook((Modify _, System.Collections.Generic.List<GenPass> list, ref double total) =>
        { int n = list.Count; Terrarium3D.CaveHeight3D.AddPasses(list, ref total, (Terrarium3D.CaveHeight)int.Parse(args[2]), seed); Console.WriteLine($"passes {n} -> {list.Count}"); })));
        Try("clear", () => WorldGen.clearWorld());
        var clock = Stopwatch.StartNew();
        Try("gen", () => WorldGen.GenerateWorld(seed, new GenerationProgress()));
        Console.WriteLine($"{clock.Elapsed.TotalSeconds:0.0}s surface {Terraria.Main.worldSurface} rock {Terraria.Main.rockLayer} dungeon {Terraria.Main.dungeonX},{Terraria.Main.dungeonY} id {Terraria.Main.worldID}");
        using var w = new BinaryWriter(File.Create(args[0]));
        w.Write(Terraria.Main.maxTilesX); w.Write(Terraria.Main.maxTilesY); w.Write(Terraria.Main.worldSurface); w.Write(Terraria.Main.rockLayer); w.Write(Terraria.Main.dungeonX); w.Write(Terraria.Main.dungeonY); w.Write(Terraria.Main.spawnTileX); w.Write(Terraria.Main.spawnTileY);
        for (int x = 0; x < Terraria.Main.maxTilesX; x++) for (int y = 0; y < Terraria.Main.maxTilesY; y++)
        {
            Tile t = Terraria.Main.tile[x, y];
            w.Write((byte)((t.HasTile ? 1 : 0) | (t.IsHalfBlock ? 2 : 0) | (int)t.Slope << 2 | t.LiquidType << 5)); w.Write(t.TileType); w.Write(t.WallType); w.Write(t.LiquidAmount); w.Write(t.TileFrameX); w.Write(t.TileFrameY);
        }
        return 0;
    }
}
