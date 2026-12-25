using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;

namespace Terrarium3D;

// Mount models: vanilla's own Mount.Draw picks the sprites and frames, and
// each sprite becomes a mesh with one cell per art pixel and a relief from
// its silhouette. Local space: +X forward, +Y up, feet at the origin.
public static partial class Mount3D
{
    private enum Shape { Inflate, Lathe, Slab }

    private sealed class Mesh : IDisposable
    {
        public VertexBuffer Buffer;
        public int Triangles;
        public Vector2[] Top = Array.Empty<Vector2>();  // px, highest opaque cell per column
        public float Bottom;                            // px, lowest opaque row
        public void Dispose() => Buffer?.Dispose();
    }

    private readonly record struct MeshKey(Texture2D Texture, Rectangle Source, Texture2D Relief, Rectangle ReliefSource, Shape Shape, float Depth, float Bias);
    private readonly record struct Part(Mesh Mesh, Texture2D Texture, Matrix World, Color Tint);

    private const int MaxMeshes = 128;
    private static readonly Dictionary<MeshKey, Mesh> Meshes = new();
    private static readonly List<DrawData> Draws = new();
    private static readonly List<Part> Parts = new();
    private static readonly VertexPositionColorTexture[] Fx = new VertexPositionColorTexture[2048];
    private static BasicEffect _effect;
    private static BlendState _depthOnly;
    // Colour pass of the ghost: only the surface the depth pass left, once.
    private static readonly DepthStencilState Nearest = new() { DepthBufferFunction = CompareFunction.Less };
    private static readonly RasterizerState Nudged = new() { CullMode = CullMode.None, DepthBias = -2e-6f };
    private static bool _inHand;                        // first person holds the drill's clamp
    private static readonly Vector3[] Jaws = new Vector3[2];
    private static float _tilt, _ringSpin, _lift;

    private static void UpdateTilt(Mount mount)
    {
        float dash = MathF.Max(0.1f, mount.DashSpeed), speed = _planar.Length();
        // The rider always faces the way they move, so forward speed only.
        float target = mount.Type switch
        {
            7 or 8 => MathF.PI / 8f * Math.Clamp(speed / dash, 0f, 0.95f),
            23 => MathF.PI / 16f * (Math.Clamp(speed / dash, 0f, 1f) + Math.Clamp(_lastVy / dash, -1f, 1f)),
            _ => 0f
        };
        _tilt += (target - _tilt) * 0.2f;
        _ringSpin = (_ringSpin + speed / 80f) % MathF.Tau;
    }

    // PlayerDrawSet already accounts for vanilla seat height.
    internal static Matrix BillboardWorld(Player3D body)
    {
        if (!IsRiding)
            return Matrix.Identity;
        Vector3 pivot = Center(body);
        Vector3 right = new(MathF.Cos(body.FacingYaw), 0f, -MathF.Sin(body.FacingYaw));
        return Matrix.CreateTranslation(-pivot) * Matrix.CreateFromAxisAngle(right, -_tilt)
            * Matrix.CreateTranslation(pivot + Vector3.Up * _lift);
    }

