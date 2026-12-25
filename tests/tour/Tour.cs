using System; using System.Collections.Generic; using System.IO; using System.Linq;
using Microsoft.Xna.Framework; using Microsoft.Xna.Framework.Graphics;
using Terraria; using Terraria.GameContent; using Terraria.ID; using Terrarium3D; using Terrarium3D.Tests;
namespace RenderTool;
internal static partial class Tool
{
    private sealed record Place(string Name, string Zone, Func<int, int, Tile, bool> Is, int Y0, int Y1, bool Outside = false);
    private static Vector3[] glow; private static int gx, gy, gw, gh;

    // Finds every kind of place in the world, takes the 2D picture and two 3D ones, and puts them
    // side by side in sheet1.png, sheet2.png... `place@x,y,z,yaw,pitch` takes that one shot instead,
    // for a before and after from the same spot.
    private static void RenderTour(string[] args)
    {
        int width, height; var used = new HashSet<ushort>(); var walls = new HashSet<ushort>();
        using (var r = new BinaryReader(new MemoryStream(File.ReadAllBytes(args[1]))))
        {
            width = Terraria.Main.maxTilesX = r.ReadInt32(); height = Terraria.Main.maxTilesY = r.ReadInt32();
            Terraria.Main.worldSurface = r.ReadDouble(); Terraria.Main.rockLayer = r.ReadDouble();
            Terraria.Main.dungeonX = r.ReadInt32(); Terraria.Main.dungeonY = r.ReadInt32(); Terraria.Main.spawnTileX = r.ReadInt32(); Terraria.Main.spawnTileY = r.ReadInt32();
            Terraria.Main.tile = Headless.NewTilemap(width + 1, height + 1);
            for (int x = 0; x < width; x++) for (int y = 0; y < height; y++)
            {
                Tile t = Terraria.Main.tile[x, y]; int f = r.ReadByte();
                t.HasTile = (f & 1) != 0; t.IsHalfBlock = (f & 2) != 0; t.Slope = (SlopeType)(f >> 2 & 7); t.LiquidType = f >> 5;
                t.TileType = r.ReadUInt16(); t.WallType = r.ReadUInt16(); t.LiquidAmount = r.ReadByte(); t.TileFrameX = r.ReadInt16(); t.TileFrameY = r.ReadInt16();
                if (t.HasTile) used.Add(t.TileType); if (t.WallType != 0) walls.Add(t.WallType);
            }
        }
        if (typeof(Terraria.ObjectData.TileObjectData).GetField("_data", Any).GetValue(null) == null) Terraria.ObjectData.TileObjectData.Initialize();
        foreach (ushort t in used) InjectAsset(TextureAssets.Tile, t, "Tiles_" + t);
        foreach (ushort t in walls) InjectAsset(TextureAssets.Wall, t, "Wall_" + t);
        for (int i = 0; i < TextureAssets.TreeTop.Length; i++) { InjectAsset(TextureAssets.TreeTop, i, "Tree_Tops_" + i); InjectAsset(TextureAssets.TreeBranch, i, "Tree_Branches_" + i); }
        try { TextureAssets.ShroomCap = MakeAsset("Shroom_Tops", "Shroom_Tops"); } catch { }
        Relief3D.SetShape(LandShape.Round);
        World3D.Reset(); Liquid3D.Reset(); Waterfall3D.Reset();
        Ramps3D.Wanted = () => GroundShape.Cubes;

        int surf = (int)Terraria.Main.worldSurface, rock = (int)Terraria.Main.rockLayer, hell = Terraria.Main.UnderworldLayer;
        bool T(Tile t, params int[] ids) => t.HasTile && Array.IndexOf(ids, t.TileType) >= 0;
        bool Wl(Tile t, params int[] ids) => Array.IndexOf(ids, t.WallType) >= 0;
        bool Open(Tile t) => !t.HasTile && t.LiquidAmount == 0;
        int mid = 90;
        var places = new List<Place>
        {
            new("forest", "", (x, y, t) => T(t, 2, 5) && Math.Abs(x - Terraria.Main.spawnTileX) < 160, mid, surf),
            new("living-tree", "", (x, y, t) => T(t, 191, 192), mid, surf, true),
            new("ocean", "beach", (x, y, t) => T(t, 53, 81, 323) && (x < 420 || x > width - 420) && Open(Terraria.Main.tile[x, y - 1]), mid, surf),
            new("snow", "snow", (x, y, t) => T(t, 147) && Terraria.Main.tile[x, y - 1].WallType == 0 && Open(Terraria.Main.tile[x, y - 1]), mid, surf),
            new("desert", "desert", (x, y, t) => T(t, 53, 80) && x > 400 && x < width - 400 && Open(Terraria.Main.tile[x, y - 1]), mid, surf),
            new("jungle", "jungle", (x, y, t) => T(t, 60) && Open(Terraria.Main.tile[x, y - 1]), mid, surf),
            new("evil-surface", "evil", (x, y, t) => T(t, 23, 199) && Open(Terraria.Main.tile[x, y - 1]), mid, surf),
            new("sky-island", "", (x, y, t) => T(t, 189, 202), 40, surf - 60, true),
            new("dungeon-entrance", "", (x, y, t) => T(t, 41, 43, 44) && Math.Abs(x - Terraria.Main.dungeonX) < 60 && Open(Terraria.Main.tile[x, y - 1]) && Terraria.Main.tile[x, y - 1].WallType == 0, mid, surf + 20, true),
            new("dungeon", "dungeon", (x, y, t) => Open(t) && t.WallType != 0 && Terraria.Main.wallDungeon[t.WallType], rock, hell),
            new("cave", "", (x, y, t) => Open(t) && Wl(t, 0, 2, 59, 54, 55, 56, 57, 58), surf + 20, rock),
            new("deep-cave", "", (x, y, t) => T(t, 1) && Open(Terraria.Main.tile[x, y - 1]), rock + 60, hell - 60),
            new("cabin", "", (x, y, t) => Wl(t, 27, 4, 10) || T(t, 21, 19) && t.WallType != 0, surf + 30, hell - 40, true),
            new("ice-cave", "snow", (x, y, t) => T(t, 161, 163, 200) && Open(Terraria.Main.tile[x, y - 1]), surf + 40, hell - 60),
            new("jungle-cave", "jungle", (x, y, t) => T(t, 60, 61, 74) && Open(Terraria.Main.tile[x, y - 1]), surf + 60, hell - 60),
            new("beehive", "jungle", (x, y, t) => T(t, 225) || Wl(t, 86), surf, hell),
            new("temple", "jungle", (x, y, t) => Open(t) && Wl(t, 87), surf, hell),
            new("mushroom", "glow", (x, y, t) => T(t, 70, 71, 72), surf + 40, hell),
            new("marble", "", (x, y, t) => T(t, 367), surf, hell),
            new("granite", "", (x, y, t) => T(t, 368), surf, hell),
            new("spider", "", (x, y, t) => Wl(t, 62), surf, hell),
            new("evil-chasm", "evil", (x, y, t) => T(t, 25, 203) && Open(Terraria.Main.tile[x, y - 1]) || T(t, 31), surf - 20, hell),
            new("under-desert", "desert", (x, y, t) => T(t, 396, 397, 404) && Open(Terraria.Main.tile[x, y - 1]), surf + 40, hell),
            new("hell", "hell", (x, y, t) => T(t, 57, 58) && Open(Terraria.Main.tile[x, y - 1]), hell, height - 20),
            new("hell-tower", "hell", (x, y, t) => T(t, 75, 76), hell, height - 20, true),
        };

        var renderer = CreateRenderer();
        renderer.WantedSurfaceBackground = () => BackgroundStyle.TerracedBiomeRidges;
        var target = new RenderTarget2D(gd, W, H, false, SurfaceFormat.Color, DepthFormat.Depth24Stencil8);
        SetWeather("day");
        CaveLight3D.ClearOverride();
        var batch = new SpriteBatch(gd); var rows = new List<(string, List<Color[]>)>();
        foreach (Place place in places)
        {
            var asked = args[2..].Where(a => a.Split('@')[0] == place.Name).ToList();
            if (args.Length > 2 && asked.Count == 0) continue;
            if (!Busiest(place, width, height, out int sx, out int sy)) { Console.WriteLine($"tour {place.Name}: none in this world"); continue; }
            bool under = sy > surf + 5;
            Light(sx, sy, surf);
            lightFunc = (x, y) => x < gx || y < gy || x >= gx + gw || y >= gy + gh ? (under ? new Color(80, 80, 80) : Color.White) : new Color(Vector3.Max(glow[(y - gy) * gw + x - gx], new Vector3(0.34f)));
            Zones(place.Zone, under, sy > rock, sy >= hell);
            Color clear = under ? new Color(6, 6, 9) : Terraria.Main.ColorOfTheSkies;
            var flat = Flat(batch, sx, sy, clear); Png(Path.Combine(outDir, place.Name + "-2d.png"), flat, W, H);
            var fixedShots = asked.Where(a => a.Contains('@')).Select(a => a.Split('@')[1].Split(',').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray())
                .Select(v => new Player3D { Position = new Vector3(v[0], -v[1], v[2]), Yaw = MathHelper.ToRadians(v[3]), Pitch = MathHelper.ToRadians(v[4]) }).ToList();
            var shots = fixedShots.Count > 0 ? fixedShots : Views(place, sx, sy, !under);
            var row = new List<Color[]> { flat };
            for (int k = 0; k < shots.Count; k++)
            {
                var player = shots[k];
                Terraria.Main.LocalPlayer.position = new Vector2(player.Position.X * 16f, -player.Position.Y * 16f - 42f);
                SettleAll(renderer, player, under, holdTorch: under);
                if (!under) for (int i = 0; i < 1500 && !renderer.Ridge.Idle; i++) { SettleAll(renderer, player, false); System.Threading.Thread.Sleep(1); }
                Liquid3D.Prepare(player, under);
                CaptureFrame(renderer, target, player, clear);
                var shot = CaptureFrame(renderer, target, player, clear); row.Add(shot);
                Png(Path.Combine(outDir, $"{place.Name}-{(char)('a' + k)}.png"), shot, W, H);
                Console.WriteLine($"tour {place.Name}-{(char)('a' + k)} at {sx},{sy}: cam {player.Position.X:0.0},{-player.Position.Y:0.0},{player.Position.Z:0.0} yaw {MathHelper.ToDegrees(player.Yaw):0} pitch {MathHelper.ToDegrees(player.Pitch):0}");
            }
            rows.Add((place.Name, row));
        }
        for (int from = 0; from < rows.Count; from += 4)
            Sheet(rows.Skip(from).Take(4).ToList(), Path.Combine(outDir, $"sheet{from / 4 + 1}.png"));
    }

