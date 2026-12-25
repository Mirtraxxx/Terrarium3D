using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using MonoMod.RuntimeDetour;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameContent;
using Terraria.Graphics;
using Terraria.Graphics.Shaders;
using Terraria.ID;
using Terraria.ModLoader;

namespace Terrarium3D;

// Captures vanilla Main.DrawProj_Inner sprite and VertexStrip draws and replays them as 3D geometry.
public static class VanillaDraw3D
{
    public enum BlendKind : byte { Alpha, Additive, Multiply }

    public struct CapturedSprite
    {
        public Texture2D Texture;
        public Vector2 Position;     // 2D world px (screenPosition = 0 during capture)
        public Rectangle Source;
        public bool HasSource;
        public Vector2 DestSize;     // >0 when drawn via destinationRectangle overload
        public Color Color;
        public float Rotation;
        public Vector2 Origin;
        public Vector2 Scale;
        public SpriteEffects Effects;
        public float LayerDepth;
        public BlendKind Blend;
    }

    public struct CapturedStrip
    {
        public int Offset;           // index into _stripVerts
        public int Count;
        public BlendKind Blend;
        public bool IsFinalFractal;
        public int ProjType;
    }

    public struct StripVert
    {
        public Vector2 Position;     // 2D world px
        public float Rotation;
        public Color Color;
        public float HalfWidth;      // px
        public float Progress;
        public int OldPosIndex;      // >=0 if matched to proj.oldPos[i], else -1
    }

    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    // Pooled capture buffers (zero steady-state GC)
    private static readonly List<CapturedSprite> _sprites = new(128);
    private static readonly List<CapturedStrip> _strips = new(8);
    private static StripVert[] _stripVerts = new StripVert[1024];
    private static int _stripVertCount;
    private static readonly List<Vector2> _padPos = new(128);
    private static readonly List<float> _padRot = new(128);

    // Pooled GPU vertex buffer
    private static VertexPositionColorTexture[] _verts = new VertexPositionColorTexture[4096];
    private static BasicEffect _effect;
    private static Texture2D _white;
    private static Texture2D _ribbonTex;
    private static Texture2D _softCrossTex;
    private static Vector3[] _whipAnchors = new Vector3[64];

    // Capture state
    private static bool _capturing;
    private static bool _installed;
    private static Projectile _captureProj;
    private static Color _captureLight;
    private static BlendKind _captureBlend;
    private static bool _headlessActive;
    private static bool _swungAttach;
    private static float _attachOriginX, _attachHx, _attachHz, _attachPlayerZ;
    private static bool _lastSwungAttach;
    private static float _lastAttachOriginX, _lastAttachHx, _lastAttachHz, _lastAttachPlayerZ;
    private static readonly List<Hook> _hooks = new();
    private static MethodInfo _drawProjInner;
    private static Action<Main, Projectile> _drawProjInnerFn;
    private static Main _headlessMain;
    private static SpriteBatch _headlessBatch;

    // Expose read-only access for tests
    public static int LastSpriteCount => _sprites.Count;
    public static int LastStripCount => _strips.Count;
    public static IReadOnlyList<CapturedSprite> CapturedSprites => _sprites;
    public static IReadOnlyList<CapturedStrip> CapturedStrips => _strips;
    public static StripVert GetStripVert(int index) => _stripVerts[index];

    private static BlendState _multiplyState;
    private static BlendState MultiplyState => _multiplyState ??= new BlendState
    {
        ColorBlendFunction = BlendFunction.Add,
        ColorSourceBlend = Blend.DestinationColor,
        ColorDestinationBlend = Blend.Zero,
        AlphaBlendFunction = BlendFunction.Add,
        AlphaSourceBlend = Blend.DestinationAlpha,
        AlphaDestinationBlend = Blend.Zero,
    };

    private static Texture2D GetWhite(GraphicsDevice gd)
    {
        if (_white == null || _white.IsDisposed || _white.GraphicsDevice != gd)
        {
            _white?.Dispose();
            _white = new Texture2D(gd, 1, 1);
            _white.SetData(new[] { Color.White });
        }
        return _white;
    }

    // Soft cross-section ribbon texture (matches FinalFractal's luminous trail profile)
    private static Texture2D GetRibbonTex(GraphicsDevice gd)
    {
        if (_ribbonTex == null || _ribbonTex.IsDisposed || _ribbonTex.GraphicsDevice != gd)
        {
            _ribbonTex?.Dispose();
            const int w = 64, h = 16;
            var px = new Color[w * h];
            for (int y = 0; y < h; y++)
            {
                float v = (y + 0.5f) / h * 2f - 1f; // -1..1 across ribbon width
                float edge = MathF.Max(0f, 1f - MathF.Abs(v));
                float across = edge * edge * (3f - 2f * edge);
                float core = MathF.Pow(edge, 4f);
                for (int x = 0; x < w; x++)
                {
                    float u = x / (float)(w - 1); // 0=head, 1=tail
                    float along = MathF.Pow(MathF.Max(0f, 1f - u), 0.7f);
                    float intensity = Math.Clamp(across * along * 0.9f + core * along * 0.4f, 0f, 1f);
                    byte c = (byte)(255f * intensity);
                    byte a = (byte)(255f * MathF.Min(1f, across * along * 0.85f));
                    px[y * w + x] = new Color(c, c, c, a);
                }
            }
            _ribbonTex = new Texture2D(gd, w, h);
            _ribbonTex.SetData(px);
        }
        return _ribbonTex;
    }

    // Soft cross-section glow (1.0 along length, smooth falloff across width) so strip vertex colors
    // control longitudinal fade without double-multiplying.
    private static Texture2D GetSoftCrossTex(GraphicsDevice gd)
    {
        if (_softCrossTex == null || _softCrossTex.IsDisposed || _softCrossTex.GraphicsDevice != gd)
        {
            _softCrossTex?.Dispose();
            const int w = 2, h = 32;
            var px = new Color[w * h];
            for (int y = 0; y < h; y++)
            {
                float v = (y + 0.5f) / h * 2f - 1f;
                float edge = MathF.Max(0f, 1f - MathF.Abs(v));
                float across = edge * edge * (3f - 2f * edge);
                float core = MathF.Pow(edge, 3.5f);
                byte r = (byte)(255f * Math.Clamp(across * 0.92f + core * 0.35f, 0f, 1f));
                byte a = (byte)(255f * Math.Clamp(across * 0.85f, 0f, 1f));
                var c = new Color(r, r, r, a);
                for (int x = 0; x < w; x++) px[y * w + x] = c;
            }
            _softCrossTex = new Texture2D(gd, w, h);
            _softCrossTex.SetData(px);
        }
        return _softCrossTex;
    }

    public static void Dispose()
    {
        _effect?.Dispose();
        _effect = null;
        _white?.Dispose();
        _white = null;
        _ribbonTex?.Dispose();
        _ribbonTex = null;
        _softCrossTex?.Dispose();
        _softCrossTex = null;
        _multiplyState?.Dispose();
        _multiplyState = null;
    }

    // ---- Hooks ----