    public static void Draw(GraphicsDevice gd, Matrix view, Matrix projection, Player3D body, bool firstPerson, bool diorama,
        float fogStart, float fogEnd, Vector3 fogColor)
    {
        Parts.Clear();
        _inHand = false;
        bool riding = IsRiding, sparks = false;
        foreach (ref Spark s in Sparks.AsSpan())
            sparks |= s.Life > 0f;
        if (!riding && !sparks)
            return;

        var blend = gd.BlendState;
        var depth = gd.DepthStencilState;
        var raster = gd.RasterizerState;
        var sampler = gd.SamplerStates[0];
        var texture = gd.Textures[0];
        try
        {
            if (_effect == null || _effect.IsDisposed || _effect.GraphicsDevice != gd)
            {
                _effect?.Dispose();
                _effect = new BasicEffect(gd) { VertexColorEnabled = true };
            }
            _effect.View = view;
            _effect.Projection = projection;
            _effect.FogEnabled = true;
            _effect.FogStart = fogStart;
            _effect.FogEnd = fogEnd;
            _effect.FogColor = fogColor;
            gd.RasterizerState = RasterizerState.CullNone;
            gd.SamplerStates[0] = SamplerState.PointClamp;
            Matrix model = Matrix.Identity;
            if (riding)
            {
                _inHand = firstPerson && IsDrill;
                model = BuildParts(gd, body, firstPerson, diorama);
                // The clamp and the ghost are drawn last, over the whole scene.
                if (_inHand)
                    HoldClamp(view, projection);
                else if (!Ghosted)
                    DrawParts(gd, firstPerson ? body.Pitch : 0f);
            }
            DrawEffects(gd, view, model);
        }
        finally
        {
            gd.SetVertexBuffer(null);
            gd.BlendState = blend;
            gd.DepthStencilState = depth;
            gd.RasterizerState = raster;
            gd.SamplerStates[0] = sampler;
            gd.Textures[0] = texture;
        }
    }

