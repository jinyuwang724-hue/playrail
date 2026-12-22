// 单行首页的「负一屏」（12-04 jinyu 定稿 demo：https://claude.ai/artifact/BKG4cZ4wM529DtftdwgUc1 第一页）。
// 12-04 jinyu 统一概念：首页是一整张有 y 轴、能往下滑的页面，不再分「负一屏」，所有元素都跟着滑（这个文件是页面往下的那部分）。
// 首页卡片排 ↓：整屏连续往上滑，这部分从下面接上来；背景（游戏横幅）原地不动、不模糊，随滑动进度压暗一些；首页底部不加渐变。
// 所有容器都是和成就面板同一套液态玻璃（HdPanel → RwPanel + GlassSync）。页签面板（三页的图标，后两页只留图标）在这部分顶部正中，右上状态面板不显示。
// 第一页三排（设计 px，左右边 38 对齐顶栏面板）：
//   控制中心  450×213，步距 486：左上图标、名称、一行页面说明；A = 进对应的控制中心页面，退出时回到这里；
//   速览      520×520，步距 556：新闻 / 好友 / 提醒 / 存储 / 成就。二次确认：A 锁进卡片里的第一项，↑↓ 选，再按 A 跳转，B 退出卡片；
//   媒体与相册 448×280，步距 484：最近的截图，A = 进相册并停在这张。
// 字和图标都是白色（背景压暗过）。
using System.Numerics;
using ClawLibrary.Data;
using ClawLibrary.Engine;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Input;
using Windows.UI;
using Colors = Microsoft.UI.Colors;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    // ---------------- 版式 ----------------
    private const float HdEdge = 38;
    // 12-05 jinyu：只做一页，顶部正中那排页签（主页 / 相册 / 好友）删掉，控制中心往上挪 130 补上空出来的地方
    private const float HdCcY = 82, HdCcW = 450, HdCcH = 213, HdCcStep = 486, HdCcR = 36;
    private const float HdQvY = 407, HdQvW = 520, HdQvStep = 556, HdQvR = 36;
    private const float HdMdY = 1039, HdMdW = 448, HdMdH = 280, HdMdStep = 484, HdMdR = 24;
    private const float HdT1 = 30, HdT2 = 355, HdT3 = 987;
    private const float HdBottomGap = 72, HdTopGap = 48;   // 焦点排滚进来时：卡片下沿离屏幕底、标题离屏幕顶至少留这么多
    private const float HdScrollEnd = HdMdY + HdMdH + HdBottomGap - CsH;   // 整张页面滚到底时，这部分上推这么多
    private static readonly Color HdTint = Color.FromArgb(102, 12, 12, 16);
    private static readonly Color HdWhite = Color.FromArgb(255, 0xF5, 0xF5, 0xF7);
    private static readonly Color HdDim = Color.FromArgb(174, 0xF5, 0xF5, 0xF7);

    private static readonly (string Id, string Name, string Desc)[] HdCcItems =
    {
        ("perf", "性能", "功耗、CPU 与风扇"), ("pad", "手柄", "按键映射、摇杆与震动"), ("disp", "显示与声音", "画面、声音与超分辨率"),
        ("sys", "系统", "电池、睡眠与更新"), ("shot", "相册", "截图与录像"), ("set", "设置", "游戏库、外观与维护"),
    };
    private static readonly (string Kind, string Name, string Icon)[] HdQvItems =
    {
        ("news", "新闻", "hd.news"), ("friends", "好友", "hd.people"), ("notice", "提醒", "hd.bell"), ("disk", "存储", "hd.disk"), ("ach", "成就", "hd.trophy"),
    };

    private sealed class HdCard
    {
        public required SpriteVisual V;
        public CompositionDrawingSurface? S;
        public float X, W, H;
        public bool Wait;   // 图还没下好（下好了只重画这些）
    }

    private sealed class HdState
    {
        public required CsPage Page;
        public required RwChrome Rw;
        public required ContainerVisual Root, Body, RowCc, RowQv, RowMd;
        public required SpriteVisual Titles;
        public CompositionDrawingSurface? TitlesSurf;
        /// <summary>整张页面的滚动（"y" = ScrollY）。这部分、首页内容层、顶部面板层的位置都用表达式跟着它，手柄和手指都只动这一个数，接缝永远不动。</summary>
        public required CompositionPropertySet Sc;
        public CurSet Cur = null!;
        public readonly List<HdCard> Cc = new(), Qv = new(), Md = new();
        public int Zone = 1;                    // 1 控制中心、2 速览、3 媒体
        public readonly int[] Idx = new int[4 + HdRowKinds.Length];
        /// <summary>媒体那排下面接的几排（商店，WallStage.HomeStore.cs），zone 4 起。</summary>
        public readonly List<HdRow> Rows = new();
        /// <summary>整页滚到底时的 ScrollY（下面几排有没有内容会变）。</summary>
        public float End = HdScrollEnd;
        public bool Lock;                       // 速览卡片里（二次确认）
        public int Inner;                        // 卡片里第几项
        public readonly int[] Top = new int[5]; // 每张速览卡片列表的第一行
        /// <summary>这部分的顶在屏幕上的位置取负：-CsH = 整张页面在最顶（只看得到首页），0 = 这部分的顶贴着屏幕顶，最大 HdScrollEnd。</summary>
        public float ScrollY = -CsH, XCc, XQv, XMd;
        public readonly Dictionary<List<HdCard>, (float Lo, float Hi, float X, long At)> Swept = new();
        public int ScrollGen;
        public bool Open = true;
        public int Gen;
        public DispatcherQueueTimer? Poll;
        public List<Capture> Shots = new();
    }

    private HdState? _hd;
    private bool HdOpenNow => _hd is { Open: true };
    /// <summary>从负一屏进的控制中心页面：页面退出时回负一屏（不开左侧栏）。</summary>
    private string? _hdFrom;
    private string? _shKeepOnce;

    // 数据（几个页面共用、过一会儿才重读）
    private List<NewsItem> _hdNews = new();
    private List<FriendItem>? _hdFriends;
    private List<NoticeItem>? _hdNotices;
    private List<DriveItem> _hdDrives = new();
    private List<RecentAch> _hdAch = new();
    private long _hdNewsAt, _hdFriendsAt, _hdAchAt;
    private bool _hdNoticeAsked;
    private readonly Dictionary<string, CanvasBitmap?> _hdImg = new();
    private readonly HashSet<string> _hdImgBusy = new();

    // ---------------- 开 / 关 ----------------

    private void HdOpen(CsPage p, bool touch = false)
    {
        if (_cs == null || p.Rw is not { Disposed: false } rw || _hd != null) return;
        var swOpen = System.Diagnostics.Stopwatch.StartNew();
        Cue(Sfx.DetailIn);
        Log.Info("home down open");
        var root = G.Container(relative: false);
        root.Size = new Vector2(CsW, CsH);
        SpriteVisual Sp() => G.Sprite(G.C.CreateSurfaceBrush(), relative: false);
        ContainerVisual Box() { var c = G.Container(relative: false); c.Size = new Vector2(CsW, CsH); return c; }
        var hd = new HdState
        {
            Page = p, Rw = rw, Root = root, Body = Box(), RowCc = Box(), RowQv = Box(), RowMd = Box(),
            Titles = Sp(), Sc = G.C.CreatePropertySet(),
        };
        _hd = hd;
        hd.Sc.InsertScalar("y", -CsH);
        root.Children.InsertAtTop(hd.Body);
        hd.Body.Children.InsertAtTop(hd.Titles);
        hd.Body.Children.InsertAtTop(hd.RowCc);
        hd.Body.Children.InsertAtTop(hd.RowQv);
        hd.Body.Children.InsertAtTop(hd.RowMd);
        hd.RowCc.Offset = new Vector3(0, HdCcY, 0);
        hd.RowQv.Offset = new Vector3(0, HdQvY, 0);
        hd.RowMd.Offset = new Vector3(0, HdMdY, 0);
        hd.Cur = CurNew(root);
        // 12-04 jinyu：首页是一整张能往下滑的页面（不再分「负一屏」），所有元素都跟着滑。
        // 12-05 jinyu：不再整屏翻过去（弹簧），改成无极滑动：手柄换排只滚到刚好露出焦点那一排，手指拖到哪停到哪（松手带惯性）。
        // 背景（游戏的横幅 / 动态横幅）原地不动、不模糊；压暗是首页上那层跟着内容一起滑的渐变（RiFloor），滑到这部分时正好是它底下那段固定的暗度。
        // 液态玻璃卡片（和成就面板同一套，RwPanel + GlassSync）取到的就是压暗后的背景。
        p.Root.Children.InsertAtTop(root);
        HdBindScroll(hd);

        for (int i = 0; i < HdCcItems.Length; i++) hd.Cc.Add(HdNewCard(hd.RowCc, HdEdge + i * HdCcStep, HdCcW, HdCcH));
        for (int i = 0; i < HdQvItems.Length; i++) hd.Qv.Add(HdNewCard(hd.RowQv, HdEdge + i * HdQvStep, HdQvW, HdQvW));
        // 12-05 jinyu：从首页按住 ↓ 一路到底，焦点框没贴到相册上——媒体那排的卡片要等分几轮画到第三轮才建，
        // 按得快时换到这一排时它还是空的，换排那一步出错，框留在上一排。和上面两排一样，打开时先把第一张建出来（画还是按原来的顺序）。
        hd.Md.Add(HdNewCard(hd.RowMd, HdEdge, HdMdW, HdMdH));
        HdRowsBuild(hd);
        hd.Zone = 1; hd.Idx[1] = 0;
        // 12-09 jinyu：从游戏卡按 ↓ 焦点框没有动画。卡片的框交出来（首页内容坐标 → 这部分的坐标差一整屏 CsH，两边一起滚，差值不变），
        // 下面落第一张时从卡片那里飞过去，不再原地淡入
        bool fly = !touch && !Reduced && rw.PanelFocus < 0 && !rw.XFocus && rw.CurBoxSize.X > 0;
        if (fly) HandOff(new Vector2(rw.CurAt.X + RwCurPad + rw.CurBoxSize.X / 2, rw.CurAt.Y + RwCurPad + rw.CurBoxSize.Y / 2 - CsH), rw.CurBoxSize, new[] { rw.Glow, rw.Line, rw.Rim });
        // 唯一焦点（12-05 jinyu）：焦点到下面这部分时，首页的游戏卡不再放大、不压暗别的卡，焦点框和卡下面的光台都收起来
        RwCardFocusChanged(p);

        // 先起步：滑动是合成器线程上的动画，这一帧提交出去就开始动；卡片（玻璃高光 + 实时玻璃，十几块约 80 ms）放到下一轮再画——
        // 那时这部分还在屏幕下沿外面，画好时刚好露出来（12-04 实测按 ↓ 后要等一整段才起步）
        var r0 = HdRect(hd);
        CurToCocoon(hd.Cur, r0.X, r0.Y, r0.W, r0.H, r0.R, move: false);   // 框先落在第一张上，跟着整页一起滚上来
        HdFocus(hd, move: !touch);
        CurShow(hd.Cur, true, fly ? 120 : 200, fly || touch ? 0 : 160);
        long tBuild = swOpen.ElapsedMilliseconds;
        // 12-05：分几轮画（每轮一帧提交一次）：一次把十几块实时玻璃都建出来，合成器那一帧要建一堆屏外图，滑到一半顿 70–90 ms。
        // 按露出来的先后：控制中心那排（最先露出来）→ 速览那排 → 媒体那排（还在屏幕下面）。
        var swPaint = System.Diagnostics.Stopwatch.StartNew();
        var steps = new Action[]
        {
            () => { HdPaintTitles(hd); for (int i = 0; i < hd.Cc.Count; i++) HdPaintCc(hd, i); },
            () => { for (int i = 0; i < hd.Qv.Count; i++) HdPaintQv(hd, i); },
            () => { HdPaintMd(hd); HdCull(hd); Log.Info($"home down paint done {swPaint.ElapsedMilliseconds} ms"); },
        };
        void Step(int k)
        {
            if (_hd != hd || !hd.Open) return;
            steps[k]();
            HdCull(hd);
            if (k + 1 < steps.Length) After(16, () => Step(k + 1));
        }
        _dq.TryEnqueue(DispatcherQueuePriority.Low, () => Step(0));

        // 读数据（盘符、Steam 注册表、通知中心等有同步的部分，12-04 量到开负一屏整段 72 ms、推上去第一帧卡一下）挪到推上去之后
        After(320, () => { if (_hd == hd && hd.Open) HdLoad(hd); });
        After(600, () => { if (_hd == hd && hd.Open) HdWarm(hd, true); });
        hd.Poll = _dq.CreateTimer();
        hd.Poll.Interval = TimeSpan.FromSeconds(5);
        hd.Poll.Tick += (_, _) => { if (_hd == hd && hd.Open) _ = HdLoadNotices(hd, ask: false); };
        hd.Poll.Start();
        Log.Info($"home down open took {swOpen.ElapsedMilliseconds} ms (build {tBuild})");
    }

    private void HdClose(bool instant = false)
    {
        if (_hd is not { } hd) return;
        hd.Open = false;
        _hd = null;
        hd.Poll?.Stop();
        Log.Info("home down close");
        int gen = ++hd.Gen;
        if (!instant && !Reduced) HandOff(hd.Cur, CsH);   // 框从这部分飞回游戏卡（坐标差一整屏）
        RwCardFocusChanged(hd.Page);   // 焦点回到首页的游戏卡：放大、光台、焦点框都回来
        if (instant || Reduced)
        {
            if (_hdBound == hd) { HdUnbindScroll(hd); _hdBound = null; }
            HdHomeGlassAt(hd, -CsH, 0);
            HdDispose(hd);
            return;
        }
        CurShow(hd.Cur, false, 120);
        HdWarm(hd, false);
        double ms = HdScroll(hd, -CsH, animate: true, cull: false);
        After(ms + 40, () =>
        {
            if (_hdBound == hd) { HdUnbindScroll(hd); _hdBound = null; }   // 这期间又打开了一个：内容层已经跟着新的那个走，不动它
            HdDisposeGradually(hd);
        });
    }

    /// <summary>
    /// 一张连续的长页面：这部分（Root）、首页内容层、顶部面板层（rw.Ui）的纵向位置都用表达式跟着同一个滚动值（Sc.y），接缝永远不动。
    /// 背景的压暗是首页内容层上的一张渐变（RiFloor），跟着内容一起滑。
    /// </summary>
    private HdState? _hdBound;
    private void HdBindScroll(HdState hd)
    {
        _hdBound = hd;
        var r = G.C.CreateExpressionAnimation("Vector3(0, -s.y, 0)");
        r.SetReferenceParameter("s", hd.Sc);
        hd.Root.StartAnimation("Offset", r);
        var c = G.C.CreateExpressionAnimation($"Vector3(0, -s.y - {CsH}, 0)");
        c.SetReferenceParameter("s", hd.Sc);
        foreach (var v in new Visual[] { hd.Page.Content, hd.Rw.Ui })
        {
            try { v.StopAnimation("Offset"); v.StartAnimation("Offset", c); } catch (ObjectDisposedException) { }
        }
    }

    private static void HdUnbindScroll(HdState hd)
    {
        foreach (var v in new Visual[] { hd.Page.Content, hd.Rw.Ui }) { try { v.StopAnimation("Offset"); v.Offset = Vector3.Zero; } catch (ObjectDisposedException) { } }
    }

    // 12-05 jinyu：不要弹簧。滚动用一条只减速的曲线（起步快、平滑停下，没有回弹）
    private static readonly Bezier HdEase = new(0.25f, 0.8f, 0.3f, 1f);

    /// <summary>整张页面滚到 y（ScrollY），返回动画时长（ms）。</summary>
    private double HdScroll(HdState hd, float y, bool animate, bool cull = true, double? msOverride = null)
    {
        y = Math.Clamp(y, -CsH, hd.End);
        float from = hd.ScrollY;
        hd.ScrollY = y;
        int gen = ++hd.ScrollGen;
        double ms = 0;
        try
        {
            if (!animate || Reduced || Math.Abs(y - from) < 0.5f) { hd.Sc.StopAnimation("y"); hd.Sc.InsertScalar("y", y); }
            else
            {
                ms = msOverride ?? Math.Clamp(260 + Math.Abs(y - from) * 0.22, 320, 520);
                hd.Sc.StartAnimation("y", CsS(y, ms, HdEase));
            }
        }
        catch (ObjectDisposedException) { }
        LgMoving(hd.Rw, ms);
        HdHomeGlassAt(hd, y, ms, from);
        if (cull)
        {
            HdCull(hd, from);
            if (ms > 0) After(ms + 30, () => { if (hd.ScrollGen == gen && _hd == hd) HdCull(hd); });
        }
        return ms;
    }

    /// <summary>首页上面那部分（顶栏、成就面板）的实时玻璃：滑走以后藏起来不再每帧取画面，滑回来之前再显出来。</summary>
    internal static bool HdDbgWarm;
    /// <summary>自测：停在下面时让合成器每帧都重画（1 → 1 的空动画），看滑回去第一帧那一下是不是闲下来以后资源被回收、重新分配。</summary>
    private void HdWarm(HdState hd, bool on)
    {
        if (!HdDbgWarm) return;
        try
        {
            if (!on) { hd.Body.StopAnimation("Opacity"); return; }
            var a = G.C.CreateScalarKeyFrameAnimation();
            a.InsertKeyFrame(0, 1); a.InsertKeyFrame(0.5f, 0.999f); a.InsertKeyFrame(1, 1); a.Duration = TimeSpan.FromSeconds(1);
            a.IterationBehavior = AnimationIterationBehavior.Forever;
            hd.Body.StartAnimation("Opacity", a);
        }
        catch (ObjectDisposedException) { }
    }
    /// <summary>
    /// 首页上面那部分（顶栏、成就面板……）的实时玻璃：整块滚出屏幕上沿的藏起来（不再每帧取画面），要露出来之前先显出来。
    /// y 是滚动目标；滚动途中两头都算（from），停稳以后再按目标收一次。
    /// </summary>
    private void HdHomeGlassAt(HdState hd, float y, double ms, float? from = null)
    {
        if (HdNoCull) return;
        var page = hd.Page;
        foreach (var (panel, g) in _glass)
        {
            if (g.Live == null || !Under(panel, page.Root) || Under(panel, hd.Root)) continue;
            float top = 0, h = panel.Size.Y;
            for (Visual? v = panel; v != null && v != page.Content && v != hd.Rw.Ui && v != page.Root; v = v.Parent) top += v.Offset.Y;
            bool Shown(float sy) => top + h - (sy + CsH) > 0;   // 首页内容层整体上移 ScrollY + CsH
            bool now = Shown(y) || (from is { } f && Shown(f));
            try { g.Live.Visible = now; } catch (ObjectDisposedException) { }
            if (now && !Shown(y) && ms > 0)
            {
                int gen = hd.ScrollGen;
                After(ms + 30, () => { if (hd.ScrollGen != gen || _hd != hd || g.Live is not { } live) return; try { live.Visible = false; } catch (ObjectDisposedException) { } });   // 玻璃这期间可能已经拆掉（12-09 日志里的空引用）
            }
        }
        static bool Under(Visual v, Visual r) { for (var p = v.Parent; p != null; p = p.Parent) if (p == r) return true; return false; }
    }

    /// <summary>
    /// 12-05：滑回去以后整块一次拆掉，合成器那一帧要放掉十几块实时玻璃的屏外图，顿 120 ms（这时首页已经停稳，看得出来）。
    /// 这时它已经在屏幕下面（合成器不画它），玻璃一块一块隔一帧拆，最后再拆剩下的（实测先整块藏起来本身就顿 100 ms，不藏）。
    /// </summary>
    private void HdDisposeGradually(HdState hd)
    {
        var panels = _glass.Keys.Where(p => { for (var q = p.Parent; q != null; q = q.Parent) if (q == hd.Root) return true; return false; }).ToList();
        // 12-22：图集里的玻璃只是一格，藏起来不再要放掉中间图，先全藏（不藏的话滑回首页后还要多算半秒）
        foreach (var p in panels) if (_glass.TryGetValue(p, out var g) && g.Live is { } lv) lv.Visible = false;
        void Next(int i)
        {
            if (i >= panels.Count)
            {
                HdDispose(hd);
                return;
            }
            GlassDrop(panels[i]);
            After(24, () => Next(i + 1));
        }
        Next(0);
    }

    private void HdDispose(HdState hd)
    {
        GlassDropUnder(hd.Root);
        foreach (var v in new Visual[] { hd.Root })
            try { (v.Parent as ContainerVisual)?.Children.Remove(v); } catch (ObjectDisposedException) { }
        foreach (var c in hd.Cc.Concat(hd.Qv).Concat(hd.Md).Concat(hd.Rows.SelectMany(r => r.Cards))) c.S?.Dispose();
        foreach (var r in hd.Rows) r.TitleS?.Dispose();
        hd.TitlesSurf?.Dispose();
        try { hd.Root.Dispose(); } catch (ObjectDisposedException) { }
    }

    private HdCard HdNewCard(ContainerVisual row, float x, float w, float h)
    {
        var v = G.Sprite(G.C.CreateSurfaceBrush(), relative: false);
        v.Offset = new Vector3(x, 0, 0);
        v.Size = new Vector2(w, h);
        row.Children.InsertAtTop(v);
        return new HdCard { V = v, X = x, W = w, H = h };
    }

    // ---------------- 画 ----------------

    private CanvasDrawingSession HdDraw(ref CompositionDrawingSurface? surf, SpriteVisual v, float w, float h)
    {
        float R = CsRaster;
        int pw = (int)Math.Ceiling(w * R), ph = (int)Math.Ceiling(h * R);
        if (surf == null || (int)surf.Size.Width != pw || (int)surf.Size.Height != ph) { surf?.Dispose(); surf = G.Surface(pw, ph); }
        ((CompositionSurfaceBrush)v.Brush).Surface = surf;
        v.Size = new Vector2(w, h);
        var ds = CanvasComposition.CreateDrawingSession(surf);
        ds.Clear(Colors.Transparent);
        ds.Transform = Matrix3x2.CreateScale(R);
        ds.Antialiasing = CanvasAntialiasing.Antialiased;
        return ds;
    }

    /// <summary>一排滚进来停稳时在屏幕上的 y（取背后亮度用）：下沿离屏幕底 HdBottomGap。</summary>
    private static float HdRestAt(float h) => CsH - HdBottomGap - h;

    // 往下滑那部分的背景暗度（首页底部的渐变压暗 RiFloor 最底下就到这个值）
    private const float HdFloorDim = 0.45f;

    /// <summary>
    /// 一块容器：和首页成就面板同一套液态玻璃（RwPanel 画高光 + 内容，GlassSync 在下面垫实时玻璃）。
    /// x / y 是在它所在那排里的位置，at 是那排静止时到屏幕的位移（取背后亮度用）；content 按容器左上角为原点画。
    /// 关了液态玻璃（外观设置）时退回染色 + 细边。
    /// </summary>
    private void HdPanel(HdState hd, ref CompositionDrawingSurface? surf, SpriteVisual v, float x, float y, float w, float h, float r, Vector2 at, Action<CanvasDrawingSession> content)
    {
        if (!RwGlass || hd.Rw.Sharp == null)
        {
            using var ds = HdDraw(ref surf, v, w, h);
            v.Offset = new Vector3(x, y, 0);
            HdGlass(ds, 0, 0, w, h, r);
            content(ds);
            return;
        }
        _lgNewHidden = true;
        try
        {
            RwPanel(hd.Rw, ref surf, v, (x, y, w, h, r, 0), hd.Rw.Raster, ds =>
            {
                var t = ds.Transform;
                ds.Transform = Matrix3x2.CreateTranslation(x, y) * t;
                content(ds);
                ds.Transform = t;
            }, at);
        }
        finally { _lgNewHidden = false; }
        HdCull(hd);
    }

    /// <summary>玻璃：染色 + 135° 的细锐高光边（左上亮、右下次亮）。</summary>
    private static void HdGlass(CanvasDrawingSession ds, float x, float y, float w, float h, float r)
    {
        ds.FillRoundedRectangle(x, y, w, h, r, r, HdTint);
        var stops = new[]
        {
            new CanvasGradientStop { Position = 0, Color = Color.FromArgb(150, 255, 255, 255) },
            new CanvasGradientStop { Position = 0.32f, Color = Color.FromArgb(16, 255, 255, 255) },
            new CanvasGradientStop { Position = 0.5f, Color = Color.FromArgb(0, 255, 255, 255) },
            new CanvasGradientStop { Position = 0.68f, Color = Color.FromArgb(16, 255, 255, 255) },
            new CanvasGradientStop { Position = 1, Color = Color.FromArgb(105, 255, 255, 255) },
        };
        using var b = new CanvasLinearGradientBrush(ds, stops) { StartPoint = new Vector2(x, y), EndPoint = new Vector2(x + w, y + h) };
        ds.DrawRoundedRectangle(x + 0.75f, y + 0.75f, w - 1.5f, h - 1.5f, r - 0.75f, r - 0.75f, b, 1.5f);
    }

    private static void HdText(CanvasDrawingSession ds, string s, float x, float y, float size, ushort weight, Color c, float width = 2000,
        CanvasHorizontalAlignment align = CanvasHorizontalAlignment.Left, int lines = 1, float? lineHeight = null)
    {
        if (string.IsNullOrEmpty(s)) return;
        using var l = TextKit.Layout(ds, s, TextKit.Ui(weight), size, width, align, lineHeight: lineHeight, maxLines: lines);
        ds.DrawTextLayout(l, x, y, c);
    }

    private void HdPaintTitles(HdState hd)
    {
        using var ds = HdDraw(ref hd.TitlesSurf, hd.Titles, CsW, HdT3 + 60);
        HdText(ds, "控制中心", HdEdge, HdT1, 32, 600, HdWhite);
        HdText(ds, "速览", HdEdge, HdT2, 32, 600, HdWhite);
        HdText(ds, "媒体与相册", HdEdge, HdT3, 32, 600, HdWhite);
    }

    private void HdPaintAll(HdState hd)
    {
        long t = System.Diagnostics.Stopwatch.GetTimestamp();
        for (int i = 0; i < hd.Cc.Count; i++) HdPaintCc(hd, i);
        HdSlow("paint cc", t); t = System.Diagnostics.Stopwatch.GetTimestamp();
        for (int i = 0; i < hd.Qv.Count; i++) HdPaintQv(hd, i);
        HdSlow("paint qv", t); t = System.Diagnostics.Stopwatch.GetTimestamp();
        HdPaintMd(hd);
        HdSlow("paint md", t); t = System.Diagnostics.Stopwatch.GetTimestamp();
        foreach (var r in hd.Rows) if (r.Shown) HdPaintRow(hd, r, onlyWaiting: true);
        HdSlow("paint store", t);
    }

    private void HdPaintCc(HdState hd, int i)
    {
        var c = hd.Cc[i];
        var it = HdCcItems[i];
        HdPanel(hd, ref c.S, c.V, c.X, 0, c.W, c.H, HdCcR, new Vector2(0, HdRestAt(HdCcH)), ds =>
        {
            using (var geo = LsIconGeo(ds, it.Id).Transform(Matrix3x2.CreateScale(56f / 50) * Matrix3x2.CreateTranslation(62, 60)))
                ds.FillGeometry(geo, HdWhite);
            HdText(ds, it.Name, 34, 100, 38, 600, HdWhite);
            HdText(ds, it.Desc, 34, 156, 26, 400, HdDim, c.W - 60);
        });
    }

    // ---------------- 速览 ----------------

    /// <summary>速览卡片里能选的项（二次确认后）：卡片内的矩形，设计单位。</summary>
    private List<(float X, float Y, float W, float H)> HdItems(HdState hd, int i)
    {
        var list = new List<(float, float, float, float)>();
        switch (HdQvItems[i].Kind)
        {
            case "news":
            {
                int n = Math.Min(3, _hdNews.Count - hd.Top[i]);
                if (n > 0) list.Add((24, 96, 472, 266));
                for (int k = 1; k < n; k++) list.Add((24, 366 + (k - 1) * 70, 472, 66));
                break;
            }
            case "friends":
                for (int k = 0; k < Math.Min(5, (_hdFriends?.Count ?? 0) - hd.Top[i]); k++) list.Add((24, 100 + k * 80, 472, 74));
                break;
            case "notice":
                for (int k = 0; k < Math.Min(4, (_hdNotices?.Count ?? 0) - hd.Top[i]); k++) list.Add((24, 102 + k * 98, 472, 90));
                break;
            case "disk":
                for (int k = 0; k < Math.Min(3, _hdDrives.Count - hd.Top[i]); k++) list.Add((24, 236 + k * 92, 472, 84));
                break;
            case "ach":
                for (int k = 0; k < Math.Min(4, _hdAch.Count - hd.Top[i]); k++) list.Add((24, 100 + k * 100, 472, 92));
                break;
        }
        return list;
    }

    private int HdQvCount(int i) => HdQvItems[i].Kind switch
    {
        "news" => _hdNews.Count, "friends" => _hdFriends?.Count ?? 0, "notice" => _hdNotices?.Count ?? 0, "disk" => _hdDrives.Count, "ach" => _hdAch.Count, _ => 0,
    };

    private static int HdVisible(string kind) => kind switch { "news" => 3, "friends" => 5, "notice" => 4, "disk" => 3, "ach" => 4, _ => 1 };

    private void HdPaintQv(HdState hd, int i)
    {
        var c = hd.Qv[i];
        var (kind, name, icon) = HdQvItems[i];
        float W = c.W;
        HdPanel(hd, ref c.S, c.V, c.X, 0, c.W, c.H, HdQvR, new Vector2(0, HdRestAt(HdQvW)), ds =>
        {
            LineIcons.Draw(ds, icon, 60, 58, 40, HdWhite, stroke: 1.6f);
            HdText(ds, name, 96, 38, 30, 600, HdWhite);
            int top = hd.Top[i];
            bool locked = hd.Lock && hd.Zone == 2 && hd.Idx[2] == i;
            void Empty(string s) => HdText(ds, s, 40, 230, 26, 400, HdDim, W - 80, CanvasHorizontalAlignment.Center);
            switch (kind)
            {
                case "news":
                {
                    if (_hdNews.Count == 0) { Empty("正在读取"); break; }
                    var n0 = _hdNews[Math.Min(top, _hdNews.Count - 1)];
                    var img = n0.Image != null ? HdImage(n0.Image) : null;
                    using (var clip = CanvasGeometry.CreateRoundedRectangle(ds, 40, 104, 440, 150, 16, 16))
                    using (ds.CreateLayer(1, clip))
                    {
                        ds.FillRectangle(40, 104, 440, 150, Color.FromArgb(40, 255, 255, 255));
                        if (img != null) HdDrawCover(ds, img, 40, 104, 440, 150);
                    }
                    HdText(ds, n0.Title, 40, 268, 26, 600, HdWhite, 440, lines: 2, lineHeight: 34);
                    HdText(ds, $"{n0.Source} · {HdWhen(n0.Time)}", 40, 338, 21, 400, HdDim, 440);
                    for (int k = 1; k < 3 && top + k < _hdNews.Count; k++)
                    {
                        var n = _hdNews[top + k];
                        float y = 376 + (k - 1) * 70;
                        HdText(ds, n.Title, 40, y, 23, 500, HdWhite, 440);
                        HdText(ds, $"{n.Source} · {HdWhen(n.Time)}", 40, y + 31, 19, 400, HdDim, 440);
                    }
                    break;
                }
                case "friends":
                {
                    if (_hdFriends == null) { Empty(HdFriendsNote ?? "正在读取"); break; }
                    int on = _hdFriends.Count(f => f.State != 0);
                    HdText(ds, $"{on} 在线", 0, 40, 26, 500, HdDim, W - 40, CanvasHorizontalAlignment.Right);
                    if (_hdFriends.Count == 0) { Empty("还没有好友"); break; }
                    for (int k = 0; k < 5 && top + k < _hdFriends.Count; k++)
                    {
                        var f = _hdFriends[top + k];
                        float y = 100 + k * 80;
                        var av = f.Avatar != null ? HdImage(f.Avatar) : null;
                        using (var clip = CanvasGeometry.CreateCircle(ds, 69, y + 37, 29))
                        using (ds.CreateLayer(f.State == 0 ? 0.55f : 1f, clip))
                        {
                            ds.FillCircle(69, y + 37, 29, Color.FromArgb(60, 255, 255, 255));
                            if (av != null) ds.DrawImage(av, new Windows.Foundation.Rect(40, y + 8, 58, 58), av.Bounds);
                        }
                        var dot = f.Game != null ? Color.FromArgb(255, 0x8B, 0xC3, 0x4A) : f.State != 0 ? Color.FromArgb(255, 0x57, 0xB3, 0xF5) : Color.FromArgb(255, 0x7A, 0x7C, 0x84);
                        ds.FillCircle(91, y + 59, 8, Color.FromArgb(255, 0x22, 0x23, 0x28));
                        ds.FillCircle(91, y + 59, 5.5f, dot);
                        HdText(ds, f.Name, 116, y + 6, 25, 600, HdWhite, W - 150);
                        HdText(ds, HomeFeeds.FriendStatus(f), 116, y + 39, 20, 400, HdDim, W - 150);
                    }
                    break;
                }
                case "notice":
                {
                    if (_hdNotices == null) { Empty(HomeFeeds.NoticeDenied ? "在 Windows 设置里允许游戏库读取通知" : "正在读取"); break; }
                    if (_hdNotices.Count == 0) { Empty("没有新通知"); break; }
                    for (int k = 0; k < 4 && top + k < _hdNotices.Count; k++)
                    {
                        var n = _hdNotices[top + k];
                        float y = 102 + k * 98;
                        HdText(ds, n.App.Length > 0 ? $"{n.App} · {HdWhen(n.Time)}" : HdWhen(n.Time), 40, y + 8, 19, 400, HdDim, W - 80);
                        HdText(ds, n.Title, 40, y + 34, 24, 600, HdWhite, W - 80);
                        if (n.Body.Length > 0) HdText(ds, n.Body, 40, y + 64, 19, 400, HdDim, W - 80);
                    }
                    break;
                }
                case "disk":
                {
                    long free = _hdDrives.Sum(d => d.Free);
                    if (_hdDrives.Count == 0) { Empty("正在读取"); break; }
                    string big = HdGb(free);
                    using (var l = TextKit.Layout(ds, big, TextKit.Num(600), 80, 440, CanvasHorizontalAlignment.Left))
                    {
                        ds.DrawTextLayout(l, 40, 100, HdWhite);
                        HdText(ds, "GB 可用", 40 + (float)l.LayoutBounds.Width + 10, 146, 28, 500, HdDim);
                    }
                    for (int k = 0; k < 3 && top + k < _hdDrives.Count; k++)
                    {
                        var d = _hdDrives[top + k];
                        float y = 236 + k * 92;
                        HdText(ds, d.Label, 40, y + 10, 25, 600, HdWhite);
                        HdText(ds, $"{HdGb(d.Free)} GB / {HdGb(d.Total)} GB", 0, y + 12, 22, 400, HdDim, W - 40, CanvasHorizontalAlignment.Right);
                        float bw = W - 80, used = d.Total > 0 ? (float)(d.Total - d.Free) / d.Total : 0;
                        ds.FillRoundedRectangle(40, y + 54, bw, 8, 4, 4, Color.FromArgb(46, 255, 255, 255));
                        ds.FillRoundedRectangle(40, y + 54, Math.Max(8, bw * used), 8, 4, 4, used > 0.9f ? Color.FromArgb(255, 0xFF, 0x8A, 0x80) : HdWhite);
                    }
                    break;
                }
                case "ach":
                {
                    if (_hdAch.Count == 0) { Empty(_hdAchAt == 0 ? "正在读取" : "还没有解锁成就"); break; }
                    for (int k = 0; k < 4 && top + k < _hdAch.Count; k++)
                    {
                        var r = _hdAch[top + k];
                        float y = 100 + k * 100;
                        var ic = r.A.Icon != null ? HdImage(r.A.Icon) : null;
                        using (var clip = CanvasGeometry.CreateRoundedRectangle(ds, 40, y + 6, 80, 80, 14, 14))
                        using (ds.CreateLayer(1, clip))
                        {
                            ds.FillRectangle(40, y + 6, 80, 80, Color.FromArgb(50, 255, 255, 255));
                            if (ic != null) ds.DrawImage(ic, new Windows.Foundation.Rect(40, y + 6, 80, 80), ic.Bounds);
                        }
                        HdText(ds, r.A.Name, 140, y + 14, 25, 600, HdWhite, W - 180);
                        HdText(ds, DateTimeOffset.FromUnixTimeSeconds(r.A.UnlockTime).ToLocalTime().ToString("M月d日"), 140, y + 50, 20, 400, HdDim, W - 180);
                    }
                    break;
                }
            }
            // 锁在卡片里：列表还有更多时右边一条细滚动指示
            int total = HdQvCount(i), vis = HdVisible(kind);
            if (locked && total > vis)
            {
                float trackY = 104, trackH = c.H - 140, th = Math.Max(30, trackH * vis / total), ty = trackY + (trackH - th) * top / Math.Max(1, total - vis);
                ds.FillRoundedRectangle(W - 14, ty, 4, th, 2, 2, Color.FromArgb(120, 255, 255, 255));
            }
        });
    }

    private string? HdFriendsNote;

    private static string HdGb(long bytes) => (bytes / 1_073_741_824.0).ToString(bytes >= 100L * 1_073_741_824 ? "0" : "0.#");

    private static string HdWhen(DateTimeOffset t)
    {
        if (t == DateTimeOffset.MinValue) return "";
        var local = t.ToLocalTime();
        var days = (DateTime.Today - local.Date).TotalDays;
        return days < 1 ? local.ToString("HH:mm") : days < 2 ? "昨天" : local.ToString("M月d日");
    }

    /// <summary>铺满裁切（新闻题图、截图）。</summary>
    private static void HdDrawCover(CanvasDrawingSession ds, CanvasBitmap img, float x, float y, float w, float h)
    {
        var b = img.Size;
        double k = Math.Max(w / b.Width, h / b.Height), sw = w / k, sh = h / k;
        ds.DrawImage(img, new Windows.Foundation.Rect(x, y, w, h), new Windows.Foundation.Rect((b.Width - sw) / 2, (b.Height - sh) / 2, sw, sh));
    }

    /// <summary>网络 / 本地图片：有就给，没有就后台去拿，拿到了重画负一屏。</summary>
    private CanvasBitmap? HdImage(string src)
    {
        if (_hdImg.TryGetValue(src, out var bmp)) return bmp;
        if (_hdImgBusy.Add(src)) _ = HdFetchImage(src);
        return null;
    }

    private async Task HdFetchImage(string src)
    {
        CanvasBitmap? bmp = null;
        try
        {
            string? file = src.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? await AgFetchThumb(src) : src;
            if (file != null && File.Exists(file)) bmp = await CanvasBitmap.LoadAsync(G.Device, file);
        }
        catch (Exception ex) { Log.Warn($"home down image: {ex.Message}"); }
        _hdImg[src] = bmp;
        _hdImgBusy.Remove(src);
        if (_hdImg.Count > 160)
            foreach (var k in _hdImg.Keys.Take(60).ToList()) { _hdImg[k]?.Dispose(); _hdImg.Remove(k); }
        if (_hd is { } hd && bmp != null) HdRepaintSoon(hd);
    }

    private bool _hdRepaintQueued;
    private void HdRepaintSoon(HdState hd)
    {
        if (_hdRepaintQueued) return;
        _hdRepaintQueued = true;
        After(60, () => { _hdRepaintQueued = false; if (_hd == hd) HdPaintAll(hd); });
    }

    // ---------------- 媒体 ----------------

    private void HdPaintMd(HdState hd)
    {
        var shots = hd.Shots;
        while (hd.Md.Count < Math.Max(1, shots.Count)) hd.Md.Add(HdNewCard(hd.RowMd, HdEdge + hd.Md.Count * HdMdStep, HdMdW, HdMdH));
        for (int i = 0; i < hd.Md.Count; i++)
        {
            var c = hd.Md[i];
            if (i >= shots.Count)
            {
                string note = shots.Count == 0 && _hdShotsRead ? "还没有截图" : "正在读取";
                HdPanel(hd, ref c.S, c.V, c.X, 0, c.W, c.H, HdMdR, new Vector2(0, HdRestAt(HdMdH)), ds =>
                    HdText(ds, note, 0, c.H / 2 - 16, 24, 400, HdDim, c.W, CanvasHorizontalAlignment.Center));
                continue;
            }
            // 截图本身铺满整块，不用玻璃（占位卡换成截图时把垫的玻璃拆掉）
            GlassDrop(c.V);
            c.V.Offset = new Vector3(c.X, 0, 0);
            using var ds = HdDraw(ref c.S, c.V, c.W, c.H);
            using var clip = CanvasGeometry.CreateRoundedRectangle(ds, 0, 0, c.W, c.H, HdMdR, HdMdR);
            var s = shots[i];
            var img = HdImage(s.Path);
            using (ds.CreateLayer(1, clip))
            {
                ds.FillRectangle(0, 0, c.W, c.H, Color.FromArgb(60, 255, 255, 255));
                if (img != null) HdDrawCover(ds, img, 0, 0, c.W, c.H);
                using var shade = new CanvasLinearGradientBrush(ds, Color.FromArgb(0, 0, 0, 0), Color.FromArgb(150, 0, 0, 0)) { StartPoint = new Vector2(0, c.H - 90), EndPoint = new Vector2(0, c.H) };
                ds.FillRectangle(0, c.H - 90, c.W, 90, shade);
            }
            HdText(ds, $"{s.Game} · {s.Time:M月d日}", 20, c.H - 44, 20, 500, HdWhite, c.W - 40);
        }
    }

    private bool _hdShotsRead;

    // ---------------- 数据 ----------------

    /// <summary>UI 线程上一段活超过 25 ms 就记一笔（12-05 查往下滑以后按键发钝）。</summary>
    private static void HdSlow(string what, long t0)
    {
        double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        if (ms > 25) Log.Info($"home down slow: {what} {ms:0} ms");
    }

    private void HdLoad(HdState hd)
    {
        long now = Environment.TickCount64, t;
        _ = Task.Run(HomeFeeds.Drives).ContinueWith(t => _dq.TryEnqueue(() => { if (t.Status == TaskStatus.RanToCompletion) _hdDrives = t.Result; if (_hd == hd) HdPaintQvKind(hd, "disk"); }));
        t = System.Diagnostics.Stopwatch.GetTimestamp(); if (now - _hdNewsAt > 10 * 60_000 || _hdNews.Count == 0) _ = HdLoadNews(hd); HdSlow("news start", t);
        t = System.Diagnostics.Stopwatch.GetTimestamp(); if (now - _hdFriendsAt > 60_000 || _hdFriends == null) _ = HdLoadFriends(hd); HdSlow("friends start", t);
        t = System.Diagnostics.Stopwatch.GetTimestamp(); if (now - _hdAchAt > 60_000) _ = HdLoadAch(hd); HdSlow("ach start", t);
        t = System.Diagnostics.Stopwatch.GetTimestamp(); _ = HdLoadNotices(hd, ask: !_hdNoticeAsked); HdSlow("notices start", t);
        t = System.Diagnostics.Stopwatch.GetTimestamp(); _ = HdLoadShots(hd); HdSlow("shots start", t);
        _ = HdLoadStore(hd);
    }

    private async Task HdLoadNews(HdState hd)
    {
        _hdNewsAt = Environment.TickCount64;
        var list = await HomeFeeds.NewsAsync();
        if (list.Count > 0) _hdNews = list;
        if (_hd == hd) HdPaintQvKind(hd, "news");
    }

    private async Task HdLoadFriends(HdState hd)
    {
        _hdFriendsAt = Environment.TickCount64;
        try
        {
            var root = Steam.Root();
            var dir = root == null ? null : Steam.UserDir(root);
            if (dir == null || !uint.TryParse(Path.GetFileName(dir), out var acct)) { HdFriendsNote = "没有登录 Steam"; _hdFriends = null; }
            else
            {
                string id = (76561197960265728UL + acct).ToString();
                if (!_steamCloud.HasKey(id)) { HdFriendsNote = "在设置里填 Steam Web API Key 后显示好友"; _hdFriends = null; }
                else
                {
                    string key = _steamCloud.ReadKey(id);
                    var list = await Task.Run(() => HomeFeeds.FriendsAsync(id, key));
                    _hdFriends = list;
                    HdFriendsNote = null;
                }
            }
        }
        catch (Exception ex) { Log.Warn($"home down friends: {ex.Message}"); HdFriendsNote ??= "暂时读不到好友"; }
        if (_hd == hd) HdPaintQvKind(hd, "friends");
    }

    private async Task HdLoadAch(HdState hd)
    {
        var list = await Task.Run(() => HomeFeeds.RecentAchievements(12));
        _hdAch = list;
        _hdAchAt = Environment.TickCount64;
        if (_hd == hd) HdPaintQvKind(hd, "ach");
    }

    private async Task HdLoadNotices(HdState hd, bool ask)
    {
        if (ask) _hdNoticeAsked = true;
        var list = await HomeFeeds.NoticesAsync(ask);
        string Key(List<NoticeItem>? l) => l == null ? "-" : string.Join("|", l.Select(n => n.Id));
        bool changed = Key(list) != Key(_hdNotices);
        _hdNotices = list;
        if (_hd == hd && changed)
        {
            int i = Array.FindIndex(HdQvItems, q => q.Kind == "notice");
            hd.Top[i] = Math.Clamp(hd.Top[i], 0, Math.Max(0, (list?.Count ?? 0) - 1));
            HdClampInner(hd);
            long t = System.Diagnostics.Stopwatch.GetTimestamp();
            HdPaintQv(hd, i);
            HdSlow("paint notices", t);
            if (hd.Lock) HdFocus(hd, move: true);
        }
    }

    private async Task HdLoadShots(HdState hd)
    {
        try
        {
            var lib = _lib;
            var all = await Task.Run(() => Captures.Scan(lib));
            hd.Shots = all.OrderByDescending(c => c.Time).Take(10).ToList();
        }
        catch (Exception ex) { Log.Warn($"home down shots: {ex.Message}"); }
        _hdShotsRead = true;
        long t = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_hd == hd) { HdPaintMd(hd); HdFocus(hd, move: false); }
        HdSlow("paint shots", t);
    }

    private void HdPaintQvKind(HdState hd, string kind)
    {
        int i = Array.FindIndex(HdQvItems, q => q.Kind == kind);
        long t = System.Diagnostics.Stopwatch.GetTimestamp();
        if (i >= 0 && i < hd.Qv.Count) HdPaintQv(hd, i);
        HdSlow("paint " + kind, t);
    }

    // ---------------- 焦点 ----------------

    private (float X, float Y, float W, float H, float R) HdRect(HdState hd)
    {
        // 焦点框住在这部分（Root）里面，跟着整页一起滚：纵向用这部分自己的坐标，横向是屏幕坐标（扣掉那一排的横向滚动）
        switch (hd.Zone)
        {
            case 1: { var c = hd.Cc[hd.Idx[1]]; return (c.X - hd.XCc, HdCcY, c.W, c.H, HdCcR); }
            case 2:
            {
                var c = hd.Qv[hd.Idx[2]];
                float x = c.X - hd.XQv, y = HdQvY;
                if (hd.Lock)
                {
                    var items = HdItems(hd, hd.Idx[2]);
                    if (hd.Inner < items.Count) { var r = items[hd.Inner]; return (x + r.X, y + r.Y, r.W, r.H, 20); }
                }
                return (x, y, c.W, c.H, HdQvR);
            }
            case 3: { var c = hd.Md[Math.Min(hd.Idx[3], hd.Md.Count - 1)]; return (c.X - hd.XMd, HdMdY, c.W, c.H, HdMdR); }
            default:
            {
                var row = HdRowOf(hd, hd.Zone)!;
                var c = row.Cards[Math.Clamp(hd.Idx[hd.Zone], 0, row.Cards.Count - 1)];
                return (c.X - row.X, row.Y, c.W, c.H, row.R);
            }
        }
    }

    /// <summary>行内横向滚动：焦点卡整张留在左右两条 38 的边以内。</summary>
    private static float HdKeep(float scroll, float x, float w, float end)
    {
        float t = scroll;
        if (x - HdEdge < t) t = x - HdEdge;
        if (x + w + HdEdge > t + CsW) t = x + w + HdEdge - CsW;
        return Math.Clamp(t, 0, Math.Max(0, end));
    }

    private void HdFocus(HdState hd, bool move)
    {
        float endCc = Math.Max(0, HdEdge + HdCcItems.Length * HdCcStep - (HdCcStep - HdCcW) + HdEdge - CsW);
        float endQv = Math.Max(0, HdEdge + HdQvItems.Length * HdQvStep - (HdQvStep - HdQvW) + HdEdge - CsW);
        float endMd = Math.Max(0, HdEdge + hd.Md.Count * HdMdStep - (HdMdStep - HdMdW) + HdEdge - CsW);
        void To(Visual v, Vector3 at) { if (move && !Reduced) v.StartAnimation("Offset", RwSpring(at, 600)); else { v.StopAnimation("Offset"); v.Offset = at; } }
        if (hd.Zone == 1) hd.XCc = HdKeep(hd.XCc, hd.Cc[hd.Idx[1]].X, HdCcW, endCc);
        if (hd.Zone == 2) hd.XQv = HdKeep(hd.XQv, hd.Qv[hd.Idx[2]].X, HdQvW, endQv);
        if (hd.Zone == 3) { hd.Idx[3] = Math.Clamp(hd.Idx[3], 0, hd.Md.Count - 1); hd.XMd = HdKeep(hd.XMd, hd.Md[hd.Idx[3]].X, HdMdW, endMd); }
        if (HdRowOf(hd, hd.Zone) is { } fr)
        {
            int k = hd.Idx[hd.Zone] = Math.Clamp(hd.Idx[hd.Zone], 0, fr.Cards.Count - 1);
            fr.X = HdKeep(fr.X, fr.Cards[k].X, fr.W, HdRowEnd(fr));
            To(fr.Box, new Vector3(-fr.X, fr.Y, 0));
        }
        To(hd.RowCc, new Vector3(-hd.XCc, HdCcY, 0));
        To(hd.RowQv, new Vector3(-hd.XQv, HdQvY, 0));
        To(hd.RowMd, new Vector3(-hd.XMd, HdMdY, 0));
        var r = HdRect(hd);
        CurToCocoon(hd.Cur, r.X, r.Y, r.W, r.H, r.R, move && !Reduced);
        // 纵向：只滚到刚好把焦点那一排（连同标题）整个露出来，已经在屏幕里就不动（12-05 jinyu：无极滑动，不再按排 / 按屏吸附）
        var (top, bottom) = HdZoneSpan(hd, hd.Zone);
        float y = hd.ScrollY;
        if (bottom - y > CsH - HdBottomGap) y = bottom - (CsH - HdBottomGap);
        if (top - y < HdTopGap) y = top - HdTopGap;
        HdScroll(hd, y, move);
    }

    /// <summary>一排在这部分里的纵向范围：标题顶到卡片底。</summary>
    private static (float Top, float Bottom) HdZoneSpan(HdState hd, int zone) => zone switch
    {
        1 => (HdT1, HdCcY + HdCcH),
        2 => (HdT2, HdQvY + HdQvW),
        3 => (HdT3, HdMdY + HdMdH),
        _ => HdRowOf(hd, zone) is { } r ? (r.TitleY, r.Y + r.H) : (HdT3, HdMdY + HdMdH),
    };

    /// <summary>
    /// 屏幕外的卡片（一排里滚到右边外面的、没滚到的那一排）先把垫的实时玻璃藏起来：每块实时玻璃每帧都要对背景取三次画面，
    /// 十几块一起取，滑动时只剩 24 帧。按滚动的目标位置判断；横向滚动时把滚动途中扫过的范围都算上（HdSwept），停稳了再收一次
    /// （12-22：原来不管滚不滚都多留一张卡宽，屏幕外白算 2–3 块，往下滑因此到不了 120 帧）。
    /// </summary>
    internal static bool HdNoCull;   // 自测用：不藏屏幕外的玻璃

    /// <summary>一排卡片最近 0.7 秒里横向滚动到过 / 要去的范围（弹簧还在走，途中经过的卡都得显着）。</summary>
    private (float Lo, float Hi) HdSwept(HdState hd, List<HdCard> cards, float sx)
    {
        long now = Environment.TickCount64;
        if (!hd.Swept.TryGetValue(cards, out var s)) { hd.Swept[cards] = (sx, sx, sx, 0); return (sx, sx); }
        if (s.At != 0 && now - s.At > 700) s = (s.X, s.X, s.X, 0);
        if (MathF.Abs(s.X - sx) > 0.5f)
        {
            s = (MathF.Min(s.Lo, sx), MathF.Max(s.Hi, sx), sx, now);
            After(760, () => { if (_hd == hd) HdCull(hd); });
        }
        hd.Swept[cards] = s;
        return (s.Lo, s.Hi);
    }

    private void HdCull(HdState hd, float? alsoScrollY = null)
    {
        if (HdNoCull) return;
        bool InY(float rowY, float h, float sy) => rowY - sy + h > 0 && rowY - sy < CsH;
        void Row(List<HdCard> cards, float rowY, float sx)
        {
            var (lo, hi) = HdSwept(hd, cards, sx);
            foreach (var c in cards)
            {
                if (!_glass.TryGetValue(c.V, out var g) || g.Live == null) continue;
                bool on = c.X + c.W - lo > -40 && c.X - hi < CsW + 40 && (InY(rowY, c.H, hd.ScrollY) || (alsoScrollY is { } a && InY(rowY, c.H, a)));
                try { g.Live.Visible = on; } catch (ObjectDisposedException) { }
            }
        }
        Row(hd.Cc, HdCcY, hd.XCc);
        Row(hd.Qv, HdQvY, hd.XQv);
        Row(hd.Md, HdMdY, hd.XMd);
        foreach (var r in hd.Rows) if (r.Shown) Row(r.Cards, r.Y, r.X);
    }

    private void HdClampInner(HdState hd)
    {
        if (!hd.Lock || hd.Zone != 2) return;
        int n = HdItems(hd, hd.Idx[2]).Count;
        if (n == 0) { hd.Lock = false; hd.Inner = 0; return; }
        hd.Inner = Math.Clamp(hd.Inner, 0, n - 1);
    }

    // ---------------- 输入 ----------------

    private void HdMove(Direction dir)
    {
        if (_hd is not { } hd) return;
        float pan = dir == Direction.Left ? -0.4f : dir == Direction.Right ? 0.4f : 0;
        if (hd.Lock)
        {
            int i = hd.Idx[2], total = HdQvCount(i), vis = HdVisible(HdQvItems[i].Kind);
            int abs = hd.Top[i] + hd.Inner;
            if (dir is Direction.Left or Direction.Right) { Cue(Sfx.Bump, pan: pan * 1.5f); return; }
            int next = abs + (dir == Direction.Down ? 1 : -1);
            if (next < 0 || next >= total) { Cue(Sfx.Bump); return; }
            // 焦点停在可见范围里；走到边上整张列表滚一行
            int top = hd.Top[i];
            if (next < top) top = next;
            if (next >= top + vis) top = next - vis + 1;
            bool scrolled = top != hd.Top[i];
            hd.Top[i] = top;
            hd.Inner = next - top;
            if (scrolled) HdPaintQv(hd, i);
            HdFocus(hd, move: true);
            return;
        }
        switch (hd.Zone)
        {
            default:
            {
                int z = hd.Zone, n = z == 1 ? hd.Cc.Count : z == 2 ? hd.Qv.Count : z == 3 ? Math.Max(1, hd.Shots.Count) : HdRowOf(hd, z)?.Cards.Count ?? 1;
                if (dir is Direction.Left or Direction.Right)
                {
                    int j = hd.Idx[z] + (dir == Direction.Right ? 1 : -1);
                    if (j < 0 || j >= n) { Cue(Sfx.Bump, pan: pan * 1.5f); return; }
                    hd.Idx[z] = j;
                    break;
                }
                if (dir == Direction.Up && z == 1) { Cue(Sfx.Back); HdClose(); return; }   // 控制中心再往上 = 回首页的游戏卡
                var zones = HdZones(hd);
                int at = zones.IndexOf(z) + (dir == Direction.Up ? -1 : 1);
                if (at < 0 || at >= zones.Count) { Cue(Sfx.Bump); return; }
                int to = zones[at];
                var from = HdRect(hd);
                hd.Zone = to;
                hd.Idx[to] = HdNearest(hd, to, from.X + from.W / 2);
                break;
            }
        }
        CuePan(pan);
        HdFocus(hd, move: true);
    }

    /// <summary>换排时按屏幕上的横向位置挑最近的一张（按那一排现在的滚动位置算）。</summary>
    private int HdNearest(HdState hd, int zone, float cx)
    {
        var (list, scroll) = zone switch { 1 => (hd.Cc, hd.XCc), 2 => (hd.Qv, hd.XQv), 3 => (hd.Md, hd.XMd), _ => (HdRowOf(hd, zone)!.Cards, HdRowOf(hd, zone)!.X) };
        int n = zone == 3 ? Math.Min(list.Count, Math.Max(1, hd.Shots.Count)) : list.Count;
        int best = 0; float bd = float.MaxValue;
        for (int i = 0; i < n; i++) { float d = Math.Abs(list[i].X - scroll + list[i].W / 2 - cx); if (d < bd) { bd = d; best = i; } }
        return best;
    }

    private void HdActivate()
    {
        if (_hd is not { } hd) return;
        switch (hd.Zone)
        {
            case 1: Cue(Sfx.ModalShow); HdGo(HdCcItems[hd.Idx[1]].Id); return;
            case 2:
            {
                int i = hd.Idx[2];
                if (!hd.Lock)
                {
                    if (HdItems(hd, i).Count == 0) { Cue(Sfx.Bump); return; }
                    Cue(Sfx.Activate);
                    hd.Lock = true;
                    hd.Inner = 0;
                    if (hd.Top[i] != 0) { hd.Top[i] = 0; }
                    HdPaintQv(hd, i);
                    HdFocus(hd, move: true);
                    return;
                }
                HdOpenItem(hd, i, hd.Top[i] + hd.Inner);
                return;
            }
            case 3:
            {
                if (hd.Idx[3] >= hd.Shots.Count) { Cue(Sfx.Bump); return; }
                Cue(Sfx.ModalShow);
                _shKeepOnce = hd.Shots[hd.Idx[3]].Path;
                HdGo("shot");
                return;
            }
            default: HdOpenStore(hd, hd.Zone, hd.Idx[hd.Zone]); return;
        }
    }

    private bool HdBack()
    {
        if (_hd is not { } hd) return false;
        if (hd.Lock)
        {
            Cue(Sfx.Back);
            hd.Lock = false;
            int i = hd.Idx[2];
            hd.Top[i] = 0;
            HdPaintQv(hd, i);
            HdFocus(hd, move: true);
            return true;
        }
        Cue(Sfx.Back);
        HdClose();
        return true;
    }

    /// <summary>速览卡片里第二次确认：跳到这一项。</summary>
    private void HdOpenItem(HdState hd, int card, int k)
    {
        try
        {
            switch (HdQvItems[card].Kind)
            {
                case "news" when k < _hdNews.Count:
                    Cue(Sfx.Launch); HdShell(_hdNews[k].Link); return;
                case "friends" when _hdFriends != null && k < _hdFriends.Count:
                    Cue(Sfx.Launch); HdShell("steam://url/SteamIDPage/" + _hdFriends[k].SteamId); return;
                case "notice":
                    Cue(Sfx.Launch); HdShell("ms-actioncenter:"); return;
                case "disk" when k < _hdDrives.Count:
                    Cue(Sfx.Launch); HdShell(_hdDrives[k].Root); return;
                case "ach" when k < _hdAch.Count:
                {
                    var r = _hdAch[k];
                    var g = _lib.Games.FirstOrDefault(x => x.Platform == "steam" && x.Id == r.AppId)
                        ?? new LibraryItem { Id = r.AppId, Title = "成就", Platform = "steam", Kind = ItemKind.Game };
                    Cue(Sfx.ModalShow);
                    RsOpen(g, hd.Page, AcPage(g, r.A.Id));
                    return;
                }
            }
        }
        catch (Exception ex) { Log.Warn($"home down open item: {ex.Message}"); }
        Cue(Sfx.Bump);
    }

    private void HdShell(string target)
    {
        Log.Info($"home down → {(target.StartsWith("http") ? new Uri(target).Host : target.Split('/')[0])}");
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warn($"home down shell: {ex.Message}"); Toast("打不开"); }
    }

    /// <summary>进控制中心页面（和左侧栏同一条路），页面退出时回负一屏。</summary>
    private void HdGo(string id)
    {
        Log.Info($"home down → {id}");
        CpReset();
        OpenControlCenter(quiet: true);
        LtApplyBg();
        _hdFrom = id;
        switch (id)
        {
            case "perf": OpenPerf(); break;
            case "pad": OpenGamepad(); break;
            case "disp": _cpComp = "disp"; OpenDisplay(); break;
            case "sys": OpenSystem(); break;
            case "set": OpenSettingsPage(); if (!CpSettingsIds.Contains(_stCat)) StCategoryJump(0); break;
            case "shot": OpenShots(); break;
        }
    }

    /// <summary>负一屏进的页面退到底：收起控制中心，负一屏还在原处。处理了返回 true。</summary>
    private bool HdPageClosed()
    {
        if (_hdFrom is not { } id || !_ccOpen) return false;
        After(1, () =>
        {
            if (_hdFrom != id || !_ccOpen || LsAnyPageOpen) return;
            _hdFrom = null;
            CloseControlCenter();
            if (_hd is { } hd) { _ = HdLoadNotices(hd, ask: false); _ = HdLoadShots(hd); }
            Log.Info($"home down ← {id}");
        });
        return true;
    }

    // ---------------- 触摸 ----------------

    private (uint Id, double X0, double Y0, float S0, int Axis, int Row, float X0Scroll)? _hdTouch;
    // 纵向拖动的速度（松手惯性用）：最近一段的位移 / 时间，指数平滑
    private double _hdVy, _hdLastY;
    private ulong _hdLastT;

    /// <summary>负一屏开着：接管点按和拖动；首页卡片排上往上划 = 打开负一屏。</summary>
    private bool HdPointerDown(PointerRoutedEventArgs e, Microsoft.UI.Input.PointerPoint pt)
    {
        if (!CsActive || _cs?.Page is not { Tab: 0 } page || _rm != null || _rs != null || _rq != null || SpOpenNow || LsOpenNow) return false;
        var (x, y) = CsLocal(pt.Position.X, pt.Position.Y);
        if (_hd is not { Open: true } hd)
        {
            // 首页：只在卡片排上往上划才开（点按、横划照旧交给首页）
            if (y < RwY - 40) return false;
            _hdTouch = (pt.PointerId, x, y, 0, -1, -1, 0);
            return false;
        }
        hd.ScrollGen++;   // 正在滚（惯性 / 手柄）的那一段：从现在的目标接着拖
        _hdVy = 0; _hdLastY = y; _hdLastT = pt.Timestamp;
        int row = y + hd.ScrollY >= HdMdY && y + hd.ScrollY <= HdMdY + HdMdH ? 3 : y + hd.ScrollY >= HdQvY && y + hd.ScrollY <= HdQvY + HdQvW ? 2 : y + hd.ScrollY >= HdCcY && y + hd.ScrollY <= HdCcY + HdCcH ? 1 : 0;
        if (row == 0) foreach (var r in hd.Rows) if (r.Shown && y + hd.ScrollY >= r.Y && y + hd.ScrollY <= r.Y + r.H) row = r.Zone;
        float s0 = row == 1 ? hd.XCc : row == 2 ? hd.XQv : row == 3 ? hd.XMd : HdRowOf(hd, row)?.X ?? 0;
        _hdTouch = (pt.PointerId, x, y, hd.ScrollY, 0, row, s0);
        _rootEl.CapturePointer(e.Pointer);
        e.Handled = true;
        return true;
    }

    private bool HdPointerMove(PointerRoutedEventArgs e)
    {
        if (_hdTouch is not { } t || e.Pointer.PointerId != t.Id) return false;
        var pt = e.GetCurrentPoint(_rootEl);
        var (x, y) = CsLocal(pt.Position.X, pt.Position.Y);
        double dx = x - t.X0, dy = y - t.Y0;
        if (_hd is not { Open: true } hd)
        {
            // 首页往上划：页面直接跟着手指往上走（下面这部分从屏幕下沿接上来），这一下拖动从此归这里管
            if (t.Axis == -1 && dy < -24 && Math.Abs(dy) > Math.Abs(dx) * 1.4 && _cs?.Page is { } p)
            {
                HdOpen(p, touch: true);
                if (_hd is not { Open: true } opened) { _hdTouch = null; return false; }
                _pagePointer.Cancel(t.Id);
                _drag = null;
                CsDragEnd();
                _rootEl.CapturePointer(e.Pointer);
                _hdTouch = (t.Id, t.X0, t.Y0, -CsH, 2, 0, 0);
                _hdVy = 0; _hdLastY = y; _hdLastT = pt.Timestamp;
                opened.ScrollGen++;
                HdDragTo(opened, -CsH - (float)dy);
                e.Handled = true;
                return true;
            }
            if (Math.Abs(dx) > 40) _hdTouch = null;
            return false;
        }
        int axis = t.Axis;
        if (axis == 0 && Math.Max(Math.Abs(dx), Math.Abs(dy)) > 12) axis = Math.Abs(dx) > Math.Abs(dy) ? 1 : 2;
        _hdTouch = t with { Axis = axis };
        if (axis == 1 && t.Row >= 1)
        {
            var sr = HdRowOf(hd, t.Row);
            float end = sr != null ? HdRowEnd(sr) : t.Row switch
            {
                1 => Math.Max(0, HdEdge + HdCcItems.Length * HdCcStep - (HdCcStep - HdCcW) + HdEdge - CsW),
                2 => Math.Max(0, HdEdge + HdQvItems.Length * HdQvStep - (HdQvStep - HdQvW) + HdEdge - CsW),
                _ => Math.Max(0, HdEdge + hd.Md.Count * HdMdStep - (HdMdStep - HdMdW) + HdEdge - CsW),
            };
            float v = Math.Clamp(t.X0Scroll - (float)dx, -60, end + 60);
            var row = sr?.Box ?? (t.Row == 1 ? hd.RowCc : t.Row == 2 ? hd.RowQv : hd.RowMd);
            float ry = sr?.Y ?? (t.Row == 1 ? HdCcY : t.Row == 2 ? HdQvY : HdMdY);
            row.StopAnimation("Offset");
            row.Offset = new Vector3(-v, ry, 0);
            if (sr != null) sr.X = v; else if (t.Row == 1) hd.XCc = v; else if (t.Row == 2) hd.XQv = v; else hd.XMd = v;
        }
        else if (axis == 2)
        {
            // 一整张页面跟着手指走（首页、这部分、顶栏是同一个滚动值）
            HdDragTo(hd, t.S0 - (float)dy);
        }
        if (axis == 2)
        {
            double ms = (pt.Timestamp - _hdLastT) / 1000.0;
            if (ms >= 4)
            {
                double v = (y - _hdLastY) / ms * 1000;
                _hdVy = _hdVy == 0 ? v : _hdVy * 0.35 + v * 0.65;
                _hdLastY = y; _hdLastT = pt.Timestamp;
            }
        }
        e.Handled = true;
        return true;
    }

    private bool HdPointerUp(PointerRoutedEventArgs e, bool canceled = false)
    {
        if (_hdTouch is not { } t || e.Pointer.PointerId != t.Id) return false;
        _hdTouch = null;
        if (_hd is not { Open: true } hd) return false;
        _rootEl.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
        if (canceled) { HdFocus(hd, move: true); return true; }
        var pt = e.GetCurrentPoint(_rootEl);
        var (x, y) = CsLocal(pt.Position.X, pt.Position.Y);
        if (t.Axis == 2)
        {
            // 无极滑动（12-05 jinyu）：松手停在哪就是哪，不吸附到某一排；快速一甩带惯性（速度 × 0.3 s，按减速曲线停下）
            double vy = (pt.Timestamp - _hdLastT) / 1000.0 > 90 ? 0 : _hdVy;   // 停住一会儿再松手：没有惯性
            vy = Math.Clamp(vy, -5000, 5000);
            float end = Math.Clamp(hd.ScrollY - (float)(vy * 0.3), -CsH, hd.End);
            Log.Info($"home down drag end: at {hd.ScrollY:0} v {vy:0} → {end:0}");
            // 下面这部分几乎没露出来（控制中心那排还在屏幕下沿外）：回到首页，焦点回游戏卡
            if (end < HdCcY - CsH + 60) { WithCue(Sfx.Back, () => HdClose()); return true; }
            double glide = Math.Abs(vy) < 60 ? 0 : Math.Clamp(Math.Abs(end - hd.ScrollY) * 1.6, 260, 900);
            HdScroll(hd, end, animate: glide > 0, msOverride: glide);
            return true;
        }
        if (t.Axis == 1)
        {
            float end(int n, float step, float w) => Math.Max(0, HdEdge + n * step - (step - w) + HdEdge - CsW);
            hd.XCc = Math.Clamp(hd.XCc, 0, end(HdCcItems.Length, HdCcStep, HdCcW));
            hd.XQv = Math.Clamp(hd.XQv, 0, end(HdQvItems.Length, HdQvStep, HdQvW));
            hd.XMd = Math.Clamp(hd.XMd, 0, end(hd.Md.Count, HdMdStep, HdMdW));
            hd.RowCc.StartAnimation("Offset", RwSpring(new Vector3(-hd.XCc, HdCcY, 0), 300));
            hd.RowQv.StartAnimation("Offset", RwSpring(new Vector3(-hd.XQv, HdQvY, 0), 300));
            hd.RowMd.StartAnimation("Offset", RwSpring(new Vector3(-hd.XMd, HdMdY, 0), 300));
            foreach (var r in hd.Rows) { r.X = Math.Clamp(r.X, 0, HdRowEnd(r)); r.Box.StartAnimation("Offset", RwSpring(new Vector3(-r.X, r.Y, 0), 300)); }
            HdCull(hd);
            return true;
        }
        // 点按
        WithCue(Sfx.Nav, () => HdTap(hd, x, y));
        return true;
    }

    /// <summary>手指拖动：滚动值直接跟手（停掉正在走的动画）。</summary>
    private void HdDragTo(HdState hd, float y)
    {
        y = Math.Clamp(y, -CsH, hd.End);
        float from = hd.ScrollY;
        hd.ScrollY = y;
        try { hd.Sc.StopAnimation("y"); hd.Sc.InsertScalar("y", y); } catch (ObjectDisposedException) { }
        LgMoving(hd.Rw, -1);
        HdHomeGlassAt(hd, y, 0, from);
        HdCull(hd, from);
    }

    private void HdTap(HdState hd, float x, float y)
    {
        float cy = y + hd.ScrollY;
        if (cy < 0) { Cue(Sfx.Back); HdClose(); return; }   // 点到上面还露着的首页：回首页
        int Hit(List<HdCard> list, float scroll) { for (int i = 0; i < list.Count; i++) if (x >= list[i].X - scroll && x <= list[i].X - scroll + list[i].W) return i; return -1; }
        if (cy >= HdCcY && cy <= HdCcY + HdCcH && Hit(hd.Cc, hd.XCc) is >= 0 and var a) { hd.Lock = false; hd.Zone = 1; hd.Idx[1] = a; HdFocus(hd, true); HdActivate(); return; }
        if (cy >= HdMdY && cy <= HdMdY + HdMdH && Hit(hd.Md, hd.XMd) is >= 0 and var m) { hd.Lock = false; hd.Zone = 3; hd.Idx[3] = m; HdFocus(hd, true); HdActivate(); return; }
        foreach (var r in hd.Rows)
            if (r.Shown && cy >= r.Y && cy <= r.Y + r.H && Hit(r.Cards, r.X) is >= 0 and var sk) { HdUnlock(hd); hd.Zone = r.Zone; hd.Idx[r.Zone] = sk; HdFocus(hd, true); HdActivate(); return; }
        if (cy >= HdQvY && cy <= HdQvY + HdQvW && Hit(hd.Qv, hd.XQv) is >= 0 and var q)
        {
            // 触屏直接点卡片里的那一项 = 跳转；点卡片空白处 = 选中卡片
            var items = HdItems(hd, q);
            float lx = x - (hd.Qv[q].X - hd.XQv), ly = cy - HdQvY;
            for (int k = 0; k < items.Count; k++)
            {
                var r = items[k];
                if (lx >= r.X && lx <= r.X + r.W && ly >= r.Y && ly <= r.Y + r.H)
                {
                    bool same = hd.Lock && hd.Idx[2] == q;
                    if (!same) { hd.Top[q] = 0; }
                    hd.Zone = 2; hd.Idx[2] = q; hd.Lock = true; hd.Inner = k;
                    HdPaintQv(hd, q);
                    HdFocus(hd, true);
                    HdOpenItem(hd, q, hd.Top[q] + k);
                    return;
                }
            }
            if (hd.Lock && hd.Idx[2] != q) { int old = hd.Idx[2]; hd.Lock = false; hd.Top[old] = 0; HdPaintQv(hd, old); }
            hd.Zone = 2; hd.Idx[2] = q;
            HdFocus(hd, true);
            return;
        }
        Cue(Sfx.None);
    }
}