    private static void Sheet(List<(string Name, List<Color[]> Shots)> rows, string path)
    {
        const int w = W / 2, h = H / 2; int across = Math.Max(3, rows.Max(r => r.Shots.Count));
        var all = new Color[across * w * rows.Count * h];
        for (int j = 0; j < rows.Count; j++)
        {
            for (int i = 0; i < rows[j].Shots.Count; i++) for (int y = 0; y < h - 2; y++) for (int x = 0; x < w - 2; x++)
            {
                var s = rows[j].Shots[i]; int p = y * 2 * W + x * 2;
                all[(j * h + y) * across * w + i * w + x] = new Color((s[p].ToVector3() + s[p + 1].ToVector3() + s[p + W].ToVector3() + s[p + W + 1].ToVector3()) / 4f);
            }
            DrawBadge(all, across * w, rows.Count * h, 6, j * h + 6, rows[j].Name.ToUpperInvariant());
        }
        Png(path, all, across * w, rows.Count * h);
    }

    private static bool Busiest(Place p, int width, int height, out int bx, out int by)
    {
        const int cell = 12; int cw = width / cell + 1, ch = height / cell + 1; var n = new int[cw * ch];
        for (int x = 45; x < width - 45; x++) for (int y = Math.Max(45, p.Y0); y < Math.Min(height - 45, p.Y1); y++)
            if (p.Is(x, y, Terraria.Main.tile[x, y])) n[y / cell * cw + x / cell]++;
        int best = 0; bx = by = 0;
        for (int y = 1; y < ch - 1; y++) for (int x = 1; x < cw - 1; x++)
        {
            int s = 0; for (int j = -1; j <= 1; j++) for (int i = -1; i <= 1; i++) s += n[(y + j) * cw + x + i];
            if (s > best) { best = s; bx = x * cell + cell / 2; by = y * cell + cell / 2; }
        }
        return best > 12;
    }