    // Collects this frame's sprites from Mount.Draw, places their meshes and
    // returns the model-to-world matrix.
    private static Matrix BuildParts(GraphicsDevice gd, Player3D body, bool firstPerson, bool diorama)
    {
        Parts.Clear();
        Player local = Main.LocalPlayer;
        Mount mount = local.mount;
        bool drill = mount.Type == MountID.Drill;
        float yaw = firstPerson ? body.Yaw : body.FacingYaw;
        bool underground = Renderer3D.IsUnderground(local);
        Color light = World3D.GetTileLight((int)MathF.Floor(body.Position.X), (int)MathF.Floor(-body.Position.Y - 1f),
            underground ? CaveLight3D.OldBlockFloor : 0.35f, underground);
        light = CaveLight3D.WarmLive(light, body.Position.X, body.Position.Y + 1f, body.Position.Z);

        Vector2 savedScreen = Main.screenPosition, savedVelocity = local.velocity;
        int savedDirection = local.direction;
        float savedRotation = local.fullRotation;
        float pxHalf = local.height * 0.5f, sight = Player3D.EyeHeight - 0.2f;
        float bottom = 0f, over = 0f;
        try
        {
            Main.screenPosition = Vector2.Zero;
            local.direction = 1;
            local.velocity = new Vector2(_planar.Length(), _lastVy);
            local.fullRotation = 0f;
            for (int layer = 0; layer < 4; layer++)
            {
                if (drill && firstPerson && layer != 3)
                    continue; // only the clamp: hull and hoop would cover the view
                Draws.Clear();
                // PlayerDrawSet lifts the whole drawing by PlayerOffset and Mount.Draw takes it back.
                mount.Draw(Draws, layer, local, new Vector2(-local.width * 0.5f, -pxHalf - mount.PlayerOffset), light, SpriteEffects.None, 0f);
                DrawData relief = default;
                Rectangle reliefSrc = default;
                foreach (DrawData d in Draws)
                {
                    if (d.texture == null || d.texture.IsDisposed)
                        continue;
                    Rectangle src = Rectangle.Intersect(d.sourceRect ?? d.texture.Bounds, d.texture.Bounds);
                    if (src.Width < 4 || src.Height < 4)
                        continue;
                    // Glow masks repeat the sprite's rectangle: lay them on its relief.
                    bool overlay = relief.texture != null && relief.position == d.position
                        && reliefSrc.Width == src.Width && reliefSrc.Height == src.Height;
                    if (overlay && relief.texture == d.texture)
                        continue; // vanilla repeats the sprite when a mount has no glow
                    if (!overlay)
                    {
                        relief = d;
                        reliefSrc = src;
                    }
                    (Shape shape, float thick) = ShapeOf(mount.Type, layer);
                    float bias = (layer >= 2 ? 0.6f : 0f) + (overlay ? 0.2f : 0f);
                    Mesh mesh = GetMesh(gd, new MeshKey(d.texture, src, relief.texture, reliefSrc, shape, thick, bias));
                    if (mesh.Triangles == 0)
                        continue;

                    bool ring = drill && layer == 0, diode = drill && layer == 3;
                    float rotation = ring ? _ringSpin : diode ? 0f : d.rotation;
                    bool flip = (d.effect & SpriteEffects.FlipHorizontally) != 0;
                    Matrix sheet = Matrix.CreateScale(flip ? -1f : 1f, 1f, 1f)
                        * Matrix.CreateTranslation(flip ? src.Width - d.origin.X : -d.origin.X, -d.origin.Y, 0f)
                        * Matrix.CreateScale(d.scale.X, d.scale.Y, d.scale.X)
                        * Matrix.CreateRotationZ(rotation)
                        * Matrix.CreateScale(1f / 16f, -1f / 16f, 1f / 16f);
                    Vector3 at = new(d.position.X / 16f, (pxHalf - d.position.Y) / 16f, 0f);
                    if (ring && diorama)
                        at.Z = 0.8f * Math.Clamp(-MathF.Sin(yaw) * 3f, -1f, 1f); // behind the rider, as in 2D
                    if (_inHand)
                    {
                        Parts.Add(new Part(mesh, d.texture, sheet, d.color));
                        continue;
                    }
                    if (diode)
                    {
                        // The clamp points along the 3D aim; model space undoes the yaw.
                        Vector3 a = Vector3.TransformNormal(_aim, Matrix.CreateRotationY(-(yaw + MathHelper.PiOver2)));
                        Basis(a, out Vector3 up, out Vector3 right);
                        sheet *= new Matrix(a.X, a.Y, a.Z, 0f, up.X, up.Y, up.Z, 0f, right.X, right.Y, right.Z, 0f, 0f, 0f, 0f, 1f);
                    }
                    Matrix world = sheet * Matrix.CreateTranslation(at);
                    if (!ring && !diode)
                    {
                        bottom = MathF.Min(bottom, at.Y - (mesh.Bottom - d.origin.Y) * d.scale.Y / 16f);
                        foreach (Vector2 p in mesh.Top)
                        {
                            Vector3 q = Vector3.Transform(new Vector3(p, 0f), world);
                            if (q.X > 0.3f)
                                over = MathF.Max(over, q.Y + 0.3f * q.X - sight);
                        }
                    }
                    Parts.Add(new Part(mesh, d.texture, world, d.color));
                }
            }
        }
        finally
        {
            Main.screenPosition = savedScreen;
            local.direction = savedDirection;
            local.velocity = savedVelocity;
            local.fullRotation = savedRotation;
        }

        if (_inHand)
            return Matrix.Identity;
        // Hulls that hang below the feet rest on the floor instead of in it.
        float want = Math.Clamp(-bottom - GroundDistance(body, 1.3f), 0f, 1.2f);
        _lift += (want - _lift) * 0.25f;
        float raise = firstPerson ? -MathF.Min(over, 1.8f) : _lift;
        float mid = (42 + mount.HeightBoost) / 32f;
        Matrix model = Matrix.CreateTranslation(0f, -mid, 0f)
            * Matrix.CreateRotationZ(firstPerson ? 0f : -_tilt)
            * Matrix.CreateTranslation(0f, mid + raise, 0f)
            * Matrix.CreateRotationY(yaw + MathHelper.PiOver2)
            * Matrix.CreateTranslation(body.Position);
        for (int i = 0; i < Parts.Count; i++)
            Parts[i] = Parts[i] with { World = Parts[i].World * model };
        return model;
    }