    public static void InstallHooks()
    {
        if (_installed) return;
        _installed = true;

        _drawProjInner = typeof(Main).GetMethod("DrawProj_Inner", Any);
        if (_drawProjInner != null)
            _drawProjInnerFn = (Action<Main, Projectile>)Delegate.CreateDelegate(typeof(Action<Main, Projectile>), _drawProjInner);

        // SpriteBatch Begin/End (only root 7-arg Begin is called by all other overloads)
        var beginMethod = typeof(SpriteBatch).GetMethod("Begin", new[]
        {
            typeof(SpriteSortMode), typeof(BlendState), typeof(SamplerState),
            typeof(DepthStencilState), typeof(RasterizerState), typeof(Effect), typeof(Matrix)
        });
        if (beginMethod != null)
            _hooks.Add(new Hook(beginMethod, (Action<Action<SpriteBatch, SpriteSortMode, BlendState, SamplerState, DepthStencilState, RasterizerState, Effect, Matrix>, SpriteBatch, SpriteSortMode, BlendState, SamplerState, DepthStencilState, RasterizerState, Effect, Matrix>)
                ((orig, self, mode, blend, sampler, depth, raster, effect, matrix) =>
                {
                    if (_capturing)
                    {
                        _captureBlend = ClassifyBlend(blend);
                        return;
                    }
                    orig(self, mode, blend, sampler, depth, raster, effect, matrix);
                })));

        var endMethod = typeof(SpriteBatch).GetMethod("End", Type.EmptyTypes);
        if (endMethod != null)
            _hooks.Add(new Hook(endMethod, (Action<Action<SpriteBatch>, SpriteBatch>)
                ((orig, self) =>
                {
                    if (_capturing) return;
                    orig(self);
                })));

        // SpriteBatch.Draw — all 7 overloads
        HookSpriteBatchDraw();

        // Main.EntitySpriteDraw — all 3 overloads
        var esdFloat = typeof(Main).GetMethod("EntitySpriteDraw", new[]
        {
            typeof(Texture2D), typeof(Vector2), typeof(Rectangle?), typeof(Color),
            typeof(float), typeof(Vector2), typeof(float), typeof(SpriteEffects), typeof(float)
        });
        if (esdFloat != null)
            _hooks.Add(new Hook(esdFloat, (Action<Action<Texture2D, Vector2, Rectangle?, Color, float, Vector2, float, SpriteEffects, float>, Texture2D, Vector2, Rectangle?, Color, float, Vector2, float, SpriteEffects, float>)
                ((orig, tex, pos, src, col, rot, origin, scale, fx, layer) =>
                {
                    if (_capturing)
                    {
                        AddSprite(tex, pos, src, default, col, rot, origin, new Vector2(scale), fx, layer);
                        return;
                    }
                    orig(tex, pos, src, col, rot, origin, scale, fx, layer);
                })));

        var esdVec = typeof(Main).GetMethod("EntitySpriteDraw", new[]
        {
            typeof(Texture2D), typeof(Vector2), typeof(Rectangle?), typeof(Color),
            typeof(float), typeof(Vector2), typeof(Vector2), typeof(SpriteEffects), typeof(float)
        });
        if (esdVec != null)
            _hooks.Add(new Hook(esdVec, (Action<Action<Texture2D, Vector2, Rectangle?, Color, float, Vector2, Vector2, SpriteEffects, float>, Texture2D, Vector2, Rectangle?, Color, float, Vector2, Vector2, SpriteEffects, float>)
                ((orig, tex, pos, src, col, rot, origin, scale, fx, layer) =>
                {
                    if (_capturing)
                    {
                        AddSprite(tex, pos, src, default, col, rot, origin, scale, fx, layer);
                        return;
                    }
                    orig(tex, pos, src, col, rot, origin, scale, fx, layer);
                })));

        var esdData = typeof(Main).GetMethod("EntitySpriteDraw", new[] { typeof(DrawData) });
        if (esdData != null)
            _hooks.Add(new Hook(esdData, (Action<Action<DrawData>, DrawData>)
                ((orig, data) =>
                {
                    if (_capturing)
                    {
                        Vector2 destSize = data.useDestinationRectangle
                            ? new Vector2(data.destinationRectangle.Width, data.destinationRectangle.Height) : default;
                        Vector2 pos = data.useDestinationRectangle
                            ? new Vector2(data.destinationRectangle.X, data.destinationRectangle.Y) : data.position;
                        AddSprite(data.texture, pos, data.sourceRect, destSize, data.color, data.rotation, data.origin, data.scale, data.effect, 0f);
                        return;
                    }
                    orig(data);
                })));

        // VertexStrip
        var vsPrep = typeof(VertexStrip).GetMethod("PrepareStrip", Any);
        if (vsPrep != null)
            _hooks.Add(new Hook(vsPrep, new PrepareStripHook(OnPrepareStrip)));

        var vsPad = typeof(VertexStrip).GetMethod("PrepareStripWithProceduralPadding", Any);
        if (vsPad != null)
            _hooks.Add(new Hook(vsPad, new PrepareStripPadHook(OnPrepareStripPad)));

        var vsDraw = typeof(VertexStrip).GetMethod("DrawTrail", Any);
        if (vsDraw != null)
            _hooks.Add(new Hook(vsDraw, (Action<Action<VertexStrip>, VertexStrip>)
                ((orig, self) =>
                {
                    if (_capturing) return;
                    orig(self);
                })));

        // FinalFractalHelper.Draw fallback when GameShaders.Misc["FinalFractal"] or pixelShader is missing (headless/off-screen)
        var ffDraw = typeof(FinalFractalHelper).GetMethod("Draw", new[] { typeof(Projectile) });
        if (ffDraw != null)
            _hooks.Add(new Hook(ffDraw, new FinalFractalDrawHook(OnFinalFractalDraw)));

        // Terraprisma (EmpressBladeDrawer) fallback when GameShaders.Misc["EmpressBlade"] is missing off-screen
        var ebDraw = typeof(EmpressBladeDrawer).GetMethod("Draw", new[] { typeof(Projectile) });
        if (ebDraw != null)
            _hooks.Add(new Hook(ebDraw, new EmpressBladeDrawHook(OnEmpressBladeDraw)));

        // Prevent vanilla shader Apply() from touching GraphicsDevice during capture
        var miscApply = typeof(MiscShaderData).GetMethod("Apply", new[] { typeof(DrawData?) });
        if (miscApply != null)
            _hooks.Add(new Hook(miscApply, (Action<Action<MiscShaderData, DrawData?>, MiscShaderData, DrawData?>)
                ((orig, self, dd) => { if (_capturing) return; orig(self, dd); })));

        var armorApply = typeof(ArmorShaderData).GetMethod("Apply", new[] { typeof(Entity), typeof(DrawData?) });
        if (armorApply != null)
            _hooks.Add(new Hook(armorApply, (Action<Action<ArmorShaderData, Entity, DrawData?>, ArmorShaderData, Entity, DrawData?>)
                ((orig, self, e, dd) => { if (_capturing) return; orig(self, e, dd); })));

        var passApply = typeof(EffectPass).GetMethod("Apply", Type.EmptyTypes);
        if (passApply != null)
            _hooks.Add(new Hook(passApply, (Action<Action<EffectPass>, EffectPass>)
                ((orig, self) => { if (_capturing) return; orig(self); })));

        // Return 3D voxel light while capturing
        var lg2 = typeof(Lighting).GetMethod("GetColor", new[] { typeof(int), typeof(int) });
        if (lg2 != null)
            _hooks.Add(new Hook(lg2, (Func<Func<int, int, Color>, int, int, Color>)
                ((orig, x, y) => _capturing ? _captureLight : orig(x, y))));

        var lg3 = typeof(Lighting).GetMethod("GetColor", new[] { typeof(int), typeof(int), typeof(Color) });
        if (lg3 != null)
            _hooks.Add(new Hook(lg3, (Func<Func<int, int, Color, Color>, int, int, Color, Color>)
                ((orig, x, y, originalColor) => _capturing ? MultiplyColor(_captureLight, originalColor) : orig(x, y, originalColor))));

        var lgPt = typeof(Lighting).GetMethod("GetColor", new[] { typeof(Point) });
        if (lgPt != null)
            _hooks.Add(new Hook(lgPt, (Func<Func<Point, Color>, Point, Color>)
                ((orig, pt) => _capturing ? _captureLight : orig(pt))));

        // Skip PrepareDrawnProjectileDrawing while capturing (we manage entity/shader state and avoid Main.Transform null off-screen)
        var prepProj = typeof(Main).GetMethod("PrepareDrawnProjectileDrawing", new[] { typeof(Projectile) });
        if (prepProj != null)
            _hooks.Add(new Hook(prepProj, (Action<Action<Main, Projectile>, Main, Projectile>)
                ((orig, self, p) => { if (_capturing) { Main.CurrentDrawnEntity = p; Main.CurrentDrawnEntityShader = 0; return; } orig(self, p); })));

        // Skip LoadProjectile/LoadItem when running with our headless Main placeholder
        var loadProj = typeof(Main).GetMethod("LoadProjectile", new[] { typeof(int) });
        if (loadProj != null)
            _hooks.Add(new Hook(loadProj, (Action<Action<Main, int>, Main, int>)
                ((orig, self, id) => { if (_capturing && _headlessActive) return; orig(self, id); })));

        var loadItem = typeof(Main).GetMethod("LoadItem", new[] { typeof(int) });
        if (loadItem != null)
            _hooks.Add(new Hook(loadItem, (Action<Action<Main, int>, Main, int>)
                ((orig, self, id) => { if (_capturing && _headlessActive) return; orig(self, id); })));
    }

    private delegate void PrepareStripOrig(VertexStrip self, Vector2[] positions, float[] rotations,
        VertexStrip.StripColorFunction colorFunction, VertexStrip.StripHalfWidthFunction widthFunction,
        Vector2 offsetForAllPositions, int? expectedVertexPairsAmount, bool includeBacksides);
    private delegate void PrepareStripHook(PrepareStripOrig orig, VertexStrip self, Vector2[] positions, float[] rotations,
        VertexStrip.StripColorFunction colorFunction, VertexStrip.StripHalfWidthFunction widthFunction,
        Vector2 offsetForAllPositions, int? expectedVertexPairsAmount, bool includeBacksides);

    private delegate void PrepareStripPadOrig(VertexStrip self, Vector2[] positions, float[] rotations,
        VertexStrip.StripColorFunction colorFunction, VertexStrip.StripHalfWidthFunction widthFunction,
        Vector2 offsetForAllPositions, bool includeBacksides, bool tryStoppingOddBug);
    private delegate void PrepareStripPadHook(PrepareStripPadOrig orig, VertexStrip self, Vector2[] positions, float[] rotations,
        VertexStrip.StripColorFunction colorFunction, VertexStrip.StripHalfWidthFunction widthFunction,
        Vector2 offsetForAllPositions, bool includeBacksides, bool tryStoppingOddBug);

    private delegate void FinalFractalDrawOrig(ref FinalFractalHelper self, Projectile proj);
    private delegate void FinalFractalDrawHook(FinalFractalDrawOrig orig, ref FinalFractalHelper self, Projectile proj);

    private delegate void EmpressBladeDrawOrig(ref EmpressBladeDrawer self, Projectile proj);
    private delegate void EmpressBladeDrawHook(EmpressBladeDrawOrig orig, ref EmpressBladeDrawer self, Projectile proj);

