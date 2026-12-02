// 实时磨砂（12-02 jinyu：播动态横幅时容器背景要跟着一起动）：
//   平时的磨砂面板是 RwPanel 按背景底图像素算好、烤成一张图的。动态横幅在播时，面板里面改成透明，
//   下面垫一块精灵，直接拿动图那张面（按动图的位置换算到面板坐标）→ 模糊 → 去饱和 → 往面板灰压一点（和 RwPanel 同一套参数）。
//   不用 BackdropBrush：面板在 LayerVisual（开菜单整层模糊用）里，取不到层外面的动图。面板区域都在动图不渐隐的上部，背后就是动图本身。
//   用圆角遮罩裁成面板形状；边光、投影、图标文字还在原来那张图上。透明度和位置用表达式跟着面板精灵走（成就面板的淡入上浮）。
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
        public required SpriteVisual Back;
        public required CompositionSurfaceBrush Mask;
        public CompositionSurfaceBrush? Video;
        public CompositionDrawingSurface? MaskSurf;
        public string MaskKey = "";
        public int Look = -1;
    }

    private readonly Dictionary<SpriteVisual, LiveFrost> _liveFrost = new();
    private readonly Dictionary<int, CompositionEffectFactory> _liveFrostFx = new();

    /// <summary>这一页的背景现在是不是在播动态横幅（是就用实时磨砂）。</summary>
    private bool RwLive(RwChrome rw) => _ah is { Shown: true, Disposed: false, Surf: not null } a && ReferenceEquals(a.Page.Rw, rw) && !Reduced;

    private CompositionEffectFactory LiveFrostFactory(int kind, bool dark)
    {
        int look = kind * 2 + (dark ? 1 : 0);
        if (_liveFrostFx.TryGetValue(look, out var f)) return f;
        // 和 RwPanel 像素循环里的混合一样：Kind 0 去饱和后往深灰 / 中灰压；Kind 1（胶囊）只压不去饱和
        (float sat, float amt, Color c) = (kind, dark) switch
        {
            (0, true) => (0.5f, 0.64f, Color.FromArgb(255, 28, 29, 33)),
            (0, false) => (0.6f, 0.2f, Color.FromArgb(255, 90, 90, 94)),
            (_, true) => (1f, 0.6f, Color.FromArgb(255, 36, 37, 43)),
            _ => (1f, 0.2f, Color.FromArgb(255, 110, 110, 125)),
        };
        var fx = new ArithmeticCompositeEffect
        {
            MultiplyAmount = 0, Source1Amount = 1 - amt, Source2Amount = amt, Offset = 0,
            Source1 = new SaturationEffect
            {
                Saturation = sat,
                Source = new GaussianBlurEffect { BlurAmount = 16, BorderMode = EffectBorderMode.Hard, Optimization = EffectOptimization.Balanced, Source = new CompositionEffectSourceParameter("src") },
            },
            Source2 = new ColorSourceEffect { Color = c },
        };
        f = G.C.CreateEffectFactory(fx);
        _liveFrostFx[look] = f;
        return f;
    }

    /// <summary>RwPanel 画完一块面板后调：在播动图就在它下面垫实时磨砂，不在播就藏起来。</summary>
    private void LiveFrostSync(SpriteVisual panel, bool live, (float X, float Y, float W, float H, float R, int Kind) p, float raster)
    {
        _liveFrost.TryGetValue(panel, out var lf);
        if (!live || panel.Parent is not ContainerVisual host)
        {
            if (lf != null) lf.Back.IsVisible = false;
            return;
        }
        try
        {
            if (lf == null)
            {
                var mask = G.C.CreateSurfaceBrush();
                mask.Stretch = CompositionStretch.Fill;
                var mb = G.C.CreateMaskBrush();
                mb.Mask = mask;
                lf = new LiveFrost { Back = G.Sprite(mb, relative: false), Mask = mask };
                _liveFrost[panel] = lf;
            }
            if (lf.Back.Parent != host)
            {
                (lf.Back.Parent as ContainerVisual)?.Children.Remove(lf.Back);
                host.Children.InsertBelow(lf.Back, panel);
            }
            int look = p.Kind * 2 + (CocoonPalette.Dark ? 1 : 0);
            if (lf.Look != look || lf.Video == null)
            {
                lf.Video ??= G.C.CreateSurfaceBrush();
                lf.Video.Stretch = CompositionStretch.None;
                lf.Video.HorizontalAlignmentRatio = 0;
                lf.Video.VerticalAlignmentRatio = 0;
                var brush = LiveFrostFactory(p.Kind, CocoonPalette.Dark).CreateBrush();
                brush.SetSourceParameter("src", lf.Video);
                ((CompositionMaskBrush)lf.Back.Brush).Source = brush;
                lf.Look = look;
            }
            // 动图在屏幕上的位置（和 AhFrame 同一套几何）换算到这块面板的坐标
            var ah = _ah!;
            lf.Video.Surface = ah.Surf;
            float vw = ah.VSize.X, vh = ah.VSize.Y;
            float k = MathF.Max(CsW / vw, CsH * 0.9f / vh);
            lf.Video.TransformMatrix = Matrix3x2.CreateScale(k) * Matrix3x2.CreateTranslation((CsW - vw * k) / 2 - p.X, -p.Y);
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
            lf.Back.Size = new Vector2(p.W, p.H);
            // 跟着面板精灵的位置和透明度（面板精灵比面板大一圈投影边，偏移差是常数）
            var d = new Vector3(p.X, p.Y, 0) - panel.Offset;
            var off = G.C.CreateExpressionAnimation("s.Offset + d");
            off.SetReferenceParameter("s", panel);
            off.SetVector3Parameter("d", d);
            lf.Back.StartAnimation("Offset", off);
            var op = G.C.CreateExpressionAnimation("s.Opacity");
            op.SetReferenceParameter("s", panel);
            lf.Back.StartAnimation("Opacity", op);
            lf.Back.IsVisible = true;
        }
        catch (Exception ex) { Log.Warn($"live frost: {ex.Message}"); if (lf != null) lf.Back.IsVisible = false; }
    }

    /// <summary>页面拆掉时把垫在下面的实时磨砂一起拆。</summary>
    private void LiveFrostDropUnder(ContainerVisual root)
    {
        foreach (var (panel, lf) in _liveFrost.ToList())
        {
            if (panel.Parent != null && !IsUnder(panel, root)) continue;
            try { (lf.Back.Parent as ContainerVisual)?.Children.Remove(lf.Back); lf.Back.Dispose(); lf.MaskSurf?.Dispose(); } catch (ObjectDisposedException) { }
            _liveFrost.Remove(panel);
        }
        static bool IsUnder(Visual v, ContainerVisual r) { for (var p = v.Parent; p != null; p = p.Parent) if (p == r) return true; return false; }
    }
}