    // Places the clamp in the lower right of the view, its jaws turned to where
    // the drill aims. View space, close enough to the eye never to be in a wall.
    private static void HoldClamp(Matrix view, Matrix projection)
    {
        const float depth = 0.2f, middle = 28f / 16f, tall = 24f / 16f;
        float halfHigh = depth / projection.M22, halfWide = depth / projection.M11;
        Vector3 at = new(0.58f * halfWide, -0.62f * halfHigh, -depth);
        Vector3 seen = Vector3.Transform(_target, view);
        Vector2 flat = (seen.Z < -0.1f ? new Vector2(seen.X, seen.Y) * (depth / -seen.Z) : Vector2.Zero) - new Vector2(at.X, at.Y);
        flat.Normalize();
        Vector3 a = Vector3.Normalize(new Vector3(flat * 0.8f, -0.6f));
        Vector3 up = Vector3.Normalize(Vector3.Cross(Vector3.Normalize(Vector3.UnitZ - a * a.Z), a));
        if (up.Y < 0f)
            up = -up;
        Vector3 side = Vector3.Cross(a, up);
        Matrix hold = Matrix.CreateTranslation(-middle, 0f, 0f) * Matrix.CreateScale(0.42f * halfHigh / tall)
            * new Matrix(a.X, a.Y, a.Z, 0f, up.X, up.Y, up.Z, 0f, side.X, side.Y, side.Z, 0f, at.X, at.Y, at.Z, 1f);
        for (int i = 0; i < Parts.Count; i++)
            Parts[i] = Parts[i] with { World = Parts[i].World * hold };
        Matrix camera = Matrix.Invert(view);
        for (int i = 0; i < 2; i++)
            Jaws[i] = Vector3.Transform(Vector3.Transform(new Vector3(36f, i == 0 ? 6f : -7f, 0f) / 16f, hold), camera);
    }

    public static void DrawClamp(GraphicsDevice gd)
    {
        if (!_inHand || Parts.Count == 0)
            return;
        gd.Clear(ClearOptions.DepthBuffer, Color.Transparent, 1f, 0);
        _effect.View = Matrix.Identity;
        _effect.FogEnabled = false;
        gd.BlendState = BlendState.AlphaBlend;
        gd.RasterizerState = RasterizerState.CullNone;
        DrawMeshes(gd, DepthStencilState.Default, 1f);
    }

    // Machine at its ghost opacity: a depth pass, then colour over it, so that
    // one surface shows. The caller draws the rider between, with the same states.
    public static void DrawGhost(GraphicsDevice gd, bool colour)
    {
        gd.BlendState = colour ? BlendState.AlphaBlend
            : _depthOnly ??= new BlendState { ColorWriteChannels = ColorWriteChannels.None };
        gd.RasterizerState = colour ? Nudged : RasterizerState.CullNone;
        DrawMeshes(gd, colour ? Nearest : DepthStencilState.Default, _ghost);
    }

    private static void DrawMeshes(GraphicsDevice gd, DepthStencilState depth, float alpha)
    {
        gd.DepthStencilState = depth;
        gd.SamplerStates[0] = SamplerState.PointClamp;
        _effect.TextureEnabled = true;
        foreach (Part p in Parts)
            DrawPart(gd, p, alpha);
        _effect.DiffuseColor = Vector3.One;
        _effect.Alpha = 1f;
        gd.SetVertexBuffer(null);
    }

    private static float GroundDistance(Player3D body, float max)
    {
        int tx = (int)MathF.Floor(body.Position.X), z = (int)MathF.Floor(body.Position.Z);
        for (int iy = (int)MathF.Floor(body.Position.Y - 0.01f); body.Position.Y - (iy + 1) < max; iy--)
            if (World3D.IsSolid(tx, -iy - 1, z))
                return MathF.Max(0f, body.Position.Y - (iy + 1));
        return max;
    }

    private static (Shape, float) ShapeOf(int type, int layer) => type switch
    {
        7 => (Shape.Lathe, 1f),
        8 => layer switch { 0 => (Shape.Slab, 2f), 3 => (Shape.Inflate, 1f), _ => (Shape.Lathe, 0.52f) },
        3 or 50 => (Shape.Lathe, 0.9f),
        17 or 44 or 46 => (Shape.Slab, 12f),
        _ => (Shape.Inflate, 1f)
    };