    private static void HookSpriteBatchDraw()
    {
        var sb = typeof(SpriteBatch);
        var d1 = sb.GetMethod("Draw", new[] { typeof(Texture2D), typeof(Vector2), typeof(Color) });
        if (d1 != null) _hooks.Add(new Hook(d1, (Action<Action<SpriteBatch, Texture2D, Vector2, Color>, SpriteBatch, Texture2D, Vector2, Color>)
            ((orig, self, tex, pos, col) =>
            {
                if (_capturing) { AddSprite(tex, pos, null, default, col, 0f, Vector2.Zero, Vector2.One, SpriteEffects.None, 0f); return; }
                orig(self, tex, pos, col);
            })));

        var d2 = sb.GetMethod("Draw", new[] { typeof(Texture2D), typeof(Vector2), typeof(Rectangle?), typeof(Color) });
        if (d2 != null) _hooks.Add(new Hook(d2, (Action<Action<SpriteBatch, Texture2D, Vector2, Rectangle?, Color>, SpriteBatch, Texture2D, Vector2, Rectangle?, Color>)
            ((orig, self, tex, pos, src, col) =>
            {
                if (_capturing) { AddSprite(tex, pos, src, default, col, 0f, Vector2.Zero, Vector2.One, SpriteEffects.None, 0f); return; }
                orig(self, tex, pos, src, col);
            })));

        var d3 = sb.GetMethod("Draw", new[] { typeof(Texture2D), typeof(Vector2), typeof(Rectangle?), typeof(Color), typeof(float), typeof(Vector2), typeof(float), typeof(SpriteEffects), typeof(float) });
        if (d3 != null) _hooks.Add(new Hook(d3, (Action<Action<SpriteBatch, Texture2D, Vector2, Rectangle?, Color, float, Vector2, float, SpriteEffects, float>, SpriteBatch, Texture2D, Vector2, Rectangle?, Color, float, Vector2, float, SpriteEffects, float>)
            ((orig, self, tex, pos, src, col, rot, origin, scale, fx, layer) =>
            {
                if (_capturing) { AddSprite(tex, pos, src, default, col, rot, origin, new Vector2(scale), fx, layer); return; }
                orig(self, tex, pos, src, col, rot, origin, scale, fx, layer);
            })));

        var d4 = sb.GetMethod("Draw", new[] { typeof(Texture2D), typeof(Vector2), typeof(Rectangle?), typeof(Color), typeof(float), typeof(Vector2), typeof(Vector2), typeof(SpriteEffects), typeof(float) });
        if (d4 != null) _hooks.Add(new Hook(d4, (Action<Action<SpriteBatch, Texture2D, Vector2, Rectangle?, Color, float, Vector2, Vector2, SpriteEffects, float>, SpriteBatch, Texture2D, Vector2, Rectangle?, Color, float, Vector2, Vector2, SpriteEffects, float>)
            ((orig, self, tex, pos, src, col, rot, origin, scale, fx, layer) =>
            {
                if (_capturing) { AddSprite(tex, pos, src, default, col, rot, origin, scale, fx, layer); return; }
                orig(self, tex, pos, src, col, rot, origin, scale, fx, layer);
            })));

        var d5 = sb.GetMethod("Draw", new[] { typeof(Texture2D), typeof(Rectangle), typeof(Color) });
        if (d5 != null) _hooks.Add(new Hook(d5, (Action<Action<SpriteBatch, Texture2D, Rectangle, Color>, SpriteBatch, Texture2D, Rectangle, Color>)
            ((orig, self, tex, dst, col) =>
            {
                if (_capturing) { AddSprite(tex, new Vector2(dst.X, dst.Y), null, new Vector2(dst.Width, dst.Height), col, 0f, Vector2.Zero, Vector2.One, SpriteEffects.None, 0f); return; }
                orig(self, tex, dst, col);
            })));

        var d6 = sb.GetMethod("Draw", new[] { typeof(Texture2D), typeof(Rectangle), typeof(Rectangle?), typeof(Color) });
        if (d6 != null) _hooks.Add(new Hook(d6, (Action<Action<SpriteBatch, Texture2D, Rectangle, Rectangle?, Color>, SpriteBatch, Texture2D, Rectangle, Rectangle?, Color>)
            ((orig, self, tex, dst, src, col) =>
            {
                if (_capturing) { AddSprite(tex, new Vector2(dst.X, dst.Y), src, new Vector2(dst.Width, dst.Height), col, 0f, Vector2.Zero, Vector2.One, SpriteEffects.None, 0f); return; }
                orig(self, tex, dst, src, col);
            })));

        var d7 = sb.GetMethod("Draw", new[] { typeof(Texture2D), typeof(Rectangle), typeof(Rectangle?), typeof(Color), typeof(float), typeof(Vector2), typeof(SpriteEffects), typeof(float) });
        if (d7 != null) _hooks.Add(new Hook(d7, (Action<Action<SpriteBatch, Texture2D, Rectangle, Rectangle?, Color, float, Vector2, SpriteEffects, float>, SpriteBatch, Texture2D, Rectangle, Rectangle?, Color, float, Vector2, SpriteEffects, float>)
            ((orig, self, tex, dst, src, col, rot, origin, fx, layer) =>
            {
                if (_capturing) { AddSprite(tex, new Vector2(dst.X, dst.Y), src, new Vector2(dst.Width, dst.Height), col, rot, origin, Vector2.One, fx, layer); return; }
                orig(self, tex, dst, src, col, rot, origin, fx, layer);
            })));
    }

    private static BlendKind ClassifyBlend(BlendState blend)
    {
        if (blend == null) return BlendKind.Alpha;
        if (blend == BlendState.Additive) return BlendKind.Additive;
        if (blend.ColorSourceBlend == Blend.DestinationColor && blend.ColorDestinationBlend == Blend.Zero)
            return BlendKind.Multiply;
        return BlendKind.Alpha;
    }

    private static Color MultiplyColor(Color a, Color b)
        => new(a.R * b.R / 255, a.G * b.G / 255, a.B * b.B / 255, a.A * b.A / 255);

    private static void AddSprite(Texture2D tex, Vector2 pos, Rectangle? src, Vector2 destSize,
        Color color, float rot, Vector2 origin, Vector2 scale, SpriteEffects fx, float layer)
    {
        if (tex == null || tex.IsDisposed) return;
        if (color.PackedValue == 0) return;
        _sprites.Add(new CapturedSprite
        {
            Texture = tex,
            Position = pos,
            Source = src ?? default,
            HasSource = src.HasValue,
            DestSize = destSize,
            Color = color,
            Rotation = rot,
            Origin = origin,
            Scale = scale,
            Effects = fx,
            LayerDepth = layer,
            Blend = _captureBlend,
        });
    }

    private static void EnsureStripVerts(int needed)
    {
        if (_stripVertCount + needed <= _stripVerts.Length) return;
        int next = _stripVerts.Length * 2;
        while (next < _stripVertCount + needed) next *= 2;
        Array.Resize(ref _stripVerts, next);
    }

    private static void OnPrepareStrip(PrepareStripOrig orig, VertexStrip self, Vector2[] positions, float[] rotations,
        VertexStrip.StripColorFunction colorFunction, VertexStrip.StripHalfWidthFunction widthFunction,
        Vector2 offsetForAllPositions, int? expectedVertexPairsAmount, bool includeBacksides)
    {
        if (!_capturing)
        {
            orig(self, positions, rotations, colorFunction, widthFunction, offsetForAllPositions, expectedVertexPairsAmount, includeBacksides);
            return;
        }
        int len = positions?.Length ?? 0;
        if (len < 2 || colorFunction == null || widthFunction == null) return;
        int count = 0;
        for (int i = 0; i < len; i++)
        {
            if (positions[i] == Vector2.Zero) break;
            count++;
        }
        if (count < 2) return;
        int denom = Math.Max(1, (expectedVertexPairsAmount ?? count) - 1);
        int start = _stripVertCount;
        EnsureStripVerts(count);
        for (int i = 0; i < count; i++)
        {
            float prog = (float)i / denom;
            _stripVerts[_stripVertCount++] = new StripVert
            {
                Position = positions[i] + offsetForAllPositions,
                Rotation = MathHelper.WrapAngle(rotations[i]),
                Color = colorFunction(prog),
                HalfWidth = widthFunction(prog),
                Progress = prog,
                OldPosIndex = ReferenceEquals(positions, _captureProj?.oldPos) ? i : -1,
            };
        }
        _strips.Add(new CapturedStrip
        {
            Offset = start,
            Count = count,
            Blend = _captureBlend,
            IsFinalFractal = _captureProj?.type == ProjectileID.FinalFractal,
            ProjType = _captureProj?.type ?? 0,
        });
    }

    private static void OnPrepareStripPad(PrepareStripPadOrig orig, VertexStrip self, Vector2[] positions, float[] rotations,
        VertexStrip.StripColorFunction colorFunction, VertexStrip.StripHalfWidthFunction widthFunction,
        Vector2 offsetForAllPositions, bool includeBacksides, bool tryStoppingOddBug)
    {
        if (!_capturing)
        {
            orig(self, positions, rotations, colorFunction, widthFunction, offsetForAllPositions, includeBacksides, tryStoppingOddBug);
            return;
        }
        int len = positions?.Length ?? 0;
        if (len < 2 || colorFunction == null || widthFunction == null) return;
        _padPos.Clear();
        _padRot.Clear();
        for (int i = 0; i < len && positions[i] != Vector2.Zero; i++)
        {
            Vector2 p0 = positions[i];
            float r0 = MathHelper.WrapAngle(rotations[i]);
            _padPos.Add(p0);
            _padRot.Add(r0);
            if (i + 1 >= len || positions[i + 1] == Vector2.Zero) continue;
            Vector2 p1 = positions[i + 1];
            float r1 = MathHelper.WrapAngle(rotations[i + 1]);
            int steps = (int)(Math.Abs(MathHelper.WrapAngle(r1 - r0)) / (MathF.PI / 12f));
            if (steps == 0) continue;
            float dist = Vector2.Distance(p0, p1);
            Vector2 c0 = p0 + r0.ToRotationVector2() * dist;
            Vector2 c1 = p1 - r1.ToRotationVector2() * dist;
            int total = steps + 2;
            Vector2 prev = p0;
            for (int k = 1; k < total; k++)
            {
                Vector2 mid = Vector2.CatmullRom(c0, p0, p1, c1, k / (float)total);
                float rm = MathHelper.WrapAngle((prev - mid).ToRotation());
                _padPos.Add(mid);
                _padRot.Add(rm);
                prev = mid;
            }
        }
        int count = _padPos.Count;
        if (count < 2) return;
        int start = _stripVertCount;
        EnsureStripVerts(count);
        for (int i = 0; i < count; i++)
        {
            float prog = (float)i / (count - 1);
            _stripVerts[_stripVertCount++] = new StripVert
            {
                Position = _padPos[i] + offsetForAllPositions,
                Rotation = _padRot[i],
                Color = colorFunction(prog),
                HalfWidth = widthFunction(prog),
                Progress = prog,
                OldPosIndex = -1, // resolved by position match in ResolveWorldPos
            };
        }
        _strips.Add(new CapturedStrip
        {
            Offset = start,
            Count = count,
            Blend = _captureBlend,
            IsFinalFractal = _captureProj?.type == ProjectileID.FinalFractal,
            ProjType = _captureProj?.type ?? 0,
        });
    }

    private static readonly VertexStrip _fallbackStrip = new();

    private static void OnFinalFractalDraw(FinalFractalDrawOrig orig, ref FinalFractalHelper self, Projectile proj)
    {
        if (!_capturing || (Main.pixelShader != null && GameShaders.Misc != null && GameShaders.Misc.ContainsKey("FinalFractal")))
        {
            orig(ref self, proj);
            return;
        }
        // Headless / off-screen path: vanilla's Misc["FinalFractal"] shader isn't loaded,
        // so still capture the exact VertexStrip geometry using vanilla's profile.
        var profile = FinalFractalHelper.GetFinalFractalProfile((int)proj.ai[1]);
        _fallbackStrip.PrepareStrip(proj.oldPos, proj.oldRot, profile.colorMethod, profile.widthMethod,
            -Main.screenPosition + proj.Size / 2f, proj.oldPos.Length, includeBacksides: true);
        _fallbackStrip.DrawTrail();
    }

