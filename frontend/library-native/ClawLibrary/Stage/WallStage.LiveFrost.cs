// 实时磨砂（12-02 jinyu：播动态横幅时容器背景要跟着一起动；再修：几块面板和背景不同步、亮色模式看不清）：
//   平时的磨砂面板是 RwPanel 按背景底图像素算好、烤成一张图的。动态横幅在播时，面板图里面留空（只剩边光、投影、图标文字），
//   下面垫两层，和背景本身一模一样地叠：
//     ① 底层：背景底图那张面（rw.WallSurf）→ 磨砂；
//     ② 上层：动图那张面（按动图的位置换算到面板坐标）→ 磨砂，透明度绑在动图精灵的透明度上。
//   所以动图淡入 / 淡出、换游戏时，面板和背景是同一个时刻、同一个透明度在变（之前面板一下子就换成动图，背景还在淡）。
//   磨砂 = 模糊 → 去饱和 → 往面板色压；亮色主题压向浅灰、压得更重，字固定用深色（动图明暗一直在变，按某一帧选字色会看不清）。
//   不用 BackdropBrush：面板在 LayerVisual（开菜单整层模糊用）里，取不到层外面的东西。
//   用圆角遮罩裁成面板形状；位置和透明度用表达式跟着面板精灵走（成就面板的淡入上浮）。
using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using Windows.UI;
using Colors = Microsoft.UI.Colors;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private sealed class LiveFrost
    {
        public required SpriteVisual Wall, Video;
        public required CompositionSurfaceBrush Mask, WallSrc, VideoSrc;
        public CompositionDrawingSurface? MaskSurf;
        public string MaskKey = "";
        public int Look = -1;
    }

    private readonly Dictionary<SpriteVisual, LiveFrost> _liveFrost = new();
    private readonly Dictionary<int, CompositionEffectFactory> _liveFrostFx = new();
    private static readonly bool FrostRaw = Environment.GetEnvironmentVariable("CLAW_FROST_RAW") == "1";

    /// <summary>这一页的背景现在是不是在播动态横幅（是就用实时磨砂）。</summary>
    private bool RwLive(RwChrome rw) => _ah is { Shown: true, Disposed: false, Surf: not null } a && ReferenceEquals(a.Page.Rw, rw) && !Reduced;

    /// <summary>亮色主题实时磨砂下的字色：固定深色。</summary>
    private static readonly Color LiveInkLight = Color.FromArgb(255, 0x1E, 0x1E, 0x24);

    private CompositionEffectFactory LiveFrostFactory(int kind, bool dark)
    {
        int look = kind * 2 + (dark ? 1 : 0);
        if (_liveFrostFx.TryGetValue(look, out var f)) return f;
        // 暗色：和 RwPanel 像素循环同一套（Kind 0 去饱和后往深灰压 64 %，Kind 1 胶囊往深灰压 60 %）；
        // 亮色：往浅灰 #ECEDF1 压 58 %（Kind 0 先去饱和），深字在任何画面上都看得清
        (float sat, float amt, Color c) = (kind, dark) switch
        {
            (0, true) => (0.5f, 0.64f, Color.FromArgb(255, 28, 29, 33)),
            (_, true) => (1f, 0.6f, Color.FromArgb(255, 36, 37, 43)),
            (0, false) => (0.6f, 0.58f, Color.FromArgb(255, 236, 237, 241)),
            _ => (0.8f, 0.58f, Color.FromArgb(255, 236, 237, 241)),
        };
        if (FrostRaw) (sat, amt) = (1, 0);
        var fx = new ArithmeticCompositeEffect
        {
            MultiplyAmount = 0, Source1Amount = 1 - amt, Source2Amount = amt, Offset = 0,
            Source1 = new SaturationEffect
            {
                Saturation = sat,
                Source = new GaussianBlurEffect { BlurAmount = FrostRaw ? 0.01f : 16, BorderMode = EffectBorderMode.Hard, Optimization = EffectOptimization.Balanced, Source = new CompositionEffectSourceParameter("src") },
            },
            Source2 = new ColorSourceEffect { Color = c },
        };
        f = G.C.CreateEffectFactory(fx);
        _liveFrostFx[look] = f;
        return f;
    }

    private SpriteVisual LiveFrostLayer(CompositionSurfaceBrush mask, out CompositionSurfaceBrush src)
    {
        src = G.C.CreateSurfaceBrush();
        src.Stretch = CompositionStretch.None;
        src.HorizontalAlignmentRatio = 0;
        src.VerticalAlignmentRatio = 0;
        var mb = G.C.CreateMaskBrush();
        mb.Mask = mask;
        return G.Sprite(mb, relative: false);
    }

    /// <summary>RwPanel 画完一块面板后调：在播动图就在它下面垫两层实时磨砂，不在播就藏起来。</summary>
    private void LiveFrostSync(SpriteVisual panel, bool live, (float X, float Y, float W, float H, float R, int Kind) p, float raster, RwChrome rw)
    {
        _liveFrost.TryGetValue(panel, out var lf);
        if (!live || panel.Parent is not ContainerVisual host || _ah is not { Surf: not null } ah || rw.WallSurf == null)
        {
            if (lf != null) { lf.Wall.IsVisible = false; lf.Video.IsVisible = false; }
            return;
        }
        try
        {
            if (lf == null)
            {
                var mask = G.C.CreateSurfaceBrush();
                mask.Stretch = CompositionStretch.Fill;
                var wall = LiveFrostLayer(mask, out var wallSrc);
                var video = LiveFrostLayer(mask, out var videoSrc);
                lf = new LiveFrost { Wall = wall, Video = video, Mask = mask, WallSrc = wallSrc, VideoSrc = videoSrc };
                _liveFrost[panel] = lf;
            }
            foreach (var v in new[] { lf.Wall, lf.Video })
                if (v.Parent != host) { (v.Parent as ContainerVisual)?.Children.Remove(v); }
            if (lf.Video.Parent == null) host.Children.InsertBelow(lf.Video, panel);
            if (lf.Wall.Parent == null) host.Children.InsertBelow(lf.Wall, lf.Video);
            int look = p.Kind * 2 + (CocoonPalette.Dark ? 1 : 0);
            if (lf.Look != look)
            {
                var fac = LiveFrostFactory(p.Kind, CocoonPalette.Dark);
                var b1 = fac.CreateBrush(); b1.SetSourceParameter("src", lf.WallSrc);
                ((CompositionMaskBrush)lf.Wall.Brush).Source = b1;
                var b2 = fac.CreateBrush(); b2.SetSourceParameter("src", lf.VideoSrc);
                ((CompositionMaskBrush)lf.Video.Brush).Source = b2;
                lf.Look = look;
            }
            string key = $"{p.W}x{p.H}r{p.R}@{raster}";
            if (lf.MaskKey != key)
            {
                lf.MaskSurf?.Dispose();
                lf.MaskSurf = G.Surface((int)Math.Ceiling(p.W * raster), (int)Math.Ceiling(p.H * raster));
                using (var ds = CanvasComposition.CreateDrawingSession(lf.MaskSurf))
                {
                    ds.Clear(Colors.Transparent);
                    ds.Antialiasing = CanvasAntialiasing.Antialiased;
                    ds.Transform = Matrix3x2.CreateScale(raster);
                    ds.FillRoundedRectangle(0, 0, p.W, p.H, p.R, p.R, Colors.White);
                }
                lf.Mask.Surface = lf.MaskSurf;
                lf.MaskKey = key;
            }
            // ① 背景底图：整屏一张面，像素 = 设计单位 × raster
            lf.WallSrc.Surface = rw.WallSurf;
            lf.WallSrc.TransformMatrix = Matrix3x2.CreateScale(1 / raster) * Matrix3x2.CreateTranslation(-p.X, -p.Y);
            // ② 动图：和 AhFrame 同一套几何
            lf.VideoSrc.Surface = ah.Surf;
            float vw = ah.VSize.X, vh = ah.VSize.Y;
            float k = MathF.Max(CsW / vw, CsH * RwHeroFill / vh);
            lf.VideoSrc.TransformMatrix = Matrix3x2.CreateScale(k) * Matrix3x2.CreateTranslation((CsW - vw * k) / 2 - p.X, -p.Y);

            var d = new Vector3(p.X, p.Y, 0) - panel.Offset;
            foreach (var v in new[] { lf.Wall, lf.Video })
            {
                v.Size = new Vector2(p.W, p.H);
                var off = G.C.CreateExpressionAnimation("s.Offset + d");
                off.SetReferenceParameter("s", panel);
                off.SetVector3Parameter("d", d);
                v.StartAnimation("Offset", off);
                v.IsVisible = true;
            }
            var op = G.C.CreateExpressionAnimation("s.Opacity");
            op.SetReferenceParameter("s", panel);
            lf.Wall.StartAnimation("Opacity", op);
            // 动图层跟着动图精灵的透明度：动图淡入 / 淡出时面板和背景同步
            var opv = G.C.CreateExpressionAnimation("s.Opacity * h.Opacity");
            opv.SetReferenceParameter("s", panel);
            opv.SetReferenceParameter("h", ah.Sprite);
            lf.Video.StartAnimation("Opacity", opv);
        }
        catch (Exception ex) { Log.Warn($"live frost: {ex.Message}"); if (lf != null) { lf.Wall.IsVisible = false; lf.Video.IsVisible = false; } }
    }

    /// <summary>页面拆掉时把垫在下面的实时磨砂一起拆。</summary>
    private void LiveFrostDropUnder(ContainerVisual root)
    {
        foreach (var (panel, lf) in _liveFrost.ToList())
        {
            if (panel.Parent != null && !IsUnder(panel, root)) continue;
            try
            {
                foreach (var v in new[] { lf.Wall, lf.Video }) { (v.Parent as ContainerVisual)?.Children.Remove(v); v.Dispose(); }
                lf.MaskSurf?.Dispose();
            }
            catch (ObjectDisposedException) { }
            _liveFrost.Remove(panel);
        }
        static bool IsUnder(Visual v, ContainerVisual r) { for (var p = v.Parent; p != null; p = p.Parent) if (p == r) return true; return false; }
    }
}