    private static void DrawParts(GraphicsDevice gd, float pitch)
    {
        // Looking down in first person the mount turns to glass.
        float alpha = 1f - 0.75f * Math.Clamp((-pitch - 0.52f) / 0.52f, 0f, 1f);
        _effect.TextureEnabled = true;
        gd.DepthStencilState = DepthStencilState.Default;
        if (alpha < 0.99f)
        {
            // Nearest surfaces first, so the glass shows one layer only.
            gd.BlendState = _depthOnly ??= new BlendState { ColorWriteChannels = ColorWriteChannels.None };
            foreach (Part p in Parts)
                DrawPart(gd, p, 1f);
        }
        gd.BlendState = BlendState.AlphaBlend;
        foreach (Part p in Parts)
            DrawPart(gd, p, alpha);
        _effect.DiffuseColor = Vector3.One;
        _effect.Alpha = 1f;
    }

    private static void DrawPart(GraphicsDevice gd, Part p, float alpha)
    {
        _effect.World = p.World;
        _effect.Texture = p.Texture;
        _effect.DiffuseColor = p.Tint.ToVector3();
        _effect.Alpha = alpha;
        gd.SetVertexBuffer(p.Mesh.Buffer);
        _effect.CurrentTechnique.Passes[0].Apply();
        gd.DrawPrimitives(PrimitiveType.TriangleList, 0, p.Mesh.Triangles);
    }

    // Beams (two 2 px lines per target, from the clamp's jaws) and sparks.
    private static void DrawEffects(GraphicsDevice gd, Matrix view, Matrix model)
    {
        Matrix camera = Matrix.Invert(view);
        int n = 0;
        if (IsDrill && _beamCount > 0)
        {
            Player local = Main.LocalPlayer;
            Vector3 hub = Vector3.Transform(new Vector3(0f, (local.height * 0.5f - local.mount.YOffset) / 16f, 0f), model);
            Basis(_aim, out Vector3 up, out _);
            Vector3 upper = _inHand ? Jaws[0] : hub + (_aim * 36f + up * 6f) / 16f;
            Vector3 lower = _inHand ? Jaws[1] : hub + (_aim * 36f - up * 8f) / 16f;
            for (int i = 0; i < _beamCount; i++)
            {
                Ribbon(ref n, camera.Translation, upper, Beams[i], Color.CornflowerBlue);
                Ribbon(ref n, camera.Translation, lower, Beams[i], Color.LightGreen);
            }
        }
        Vector3 r = camera.Right * 0.07f, u = camera.Up * 0.07f;
        foreach (ref Spark s in Sparks.AsSpan())
            if (s.Life > 0f)
                FxQuad(ref n, s.Pos - r - u, s.Pos + r - u, s.Pos + r + u, s.Pos - r + u,
                    new Color(110, 200, 255) * MathF.Min(1f, s.Life * 4f));
        if (n == 0)
            return;
        gd.SetVertexBuffer(null);
        _effect.World = Matrix.Identity;
        _effect.TextureEnabled = false;
        gd.BlendState = BlendState.AlphaBlend;
        gd.DepthStencilState = DepthStencilState.DepthRead;
        _effect.CurrentTechnique.Passes[0].Apply();
        gd.DrawUserPrimitives(PrimitiveType.TriangleList, Fx, 0, n / 3);
    }

    private static void Ribbon(ref int n, Vector3 eye, Vector3 a, Vector3 b, Color color)
    {
        Vector3 side = Vector3.Cross(b - a, eye - a);
        if (side.LengthSquared() < 1e-6f)
            return;
        side = Vector3.Normalize(side) * (1f / 16f);
        // Beams that start at the hand taper, or they would fill the view there.
        float wa = _inHand ? MathF.Min(1f, Vector3.Distance(a, eye) / 6f) : 1f;
        float wb = _inHand ? MathF.Min(1f, Vector3.Distance(b, eye) / 6f) : 1f;
        color.A = 128;
        FxQuad(ref n, a - side * wa, a + side * wa, b + side * wb, b - side * wb, color * 0.5f);
    }