    // Standing spots around the place, scored by what 35 rays of the view land on.
    private static List<Player3D> Views(Place p, int sx, int sy, bool outdoors)
    {
        var rng = new Random(5); var seen = new List<(float Score, Player3D Cam)>();
        for (int tries = 0; tries < 60000 && seen.Count < 1400; tries++)
        {
            int x = sx + rng.Next(-34, 35), y = sy + rng.Next(-26, 27), z = rng.Next(20, 76);
            if (!World3D.InBounds(x, y, z) || !World3D.IsSolid(x, y + 1, z) || y < 10) continue;
            bool room = true;
            for (int i = -1; i <= 1 && room; i++) for (int k = -1; k <= 1 && room; k++) for (int j = 0; j < 3 && room; j++) room = !World3D.IsSolid(x + i, y - j, z + k);
            if (!room || Terraria.Main.tile[x, y - 1].LiquidAmount > 0) continue;
            var cam = new Player3D { Position = new Vector3(x + 0.5f, -y - 1f + 1f / 32, z + 0.5f), Yaw = rng.Next(24) * MathHelper.Pi / 12, Pitch = MathHelper.ToRadians(rng.Next(-14, 9)) };
            Vector3 eye = cam.Position + Vector3.Up * Player3D.EyeHeight; float score = 0, sum = 0, sq = 0; int hits = 0; var kinds = new HashSet<int>();
            for (int a = -3; a <= 3; a++) for (int b = -2; b <= 2; b++)
            {
                float yaw = cam.Yaw + a * 0.22f, pitch = cam.Pitch + b * 0.2f;
                var dir = new Vector3(-MathF.Sin(yaw) * MathF.Cos(pitch), MathF.Sin(pitch), -MathF.Cos(yaw) * MathF.Cos(pitch));
                if (!Raycast3D.Cast(eye, dir, 60f, out var hit)) { score += outdoors && b > 0 ? 0.6f : 0f; continue; }
                if (World3D.TryGetTileType(hit.Tx, hit.Ty, hit.Z, out ushort kind)) kinds.Add(kind);
                hits++; sum += hit.Distance; sq += hit.Distance * hit.Distance;
                if (hit.Distance < 3f) score -= 2f;
                bool on = false; for (int i = -1; i <= 1 && !on; i++) for (int j = -1; j <= 1 && !on; j++) on = p.Is(hit.Tx + i, hit.Ty + j, Terraria.Main.tile[hit.Tx + i, hit.Ty + j]);
                if (on) score += hit.Distance > 4f && hit.Distance < 35f ? 1f : 0.4f;
            }
            if (hits > 0) score += 0.35f * MathF.Sqrt(MathF.Max(0, sq / hits - sum / hits * (sum / hits)));
            score += 1.6f * Math.Min(5, kinds.Count) + 0.35f * MathF.Min(22f, hits > 0 ? sum / hits : 0f);
            seen.Add((score, cam));
        }
        seen.Sort((a, b) => b.Score.CompareTo(a.Score));
        var chosen = new List<Player3D>();
        foreach (var (_, cam) in seen)
        {
            if (chosen.Count == 1 && Vector3.Distance(cam.Position, chosen[0].Position) < 14f) continue;
            chosen.Add(cam);
            if (chosen.Count == 2) break;
        }
        return chosen;
    }

