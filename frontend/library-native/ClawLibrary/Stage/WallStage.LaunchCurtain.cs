// 启动加载画面（12-17 jinyu 定稿）：按下启动后，当前画面压暗 60 %，游戏 logo 放在屏幕正中，
// 下方四分之一处是全局统一的加载圈（RsSpinner 的样子：淡色整圈 + 0.9π 圆头弧，0.9 秒一圈），没有文字。
// 由启动看守（WallStage.LaunchWatch）驱动：游戏窗口到前台 / 没等到 / B 取消，都淡出收起。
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
        public required SpriteVisual Scrim, Logo, Spin;
        public bool Leaving;
    }

    private LaunchCurtain? _curtain;
    private const float CurtainDim = 0.6f;

    private void ShowLaunchCurtain(LibraryItem item)
    {
        DropLaunchCurtain(animate: false);
        float W = (float)View.Width, H = (float)View.Height;
        var root = G.Container();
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
        CcSet(spin, CcDraw(s, s, Chrome.Dpi, ds => PaintCurtainSpinner(ds, s)));
        root.Children.InsertAtTop(scrim); root.Children.InsertAtTop(logo); root.Children.InsertAtTop(spin);
        _top.Children.InsertAtTop(root);
        var c = _curtain = new LaunchCurtain { Item = item, Root = root, Scrim = scrim, Logo = logo, Spin = spin };

        double ms(double v) => Reduced ? 1 : v;
        scrim.StartAnimation("Opacity", G.Scalar(0, CurtainDim, ms(320), Bezier.EaseOut));
        spin.StartAnimation("Opacity", G.Scalar(0, 1, ms(300), Bezier.EaseOut, ms(220)));
        var turn = G.C.CreateScalarKeyFrameAnimation();
        turn.InsertKeyFrame(0, 0); turn.InsertKeyFrame(1, 360, G.C.CreateLinearEasingFunction());
        turn.Duration = TimeSpan.FromMilliseconds(900);
        turn.IterationBehavior = AnimationIterationBehavior.Forever;
        spin.StartAnimation("RotationAngleInDegrees", turn);
        _ = LoadCurtainLogoAsync(c, lw, lh);
        Log.Info($"launch curtain {item.Id} logo={lw:F0}x{lh:F0} spinner={s:F0}dip");
    }

    /// <summary>与 RsSpinner 同一个图形（淡色整圈 + 0.9π 圆头弧，线宽 = 半径 / 4），只是画一次、交给合成层转。</summary>
    private static void PaintCurtainSpinner(CanvasDrawingSession ds, float s)
    {
        float r = s / 2 * 0.8f, stroke = r / 4, c = s / 2;
        var ink = Microsoft.UI.Colors.White;
        ds.DrawCircle(c, c, r, Windows.UI.Color.FromArgb(60, ink.R, ink.G, ink.B), stroke);
        using var pb = new CanvasPathBuilder(ds.Device);
        pb.BeginFigure(c + r, c);
        pb.AddArc(new Vector2(c, c), r, r, 0, MathF.PI * 0.9f);
        pb.EndFigure(CanvasFigureLoop.Open);
        using var arc = CanvasGeometry.CreatePath(pb);
        ds.DrawGeometry(arc, ink, stroke, RwRoundStroke);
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
        if (!animate || Reduced) { Drop(); return; }
        c.Root.StartAnimation("Opacity", FadeOut(360));
        After(400, Drop);
    }

    /// <summary>加载画面开着：B 取消等待（游戏照常在后台启动），别的输入都吞掉。</summary>
    private bool LaunchCurtainIntercept(bool back)
    {
        if (_curtain is not { Leaving: false }) return false;
        if (back) CancelLaunchWatch();
        return true;
    }
}