    private static void FxQuad(ref int n, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color color)
    {
        if (n + 6 > Fx.Length)
            return;
        Fx[n++] = new(a, color, Vector2.Zero);
        Fx[n++] = new(b, color, Vector2.Zero);
        Fx[n++] = new(c, color, Vector2.Zero);
        Fx[n++] = new(a, color, Vector2.Zero);
        Fx[n++] = new(c, color, Vector2.Zero);
        Fx[n++] = new(d, color, Vector2.Zero);
    }

    private static Mesh GetMesh(GraphicsDevice gd, MeshKey key)
    {
        if (Meshes.TryGetValue(key, out Mesh mesh))
            return mesh;
        if (Meshes.Count >= MaxMeshes)
            DisposeMeshes();
        mesh = BuildMesh(gd, key);
        // The Queen Slime sprite is a render target that may still be blank.
        return key.Texture is RenderTarget2D && mesh.Triangles == 0 ? mesh : Meshes[key] = mesh;
    }

    private static Color[] ReadPixels(Texture2D texture, Rectangle source)
    {
        var pixels = new Color[source.Width * source.Height];
        texture.GetData(0, source, pixels, 0, pixels.Length);
        return pixels;
    }

    private static Mesh BuildMesh(GraphicsDevice gd, MeshKey key)
    {
        Rectangle src = key.Source;
        Color[] paint = ReadPixels(key.Texture, src);
        Color[] relief = key.Relief == key.Texture && key.ReliefSource == src ? paint : ReadPixels(key.Relief, key.ReliefSource);
        // Terraria art is mostly drawn at 2x: then one cell per art pixel.
        int size = IsDoubled(paint, src.Width, src.Height) && IsDoubled(relief, src.Width, src.Height) ? 2 : 1;
        int w = src.Width / size, h = src.Height / size;
        bool[] Mask(Color[] px)
        {
            var mask = new bool[w * h];
            for (int i = 0; i < mask.Length; i++)
                mask[i] = px[i / w * size * src.Width + i % w * size].A > 40;
            return mask;
        }
        bool[] solid = Mask(paint);
        float[] half = Thickness(ReferenceEquals(paint, relief) ? solid : Mask(relief), w, h, size, key);
        float At(int x, int y) => x >= 0 && y >= 0 && x < w && y < h && solid[y * w + x] ? half[y * w + x] : 0f;

        var mesh = new Mesh();
        var verts = new List<VertexPositionColorTexture>();
        var top = new List<Vector2>();
        for (int x = 0; x < w; x++)
        {
            bool first = true;
            for (int y = 0; y < h; y++)
            {
                float z = At(x, y);
                if (z <= 0f)
                    continue;
                if (first)
                    top.Add(new Vector2((x + 0.5f) * size, y * size));
                first = false;
                mesh.Bottom = MathF.Max(mesh.Bottom, (y + 1) * size);
                float l = x * size, r = l + size, t = y * size, b = t + size;
                Vector2 uv0 = new((src.X + l) / key.Texture.Width, (src.Y + t) / key.Texture.Height);
                Vector2 uv1 = new((src.X + r) / key.Texture.Width, (src.Y + b) / key.Texture.Height);
                void Quad(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float shade)
                {
                    Color c = new(shade, shade, shade);
                    var v0 = new VertexPositionColorTexture(p0, c, uv0);
                    var v2 = new VertexPositionColorTexture(p2, c, uv1);
                    verts.Add(v0);
                    verts.Add(new(p1, c, new Vector2(uv1.X, uv0.Y)));
                    verts.Add(v2);
                    verts.Add(v0);
                    verts.Add(v2);
                    verts.Add(new(p3, c, new Vector2(uv0.X, uv1.Y)));
                }
                float nl = At(x - 1, y), nr = At(x + 1, y), nt = At(x, y - 1), nb = At(x, y + 1);
                for (int s = -1; s <= 1; s += 2)
                {
                    float zs = z * s;
                    Quad(new(l, t, zs), new(r, t, zs), new(r, b, zs), new(l, b, zs), 1f);
                    // Steps down to a thinner (or empty) neighbour.
                    if (nl < z)
                        Quad(new(l, t, zs), new(l, t, nl * s), new(l, b, nl * s), new(l, b, zs), 0.82f);
                    if (nr < z)
                        Quad(new(r, t, zs), new(r, t, nr * s), new(r, b, nr * s), new(r, b, zs), 0.82f);
                    if (nt < z)
                        Quad(new(l, t, zs), new(r, t, zs), new(r, t, nt * s), new(l, t, nt * s), 1f);
                    if (nb < z)
                        Quad(new(l, b, zs), new(r, b, zs), new(r, b, nb * s), new(l, b, nb * s), 0.6f);
                }
            }
        }
        mesh.Top = top.ToArray();
        if (verts.Count > 0)
        {
            mesh.Buffer = new VertexBuffer(gd, VertexPositionColorTexture.VertexDeclaration, verts.Count, BufferUsage.WriteOnly);
            mesh.Buffer.SetData(verts.ToArray());
            mesh.Triangles = verts.Count / 3;
        }
        return mesh;
    }

