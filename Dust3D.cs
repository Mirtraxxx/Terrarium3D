using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.GameContent;
using Terraria.ModLoader;

namespace Terrarium3D;

// Tracks the 3D depth of every active Main.dust particle from its spawner
// and draws all visible dust in a single batched draw call.
public static class Dust3D
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private static readonly float[] _z = new float[Main.maxDust];
    private static readonly bool[] _hasZ = new bool[Main.maxDust];
    private static readonly float[] _vz = new float[Main.maxDust]; // px/tick, optional drift for projectile-spawned dust

    private static bool _hasSpawner;
    private static float _spawnerZ;
    private static float _spawnerVz;
    private static Projectile _spawnerProj;
    private static bool _installed;
    private static readonly List<Hook> _hooks = new();

    private static BasicEffect _effect;
    private static VertexPositionColorTexture[] _verts = new VertexPositionColorTexture[18000];
    public static int LastDrawnCount { get; private set; }

    public static void Reset()
    {
        Array.Clear(_hasZ, 0, _hasZ.Length);
        Array.Clear(_vz, 0, _vz.Length);
        _hasSpawner = false;
        _spawnerProj = null;
        _spawnerVz = 0f;
        LastDrawnCount = 0;
    }

    public static void Dispose()
    {
        _effect?.Dispose();
        _effect = null;
    }

    public static float GetZ(int index)
    {
        if ((uint)index >= (uint)Main.maxDust) return World3D.HomeZ;
        if (_hasZ[index]) return _z[index];
        Dust d = Main.dust?[index];
        return d != null ? World3D.HomeZAt(d.position) : World3D.HomeZ;
    }

    public static void InstallHooks()
    {
        if (_installed) return;
        _installed = true;

        // Track current spawner depth across Projectile, NPC and Player updates (re-entrant)
        var projUpdate = typeof(Projectile).GetMethod("Update", new[] { typeof(int) });
        if (projUpdate != null)
            _hooks.Add(new Hook(projUpdate, (Action<Action<Projectile, int>, Projectile, int>)
                ((orig, self, i) =>
                {
                    bool ph = _hasSpawner; float pz = _spawnerZ, pvz = _spawnerVz; Projectile pp = _spawnerProj;
                    if (self != null && self.active)
                    {
                        _hasSpawner = true;
                        _spawnerZ = Projectile3D.GetZ(self);
                        _spawnerVz = Projectile3D.GetVz(self);
                        _spawnerProj = self;
                    }
                    try { orig(self, i); }
                    finally { _hasSpawner = ph; _spawnerZ = pz; _spawnerVz = pvz; _spawnerProj = pp; }
                })));

        var npcUpdate = typeof(NPC).GetMethod("UpdateNPC", new[] { typeof(int) });
        if (npcUpdate != null)
            _hooks.Add(new Hook(npcUpdate, (Action<Action<NPC, int>, NPC, int>)
                ((orig, self, i) =>
                {
                    bool ph = _hasSpawner; float pz = _spawnerZ, pvz = _spawnerVz; Projectile pp = _spawnerProj;
                    if (self != null && self.active)
                    {
                        _hasSpawner = true;
                        _spawnerZ = Enemy3D.GetZ(self);
                        _spawnerVz = 0f;
                        _spawnerProj = null;
                    }
                    try { orig(self, i); }
                    finally { _hasSpawner = ph; _spawnerZ = pz; _spawnerVz = pvz; _spawnerProj = pp; }
                })));

        var playerUpdate = typeof(Player).GetMethod("Update", new[] { typeof(int) });
        if (playerUpdate != null)
            _hooks.Add(new Hook(playerUpdate, (Action<Action<Player, int>, Player, int>)
                ((orig, self, i) =>
                {
                    bool ph = _hasSpawner; float pz = _spawnerZ, pvz = _spawnerVz; Projectile pp = _spawnerProj;
                    if (self != null && i == Main.myPlayer && TerrariumSystem.Active3D)
                    {
                        _hasSpawner = true;
                        _spawnerZ = TerrariumSystem.Player.Position.Z;
                        _spawnerVz = 0f;
                        _spawnerProj = null;
                    }
                    try { orig(self, i); }
                    finally { _hasSpawner = ph; _spawnerZ = pz; _spawnerVz = pvz; _spawnerProj = pp; }
                })));

        // Also capture depth when a projectile dies (e.g. Betsy's Wrath Kill() dust bursts)
        var projKill = typeof(Projectile).GetMethod("Kill", Type.EmptyTypes);
        if (projKill != null)
            _hooks.Add(new Hook(projKill, (Action<Action<Projectile>, Projectile>)
                ((orig, self) =>
                {
                    bool ph = _hasSpawner; float pz = _spawnerZ, pvz = _spawnerVz; Projectile pp = _spawnerProj;
                    if (self != null)
                    {
                        _hasSpawner = true;
                        _spawnerZ = Projectile3D.GetZ(self);
                        _spawnerVz = Projectile3D.GetVz(self);
                        _spawnerProj = self;
                    }
                    try { orig(self); }
                    finally { _hasSpawner = ph; _spawnerZ = pz; _spawnerVz = pvz; _spawnerProj = pp; }
                })));

        // Capture spawn depth on Dust.NewDust (NewDustDirect & NewDustPerfect both call NewDust)
        var newDust = typeof(Dust).GetMethod("NewDust", new[]
        {
            typeof(Vector2), typeof(int), typeof(int), typeof(int),
            typeof(float), typeof(float), typeof(int), typeof(Color), typeof(float)
        });
        if (newDust != null)
            _hooks.Add(new Hook(newDust, new NewDustHook(OnNewDust)));

        // Drift dust slightly in Z if spawned by a moving projectile in depth
        var updateDust = typeof(Dust).GetMethod("UpdateDust", Type.EmptyTypes);
        if (updateDust != null)
            _hooks.Add(new Hook(updateDust, (Action<Action>)
                (orig =>
                {
                    orig();
                    if (!TerrariumSystem.Active3D || Main.dust == null) return;
                    float maxZ = Math.Max(0.1f, World3D.Depth - 0.01f);
                    int limit = Math.Min(Main.maxDust, Main.dust.Length);
                    for (int i = 0; i < limit; i++)
                    {
                        float vz = _vz[i];
                        if (vz == 0f) continue;
                        Dust d = Main.dust[i];
                        if (d == null || !d.active) { _vz[i] = 0f; _hasZ[i] = false; continue; }
                        _z[i] = Math.Clamp(_z[i] + vz / 16f, 0f, maxZ);
                        vz *= 0.94f;
                        _vz[i] = MathF.Abs(vz) < 0.02f ? 0f : vz;
                    }
                })));
    }

    private delegate int NewDustOrig(Vector2 position, int width, int height, int type,
        float speedX, float speedY, int alpha, Color newColor, float scale);
    private delegate int NewDustHook(NewDustOrig orig, Vector2 position, int width, int height, int type,
        float speedX, float speedY, int alpha, Color newColor, float scale);

    private static int OnNewDust(NewDustOrig orig, Vector2 position, int width, int height, int type,
        float speedX, float speedY, int alpha, Color newColor, float scale)
    {
        int idx = orig(position, width, height, type, speedX, speedY, alpha, newColor, scale);
        if ((uint)idx < (uint)Main.maxDust)
        {
            if (_hasSpawner)
            {
                float z = _spawnerZ;
                if (_spawnerProj != null && Projectile3D.TryDepthAtOldPos(_spawnerProj, position, out float oldZ))
                    z = oldZ;
                _z[idx] = Math.Clamp(z, 0f, Math.Max(0.1f, World3D.Depth - 0.01f));
                _hasZ[idx] = true;
                _vz[idx] = _spawnerProj != null ? _spawnerVz * 0.45f : 0f;
            }
            else
            {
                _hasZ[idx] = false;
                _vz[idx] = 0f;
            }
        }
        return idx;
    }

    // Allows tests/callers to temporarily push a spawner depth directly
    public static void SetTestDepth(int index, float z)
    {
        if ((uint)index >= (uint)Main.maxDust) return;
        _z[index] = z;
        _hasZ[index] = true;
        _vz[index] = 0f;
    }

    private static void EnsureVerts(int needed)
    {
        if (needed <= _verts.Length) return;
        int next = _verts.Length * 2;
        while (next < needed) next *= 2;
        Array.Resize(ref _verts, next);
    }

    public static void Draw(GraphicsDevice gd, Matrix view, Matrix projection, Player3D player,
        Func<int, int, float, Color> sampleLight, float viewRadius,
        bool fogEnabled, float fogStart, float fogEnd, Vector3 fogColor)
    {
        LastDrawnCount = 0;
        if (Main.dust == null) return;
        var asset = TextureAssets.Dust;
        if (asset == null || !asset.IsLoaded || asset.Value == null || asset.Value.IsDisposed) return;
        Texture2D tex = asset.Value;
        float invW = 1f / tex.Width, invH = 1f / tex.Height;

        Matrix cam = Matrix.Invert(view);
        Vector3 eye = cam.Translation;
        Vector3 camRight = cam.Right;
        Vector3 camUp = cam.Up;
        float px = player.Position.X, py = player.Position.Y, pzP = player.Position.Z;
        float maxDistSq = viewRadius * viewRadius;

        int vc = 0;
        int drawn = 0;
        int limit = Math.Min(Main.maxDustToDraw, Main.dust.Length);
        if (limit <= 0) limit = Math.Min(Main.maxDust, Main.dust.Length);

        for (int i = 0; i < limit; i++)
        {
            Dust d = Main.dust[i];
            if (d == null || !d.active) continue;
            float scale = d.GetVisualScale();
            if (scale <= 0.01f || d.alpha >= 255) continue;

            float x = (d.position.X + 4f) / 16f;
            float y = -(d.position.Y + 4f) / 16f;
            float z = _hasZ[i] ? _z[i] : World3D.HomeZAt(d.position);

            float dx = x - px, dy = y - py, dz = z - pzP;
            if (dx * dx + dy * dy + dz * dz > maxDistSq) continue;

            Vector3 center = new(x, y, z);
            float distSq = Vector3.DistanceSquared(eye, center);
            if (distSq < 0.2f * 0.2f) continue;

            Color baseLight = (d.type == 6 || d.type == 15 || (d.type >= 59 && d.type <= 64) || d.type == 55 || d.type == 158 || d.type == 278)
                ? Color.White
                : sampleLight != null ? sampleLight((int)MathF.Floor(x), (int)MathF.Floor(-y), z) : Color.White;
            Color col = d.GetAlpha(baseLight);
            if (col.PackedValue == 0) continue;

            if (distSq < 1.2f * 1.2f)
            {
                float fade = MathHelper.SmoothStep(0f, 1f, (MathF.Sqrt(distSq) - 0.2f) / 1.0f);
                col = new Color((byte)(col.R * fade), (byte)(col.G * fade), (byte)(col.B * fade), (byte)(col.A * fade));
            }
            float nearScaleCap = 1f;
            if (distSq < 6.0f * 6.0f)
            {
                float dist = MathF.Sqrt(distSq);
                nearScaleCap = Math.Clamp(dist / 5.0f, 0.16f, 1f);
            }

            Rectangle f = d.frame;
            if (f.Width <= 0 || f.Height <= 0) continue;
            float u0 = f.Left * invW, u1 = f.Right * invW;
            float v0 = f.Top * invH, v1 = f.Bottom * invH;

            // Streaked velocity trails matching Main.DrawDust for sparks/Zenith dust 278
            bool streaked = (d.type >= 130 && d.type <= 134) || d.type == 278
                || ((d.type >= 219 && d.type <= 223 || d.type == 226 || d.type == 272) && d.fadeIn == 0f);
            int copies = 1;
            if (streaked)
            {
                float speed = (MathF.Abs(d.velocity.X) + MathF.Abs(d.velocity.Y)) * 3f;
                copies = Math.Clamp((int)speed, 1, 10);
            }

            (float sin, float cos) = MathF.SinCos(d.rotation);
            Vector3 dirX = camRight * cos - camUp * sin;
            Vector3 dirY = camRight * sin + camUp * cos;
            float halfW = f.Width * 0.5f / 16f;
            float halfH = f.Height * 0.5f / 16f;

            EnsureVerts(vc + copies * 6);
            Vector3 velStep = streaked ? new Vector3(-d.velocity.X / 16f, d.velocity.Y / 16f, -_vz[i] / 16f) : Vector3.Zero;

            for (int k = 0; k < copies; k++)
            {
                float s = (streaked ? d.scale * (1f - k / 10f) : scale) * nearScaleCap;
                if (s <= 0.01f) break;
                Vector3 cPos = k == 0 ? center : center + velStep * k;
                Vector3 ax = dirX * (halfW * s);
                Vector3 ay = dirY * (halfH * s);
                var d0 = new VertexPositionColorTexture(cPos - ax + ay, col, new Vector2(u0, v0));
                var d1 = new VertexPositionColorTexture(cPos + ax + ay, col, new Vector2(u1, v0));
                var d2 = new VertexPositionColorTexture(cPos + ax - ay, col, new Vector2(u1, v1));
                var d3 = new VertexPositionColorTexture(cPos - ax - ay, col, new Vector2(u0, v1));
                _verts[vc++] = d0;
                _verts[vc++] = d1;
                _verts[vc++] = d2;
                _verts[vc++] = d0;
                _verts[vc++] = d2;
                _verts[vc++] = d3;
                drawn++;
            }
        }

        LastDrawnCount = drawn;
        if (vc == 0) return;

        var prevBlend = gd.BlendState;
        var prevDepth = gd.DepthStencilState;
        var prevRaster = gd.RasterizerState;
        var prevSampler = gd.SamplerStates[0];
        var prevTex = gd.Textures[0];
        try
        {
            if (_effect == null || _effect.IsDisposed || _effect.GraphicsDevice != gd)
            {
                _effect?.Dispose();
                _effect = new BasicEffect(gd) { VertexColorEnabled = true, TextureEnabled = true, World = Matrix.Identity };
            }
            _effect.View = view;
            _effect.Projection = projection;
            _effect.Texture = tex;
            _effect.FogEnabled = fogEnabled;
            _effect.FogStart = fogStart;
            _effect.FogEnd = fogEnd;
            _effect.FogColor = fogColor;

            gd.BlendState = BlendState.AlphaBlend;
            gd.DepthStencilState = DepthStencilState.DepthRead;
            gd.RasterizerState = RasterizerState.CullNone;
            gd.SamplerStates[0] = SamplerState.PointClamp;

            var passes = _effect.CurrentTechnique.Passes;
            for (int p = 0; p < passes.Count; p++)
            {
                passes[p].Apply();
                gd.DrawUserPrimitives(PrimitiveType.TriangleList, _verts, 0, vc / 3);
            }
        }
        finally
        {
            gd.BlendState = prevBlend;
            gd.DepthStencilState = prevDepth;
            gd.RasterizerState = prevRaster;
            gd.SamplerStates[0] = prevSampler;
            gd.Textures[0] = prevTex;
        }
    }
}

public class Dust3DSystem : ModSystem
{
    public override void Load() => Dust3D.InstallHooks();
    public override void OnWorldLoad() => Dust3D.Reset();
    public override void OnWorldUnload() => Dust3D.Reset();
    public override void Unload() => Dust3D.Dispose();
}
