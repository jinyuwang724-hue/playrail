// 单行首页一族的焦点框（四角括号：光晕 + 沿周长流光的主线 + 白边光），右侧栏和左侧栏共用这一份。
// 移动：尺寸不变时位置弹簧 + 沿移动方向的橡皮筋；尺寸变了按新尺寸重画，从旧大小弹过去。
using System.Numerics;
using ClawLibrary.Engine;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using Colors = Microsoft.UI.Colors;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private sealed class CurSet
    {
        public required SpriteVisual Glow, Line, Line2, Rim;
        public float W, H, R;
        /// <summary>上一次给的目标位置（精灵的 Offset）。动画跑着时读 Visual.Offset 拿到的是旧的静态值，不能拿它算距离。</summary>
        public Vector3 To;
        public bool HasTo;
        public bool Shown;
        /// <summary>最近一次「飞过来 / 换形」的时刻：之后 250 ms 内透明度归换形的淡入管，CurShow(true) 不再重起淡入。</summary>
        public long FlyAt;
        public SpriteVisual[] Sprites => new[] { Glow, Line, Line2, Rim };
        public Visual[] All => new Visual[] { Glow, Line, Line2, Rim };
    }

    // ---------------- 焦点切换动画：套圈（12-09 jinyu 从 demo 里选的 C） ----------------
    // 全局所有焦点框换目标时都走这一套：位置 / 大小用临界阻尼弹簧（刚度 420）移过去；同时整框
    //   0–120 ms 缩到 0.94、变淡到 55 %（离开），120–240 ms 放大到 1.07、亮回来（落下），240–400 ms 收到 0.988，400–540 ms 回到 1（收紧）。
    // 缩放用图层自己的 Scale（锚点在中心），四边移动同样的距离（短边 × 比例），宽框不会被甩出去；尺寸也在变（行 ↔ 选项、卡片 ↔ 按钮）时 Scale 已经被「从旧大小弹到新大小」占着，那次只做变淡，不套圈缩放。
    // demo：https://claude.ai/artifact/LHHzCaK5uGd3BE6jxUpbz2
    private const float CurMoveK = 420;

    /// <summary>
    /// 对一组焦点框图层播一次「套圈」。fade = 框现在是显示着的（隐藏中的框不碰透明度，免得把它带出来）；
    /// scale = false：Scale 正被尺寸变化的弹簧占着，只做变淡。
    /// </summary>
    private void FocusHoop(IReadOnlyList<Visual> vs, bool fade, bool scale = true)
    {
        if (Reduced || vs.Count == 0) return;
        try
        {
            // 12-09 jinyu「切换的时候有掉帧的感觉」：原来每段用 ease-out，到了 0.94 / 0.55 这些拐点速度先降到 0、下一段又一下子很快，
            // 缩放和透明度在 120 ms、240 ms 处各「顿」一下，看着像掉帧。拐点就是极值点，每段改成两头都缓的正弦曲线，速度连续。
            var eo = G.Ease(new Bezier(0.37f, 0f, 0.63f, 1f));
            var eio = eo;
            foreach (var v in vs)
            {
                if (scale)
                {
                    // 四边往里 / 往外走同样的距离（按短边算），不是整框等比缩放：整行宽的框等比放大 7 % 两头会各甩出去一百多像素
                    float w = MathF.Max(1, v.Size.X), h = MathF.Max(1, v.Size.Y), half = MathF.Min(w, h) / 2;
                    Vector3 S(float s) => new(1 + 2 * (s - 1) * half / w, 1 + 2 * (s - 1) * half / h, 1);
                    v.CenterPoint = new Vector3(w / 2, h / 2, 0);
                    var k = G.C.CreateVector3KeyFrameAnimation();
                    k.InsertKeyFrame(0f, Vector3.One, G.Linear);
                    k.InsertKeyFrame(120f / 540, S(0.94f), eo);
                    k.InsertKeyFrame(240f / 540, S(1.07f), eo);
                    k.InsertKeyFrame(400f / 540, S(0.988f), eio);
                    k.InsertKeyFrame(1f, Vector3.One, eio);
                    k.Duration = TimeSpan.FromMilliseconds(540);
                    v.StartAnimation("Scale", k);
                }
                if (fade)
                {
                    var o = G.C.CreateScalarKeyFrameAnimation();
                    o.InsertKeyFrame(0f, 1f, G.Linear);
                    o.InsertKeyFrame(0.5f, 0.55f, eo);
                    o.InsertKeyFrame(1f, 1f, eo);
                    o.Duration = TimeSpan.FromMilliseconds(240);
                    v.StartAnimation("Opacity", o);
                }
            }
        }
        catch (Exception ex) { Log.Warn($"focus hoop: {ex.Message}"); }
    }

    // ---------------- 焦点框之间交接（12-09 jinyu「从游戏卡片切换就没有动画」） ----------------
    // 首页上卡片、左上页签圆环、搜索 / 排序 / 成就那排、✕ 各有自己的一套焦点框；以前焦点从一套换到另一套时，
    // 旧的淡出、新的在目标上原地淡入，看起来就是一跳。现在交出去的一方先记下自己的框（中心 + 大小，页面设计坐标），
    // 接手的一方在 300 ms 内出现的话，就从这个框的位置和大小弹到自己的目标（位置 + 大小两个弹簧，和同一套框换尺寸一样）。
    // 12-09 jinyu「从顶栏图标切到成就很奇怪，突然就变成方框」：形状差很多时（小圆 ↔ 大圆角框）只拿缩放把新框从旧大小弹过去，
    // 大框的括号被压到圆那么小时圆角也跟着压没了，一出来就是个小方框。现在换形是交叉淡化：
    // 旧框的一份拷贝（同一批画刷，不重画）从旧位置一路伸缩到新框、前 140 ms 淡出；新框照旧从旧大小弹过去，但 60–200 ms 才淡入，
    // 看到的是「旧形状长过去，到了换成新形状」，不会出现被压扁的括号。
    private (Vector2 C, Vector2 S, long At, SpriteVisual[]? Src)? _hand;
    private const int CurHandMs = 300;

    private void HandOff(Vector2 center, Vector2 box, SpriteVisual[]? src = null) => _hand = (center, box, Environment.TickCount64, src);
    private void HandOff(CurSet? c, float dy = 0)
    {
        if (c is { HasTo: true, Shown: true } && c.W > 0) HandOff(new Vector2(c.To.X + RmCurPad + c.W / 2, c.To.Y + RmCurPad + c.H / 2 + dy), new Vector2(c.W, c.H), c.Sprites);
    }

    private bool HandTake(out Vector2 center, out Vector2 box) => HandTake(out center, out box, out _);
    private bool HandTake(out Vector2 center, out Vector2 box, out SpriteVisual[]? src)
    {
        center = box = default; src = null;
        if (_hand is not { } h) return false;
        _hand = null;
        if (Environment.TickCount64 - h.At > CurHandMs || Reduced) return false;
        center = h.C; box = h.S; src = h.Src;
        return true;
    }

    /// <summary>
    /// 旧框的拷贝：同样的画刷（表面画刷另起一个指着同一张图，原来那套之后重画也不影响它），放在 parent 里旧框的位置（中心 fromC、框 fromS），
    /// 弹到新框（toC、toS）的同时淡出，跑完拿掉。
    /// </summary>
    /// <summary>新框比旧框大（小圆 → 大框）：按「大 → 小」那一段倒过来放（12-09 jinyu「怎么来怎么去」）。</summary>
    private static bool CurGrows(Vector2 fromS, Vector2 toS) => toS.X * toS.Y > fromS.X * fromS.Y * 1.2f;

    private void CurGhost(ContainerVisual parent, IEnumerable<SpriteVisual> src, Vector2 fromC, Vector2 fromS, Vector2 toC, Vector2 toS)
    {
        // 大 → 小（成就 → 图标，jinyu 认可的那段）：旧的大框拷贝跟着缩、140 ms 先慢后快地淡掉。
        // 小 → 大是它倒放：旧的小圆只在还小的时候看得见（110 ms 线性淡掉），不会被拉成一个很粗的大圈。
        bool grow = CurGrows(fromS, toS);
        var scale = new Vector3(Math.Clamp(toS.X / MathF.Max(1, fromS.X), 0.2f, 5f), Math.Clamp(toS.Y / MathF.Max(1, fromS.Y), 0.2f, 5f), 1);
        var made = new List<SpriteVisual>();
        try
        {
            foreach (var s in src)
            {
                if (s.Brush is not { } b || s.Size.X <= 0) continue;
                if (b is CompositionSurfaceBrush sb) { var nb = G.C.CreateSurfaceBrush(sb.Surface); nb.Stretch = sb.Stretch; b = nb; }
                var g = G.Sprite(b, relative: false);
                g.Size = s.Size;
                if (s.Clip is InsetClip ic) g.Clip = G.C.CreateInsetClip(ic.LeftInset, ic.TopInset, ic.RightInset, ic.BottomInset);
                g.CenterPoint = new Vector3(s.Size / 2, 0);
                g.Offset = new Vector3(fromC - s.Size / 2, 0);
                parent.Children.InsertAtTop(g);
                g.StartAnimation("Offset", RwSpring(new Vector3(toC - s.Size / 2, 0), CurMoveK));
                g.StartAnimation("Scale", RwSpring(scale, CurMoveK));
                var o = G.C.CreateScalarKeyFrameAnimation();
                o.InsertKeyFrame(0f, 1f, G.Linear);
                o.InsertKeyFrame(1f, 0f, grow ? G.Linear : G.Ease(new Bezier(0.4f, 0f, 1f, 1f)));
                o.Duration = TimeSpan.FromMilliseconds(grow ? 110 : 140);
                g.StartAnimation("Opacity", o);
                made.Add(g);
            }
        }
        catch (Exception ex) { Log.Warn($"cursor ghost: {ex.Message}"); }
        if (made.Count > 0)
            After(360, () => { foreach (var g in made) { try { parent.Children.Remove(g); g.Dispose(); } catch (ObjectDisposedException) { } } });
    }

    /// <summary>换形时新框的淡入：前 60 ms 不出现（让旧形状先长过去），到 200 ms 亮满。</summary>
    private void CurMorphFadeIn(IEnumerable<Visual> vs, bool grow = false)
    {
        // 大 → 小：新的小框 60–200 ms 淡入（先快后稳）。小 → 大倒放那段旧大框的淡出：50–190 ms 淡入，先快后慢（ease-in 倒过来）
        foreach (var v in vs)
        {
            v.StopAnimation("Opacity");
            var o = G.C.CreateScalarKeyFrameAnimation();
            o.InsertKeyFrame(0f, 0f, G.Linear);
            o.InsertKeyFrame(grow ? 50f / 190 : 0.3f, 0f, G.Linear);
            o.InsertKeyFrame(1f, 1f, G.Ease(grow ? new Bezier(0f, 0f, 0.6f, 1f) : new Bezier(0.33f, 1f, 0.68f, 1f)));
            o.Duration = TimeSpan.FromMilliseconds(grow ? 190 : 200);
            v.StartAnimation("Opacity", o);
        }
    }

    /// <summary>接手的焦点框从交出的框（fromC / fromS）弹到自己的位置 to（精灵左上角）；sprite = 精灵尺寸，box = 框尺寸。</summary>
    private void FlyFrom(IReadOnlyList<Visual> vs, Vector2 fromC, Vector2 fromS, Vector3 to, Vector2 sprite, Vector2 box, SpriteVisual[]? src = null)
    {
        if (src != null && vs.Count > 0 && vs[0].Parent is ContainerVisual par)
        {
            CurGhost(par, src, fromC, fromS, new Vector2(to.X, to.Y) + sprite / 2, box);
            foreach (var s in src) { try { s.StopAnimation("Opacity"); s.Opacity = 0; } catch (ObjectDisposedException) { } }   // 原来那套就地藏起来，由拷贝飞过去
            CurMorphFadeIn(vs, CurGrows(fromS, box));
        }
        var scale = new Vector3(Math.Clamp(fromS.X / MathF.Max(1, box.X), 0.2f, 5f), Math.Clamp(fromS.Y / MathF.Max(1, box.Y), 0.2f, 5f), 1);
        foreach (var v in vs)
        {
            v.StopAnimation("Offset");
            v.StopAnimation("Scale");
            v.CenterPoint = new Vector3(sprite.X / 2, sprite.Y / 2, 0);
            v.Offset = new Vector3(fromC.X - sprite.X / 2, fromC.Y - sprite.Y / 2, 0);
            v.Scale = scale;
            v.StartAnimation("Offset", RwSpring(to, CurMoveK));
            v.StartAnimation("Scale", RwSpring(Vector3.One, CurMoveK));
        }
    }

    /// <summary>新建一套焦点框精灵（放在 parent 最上面），一开始全透明。</summary>
    private CurSet CurNew(ContainerVisual parent)
    {
        SpriteVisual Sp() => G.Sprite(G.C.CreateSurfaceBrush(), relative: false);
        var c = new CurSet { Glow = Sp(), Line = Sp(), Line2 = Sp(), Rim = Sp() };
        foreach (var v in c.All) { v.Opacity = 0; parent.Children.InsertAtTop(v); }
        return c;
    }

    private readonly Dictionary<string, (CompositionDrawingSurface Glow, CompositionDrawingSurface Line, CompositionDrawingSurface Rim, float Raster, CompositionBrush L1, CompositionBrush L2)> _spCurCache = new();

    private void CurShow(CurSet c, bool on, double ms, double delay = 0)
    {
        c.Shown = on;
        if (on && Environment.TickCount64 - c.FlyAt < 250) return;   // 正在换形淡入
        foreach (var v in c.All) { v.StopAnimation("Opacity"); v.StartAnimation("Opacity", CsS(on ? 1 : 0, Math.Max(1, ms), Bezier.EaseOut, delay)); }
    }

    private const float CurGlowBlurDp = 6.5f;
    private static Windows.UI.Color CurGlowColor => CocoonPalette.Current.Glow;
    private static string CocoonThemeStamp => $"{RwC1.R:X2}{RwC1.G:X2}{RwC1.B:X2}-{RwC2.R:X2}{RwC2.G:X2}{RwC2.B:X2}";

    private void CurClearCache()
    {
        foreach (var entry in _spCurCache.Values)
        {
            entry.Glow.Dispose();
            entry.Line.Dispose();
            entry.Rim.Dispose();
        }
        _spCurCache.Clear();
    }

    private void CurRefreshTheme(CurSet? cs)
    {
        if (cs == null || cs.W <= 0 || cs.H <= 0) return;
        CurPaint(cs, cs.W, cs.H, cs.R);
    }

    /// <summary>括号离容器边的距离：按容器短边取，小按钮 6、大卡片最多 14（11-26 统一：之前侧栏 / 控制中心固定 5.5，括号贴着容器）。</summary>
    private static float CurOutsetFor(float w, float h) => Math.Clamp(0.045f * MathF.Min(w, h), 6f, 14f);

    /// <summary>
    /// 套到容器 (x, y, w, h) 上：外扩按容器大小统一取，括号圆角 = 容器圆角 + 外扩（同心，线和容器的间距一圈都一样）。
    /// </summary>
    private void CurToCocoon(CurSet c, float x, float y, float w, float h, float targetRadius, bool move)
    {
        float tr = Math.Clamp(targetRadius, 0f, MathF.Min(w, h) / 2f), o = CurOutsetFor(w, h);
        CurTo(c, x, y, w, h, o, tr + o, move);
    }

    private static CanvasGeometry CocoonBracketPath(ICanvasResourceCreator dev, float W, float H, float r, float pad)
        => CocoonBracketPath(dev, W, H, r, pad, pad);

    /// <summary>
    /// 全局唯一的括号几何（11-26 jinyu：照 Cocoon，括号几乎只盖住容器的圆角，不再伸出直边）。
    /// W×H 是线的中心框，r 是框的圆角（= 容器圆角 + 外扩，已同心）。每个角：
    ///   一段真圆弧（不是折线拼的），两头各接一小截直线，直线 0.28·r（实测 Cocoon 卡片上括号每边只盖住约 27%）；
    ///   同一条边上两个括号之间至少留 gap 的缺口；边太短（胶囊、圆）放不下缺口时，从弧的两头往回剪，
    ///   所以胶囊两端是带缺口的半圆，正圆是四段对称的弧——都是同一套算法，不再分三种写法。
    /// r 太小的方角容器（左侧栏的行）至少给 0.12·短边 的直线，括号不会缩成一个点。
    /// </summary>
    private static CanvasGeometry CocoonBracketPath(ICanvasResourceCreator dev, float W, float H, float r, float padX, float padY)
    {
        float mn = MathF.Min(W, H);
        r = Math.Clamp(r, 0f, mn / 2f);
        float gap = Math.Clamp(0.16f * mn, 14f, 34f);
        float legBase = r >= 0.1f * mn ? 0.28f * r : 0.12f * mn;   // 有圆角：腿只有圆角的 0.28（实测 Cocoon 卡片上每边只盖住约 27%）；方角才给最短 0.12·短边
        // 某条边上：两个括号之间的直线有多长可用；够留缺口就给腿，不够就剪弧
        (float Leg, float Trim) Side(float len)
        {
            float free = len - 2 * r;
            if (free >= gap) return (MathF.Min(legBase, (free - gap) / 2f), 0f);
            float t = (gap - MathF.Max(0f, free)) / 2f;   // 弧在这条边方向上要让出的距离
            return (0f, r > 0.5f ? MathF.Asin(Math.Clamp(t / r, 0f, 1f)) : 0f);
        }
        var (legX, trimX) = Side(W);   // 上下边：腿沿 x，剪的是弧靠上 / 下边那头
        var (legY, trimY) = Side(H);   // 左右边
        // 四段弧都超过 90° 被剪光（极端小框）就退回一个整圈，避免画空
        if (trimX + trimY >= MathF.PI / 2 - 0.05f) { trimX = trimY = MathF.PI / 4 - 0.35f; }
        float x0 = padX, y0 = padY, x1 = padX + W, y1 = padY + H;
        using var pb = new CanvasPathBuilder(dev);
        // 角：圆心 (cx, cy)，弧从 a0 顺时针扫到 a1（弧度，y 向下）；aEdge 那头接 legA，bEdge 那头接 legB
        void Corner(float cx, float cy, float a0, float a1, Vector2 legStartDir, float legStart, Vector2 legEndDir, float legEnd)
        {
            var p0 = new Vector2(cx + r * MathF.Cos(a0), cy + r * MathF.Sin(a0));
            var p1 = new Vector2(cx + r * MathF.Cos(a1), cy + r * MathF.Sin(a1));
            pb.BeginFigure(p0 + legStartDir * legStart);
            if (legStart > 0.5f) pb.AddLine(p0);
            if (r > 0.5f && a1 - a0 > 0.01f) pb.AddArc(p1, r, r, 0, CanvasSweepDirection.Clockwise, CanvasArcSize.Small);
            if (legEnd > 0.5f) pb.AddLine(p1 + legEndDir * legEnd);
            pb.EndFigure(CanvasFigureLoop.Open);
        }
        float P = MathF.PI;
        // 左上：从左边（180°）到上边（270°）；左边那头剪 trimY、腿往下；上边那头剪 trimX、腿往右
        Corner(x0 + r, y0 + r, P + trimY, 1.5f * P - trimX, new Vector2(0, 1), legY, new Vector2(1, 0), legX);
        // 右上：上边（270°）→ 右边（360°）
        Corner(x1 - r, y0 + r, 1.5f * P + trimX, 2 * P - trimY, new Vector2(-1, 0), legX, new Vector2(0, 1), legY);
        // 右下：右边（0°）→ 下边（90°）
        Corner(x1 - r, y1 - r, trimY, 0.5f * P - trimX, new Vector2(0, -1), legY, new Vector2(-1, 0), legX);
        // 左下：下边（90°）→ 左边（180°）
        Corner(x0 + r, y1 - r, 0.5f * P + trimX, P - trimY, new Vector2(1, 0), legX, new Vector2(0, -1), legY);
        return CanvasGeometry.CreatePath(pb);
    }

    /// <summary>括号套到方框 (x, y, w, h) 上：外扩 pad、括号圆角 r。</summary>
    private void CurTo(CurSet c, float x, float y, float w, float h, float pad, float r, bool move)
    {
        float W = w + pad * 2, H = h + pad * 2;
        float sw = W + RmCurPad * 2, sh = H + RmCurPad * 2;
        var to = new Vector3(x + w / 2 - sw / 2, y + h / 2 - sh / 2, 0);
        bool resize = MathF.Abs(c.W - W) > 0.5f || MathF.Abs(c.H - H) > 0.5f || MathF.Abs(c.R - r) > 0.5f, morph = false, grow = false;
        if (resize)
        {
            float ow = c.W, oh = c.H;
            var from = c.HasTo ? c.To : c.Glow.Offset;
            var oldCenter = new Vector3(from.X + (ow + RmCurPad * 2) / 2, from.Y + (oh + RmCurPad * 2) / 2, 0);
            if (move && !Reduced && ow > 0 && c.Shown && c.Glow.Parent is ContainerVisual gp)
            {
                CurGhost(gp, c.Sprites, new Vector2(oldCenter.X, oldCenter.Y), new Vector2(ow, oh), new Vector2(to.X + sw / 2, to.Y + sh / 2), new Vector2(W, H));
                morph = true; grow = CurGrows(new Vector2(ow, oh), new Vector2(W, H));
            }
            CurPaint(c, W, H, r);
            foreach (var v in c.All)
            {
                v.StopAnimation("Offset");
                v.Offset = ow > 0 ? oldCenter - new Vector3(sw / 2, sh / 2, 0) : to;
                if (move && !Reduced && ow > 0)
                {
                    v.Scale = new Vector3((ow + RmCurPad * 2) / sw, (oh + RmCurPad * 2) / sh, 1);
                    v.StartAnimation("Scale", RwSpring(Vector3.One, CurMoveK));
                }
                else { v.StopAnimation("Scale"); v.Scale = Vector3.One; }
            }
        }
        // 11-26 jinyu：上下移动 / 连按时焦点框偶尔「往外一扩」像抽搐 —— 原因是这里的橡皮筋拉伸：
        // 距离拿 Visual.Offset 算，动画跑着时那是很久以前的静态值，原地重画（读数刷新、内容刷新）也会算出一大段距离，
        // 框就突然拉长 45 %；连按时每次又从 1 重新开始拉。现在不拉伸，只用位置弹簧；目标没变就不重启动画。
        if (!move && HandTake(out var hc, out var hs, out var hsrc))
        {
            if (resize || c.W != W) CurPaint(c, W, H, r);
            c.To = to; c.HasTo = true;
            if (hsrc != null) c.FlyAt = Environment.TickCount64;
            FlyFrom(c.All, hc, hs, to, new Vector2(sw, sh), new Vector2(W, H), hsrc);
            return;
        }
        bool same = c.HasTo && Vector3.Distance(c.To, to) < 0.25f && !resize;
        c.To = to; c.HasTo = true;
        if (same) return;
        foreach (var v in c.All)
        {
            if (move && !Reduced) v.StartAnimation("Offset", RwSpring(to, CurMoveK)); else RwJump(v, to);
        }
        if (morph) { c.FlyAt = Environment.TickCount64; CurMorphFadeIn(c.All, grow); }
        if (move) FocusHoop(c.All, fade: c.Shown && !morph, scale: !resize);
    }

    private void CurPaint(CurSet cs, float W, float H, float r)
    {
        cs.W = W; cs.H = H; cs.R = r;
        float R = CsRaster, sw = W + RmCurPad * 2, sh = H + RmCurPad * 2;
        string key = $"{W:0.#}x{H:0.#}r{r:0.#}|{CocoonThemeStamp}";
        if (!_spCurCache.TryGetValue(key, out var c) || c.Raster != R)
        {
            int pw = (int)Math.Ceiling(sw * R), ph = (int)Math.Ceiling(sh * R);
            var dev = G.Device;
            using var path = CocoonBracketPath(dev, W, H, r, RmCurPad);
            var glow = G.Surface(pw, ph);
            using (var ds = CanvasComposition.CreateDrawingSession(glow))
            {
                ds.Clear(Colors.Transparent);
                using var cl = new CanvasCommandList(ds);
                using (var s = cl.CreateDrawingSession()) { s.Transform = Matrix3x2.CreateScale(R); s.DrawGeometry(path, CurGlowColor, RwSw * 2, RwRoundStroke); }
                using var blur = new GaussianBlurEffect { Source = cl, BlurAmount = CurGlowBlurDp * RwDp * R / 2, BorderMode = EffectBorderMode.Soft };
                ds.DrawImage(blur);
            }
            var rim = G.Surface(pw, ph);
            using (var ds = CanvasComposition.CreateDrawingSession(rim))
            {
                ds.Clear(Colors.Transparent);
                ds.Transform = Matrix3x2.CreateScale(R);
                using var outer = path.Stroke(RwSw + 2 * RwDp, RwRoundStroke);
                using var inner = path.Stroke(MathF.Max(0.1f, RwSw - 2 * RwDp), RwRoundStroke);
                using var ring = outer.CombineWith(inner, Matrix3x2.Identity, CanvasGeometryCombine.Exclude);
                ds.FillGeometry(ring, Windows.UI.Color.FromArgb(102, 0xfa, 0xfa, 0xfa));
            }
            var line = G.Surface(pw, ph);
            using (var ds = CanvasComposition.CreateDrawingSession(line))
            {
                ds.Clear(Colors.Transparent);
                ds.Transform = Matrix3x2.CreateScale(R);
                ds.DrawGeometry(path, Colors.White, RwSw, RwRoundStroke);
            }
            c = (glow, line, rim, R, RsPerimFlow(line, W, H, r, right: false), RsPerimFlow(line, W, H, r, right: true));
            _spCurCache[key] = c;
        }
        ((CompositionSurfaceBrush)cs.Glow.Brush).Surface = c.Glow;
        ((CompositionSurfaceBrush)cs.Rim.Brush).Surface = c.Rim;
        cs.Line.Brush = c.L1;
        cs.Line2.Brush = c.L2;
        cs.Line.Clip = G.C.CreateInsetClip(0, 0, sw / 2, 0);
        cs.Line2.Clip = G.C.CreateInsetClip(sw / 2, 0, 0, 0);
        foreach (var v in cs.All) { v.Size = new Vector2(sw, sh); v.CenterPoint = new Vector3(sw / 2, sh / 2, 0); }
    }
}