    private static void OnEmpressBladeDraw(EmpressBladeDrawOrig orig, ref EmpressBladeDrawer self, Projectile proj)
    {
        if (!_capturing || (Main.pixelShader != null && GameShaders.Misc != null && GameShaders.Misc.ContainsKey("EmpressBlade")))
        {
            orig(ref self, proj);
            return;
        }
        Color start = self.ColorStart, end = self.ColorEnd;
        _fallbackStrip.PrepareStripWithProceduralPadding(proj.oldPos, proj.oldRot,
            p => Color.Lerp(start, end, p) * (1f - p) * proj.Opacity,
            p => MathHelper.Lerp(26f, 0f, p),
            -Main.screenPosition + proj.Size / 2f, includeBacksides: true);
        _fallbackStrip.DrawTrail();
    }

    // ---- Capture ----

    public static bool Capture(Projectile proj, Color light)
        => CaptureWith(proj, light, RunVanillaDrawProj);

    public static bool CaptureWith(Projectile proj, Color light, Action<Projectile> draw)
    {
        if (proj == null || !proj.active || draw == null) return false;
        if (!_installed) InstallHooks();

        _sprites.Clear();
        _strips.Clear();
        _stripVertCount = 0;

        bool prevCapturing = _capturing;
        Projectile prevProj = _captureProj;
        Color prevLight = _captureLight;
        BlendKind prevBlend = _captureBlend;
        Vector2 savedScreen = Main.screenPosition;
        Vector2 savedProjPos = proj.position;
        Vector2 savedProjVel = proj.velocity;
        bool savedMenu = Main.gameMenu;
        Entity savedEntity = Main.CurrentDrawnEntity;
        int savedShader = Main.CurrentDrawnEntityShader;
        bool swungForAttach = false;
        float attachHx = 1f, attachHz = 0f, attachOriginX = 0f, attachPlayerZ = 0f, attachDistXZ = 0f;

        // Player-anchored attachments (whips, yoyos, flails, spears) compute their geometry
        // from the 2D X gap to owner.MountedCenter; swing into the real 3D distance while capturing.
        if (proj.owner >= 0 && proj.owner < Main.player.Length && Main.player[proj.owner] is { } attachOwner
            && (proj.aiStyle is ProjAIStyleID.Yoyo or ProjAIStyleID.Flail or ProjAIStyleID.Whip or ProjAIStyleID.Spear or ProjAIStyleID.ShortSword
                || ProjectileID.Sets.IsAWhip[proj.type] || proj.bobber))
        {
            float pzNow = Projectile3D.GetZ(proj);
            attachPlayerZ = TerrariumSystem.Player.Position.Z;
            Vector2 mc = attachOwner.MountedCenter;
            float dx = proj.Center.X - mc.X;
            float dz = (pzNow - attachPlayerZ) * 16f;
            attachDistXZ = MathF.Sqrt(dx * dx + dz * dz);
            if (attachDistXZ > 1f)
            {
                attachHx = dx / attachDistXZ;
                attachHz = dz / attachDistXZ;
                attachOriginX = mc.X;
                proj.position.X = mc.X + attachDistXZ - proj.width * 0.5f;
                float vzNow = Projectile3D.GetVz(proj);
                proj.velocity.X = proj.velocity.X * attachHx + vzNow * attachHz;
                swungForAttach = true;
            }
        }

        _capturing = true;
        _captureProj = proj;
        _captureLight = light;
        _captureBlend = BlendKind.Alpha;
        _swungAttach = swungForAttach;
        _attachOriginX = attachOriginX;
        _attachHx = attachHx;
        _attachHz = attachHz;
        _attachPlayerZ = attachPlayerZ;
        Main.screenPosition = Vector2.Zero;
        Main.CurrentDrawnEntity = proj;
        Main.CurrentDrawnEntityShader = 0;

        try
        {
            draw(proj);
        }
        finally
        {
            if (swungForAttach)
            {
                proj.position = savedProjPos;
                proj.velocity = savedProjVel;
            }
            Main.screenPosition = savedScreen;
            Main.gameMenu = savedMenu;
            Main.CurrentDrawnEntity = savedEntity;
            Main.CurrentDrawnEntityShader = savedShader;
            _capturing = prevCapturing;
            _captureProj = prevProj;
            _captureLight = prevLight;
            _captureBlend = prevBlend;
            _swungAttach = false;
        }

        // Persist attachment mapping for the immediately following DrawSprites/DrawStrips replay
        _lastSwungAttach = swungForAttach;
        _lastAttachOriginX = attachOriginX;
        _lastAttachHx = attachHx;
        _lastAttachHz = attachHz;
        _lastAttachPlayerZ = attachPlayerZ;

        return _sprites.Count > 0 || _strips.Count > 0;
    }

    private static void RunVanillaDrawProj(Projectile proj)
    {
        if (_drawProjInnerFn == null) return;
        if (proj.owner < 0 || proj.owner >= Main.player.Length || Main.player[proj.owner] == null) return;
        Main savedMain = Main.instance;
        SpriteBatch savedBatch = Main.spriteBatch;
        bool prevHeadless = _headlessActive;
        if (savedMain == null)
        {
            _headlessActive = true;
            Main.instance = _headlessMain ??= (Main)RuntimeHelpers.GetUninitializedObject(typeof(Main));
        }
        if (savedBatch == null)
            Main.spriteBatch = _headlessBatch ??= (SpriteBatch)RuntimeHelpers.GetUninitializedObject(typeof(SpriteBatch));
        try
        {
            _drawProjInnerFn(Main.instance, proj);
        }
        finally
        {
            if (savedBatch == null) Main.spriteBatch = null;
            if (savedMain == null)
            {
                Main.instance = null;
                _headlessActive = prevHeadless;
            }
        }
    }

    // ---- 3D Replay ----

    private static Vector3 ResolveWorldPos(Projectile proj, Vector2 worldPx, int oldPosIdx, Vector3 camRight, Vector3 camUp, out float z)
    {
        float pz = Projectile3D.GetZ(proj);
        Vector2 pc = proj.Center;
        if (oldPosIdx >= 0 && Projectile3D.TryGetOldDepth(proj, oldPosIdx, out float oz))
        {
            z = oz;
            return new Vector3(worldPx.X / 16f, -worldPx.Y / 16f, z);
        }

        // Player-anchored attachments captured in the swung plane (whips, yoyo strings, flail chains)
        if (_lastSwungAttach && (proj.aiStyle is ProjAIStyleID.Yoyo or ProjAIStyleID.Flail or ProjAIStyleID.Whip || ProjectileID.Sets.IsAWhip[proj.type]))
        {
            float alongTiles = (worldPx.X - _lastAttachOriginX) / 16f;
            float wx = _lastAttachOriginX / 16f + alongTiles * _lastAttachHx;
            float wz = _lastAttachPlayerZ + alongTiles * _lastAttachHz;
            z = wz;
            return new Vector3(wx, -worldPx.Y / 16f, wz);
        }

        // Exact match to projectile center
        if (Vector2.DistanceSquared(worldPx, pc) <= 1.5f)
        {
            z = pz;
            return new Vector3(worldPx.X / 16f, -worldPx.Y / 16f, z);
        }

        // Local decorative offsets around billboarded slashes & glows (rim sparkles, 4-way outlines)
        // must stay on the camera plane so they never detach sideways when viewed from the side.
        if (proj.type is ProjectileID.TerraBlade2 or ProjectileID.TerraBlade2Shot
            or ProjectileID.NightsEdge or ProjectileID.TrueNightsEdge
            or ProjectileID.Excalibur or ProjectileID.TrueExcalibur
            or ProjectileID.TheHorsemansBlade or ProjectileID.LightsBane)
        {
            Vector2 dPx = (worldPx - pc) / 16f;
            Vector3 p3 = new Vector3(pc.X / 16f, -pc.Y / 16f, pz) + camRight * dPx.X - camUp * dPx.Y;
            z = p3.Z;
            return p3;
        }

        // Match against proj.oldPos (handles Zenith ghosts, Betsy trail, Razorblade, Star Wrath, etc.)
        if (proj.oldPos != null && proj.oldPos.Length > 0)
        {
            Vector2 halfSize = proj.Size * 0.5f;
            int bestIdx = -1;
            float bestDistSq = 9f; // within 3 px
            for (int i = 0; i < proj.oldPos.Length; i++)
            {
                Vector2 op = proj.oldPos[i];
                if (op == Vector2.Zero) continue;
                float dSq = Vector2.DistanceSquared(op + halfSize, worldPx);
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestIdx = i;
                }
            }
            if (bestIdx >= 0 && Projectile3D.TryGetOldDepth(proj, bestIdx, out oz))
            {
                z = oz;
                return new Vector3(worldPx.X / 16f, -worldPx.Y / 16f, z);
            }

            // Interpolate along oldPos polyline for Meowmere / GolfBall / procedural-padded strips
            float nearestSegSq = 36f; // within 6 px of segment
            float interpZ = pz;
            bool foundSeg = false;
            for (int i = 0; i + 1 < proj.oldPos.Length; i++)
            {
                Vector2 a = proj.oldPos[i];
                Vector2 b = proj.oldPos[i + 1];
                if (a == Vector2.Zero || b == Vector2.Zero) continue;
                a += halfSize;
                b += halfSize;
                Vector2 ab = b - a;
                float abSq = ab.LengthSquared();
                if (abSq < 0.01f) continue;
                float t = Math.Clamp(Vector2.Dot(worldPx - a, ab) / abSq, 0f, 1f);
                float dSq = Vector2.DistanceSquared(worldPx, a + ab * t);
                if (dSq < nearestSegSq)
                {
                    nearestSegSq = dSq;
                    Projectile3D.TryGetOldDepth(proj, i, out float za);
                    Projectile3D.TryGetOldDepth(proj, i + 1, out float zb);
                    interpZ = MathHelper.Lerp(za, zb, t);
                    foundSeg = true;
                }
            }
            if (foundSeg)
            {
                z = interpZ;
                return new Vector3(worldPx.X / 16f, -worldPx.Y / 16f, z);
            }
        }

