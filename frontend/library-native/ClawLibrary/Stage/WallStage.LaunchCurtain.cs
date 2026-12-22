// 启动加载画面（12-17 jinyu 定稿，12-18 第二轮）：按下启动后，首页组件（卡片、顶栏、面板、焦点框）淡出并微缩到 0.96，
// 整屏重模糊 + 压暗，壁纸慢慢放大一点；游戏 logo 放在屏幕正中，下方四分之一处是全局统一的加载圈
// （主题色弧拖着 3 个圆点，1.1 秒一圈、快慢交替），最下面一个玻璃圆钮 ✕（触摸取消；手柄 B），没有文字。
// 由启动看守（WallStage.LaunchWatch）驱动：游戏窗口到前台 / 没等到 / 取消，都反向收起。
// 黑色 logo 压在暗底上看不见：只取它的形状，画成白色；没有 logo 时才用游戏名代替。
using System.Numerics;
using ClawLibrary.Data;
using ClawLibrary.Engine;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI.Composition;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private sealed class LaunchCurtain
    {
        public required LibraryItem Item;
        public required ContainerVisual Root;
        public required SpriteVisual Scrim, Logo, Spin, Cancel;
        public SpriteVisual? Blur;
        public CompositionEffectBrush? BlurFx;
        public Visual[] Hidden = [];   // 淡出的首页组件层
        public Visual? Zoomed;         // 慢慢放大的壁纸层
        public Vector2 CancelAt;       // ✕ 圆心（DIP）
        public bool Leaving;
    }

    private LaunchCurtain? _curtain;
    private const float CurtainDim = 0.45f, CurtainBlur = 40, CurtainCancelD = 60;

    private void ShowLaunchCurtain(LibraryItem item)
    {
        DropLaunchCurtain(animate: false);
        float W = (float)View.Width, H = (float)View.Height;
        var root = G.Container();
        // 整屏重模糊：取加载画面底下的画面（壁纸 + 正在淡出的组件）
        SpriteVisual? blur = null; CompositionEffectBrush? blurFx = null;
        try
        {
            var fx = new Microsoft.Graphics.Canvas.Effects.GaussianBlurEffect
            {
                Name = "b", BlurAmount = 0, BorderMode = Microsoft.Graphics.Canvas.Effects.EffectBorderMode.Hard,
                Optimization = Microsoft.Graphics.Canvas.Effects.EffectOptimization.Balanced,
                Source = new CompositionEffectSourceParameter("src"),
            };
            blurFx = G.C.CreateEffectFactory(fx, new[] { "b.BlurAmount" }).CreateBrush();
            blurFx.SetSourceParameter("src", G.C.CreateBackdropBrush());
            blur = G.Sprite(blurFx);
        }
        catch (Exception ex) { Log.Warn($"curtain blur: {ex.Message}"); }
        var scrim = G.Sprite(G.Solid(Microsoft.UI.Colors.Black));
        scrim.Opacity = 0;
        // logo 框：屏幕宽 66 % × 高 40 %，正中
        float lw = W * 0.66f, lh = H * 0.40f;
        var logo = G.Sprite(G.C.CreateSurfaceBrush(), relative: false);
        logo.Size = new Vector2(lw, lh);
        logo.Offset = new Vector3((W - lw) / 2, (H - lh) / 2, 0);
        logo.Opacity = 0;
        // 加载圈：直径 = 屏幕宽 7 %，圆心在离底部四分之一处
        float s = MathF.Round(W * 0.07f);
        var spin = G.Sprite(G.C.CreateSurfaceBrush(), relative: false);
        spin.Size = new Vector2(s, s);
        spin.CenterPoint = new Vector3(s / 2, s / 2, 0);
        spin.Offset = new Vector3((W - s) / 2, H * 0.75f - s / 2, 0);
        spin.Opacity = 0;
        BuildCurtainSpinner(spin, s);
        // 取消钮：玻璃圆，圆心离底边 64
        float cd = CurtainCancelD, pad = 4;
        var cancel = G.Sprite(G.C.CreateSurfaceBrush(), relative: false);
        cancel.Size = new Vector2(cd + pad * 2, cd + pad * 2);
        var cancelAt = new Vector2(W / 2, H - 64);
        cancel.Offset = new Vector3(cancelAt.X - cd / 2 - pad, cancelAt.Y - cd / 2 - pad, 0);
        cancel.Opacity = 0;
        CcSet(cancel, CcDraw(cd + pad * 2, cd + pad * 2, Chrome.Dpi, ds => PaintCurtainCancel(ds, pad, cd)));
        if (blur != null) root.Children.InsertAtTop(blur);
        root.Children.InsertAtTop(scrim); root.Children.InsertAtTop(logo); root.Children.InsertAtTop(spin); root.Children.InsertAtTop(cancel);
        _top.Children.InsertAtTop(root);
        var c = _curtain = new LaunchCurtain { Item = item, Root = root, Scrim = scrim, Logo = logo, Spin = spin, Cancel = cancel, Blur = blur, BlurFx = blurFx, CancelAt = cancelAt };

        double ms(double v) => Reduced ? 1 : v;
        blurFx?.StartAnimation("b.BlurAmount", G.Scalar(0, CurtainBlur, ms(420), Bezier.EaseOut));
        scrim.StartAnimation("Opacity", G.Scalar(0, CurtainDim, ms(420), Bezier.EaseOut));
        cancel.StartAnimation("Opacity", G.Scalar(0, 1, ms(300), Bezier.EaseOut, ms(320)));
        CurtainHideHome(c, W, H, ms);
        spin.StartAnimation("Opacity", G.Scalar(0, 1, ms(300), Bezier.EaseOut, ms(220)));
        _ = LoadCurtainLogoAsync(c, lw, lh);
        Log.Info($"launch curtain {item.Id} logo={lw:F0}x{lh:F0} spinner={s:F0}dip");
    }

    // 加载圈动效（jinyu 12-18：要「弧拖着圆点走」，不是整圈一起转）：
    // 弧头每圈 1.1 秒、先快后慢再快（缓动），弧切成 14 片、圆点各自一层，都跑同一条转角动画，只是越往后起步越晚。
    // 弧头加速时后面跟不上：弧被拉长、圆点拉开；弧头放慢时后面追上来：弧缩短、圆点挤在一起。
    private const float SpinArcDeg = 150, SpinDotGap = 30, SpinTurnMs = 1100, SpinArcLagMs = 100;
    private static readonly float[] SpinDotLagMs = [140, 180, 220];
    private static readonly float[] SpinDotAlpha = [0.6f, 0.35f, 0.15f];
    private const int SpinSlices = 14;

    private void BuildCurtainSpinner(SpriteVisual host, float s)
    {
        var parts = new List<(SpriteVisual V, float Lag)>();
        SpriteVisual Part(Action<CanvasDrawingSession> paint, float lag)
        {
            var v = G.Sprite(G.C.CreateSurfaceBrush(), relative: false);
            v.Size = new Vector2(s, s);
            v.CenterPoint = new Vector3(s / 2, s / 2, 0);
            CcSet(v, CcDraw(s, s, Chrome.Dpi, paint));
            parts.Add((v, lag));
            return v;
        }
        // 圆点在最下层，弧片从尾到头往上叠（头在最上面，盖住下一片的硬边）
        for (int i = SpinDotLagMs.Length - 1; i >= 0; i--)
        {
            int k = i;
            float at = -(SpinArcDeg + SpinDotGap * (k + 1));
            host.Children.InsertAtTop(Part(ds => PaintSpinnerPiece(ds, s, at, at, dot: SpinDotAlpha[k], tailCap: false, headCap: false), SpinDotLagMs[k]));
        }
        float step = SpinArcDeg / SpinSlices;
        for (int j = SpinSlices - 1; j >= 0; j--)
        {
            float hi = -j * step, lo = -(j + 1) * step - (j == SpinSlices - 1 ? 0 : 6);
            int jj = j;
            host.Children.InsertAtTop(Part(ds => PaintSpinnerPiece(ds, s, lo, hi, dot: 0, tailCap: jj == SpinSlices - 1, headCap: jj == 0), SpinArcLagMs * j / (SpinSlices - 1)));
        }
        var ease = G.C.CreateCubicBezierEasingFunction(new Vector2(0.35f, 0.15f), new Vector2(0.65f, 0.85f));
        foreach (var (v, lag) in parts)
        {
            var turn = G.C.CreateScalarKeyFrameAnimation();
            turn.InsertKeyFrame(0, 0);
            turn.InsertKeyFrame(1, 360, Reduced ? G.C.CreateLinearEasingFunction() : ease);
            turn.Duration = TimeSpan.FromMilliseconds(SpinTurnMs);
            turn.IterationBehavior = AnimationIterationBehavior.Forever;
            turn.DelayTime = TimeSpan.FromMilliseconds(Reduced ? 0 : lag);
            turn.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
            v.StartAnimation("RotationAngleInDegrees", turn);
        }
    }

    /// <summary>
    /// 画加载圈的一片（角度单位度，0 = 弧头的起始位置，负数 = 头后面）。dot > 0 时画一个透明度为 dot 的圆点；
    /// 否则画 [lo, hi] 这一段弧（颜色沿整段弧从主题起始色渐变到结束色），按需带圆头。逐像素算，边缘抗锯齿。
    /// </summary>
    private static void PaintSpinnerPiece(CanvasDrawingSession ds, float s, float lo, float hi, float dot, bool tailCap, bool headCap)
    {
        float dpi = ds.Dpi, k = dpi / 96f;
        int n = Math.Max(8, (int)MathF.Ceiling(s * k));
        float r = s / 2 * 0.8f, stroke = r / 4.5f, c = s / 2, aa = 0.6f / k, half = stroke / 2;
        const float Deg = MathF.PI / 180;
        // 0° 摆在 12 点方向
        Vector2 At(float deg) => new(c + r * MathF.Cos((deg - 90) * Deg), c + r * MathF.Sin((deg - 90) * Deg));
        var pal = CocoonPalette.Current;
        static Vector3 V(Windows.UI.Color x) => new(x.R / 255f, x.G / 255f, x.B / 255f);
        Vector3 ColAt(float deg) => V(CocoonPalette.MixFlow(Math.Clamp(-deg / SpinArcDeg, 0, 1)));
        var px = new Windows.UI.Color[n * n];
        Vector2 pLo = At(lo), pHi = At(hi);
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                var q = new Vector2((x + 0.5f) / k, (y + 0.5f) / k);
                float al; Vector3 col;
                if (dot > 0)
                {
                    al = Math.Clamp((half - Vector2.Distance(q, pLo)) / aa + 0.5f, 0, 1) * dot;
                    col = V(pal.End);
                }
                else
                {
                    var d = q - new Vector2(c, c);
                    float deg = MathF.Atan2(d.Y, d.X) / Deg + 90;   // 12 点 = 0，顺时针为正
                    while (deg > hi) deg -= 360;
                    while (deg < hi - 360) deg += 360;
                    al = 0; col = Vector3.Zero;
                    if (deg >= lo) { al = Math.Clamp((half - MathF.Abs(d.Length() - r)) / aa + 0.5f, 0, 1); col = ColAt(deg); }
                    if (headCap) { float ch = Math.Clamp((half - Vector2.Distance(q, pHi)) / aa + 0.5f, 0, 1); if (ch > al) { al = ch; col = ColAt(hi); } }
                    if (tailCap) { float ct = Math.Clamp((half - Vector2.Distance(q, pLo)) / aa + 0.5f, 0, 1); if (ct > al) { al = ct; col = ColAt(lo); } }
                }
                if (al <= 0.002f) continue;
                var pre = col * al;
                px[y * n + x] = Windows.UI.Color.FromArgb((byte)(al * 255 + .5f), (byte)(pre.X * 255 + .5f), (byte)(pre.Y * 255 + .5f), (byte)(pre.Z * 255 + .5f));
            }
        using var bmp = CanvasBitmap.CreateFromColors(ds, px, n, n, dpi);
        ds.DrawImage(bmp, new Windows.Foundation.Rect(0, 0, s, s));
    }

    /// <summary>首页组件层（卡片、顶栏面板、焦点框）淡出 + 缩到 0.96；壁纸层 12 秒里慢慢放大到 1.04。</summary>
    private void CurtainHideHome(LaunchCurtain c, float W, float H, Func<double, double> ms)
    {
        if (!CsActive || _cs?.Page is not { } p) return;
        var center = new Vector3(W / 2, H / 2, 0);
        var hide = new List<Visual> { p.Content };
        if (p.Rw is { Disposed: false } rw)
        {
            hide.Add(rw.Ui);
            try
            {
                rw.Back.CenterPoint = center;
                var zoom = G.C.CreateVector3KeyFrameAnimation();
                zoom.Duration = Gfx.Ms(ms(12000));
                zoom.InsertKeyFrame(1, new Vector3(1.04f, 1.04f, 1), G.C.CreateLinearEasingFunction());
                rw.Back.StartAnimation("Scale", zoom);
                c.Zoomed = rw.Back;
            }
            catch (Exception ex) { Log.Warn($"curtain zoom: {ex.Message}"); }
        }
        foreach (var v in hide)
            try
            {
                v.CenterPoint = center;
                v.StartAnimation("Opacity", G.Scalar(1, 0, ms(300), Bezier.EaseOut));
                var shrink = G.C.CreateVector3KeyFrameAnimation();
                shrink.Duration = Gfx.Ms(ms(420));
                shrink.InsertKeyFrame(1, new Vector3(0.96f, 0.96f, 1), G.C.CreateCubicBezierEasingFunction(new Vector2(.16f, 1), new Vector2(.3f, 1)));
                v.StartAnimation("Scale", shrink);
            }
            catch (Exception ex) { Log.Warn($"curtain hide: {ex.Message}"); }
        c.Hidden = hide.ToArray();
    }

    /// <summary>首页组件回来（和收起加载画面同时，反向）。</summary>
    private void CurtainRestoreHome(LaunchCurtain c, double dur)
    {
        var e = new Bezier(0.3f, 0f, 0.2f, 1f);
        foreach (var v in c.Hidden)
            try
            {
                v.StartAnimation("Opacity", G.Scalar(0, 1, dur, e));
                var back = G.C.CreateVector3KeyFrameAnimation();
                back.Duration = Gfx.Ms(Math.Max(1, dur));
                back.InsertKeyFrame(1, Vector3.One, G.C.CreateCubicBezierEasingFunction(new Vector2(.3f, 0), new Vector2(.2f, 1)));
                v.StartAnimation("Scale", back);
            }
            catch (ObjectDisposedException) { }
        if (c.Zoomed is { } z)
            try
            {
                var back = G.C.CreateVector3KeyFrameAnimation();
                back.Duration = Gfx.Ms(Math.Max(1, dur));
                back.InsertKeyFrame(1, Vector3.One);
                z.StartAnimation("Scale", back);
            }
            catch (ObjectDisposedException) { }
    }

    /// <summary>取消钮：首页那套玻璃（半透明白底 + 45° 细高光），中间白色 ✕。</summary>
    private static void PaintCurtainCancel(CanvasDrawingSession ds, float pad, float d)
    {
        float r = d / 2, cx = pad + r, cy = pad + r;
        ds.FillCircle(cx, cy, r, Windows.UI.Color.FromArgb(46, 255, 255, 255));
        ApGlassRim(ds, pad, pad, d, d, r, 0.6f);
        float k = d * 0.15f;
        var ink = Microsoft.UI.Colors.White;
        ds.DrawLine(cx - k, cy - k, cx + k, cy + k, ink, 3.2f, RwRoundStroke);
        ds.DrawLine(cx + k, cy - k, cx - k, cy + k, ink, 3.2f, RwRoundStroke);
    }

    private async Task LoadCurtainLogoAsync(LaunchCurtain c, float boxW, float boxH)
    {
        var (_, path, _) = LaunchArtFiles(c.Item);
        CanvasBitmap? logo = null;
        if (path != null)
            try { logo = await CanvasBitmap.LoadAsync(G.Device, path, 96); }
            catch (Exception ex) { Log.Warn($"curtain logo {path}: {ex.Message}"); }
        bool dark = logo != null && LogoTooDark(logo);
        if (_curtain != c || c.Leaving) { logo?.Dispose(); return; }
        CcSet(c.Logo, CcDraw(boxW, boxH, Chrome.Dpi, ds =>
        {
            if (logo != null)
            {
                // 只量不透明部分；最多放到原图像素的 1.5 倍（再大就糊了）
                var src = LogoInkBounds(logo) ?? logo.Bounds;
                double k = Math.Min(Math.Min(boxW / src.Width, boxH / src.Height), 1.5 * logo.SizeInPixels.Width / Chrome.Dpi / logo.Bounds.Width);
                float w = (float)(src.Width * k), h = (float)(src.Height * k);
                var dest = new Windows.Foundation.Rect((boxW - w) / 2, (boxH - h) / 2, w, h);
                if (dark)
                {
                    // 颜色全换成白、保留透明度（logo 的形状）
                    using var white = new Microsoft.Graphics.Canvas.Effects.ColorMatrixEffect
                    {
                        Source = logo,
                        ColorMatrix = new Microsoft.Graphics.Canvas.Effects.Matrix5x4
                        {
                            M11 = 0, M22 = 0, M33 = 0, M44 = 1,
                            M51 = 1, M52 = 1, M53 = 1, M54 = 0,
                        },
                    };
                    var list = new CanvasCommandList(ds);
                    using (var ls = list.CreateDrawingSession()) ls.DrawImage(white, 0, 0);
                    ds.DrawImage(list, dest, src, 1, CanvasImageInterpolation.HighQualityCubic);
                    list.Dispose();
                }
                else ds.DrawImage(logo, dest, src, 1, CanvasImageInterpolation.HighQualityCubic);
            }
            else
            {
                using var t = TextKit.Layout(ds, c.Item.Title, TextKit.Ui(700), 72, boxW, CanvasHorizontalAlignment.Center, maxLines: 2);
                ds.DrawTextLayout(t, 0, (boxH - (float)t.LayoutBounds.Height) / 2, TextKit.Ink());
            }
        }));
        logo?.Dispose();
        double ms(double v) => Reduced ? 1 : v;
        c.Logo.StartAnimation("Opacity", G.Scalar(0, 1, ms(420), Bezier.EaseOut));
        var grow = G.C.CreateVector3KeyFrameAnimation();
        grow.Duration = Gfx.Ms(ms(520));
        grow.InsertKeyFrame(0, new Vector3(0.97f, 0.97f, 1));
        grow.InsertKeyFrame(1, Vector3.One, G.C.CreateCubicBezierEasingFunction(new Vector2(.16f, 1), new Vector2(.3f, 1)));
        c.Logo.CenterPoint = new Vector3(c.Logo.Size.X / 2, c.Logo.Size.Y / 2, 0);
        c.Logo.StartAnimation("Scale", grow);
    }

    /// <summary>收起：整层淡出（游戏到前台、没等到、B 取消都一样，不用文字）。</summary>
    private void DropLaunchCurtain(bool animate = true)
    {
        var c = _curtain;
        if (c == null || c.Leaving) return;
        c.Leaving = true;
        void Drop()
        {
            if (_curtain == c) _curtain = null;
            _top.Children.Remove(c.Root);
            c.Root.Dispose();
        }
        (_window as MainWindow)?.CoverLaunch(false);
        if (animate && !Reduced) LgMovingAll(420);
        CurtainRestoreHome(c, !animate || Reduced ? 1 : 380);
        if (!animate || Reduced) { Drop(); return; }
        c.BlurFx?.StartAnimation("b.BlurAmount", G.Scalar(CurtainBlur, 0, 380, new Bezier(0.3f, 0f, 0.2f, 1f)));
        c.Root.StartAnimation("Opacity", FadeOut(380));
        After(420, Drop);
    }

    /// <summary>加载画面开着：B 取消这次启动（连游戏一起结束），别的输入都吞掉。</summary>
    private bool LaunchCurtainIntercept(bool back)
    {
        // 收起动画期间、取消后 0.6 秒内也吞掉输入：连按的 A / B 不落到底下刚回来的首页上
        if (_curtain is null && (DateTime.Now - _launchAbortAt).TotalSeconds > 0.6) return false;
        if (back && _curtain is { Leaving: false }) AbortLaunch();
        return true;
    }

    /// <summary>加载画面开着时的点击：点在 ✕ 上（放宽到 88 DIP 圆）就取消，别处吞掉。</summary>
    private void LaunchCurtainClick(double sx, double sy)
    {
        if (_curtain is not { Leaving: false } c) return;   // 收起中 / 刚取消：点击吞掉，不点穿到卡片
        if (Vector2.Distance(new Vector2((float)sx, (float)sy), c.CancelAt) <= 44) AbortLaunch();
    }
}
