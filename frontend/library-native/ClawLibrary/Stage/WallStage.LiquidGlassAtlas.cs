// 12-22 jinyu「120 Hz 的屏幕只有 60 帧的动画很卡」：实时玻璃每块面板各有一个带效果的 LayerVisual（模糊 + 调色），
// 合成器每个都要单独起中间图、跑几趟模糊，11 块就把 8.3 ms 用光了（GPU 才 14 %，是合成器线程的 CPU 不够）。实测把所有玻璃的环放进一层、只模糊一次：65 → 116 帧。
// 做法：同一个容器里的玻璃，内容（中间那张 + 环）都画进一张屏幕外的图集，整张图集只模糊一次；面板位置上各放一张精灵，从图集里取自己那块、按自己的亮度调色。
//   · 每块的模糊半径不一样（跟背后亮度走）：图集统一用最小的那档，要更大半径的那块在图集里缩小画、取出来再放大，等效半径一样；
//   · 面板边上：原来是层的边缘像素往外延（Hard），现在四周是透明的，模糊完按 alpha 归一（颜色矩阵本来就先除 alpha），不会发暗、也不会混进邻居；
//   · 一页（一个 RwChrome）一张：分成两张时单独显示都是 120 帧、一起显示掉到 81–97（实测）。整页不显示时没有精灵取它，合成器就不画。
using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.UI.Composition;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    /// <summary>false = 每块玻璃各自一层（对比用）。</summary>
    internal static bool LgAtlasOn = true;
    private static float LgAtlasSigma => (LgBlurDp * 0.25f * RwDp + LgBlurPlusDp * RwDp);   // LgAdapt 能给出的最小半径
    private static float LgAtlasPad => MathF.Ceiling(3 * LgAtlasSigma) + 2;

    private sealed class GlassAtlas
    {
        public required WallStage Owner;
        public required RwChrome Rw;
        public int FitGen;
        public required ContainerVisual Root;
        public required LayerVisual Layer;
        public required CompositionVisualSurface Surf;
        public readonly List<GlassLive> Items = new();
        /// <summary>空出来的格子（尺寸一样的下一块直接用）；X / Y / Row = 当前这一行排到哪了。</summary>
        public readonly List<(Vector2 At, Vector2 Size)> Free = new();
        public float X, Y, Row;
        public CompositionSurfaceBrush? Brush;
    }
    private readonly Dictionary<RwChrome, GlassAtlas> _lgAtlas = new();
    private readonly Dictionary<string, CompositionEffectFactory> _lgAtlasFx = new();
    private CompositionEffectFactory? _lgAtlasBlur;

    private GlassAtlas LgAtlasFor(RwChrome host)
    {
        if (_lgAtlas.TryGetValue(host, out var a)) return a;
        _lgAtlasBlur ??= G.C.CreateEffectFactory(new GaussianBlurEffect { BlurAmount = LgAtlasSigma, BorderMode = EffectBorderMode.Hard, Optimization = EffectOptimization.Balanced, Source = new CompositionEffectSourceParameter("src") });
        var root = G.Container(relative: false);
        var layer = G.C.CreateLayerVisual();
        layer.Effect = _lgAtlasBlur.CreateBrush();
        root.Children.InsertAtTop(layer);
        var surf = G.C.CreateVisualSurface();
        surf.SourceVisual = root;
        return _lgAtlas[host] = new GlassAtlas { Owner = this, Rw = host, Root = root, Layer = layer, Surf = surf };
    }

    private void LgAtlasLeave(GlassLive lv)
    {
        if (lv.Atlas is not { } a) return;
        lv.Atlas = null;
        a.Items.Remove(lv);
        try
        {
            a.Layer.Children.Remove(lv.Layer);
            a.FitGen++;
            if (a.Items.Count > 0) { LgAtlasRelease(a, lv); return; }
            _lgAtlas.Remove(a.Rw);
            a.Brush?.Dispose(); a.Surf.Dispose(); a.Layer.Effect?.Dispose(); a.Layer.Dispose(); a.Root.Dispose();
        }
        catch (ObjectDisposedException) { }
    }

    private const float LgAtlasW = 2200, LgAtlasStep = 256;

    /// <summary>
    /// 只给显示着的玻璃留格子：往下滑那部分连商店一共 46 块，都留着的话图集有 3000–5000 高，整张都要模糊（收回首页只有 75–83 帧）。
    /// </summary>
    private void LgAtlasShow(GlassLive lv, bool on)
    {
        if (lv.Atlas is not { } a) return;
        if (on) LgAtlasLayout(a, lv); else LgAtlasRelease(a, lv);
    }

    private void LgAtlasRelease(GlassAtlas a, GlassLive lv)
    {
        if (lv.AtlasAt.X <= 0) return;
        a.Free.Add((lv.AtlasAt, lv.AtlasCell));
        lv.AtlasAt = Vector2.Zero;
        LgAtlasShrinkLater(a);
    }

    /// <summary>收小要重新分配图集：等 0.4 秒没有别的变化、页面也不在滑了再收，不在动画里收。</summary>
    private void LgAtlasShrinkLater(GlassAtlas a)
    {
        int gen = ++a.FitGen;
        After(400, () =>
        {
            if (a.FitGen != gen || !_lgAtlas.TryGetValue(a.Rw, out var now) || now != a) return;
            if (_lgMoveAllOn || _lgMoveNow.Contains(a.Rw)) { LgAtlasShrinkLater(a); return; }
            try { LgAtlasFit(a, shrink: true); } catch (ObjectDisposedException) { }
        });
    }

    /// <summary>
    /// 给一块玻璃找格子：先用空出来的同尺寸格子，没有就接着往后排（一行最宽 2200，隔开的距离够模糊互不串）。
    /// 已经排好的不动——往下滑时十几块卡片陆续加进来，每加一块全部重排的话图集要反复重新分配，滑到一半会顿。
    /// </summary>
    private void LgAtlasLayout(GlassAtlas a, GlassLive it)
    {
        var cell = new Vector2(MathF.Ceiling(it.Layer.Size.X * it.AtlasScale), MathF.Ceiling(it.Layer.Size.Y * it.AtlasScale));
        it.Layer.Scale = new Vector3(it.AtlasScale, it.AtlasScale, 1);
        if (it.AtlasAt.X > 0 && it.AtlasCell == cell) { LgAtlasPlace(it); return; }
        if (it.AtlasAt.X > 0) a.Free.Add((it.AtlasAt, it.AtlasCell));
        float pad = LgAtlasPad;
        int k = a.Free.FindIndex(f => f.Size.X >= cell.X && f.Size.Y >= cell.Y && f.Size.X * f.Size.Y <= cell.X * cell.Y * 1.3f);
        if (k >= 0) { it.AtlasAt = a.Free[k].At; it.AtlasCell = a.Free[k].Size; a.Free.RemoveAt(k); if (it.AtlasCell != cell) it.AtlasCell = cell; }
        else
        {
            if (a.Y == 0) { a.X = pad; a.Y = pad; }
            if (a.X > pad && a.X + cell.X + pad > LgAtlasW) { a.X = pad; a.Y += a.Row + pad; a.Row = 0; }
            it.AtlasAt = new Vector2(a.X, a.Y); it.AtlasCell = cell;
            a.X += cell.X + pad; a.Row = MathF.Max(a.Row, cell.Y);
        }
        it.Layer.Offset = new Vector3(it.AtlasAt, 0);
        LgAtlasPlace(it);
        LgAtlasFit(a);
    }

    /// <summary>图集的宽高按里面的玻璃取整到 256 的倍数；下面的卡片拆掉以后收回去。</summary>
    private static void LgAtlasFit(GlassAtlas a, bool shrink = false)
    {
        float pad = LgAtlasPad, w = 0, h = 0, last = 0;
        foreach (var i in a.Items) if (i.AtlasAt.X > 0) { w = MathF.Max(w, i.AtlasAt.X + i.AtlasCell.X); h = MathF.Max(h, i.AtlasAt.Y + i.AtlasCell.Y); last = MathF.Max(last, i.AtlasAt.Y); }
        if (h == 0) return;
        // 最下面几行整行空了：那里的空格子作废，下次从新的一行开始排
        if (!shrink && a.Surf.SourceSize.Y > 0) { }
        else if (a.Free.RemoveAll(f => f.At.Y > last) > 0 || a.Y > last) { a.Y = h + pad; a.X = pad; a.Row = 0; }
        var size = new Vector2(MathF.Ceiling((w + pad) / LgAtlasStep) * LgAtlasStep, MathF.Ceiling((h + pad) / LgAtlasStep) * LgAtlasStep);
        if (!shrink) size = Vector2.Max(size, a.Surf.SourceSize);
        if (a.Surf.SourceSize == size) return;
        a.Root.Size = size; a.Layer.Size = size; a.Surf.SourceSize = size;
    }

    private static void LgAtlasPlace(GlassLive lv)
    {
        if (lv.Show?.Brush is CompositionEffectBrush eb)
            eb.Properties.InsertMatrix3x2("T.TransformMatrix", Matrix3x2.CreateTranslation(-lv.AtlasAt) * Matrix3x2.CreateScale(1 / lv.AtlasScale));
    }

    internal static bool LgAtlasCull = true;
    /// <summary>
    /// 图集里的格子不知道自己那块面板此刻在不在屏幕上（图集在屏幕外，合成器没法替它裁）：用表达式按取画面的位置判断，
    /// 整块在屏幕外时格子不透明度 0，合成器就不画它。滑动、拖动、横向滚动每一帧都是准的，不靠 UI 线程掐时间。
    /// </summary>
    private void LgAtlasCullBind(GlassLive lv)
    {
        if (lv.Atlas == null) return;
        if (!LgAtlasCull) { lv.Layer.StopAnimation("Opacity"); lv.Layer.Opacity = 1; return; }
        var e = G.C.CreateExpressionAnimation("(f.SourceOffset.X + z.X > 0 && f.SourceOffset.X < c.X && f.SourceOffset.Y + z.Y > 0 && f.SourceOffset.Y < c.Y) ? 1 : 0");
        e.SetReferenceParameter("f", lv.Surf);
        e.SetVector2Parameter("z", lv.Surf.SourceSize);
        e.SetVector2Parameter("c", new Vector2(CsW, CsH));
        try { lv.Layer.StartAnimation("Opacity", e); }
        catch (Exception ex) { Log.Warn($"glass cull: {ex.Message}"); LgAtlasCull = false; lv.Layer.Opacity = 1; }
    }

    /// <summary>这块玻璃的调色（亮度 / 彩度量化过）和模糊档位；面板尺寸变了也从这里重排。</summary>
    private void LgAtlasSync(GlassLive lv, float lq, float cq)
    {
        if (lv.Atlas is not { } a || lv.Show == null) return;
        lv.AtlasScale = MathF.Min(1, LgAtlasSigma / MathF.Max(0.01f, LgAdapt(lq).BlurDp * RwDp));
        string key = $"{lq:0.###}|{cq:0.###}";
        if (lv.FxKey != key || lv.Show.Brush == null)
        {
            lv.FxKey = key;
            if (!_lgAtlasFx.TryGetValue(key, out var f))
            {
                var m = LgColor(lq, cq);
                m.M44 = 0; m.M54 = 1;   // 不透明：边上模糊到透明里的部分，颜色按 alpha 归一
                f = G.C.CreateEffectFactory(new ColorMatrixEffect
                {
                    ColorMatrix = m, ClampOutput = true,
                    Source = new Transform2DEffect { Name = "T", Source = new CompositionEffectSourceParameter("src"), BorderMode = EffectBorderMode.Hard, InterpolationMode = CanvasImageInterpolation.Linear },
                }, new[] { "T.TransformMatrix" });
                _lgAtlasFx[key] = f;
            }
            var old = lv.Show.Brush;
            var eb = f.CreateBrush();
            var sb = a.Brush;
            if (sb == null)
            {
                a.Brush = sb = G.C.CreateSurfaceBrush(a.Surf);
                sb.Stretch = CompositionStretch.None; sb.HorizontalAlignmentRatio = 0; sb.VerticalAlignmentRatio = 0;
            }
            eb.SetSourceParameter("src", sb);
            lv.Show.Brush = eb;
            old?.Dispose();
        }
        if (lv.Visible) LgAtlasLayout(a, lv);
    }
}