        // Player-anchored attachments (yoyo strings, flail chains, whips)
        if (proj.owner >= 0 && proj.owner < Main.player.Length && Main.player[proj.owner] is { } owner
            && (proj.aiStyle is ProjAIStyleID.Yoyo or ProjAIStyleID.Flail or ProjAIStyleID.Whip || ProjectileID.Sets.IsAWhip[proj.type]))
        {
            Vector2 mc = owner.MountedCenter;
            Vector2 span = pc - mc;
            float spanSq = span.LengthSquared();
            if (spanSq > 1f)
            {
                float t = Math.Clamp(Vector2.Dot(worldPx - mc, span) / spanSq, 0f, 1.5f);
                float playerZ = TerrariumSystem.Player.Position.Z;
                z = MathHelper.Lerp(playerZ, pz, Math.Clamp(t, 0f, 1f));
                return new Vector3(worldPx.X / 16f, -worldPx.Y / 16f, z);
            }
        }

        // Velocity-aligned afterimages (Nightglow 932, Terraprisma 946) offset behind the projectile along -heading
        float vz = Projectile3D.GetVz(proj);
        if (MathF.Abs(vz) > 0.05f)
        {
            Vector2 off = worldPx - pc;
            Vector2 vel2 = proj.velocity;
            float speed2 = vel2.Length();
            if (speed2 > 0.1f && off.LengthSquared() > 4f)
            {
                float along = Vector2.Dot(off, vel2 / speed2);
                float speed3 = MathF.Sqrt(speed2 * speed2 + vz * vz);
                if (MathF.Abs(along) > 1f && speed3 > 0.1f)
                {
                    float scale = MathF.Abs(along) / speed3;
                    float sign = MathF.Sign(along);
                    Vector3 v3 = new(vel2.X, -vel2.Y, vz);
                    Vector3 p3 = new Vector3(pc.X / 16f, -pc.Y / 16f, pz) + v3 * (sign * scale / 16f);
                    z = p3.Z;
                    return p3;
                }
            }
        }