    private static bool IsDoubled(Color[] px, int w, int h)
    {
        if ((w & 1) != 0 || (h & 1) != 0)
            return false;
        for (int y = 0; y < h; y += 2)
        for (int x = 0; x < w; x += 2)
        {
            Color c = px[y * w + x];
            if (c != px[y * w + x + 1] || c != px[(y + 1) * w + x] || c != px[(y + 1) * w + x + 1])
                return false;
        }
        return true;
    }

    // Half depth in px of every cell.
    private static float[] Thickness(bool[] solid, int w, int h, int size, MeshKey key)
    {
        var half = new float[w * h];
        if (key.Shape == Shape.Lathe)
        {
            // Turned bodies: each row is a disc seen from the side.
            for (int y = 0; y < h; y++)
            {
                int x0 = Array.IndexOf(solid, true, y * w, w) - y * w;
                if (x0 < 0)
                    continue;
                int x1 = Array.LastIndexOf(solid, true, y * w + w - 1, w) - y * w;
                float mid = (x0 + x1) * 0.5f, radius = (x1 - x0 + 1) * 0.5f;
                for (int x = x0; x <= x1; x++)
                    half[y * w + x] = MathF.Max(size * 0.5f,
                        key.Depth * size * MathF.Sqrt(radius * radius - (x - mid) * (x - mid))) + key.Bias;
            }
            return half;
        }
        // Two-pass chamfer distance to the silhouette, then rounded.
        var dist = new float[w * h];
        float D(int x, int y) => x < 0 || y < 0 || x >= w || y >= h ? 0f : dist[y * w + x];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
            dist[y * w + x] = !solid[y * w + x] ? 0f
                : MathF.Min(MathF.Min(D(x - 1, y), D(x, y - 1)) + 1f, MathF.Min(D(x - 1, y - 1), D(x + 1, y - 1)) + 1.4f);
        for (int y = h - 1; y >= 0; y--)
        for (int x = w - 1; x >= 0; x--)
            dist[y * w + x] = MathF.Min(dist[y * w + x],
                MathF.Min(MathF.Min(D(x + 1, y), D(x, y + 1)) + 1f, MathF.Min(D(x + 1, y + 1), D(x - 1, y + 1)) + 1.4f));
        for (int i = 0; i < half.Length; i++)
        {
            float d = dist[i] * size;
            half[i] = key.Bias + (key.Shape == Shape.Slab ? MathF.Min(key.Depth, d * 2f)
                : 1f + 1.4f * key.Depth * MathF.Pow(MathF.Max(0f, d - size) / 2f, 0.8f));
        }
        return half;
    }

    private static void DisposeMeshes()
    {
        foreach (Mesh mesh in Meshes.Values)
            mesh.Dispose();
        Meshes.Clear();
    }

    public static void Dispose()
    {
        Reset();
        DisposeMeshes();
        _effect?.Dispose();
        _depthOnly?.Dispose();
        _effect = null;
        _depthOnly = null;
    }
}