    // Terraria's light, roughly: sky and glowing tiles, fading .91 a tile through air and .56 through blocks.
    private static void Light(int sx, int sy, int surf)
    {
        gw = 300; gh = 240; gx = Math.Clamp(sx - gw / 2, 0, Terraria.Main.maxTilesX - gw); gy = Math.Clamp(sy - gh / 2, 0, Terraria.Main.maxTilesY - gh); glow = new Vector3[gw * gh]; var keep = new float[gw * gh];
        for (int y = 0; y < gh; y++) for (int x = 0; x < gw; x++)
        {
            Tile t = Terraria.Main.tile[gx + x, gy + y]; bool solid = t.HasTile && Terraria.Main.tileSolid[t.TileType] && !Terraria.Main.tileSolidTop[t.TileType];
            keep[y * gw + x] = solid ? 0.56f : t.LiquidAmount > 0 ? 0.86f : 0.91f; Vector3 v = default;
            if (!solid && t.WallType == 0 && gy + y < surf) v = Vector3.One;
            if (t.LiquidAmount > 0 && t.LiquidType == LiquidID.Lava) v = new Vector3(0.75f, 0.45f, 0.15f);
            if (t.HasTile) v = Vector3.Max(v, t.TileType switch
            {
                4 or 34 or 42 or 93 or 100 or 215 => new Vector3(1f, 0.95f, 0.75f), 33 => new Vector3(0.9f, 0.75f, 0.5f), 17 or 77 => new Vector3(0.85f, 0.6f, 0.35f),
                70 or 71 or 72 or 190 => new Vector3(0.1f, 0.35f, 0.8f), 58 => new Vector3(0.45f, 0.2f, 0.1f), 22 => new Vector3(0.12f, 0.07f, 0.32f), 204 => new Vector3(0.35f, 0.1f, 0.1f), 31 => new Vector3(0.4f, 0.15f, 0.5f), 12 => new Vector3(0.7f, 0.2f, 0.3f), 61 or 83 => new Vector3(0.05f, 0.12f, 0.05f), _ => default,
            });
            glow[y * gw + x] = v;
        }
        for (int pass = 0; pass < 3; pass++)
        {
            for (int y = 0; y < gh; y++) { Run(y * gw, 1, gw); Run(y * gw + gw - 1, -1, gw); }
            for (int x = 0; x < gw; x++) { Run(x, gw, gh); Run((gh - 1) * gw + x, -gw, gh); }
        }
        void Run(int i, int step, int n) { Vector3 c = default; for (int k = 0; k < n; k++, i += step) { c = Vector3.Max(c, glow[i]); glow[i] = c; c *= keep[i]; } }
    }