        z = pz;
        return new Vector3(worldPx.X / 16f, -worldPx.Y / 16f, z);
    }

    private static void EnsureVerts(int needed)
    {
        if (needed <= _verts.Length) return;
        int next = _verts.Length * 2;
        while (next < needed) next *= 2;
        Array.Resize(ref _verts, next);
    }

    private static bool NearEyeFade(Vector3 eye, Vector3 pos, float spriteHeightTiles, bool isGhost, out float fade)
    {
        float distSq = Vector3.DistanceSquared(eye, pos);
        float minDist = isGhost ? 2.2f : 1.1f;
        if (distSq < minDist * minDist) { fade = 0f; return false; }
        float d = MathF.Sqrt(distSq);
        // Prevent any projectile or trail ghost close to the camera from covering half the view.
        float apparentFrac = spriteHeightTiles / MathF.Max(0.1f, d * 1.15f); // ~FOV 60 vertical span
        float sizeCap = isGhost ? 0.34f : 0.62f;
        if (apparentFrac > sizeCap * 1.45f) { fade = 0f; return false; }
        float sizeFade = apparentFrac <= sizeCap ? 1f : 1f - (apparentFrac - sizeCap) / (sizeCap * 0.45f);
        float distFadeEnd = isGhost ? 4.4f : 2.6f;
        float distFade = d >= distFadeEnd ? 1f : MathHelper.SmoothStep(0f, 1f, (d - minDist) / (distFadeEnd - minDist));
        fade = MathF.Min(sizeFade, distFade);
        return fade > 0.01f;
    }

    private static Color ScaleColor(Color c, float factor)
    {
        if (factor >= 0.999f) return c;
        return new Color((byte)(c.R * factor), (byte)(c.G * factor), (byte)(c.B * factor), (byte)(c.A * factor));
    }

    private static void SetBlend(GraphicsDevice gd, BlendKind kind)
    {
        gd.BlendState = kind switch
        {
            BlendKind.Additive => BlendState.Additive,
            BlendKind.Multiply => MultiplyState,
            _ => BlendState.AlphaBlend,
        };
    }

    private static void FlushBatch(GraphicsDevice gd, Texture2D tex, BlendKind blend, int vertCount)
    {
        if (vertCount == 0) return;
        SetBlend(gd, blend);
        _effect.Texture = tex;
        var passes = _effect.CurrentTechnique.Passes;
        for (int i = 0; i < passes.Count; i++)
        {
            passes[i].Apply();
            gd.DrawUserPrimitives(PrimitiveType.TriangleList, _verts, 0, vertCount / 3);
        }
    }

    public static bool DrawProjectile(GraphicsDevice gd, Matrix view, Matrix projection, Projectile proj,
        Vector3 eye, Vector3 camRight, Vector3 camUp, Color light,
        bool fogEnabled, float fogStart, float fogEnd, Vector3 fogColor)
    {
        bool dragon = Projectile3D.IsDragon(proj);
        var (turn, side) = (proj.rotation, proj.spriteDirection);
        if (dragon)
        {
            // Each piece lies along the body, back up, so the pieces join from every side.
            (proj.rotation, proj.spriteDirection) = (0f, 1);
            LieAlong(Projectile3D.DragonAhead(proj), new Vector3(proj.Center.X / 16f, -proj.Center.Y / 16f, Projectile3D.GetZ(proj)) - eye, ref camRight, ref camUp);
        }
        bool captured = Capture(proj, light);
        (proj.rotation, proj.spriteDirection) = (turn, side);
        if (!captured) return false;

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
            _effect.FogEnabled = fogEnabled;
            _effect.FogStart = fogStart;
            _effect.FogEnd = fogEnd;
            _effect.FogColor = fogColor;

            gd.DepthStencilState = DepthStencilState.DepthRead;
            gd.RasterizerState = RasterizerState.CullNone;

            // Draw captured VertexStrip ribbons first (under blades/orbs)
            DrawStrips(gd, proj, eye, camRight);

            // Draw captured sprites in exact vanilla order
            gd.SamplerStates[0] = SamplerState.PointClamp;
            DrawSprites(gd, proj, eye, camRight, camUp);
        }
        finally
        {
            gd.BlendState = prevBlend;
            gd.DepthStencilState = prevDepth;
            gd.RasterizerState = prevRaster;
            gd.SamplerStates[0] = prevSampler;
            gd.Textures[0] = prevTex;
        }
        return true;
    }

    // Axes for a sprite whose top points along `way`, turned about it toward the camera. Seen from
    // right behind or ahead it is tilted, or there would be nothing left of it to see.
    private static void LieAlong(Vector3 way, Vector3 look, ref Vector3 right, ref Vector3 up)
    {
        look = look.LengthSquared() > 1e-6f ? Vector3.Normalize(look) : Vector3.Cross(up, right);
        const float most = 0.8f;
        float deep = Vector3.Dot(way, look);
        if (MathF.Abs(deep) > most)
        {
            Vector3 flat = way - look * deep;
            flat = flat.LengthSquared() > 1e-4f ? Vector3.Normalize(flat) : up;
            way = flat * MathF.Sqrt(1f - most * most) + look * (most * MathF.Sign(deep));
        }
        Vector3 belly = Vector3.Normalize(Vector3.Cross(way, look));
        up = way;
        right = belly.Y > 0f ? -belly : belly;
    }

    // Deterministic slight roll around the player's aim plane so flat vertical swings
    // (Zenith ellipses, Night's Edge / Terra Blade slash arcs) stay visible from first person
    // without moving any vertex in depth (Z along aim stays exact).
    private static bool TryGetPlaneTilt(Projectile proj, out Vector3 pivot, out Vector3 axis, out float cosT, out float sinT)
    {
        pivot = default; axis = default; cosT = 1f; sinT = 0f;
        float tilt = 0f;
        if (proj.type == ProjectileID.FinalFractal)
        {
            int idx = (proj.whoAmI + (int)proj.ai[1]) & 7;
            float sign = (idx & 1) == 0 ? 1f : -1f;
            float mag = 0.38f + ((idx >> 1) & 3) * 0.22f; // ~22°..60° fan so arcs sweep visibly left/right from first person
            tilt = sign * mag;
        }
        else return false;

        if (proj.owner < 0 || proj.owner >= Main.player.Length || Main.player[proj.owner] is not { } o)
            return false;
        float pzNow = Projectile3D.GetZ(proj);
        float playerZ = TerrariumSystem.Player.Position.Z;
        Vector3 ownerMc = new(o.MountedCenter.X / 16f, -o.MountedCenter.Y / 16f, playerZ);
        float dx = proj.Center.X / 16f - ownerMc.X;
        float dz = pzNow - playerZ;
        axis = new Vector3(dx, 0f, dz);
        if (axis.LengthSquared() < 0.04f)
            axis = new Vector3(MathF.Sin(-TerrariumSystem.Player.Yaw), 0f, -MathF.Cos(-TerrariumSystem.Player.Yaw));
        axis = Vector3.Normalize(axis);
        pivot = ownerMc;
        (sinT, cosT) = MathF.SinCos(tilt);
        return true;
    }

    // Where a sword's arc (190) and the wave it throws (191) lie in the world. Their art is a circle around
    // the projectile, turned from the aim: `along` is that aim, `side` what is up in 2D. The swing sweeps
    // around the player from the right; the wave flies off edge first, leaning back just enough to show its face from behind.
    private static void SlashPlane(Projectile proj, bool swing, bool firstPerson, out Vector3 along, out Vector3 side, out float turn)
    {
        float vz = Projectile3D.GetVz(proj);
        along = new Vector3(proj.velocity.X, -proj.velocity.Y, vz);
        float yaw = TerrariumSystem.Player.Yaw;
        along = along.LengthSquared() > 1e-6f ? Vector3.Normalize(along) : new Vector3(-MathF.Sin(yaw), 0f, -MathF.Cos(yaw));
        Vector3 right = Vector3.Cross(along, Vector3.Up);
        right = right.LengthSquared() > 1e-4f ? Vector3.Normalize(right) : new Vector3(MathF.Cos(yaw), 0f, -MathF.Sin(yaw));
        (float sin, float cos) = MathF.SinCos(swing ? firstPerson ? SwingRoll : 0.2f : WaveRoll);
        side = right * cos + Vector3.Cross(right, along) * sin;
        // The game turned the art by the aim's angle in the plane it ran in, which faces along the aim.
        turn = -MathF.Atan2(proj.velocity.Y, MathF.Sqrt(proj.velocity.X * proj.velocity.X + vz * vz));
        if (swing)
            turn += SwingLead * MathF.Sign(proj.ai[0]); // brightest in front of the eyes, not beside them
        (sin, cos) = MathF.SinCos(swing ? firstPerson ? SwingLift : 0f : WaveLift);
        along = along * cos + Vector3.Cross(side, along) * sin;
    }

    private const float SwingRoll = 0.22f, SwingLift = 0.2f, SwingLead = 0.9f, WaveRoll = 0.15f, WaveLift = 0.35f;

    private static Vector3 ApplyTilt(Vector3 p, Vector3 pivot, Vector3 axis, float cosT, float sinT)
    {
        Vector3 v = p - pivot;
        float along = Vector3.Dot(v, axis);
        Vector3 perp = v - axis * along;
        Vector3 cross = Vector3.Cross(axis, perp);
        return pivot + axis * along + perp * cosT + cross * sinT;
    }

    private static void DrawStrips(GraphicsDevice gd, Projectile proj, Vector3 eye, Vector3 camRight)
    {
        if (_strips.Count == 0) return;
        bool hasTilt = TryGetPlaneTilt(proj, out var tiltPivot, out var tiltAxis, out float tiltCos, out float tiltSin);
        gd.SamplerStates[0] = SamplerState.LinearClamp;
        for (int s = 0; s < _strips.Count; s++)
        {
            var strip = _strips[s];
            if (strip.Count < 2) continue;
            bool isEmpress = strip.ProjType == ProjectileID.EmpressBlade;
            Texture2D tex = strip.IsFinalFractal ? GetRibbonTex(gd)
                : isEmpress ? GetSoftCrossTex(gd)
                : GetWhite(gd);
            EnsureVerts((strip.Count - 1) * 6);

            Vector3 prevP = default, prevSide = default;
            Color prevCol = default;
            float prevU = 0f;
            bool hasPrev = false;
            int vc = 0;

            for (int i = 0; i < strip.Count; i++)
            {
                ref readonly StripVert v = ref _stripVerts[strip.Offset + i];
                Vector3 p = ResolveWorldPos(proj, v.Position, v.OldPosIndex, camRight, Vector3.Up, out _);
                if (hasTilt) p = ApplyTilt(p, tiltPivot, tiltAxis, tiltCos, tiltSin);
                if (hasPrev && isEmpress && Vector3.DistanceSquared(p, prevP) < 0.08f * 0.08f)
                    continue;

                Vector3 tangent;
                if (i + 1 < strip.Count)
                {
                    ref readonly StripVert nextV = ref _stripVerts[strip.Offset + i + 1];
                    Vector3 np = ResolveWorldPos(proj, nextV.Position, nextV.OldPosIndex, camRight, Vector3.Up, out _);
                    if (hasTilt) np = ApplyTilt(np, tiltPivot, tiltAxis, tiltCos, tiltSin);
                    tangent = np - p;
                    if (tangent.LengthSquared() < 1e-5f && hasPrev) tangent = p - prevP;
                }
                else if (hasPrev)
                {
                    tangent = p - prevP;
                }
                else
                {
                    tangent = camRight;
                }

                // Billboard width toward camera so ribbons never vanish edge-on from first-person eye
                Vector3 toEye = eye - p;
                Vector3 sideDir = Vector3.Cross(tangent, toEye);
                if (sideDir.LengthSquared() < 1e-6f) sideDir = hasPrev ? prevSide : camRight;
                else sideDir = Vector3.Normalize(sideDir);
                if (hasPrev)
                {
                    if (Vector3.Dot(sideDir, prevSide) < 0f) sideDir = -sideDir;
                    if (isEmpress)
                    {
                        Vector3 blended = prevSide * 0.35f + sideDir * 0.65f;
                        sideDir = blended.LengthSquared() > 1e-6f ? Vector3.Normalize(blended) : prevSide;
                    }
                }

                float hw = v.HalfWidth / 16f;
                Color col = v.Color;
                if (isEmpress)
                {
                    // Single clean wedge taper (0=hilt -> 1=tail); color alpha comes once from v.Color
                    float taper = MathHelper.Lerp(1.0f, 0.08f, v.Progress);
                    hw = (19f / 16f) * taper;
                    col = v.Color;
                    // Boost slightly to stay bright and translucent over grass without clipping solid
                    col = new Color(
                        (byte)Math.Min(255, (int)(col.R * 1.15f)),
                        (byte)Math.Min(255, (int)(col.G * 1.15f)),
                        (byte)Math.Min(255, (int)(col.B * 1.15f)),
                        (byte)Math.Min(255, (int)(col.A * 0.9f)));
                }
                Vector3 side = sideDir * hw;
                if (NearEyeFade(eye, p, hw * 2f, isGhost: true, out float fade))
                    col = ScaleColor(col, fade);
                else
                    col = Color.Transparent;

                if (hasPrev && Vector3.DistanceSquared(p, prevP) > 1e-5f)
                {
                    var v0 = new VertexPositionColorTexture(prevP - prevSide, prevCol, new Vector2(prevU, 0f));
                    var v1 = new VertexPositionColorTexture(prevP + prevSide, prevCol, new Vector2(prevU, 1f));
                    var v2 = new VertexPositionColorTexture(p + side, col, new Vector2(v.Progress, 1f));
                    var v3 = new VertexPositionColorTexture(p - side, col, new Vector2(v.Progress, 0f));
                    _verts[vc++] = v0;
                    _verts[vc++] = v1;
                    _verts[vc++] = v2;
                    _verts[vc++] = v0;
                    _verts[vc++] = v2;
                    _verts[vc++] = v3;
                }
                prevP = p;
                prevSide = side;
                prevCol = col;
                prevU = v.Progress;
                hasPrev = true;
            }
            FlushBatch(gd, tex, strip.Blend, vc);
        }
    }

    private static void DrawSprites(GraphicsDevice gd, Projectile proj, Vector3 eye, Vector3 camRight, Vector3 camUp)
    {
        if (_sprites.Count == 0) return;

        // Compute camera-plane rotation delta once for free-flying projectiles moving in depth
        float angleDelta = 0f;
        bool flipTravel = false;
        Vector2 vel = proj.velocity;
        float vz = Projectile3D.GetVz(proj);
        bool isPlanarSlash = proj.type is ProjectileID.FinalFractal
            or ProjectileID.TerraBlade2 or ProjectileID.TerraBlade2Shot
            or ProjectileID.NightsEdge or ProjectileID.TrueNightsEdge
            or ProjectileID.Excalibur or ProjectileID.TrueExcalibur
            or ProjectileID.TheHorsemansBlade or ProjectileID.LightsBane;
        bool isMinionLike = proj.minion || Main.projPet[proj.type];
        float planeX = Projectile3D.PlaneSpeed(proj);
        if (!isPlanarSlash && !isMinionLike && (MathF.Abs(vz) > 0.05f) && (vel != Vector2.Zero || vz != 0f))
        {
            float across = vel.X * camRight.X + vz * camRight.Z;
            if (across * across + vel.Y * vel.Y >= 0.04f * (vel.LengthSquared() + vz * vz))
            {
                angleDelta = MathF.Atan2(vel.Y, across) - MathF.Atan2(vel.Y, planeX);
            }
        }
        else if (isMinionLike && MathF.Abs(vz) > 0.05f && !Projectile3D.IsDragon(proj))
        {
            float across = vel.X * camRight.X + vz * camRight.Z;
            flipTravel = across * planeX < 0f;
            // Those that point where they fly also point there as this camera sees it.
            float drawn = flipTravel ? -planeX : planeX;
            float off = MathF.IEEERemainder(proj.rotation - MathF.Atan2(vel.Y, planeX), MathHelper.PiOver2);
            if (MathF.Abs(off) < 0.02f && planeX * planeX + vel.Y * vel.Y > 1f
                && across * across + vel.Y * vel.Y >= 0.04f * (vel.LengthSquared() + vz * vz))
                angleDelta = MathF.Atan2(vel.Y, across) - MathF.Atan2(vel.Y, drawn);
        }

        // Batch consecutive sprites sharing the same Texture + BlendKind
        Texture2D batchTex = null;
        BlendKind batchBlend = BlendKind.Alpha;
        int vc = 0;

        bool isYoyo = proj.aiStyle == ProjAIStyleID.Yoyo || proj.bobber;
        bool isFlail = proj.aiStyle == ProjAIStyleID.Flail;
        bool isWhip = proj.aiStyle == ProjAIStyleID.Whip || ProjectileID.Sets.IsAWhip[proj.type];
        bool isSpear = proj.aiStyle is ProjAIStyleID.Spear or ProjAIStyleID.ShortSword;
        bool isAttachProj = _lastSwungAttach && (isYoyo || isFlail || isWhip || isSpear);
        bool hasTilt = TryGetPlaneTilt(proj, out var tiltPivot, out var tiltAxis, out float tiltCos, out float tiltSin);
        Texture2D fishingTex = TextureAssets.FishingLine?.IsLoaded == true ? TextureAssets.FishingLine.Value : null;
        Texture2D projTex = (uint)proj.type < (uint)TextureAssets.Projectile.Length && TextureAssets.Projectile[proj.type]?.IsLoaded == true
            ? TextureAssets.Projectile[proj.type].Value : null;
        bool drewContinuousYoyoString = false;

        Vector3 attachOwner3D = default;
        Vector3 projCenter3D = new(proj.Center.X / 16f, -proj.Center.Y / 16f, Projectile3D.GetZ(proj));
        bool isFpAttach = false;
        Vector3 camFwd = Vector3.Normalize(Vector3.Cross(camUp, camRight));
        Vector3 mcWorld = default;
        if (isAttachProj)
        {
            mcWorld = new(_lastAttachOriginX / 16f, -Main.player[proj.owner].MountedCenter.Y / 16f, _lastAttachPlayerZ);
            isFpAttach = Vector3.DistanceSquared(eye, mcWorld) < 6.25f;
            attachOwner3D = isFpAttach ? eye + camFwd * 0.62f + camRight * 0.28f - camUp * 0.26f : mcWorld;
        }

        // Precompute whip curve anchors so each segment aligns to its real local tangent
        Vector3[] whipAnchors = null;
        if (isAttachProj && isWhip)
        {
            if (_whipAnchors.Length < _sprites.Count) Array.Resize(ref _whipAnchors, Math.Max(_sprites.Count, _whipAnchors.Length * 2));
            whipAnchors = _whipAnchors;
            float mcY = Main.player[proj.owner].MountedCenter.Y;
            float maxAlongPx = 1f;
            for (int k = 0; k < _sprites.Count; k++)
                maxAlongPx = MathF.Max(maxAlongPx, MathF.Abs(_sprites[k].Position.X - _lastAttachOriginX));
            float spanTiles = MathF.Max(1.5f, Vector3.Distance(mcWorld, projCenter3D));
            Vector3 lashTarget = eye + camFwd * MathF.Min(spanTiles * 0.75f + 2.5f, 7.2f) + camRight * 0.15f - camUp * 0.05f;
            Vector3 lashFwd = lashTarget - attachOwner3D;
            lashFwd = lashFwd.LengthSquared() > 1e-4f ? Vector3.Normalize(lashFwd) : camFwd;
            Vector3 lashRight = Vector3.Normalize(-camRight * 0.92f + camUp * 0.39f);
            Vector3 lashUp = Vector3.Normalize(camUp * 0.92f + camRight * 0.39f);
            float whipReach = MathF.Max(3.2f, MathF.Min(spanTiles * 0.72f + 1.8f, 6.4f));
            for (int k = 0; k < _sprites.Count; k++)
            {
                Vector2 wp = _sprites[k].Position;
                if (isFpAttach)
                {
                    float alongNorm = (wp.X - _lastAttachOriginX) / maxAlongPx;
                    float liftTiles = -(wp.Y - mcY) / 16f;
                    // Place whip in a compact sweeping side-to-front arc so the full S-curve and tip stay visible
                    float arch = MathF.Sin(Math.Clamp(alongNorm, 0f, 1f) * MathF.PI) * 1.15f;
                    whipAnchors[k] = attachOwner3D
                        + lashFwd * (alongNorm * whipReach)
                        + lashRight * (arch + MathF.Abs(liftTiles) * 0.25f)
                        + lashUp * (liftTiles * 0.55f);
                }
                else
                {
                    float alongTiles = (wp.X - _lastAttachOriginX) / 16f;
                    float wx = _lastAttachOriginX / 16f + alongTiles * _lastAttachHx;
                    float wz = _lastAttachPlayerZ + alongTiles * _lastAttachHz;
                    whipAnchors[k] = new Vector3(wx, -wp.Y / 16f, wz);
                }
            }
        }

        bool isSwing = proj.aiStyle == 190, isSlash = isSwing || proj.aiStyle == 191;
        Vector3 slashAlong = default, slashSide = default, slashCentre = projCenter3D;
        float slashTurn = 0f;
        if (isSlash)
        {
            bool own = isSwing && Vector3.DistanceSquared(eye, projCenter3D) < 6.25f;
            SlashPlane(proj, isSwing, own, out slashAlong, out slashSide, out slashTurn);
            if (own)
            {
                slashCentre = eye + slashAlong * 1.5f - Vector3.Up * 1.6f; // below the eyes, or it smears past them
                gd.DepthStencilState = DepthStencilState.None; // the ground beside the feet would cut it, as it never does in 2D
            }
        }

        for (int i = 0; i < _sprites.Count; i++)
        {
            CapturedSprite sp = _sprites[i];
            if (sp.Texture == null || sp.Texture.IsDisposed) continue;

            // Rigid 3D lance for spears / shortswords: solid and thrusting from hand toward crosshair
            if (isAttachProj && isSpear)
            {
                if (sp.Texture == projTex)
                {
                    if (vc > 0) { FlushBatch(gd, batchTex, batchBlend, vc); vc = 0; }
                    int stw = sp.Texture.Width, sth = sp.Texture.Height;
                    Rectangle ssrc = sp.HasSource ? sp.Source : new Rectangle(0, 0, stw, sth);
                    float sdw = sp.DestSize.X > 0f ? sp.DestSize.X : ssrc.Width * sp.Scale.X;
                    float sdh = sp.DestSize.Y > 0f ? sp.DestSize.Y : ssrc.Height * sp.Scale.Y;
                    float diagLen = MathF.Sqrt(sdw * sdw + sdh * sdh) / 16f;
                    float distWorld = MathF.Max(1.8f, Vector3.Distance(mcWorld, projCenter3D));
                    Vector3 aimWorld = projCenter3D - mcWorld;
                    aimWorld = aimWorld.LengthSquared() > 1e-4f ? Vector3.Normalize(aimWorld) : camFwd;
                    Vector3 hand = isFpAttach ? eye + camFwd * 1.45f + camRight * 0.48f - camUp * 0.34f : mcWorld;
                    Vector3 tip3D, shaftDir;
                    if (isFpAttach)
                    {
                        float thrustDist = Math.Clamp(distWorld * 1.15f + 2.8f, 5.2f, 9.8f);
                        tip3D = eye + camFwd * thrustDist;
                        shaftDir = Vector3.Normalize(tip3D - hand);
                    }
                    else
                    {
                        shaftDir = aimWorld;
                        tip3D = projCenter3D;
                    }
                    float maxLen = isFpAttach ? MathF.Min(diagLen, Vector3.Distance(hand, tip3D)) : diagLen;
                    Vector3 butt3D = tip3D - shaftDir * maxLen;
                    Vector3 mid3D = (tip3D + butt3D) * 0.5f;
                    Vector3 sideDir = Vector3.Cross(shaftDir, eye - mid3D);
                    if (sideDir.LengthSquared() < 1e-6f) sideDir = camRight;
                    else sideDir = Vector3.Normalize(sideDir);
                    float halfPerp = isFpAttach ? maxLen * 0.38f : maxLen * 0.5f;

                    float su0 = ssrc.Left / (float)stw, su1 = ssrc.Right / (float)stw;
                    float sv0 = ssrc.Top / (float)sth, sv1 = ssrc.Bottom / (float)sth;
                    // Vanilla spear art places the tip at unflipped (0,0) and butt at (W,H)
                    Color sc = sp.Color;
                    if (sc.A < 255 && sc.A > 0) sc.A = 255;
                    var pTip = new VertexPositionColorTexture(tip3D, sc, new Vector2(su0, sv0));
                    var pButt = new VertexPositionColorTexture(butt3D, sc, new Vector2(su1, sv1));
                    var pSideA = new VertexPositionColorTexture(mid3D + sideDir * halfPerp, sc, new Vector2(su1, sv0));
                    var pSideB = new VertexPositionColorTexture(mid3D - sideDir * halfPerp, sc, new Vector2(su0, sv1));
                    EnsureVerts(6);
                    _verts[0] = pTip; _verts[1] = pSideA; _verts[2] = pButt;
                    _verts[3] = pTip; _verts[4] = pButt; _verts[5] = pSideB;
                    var prevSamp = gd.SamplerStates[0];
                    if (isFpAttach) gd.SamplerStates[0] = SamplerState.LinearClamp;
                    FlushBatch(gd, sp.Texture, BlendKind.Alpha, 6);
                    gd.SamplerStates[0] = prevSamp;
                    batchTex = null;
                    continue;
                }
                else
                {
                    // Skip giant camera-filling Extra[98] gleams on the player's own spear shaft in first person
                    if (isFpAttach) continue;
                }
            }

            // Continuous thin yoyo string from hand to yoyo (never a ladder of disconnected slabs)
            if (isYoyo && isAttachProj && sp.Texture == fishingTex)
            {
                if (drewContinuousYoyoString) continue;
                drewContinuousYoyoString = true;
                if (vc > 0) { FlushBatch(gd, batchTex, batchBlend, vc); vc = 0; }
                Vector3 seg = projCenter3D - attachOwner3D;
                if (seg.LengthSquared() > 0.04f)
                {
                    Vector3 sideDir = Vector3.Cross(seg, eye - (attachOwner3D + projCenter3D) * 0.5f);
                    if (sideDir.LengthSquared() < 1e-6f) sideDir = camRight;
                    else sideDir = Vector3.Normalize(sideDir);
                    Vector3 sOff = sideDir * 0.018f;
                    Color sc = sp.Color;
                    var y0 = new VertexPositionColorTexture(attachOwner3D - sOff, sc, new Vector2(0f, 0f));
                    var y1 = new VertexPositionColorTexture(attachOwner3D + sOff, sc, new Vector2(1f, 0f));
                    var y2 = new VertexPositionColorTexture(projCenter3D + sOff, sc, new Vector2(1f, 1f));
                    var y3 = new VertexPositionColorTexture(projCenter3D - sOff, sc, new Vector2(0f, 1f));
                    EnsureVerts(6);
                    _verts[0] = y0; _verts[1] = y1; _verts[2] = y2;
                    _verts[3] = y0; _verts[4] = y2; _verts[5] = y3;
                    FlushBatch(gd, sp.Texture, BlendKind.Alpha, 6);
                }
                batchTex = null;
                continue;
            }

            if (vc > 0 && (sp.Texture != batchTex || sp.Blend != batchBlend))
            {
                FlushBatch(gd, batchTex, batchBlend, vc);
                vc = 0;
            }
            batchTex = sp.Texture;
            batchBlend = sp.Blend;

            int tw = sp.Texture.Width, th = sp.Texture.Height;
            Rectangle src = sp.HasSource ? sp.Source : new Rectangle(0, 0, tw, th);
            if (src.Width <= 0 || src.Height <= 0) continue;

            float drawW = sp.DestSize.X > 0f ? sp.DestSize.X : src.Width * sp.Scale.X;
            float drawH = sp.DestSize.Y > 0f ? sp.DestSize.Y : src.Height * sp.Scale.Y;
            if (MathF.Abs(drawW) < 0.01f || MathF.Abs(drawH) < 0.01f) continue;

            Vector3 anchor = ResolveWorldPos(proj, sp.Position, -1, camRight, camUp, out _);
            if (hasTilt) anchor = ApplyTilt(anchor, tiltPivot, tiltAxis, tiltCos, tiltSin);
            bool isGhost = (sp.Color.A < 190 && sp.Texture != fishingTex && !isAttachProj)
                || (proj.type == ProjectileID.EmpressBlade && i < _sprites.Count - 2)
                || (proj.type == ProjectileID.FinalFractal && (sp.Scale.X > proj.scale * 1.1f || sp.Color.A < 220));
            bool isFlailLink = isAttachProj && isFlail && sp.Texture != TextureAssets.Projectile[proj.type]?.Value;
            if (isFlailLink)
            {
                // Keep flail chain running smoothly from first-person hand straight to the flail head
                float along = Math.Clamp((sp.Position.X - _lastAttachOriginX) / MathF.Max(1f, Vector2.Distance(new(_lastAttachOriginX, Main.player[proj.owner].MountedCenter.Y), new(_lastAttachOriginX + MathF.Sqrt(MathF.Pow(proj.Center.X - _lastAttachOriginX, 2f) + MathF.Pow((Projectile3D.GetZ(proj) - _lastAttachPlayerZ) * 16f, 2f)), proj.Center.Y))), 0f, 1f);
                anchor = Vector3.Lerp(attachOwner3D, projCenter3D, along);
                if (Vector3.DistanceSquared(eye, anchor) < 1.0f * 1.0f) continue;
            }
            else if (isAttachProj && isWhip && whipAnchors != null)
            {
                anchor = whipAnchors[i];
                if (isFpAttach && Vector3.DistanceSquared(eye, anchor) < 0.45f * 0.45f) continue;
            }

            // The rim's sparkles lie along the blade; only the upright star at its tip faces the camera.
            bool star = isSlash && sp.Texture != projTex && (sp.Rotation == 0f || sp.Rotation == MathHelper.PiOver2), inSlash = isSlash && !star;
            if (isSlash)
            {
                Vector2 off = (sp.Position - proj.Center).RotatedBy(slashTurn) / 16f;
                anchor = slashCentre + slashAlong * off.X - slashSide * off.Y;
            }

            float fade = 1f;
            float meleeArcScale = 1f;
            if (isSwing)
                meleeArcScale = star ? 0.5f : 1f;
            else if (proj.type == ProjectileID.LightsBane)
            {
                // Keep the player's own swing arc visible at comfortable distance in front of the eye.
                Vector3 toA = anchor - eye;
                float dA = toA.Length();
                float maxH = MathF.Max(MathF.Abs(drawW), MathF.Abs(drawH)) / 16f;
                if (dA < 4.5f)
                {
                    Vector3 fwd = Vector3.Normalize(Vector3.Cross(camUp, camRight));
                    Vector3 aimAnchor = eye + fwd * 4.5f;
                    anchor = Vector3.Lerp(aimAnchor, anchor, Math.Clamp((dA - 1.5f) / 3.0f, 0f, 1f));
                    dA = Vector3.Distance(eye, anchor);
                }
                float cap = dA * 0.72f;
                if (maxH > cap && maxH > 0.01f)
                    meleeArcScale = cap / maxH;
            }
            else if (!(isAttachProj && (isFlail || isWhip)))
            {
                if (!NearEyeFade(eye, anchor, MathF.Max(MathF.Abs(drawW), MathF.Abs(drawH)) / 16f, isGhost, out fade))
                    continue;
            }

            float u0 = src.Left / (float)tw;
            float u1 = src.Right / (float)tw;
            float v0 = src.Top / (float)th;
            float v1 = src.Bottom / (float)th;

            SpriteEffects fx = sp.Effects;
            if (flipTravel) fx ^= SpriteEffects.FlipHorizontally;
            bool flipH = (fx & SpriteEffects.FlipHorizontally) != 0;
            bool flipV = (fx & SpriteEffects.FlipVertically) != 0;
            if (flipH) (u0, u1) = (u1, u0);
            if (flipV) (v0, v1) = (v1, v0);

            // Origin in local quad px relative to top-left corner
            float ox = sp.Origin.X * (drawW / src.Width);
            float oy = sp.Origin.Y * (drawH / src.Height);
            if (flipH) ox = drawW - ox;
            if (flipV) oy = drawH - oy;

            float xMin = -ox / 16f * meleeArcScale;
            float xMax = (drawW - ox) / 16f * meleeArcScale;
            float yTop = oy / 16f * meleeArcScale;         // +camUp in 3D corresponds to -Y in 2D
            float yBot = (oy - drawH) / 16f * meleeArcScale;
            if (isFlailLink)
            {
                // Clamp flail link width angularly near the eye so links never turn into zebra slabs.
                float dist = Vector3.Distance(eye, anchor);
                float maxHalfW = MathF.Max(0.06f, dist * 0.042f);
                float curMax = MathF.Max(MathF.Abs(xMin), MathF.Abs(xMax));
                if (curMax > maxHalfW)
                {
                    float s = maxHalfW / curMax;
                    xMin *= s; xMax *= s;
                }
            }
            else if (isAttachProj && isWhip && whipAnchors != null)
            {
                // Keep whip segments thin and continuously bridged across skipped even-only segments.
                float dist = Vector3.Distance(eye, anchor);
                bool isTip = i >= _sprites.Count - 2;
                float maxHalfW = isTip ? MathF.Max(0.14f, dist * 0.052f) : MathF.Max(0.055f, dist * 0.025f);
                float curMax = MathF.Max(MathF.Abs(xMin), MathF.Abs(xMax));
                if (curMax > maxHalfW && curMax > 0.001f)
                {
                    float s = maxHalfW / curMax;
                    xMin *= s; xMax *= s;
                }
                else if (!isTip && curMax < maxHalfW * 0.7f && curMax > 0.001f)
                {
                    float s = maxHalfW * 0.7f / curMax;
                    xMin *= s; xMax *= s;
                }
                if (!isTip && isFpAttach)
                {
                    float segLen = 0.22f;
                    for (int n = i + 1; n < _sprites.Count; n++)
                    {
                        float dSq = Vector3.DistanceSquared(whipAnchors[n], anchor);
                        if (dSq > 0.002f) { segLen = MathF.Min(0.85f, MathF.Sqrt(dSq)); break; }
                    }
                    float h = MathF.Max(0.14f, segLen * 0.78f);
                    yTop = h; yBot = -h;
                }
                else
                {
                    float maxHalfH = isTip ? MathF.Max(0.18f, dist * 0.068f) : MathF.Max(0.14f, dist * 0.048f);
                    float curMaxH = MathF.Max(MathF.Abs(yTop), MathF.Abs(yBot));
                    if (curMaxH > maxHalfH && curMaxH > 0.001f)
                    {
                        float s = maxHalfH / curMaxH;
                        yTop *= s; yBot *= s;
                    }
                }
            }

            // Keep swung attachment segments (chains, whips) aligned along the 3D vector to the projectile
            float angle = (flipTravel ? -sp.Rotation : sp.Rotation) + (isPlanarSlash || _lastSwungAttach ? 0f : angleDelta);
            (float sin, float cos) = MathF.SinCos(angle);
            Vector3 ax = camRight * cos - camUp * sin;
            Vector3 ay = camRight * sin + camUp * cos;
            if (inSlash)
            {
                (sin, cos) = MathF.SinCos(sp.Rotation + slashTurn);
                ax = slashAlong * cos - slashSide * sin;
                ay = slashAlong * sin + slashSide * cos;
            }
            else if (isAttachProj && isWhip && whipAnchors != null)
            {
                Vector3 segDir = Vector3.Zero;
                for (int n = i + 1; n < _sprites.Count; n++)
                    if (Vector3.DistanceSquared(whipAnchors[n], anchor) > 0.002f) { segDir = whipAnchors[n] - anchor; break; }
                if (segDir.LengthSquared() <= 0.002f)
                    for (int pIdx = i - 1; pIdx >= 0; pIdx--)
                        if (Vector3.DistanceSquared(anchor, whipAnchors[pIdx]) > 0.002f) { segDir = anchor - whipAnchors[pIdx]; break; }
                if (segDir.LengthSquared() > 1e-5f)
                {
                    segDir = Vector3.Normalize(segDir);
                    Vector3 side = Vector3.Cross(segDir, eye - anchor);
                    if (side.LengthSquared() < 1e-6f) side = camRight;
                    else side = Vector3.Normalize(side);
                    ax = side;
                    ay = segDir;
                }
            }
            else if (isAttachProj && isFlail && sp.Texture != projTex)
            {
                Vector3 segDir = projCenter3D - attachOwner3D;
                if (segDir.LengthSquared() > 0.01f)
                {
                    segDir = Vector3.Normalize(segDir);
                    Vector3 side = Vector3.Cross(segDir, eye - anchor);
                    if (side.LengthSquared() < 1e-6f) side = camRight;
                    else side = Vector3.Normalize(side);
                    ax = side;
                    ay = segDir; // +segDir runs from hand -> projectile (never reversed!)
                }
            }
            else if (proj.type == ProjectileID.EmpressBlade)
            {
                // When Terraprisma flies nearly straight along the eye ray, point it along camera-up/travel instead of sideways
                float across = vel.X * camRight.X + vz * camRight.Z;
                if (across * across + vel.Y * vel.Y < 0.08f * (vel.LengthSquared() + vz * vz) && vz < 0f)
                {
                    ax = camRight;
                    ay = camUp;
                    // Rotate sword art (which points right at rot=0) to point up/forward into depth
                    float r = -MathHelper.PiOver2;
                    (float rs, float rc) = MathF.SinCos(r);
                    ax = camRight * rc - camUp * rs;
                    ay = camRight * rs + camUp * rc;
                }
            }

            Vector3 tl = anchor + ax * xMin + ay * yTop;
            Vector3 tr = anchor + ax * xMax + ay * yTop;
            Vector3 br = anchor + ax * xMax + ay * yBot;
            Vector3 bl = anchor + ax * xMin + ay * yBot;

            Color c = ScaleColor(sp.Color, fade);
            EnsureVerts(vc + 6);
            var q0 = new VertexPositionColorTexture(tl, c, new Vector2(u0, v0));
            var q1 = new VertexPositionColorTexture(tr, c, new Vector2(u1, v0));
            var q2 = new VertexPositionColorTexture(br, c, new Vector2(u1, v1));
            var q3 = new VertexPositionColorTexture(bl, c, new Vector2(u0, v1));
            _verts[vc++] = q0;
            _verts[vc++] = q1;
            _verts[vc++] = q2;
            _verts[vc++] = q0;
            _verts[vc++] = q2;
            _verts[vc++] = q3;
        }

        if (vc > 0)
            FlushBatch(gd, batchTex, batchBlend, vc);
    }
}

public class VanillaDraw3DSystem : ModSystem
{
    public override void Load() => VanillaDraw3D.InstallHooks();
    public override void Unload() => VanillaDraw3D.Dispose();
}
