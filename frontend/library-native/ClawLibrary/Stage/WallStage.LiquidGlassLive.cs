// 实时液态玻璃（12-04 jinyu：「做真实时的液态玻璃，先做上去之后再看怎么优化」）。
// 原来的玻璃是把壁纸像素在 Win2D 里折射一次烘成图，背景动（换图淡入、动图、Cocoon 背景、负一屏）时玻璃里的画面不跟着动。
// 现在全在合成器里每帧做：
//   · 取画面：CompositionVisualSurface 实时渲染面板下面的整屏（rw.Scene = 背景层 rw.Back + 负一屏 / 暗角层 rw.Mid；不含面板，免得自己折射自己），
//     区域 = 面板此刻在屏幕上的矩形向外扩 m（折射会取到面板外面一点）；面板所在的层在滑（负一屏推上去、切页左右滑）时取画面的位置跟着走；
// 12-04 jinyu「折射、色散对齐之前做好的液态玻璃，别偷懒」：
//   · 合成器没有逐像素位移：透镜带按深度平方分布切 5–12 圈（环形裁剪），每圈刷子的仿射变换
//     按烘图版位移图（法线 + depthEffect 方向、(1 − √(1 − x²)) × 折射量、色散 ∝ x·y）在这一圈上最小二乘拟合；
//   · 色散：红 / 绿 / 蓝各一套环，各挂在屏幕外的容器里用 VisualSurface 取画面，再由一张精灵的效果各留一个通道相加拼回 RGB；
//     （试过不行的：Composition Scenes 3D 网格不出画面；切几千块仿射小片掉到个位数帧；LayerVisual 最小值混合 / alpha 清零相加不生效）
//   · 模糊 2dp + 饱和 / 压黑：整组放进一个 LayerVisual，LayerVisual.Effect = 高斯模糊 → 颜色矩阵（LgColor，按面板背后的亮度）；
//   · 整页字色补对比的那层白 / 黑照旧盖在上面；高光和图标文字还是面板精灵自己画。
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using Windows.UI;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    /// <summary>实时玻璃开关（关了回到每次重画时烘一张图的旧做法）。</summary>
    private static bool LgLiveOn = true;
    private const float LgRingStep = 1.25f;   // 三套环（色散）时 0.75 px 一圈帧数掉到约 30，1.25 px 看不出台阶

    internal static bool LgDbgTrackAll;   // 自测：藏着的也跟（原来的做法），对比帧数用
    private sealed class GlassLive
    {
        public required ContainerVisual Root;
        /// <summary>装「中间那张 + 环」的容器：单独一层时是带效果的 LayerVisual；进图集时是图集里的一格。</summary>
        public required ContainerVisual Layer;
        /// <summary>进图集时（LgAtlasOn）：面板位置上取图集那一格的精灵，和在图集里的位置 / 缩放。</summary>
        public GlassAtlas? Atlas;
        public SpriteVisual? Show;
        /// <summary>不带变换的取画面刷子，整块玻璃的环和中间那张共用一个（LgShareBrush）。</summary>
        public CompositionSurfaceBrush? Plain;
        /// <summary>大面板的两套环：完整的，和滑动时用的（LgMoving）。</summary>
        public ContainerVisual? Full, Lite;
        public bool LiteNow;
        public Vector2 AtlasAt, AtlasCell;
        public float AtlasScale = 1;
        /// <summary>显示 / 藏起来；图集里的那一格跟着，藏着的不画。</summary>
        public bool Visible { get => Root.IsVisible; set { Root.IsVisible = value; if (Atlas != null) { Layer.IsVisible = value; Atlas.Owner.LgAtlasShow(this, value); } Track(value); } }
        /// <summary>
        /// 跟着面板位置走的表达式（取画面位置、图集里裁不裁）：藏着的停掉。藏着的不画，但表达式照样每帧重算——
        /// 往下滑那部分连商店四十多块，收回首页时白算三十多块。
        /// </summary>
        public Action? Bind;
        private bool _tracking;
        public void Track(bool on)
        {
            if (LgDbgTrackAll) on = true;
            if (on == _tracking || Bind == null) return;
            _tracking = on;
            if (on) { Bind(); return; }
            Surf.StopAnimation("SourceOffset"); Pos?.StopAnimation("o");
            if (Atlas != null) Layer.StopAnimation("Opacity");
        }
        public void Rebind() { _tracking = false; Track(Root.IsVisible); }
        public required CompositionVisualSurface Surf;
        public required SpriteVisual Tint;
        public string RingKey = "", FxKey = "", SrcKey = "";
        public readonly List<IDisposable> Extra = new();
        /// <summary>共用全屏取画面时：这块玻璃取画面区域的左上角在 rw.Scene 里的位置（属性 o，跟着面板所在层动）。</summary>
        public CompositionPropertySet? Pos;
        public CompositionVisualSurface? Shared;
        /// <summary>12-12 加了额外模糊的玻璃（快捷面板）：模糊可动画，Base = 跟胶囊一样的模糊，Full = 再加 ExtraBlur（像素）。</summary>
        public float BlurBasePx, BlurFullPx;
    }

    /// <summary>
    /// 12-04：每个 rw 只对背景（rw.Scene）整屏取一次画面，所有玻璃面板的环共用（刷子的平移跟着面板位置用表达式动）；
    /// false = 每块面板各取一次自己那块。12-04 在动态横幅上实测：共用整屏 32 帧、各取各的 47 帧（整屏取画面面积大得多）——默认关。
    /// </summary>
    internal static bool LgSharedOn = false;
    private readonly Dictionary<RwChrome, CompositionVisualSurface> _lgShared = new();

    private CompositionVisualSurface LgSharedSurf(RwChrome rw)
    {
        foreach (var k in _lgShared.Keys.Where(k => k.Disposed).ToList()) { try { _lgShared[k].Dispose(); } catch (ObjectDisposedException) { } _lgShared.Remove(k); }
        if (_lgShared.TryGetValue(rw, out var s)) return s;
        s = G.C.CreateVisualSurface();
        s.SourceVisual = rw.Scene ?? rw.Back;
        s.SourceOffset = Vector2.Zero;
        s.SourceSize = new Vector2(CsW, CsH);
        _lgShared[rw] = s;
        return s;
    }

    /// <summary>环 / 中间那张的取画面刷子：M 把「面板取画面区域」坐标（左上 = 面板 − m）变到精灵坐标。</summary>
    private CompositionSurfaceBrush LgSrcBrush(GlassLive lv, Matrix3x2 M)
    {
        var b = G.C.CreateSurfaceBrush(lv.Shared != null ? lv.Shared : lv.Surf);
        b.Stretch = CompositionStretch.None;
        b.HorizontalAlignmentRatio = 0;
        b.VerticalAlignmentRatio = 0;
        if (lv.Shared == null || lv.Pos == null) { b.TransformMatrix = M; return b; }
        lv.Pos.TryGetVector2("o", out var o);
        b.TransformMatrix = Matrix3x2.CreateTranslation(-o) * M;
        var e = G.C.CreateExpressionAnimation("Matrix3x2.CreateTranslation(-ps.o) * M");
        e.SetReferenceParameter("ps", lv.Pos);
        e.SetMatrix3x2Parameter("M", M);
        b.StartAnimation("TransformMatrix", e);
        return b;
    }

    private readonly Dictionary<string, CompositionEffectFactory> _lgFx = new();
    private CompositionEffectFactory? _lgRgbFx, _lgRingFx;

    /// <summary>
    /// 12-05 往下滑卡顿：三通道原来是三套环各画进一张屏外图、再拼回 RGB（一块面板 3 张屏外图 + 3 ×（1 + 5–12）个精灵）。
    /// 合成器的开销主要按精灵 / 中间图的个数走（实测：拆成更多更小的精灵反而更慢）。改成每圈一个精灵：它的效果同时取红 / 绿 / 蓝三个位移的画面、
    /// 各留一个通道相加，再乘这一圈的遮罩——每个像素算出来的值和原来先分通道画、再拼起来一样，精灵数少三倍、不要屏外图。
    /// false = 回到三套屏外图（对比用）。
    /// </summary>
    internal static bool LgRingFusedOn = true;
    /// <summary>
    /// 12-05 滑回去第一帧顿 120 ms：停着不动时合成器把玻璃的中间图收回去，一动全部重新分配。
    /// 本想整块面板一个效果（只取一次画面），但合成器一个效果最多 4 个输入（设备上 5 个就报参数错误），同一个输入也不能在效果树里用两次，做不到。
    /// 退一步：每圈还是一个精灵，但三个取画面刷子不带变换（直接就是取到的那张图），每通道的仿射放进效果里（Transform2D）——看合成器能不能省掉每个刷子的中间图。
    /// </summary>
    internal static bool LgRingT2DOn = true;
    private CompositionEffectFactory? _lgRingT2DFx;
    /// <summary>同心环按位移场拟合 + 红绿蓝三套（色散）；false = 旧的单套往中心缩。</summary>
    private static bool LgRgbOn = true;
    /// <summary>自测用：0 正常，1 不模糊，2 不加层效果。</summary>
    internal static int LgDbgFx;
    /// <summary>自测用：只画中间那张、不画环带（量环带的开销）。</summary>
    internal static bool LgDbgNoRings;
    /// <summary>短边至少这么大才做三套色散（顶栏 112、成就面板做；74 的小圆按钮不做）。</summary>
    internal static float LgRgbMinSide = 100;

    internal static bool LgTraceSync;
    private void LgSyncLive(GlassLayer g, SpriteVisual panel, ContainerVisual host, RwChrome rw)
    {
        var p = g.P;
        if (LgTraceSync) Log.Info($"lg sync {p.W:0}x{p.H:0} at {p.X:0},{p.Y:0} new={g.Live == null}");
        float mn = g.LensMin > 0 ? g.LensMin : MathF.Min(p.W, p.H), lensH = LgLensHeightFrac * mn / 2, amount = LgLensAmountFrac * mn;
        // 12-11 实验 recbigcap：放大的胶囊额外加模糊（RwBigCapBlurDp），取样边多留 3 倍模糊半径，免得边上发暗
        float xb = g.ExtraBlur > 0 ? g.ExtraBlur : RwBigCap && g.Src != null && ReferenceEquals(g.Src, RwBigCapSrc) ? RwBigCapBlurDp : 0;
        float m = MathF.Ceiling(amount * (1 + 0.6f * LgDispersion) + 8 + 3 * xb * RwDp);
        var lv = g.Live;
        bool atlas = LgAtlasOn && LgRgbOn && !LgSharedOn && LgDbgFx == 0 && xb <= 0 && g.Src == null;
        if (lv != null && (lv.Root.Parent != host || (lv.Atlas != null) != atlas || (lv.Atlas != null && lv.Atlas.Rw != rw))) { LgDropLive(g); lv = null; }
        if (lv == null)
        {
            var root = G.Container(relative: false);
            ContainerVisual layer = atlas ? G.Container(relative: false) : G.C.CreateLayerVisual();
            var show = atlas ? G.Sprite(null!, relative: false) : null;
            var surf = G.C.CreateVisualSurface();
            var tint = G.Sprite(G.Solid(Color.FromArgb(0, 0, 0, 0)), relative: false);
            root.Children.InsertAtTop(show ?? layer);
            root.Children.InsertAtTop(tint);
            lv = new GlassLive { Root = root, Layer = layer, Surf = surf, Tint = tint, Show = show, LiteNow = _lgMoveAllOn || _lgMoveNow.Contains(rw) };
            if (atlas) { lv.Atlas = LgAtlasFor(rw); lv.Atlas.Items.Add(lv); lv.Atlas.Layer.Children.InsertAtTop(layer); }
            g.Live = lv;
            if (_lgNewHidden) root.IsVisible = false;
            // 放在面板正下方（原来底图层的位置）
            host.Children.InsertBelow(root, panel);
        }
        var src = g.Src ?? rw.Scene ?? rw.Back;
        bool shared = LgSharedOn && LgRgbOn && g.Src == null;
        lv.Shared = shared ? LgSharedSurf(rw) : null;
        lv.Surf.SourceVisual = shared ? null : src;
        lv.Surf.SourceSize = new Vector2(p.W + 2 * m, p.H + 2 * m);
        if (lv.Pos == null) { lv.Pos = G.C.CreatePropertySet(); lv.Pos.InsertVector2("o", Vector2.Zero); }

        var size = new Vector2(p.W, p.H);
        lv.Root.Size = size; lv.Layer.Size = size; lv.Tint.Size = size;
        if (lv.Show != null) lv.Show.Size = size;
        var clipGeo = G.C.CreateRoundedRectangleGeometry();
        clipGeo.Size = size;
        clipGeo.CornerRadius = new Vector2(p.R);
        lv.Root.Clip = LgRectClipOn ? LgRoundClip(p, 0) : G.C.CreateGeometricClip(clipGeo);

        string ringKey = $"{p.W:0.#}x{p.H:0.#}r{p.R:0.#}l{mn:0.#}m{m}{(LgRgbOn ? "rgb" + LgRgbMinSide : "")}{(shared ? "s" + lv.Shared!.GetHashCode() : "")}{(LgDbgNoRings ? "nr" : "")}{(LgRingNestedOn ? "n" : LgRingMaskOn ? "k" : "c")}{(LgRingFusedOn ? "f" : "")}{(LgRingT2DOn ? "t" : "")}{(LgSmallT2DOn ? "o" : "")}{(LgShareBrush ? "h" : "")}M{LgRingMax}{(LgRingCutsOn ? "c" : "")}/{(LgMoveLiteOn ? LgMoveRings : 0)}{(LgPairOn ? "2" : "")}{(LgCenterPlainOn ? "p" : "")}{(LgRingStripsOn ? "s" : "")}";
        if (lv.RingKey != ringKey)
        {
            lv.RingKey = ringKey;
            lv.Full = lv.Lite = null;
            foreach (var old in lv.Layer.Children.ToList()) { lv.Layer.Children.Remove(old); LgDisposeTree(old); } foreach (var x in lv.Extra) x.Dispose(); lv.Extra.Clear();
            {
                if (LgRgbOn) try { LgRingsRgb(lv, p, m, lensH, amount, MathF.Min(p.W, p.H) >= LgRgbMinSide, g.Raster > 0 ? g.Raster : 1); }
                    catch (Exception ex)
                    {
                        Log.Warn($"liquid glass rgb rings: {ex.Message}");
                        LgRgbOn = false;
                        foreach (var old in lv.Layer.Children.ToList()) { lv.Layer.Children.Remove(old); LgDisposeTree(old); } foreach (var x in lv.Extra) x.Dispose(); lv.Extra.Clear();
                    }
                if (!LgRgbOn) LgRings(lv, p, m, lensH, amount);
            }
        }

        // 模糊 + 饱和 / 压黑：按面板背后的亮度、彩度（量化一下，工厂按键复用）
        float lq = MathF.Round(g.Lum * 40) / 40, cq = MathF.Round(g.Chroma * 40) / 40;
        string fxKey = $"{lq:0.###}|{cq:0.###}|{LgDbgFx}|{xb:0.#}";
        if (lv.Layer is not LayerVisual own) LgAtlasSync(lv, lq, cq);
        else if (LgDbgFx == 2) { lv.FxKey = fxKey; own.Effect = null; }
        else if (lv.FxKey != fxKey || own.Effect == null)
        {
            lv.FxKey = fxKey;
            if (!_lgFx.TryGetValue(fxKey, out var f))
            {
                var fx = new ColorMatrixEffect
                {
                    ColorMatrix = LgColor(lq, cq),
                    ClampOutput = true,
                    Source = LgDbgFx == 1 ? new CompositionEffectSourceParameter("src") : new GaussianBlurEffect { Name = "Blur", BlurAmount = MathF.Max(0.01f, (LgAdapt(lq).BlurDp + xb) * RwDp), BorderMode = EffectBorderMode.Hard, Optimization = EffectOptimization.Balanced, Source = new CompositionEffectSourceParameter("src") },
                };
                f = xb > 0 && LgDbgFx == 0 ? G.C.CreateEffectFactory(fx, new[] { "Blur.BlurAmount" }) : G.C.CreateEffectFactory(fx);
                _lgFx[fxKey] = f;
            }
            own.Effect = f.CreateBrush();
        }
        lv.BlurBasePx = xb > 0 ? MathF.Max(0.01f, LgAdapt(lq).BlurDp * RwDp) : 0;
        lv.BlurFullPx = xb > 0 ? MathF.Max(0.01f, (LgAdapt(lq).BlurDp + xb) * RwDp) : 0;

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
        lv.Bind = () => { LgBindSource(lv, panel, host, src, new Vector2(d.X, d.Y) - new Vector2(m)); LgAtlasCullBind(lv); };
        lv.Rebind();
        lv.Visible = !_lgNewHidden || lv.Root.IsVisible;
    }
    /// <summary>往下滑那部分画卡片时开着：新玻璃先藏着，由 HdCull 按在不在屏幕上决定显不显（不然屏幕外的几十块先都占上图集）。</summary>
    private bool _lgNewHidden;

    /// <summary>
    /// 取画面的位置 = 面板此刻在取画面根（rw.Scene）坐标里的位置 − m：面板偏移 + 它所在各层的偏移（负一屏把首页内容推上去、切页左右滑都跟着）。
    /// </summary>
    private void LgBindSource(GlassLive lv, Visual panel, ContainerVisual host, Visual src, Vector2 baseOff)
    {
        // 面板这边往上：host、host 的父…直到碰到取画面根的祖先
        var srcUp = new List<Visual>();
        for (Visual? v = src; v != null; v = v.Parent) srcUp.Add(v);
        var chain = new List<Visual>();
        Visual? common = null;
        for (Visual? v = host; v != null; v = v.Parent)
        {
            if (srcUp.Contains(v)) { common = v; break; }
            chain.Add(v);
        }
        if (common == null) { lv.Surf.StopAnimation("SourceOffset"); lv.Surf.SourceOffset = baseOff; lv.Pos?.StopAnimation("o"); lv.Pos?.InsertVector2("o", baseOff); return; }
        // 取画面根那边到公共祖先的偏移（都是固定的）
        var srcOff = Vector2.Zero;
        foreach (var v in srcUp) { if (v == common) break; srcOff += new Vector2(v.Offset.X, v.Offset.Y); }
        string key = string.Join(",", chain.Select(v => v.GetHashCode()));
        var expr = "s.Offset.XY + b";
        for (int i = 0; i < chain.Count; i++) expr += $" + h{i}.Offset.XY";
        var e = G.C.CreateExpressionAnimation(expr);
        e.SetReferenceParameter("s", panel);
        e.SetVector2Parameter("b", baseOff - srcOff);
        for (int i = 0; i < chain.Count; i++) e.SetReferenceParameter($"h{i}", chain[i]);
        try
        {
            if (lv.Shared != null && lv.Pos != null) lv.Pos.StartAnimation("o", e);
            else lv.Surf.StartAnimation("SourceOffset", e);
            lv.SrcKey = key;
        }
        catch (Exception ex)
        {
            Log.Warn($"liquid glass source anim: {ex.Message}");
            var o = new Vector2(panel.Offset.X, panel.Offset.Y) + baseOff - srcOff;
            foreach (var v in chain) o += new Vector2(v.Offset.X, v.Offset.Y);
            lv.Surf.SourceOffset = o;
            lv.Pos?.InsertVector2("o", o);
        }
    }

    // ---------------- 位移场 ----------------

    /// <summary>烘图版位移图在面板内一点 q（相对中心）的取样偏移和色散错位（设计 px）。</summary>
    private static (Vector2 Off, Vector2 Dsp) LgOffAt(Vector2 q, Vector2 hs, float r, float grR, float lensH, float amount)
    {
        float sd = MathF.Min(LgSd(q, hs, r), 0);
        var off = Vector2.Zero;
        if (-sd < lensH)
        {
            float x = 1 + sd / lensH;
            float d = (1 - MathF.Sqrt(MathF.Max(0, 1 - x * x))) * amount;
            var n = LgGrad(q, hs, grR) + (q.LengthSquared() > 1e-8f ? Vector2.Normalize(q) : Vector2.Zero);   // depthEffect
            if (n.LengthSquared() > 1e-8f) n = Vector2.Normalize(n);
            off = -d * n;   // 往里取样
        }
        var dsp = LgDispersion * off * (q.X * q.Y / (hs.X * hs.Y)) * 0.6f;
        return (off, dsp);
    }

    /// <summary>u ≈ v·A + t 的最小二乘（四点），返回 System.Numerics 行向量约定的矩阵。</summary>
    private static bool LgFitAffine(Vector2[] v, Vector2[] u, out Matrix3x2 S)
    {
        // 正规方程：[Σxx Σxy Σx; Σxy Σyy Σy; Σx Σy n]
        double sxx = 0, sxy = 0, syy = 0, sx = 0, sy = 0, n = v.Length;
        double ux = 0, uxx = 0, uxy = 0, vy0 = 0, vyx = 0, vyy = 0;
        for (int k = 0; k < v.Length; k++)
        {
            double x = v[k].X, y = v[k].Y;
            sxx += x * x; sxy += x * y; syy += y * y; sx += x; sy += y;
            uxx += x * u[k].X; uxy += y * u[k].X; ux += u[k].X;
            vyx += x * u[k].Y; vyy += y * u[k].Y; vy0 += u[k].Y;
        }
        double det = sxx * (syy * n - sy * sy) - sxy * (sxy * n - sy * sx) + sx * (sxy * sy - syy * sx);
        S = Matrix3x2.Identity;
        if (Math.Abs(det) < 1e-9) return false;
        (double, double, double) Solve(double b0, double b1, double b2)
        {
            double d0 = b0 * (syy * n - sy * sy) - sxy * (b1 * n - sy * b2) + sx * (b1 * sy - syy * b2);
            double d1 = sxx * (b1 * n - sy * b2) - b0 * (sxy * n - sy * sx) + sx * (sxy * b2 - b1 * sx);
            double d2 = sxx * (syy * b2 - b1 * sy) - sxy * (sxy * b2 - b1 * sx) + b0 * (sxy * sy - syy * sx);
            return (d0 / det, d1 / det, d2 / det);
        }
        var (a11, a21, tx) = Solve(uxx, uxy, ux);   // u.X = a11·x + a21·y + tx
        var (a12, a22, ty) = Solve(vyx, vyy, vy0);
        S = new Matrix3x2((float)a11, (float)a12, (float)a21, (float)a22, (float)tx, (float)ty);
        return true;
    }

    private static void LgDisposeTree(Visual v)
    {
        if (v is ContainerVisual c) foreach (var ch in c.Children.ToList()) LgDisposeTree(ch);
        if (v is LayerVisual l) l.Effect?.Dispose();
        v.Dispose();
    }


    // ---------------- 同心环 × 红绿蓝（拟合烘图版位移场） ----------------

    /// <summary>
    /// 12-04 jinyu「折射、色散对齐之前做好的液态玻璃，别偷懒」：透镜带按深度平方分布切 5–12 圈，每圈一张精灵（环形裁剪，只画自己那一圈），
    /// 刷子的仿射变换 = 用这一圈上下沿和中线一圈取样点，对烘图版位移图（法线 + depthEffect 方向、(1 − √(1 − x²)) 偏移、色散 ∝ x·y）最小二乘拟合出来的；
    /// 红 / 绿 / 蓝各一套（色散：红 +、蓝 − 错位），三套各在屏幕外取画面，一张精灵的效果各留一个通道相加拼回 RGB。
    /// </summary>
    private sealed class LgRingSet
    {
        public Matrix3x2?[,] M = null!; public CompositionPath[] Path = null!;
        public CompositionDrawingSurface[] Mask = null!;
        /// <summary>每圈外沿 / 内沿离面板边的距离（设计 px）。</summary>
        public float[] T0 = null!, TI = null!;
    }

    /// <summary>
    /// 12-05 往下滑卡顿：环带原来用路径裁剪（CompositionGeometricClip），合成器每圈都要先画进一张中间图再按路径裁，
    /// 一块三通道面板就是 3 × 5–12 张中间图，滑动时每帧重来（实测关掉环带：滑上去 48 → 77 帧，最长一帧 83 → 25 ms）。
    /// 改成遮罩刷子：同一个环形按屏幕像素画成一张遮罩图（抗锯齿和路径裁剪一样），环带精灵 = 取画面刷子 × 遮罩，一次画完，不要中间图。
    /// 形状、位移、色散都不变。false = 回到路径裁剪（对比用）。
    /// </summary>
    internal static bool LgRingMaskOn = true;
    /// <summary>
    /// 12-05 实测：环带的开销主要在「每圈一个带效果 / 裁剪的精灵」——合成器每个都要单独起一张中间图（遮罩刷子、路径裁剪都一样；
    /// 拆成四条小矩形精灵反而更慢：数量翻四倍）。改成从外往里一圈圈叠：每圈是整块、只用圆角矩形裁剪（RectangleClip，合成器直接在着色器里裁，不要中间图）
    /// 裁在这一圈的外沿，里面一圈盖在上面；最后中间那张盖在最上面、裁在最里一圈的内沿。每个点最后露出来的正好是它所在那一圈，和环形裁剪的结果一样。
    /// </summary>
    internal static bool LgRingNestedOn = false;   // 实测比遮罩慢（55 vs 60 帧），留作对比
    private readonly Dictionary<string, LgRingSet> _lgRingSets = new();

    private void LgRingsRgb(GlassLive lv, (float X, float Y, float W, float H, float R, int Kind) p, float m, float lensH, float amount, bool rgb, float R, bool lite = false)
    {
        var hs = new Vector2(p.W / 2, p.H / 2);
        float r = MathF.Min(p.R, MathF.Min(hs.X, hs.Y)), grR = LgGradRadius(p.R, hs);
        var cuts = LgCuts(lensH, lite);
        int n = cuts.Length;
        var size = new Vector2(p.W, p.H);
        // 等深线上的取样点（相对中心）
        Vector2[] Contour(float t, int perCorner, float edgeStep)
        {
            var pts = new List<Vector2>();
            float mr = MathF.Max(r, t), rr = MathF.Max(r - t, 0);
            for (int c = 0; c < 4; c++)
            {
                float sx = c is 0 or 1 ? 1 : -1, sy = c is 1 or 2 ? 1 : -1, a0 = -MathF.PI / 2 + c * MathF.PI / 2;
                var cc = new Vector2(sx * (hs.X - mr), sy * (hs.Y - mr));
                for (int k = 0; k <= perCorner; k++) { float th = a0 + MathF.PI / 2 * k / perCorner; pts.Add(cc + rr * new Vector2(MathF.Cos(th), MathF.Sin(th))); }
                var from = pts[^1];
                int c2 = (c + 1) % 4;
                float sx2 = c2 is 0 or 1 ? 1 : -1, sy2 = c2 is 1 or 2 ? 1 : -1, a2 = -MathF.PI / 2 + c2 * MathF.PI / 2;
                var to = new Vector2(sx2 * (hs.X - mr), sy2 * (hs.Y - mr)) + rr * new Vector2(MathF.Cos(a2), MathF.Sin(a2));
                int e = (int)MathF.Ceiling(Vector2.Distance(from, to) / edgeStep);
                for (int k = 1; k < e; k++) pts.Add(Vector2.Lerp(from, to, k / (float)e));
            }
            return pts.ToArray();
        }
        // 环带的裁剪形状和每圈每通道拟合出的仿射只跟面板尺寸有关：同尺寸的面板（往下滑那部分的一排排卡片）共用一份，不再每块现算
        string ck = $"{p.W:0.##}x{p.H:0.##}r{p.R:0.##}m{m:0.##}l{lensH:0.###}a{amount:0.###}n{n}{(LgRingCutsOn && !lite ? "c" : "")}R{R:0.###}";
        if (!_lgRingSets.TryGetValue(ck, out var set))
        {
            int mw = Math.Max(1, (int)MathF.Ceiling(p.W * R)), mh = Math.Max(1, (int)MathF.Ceiling(p.H * R));
            set = new LgRingSet { M = new Matrix3x2?[3, n], Path = new CompositionPath[n], Mask = new CompositionDrawingSurface[n], T0 = new float[n], TI = new float[n] };
            for (int i = 0; i < n; i++)
            {
                float t0 = i == 0 ? 0 : lensH * cuts[i - 1], t1 = lensH * cuts[i];
                for (int ch = 0; ch < 3; ch++)
                {
                    var vs = new List<Vector2>(); var us = new List<Vector2>();
                    foreach (float t in new[] { t0 + 0.02f, t0 + (t1 - t0) * 0.33f, t0 + (t1 - t0) * 0.67f, t1 - 0.02f })
                        foreach (var q in Contour(t, 6, 24))
                        {
                            var (off, dsp) = LgOffAt(q, hs, r, grR, lensH, amount);
                            vs.Add(q + hs);
                            us.Add(q + hs + off + (ch == 0 ? dsp : ch == 2 ? -dsp : Vector2.Zero) + new Vector2(m));
                        }
                    if (LgFitAffine(vs.ToArray(), us.ToArray(), out var S) && Matrix3x2.Invert(S, out var M)) set.M[ch, i] = M;
                }
                // 环形：外沿 t0（最外圈放到面板外 2 px，面板边的抗锯齿交给 Root 的圆角裁剪），内沿 t1 再往里 0.5 px 和下一圈搭一点
                float ti = MathF.Min(t1 + 0.5f, MathF.Min(hs.X, hs.Y) - 0.5f);
                using var outer = i == 0
                    ? CanvasGeometry.CreateRectangle(G.Device, -2, -2, p.W + 4, p.H + 4)
                    : CanvasGeometry.CreateRoundedRectangle(G.Device, t0, t0, p.W - 2 * t0, p.H - 2 * t0, MathF.Max(0, p.R - t0), MathF.Max(0, p.R - t0));
                using var inner = CanvasGeometry.CreateRoundedRectangle(G.Device, ti, ti, p.W - 2 * ti, p.H - 2 * ti, MathF.Max(0, p.R - ti), MathF.Max(0, p.R - ti));
                var ring = outer.CombineWith(inner, Matrix3x2.Identity, CanvasGeometryCombine.Exclude);
                set.Path[i] = new CompositionPath(ring);
                // 同一个环形画成遮罩图（按屏幕像素，抗锯齿和路径裁剪一样）；遮罩刷子拉满精灵（精灵就是面板大小）
                var ms = G.Surface(mw, mh);
                using (var ds = CanvasComposition.CreateDrawingSession(ms))
                {
                    ds.Clear(Color.FromArgb(0, 0, 0, 0));
                    ds.Antialiasing = CanvasAntialiasing.Antialiased;
                    ds.Transform = Matrix3x2.CreateScale(mw / p.W, mh / p.H);
                    ds.FillGeometry(ring, Color.FromArgb(255, 255, 255, 255));
                }
                set.Mask[i] = ms;
                set.T0[i] = i == 0 ? 0 : t0; set.TI[i] = ti;
            }
            _lgRingSets[ck] = set;
        }
        // 三套环各放在一个看不见的容器里（挂在屏幕外，只拿来取画面），再由一张精灵用一个效果把三张取到的画面各留一个通道、相加拼回 RGB。
        // （LayerVisual 的最小值混合、预乘 alpha 清零相加在合成器里都不生效，12-04 设备上试过）
        // 小面板（短边 < LgRgbMinSide）色散只有一两个像素，只画一套（绿通道那套位移，直接画在玻璃层里），省掉三次屏外取画面
        if (rgb && LgRingT2DOn && LgRingMaskOn && !LgRingNestedOn && lv.Shared == null)
        {
            try
            {
                var box = G.Container(relative: false);
                box.Size = size;
                LgRingsT2D(lv, set, n, size, m, p.R, box, center: !lite);
                lv.Layer.Children.InsertAtTop(box);
                if (lite) { lv.Lite = box; return; }
                lv.Full = box;
                if (LgMoveLiteOn && n > LgMoveRings) { LgRingsRgb(lv, p, m, lensH, amount, rgb, R, lite: true); LgUseLite(lv, lv.LiteNow); }
                return;
            }
            catch (Exception ex)
            {
                Log.Warn($"liquid glass t2d rings: {ex.Message}");
                LgRingT2DOn = false;
                foreach (var old in lv.Layer.Children.ToList()) { lv.Layer.Children.Remove(old); LgDisposeTree(old); }
            }
        }
        if (rgb && LgRingFusedOn && LgRingMaskOn && !LgRingNestedOn)
        {
            try { LgRingsFused(lv, set, n, size, m); return; }
            catch (Exception ex)
            {
                Log.Warn($"liquid glass fused rings: {ex.Message}");
                LgRingFusedOn = false;
                foreach (var old in lv.Layer.Children.ToList()) { lv.Layer.Children.Remove(old); LgDisposeTree(old); }
            }
        }
        // 12-22：小圆按钮（只画一套的）也走效果里做位移的画法，见 LgRingsT2DOne
        if (!rgb && LgRingT2DOn && LgSmallT2DOn && LgRingMaskOn && !LgRingNestedOn && lv.Shared == null)
        {
            try { LgRingsT2DOne(lv, set, n, size, m); return; }
            catch (Exception ex)
            {
                Log.Warn($"liquid glass small rings: {ex.Message}");
                LgSmallT2DOn = false;
                foreach (var old in lv.Layer.Children.ToList()) { lv.Layer.Children.Remove(old); LgDisposeTree(old); }
            }
        }
        var holder = G.Container(relative: false);
        holder.Offset = new Vector3(-40000, 0, 0);
        if (rgb) lv.Layer.Children.InsertAtBottom(holder);
        var chSurf = new CompositionVisualSurface[3];
        for (int ch = rgb ? 0 : 1; ch < (rgb ? 3 : 2); ch++)
        {
            ContainerVisual box = lv.Layer;
            if (rgb)
            {
                box = G.Container(relative: false);
                box.Size = size;
                holder.Children.InsertAtTop(box);
                var vsf = G.C.CreateVisualSurface();
                vsf.SourceVisual = box;
                vsf.SourceOffset = Vector2.Zero;
                vsf.SourceSize = size;
                chSurf[ch] = vsf;
                lv.Extra.Add(vsf);
            }
            // 中间不偏移的一整张垫底（每个通道只画一次整块），环带只画自己那一圈（环形裁剪，不再一圈圈整块叠画）
            var cb = LgSrcBrush(lv, Matrix3x2.CreateTranslation(-m, -m));
            var center = G.Sprite(cb, relative: false);
            center.Size = size;
            box.Children.InsertAtTop(center);
            // 叠圈画法：中间那张最后盖在最上面，裁在最里一圈的内沿
            if (LgRingNestedOn && !LgDbgNoRings) { int last = n - 1; while (last > 0 && set.M[ch, last] == null) last--; center.Clip = LgRoundClip(p, set.TI[last]); }
            for (int i = 0; i < n && !LgDbgNoRings; i++)
            {
                if (set.M[ch, i] is not { } M) continue;
                var b = LgSrcBrush(lv, M);
                SpriteVisual s;
                if (LgRingNestedOn)
                {
                    s = G.Sprite(b, relative: false);
                    s.Size = size;
                    if (i > 0) s.Clip = LgRoundClip(p, set.T0[i]);
                    box.Children.InsertAtTop(s);
                    continue;
                }
                if (LgRingMaskOn)
                {
                    var mb = G.C.CreateSurfaceBrush(set.Mask[i]);
                    mb.Stretch = CompositionStretch.Fill;
                    var mk = G.C.CreateMaskBrush();
                    mk.Source = b;
                    mk.Mask = mb;
                    s = G.Sprite(mk, relative: false);
                    s.Size = size;
                }
                else
                {
                    s = G.Sprite(b, relative: false);
                    s.Size = size;
                    s.Clip = G.C.CreateGeometricClip(G.C.CreatePathGeometry(set.Path[i]));
                }
                box.Children.InsertAtTop(s);
            }
            if (LgRingNestedOn && !LgDbgNoRings) { box.Children.Remove(center); box.Children.InsertAtTop(center); }
        }
        if (!rgb) { holder.Dispose(); return; }
        if (_lgRgbFx == null)
        {
            static ColorMatrixEffect Keep(int c, string src) => new()
            {
                ColorMatrix = new Matrix5x4 { M11 = c == 0 ? 1 : 0, M22 = c == 1 ? 1 : 0, M33 = c == 2 ? 1 : 0, M44 = 1 },   // alpha 都留 1：三张相加后 alpha 截到 1，颜色正好是 (r, g, b)
                Source = new CompositionEffectSourceParameter(src),
            };
            var rg = new ArithmeticCompositeEffect { Source1 = Keep(0, "r"), Source2 = Keep(1, "g"), MultiplyAmount = 0, Source1Amount = 1, Source2Amount = 1, Offset = 0, ClampOutput = true };
            var rgbFx = new ArithmeticCompositeEffect { Source1 = rg, Source2 = Keep(2, "b"), MultiplyAmount = 0, Source1Amount = 1, Source2Amount = 1, Offset = 0, ClampOutput = true };
            _lgRgbFx = G.C.CreateEffectFactory(rgbFx);
        }
        var eb = _lgRgbFx.CreateBrush();
        string[] names = { "r", "g", "b" };
        for (int ch = 0; ch < 3; ch++)
        {
            var sb = G.C.CreateSurfaceBrush(chSurf[ch]);
            sb.Stretch = CompositionStretch.None; sb.HorizontalAlignmentRatio = 0; sb.VerticalAlignmentRatio = 0;
            eb.SetSourceParameter(names[ch], sb);
        }
        var show = G.Sprite(eb, relative: false);
        show.Size = size;
        lv.Layer.Children.InsertAtTop(show);
    }


    /// <summary>一圈一个精灵：红 / 绿 / 蓝三个位移的取画面刷子各留一个通道相加，再乘这一圈的环形遮罩（见 LgRingFusedOn）。</summary>
    private void LgRingsFused(GlassLive lv, LgRingSet set, int n, Vector2 size, float m)
    {
        if (_lgRingFx == null)
        {
            static ColorMatrixEffect Keep(int c, string src) => new()
            {
                ColorMatrix = new Matrix5x4 { M11 = c == 0 ? 1 : 0, M22 = c == 1 ? 1 : 0, M33 = c == 2 ? 1 : 0, M44 = 1 },
                Source = new CompositionEffectSourceParameter(src),
            };
            var rg = new ArithmeticCompositeEffect { Source1 = Keep(0, "r"), Source2 = Keep(1, "g"), MultiplyAmount = 0, Source1Amount = 1, Source2Amount = 1, Offset = 0, ClampOutput = true };
            var rgbFx = new ArithmeticCompositeEffect { Source1 = rg, Source2 = Keep(2, "b"), MultiplyAmount = 0, Source1Amount = 1, Source2Amount = 1, Offset = 0, ClampOutput = true };
            var masked = new AlphaMaskEffect { Source = rgbFx, AlphaMask = new CompositionEffectSourceParameter("mask") };
            _lgRingFx = G.C.CreateEffectFactory(masked);
        }
        // 中间不偏移：三个通道是同一个变换，直接一张
        LgCenter(lv, size, m);
        string[] names = { "r", "g", "b" };
        for (int i = 0; i < n && !LgDbgNoRings; i++)
        {
            if (set.M[0, i] is not { } M0 || set.M[1, i] is not { } M1 || set.M[2, i] is not { } M2) continue;
            var eb = _lgRingFx.CreateBrush();
            var ms = new[] { M0, M1, M2 };
            for (int ch = 0; ch < 3; ch++) eb.SetSourceParameter(names[ch], LgSrcBrush(lv, ms[ch]));
            var mb = G.C.CreateSurfaceBrush(set.Mask[i]);
            mb.Stretch = CompositionStretch.Fill;
            eb.SetSourceParameter("mask", mb);
            var s = G.Sprite(eb, relative: false);
            s.Size = size;
            lv.Layer.Children.InsertAtTop(s);
        }
    }

    /// <summary>一圈一个精灵，位移放在效果里做（见 LgRingT2DOn）。</summary>
    /// <summary>
    /// 12-05：每圈的精灵原来铺满整块面板、靠遮罩挖掉中间——GPU 每圈都把整块面板算一遍（三次取样 + 遮罩），一块面板十几遍。
    /// 一圈只落在面板边上那一条（加四角的圆角那块）：拆成上 / 下 / 左 / 右四条精灵，各自只盖这一圈可能出现的范围（外沿 t0 到 max(内沿, 圆角)，各多留 2 px 给抗锯齿），
    /// 刷子的变换跟着精灵的位置平移——每个像素算出来的值和整块画一样，只是不再算遮罩为 0 的地方。
    /// </summary>
    // 12-22：进图集以后反过来，精灵少的快（首页停着：四条 108、整块 120 帧，GPU 有余量）
    internal static bool LgRingStripsOn = false;
    // 12-23 试过几圈合成一个效果：合成器一个效果最多 4 个输入，同一个输入也不能用两次（「参数错误」），红绿蓝 + 遮罩已经用满，一圈一个是下限。
    private void LgRingsT2D(GlassLive lv, LgRingSet set, int n, Vector2 size, float m, float pr, ContainerVisual box, bool center)
    {
        if (_lgRingT2DFx == null)
        {
            static ColorMatrixEffect Keep(int c, Windows.Graphics.Effects.IGraphicsEffectSource s) => new()
            {
                ColorMatrix = new Matrix5x4 { M11 = c == 0 ? 1 : 0, M22 = c == 1 ? 1 : 0, M33 = c == 2 ? 1 : 0, M44 = 1 },
                Source = s,
            };
            static Transform2DEffect T(string ch) => new() { Name = "t" + ch, Source = new CompositionEffectSourceParameter(ch), BorderMode = EffectBorderMode.Hard, InterpolationMode = CanvasImageInterpolation.Linear };
            var rg = new ArithmeticCompositeEffect { Source1 = Keep(0, T("r")), Source2 = Keep(1, T("g")), MultiplyAmount = 0, Source1Amount = 1, Source2Amount = 1, Offset = 0, ClampOutput = true };
            var rgbFx = new ArithmeticCompositeEffect { Source1 = rg, Source2 = Keep(2, T("b")), MultiplyAmount = 0, Source1Amount = 1, Source2Amount = 1, Offset = 0, ClampOutput = true };
            _lgRingT2DFx = G.C.CreateEffectFactory(new AlphaMaskEffect { Source = rgbFx, AlphaMask = T("m") }, new[] { "tr.TransformMatrix", "tg.TransformMatrix", "tb.TransformMatrix", "tm.TransformMatrix" });
        }
        string[] names = { "r", "g", "b" };
        if (center) LgCenter(lv, size, m);
        for (int i = 0; i < n && !LgDbgNoRings; i++)
        {
            if (set.M[0, i] == null || set.M[1, i] == null || set.M[2, i] == null) continue;
            var mk = set.Mask[i];
            var mScale = Matrix3x2.CreateScale(size.X / (float)mk.Size.Width, size.Y / (float)mk.Size.Height);
            void Piece(float x, float y, float w, float h)
            {
                if (w <= 0 || h <= 0) return;
                var o = Matrix3x2.CreateTranslation(-x, -y);
                var eb = _lgRingT2DFx.CreateBrush();
                for (int ch = 0; ch < 3; ch++)
                {
                    eb.SetSourceParameter(names[ch], LgPlain(lv));
                    eb.Properties.InsertMatrix3x2($"t{names[ch]}.TransformMatrix", set.M[ch, i]!.Value * o);
                }
                var mb = G.C.CreateSurfaceBrush(mk);
                mb.Stretch = CompositionStretch.None; mb.HorizontalAlignmentRatio = 0; mb.VerticalAlignmentRatio = 0;
                eb.SetSourceParameter("m", mb);
                eb.Properties.InsertMatrix3x2("tm.TransformMatrix", mScale * o);
                var s = G.Sprite(eb, relative: false);
                s.Offset = new Vector3(x, y, 0);
                s.Size = new Vector2(w, h);
                box.Children.InsertAtTop(s);
            }
            float W = size.X, H = size.Y, rc = MathF.Min(pr, MathF.Min(W, H) / 2);
            float a0 = MathF.Max(0, MathF.Floor(set.T0[i] - 2)), e1 = MathF.Ceiling(MathF.Max(set.TI[i], rc) + 2), xi = MathF.Ceiling(set.TI[i] + 2);
            if (!LgRingStripsOn || 2 * e1 >= H - 2 || 2 * xi >= W - 2) { Piece(0, 0, W, H); continue; }
            Piece(a0, a0, W - 2 * a0, e1 - a0);              // 上
            Piece(a0, H - e1, W - 2 * a0, e1 - a0);          // 下
            Piece(a0, e1, xi - a0, H - 2 * e1);              // 左
            Piece(W - xi, e1, xi - a0, H - 2 * e1);          // 右
        }
    }

    /// <summary>
    /// 12-22 jinyu「120 Hz 的屏幕只有 60 帧」：首页卡在 60 是合成器线程的 CPU 不够（每帧 12 ms，120 Hz 只有 8.3 ms），GPU 才用 14 %。
    /// 最费的是 7 个小圆按钮：它们没走 12-05 那套画法，每圈还是「带变换的取画面刷子 × 遮罩刷子」，合成器给每圈单独起中间图。
    /// 改成和大面板一样：位移和遮罩都放进一个效果里，刷子不带变换。位移、遮罩、采样都不变。false = 旧画法（对比用）。
    /// </summary>
    internal static bool LgSmallT2DOn = true;
    /// <summary>12-22：小按钮两圈合一个效果；整块玻璃用圆角矩形裁剪（合成器在着色器里裁，不要中间图）；中间那张用不带变换的刷子。false = 旧画法（对比用）。</summary>
    internal static bool LgPairOn = true, LgRectClipOn = true, LgCenterPlainOn = true;
    private CompositionEffectFactory? _lgRingPairFx;

    /// <summary>
    /// 12-23：每圈是一个固定偏移，圈怎么分决定折射画得准不准。原来按深度平方分 7–12 圈，最外几圈只有零点几像素宽，模糊以后不起作用，白算。
    /// 这张表是按「模糊以后跟连续透镜的差」离线优化出来的（自然图像的相关性，模糊取最小的 4.6 px）：4–12 圈，平均和最大误差都比原来那种分法小。L = 透镜带高度（设计 px），取不小于它的那一档；数字是每圈内沿占 L 的比例。
    /// false = 原来的分法（对比用）。
    /// </summary>
    internal static bool LgRingCutsOn = true;
    private static readonly (float L, float[] Cuts)[] LgCutTable =
    [
        (7.4f, [0.050f, 0.343f, 0.745f, 1.000f]),
        (9.5f, [0.040f, 0.395f, 0.679f, 1.000f]),
        (11.2f, [0.031f, 0.332f, 0.630f, 1.000f]),
        (14f, [0.024f, 0.222f, 0.607f, 1.000f]),
        (17.5f, [0.019f, 0.180f, 0.441f, 0.685f, 1.000f]),
        (21.3f, [0.016f, 0.113f, 0.226f, 0.415f, 0.573f, 0.739f, 1.000f]),
        (27f, [0.012f, 0.045f, 0.104f, 0.225f, 0.371f, 0.475f, 0.562f, 0.736f, 1.000f]),
        (33.8f, [0.012f, 0.075f, 0.140f, 0.243f, 0.373f, 0.455f, 0.523f, 0.613f, 0.696f, 0.820f, 1.000f]),
        (42f, [0.007f, 0.059f, 0.110f, 0.194f, 0.301f, 0.412f, 0.477f, 0.538f, 0.608f, 0.698f, 0.831f, 1.000f]),
        (52f, [0.007f, 0.047f, 0.105f, 0.169f, 0.263f, 0.383f, 0.461f, 0.511f, 0.558f, 0.617f, 0.749f, 1.000f]),
    ];
    private static float[] LgCuts(float lensH, bool lite)
    {
        if (!lite && LgRingMax <= 12 && LgRingCutsOn && lensH <= 54)
            foreach (var (l, cuts) in LgCutTable) if (lensH <= l * 1.05f) return cuts;
        int n = LgRingMax > 12 ? LgRingMax : Math.Clamp((int)MathF.Ceiling(lensH / 3) + 4, lite ? Math.Min(5, LgMoveRings) : 5, lite ? LgMoveRings : LgRingMax);
        return Enumerable.Range(1, n).Select(i => i / (float)n * (i / (float)n)).ToArray();   // 深度按平方分布：边上偏移变化陡，切得密
    }

    /// <summary>
    /// 12-22：往下滑时 9–11 块大玻璃一起动，每块 12 圈，合成器一帧要 7–8 ms，只有 73–82 帧；6 圈时 113–118 帧。
    /// 停着的画面不能减，所以每块大玻璃备两套环：平时显完整的那套，整页在滑的那零点几秒换成 LgMoveRings 圈，一停就换回来（LgMoving）。
    /// </summary>
    internal static int LgRingMax = 12, LgMoveRings = 4;
    /// <summary>12-23 jinyu「不要降低一点效果」：默认关，滑动时也用完整的那套（留着给帧数对比）。</summary>
    internal static bool LgMoveLiteOn = false;

    private readonly HashSet<RwChrome> _lgMoveNow = new();
    private int _lgMoveAll;
    private bool _lgMoveAllOn;
    /// <summary>整屏的过场（切页签、启动画面进出）：所有页的玻璃一起，包括这期间新建出来的。</summary>
    private void LgMovingAll(double ms)
    {
        if (ms <= 0) return;
        int gen = ++_lgMoveAll;
        Set(true);
        After(ms + 20, () => { if (_lgMoveAll == gen) Set(false); });
        void Set(bool lite)
        {
            _lgMoveAllOn = lite;
            foreach (var g in _glass.Values)
                if (g.Live is { } lv && g.Rw is { Disposed: false } rw && (lite || !_lgMoveNow.Contains(rw))) LgUseLite(lv, lite);
        }
    }

    private readonly Dictionary<RwChrome, int> _lgMoveGen = new();
    /// <summary>这一页的玻璃接下来 ms 毫秒在滑（负数 = 手指拖着，等下一次调用再收）。</summary>
    private void LgMoving(RwChrome rw, double ms)
    {
        foreach (var k in _lgMoveGen.Keys.Where(k => k.Disposed).ToList()) { _lgMoveGen.Remove(k); _lgMoveNow.Remove(k); }
        int gen = _lgMoveGen[rw] = _lgMoveGen.GetValueOrDefault(rw) + 1;
        if (ms == 0) { if (_lgMoveNow.Contains(rw)) Set(false); return; }
        Set(true);
        if (ms > 0) After(ms + 20, () => { if (!rw.Disposed && _lgMoveGen.GetValueOrDefault(rw) == gen) Set(false); });
        void Set(bool lite)
        {
            if (lite) _lgMoveNow.Add(rw); else _lgMoveNow.Remove(rw);
            foreach (var g in _glass.Values)
                if (ReferenceEquals(g.Rw, rw) && g.Live is { } lv) LgUseLite(lv, lite);
        }
    }

    private static void LgUseLite(GlassLive lv, bool lite)
    {
        lv.LiteNow = lite;
        if (lv.Full == null || lv.Lite == null) return;
        try { lv.Lite.IsVisible = lite; lv.Full.IsVisible = !lite; } catch (ObjectDisposedException) { }
    }
    internal static bool LgShareBrush = true;
    private CompositionSurfaceBrush LgPlain(GlassLive lv)
    {
        if (LgShareBrush && lv.Plain != null) return lv.Plain;
        var b = G.C.CreateSurfaceBrush(lv.Surf);
        b.Stretch = CompositionStretch.None; b.HorizontalAlignmentRatio = 0; b.VerticalAlignmentRatio = 0;
        if (LgShareBrush) lv.Plain = b;
        return b;
    }

    /// <summary>中间不偏移的那一整张：取画面区域比面板四周各多 m，精灵往外摆 m 就正好对上，刷子不用变换（多出来的被玻璃层裁掉）。</summary>
    private void LgCenter(GlassLive lv, Vector2 size, float m)
    {
        SpriteVisual c;
        if (LgCenterPlainOn && lv.Shared == null)
        {
            var b = LgPlain(lv);
            c = G.Sprite(b, relative: false);
            c.Offset = new Vector3(-m, -m, 0);
            c.Size = size + new Vector2(2 * m);
            c.Clip = G.C.CreateInsetClip(m, m, m, m);
        }
        else { c = G.Sprite(LgSrcBrush(lv, Matrix3x2.CreateTranslation(-m, -m)), relative: false); c.Size = size; }
        lv.Layer.Children.InsertAtTop(c);
    }
    private CompositionEffectFactory? _lgRingOneFx;
    private void LgRingsT2DOne(GlassLive lv, LgRingSet set, int n, Vector2 size, float m)
    {
        static Transform2DEffect T(string ch) => new() { Name = "t" + ch, Source = new CompositionEffectSourceParameter(ch), BorderMode = EffectBorderMode.Hard, InterpolationMode = CanvasImageInterpolation.Linear };
        _lgRingOneFx ??= G.C.CreateEffectFactory(new AlphaMaskEffect { Source = T("g"), AlphaMask = T("m") }, new[] { "tg.TransformMatrix", "tm.TransformMatrix" });
        LgCenter(lv, size, m);
        CompositionSurfaceBrush Plain(ICompositionSurface surf)
        {
            var b = G.C.CreateSurfaceBrush(surf);
            b.Stretch = CompositionStretch.None; b.HorizontalAlignmentRatio = 0; b.VerticalAlignmentRatio = 0;
            return b;
        }
        if (LgPairOn && !LgDbgNoRings)
        {
            // 两圈一个效果（一个效果最多 4 个输入 = 两圈的画面 + 遮罩）：里圈盖外圈，和分两张精灵叠是同一个算法，精灵少一半
            _lgRingPairFx ??= G.C.CreateEffectFactory(new CompositeEffect
            {
                Mode = CanvasComposite.SourceOver,
                Sources = { new AlphaMaskEffect { Source = T("a"), AlphaMask = T("b") }, new AlphaMaskEffect { Source = T("g"), AlphaMask = T("m") } },
            }, new[] { "ta.TransformMatrix", "tb.TransformMatrix", "tg.TransformMatrix", "tm.TransformMatrix" });
            var ok = Enumerable.Range(0, n).Where(i => set.M[1, i] != null).ToList();
            int at = 0;
            if (ok.Count % 2 == 1) { One(ok[0]); at = 1; }
            for (; at + 1 < ok.Count; at += 2)
            {
                var eb = _lgRingPairFx.CreateBrush();
                void Bind(string img, string mask, int i)
                {
                    var mk = set.Mask[i];
                    eb.SetSourceParameter(img, LgPlain(lv));
                    eb.SetSourceParameter(mask, Plain(mk));
                    eb.Properties.InsertMatrix3x2($"t{img}.TransformMatrix", set.M[1, i]!.Value);
                    eb.Properties.InsertMatrix3x2($"t{mask}.TransformMatrix", Matrix3x2.CreateScale(size.X / (float)mk.Size.Width, size.Y / (float)mk.Size.Height));
                }
                Bind("a", "b", ok[at]); Bind("g", "m", ok[at + 1]);
                var s = G.Sprite(eb, relative: false);
                s.Size = size;
                lv.Layer.Children.InsertAtTop(s);
            }
            return;
        }
        for (int i = 0; i < n && !LgDbgNoRings; i++) One(i);
        void One(int i)
        {
            if (set.M[1, i] is not { } M) return;
            var mk = set.Mask[i];
            var eb = _lgRingOneFx.CreateBrush();
            eb.SetSourceParameter("g", LgPlain(lv));
            eb.SetSourceParameter("m", Plain(mk));
            eb.Properties.InsertMatrix3x2("tg.TransformMatrix", M);
            eb.Properties.InsertMatrix3x2("tm.TransformMatrix", Matrix3x2.CreateScale(size.X / (float)mk.Size.Width, size.Y / (float)mk.Size.Height));
            var s = G.Sprite(eb, relative: false);
            s.Size = size;
            lv.Layer.Children.InsertAtTop(s);
        }
    }

    /// <summary>面板往里缩 t 的圆角矩形裁剪（圆角跟着缩）。RectangleClip 是合成器直接裁的，不像路径 / 几何裁剪要先画中间图。</summary>
    private RectangleClip LgRoundClip((float X, float Y, float W, float H, float R, int Kind) p, float t)
    {
        float r = MathF.Max(0, p.R - t);
        var rv = new Vector2(r);
        return G.C.CreateRectangleClip(t, t, MathF.Max(t, p.W - t), MathF.Max(t, p.H - t), rv, rv, rv, rv);
    }

    // ---------------- 同心环（退路） ----------------

    private void LgRings(GlassLive lv, (float X, float Y, float W, float H, float R, int Kind) p, float m, float lensH, float amount)
    {
        int n = Math.Clamp((int)MathF.Ceiling(lensH / LgRingStep), 3, 32);
        var c = new Vector2(p.W / 2, p.H / 2);
        var size = new Vector2(p.W, p.H);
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

    private void LgDropLive(GlassLayer g)
    {
        if (g.Live is not { } lv) return;
        g.Live = null;
        try
        {
            (lv.Root.Parent as ContainerVisual)?.Children.Remove(lv.Root);
            foreach (var v in lv.Layer.Children.ToList()) LgDisposeTree(v);
            LgAtlasLeave(lv);
            lv.Show?.Brush?.Dispose();
            (lv.Layer as LayerVisual)?.Effect?.Dispose();
            foreach (var x in lv.Extra) x.Dispose();
            lv.Pos?.Dispose(); lv.Plain?.Dispose();
            lv.Surf.Dispose();
            lv.Layer.Dispose();
            lv.Root.Dispose();
        }
        catch (ObjectDisposedException) { }
    }
}