    private static void Zones(string zone, bool under, bool deep, bool hell)
    {
        var lp = Terraria.Main.LocalPlayer;
        lp.ZoneSnow = zone == "snow"; lp.ZoneCrimson = zone == "evil" && WorldGen.crimson; lp.ZoneCorrupt = zone == "evil" && !WorldGen.crimson; lp.ZoneDesert = zone == "desert";
        lp.ZoneHallow = false; lp.ZoneBeach = zone == "beach"; lp.ZoneGlowshroom = zone == "glow"; lp.ZoneJungle = zone == "jungle"; lp.ZoneDungeon = zone == "dungeon";
        lp.ZoneOverworldHeight = !under; lp.ZoneDirtLayerHeight = under && !deep; lp.ZoneRockLayerHeight = deep && !hell; lp.ZoneUnderworldHeight = hell;
    }

    // The same spot in the 2D game: walls, waterfalls, tiles and water from the sheets, as bright as the player's torch would show it.
    private static Color[] Flat(SpriteBatch batch, int sx, int sy, Color clear)
    {
        var rt = new RenderTarget2D(gd, W, H); gd.SetRenderTarget(rt); gd.Clear(clear);
        batch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.PointClamp, DepthStencilState.None, RasterizerState.CullNone);
        var white = new Texture2D(gd, 1, 1); white.SetData(new[] { Color.White });
        var wfSprites = new List<Waterfall3D.Sprite>();
        var wfPath = new Waterfall3D.Path();
        int wx0 = Math.Max(2, sx - 120), wx1 = Math.Min(Terraria.Main.maxTilesX - 3, sx + 120);
        int wy0 = Math.Max(1, sy - 110), wy1 = Math.Min(Terraria.Main.maxTilesY - 3, sy + 22);
        for (int wx = wx0; wx <= wx1; wx++) for (int wy = wy0; wy <= wy1; wy++)
            if (Waterfall3D.IsSource(wx, wy, out int style))
            {
                Waterfall3D.Walk(wx, wy, style, wfPath);
                foreach (var sp in wfPath.Sprites)
                    if (sp.X + sp.Source.Width > (sx - 40) * 16 && sp.X < (sx + 40) * 16 && sp.Y + sp.Source.Height > (sy - 22) * 16 && sp.Y < (sy + 23) * 16)
                        wfSprites.Add(sp);
            }
        for (int i = 0; i < 80; i++) for (int j = 0; j < 45; j++)
        {
            int x = sx - 40 + i, y = sy - 22 + j; if (!WorldGen.InWorld(x, y, 2)) continue; Tile t = Terraria.Main.tile[x, y];
            var c = new Color(Vector3.Max(lightFunc(x, y).ToVector3(), new Vector3(0.45f))); var at = new Rectangle(i * 16, j * 16, 16, 16);
            if (t.WallType != 0 && TextureAssets.Wall[t.WallType]?.IsLoaded == true) batch.Draw(TextureAssets.Wall[t.WallType].Value, at, new Rectangle(44, 44, 16, 16), c);
        }
        foreach (var sp in wfSprites)
        {
            var (from, to) = Waterfall3D.Body(sp);
            var c = sp.Style == 1 ? new Color(240, 120, 40) : sp.Style == 14 ? new Color(230, 175, 45) : sp.Style == 25 ? new Color(185, 195, 255) : new Color(75, 165, 240);
            var l = Vector3.Max(lightFunc(sp.Tx, sp.Ty).ToVector3(), new Vector3(0.45f));
            batch.Draw(white, new Rectangle((int)sp.X + from - (sx - 40) * 16, (int)sp.Y - (sy - 22) * 16, Math.Max(1, to - from), sp.Source.Height), new Color(c.ToVector3() * l) * (sp.Alpha * 0.8f));
        }
        for (int pass = 1; pass < 3; pass++) for (int i = 0; i < 80; i++) for (int j = 0; j < 45; j++)
        {
            int x = sx - 40 + i, y = sy - 22 + j; if (!WorldGen.InWorld(x, y, 2)) continue; Tile t = Terraria.Main.tile[x, y];
            var c = new Color(Vector3.Max(lightFunc(x, y).ToVector3(), new Vector3(0.45f))); var at = new Rectangle(i * 16, j * 16, 16, 16);
            if (pass == 1 && t.HasTile && TextureAssets.Tile[t.TileType]?.IsLoaded == true) batch.Draw(TextureAssets.Tile[t.TileType].Value, at, new Rectangle(Math.Max(0, (int)t.TileFrameX), Math.Max(0, (int)t.TileFrameY), 16, 16), c);
            if (pass == 2 && t.LiquidAmount > 0) { int h = Math.Max(2, t.LiquidAmount / 16); batch.Draw(white, new Rectangle(at.X, at.Bottom - h, 16, h), (t.LiquidType == 1 ? new Color(230, 80, 20) : t.LiquidType == 2 ? new Color(230, 160, 20) : new Color(30, 70, 190)) * 0.6f); }
        }
        batch.End(); gd.SetRenderTarget(null); var px = new Color[W * H]; rt.GetData(px); return px;
    }
}
