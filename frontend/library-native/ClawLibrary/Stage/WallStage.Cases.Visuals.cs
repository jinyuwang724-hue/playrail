// 卡盒版游戏库的零件：卡盒（封面 + 卡盒质感）、散放的卡带、文字面、主色和焦点。
//
// 卡盒质感移植自 "Finally 3D Game Cases"（https://github.com/otisabiburada/finally-3d-game-cases-plugin，src/engine.ts）
// 的封面绘制：顶部主色条、112° 斜向光泽、书脊折痕、左缘阴影、三层内描边。
//
// BSD 3-Clause License
//
// Copyright (c) 2026, SANSO
// All rights reserved.
//
// Redistribution and use in source and binary forms, with or without
// modification, are permitted provided that the following conditions are met:
//
// 1. Redistributions of source code must retain the above copyright notice, this
//    list of conditions and the following disclaimer.
//
// 2. Redistributions in binary form must reproduce the above copyright notice,
//    this list of conditions and the following disclaimer in the documentation
//    and/or other materials provided with the distribution.
//
// 3. Neither the name of the copyright holder nor the names of its
//    contributors may be used to endorse or promote products derived from
//    this software without specific prior written permission.
//
// THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
// AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
// IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
// DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
// FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
// DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
// SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
// CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
// OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
// OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
using System.Numerics;
using System.Text.Json;
using ClawLibrary.Data;
using ClawLibrary.Engine;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Colors = Microsoft.UI.Colors;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    /// <summary>一个卡盒：外层定位（Offset / Size 动画），里面是投影、主色光晕、圆角裁切的封面层和焦点描边。</summary>
    private sealed class CsCase
    {
        public required ContainerVisual Root;
        public required SpriteVisual Shadow, Glow, Art, Shine, Dim;
        public required ShapeVisual Ring;
        public LoadedImageSurface? Surface;
        public LibraryItem? Item;   // null = 行尾的「全部 N」
        public int Index;
        public bool Selected;
        public Vector3 Offset;
        public Vector2 Size;
        public SpriteVisual? Label;   // 展架：分组标签
        public SpriteVisual? Caption;   // 网格：标题和上次游玩
        /// <summary>单行：正在玩的卡左下角的「正在播放」三根跳动的小竖条。</summary>
        public ContainerVisual? Playing;
        /// <summary>12-16 单行：没装的游戏左上角的下载小胶囊。</summary>
        public SpriteVisual? NotInstalled;
        /// <summary>「大图」横卡：盖在横版封面上的竖封面（展开 / 收回途中交叉淡化用）。</summary>
        public SpriteVisual? Alt;
        public LoadedImageSurface? AltSurface;
    }

    /// <summary>散放的卡带（分类页「最近」）。</summary>
    private CompositionSurfaceBrush? _csOverlay, _csAllFace;
    private CompositionNineGridBrush? _csSoft;
    private CompositionBrush? _csShadowBrush;
    private CompositionLinearGradientBrush? _csShineBrush;
    private int _csAllCount = -1;
    private readonly Dictionary<string, (CompositionColorBrush A, CompositionColorBrush B, CompositionMaskBrush Glow)> _csTints = new();
    private readonly Dictionary<string, (Color C, double Fx)> _csLook = new();
    private readonly HashSet<string> _csLookPending = new();

    private const float CsRadius = 6, CsSoftPad = 70;

    // ---------------- 共用的面 ----------------

    private CompositionDrawingSurface CsDraw(float w, float h, Action<CanvasDrawingSession> paint) => CcDraw(w, h, CsRaster, paint);

    private SpriteVisual CsSprite(float w, float h, Action<CanvasDrawingSession> paint)
    {
        var s = G.Sprite(G.C.CreateSurfaceBrush(), relative: false);
        s.Size = new Vector2(w, h);
        CcSet(s, CsDraw(w, h, paint));
        return s;
    }

    private void CsRepaint(SpriteVisual s, float w, float h, Action<CanvasDrawingSession> paint)
    {
        s.Size = new Vector2(w, h);
        CcSet(s, CsDraw(w, h, paint));
    }

    /// <summary>CSS linear-gradient 的角度换成 Win2D 画刷的起止点（盒子 w×h）。</summary>
    private static CanvasLinearGradientBrush CssGradient(ICanvasResourceCreator rc, double deg, float x, float y, float w, float h, params (float At, Color C)[] stops)
    {
        double a = deg * Math.PI / 180, dx = Math.Sin(a), dy = -Math.Cos(a);
        double len = Math.Abs(w * dx) + Math.Abs(h * dy);
        var c = new Vector2(x + w / 2, y + h / 2);
        var half = new Vector2((float)(dx * len / 2), (float)(dy * len / 2));
        var b = new CanvasLinearGradientBrush(rc, stops.Select(s => new CanvasGradientStop { Position = s.At, Color = s.C }).ToArray())
        { StartPoint = c - half, EndPoint = c + half };
        return b;
    }

    private void CsEnsureShared()
    {
        if (_csOverlay != null) return;
        // 卡盒质感（Finally 3D Game Cases 的 .case::after）：按 400×600 画一张，所有卡盒拉伸共用
        const float W = 400, H = 600;
        _csOverlay = G.C.CreateSurfaceBrush(CcDraw(W, H, 1.5f, ds =>
        {
            float band = H * 0.046f;
            ds.FillRectangle(0, band, W, 1.5f, Gfx.Rgba(0, 0, 0, 0.35));
            using (var gloss = CssGradient(ds, 112, 0, 0, W, H, (0, Gfx.Rgba(255, 255, 255, 0.32)), (0.15f, Gfx.Rgba(255, 255, 255, 0.08)), (0.32f, Gfx.Rgba(255, 255, 255, 0)),
                (0.60f, Gfx.Rgba(255, 255, 255, 0)), (0.72f, Gfx.Rgba(255, 255, 255, 0.10)), (0.735f, Gfx.Rgba(255, 255, 255, 0))))
                ds.FillRectangle(0, 0, W, H, gloss);
            using (var spine = CssGradient(ds, 90, 0, 0, W, H, (0.032f, Gfx.Rgba(255, 255, 255, 0)), (0.0321f, Gfx.Rgba(255, 255, 255, 0.30)), (0.039f, Gfx.Rgba(255, 255, 255, 0.30)),
                (0.0391f, Gfx.Rgba(0, 0, 0, 0.28)), (0.05f, Gfx.Rgba(0, 0, 0, 0.28)), (0.0501f, Gfx.Rgba(255, 255, 255, 0.05)), (0.09f, Gfx.Rgba(255, 255, 255, 0))))
                ds.FillRectangle(0, 0, W, H, spine);
            using (var edge = CssGradient(ds, 90, 0, 0, W, H, (0, Gfx.Rgba(0, 0, 0, 0.42)), (0.015f, Gfx.Rgba(255, 255, 255, 0.20)), (0.032f, Gfx.Rgba(0, 0, 0, 0.16)), (0.075f, Gfx.Rgba(0, 0, 0, 0))))
                ds.FillRectangle(0, 0, W, H, edge);
            // inset 0 0 0 1px 白 .22、3px 黑 .18、4px 白 .08（后写的在下面）
            ds.DrawRoundedRectangle(3.5f, 3.5f, W - 7, H - 7, CsRadius, CsRadius, Gfx.Rgba(255, 255, 255, 0.08), 1);
            ds.DrawRoundedRectangle(2, 2, W - 4, H - 4, CsRadius, CsRadius, Gfx.Rgba(0, 0, 0, 0.18), 2);
            ds.DrawRoundedRectangle(0.5f, 0.5f, W - 1, H - 1, CsRadius, CsRadius, Gfx.Rgba(255, 255, 255, 0.22), 1);
        }));
        _csOverlay.Stretch = CompositionStretch.Fill;

        // 柔光：一块模糊的圆角方块，九宫格拉到任意大小；投影（黑）和主色光晕（遮罩上色）共用
        float S = CsSoftPad * 2 + 40;
        var soft = G.C.CreateSurfaceBrush(CcDraw(S, S, 1, ds =>
        {
            using var cl = new CanvasCommandList(ds);
            using (var c = cl.CreateDrawingSession()) c.FillRoundedRectangle(CsSoftPad, CsSoftPad, 40, 40, 8, 8, Colors.White);
            using var blur = new GaussianBlurEffect { Source = cl, BlurAmount = 22, BorderMode = EffectBorderMode.Soft };
            ds.DrawImage(blur);
        }));
        _csSoft = G.C.CreateNineGridBrush();
        _csSoft.Source = soft;
        _csSoft.SetInsets(CsSoftPad + 18);
        var shadow = G.C.CreateMaskBrush();
        shadow.Source = G.Solid(Colors.Black);
        shadow.Mask = _csSoft;
        _csShadowBrush = shadow;

        _csShineBrush = G.LinearGradient(114, 2.6, 1, (0.40, Gfx.Rgba(255, 255, 255, 0)), (0.5, Gfx.Rgba(255, 255, 255, 0.42)), (0.60, Gfx.Rgba(255, 255, 255, 0)));   // 斜向光带，和控制中心焦点卡同一个角度
    }


    // ---------------- 主色和焦点 ----------------

    /// <summary>主色（规格里的 a）和横幅图焦点。封面缓存里有就用；没有先用种子色，后台从封面算出来写进 cases.json。</summary>
    private (Color C, double Fx) CsLookOf(LibraryItem g)
    {
        if (_csLook.TryGetValue(g.Id, out var l)) return l;
        var art = g.Art;
        if (art != null && File.Exists(Path.Combine(art.Dir, "cases.json")))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(art.Dir, "cases.json")));
                var r = doc.RootElement;
                if (r.TryGetProperty("v", out var v) && v.GetInt32() == CsLookVersion)
                {
                    var hit = (Gfx.Hex(r.GetProperty("c").GetString(), CsFallback(g)), r.GetProperty("fx").GetDouble());
                    _csLook[g.Id] = hit;
                    return hit;
                }
            }
            catch (Exception ex) { Log.Warn($"cases.json {g.Id}: {ex.Message}"); }
        }
        var guess = (CsFallback(g), 0.5);
        if (art != null && _csLookPending.Add(g.Id)) _ = CsComputeLookAsync(g, art);
        return guess;
    }

    private const int CsLookVersion = 1;

    private static Color CsFallback(LibraryItem g)
    {
        var seed = Gfx.Hex(g.SeedColor ?? g.Art?.C, Gfx.Hsl(g.Hue, 41, 42));
        return CsNormalize(seed);
    }

    /// <summary>原型里的主色都是同一明度和饱和度（hsl(h, 41%, 42%)）：只保留色相，换哪张封面都一样稳。</summary>
    private static Color CsNormalize(Color c)
    {
        double r = c.R / 255.0, gg = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(gg, b)), min = Math.Min(r, Math.Min(gg, b)), d = max - min;
        double h = d < 1e-6 ? 215 : max == r ? 60 * (((gg - b) / d) % 6) : max == gg ? 60 * ((b - r) / d + 2) : 60 * ((r - gg) / d + 4);
        return Gfx.Hsl(h, 41, 42);
    }

    private async Task CsComputeLookAsync(LibraryItem g, ArtKit art)
    {
        string? hero = art.Has('h') ? art.File('h') : null, cover = art.Has('p') ? art.File('p') : art.Has('v') ? art.File('v') : null;
        if (hero == null && cover == null) return;
        try
        {
            var dev = G.Device;
            var result = await Task.Run(async () =>
            {
                Color main = CsFallback(g);
                double fx = 0.5;
                if ((cover ?? hero) is { } cp) using (var bmp = await CanvasBitmap.LoadAsync(dev, cp, 96)) main = DominantHue(dev, bmp);
                if (hero != null) using (var bmp = await CanvasBitmap.LoadAsync(dev, hero, 96)) fx = FocalX(dev, bmp);
                return (main, fx);
            });
            _csLook[g.Id] = result;
            try
            {
                File.WriteAllText(Path.Combine(art.Dir, "cases.json"),
                    $"{{\"v\":{CsLookVersion},\"c\":\"#{result.main.R:x2}{result.main.G:x2}{result.main.B:x2}\",\"fx\":{result.fx.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}}}");
            }
            catch (Exception ex) { Log.Warn($"cases.json write {g.Id}: {ex.Message}"); }
            _dq.TryEnqueue(() => CsLookChanged(g));
        }
        catch (Exception ex) { Log.Warn($"cases look {g.Id}: {ex.Message}"); }
    }

    private static Color[] Shrink(CanvasDevice dev, CanvasBitmap bmp, int w, int h)
    {
        using var rt = new CanvasRenderTarget(dev, w, h, 96);
        using (var ds = rt.CreateDrawingSession()) ds.DrawImage(bmp, new Windows.Foundation.Rect(0, 0, w, h), bmp.Bounds, 1, CanvasImageInterpolation.Linear);
        return rt.GetPixelColors();
    }

    /// <summary>主色：按饱和度 × 亮度加权的色相圆周平均（灰白黑不算）。</summary>
    private static Color DominantHue(CanvasDevice dev, CanvasBitmap bmp)
    {
        var px = Shrink(dev, bmp, 32, 48);
        double sx = 0, sy = 0;
        foreach (var c in px)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
            if (d < 0.08 || max < 0.15) continue;
            double h = max == r ? 60 * (((g - b) / d) % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
            double wgt = d * max;
            sx += Math.Cos(h * Math.PI / 180) * wgt; sy += Math.Sin(h * Math.PI / 180) * wgt;
        }
        double hue = Math.Abs(sx) + Math.Abs(sy) < 1e-6 ? 215 : Math.Atan2(sy, sx) * 180 / Math.PI;
        return Gfx.Hsl(hue, 41, 42);
    }

    /// <summary>横幅图焦点：每列的细节（相邻像素差）× 饱和度，取加权重心，夹在 0.15–0.85。</summary>
    private static double FocalX(CanvasDevice dev, CanvasBitmap bmp)
    {
        const int W = 64, H = 24;
        var px = Shrink(dev, bmp, W, H);
        var col = new double[W];
        for (int y = 0; y < H; y++)
            for (int x = 1; x < W - 1; x++)
            {
                var c = px[y * W + x]; var l = px[y * W + x - 1]; var r = px[y * W + x + 1];
                double detail = (Math.Abs(r.R - l.R) + Math.Abs(r.G - l.G) + Math.Abs(r.B - l.B)) / 765.0;
                double max = Math.Max(c.R, Math.Max(c.G, c.B)) / 255.0, min = Math.Min(c.R, Math.Min(c.G, c.B)) / 255.0;
                col[x] += detail * (0.35 + (max - min));
            }
        double sum = 0, acc = 0;
        for (int x = 0; x < W; x++) { double v = col[x] * col[x]; sum += v; acc += v * (x + 0.5) / W; }
        return sum <= 0 ? 0.5 : Math.Clamp(acc / sum, 0.15, 0.85);
    }

    private (CompositionColorBrush A, CompositionColorBrush B, CompositionMaskBrush Glow) CsTint(LibraryItem? g)
    {
        string key = g?.Id ?? "";
        if (_csTints.TryGetValue(key, out var t)) return t;
        var a = g != null ? CsLookOf(g).C : Gfx.Rgba(0x55, 0x55, 0x58);
        var ca = G.Solid(a);
        var cb = G.Solid(Gfx.Mix(a, 0.45, Colors.Black));
        var glow = G.C.CreateMaskBrush();
        glow.Source = ca;
        glow.Mask = _csSoft;
        t = (ca, cb, glow);
        _csTints[key] = t;
        return t;
    }

    /// <summary>后台算好了主色和焦点：共用的画刷换色（所有用到它的卡盒、卡带一起变），背景按新焦点取景。</summary>
    private void CsLookChanged(LibraryItem g)
    {
        if (_csTints.TryGetValue(g.Id, out var t))
        {
            var a = _csLook[g.Id].C;
            t.A.Color = a;
            t.B.Color = Gfx.Mix(a, 0.45, Colors.Black);
        }
    }

    // ---------------- 卡盒 ----------------

    private readonly Dictionary<string, string?> _csWide = new();
    private string? CsWideArt(LibraryItem g)
    {
        if (_csWide.TryGetValue(g.Id, out var p)) return p;
        p = Steam.WideArt(_steamRoot, _steamUser, g.Id);
        _csWide[g.Id] = p;
        return p;
    }

    private CsCase CsNewCase(LibraryItem? g, int index, Vector2 size, float radiusK = 0.105f)
    {
        CsEnsureShared();
        var tint = CsTint(g);
        var root = G.Container(relative: false);
        root.Size = size;
        var shadow = G.Sprite(_csShadowBrush);
        // Cocoon 封面在同色系横幅背景上容易融边：阴影略往外展并沉一点，稳住卡片轮廓
        shadow.Size = new Vector2(CsSoftPad * 2 - 14, CsSoftPad * 2 - 14);
        shadow.Offset = new Vector3(-CsSoftPad + 7, -CsSoftPad + 7 + 12, 0);
        shadow.Opacity = 0.52f;
        var glow = G.Sprite(tint.Glow);
        glow.Size = new Vector2(CsSoftPad * 2 - 20, CsSoftPad * 2 - 20);
        glow.Offset = new Vector3(-CsSoftPad + 10, -CsSoftPad + 10 + 18, 0);
        glow.Opacity = 0;
        var face = G.Container();
        // 11-17 jinyu：卡盒不再是复古卡盒，改成和控制中心同一种连续曲率圆角的纯封面（半径 ≈ 宽 × 0.105，大封面 ≈ 28）。
        // 路径按建卡时的尺寸画一次，卡片尺寸动画时整条裁切按比例缩放（卡片始终是 2:3，圆角不会变形）。
        float w0 = Math.Max(size.X, 1), h0 = Math.Max(size.Y, 1), r0 = Math.Min(w0, h0 * 0.6667f) * radiusK;   // 横版大卡按高度算，和竖卡同一个圆角
        {
            // 卡片用普通圆弧圆角，和四角括号焦点框同心（11-20 jinyu）；裁切跟着尺寸走，圆角不随宽度变形
            var rr = G.C.CreateRoundedRectangleGeometry();
            rr.CornerRadius = new Vector2(r0);
            var se = G.C.CreateExpressionAnimation("v.Size");
            se.SetReferenceParameter("v", root);
            rr.StartAnimation("Size", se);
            face.Clip = G.C.CreateGeometricClip(rr);
        }
        var back = G.Sprite(g != null ? tint.B : G.Solid(Gfx.Rgba(0x23, 0x23, 0x26)));
        var artBrush = G.C.CreateSurfaceBrush();
        artBrush.Stretch = CompositionStretch.UniformToFill;
        var art = G.Sprite(artBrush);
        face.Children.InsertAtTop(back);
        face.Children.InsertAtTop(art);
        var c = new CsCase
        {
            Root = root, Shadow = shadow, Glow = glow, Art = art, Item = g, Index = index, Size = size,
            Shine = G.Sprite(_csShineBrush), Dim = G.Sprite(G.Solid(Colors.Black)),
            Ring = G.C.CreateShapeVisual(),
        };
        if (g != null)
        {
            string? path = g.Art is { } k ? (k.Has('p') ? k.File('p') : k.Has('v') ? k.File('v') : null) : null;
            if (path != null)
            {
                int px = (int)Math.Ceiling(size.X * CsRaster * 1.36f);
                c.Surface = Images.AcquireReuse(path, px, px * 3 / 2);
                artBrush.Surface = c.Surface;
            }
        }
        else
        {
            var all = G.Sprite(CsAllFace());
            all.Brush = CsAllFace();
            face.Children.InsertAtTop(all);
        }
        c.Shine.RelativeSizeAdjustment = new Vector2(2.6f, 1);
        c.Shine.RelativeOffsetAdjustment = new Vector3(-2.56f, 0, 0);
        face.Children.InsertAtTop(c.Shine);
        c.Dim.Opacity = 0;
        face.Children.InsertAtTop(c.Dim);
        {
            // 双层极细内轮廓：外层 1.5px 轻暗边防亮黄/亮白同色背景融边，内层 1px 微白边在暗底上提亮轮廓
            var edgeVis = G.C.CreateShapeVisual();
            edgeVis.RelativeSizeAdjustment = Vector2.One;
            foreach (var (inset, col, th) in new[] { (0.75f, Gfx.Rgba(0, 0, 0, 0.24), 1.5f), (1.75f, Gfx.Rgba(255, 255, 255, 0.20), 1f) })
            {
                var eg = G.C.CreateRoundedRectangleGeometry();
                eg.Offset = new Vector2(inset, inset);
                eg.CornerRadius = new Vector2(MathF.Max(0, r0 - inset));
                var ee = G.C.CreateExpressionAnimation($"Vector2(v.Size.X - {(inset * 2).ToString(System.Globalization.CultureInfo.InvariantCulture)}, v.Size.Y - {(inset * 2).ToString(System.Globalization.CultureInfo.InvariantCulture)})");
                ee.SetReferenceParameter("v", root);
                eg.StartAnimation("Size", ee);
                var es = G.C.CreateSpriteShape(eg);
                es.StrokeBrush = G.Solid(col); es.StrokeThickness = th; es.IsStrokeNonScaling = true;
                edgeVis.Shapes.Add(es);
            }
            face.Children.InsertAtTop(edgeVis);
        }
        // 焦点描边：圆角外面 3 px 白（box-shadow 0 0 0 3px #fff）
        c.Ring.RelativeSizeAdjustment = Vector2.One;
        c.Ring.Size = new Vector2(12, 12);
        c.Ring.Offset = new Vector3(-6, -6, 0);
        // 焦点框（和控制中心同一套）：同一个形状外扩一圈，3 px 间隙 + 2.5 px 白线，外面再一圈 6 px 白 28 % 的晕
        var ringBox = G.C.CreateContainerShape();
        {
        using (var halo = BtShape(G.Device, 1, 1, w0 + 10, h0 + 10, r0 + 5))
        using (var line = BtShape(G.Device, 3, 3, w0 + 6, h0 + 6, r0 + 3))
        {
            var hs = G.C.CreateSpriteShape(G.C.CreatePathGeometry(new CompositionPath(halo)));
            hs.StrokeBrush = G.Solid(Gfx.Rgba(255, 255, 255, 0.28)); hs.StrokeThickness = 6; hs.IsStrokeNonScaling = true;
            var ls = G.C.CreateSpriteShape(G.C.CreatePathGeometry(new CompositionPath(line)));
            ls.StrokeBrush = G.Solid(Colors.White); ls.StrokeThickness = 2.5f; ls.IsStrokeNonScaling = true;
            ringBox.Shapes.Add(hs);
            ringBox.Shapes.Add(ls);
        }
        var ringScale = G.C.CreateExpressionAnimation($"Vector2((v.Size.X + 12) / {(w0 + 12).ToString(System.Globalization.CultureInfo.InvariantCulture)}, (v.Size.Y + 12) / {(h0 + 12).ToString(System.Globalization.CultureInfo.InvariantCulture)})");
        ringScale.SetReferenceParameter("v", root);
        ringBox.StartAnimation("Scale", ringScale);
        c.Ring.Shapes.Add(ringBox);
        }
        c.Ring.Opacity = 0;
        root.Children.InsertAtTop(shadow);
        root.Children.InsertAtTop(glow);
        root.Children.InsertAtTop(face);
        root.Children.InsertAtTop(c.Ring);
        return c;
    }

    private CompositionSurfaceBrush CsAllFace()
    {
        int n = CsList(1).Count;
        if (_csAllFace != null && _csAllCount == n) return _csAllFace;
        _csAllCount = n;
        var surface = CcDraw(400, 600, 1.2f, ds =>
        {
            ds.FillRectangle(0, 0, 400, 600, Gfx.Rgba(0x23, 0x23, 0x26));
            ds.DrawRoundedRectangle(0.5f, 0.5f, 399, 599, CsRadius, CsRadius, Gfx.Rgba(255, 255, 255, 0.12), 1);
            // 网格图标 + 数量
            float s = 60, x0 = 200 - s / 2, y0 = 300 - s - 14;
            for (int i = 0; i < 4; i++)
                ds.DrawRoundedRectangle(x0 + (i % 2) * s * 0.56f, y0 + (i / 2) * s * 0.56f, s * 0.44f, s * 0.44f, 5, 5, Gfx.Rgba(242, 242, 242, 0.75), 2.6f);
            using var l = TextKit.Layout(ds, n.ToString(), TextKit.Num(600), 48, 400, CanvasHorizontalAlignment.Center);
            ds.DrawTextLayout(l, 0, 300 + 14, Gfx.Rgba(242, 242, 242, 0.75));
        });
        if (_csAllFace == null) { _csAllFace = G.C.CreateSurfaceBrush(surface); _csAllFace.Stretch = CompositionStretch.Fill; }
        else { (_csAllFace.Surface as IDisposable)?.Dispose(); _csAllFace.Surface = surface; }
        return _csAllFace;
    }

    private void CsDisposeCase(CsCase c)
    {
        Images.Release(c.Surface);
        c.Surface = null;
        Images.Release(c.AltSurface);
        c.AltSurface = null;
        c.Root.Dispose();
        c.Label?.Dispose();
        c.Caption?.Dispose();
    }

    // ---------------- 文字 ----------------

    /// <summary>连续曲率圆角（苹果那种）：四个角是超椭圆弧（n = 4.6），占的边长比同半径的圆角长一截，和直边之间没有突变。</summary>
    private static CanvasGeometry BtShape(ICanvasResourceCreator rc, float x, float y, float w, float h, float r)
    {
        float a = MathF.Min(r * 1.52f, MathF.Min(w, h) / 2);
        const float n = 4.6f; const int steps = 18;
        using var pb = new CanvasPathBuilder(rc);
        // 一个角：k = 0 在 (a, 0)，k = steps 在 (0, a)（相对角点，朝里为正）
        Vector2 P(int k) { float t = k / (float)steps * MathF.PI / 2; return new Vector2(a * (1 - MathF.Pow(MathF.Max(0, MathF.Sin(t)), 2 / n)), a * (1 - MathF.Pow(MathF.Max(0, MathF.Cos(t)), 2 / n))); }
        pb.BeginFigure(x, y + a);
        for (int k = steps - 1; k >= 0; k--) { var p = P(k); pb.AddLine(x + p.X, y + p.Y); }                       // 左上
        pb.AddLine(x + w - a, y);
        for (int k = 1; k <= steps; k++) { var p = P(k); pb.AddLine(x + w - p.X, y + p.Y); }               // 右上
        pb.AddLine(x + w, y + h - a);
        for (int k = steps - 1; k >= 0; k--) { var p = P(k); pb.AddLine(x + w - p.X, y + h - p.Y); }               // 右下
        pb.AddLine(x + a, y + h);
        for (int k = 1; k <= steps; k++) { var p = P(k); pb.AddLine(x + p.X, y + h - p.Y); }               // 左下
        pb.EndFigure(CanvasFigureLoop.Closed);
        return CanvasGeometry.CreatePath(pb);
    }

}
