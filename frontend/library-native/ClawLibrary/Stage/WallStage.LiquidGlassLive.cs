// 实时液态玻璃（12-04 jinyu：「做真实时的液态玻璃，先做上去之后再看怎么优化」）。
// 原来的玻璃是把壁纸像素在 Win2D 里折射一次烘成图，背景动（换图淡入、动图、Cocoon 背景）时玻璃里的画面不跟着动。
// 现在全在合成器里每帧做：
//   · 取画面：CompositionVisualSurface 实时渲染背景层（rw.Back：壁纸 + 淡入层 + 动态横幅 + Cocoon 背景；不含面板，免得自己折射自己），
//     区域 = 面板矩形向外扩 m（折射会取到面板外面一点）；
//   · 折射：合成器的效果里没有位移图，透镜改成「同心环」：离边 0..h 的透镜带切成 N 圈（约 0.75 设计 px 一圈），
//     每圈一张精灵，用同一张实时画面、各自一个缩放（往中心取样：k = 1 − 偏移 / 到中心的距离），裁在各自的内缩圆角矩形里、里圈盖外圈；
//     偏移照原来的公式 (1 − √(1 − x²)) × 折射量，x = 1 − 深度 / h；中间一张不缩放；
//   · 模糊 2dp + 饱和 / 压黑：整组环放进一个 LayerVisual，LayerVisual.Effect = 高斯模糊 → 颜色矩阵（LgColor，按面板背后的亮度）；
//   · 整页字色补对比的那层白 / 黑照旧盖在上面；高光和图标文字还是面板精灵自己画。
// 暂时不做：色散（红蓝错位取样）。
using System.Numerics;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.UI.Composition;
using Windows.UI;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    /// <summary>实时玻璃开关（关了回到每次重画时烘一张图的旧做法）。</summary>
    private static bool LgLiveOn = true;
    private const float LgRingStep = 0.75f;

    private sealed class GlassLive
    {
        public required ContainerVisual Root;
        public required LayerVisual Layer;
        public required CompositionVisualSurface Surf;
        public required SpriteVisual Tint;
        public string RingKey = "", FxKey = "";
    }

    private readonly Dictionary<string, CompositionEffectFactory> _lgFx = new();

    private void LgSyncLive(GlassLayer g, SpriteVisual panel, ContainerVisual host, RwChrome rw)
    {
        var p = g.P;
        float mn = MathF.Min(p.W, p.H), lensH = LgLensHeightFrac * mn / 2, amount = LgLensAmountFrac * mn;
        float m = MathF.Ceiling(amount + 8);
        var lv = g.Live;
        if (lv != null && lv.Root.Parent != host) { LgDropLive(g); lv = null; }
        if (lv == null)
        {
            var root = G.Container(relative: false);
            var layer = G.C.CreateLayerVisual();
            var surf = G.C.CreateVisualSurface();
            var tint = G.Sprite(G.Solid(Color.FromArgb(0, 0, 0, 0)), relative: false);
            root.Children.InsertAtTop(layer);
            root.Children.InsertAtTop(tint);
            lv = new GlassLive { Root = root, Layer = layer, Surf = surf, Tint = tint };
            g.Live = lv;
            // 放在面板正下方（原来底图层的位置）
            host.Children.InsertBelow(root, panel);
        }
        lv.Surf.SourceVisual = rw.Back;
        lv.Surf.SourceOffset = new Vector2(p.X - m, p.Y - m);
        lv.Surf.SourceSize = new Vector2(p.W + 2 * m, p.H + 2 * m);

        var size = new Vector2(p.W, p.H);
        lv.Root.Size = size; lv.Layer.Size = size; lv.Tint.Size = size;
        var clipGeo = G.C.CreateRoundedRectangleGeometry();
        clipGeo.Size = size;
        clipGeo.CornerRadius = new Vector2(p.R);
        lv.Root.Clip = G.C.CreateGeometricClip(clipGeo);

        string ringKey = $"{p.W:0.#}x{p.H:0.#}r{p.R:0.#}";
        if (lv.RingKey != ringKey)
        {
            lv.RingKey = ringKey;
            foreach (var old in lv.Layer.Children.ToList()) { lv.Layer.Children.Remove(old); old.Dispose(); }
            int n = Math.Clamp((int)MathF.Ceiling(lensH / LgRingStep), 3, 32);
            var c = new Vector2(p.W / 2, p.H / 2);
            for (int i = 0; i <= n; i++)
            {
                float t0 = lensH * i / n;
                float off = 0, tm = lensH;
                if (i < n)
                {
                    tm = lensH * (i + 0.5f) / n;
                    float x = 1 - tm / lensH;
                    off = (1 - MathF.Sqrt(MathF.Max(0, 1 - x * x))) * amount;
                }
                float kx = 1 - off / MathF.Max(1, c.X - tm), ky = 1 - off / MathF.Max(1, c.Y - tm);
                kx = MathF.Max(0.2f, kx); ky = MathF.Max(0.2f, ky);
                var b = G.C.CreateSurfaceBrush(lv.Surf);
                b.Stretch = CompositionStretch.None;
                b.HorizontalAlignmentRatio = 0;
                b.VerticalAlignmentRatio = 0;
                // 面板内点 q 取画面里 c + (q − c)·k 的位置（画面原点在面板左上 −m 处）
                b.TransformMatrix = Matrix3x2.CreateTranslation(-(c + new Vector2(m))) * Matrix3x2.CreateScale(1 / kx, 1 / ky) * Matrix3x2.CreateTranslation(c);
                var s = G.Sprite(b, relative: false);
                s.Size = size;
                if (i > 0)
                {
                    var rg = G.C.CreateRoundedRectangleGeometry();
                    rg.Offset = new Vector2(t0, t0);
                    rg.Size = new Vector2(MathF.Max(0, p.W - 2 * t0), MathF.Max(0, p.H - 2 * t0));
                    rg.CornerRadius = new Vector2(MathF.Max(0, p.R - t0));
                    s.Clip = G.C.CreateGeometricClip(rg);
                }
                lv.Layer.Children.InsertAtTop(s);   // 里圈盖外圈
            }
        }

        // 模糊 + 饱和 / 压黑：按面板背后的亮度、彩度（量化一下，工厂按键复用）
        float lq = MathF.Round(g.Lum * 40) / 40, cq = MathF.Round(g.Chroma * 40) / 40;
        string fxKey = $"{lq:0.###}|{cq:0.###}";
        if (lv.FxKey != fxKey || lv.Layer.Effect == null)
        {
            lv.FxKey = fxKey;
            if (!_lgFx.TryGetValue(fxKey, out var f))
            {
                var fx = new ColorMatrixEffect
                {
                    ColorMatrix = LgColor(lq, cq),
                    ClampOutput = true,
                    Source = new GaussianBlurEffect { BlurAmount = MathF.Max(0.01f, LgAdapt(lq).BlurDp * RwDp), BorderMode = EffectBorderMode.Hard, Optimization = EffectOptimization.Balanced, Source = new CompositionEffectSourceParameter("src") },
                };
                f = G.C.CreateEffectFactory(fx);
                _lgFx[fxKey] = f;
            }
            lv.Layer.Effect = f.CreateBrush();
        }

        // 整页统一字色：跟字色对不上的面板盖一层白 / 黑补对比（和烘图的做法一样）
        float a = ReferenceEquals(LgPageRw, rw) ? LgTintFor(g.Lum, LgPageDark) : 0;
        lv.Tint.Brush = G.Solid(a > 0.01f ? (LgPageDark ? Color.FromArgb((byte)(a * 255), 255, 255, 255) : Color.FromArgb((byte)(a * 255), 0, 0, 0)) : Color.FromArgb(0, 0, 0, 0));
        lv.Tint.IsVisible = a > 0.01f;

        var d = new Vector3(p.X, p.Y, 0) - panel.Offset;
        var offA = G.C.CreateExpressionAnimation("s.Offset + d");
        offA.SetReferenceParameter("s", panel);
        offA.SetVector3Parameter("d", d);
        lv.Root.StartAnimation("Offset", offA);
        var op = G.C.CreateExpressionAnimation("s.Opacity");
        op.SetReferenceParameter("s", panel);
        lv.Root.StartAnimation("Opacity", op);
        lv.Root.IsVisible = true;
    }

    private void LgDropLive(GlassLayer g)
    {
        if (g.Live is not { } lv) return;
        g.Live = null;
        try
        {
            (lv.Root.Parent as ContainerVisual)?.Children.Remove(lv.Root);
            foreach (var v in lv.Layer.Children.ToList()) v.Dispose();
            lv.Layer.Effect?.Dispose();
            lv.Surf.Dispose();
            lv.Root.Dispose();
        }
        catch (ObjectDisposedException) { }
    }
}
