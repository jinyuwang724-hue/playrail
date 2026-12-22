// 卡盒版游戏库（docs/library-cases/spec.md）：顶部标签 首页 / 全部 N / Steam N / 本地 N；
// 首页两种样式——展架（底部一排卡盒，选中的放大）和叠放（一摞卡盒）；分类页上面一排散放的卡带，下面 7 列卡盒网格。
// 坐标按 1920×1200 逻辑像素写，整层按屏幕缩放。墙（WallStage.cs）还在下面照常维护焦点、控制中心形变等，只是藏起来。
// 输入走墙的同一条链：Move / Activate / Back / SwitchTab / PadY / ClickAt / PanBy 在控制中心之后交给这里。
//
// 展架的思路借鉴 Selene（https://github.com/mattxslv/Selene，Playnite 全屏主题，MIT，Copyright (c) 2026 Matthew Silva）：
// 底部一排封面，选中的更大，背景是这款游戏的横幅图。只借了思路，没有用它的代码。
// 叠放的变换移植自 CollectionViewPagingLayout，许可证见 StackAt。
using System.Numerics;
using System.Text.Json.Nodes;
using ClawLibrary.Data;
using ClawLibrary.Engine;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Colors = Microsoft.UI.Colors;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private sealed class CsPage
    {
        public required ContainerVisual Root, Bg, Content;
        public required int Tab;
        public required List<LibraryItem> Items;
        // 首页
        public readonly Dictionary<int, CsCase> Cases = new();
        public readonly Dictionary<int, SpriteVisual> Labels = new();
        public int Sel, Prev;
        public bool Acts;   // 焦点在信息区的按钮上
        public int Act;
        public Vector2 ActsAt;
        public SpriteVisual? InfoA, InfoB, ActsV;
        public bool InfoFront;
        public ContainerVisual? Row;

        public readonly List<(float X, float Y, float W, float H, int Act)> ActRects = new();
        // 分类页
        public List<LibraryItem> Recent = new();
        public readonly Dictionary<int, (CsCase Case, SpriteVisual Caption)> Grid = new();
        public ContainerVisual? Scroll, RecentRow, GridHost;
        public float ScrollY, RecentX;
        public bool InRecent;
        public int Ai;
        public float GridTop;
        // 展台
        public CsCase? StandCase, StandLeaving;
        /// <summary>「大图」：左右相邻两款的横版封面提前解码（切换时横卡一出来就有图）。</summary>
        public readonly Dictionary<int, LoadedImageSurface?> HeroPre = new();
        /// <summary>「大图」：正在收回的旧大卡（连按时可能同时有好几张，各自动画走完再拆）。</summary>
        public readonly List<CsCase> HeroLeaving = new();
        public long HeroLast;
        /// <summary>「单行」：壁纸背景、顶部面板、焦点框。</summary>
        public RwChrome? Rw;
        public float RailX;
        public Action? StandFinish;
        public long Built;
        public bool BgReady;
        public long BgReadyAt;
        public readonly List<Action> OnBgReady = new();
    }

    private sealed class CsState
    {
        public required ContainerVisual Root, Pages, Header;
        public required SpriteVisual Underline, Status, Floor;
        public readonly List<(SpriteVisual V, float X, float W, int Tab)> Tabs = new();
        public int Tab;
        public CsPage? Page;
        public readonly List<CsPage> Leaving = new();
        public float K;
        public bool StylePending;
    }

    private CsState? _cs;
    private readonly HashSet<string> _csFav = new();

    private const float CsW = 1920, CsH = 1200;
    /// <summary>页边距：和控制中心、设置、性能、系统、显示页一样（它们按 1280 宽设计、左右各 40，换到 1920 宽是 60）。</summary>
    private const float CsEdge = 60;
    private static readonly Bezier CsQuart = new(.165f, .84f, .44f, 1f);
    private float CsK => (float)Math.Min(View.Width / CsW, View.Height / CsH);
    private float CsRaster => CsK * Chrome.Dpi;
    /// <summary>游戏库页面接管输入（控制中心开着时归控制中心）。</summary>
    private bool CsActive => _cs != null && !_ccOpen;
    private SystemInfo.NetState _csNetPainted;

    private const float CatTop = 140;

    // ---------------- 动画小工具 ----------------

    private double CsMs(double ms) => Reduced ? 1 : ms;

    private Vector3KeyFrameAnimation CsV3(Vector3 to, double ms, Bezier e, double delay = 0)
    {
        var a = G.C.CreateVector3KeyFrameAnimation();
        a.InsertKeyFrame(1, to, G.Ease(e));
        a.Duration = Gfx.Ms(Math.Max(1, ms));
        if (delay > 0) { a.DelayTime = Gfx.Ms(delay); a.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay; }
        return a;
    }

    private Vector2KeyFrameAnimation CsV2(Vector2 to, double ms, Bezier e, double delay = 0)
    {
        var a = G.C.CreateVector2KeyFrameAnimation();
        a.InsertKeyFrame(1, to, G.Ease(e));
        a.Duration = Gfx.Ms(Math.Max(1, ms));
        if (delay > 0) { a.DelayTime = Gfx.Ms(delay); a.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay; }
        return a;
    }

    private ScalarKeyFrameAnimation CsS(float to, double ms, Bezier e, double delay = 0)
    {
        var a = G.C.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(1, to, G.Ease(e));
        a.Duration = Gfx.Ms(Math.Max(1, ms));
        if (delay > 0) { a.DelayTime = Gfx.Ms(delay); a.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay; }
        return a;
    }

    private static void CsSet(Visual v, Vector3? offset = null, float? opacity = null)
    {
        if (offset is { } o) { v.StopAnimation("Offset"); v.Offset = o; }
        if (opacity is { } op) { v.StopAnimation("Opacity"); v.Opacity = op; }
    }

    // ---------------- 数据 ----------------


    private static readonly string[] CsTabNames = { "首页", "全部", "Steam", "本地" };

    /// <summary>tab 0 首页 / 1 全部：所有游戏按最近游玩；2 Steam；3 本地（非 Steam、非 Xbox）。</summary>
    private List<LibraryItem> CsList(int tab)
    {
        RwApplyMetaAll(_lib.Games);   // 「单行」编辑元数据里改过的标题
        var all = _lib.Games.Where(g => g.Kind == ItemKind.Game)
            .Select((g, i) => (g, i)).OrderByDescending(x => x.g.LastPlayed ?? long.MinValue).ThenBy(x => x.i).Select(x => x.g);
        return tab switch
        {
            2 => CgSortFilter(all.Where(g => g.Platform == "steam")),
            3 => CgSortFilter(all.Where(g => g.Platform is not ("steam" or "xbox"))),
            // 首页同样跟随排序 / 筛选 / 搜索；未搜索时最多保留前 HomeMax 款
            0 => string.IsNullOrWhiteSpace(_cgQuery) && _prefs.HomeMax > 0 ? CgSortFilter(all).Take(_prefs.HomeMax).ToList() : CgSortFilter(all),
            _ => all.ToList(),
        };
    }

    private List<int> CsTabsShown() => RwTabsShown();

    private LibraryItem? CsSpotItem()
    {
        var p = _cs?.Page;
        if (p == null) return null;
        return p.Sel < p.Items.Count ? p.Items[p.Sel] : null;
    }

    private string? _csSpot, _csSpotForce;

    // ---------------- 建立 ----------------

    private void CsStart()
    {
        var fav = _lib.Collections.FirstOrDefault(c => c.Id == "sc-favorite");
        if (fav?.Children != null) foreach (var id in fav.Children) _csFav.Add(id);
        var root = G.Container(relative: false);
        var floor = G.Sprite(G.Solid(Gfx.Rgba(0x0f, 0x0f, 0x10)), relative: false);
        floor.Size = new Vector2(CsW, CsH);
        root.Children.InsertAtTop(floor);
        var pages = G.Container(relative: false);
        pages.Size = new Vector2(CsW, CsH);
        root.Children.InsertAtTop(pages);
        var header = G.Container(relative: false);
        header.Size = new Vector2(CsW, CatTop);
        root.Children.InsertAtTop(header);
        var underline = G.Sprite(G.Solid(Gfx.Rgba(242, 242, 242)), relative: false);
        underline.Clip = G.C.CreateInsetClip();
        header.Children.InsertAtTop(underline);
        var status = G.Sprite(G.C.CreateSurfaceBrush(), relative: false);
        header.Children.InsertAtTop(status);
        _root.Children.InsertAtTop(root);
        _cs = new CsState { Root = root, Pages = pages, Header = header, Underline = underline, Status = status, Floor = floor };
        CsMeasure();
        CsPaintStatus();
        CsShowTab(0, 0, entry: true);
        Log.Info($"library pages: {CsList(1).Count} games");
    }

    private void CsMeasure()
    {
        if (_cs == null) return;
        float k = CsK;
        _cs.K = k;
        _cs.Root.Scale = new Vector3(k, k, 1);
        _cs.Root.Offset = new Vector3((float)(View.Width - CsW * k) / 2, (float)(View.Height - CsH * k) / 2, 0);
    }

    private void CsResize()
    {
        if (_cs == null) return;
        float old = _cs.K;
        CsMeasure();
        CgPlaceSearchBox();
        if (Math.Abs(old - _cs.K) < 1e-4) return;
        CsRebuild();
    }

    /// <summary>游戏库换了内容（来源、筛选、Steam 云端快照）：当前页原地重建，焦点尽量留在同一款游戏上。</summary>
    private void CsRebuild()
    {
        if (_cs == null) return;
        _csAllCount = -1;
        _csFav.Clear();
        if (_lib.Collections.FirstOrDefault(c => c.Id == "sc-favorite")?.Children is { } fav) foreach (var id in fav) _csFav.Add(id);
        var tabs = CsTabsShown();
        int tab = tabs.Contains(_cs.Tab) ? _cs.Tab : 0;
        CsShowTab(tab, 0, entry: false);
    }

    /// <summary>
    /// 重排后（刚玩过的排到第一位）卡片滑到新位置，不再秒切：每张卡从「旧序号 − 新序号」个卡位外滑回来
    /// （刚玩的那张从原来的位置滑到第一位，排在它前面的各往后挪一格）。远处的最多从 8 个卡位外进场。
    /// </summary>
    private void CsAnimateReorder(List<string> before)
    {
        if (_cs?.Page is not { } p || p.Cases.Count < 2 || Reduced) return;
        if (!p.Cases.TryGetValue(0, out var c0) || !p.Cases.TryGetValue(1, out var c1)) return;
        float pitch = c1.Offset.X - c0.Offset.X;
        if (pitch <= 1) return;
        var old = new Dictionary<string, int>();
        for (int i = 0; i < before.Count; i++) old.TryAdd(before[i], i);
        var moves = new List<(CsCase C, float Dx)>();
        foreach (var (i, c) in p.Cases)
            if (c.Item is { } it && old.TryGetValue(it.Id, out int oi) && oi != i) moves.Add((c, Math.Clamp(oi - i, -2, 8) * pitch));
        if (moves.Count == 0) return;
        // 等这一轮布局 / 焦点刷新落完再起（布局不带动画时会把位置动画停掉），用行里统一的弹簧
        After(60, () =>
        {
            if (_cs?.Page != p) return;
            foreach (var (c, dx) in moves)
                try
                {
                    c.Root.Offset = c.Offset + new Vector3(dx, 0, 0);
                    c.Root.StartAnimation("Offset", RwSpring(c.Offset, 260));
                }
                catch (ObjectDisposedException) { }
        });
        int moved = moves.Count;
        if (moved > 0) Log.Info($"reorder slide: {moved} card(s)");
    }

    /// <summary>封面套件晚到（后台生成）：用到它的卡盒、卡带换图。</summary>
    private void CsRefreshItem(string id)
    {
        if (_cs?.Page is not { } p) return;
        foreach (var c in p.Cases.Values.Concat(p.Grid.Values.Select(g => g.Case)))
            if (c.Item?.Id == id && c.Surface == null && c.Item.Art is { } k && (k.Has('p') ? k.File('p') : k.Has('v') ? k.File('v') : null) is { } path)
            {
                int px = (int)Math.Ceiling(c.Size.X * CsRaster * 1.36f);
                c.Surface = Images.AcquireReuse(path, px, px * 3 / 2);
                ((CompositionSurfaceBrush)c.Art.Brush).Surface = c.Surface;
            }
    }

    // ---------------- 顶栏 ----------------

    // 顶栏和控制中心同一套尺寸：控制中心按 1280×800 设计、放大 1.5 倍到 1920×1200（CcBoost），这里直接用 1920 坐标，
    // 所以数值是控制中心的 1.5 倍——标签 = 标题字号 24 → 36，状态栏同字号常规字重、图标 22 → 33，上沿 32 → 48。
    // 和控制中心一样只随屏幕缩放、不随系统缩放（150% / 175% 下物理大小相同）。
    private const float HdTop = 48, HdFont = 36, HdCount = 24, HdIcon = 33, HdGap = 48, HdLine = 54;
    // 基线和中线不写死：照控制中心状态栏的算法（精灵上沿 = 32 × 1.5，文字画在 −LayoutBounds.Y，基线 = 其上 + 字体基线），
    // 这样切到控制中心时时间、电量、图标纹丝不动；标签的字形中线对齐到数字中线（基线 − 数字高 / 2）。
    private float? _hdBase, _hdCap;
    private float HdBaseline { get { HdMeasure(); return _hdBase!.Value; } }
    private float HdMid { get { HdMeasure(); return _hdBase!.Value - _hdCap!.Value / 2; } }
    private void HdMeasure()
    {
        if (_hdBase != null) return;
        using var l = TextKit.Layout(G.Device, "00:00", TextKit.Ui(400), HdFont, 1000, CanvasHorizontalAlignment.Left);
        var (baseL, cap) = TextInk.Metrics(G.Device, TextKit.Ui(400), HdFont, "0", "0");
        _hdBase = -(float)l.LayoutBounds.Y + baseL;
        _hdCap = cap;
    }

    private void CsPaintTabs(bool animate)
    {
        if (_cs == null) return;
        foreach (var t in _cs.Tabs) { _cs.Header.Children.Remove(t.V); t.V.Dispose(); }
        _cs.Tabs.Clear();
        float x = CsEdge;
        foreach (int tab in CsTabsShown())
        {
            string label = CsTabNames[tab], count = tab == 0 ? "" : CsList(tab).Count.ToString();
            float lw, cw = 0;
            using (var l = TextKit.Layout(G.Device, label, TextKit.Ui(600), HdFont, 600, CanvasHorizontalAlignment.Left)) lw = (float)l.LayoutBounds.Width;
            if (count.Length > 0) using (var c = TextKit.Layout(G.Device, count, TextKit.Num(400), HdCount, 200, CanvasHorizontalAlignment.Left)) cw = (float)c.LayoutBounds.Width;
            float w = MathF.Ceiling(lw + (cw > 0 ? 10 + cw : 0)) + 2;
            var v = CsSprite(w, HdLine, ds =>
            {
                // 「Steam」是 SF Pro、「首页」是苹方：两套字体的行框和基线都不一样，中文字形还比拉丁基线低一截。
                // 标签按实际字形的垂直中心对齐到同一条中线（看起来一样高）；数量的数字底边对齐到拉丁大写字母底边那条线。
                using var l = TextKit.Layout(ds, label, TextKit.Ui(600), HdFont, w, CanvasHorizontalAlignment.Left);
                var ink = l.DrawBounds;
                float cap = TextInk.Metrics(ds, TextKit.Ui(600), HdFont, "H").Cap;
                ds.DrawTextLayout(l, 0, HdMid - (float)(ink.Y + ink.Height / 2), Gfx.Rgba(242, 242, 242));
                if (count.Length == 0) return;
                using var c = TextKit.Layout(ds, count, TextKit.Num(400), HdCount, w, CanvasHorizontalAlignment.Left);
                ds.DrawTextLayout(c, lw + 10, HdMid + cap / 2 - TextInk.Metrics(ds, TextKit.Num(400), HdCount, count, "0").Baseline, Gfx.Rgba(242, 242, 242, 0.57));
            });
            v.Offset = new Vector3(x, HdTop, 0);
            v.Opacity = tab == _cs.Tab ? 1 : 0.6f;
            _cs.Header.Children.InsertAtTop(v);
            _cs.Tabs.Add((v, x, lw, tab));
            x += w + HdGap;
        }
        CsPlaceUnderline(animate);
    }

    private void CsPlaceUnderline(bool animate)
    {
        if (_cs == null) return;
        var t = _cs.Tabs.FirstOrDefault(t => t.Tab == _cs.Tab);
        if (t.V == null) return;
        var off = new Vector3(t.X, HdTop + HdLine + 4, 0);
        var size = new Vector2(t.W, 4);
        if (!animate || Reduced) { _cs.Underline.StopAnimation("Offset"); _cs.Underline.StopAnimation("Size"); _cs.Underline.Offset = off; _cs.Underline.Size = size; }
        else
        {
            _cs.Underline.StartAnimation("Offset", CsV3(off, 220, CsQuart));
            _cs.Underline.StartAnimation("Size", CsV2(size, 220, CsQuart));
        }
        foreach (var tab in _cs.Tabs) tab.V.StartAnimation("Opacity", CsS(tab.Tab == _cs.Tab ? 1 : 0.6f, CsMs(220), CsQuart));
    }

    private bool _csNetBusy;
    private long _csNetRead = -1_000_000;   // 不能用 long.MinValue：NowMs - MinValue 会溢出成负数，永远不读

    /// <summary>网络状态自己在后台读（不等控制中心的蓝牙查询），10 s 一次，变了才重画状态栏。</summary>
    private void CsReadNet()
    {
        if (_csNetBusy || NowMs - _csNetRead < 10_000) return;
        _csNetBusy = true;
        _csNetRead = NowMs;
        _ = Task.Run(() =>
        {
            SystemInfo.NetState net = default;
            try { net = SystemInfo.Network(); } catch (Exception ex) { Log.Warn($"cases net: {ex.Message}"); }
            _dq.TryEnqueue(() =>
            {
                _csNetBusy = false;
                _ccNet = net;
                if (_cs != null && !net.Equals(_csNetPainted)) CsPaintStatus();
            });
        });
    }

    /// <summary>右上角：和控制中心的状态栏同一套（网络、电池 + 电量、时间），同字号、同基线、常规字重。</summary>
    private void CsPaintStatus()
    {
        if (_cs == null) return;
        CsReadNet();
        _csNetPainted = _ccNet;
        var bat = _battery;
        var texts = new List<string>();
        if (bat.HasBattery) texts.Add($"{bat.Percent}%");
        texts.Add(_clockNow.ToString("HH:mm"));
        var layouts = texts.Select(t => TextKit.Layout(G.Device, t, TextKit.Ui(400), HdFont, 1000, CanvasHorizontalAlignment.Left)).ToList();
        try
        {
            // 数字的实际高度和基线：电池外框和数字一样高、垂直居中（照 Windows 任务栏），网络图标也对齐数字中线
            var (baseL, cap) = TextInk.Metrics(G.Device, TextKit.Ui(400), HdFont, "0", "0");
            float battW = bat.HasBattery ? MathF.Round(cap * 1.9f) + MathF.Max(1.2f, cap * 0.09f) * 0.5f + MathF.Max(1.5f, cap * 0.11f) : 0;
            const float gap = 39, pctGap = 9;   // 控制中心 26 / 6 × 1.5
            float w = HdIcon + (bat.HasBattery ? gap + battW : 0);
            for (int i = 0; i < layouts.Count; i++) w += (i == 0 && bat.HasBattery ? pctGap : gap) + (float)layouts[i].LayoutBounds.Width;
            w += 3;   // 控制中心 +2 × 1.5（不取整，右边沿和控制中心一致）
            CsRepaint(_cs.Status, w, HdLine, ds =>
            {
                var ink = Gfx.WithAlpha(CcText, 0.9);
                float mid = HdBaseline - cap / 2, x = 0;
                var t0 = ds.Transform;
                ds.Transform = Matrix3x2.CreateScale(HdIcon / 18f) * Matrix3x2.CreateTranslation(x, mid - HdIcon / 2 - HdIcon * 0.08f) * t0;
                CcIconNet(ds, ink);
                ds.Transform = t0;
                x += HdIcon;
                if (bat.HasBattery) { x += gap; x += BatteryGlyph.Draw(ds, x, HdBaseline - cap, cap, ink, bat, Theme.ChargingGreen, Gfx.Rgba(0xef, 0x44, 0x44)); }
                for (int i = 0; i < layouts.Count; i++)
                {
                    x += i == 0 && bat.HasBattery ? pctGap : gap;
                    var b = layouts[i].LayoutBounds;
                    ds.DrawTextLayout(layouts[i], x - (float)b.X, HdBaseline - baseL, ink);
                    x += (float)b.Width;
                }
            });
            _cs.Status.Offset = new Vector3(CsW - CsEdge - w, HdTop, 0);
        }
        finally { foreach (var l in layouts) l.Dispose(); }
    }

    // ---------------- 页面切换 ----------------

    /// <summary>
    /// 换标签：内容沿切换方向水平滑 40 px，同时淡入淡出，220 ms，下划线跟着滑过去（规格 7）。dir = 0：原地重建（无滑动）。
    /// 新页面自己的进场动画同时开始；正在离场的页面再被换掉时从此刻的位置接着走。
    /// </summary>
    private void CsShowTab(int tab, int dir, bool entry)
    {
        if (_cs == null) return;
        var old = _cs.Page;
        if (old != null && old.Tab != tab)
        {
            CgDismissOverlays();
            _cgQuery = null;
        }
        string? spot = _csSpotForce ?? CsSpotItem()?.Id ?? _csSpot;
        _csSpotForce = null;
        _cs.Tab = tab;
        CsPaintTabs(animate: old != null);
        if (old != null && dir != 0 && !Reduced) LgMovingAll(300);
        var page = tab == 0 ? CsBuildHome(spot, entry || dir != 0) : RwBuildCat(tab, spot, entry || dir != 0);
        _cs.Page = page;
        _cs.Pages.Children.InsertAtTop(page.Root);
        if (_rm != null) RmAdoptPage(page);   // 菜单开着时游戏库刷新、页面原地重建：新页面接着模糊、藏卡
        double ms = CsMs(220);
        _cs.Header.StartAnimation("Opacity", CsS(0, CsMs(220), CsQuart));
        if (old != null)
        {
            // 旧页面：内容滑走、淡出；背景留在下面，等新页面的背景整层淡进来盖住再拆（不会先暗一下）
            CsLeave(old, page);
            // 旧页面淡完就看不见了，但要等新背景盖满（约 0.6 秒）才拆：这期间它的玻璃不再算
            if (old.Rw is { } orw) After((dir != 0 ? ms : CsMs(160)) + 20, () => { if (_cs?.Leaving.Contains(old) == true) foreach (var g in _glass.Values) if (ReferenceEquals(g.Rw, orw) && g.Live is { } lv) lv.Visible = false; });
            if (dir != 0) old.Content.StartAnimation("Offset", CsV3(new Vector3(-40 * dir, 0, 0), ms, CsQuart));
            old.Content.StartAnimation("Opacity", CsS(0, dir != 0 ? ms : CsMs(160), CsQuart));
            if (dir != 0)
            {
                CsSet(page.Content, offset: new Vector3(40 * dir, 0, 0));
                page.Content.StartAnimation("Offset", CsV3(Vector3.Zero, ms, CsQuart));
                CsSet(page.Content, opacity: 0);
                page.Content.StartAnimation("Opacity", CsS(1, ms, CsQuart));
            }
        }
        CsNoteSpot();
    }

    /// <summary>页面离场：新页面的背景到位（或 1.5 s 兜底）后拆掉。</summary>
    private void CsLeave(CsPage old, CsPage next)
    {
        if (_cs == null) return;
        if (!_cs.Leaving.Contains(old)) _cs.Leaving.Add(old);
        foreach (var l in _cs.Leaving.ToList()) if (l != old) CsDropWhenCovered(l, next);
        CsDropWhenCovered(old, next);
    }

    private void CsDropWhenCovered(CsPage old, CsPage next)
    {
        next.OnBgReady.Add(() => After(40, () => CsDrop(old)));
        After(1500, () => CsDrop(old));
        // 背景已经开始淡入：等它淡完再拆（不是马上拆，否则下面露出空底）
        if (next.BgReady) { var list = next.OnBgReady.ToList(); next.OnBgReady.Clear(); After(Math.Max(1, next.BgReadyAt - NowMs), () => { foreach (var a in list) a(); }); }
    }

    private void CsDrop(CsPage page)
    {
        if (_cs == null || !_cs.Leaving.Remove(page)) return;
        _cs.Pages.Children.Remove(page.Root);
        foreach (var c in page.Cases.Values) CsDisposeCase(c);
        foreach (var (c, cap) in page.Grid.Values) { CsDisposeCase(c); cap.Dispose(); }
        RwDispose(page);
        page.Root.Dispose();
    }

    private void CsSwitchTab(int delta)
    {
        if (_rs != null) { RsTab(delta); return; }
        if (HdOpenNow) { Cue(Sfx.None); return; }
        if (LsOpenNow) { Cue(Sfx.None); return; }
        if (SpSwitchTab(delta)) return;   // 单行：RB 开 / 关右侧栏，LB 不响应
        if (_cs == null || _rm != null) { Cue(Sfx.None); return; }
        CgDismissOverlays();
        var tabs = CsTabsShown();
        int at = Math.Max(0, tabs.IndexOf(_cs.Tab));
        int next = at + delta;
        if (next < 0 || next >= tabs.Count) { Cue(Sfx.Bump, pan: delta < 0 ? -0.6f : 0.6f); return; }
        CsShowTab(tabs[next], Math.Sign(delta), entry: true);
    }

    private void CsGoTab(int tab)
    {
        if (_cs == null || tab == _cs.Tab) return;
        var tabs = CsTabsShown();
        int dir = Math.Sign(tabs.IndexOf(tab) - tabs.IndexOf(_cs.Tab));
        Cue(Sfx.Tab);
        CsShowTab(tab, dir == 0 ? 1 : dir, entry: true);
    }

    private void CsNoteSpot()
    {
        var g = CsSpotItem();
        if (g == null) return;
        _csSpot = g.Id;
        if (_cs?.Page is { } bgp) { RwBgFollow(bgp); RiFollow(bgp); }   // 背景选「游戏封面」时跟着焦点换；片名台跟着换
        _ccGameId = g.Id;
    }

    // ---------------- 背景 ----------------

    /// <summary>这一页的背景整层淡进来（进场 600 ms，其余 300 ms），盖住之后拆掉下面离场的页面。</summary>
    private void CsBgReady(CsPage p, bool entry)
    {
        if (p.BgReady) return;
        p.BgReady = true;
        double ms = CsMs(entry ? 600 : 300);
        p.BgReadyAt = NowMs + (long)ms;
        p.Bg.StopAnimation("Opacity");
        p.Bg.StartAnimation("Opacity", CsS(1, ms, CsQuart));
        var waiting = p.OnBgReady.ToList();
        p.OnBgReady.Clear();
        After(ms, () =>
        {
            foreach (var a in waiting) a();
            // 从海报墙过来：新页面的背景盖满了，墙可以藏起来（停掉它的动态背景）
        });
    }

    // ---------------- 首页 ----------------

    private CsPage CsBuildHome(string? spot, bool entry)
    {
        var items = CsList(0);
        var root = G.Container(relative: false);
        root.Size = new Vector2(CsW, CsH);
        ContainerVisual content = G.C.CreateLayerVisual();   // 组件层是 LayerVisual，开菜单时整层模糊（壁纸不糊）
        content.Size = new Vector2(CsW, CsH);
        var page = new CsPage { Root = root, Bg = null!, Content = content, Tab = 0, Items = items, Built = NowMs };
        page.Bg = RwBuild(page, entry);
        page.Bg.Opacity = 0;
        root.Children.InsertAtTop(page.Bg);
        root.Children.InsertAtTop(content);
        int k = spot == null ? -1 : items.FindIndex(g => g.Id == spot);
        page.Sel = page.Prev = Math.Max(0, k);
        var row = G.Container(relative: false);
        row.Size = new Vector2(CsW, CsH);
        content.Children.InsertAtTop(row);
        page.Row = row;
        page.InfoA = G.Sprite(G.C.CreateSurfaceBrush(), relative: false);
        page.InfoB = G.Sprite(G.C.CreateSurfaceBrush(), relative: false);
        page.InfoB.Opacity = 0;
        page.ActsV = G.Sprite(G.C.CreateSurfaceBrush(), relative: false);
        content.Children.InsertAtTop(page.InfoA);
        content.Children.InsertAtTop(page.InfoB);
        content.Children.InsertAtTop(page.ActsV);
        var prevPage = _cs!.Page;
        _cs.Page = page;   // 背景和信息区按这一页画
        RwAttach(page);
        CsLayoutRow(page, animate: false, entry: entry);
        page.InfoA.Opacity = 0; page.InfoB.Opacity = 0; page.ActsV.Opacity = 0;
        _cs.Page = prevPage;
        if (entry && !Reduced)
        {
            foreach (var v in new Visual[] { page.InfoA, page.ActsV })
            {
                v.Opacity = 0;
                v.StartAnimation("Opacity", CsS(1, 500, CsQuart, 120));
            }
        }
        return page;
    }

    private void CsMove(Direction dir)
    {
        if (_cs?.Page is not { } p) { Cue(Sfx.None); return; }
        if (LsOpenNow) { LsMove(dir); return; }
        if (SpOpenNow) { SpMove(dir); return; }
        if (_rq != null) { RqMove(dir); return; }
        if (_rs != null) { RsMove(dir); return; }
        if (_rm != null) { RmMove(dir); return; }
        if (HdOpenNow) { HdMove(dir); return; }
        RwMove(p, dir);
    }

    private void CsStep(CsPage p, int d)
    {
        int n = p.Items.Count;
        if (n == 0) return;
        int j = Math.Clamp(p.Sel + d, 0, n - 1);
        if (j == p.Sel) { Cue(Sfx.Bump, pan: d < 0 ? -0.6f : 0.6f); return; }
        CuePan(Math.Clamp((j - p.Sel) * 0.3f, -0.6f, 0.6f));
        p.Prev = p.Sel;
        p.Sel = j;
        p.Ai = j; p.InRecent = false;
        CsLayoutRow(p, animate: true);
        CsNoteSpot();
    }

    private void CsActivate()
    {
        if (_cs?.Page is not { } p) return;
        if (LsOpenNow) { LsActivate(); return; }
        if (SpOpenNow) { SpActivate(); return; }
        if (_rq != null) { RqActivate(); return; }
        if (_rs != null) { RsActivate(); return; }
        if (_rm != null) { RmActivate(); return; }
        if (HdOpenNow) { HdActivate(); return; }
        RwActivate(p);
    }

    private bool CsBack()
    {
        if (_cs?.Page is not { } p) return false;
        if (LsOpenNow) { LsBack(); return true; }
        if (SpOpenNow) { SpBack(); return true; }
        if (_rq != null) return RqBack();
        if (_rs != null) return RsBack();
        if (_rm != null) return RmBack();
        if (HdOpenNow) return HdBack();
        if (p.Rw != null && CgBack(p, p.Rw)) return true;
        if (p.Rw is { PanelFocus: >= 0 }) { RwPanelLeave(p); return true; }
        if (p.Tab != 0)
        {
            Cue(Sfx.Tab);
            CsShowTab(0, -1, entry: true);
            return true;
        }
        return false;
    }

    /// <summary>Y：选中的游戏打开游戏设置（和墙上展开的卡按 Y 一样）。</summary>
    private void CsGameSettings()
    {
        if (SpOpenNow || LsOpenNow) { Cue(Sfx.None); return; }
        if (HdOpenNow && _rs == null) { Cue(Sfx.None); return; }
        if (_cs?.Page is not { } rp) return;
        if (_cgSearchOpen) { Cue(Sfx.None); return; }
        if (CgHasDrop(rp)) { CgDismissOverlays(); return; }
        if (_rq != null) RqY(); else if (_rs != null) RsSave(); else if (_rm != null) RmActivateY(); else RmShow(rp);
    }

    // ---------------- 触摸 / 鼠标 ----------------

    private (float X, float Y) CsLocal(double sx, double sy)
    {
        var o = _cs!.Root.Offset;
        return ((float)((sx - o.X) / _cs.K), (float)((sy - o.Y) / _cs.K));
    }

    /// <summary>点一下选中，再点一下启动；点标签切页。</summary>
    private bool CsClick(double sx, double sy)
    {
        if (_cs?.Page is not { } p) return false;
        if (_rq != null) { var (qx, qy) = CsLocal(sx, sy); RqClick(qx, qy); return true; }   // 退出 / 删除 / 确认小窗：点按钮（开在二级页上面时也先给小窗）
        if (_rs is { } rsOpen && _rsEditing == null && rsOpen.Stack.Count > 0)
        {
            // 二级页：点左上「B ←」退一层；自绘页（成就）自己处理点按
            var (tx, ty) = CsLocal(sx, sy);
            if (_rsFull ? tx >= 20 && tx <= 200 && ty >= 20 && ty <= 124 : tx >= 120 && tx <= 282 && ty >= 92 && ty <= 190) { RsBack(); return true; }
            if (rsOpen.Stack[^1].Click is { } click && click(tx, ty)) { Cue(Sfx.Nav); RsPaint(rsOpen); }
            return true;
        }
        if (_rm != null || _rs != null || SpOpenNow || LsOpenNow) return true;   // 菜单 / 二级页开着：点到后面的卡片不算
        var (x, y) = CsLocal(sx, sy);
        if (CgClick(p, x, y)) return true;
        if (p.Tab == 0 && RiAchClick(p, x, y)) return true;
        if (p.Tab != 0)
        {
            CsCase? hit = null;
            foreach (var c in p.Cases.Values)
                if (x >= c.Offset.X && x <= c.Offset.X + c.Size.X && y >= c.Offset.Y && y <= c.Offset.Y + c.Size.Y) hit = c;
            if (hit == null) return true;
            if (p.Rw is { PanelFocus: >= 0 }) RwPanelLeave(p);
            if (hit.Index == p.Sel) WithCue(Sfx.Activate, CsActivate);
            else
            {
                p.Prev = p.Sel;
                p.Sel = hit.Index; p.Ai = hit.Index; p.InRecent = false;
                WithCue(Sfx.Nav, () => { RwLayoutGrid(p, animate: true); CsNoteSpot(); });
            }
            return true;
        }
        CsCase? rowHit = null;
        foreach (var c in p.Cases.Values)
            if (x >= c.Offset.X && x <= c.Offset.X + c.Size.X && y >= c.Offset.Y && y <= c.Offset.Y + c.Size.Y) rowHit = c;
        if (rowHit == null) return true;
        if (p.Rw is { PanelFocus: >= 0 }) RwPanelLeave(p);
        if (rowHit.Index == p.Sel) WithCue(Sfx.Activate, CsActivate);
        else WithCue(Sfx.Nav, () => CsStep(p, rowHit.Index - p.Sel));
        return true;
    }

    private float _csDragAcc;
    private int _csDragAxis;   // 0 未定 / 1 横 / 2 竖

    /// <summary>拖动（屏幕 DIP）：首页横向翻卡，网格页竖向翻行。</summary>
    private void CsDrag(double dx, double dy)
    {
        if (_cs?.Page is not { } p) return;
        if (_rs is { Stack.Count: > 0 } rsDrag && rsDrag.Stack[^1].Drag is { } drag)
        {
            if (drag((float)(dy / _cs.K))) RsPaint(rsDrag);
            return;
        }
        if (_rm != null || _rs != null || _rq != null || SpOpenNow || LsOpenNow || _cgSearchOpen || CgHasDrop(p)) return;   // 游戏菜单 / 二级页 / 下拉 / 搜索开着：后面的卡片不跟手指滑
        float k = _cs.K;
        float lx = (float)(dx / k), ly = (float)(dy / k);
        if (_csDragAxis == 0) _csDragAxis = Math.Abs(lx) >= Math.Abs(ly) ? 1 : 2;
        if (p.Tab == 0)
        {
            // 首页：横向拖动翻卡（左拖下一张、右拖上一张）
            _csDragAcc += lx;
            while (Math.Abs(_csDragAcc) > 120)
            {
                int step = _csDragAcc > 0 ? -1 : 1;
                _csDragAcc += step * 120;
                WithCue(Sfx.Nav, () => CsStep(p, step));
            }
            return;
        }
        // Steam / 本地网格：竖向拖动一行一行翻
        if (_csDragAxis != 2) return;
        _csDragAcc += ly;
        while (Math.Abs(_csDragAcc) > 160)
        {
            var d = _csDragAcc > 0 ? Direction.Up : Direction.Down;
            _csDragAcc += _csDragAcc > 0 ? -160 : 160;
            RwMove(p, d);
        }
    }

    private void CsDragEnd() { _csDragAcc = 0; _csDragAxis = 0; }

    // ---------------- 墙那边的挂钩 ----------------

}
