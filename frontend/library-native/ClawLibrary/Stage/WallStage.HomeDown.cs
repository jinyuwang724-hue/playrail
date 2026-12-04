// 单行首页的「负一屏」（12-04 jinyu 定稿 demo：https://claude.ai/artifact/BKG4cZ4wM529DtftdwgUc1 第一页）。
// 首页卡片排 ↓ 进来：照 iOS 控制中心（12-04 jinyu）——首页原地不动、背后整屏实时模糊 + 压暗，模块从上往下一排排落下来；
// 左上页签面板换成三页的图标（后两页只留图标，内容在 demo 里定了再做），右上状态面板换成负一屏自己画的一份。
// 第一页三排（设计 px，左右边 38 对齐顶栏面板）：
//   控制中心  450×213，步距 486：左上图标、名称、一行页面说明；A = 进对应的控制中心页面，退出时回到这里；
//   速览      520×520，步距 556：新闻 / 好友 / 提醒 / 存储 / 成就。二次确认：A 锁进卡片里的第一项，↑↓ 选，再按 A 跳转，B 退出卡片；
//   媒体与相册 448×280，步距 484：最近的截图，A = 进相册并停在这张。
// 卡片是玻璃：底下是实时模糊过的首页，所以玻璃只剩染色 + 一圈细锐高光（和顶栏同一种边），字和图标都是白色。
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
    private const float HdEdge = 38, HdRight = 1882;
    private const float HdCcY = 212, HdCcW = 450, HdCcH = 213, HdCcStep = 486, HdCcR = 36;
    private const float HdQvY = 537, HdQvW = 520, HdQvStep = 556, HdQvR = 36;
    private const float HdMdY = 1169, HdMdW = 448, HdMdH = 280, HdMdStep = 484, HdMdR = 24;
    private const float HdT1 = 160, HdT2 = 485, HdT3 = 1117;
    private const float HdScrollEnd = HdMdY + HdMdH + 72 - CsH;   // 焦点到媒体排时整页上推这么多
    private static readonly (float X, float Y, float W, float H, float R) HdTabs = (38, 23, 264, 112, 36);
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
    }

    private sealed class HdState
    {
        public required CsPage Page;
        public required RwChrome Rw;
        public required ContainerVisual Root, Body, RowCc, RowQv, RowMd;
        public required SpriteVisual Bg, Dim, Tabs, Titles, Status;
        public CompositionDrawingSurface? TabsSurf, TitlesSurf, StatusSurf;
        /// <summary>背后整屏实时模糊（BackdropBrush → 高斯模糊 → 提饱和），开 / 关时动 b.BlurAmount。</summary>
        public CompositionEffectBrush? BgFx;
        public string StatusKey = "";
        public CurSet Cur = null!;
        public readonly List<HdCard> Cc = new(), Qv = new(), Md = new();
        public int Zone = 1;                    // 0 页签、1 控制中心、2 速览、3 媒体
        public readonly int[] Idx = new int[4];
        public bool Lock;                       // 速览卡片里（二次确认）
        public int Inner;                        // 卡片里第几项
        public readonly int[] Top = new int[5]; // 每张速览卡片列表的第一行
        public float ScrollY, XCc, XQv, XMd;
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

    private void HdOpen(CsPage p)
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
            Bg = G.Sprite(G.Solid(Color.FromArgb(0, 0, 0, 0)), relative: false), Dim = G.Sprite(G.Solid(HdDimColor), relative: false),
            Tabs = Sp(), Titles = Sp(), Status = Sp(),
        };
        _hd = hd;
        hd.Bg.Size = hd.Dim.Size = new Vector2(CsW, CsH);
        root.Children.InsertAtTop(hd.Bg);
        root.Children.InsertAtTop(hd.Dim);
        root.Children.InsertAtTop(hd.Body);
        hd.Body.Children.InsertAtTop(hd.Titles);
        hd.Body.Children.InsertAtTop(hd.RowCc);
        hd.Body.Children.InsertAtTop(hd.RowQv);
        hd.Body.Children.InsertAtTop(hd.RowMd);
        root.Children.InsertAtTop(hd.Tabs);
        root.Children.InsertAtTop(hd.Status);
        hd.RowCc.Offset = new Vector3(0, HdCcY, 0);
        hd.RowQv.Offset = new Vector3(0, HdQvY, 0);
        hd.RowMd.Offset = new Vector3(0, HdMdY, 0);
        hd.Cur = CurNew(root);
        // 12-04 jinyu：照 iOS 控制中心——首页不动，整页盖在最上面（卡片、面板之上），背后整屏实时模糊 + 压暗；左上页签、右上状态换成负一屏自己画的
        p.Root.Children.InsertAtTop(root);

        HdBackdrop(hd);
        HdPaintTabs(hd);
        HdPaintStatus(hd);
        HdPaintTitles(hd);
        for (int i = 0; i < HdCcItems.Length; i++) hd.Cc.Add(HdNewCard(hd.RowCc, HdEdge + i * HdCcStep, HdCcW, HdCcH));
        for (int i = 0; i < HdQvItems.Length; i++) hd.Qv.Add(HdNewCard(hd.RowQv, HdEdge + i * HdQvStep, HdQvW, HdQvW));
        long tBuild = swOpen.ElapsedMilliseconds;
        HdPaintAll(hd);
        long tPaint = swOpen.ElapsedMilliseconds;
        hd.Zone = 1; hd.Idx[1] = 0;

        // 进场（iOS 控制中心）：首页原地不动，背后一边糊一边暗下去；模块从上往下一排排落下来，顶边对齐、竖向先压扁再弹开
        HdFocus(hd, move: false);
        HdPanels(rw, 0, 200);
        HdEnter(hd);
        CurShow(hd.Cur, true, 200, 260);

        // 读数据（盘符、Steam 注册表、通知中心等有同步的部分，12-04 量到开负一屏整段 72 ms、推上去第一帧卡一下）挪到推上去之后
        After(320, () => { if (_hd == hd && hd.Open) HdLoad(hd); });
        hd.Poll = _dq.CreateTimer();
        hd.Poll.Interval = TimeSpan.FromSeconds(5);
        hd.Poll.Tick += (_, _) =>
        {
            if (_hd != hd || !hd.Open) return;
            _ = HdLoadNotices(hd, ask: false);
            if (RwStatusKey(hd.Rw) != hd.StatusKey) HdPaintStatus(hd);
        };
        hd.Poll.Start();
        Log.Info($"home down open took {swOpen.ElapsedMilliseconds} ms (build {tBuild}, paint {tPaint - tBuild})");
    }

    private void HdClose(bool instant = false)
    {
        if (_hd is not { } hd) return;
        hd.Open = false;
        _hd = null;
        hd.Poll?.Stop();
        Log.Info("home down close");
        int gen = ++hd.Gen;
        var p = hd.Page;
        if (instant || Reduced)
        {
            HdPanels(hd.Rw, 1, 1);
            HdDispose(hd);
            return;
        }
        // 退场：模块往上收、淡掉（下面的先走），背后的模糊和压暗退回去，首页原样露出来
        CurShow(hd.Cur, false, 120);
        HdLeave(hd);
        HdPanels(hd.Rw, 1, 260);
        After(520, () => HdDispose(hd));
    }

    private void HdDispose(HdState hd)
    {
        try { (hd.Root.Parent as ContainerVisual)?.Children.Remove(hd.Root); } catch (ObjectDisposedException) { }
        foreach (var c in hd.Cc.Concat(hd.Qv).Concat(hd.Md)) c.S?.Dispose();
        hd.TabsSurf?.Dispose(); hd.TitlesSurf?.Dispose(); hd.StatusSurf?.Dispose();
        try { hd.Root.Dispose(); } catch (ObjectDisposedException) { }
    }

    /// <summary>首页左上 / 右上面板（和它们下面垫的玻璃层）淡入 / 淡出：负一屏有自己画的一套，旧的糊在背后会叠出重影。</summary>
    private void HdPanels(RwChrome rw, float to, double ms)
    {
        var list = new List<Visual>();
        foreach (var panel in new[] { rw.PanelL, rw.PanelR })
        {
            list.Add(panel);
            if (_glass.TryGetValue(panel, out var g)) { list.Add(g.Wall); list.Add(g.Video); if (g.Live != null) list.Add(g.Live.Root); }
        }
        foreach (var v in list)
        {
            try { v.StopAnimation("Opacity"); if (ms <= 1) v.Opacity = to; else v.StartAnimation("Opacity", CsS(to, ms, CsQuart)); }
            catch (ObjectDisposedException) { }
        }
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

    // ---------------- 背景（iOS 控制中心：背后整屏实时模糊 + 压暗） ----------------

    // 背后：首页本身（壁纸 / 动态横幅、卡片、焦点高亮）原地实时模糊，提一点饱和，再压暗——不再单独铺一张糊过的静态壁纸
    private const float HdBlur = 26 * RwDp;
    private const float HdDimTo = 0.42f;
    private static readonly Color HdDimColor = Color.FromArgb(255, 8, 8, 12);

    private void HdBackdrop(HdState hd)
    {
        try
        {
            var blur = new GaussianBlurEffect { Name = "b", BlurAmount = 0, BorderMode = EffectBorderMode.Hard, Optimization = EffectOptimization.Balanced, Source = new CompositionEffectSourceParameter("src") };
            var sat = new SaturationEffect { Saturation = 1.35f, Source = blur };
            var fx = G.C.CreateEffectFactory(sat, new[] { "b.BlurAmount" }).CreateBrush();
            fx.SetSourceParameter("src", G.C.CreateBackdropBrush());
            hd.BgFx = fx;
            hd.Bg.Brush = fx;
        }
        catch (Exception ex) { Log.Warn($"home down backdrop: {ex.Message}"); }
        hd.Dim.Opacity = 0;
    }

    /// <summary>右上状态面板（负一屏自己的一份：同样的时间、网络、电量，玻璃和卡片一个样）。</summary>
    private void HdPaintStatus(HdState hd)
    {
        var rw = hd.Rw;
        var now = DateTime.Now;
        string clock = RwClock(now), ampm = now.Hour < 12 ? "上午" : "下午";
        float dx = MathF.Round(RwClockWidth(G.Device, clock, ampm) - RwClockW0);
        float x = 1496 - dx, y = 23, w = 386 + dx, h = 112;
        hd.StatusKey = RwStatusKey(rw);
        using var ds = HdDraw(ref hd.StatusSurf, hd.Status, w, h);
        hd.Status.Offset = new Vector3(x, y, 0);
        HdGlass(ds, 0, 0, w, h, 36);
        ds.Transform = Matrix3x2.CreateTranslation(-x, -y) * ds.Transform;
        RwDrawRight(ds, rw, -dx, clock, ampm, HdWhite);
    }

    /// <summary>进场要动的模块（按从上到下、从左到右的出场顺序），带各自的延迟。只排屏幕上看得见的。</summary>
    private List<(SpriteVisual V, double Delay)> HdModules(HdState hd, bool leaving)
    {
        var list = new List<(SpriteVisual, double)> { (hd.Tabs, 0), (hd.Status, 0), (hd.Titles, 30) };
        void Row(List<HdCard> cards, float rowY, float rowX, double d0)
        {
            int k = 0;
            foreach (var c in cards)
            {
                float sx = c.X - rowX, sy = rowY - hd.ScrollY;
                if (sx + c.W < 0 || sx > CsW || sy + c.H < 0 || sy > CsH) continue;
                list.Add((c.V, d0 + k++ * 22));
            }
        }
        Row(hd.Cc, HdCcY, hd.XCc, 30);
        Row(hd.Qv, HdQvY, hd.XQv, 80);
        Row(hd.Md, HdMdY, hd.XMd, 130);
        return list;
    }

    /// <summary>
    /// 进场（照 iOS 控制中心下拉）：背后模糊 0 → 26 dp、压暗 0 → 42 %（缓出）；
    /// 每个模块顶边对齐往下长：起始缩 (0.92, 0.8)、往上提 40、透明，欠阻尼弹簧（ζ 0.68）回到原位——竖向先压扁再弹开一点，像 iOS 26 的果冻落位；
    /// 从上到下一排排错开（同排 22 ms、隔排 50 ms）。
    /// </summary>
    private void HdEnter(HdState hd)
    {
        if (Reduced)
        {
            hd.BgFx?.Properties.InsertScalar("b.BlurAmount", HdBlur);
            hd.Dim.Opacity = HdDimTo;
            return;
        }
        hd.BgFx?.StartAnimation("b.BlurAmount", CsS(HdBlur, 380, Bezier.EaseOut));
        hd.Dim.StartAnimation("Opacity", CsS(HdDimTo, 320, Bezier.EaseOut));
        foreach (var (v, delay) in HdModules(hd, leaving: false))
        {
            var home = v.Offset;
            v.CenterPoint = new Vector3(v.Size.X / 2, 0, 0);
            v.Scale = new Vector3(0.92f, 0.8f, 1);
            v.Offset = home - new Vector3(0, 40, 0);
            v.Opacity = 0;
            v.StartAnimation("Opacity", CsS(1, 200, Bezier.EaseOut, delay));
            v.StartAnimation("Scale", HdSpring(Vector3.One, delay));
            v.StartAnimation("Offset", HdSpring(home, delay));
        }
    }

    /// <summary>退场：倒着来——下面的模块先走，往上收（缩到 0.94 / 0.86、上提 28）淡掉；背后的模糊、压暗退回去。</summary>
    private void HdLeave(HdState hd)
    {
        hd.BgFx?.StartAnimation("b.BlurAmount", CsS(0, 360, new Bezier(0.3f, 0f, 0.2f, 1f), 60));
        hd.Dim.StartAnimation("Opacity", CsS(0, 320, new Bezier(0.3f, 0f, 0.2f, 1f), 60));
        var mods = HdModules(hd, leaving: true);
        double last = mods.Count == 0 ? 0 : mods.Max(m => m.Delay);
        foreach (var (v, d) in mods)
        {
            double delay = (last - d) * 0.45;
            var home = v.Offset;
            v.CenterPoint = new Vector3(v.Size.X / 2, 0, 0);
            var ease = new Bezier(0.4f, 0f, 1f, 1f);
            v.StartAnimation("Opacity", CsS(0, 170, ease, delay));
            var sc = G.C.CreateVector3KeyFrameAnimation();
            sc.InsertKeyFrame(1, new Vector3(0.94f, 0.86f, 1), G.Ease(ease));
            sc.Duration = Gfx.Ms(200);
            if (delay > 0) sc.DelayTime = Gfx.Ms(delay);
            v.StartAnimation("Scale", sc);
            var of = G.C.CreateVector3KeyFrameAnimation();
            of.InsertKeyFrame(1, home - new Vector3(0, 28, 0), G.Ease(ease));
            of.Duration = Gfx.Ms(200);
            if (delay > 0) of.DelayTime = Gfx.Ms(delay);
            v.StartAnimation("Offset", of);
        }
        foreach (var v in new Visual[] { hd.Body })
            v.StartAnimation("Opacity", CsS(0, 200, new Bezier(0.4f, 0f, 1f, 1f), 120));
    }

    private SpringVector3NaturalMotionAnimation HdSpring(Vector3 to, double delay)
    {
        var a = G.C.CreateSpringVector3Animation();
        a.DampingRatio = 0.68f;
        a.Period = TimeSpan.FromSeconds(1 / Math.Sqrt(320));
        a.FinalValue = to;
        if (delay > 0) { a.DelayTime = Gfx.Ms(delay); a.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay; }
        return a;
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

    private void HdPaintTabs(HdState hd)
    {
        var t = HdTabs;
        using var ds = HdDraw(ref hd.TabsSurf, hd.Tabs, t.W, t.H);
        hd.Tabs.Offset = new Vector3(t.X, t.Y, 0);
        HdGlass(ds, 0, 0, t.W, t.H, t.R);
        string[] icons = { "hd.grid", "hd.photo", "hd.people" };
        for (int k = 0; k < 3; k++)
        {
            float cx = 54 + k * 78, cy = t.H / 2;
            if (k == 0) ds.FillCircle(cx, cy, 36, Color.FromArgb(40, 255, 255, 255));
            LineIcons.Draw(ds, icons[k], cx, cy, 40, k == 0 ? HdWhite : HdDim, stroke: 1.6f);
        }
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
        for (int i = 0; i < hd.Cc.Count; i++) HdPaintCc(hd, i);
        for (int i = 0; i < hd.Qv.Count; i++) HdPaintQv(hd, i);
        HdPaintMd(hd);
    }

    private void HdPaintCc(HdState hd, int i)
    {
        var c = hd.Cc[i];
        var it = HdCcItems[i];
        using var ds = HdDraw(ref c.S, c.V, c.W, c.H);
        HdGlass(ds, 0, 0, c.W, c.H, HdCcR);
        using (var geo = LsIconGeo(ds, it.Id).Transform(Matrix3x2.CreateScale(56f / 50) * Matrix3x2.CreateTranslation(62, 60)))
            ds.FillGeometry(geo, HdWhite);
        HdText(ds, it.Name, 34, 100, 38, 600, HdWhite);
        HdText(ds, it.Desc, 34, 156, 26, 400, HdDim, c.W - 60);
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
        using var ds = HdDraw(ref c.S, c.V, c.W, c.H);
        float W = c.W;
        HdGlass(ds, 0, 0, W, c.H, HdQvR);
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
            using var ds = HdDraw(ref c.S, c.V, c.W, c.H);
            using var clip = CanvasGeometry.CreateRoundedRectangle(ds, 0, 0, c.W, c.H, HdMdR, HdMdR);
            if (i >= shots.Count)
            {
                HdGlass(ds, 0, 0, c.W, c.H, HdMdR);
                HdText(ds, shots.Count == 0 && _hdShotsRead ? "还没有截图" : "正在读取", 0, c.H / 2 - 16, 24, 400, HdDim, c.W, CanvasHorizontalAlignment.Center);
                continue;
            }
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

    private void HdLoad(HdState hd)
    {
        long now = Environment.TickCount64;
        _ = Task.Run(HomeFeeds.Drives).ContinueWith(t => _dq.TryEnqueue(() => { if (t.Status == TaskStatus.RanToCompletion) _hdDrives = t.Result; if (_hd == hd) HdPaintQvKind(hd, "disk"); }));
        if (now - _hdNewsAt > 10 * 60_000 || _hdNews.Count == 0) _ = HdLoadNews(hd);
        if (now - _hdFriendsAt > 60_000 || _hdFriends == null) _ = HdLoadFriends(hd);
        if (now - _hdAchAt > 60_000) _ = HdLoadAch(hd);
        _ = HdLoadNotices(hd, ask: !_hdNoticeAsked);
        _ = HdLoadShots(hd);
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
            HdPaintQv(hd, i);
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
        if (_hd == hd) { HdPaintMd(hd); HdFocus(hd, move: false); }
    }

    private void HdPaintQvKind(HdState hd, string kind)
    {
        int i = Array.FindIndex(HdQvItems, q => q.Kind == kind);
        if (i >= 0 && i < hd.Qv.Count) HdPaintQv(hd, i);
    }

    // ---------------- 焦点 ----------------

    private (float X, float Y, float W, float H, float R) HdRect(HdState hd)
    {
        switch (hd.Zone)
        {
            case 0: return (HdTabs.X + 54 - 36, HdTabs.Y + HdTabs.H / 2 - 36, 72, 72, 36);
            case 1: { var c = hd.Cc[hd.Idx[1]]; return (c.X - hd.XCc, HdCcY - hd.ScrollY, c.W, c.H, HdCcR); }
            case 2:
            {
                var c = hd.Qv[hd.Idx[2]];
                float x = c.X - hd.XQv, y = HdQvY - hd.ScrollY;
                if (hd.Lock)
                {
                    var items = HdItems(hd, hd.Idx[2]);
                    if (hd.Inner < items.Count) { var r = items[hd.Inner]; return (x + r.X, y + r.Y, r.W, r.H, 20); }
                }
                return (x, y, c.W, c.H, HdQvR);
            }
            default: { var c = hd.Md[Math.Min(hd.Idx[3], hd.Md.Count - 1)]; return (c.X - hd.XMd, HdMdY - hd.ScrollY, c.W, c.H, HdMdR); }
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
        if (hd.Zone == 1) hd.XCc = HdKeep(hd.XCc, hd.Cc[hd.Idx[1]].X, HdCcW, endCc);
        if (hd.Zone == 2) hd.XQv = HdKeep(hd.XQv, hd.Qv[hd.Idx[2]].X, HdQvW, endQv);
        if (hd.Zone == 3) { hd.Idx[3] = Math.Clamp(hd.Idx[3], 0, hd.Md.Count - 1); hd.XMd = HdKeep(hd.XMd, hd.Md[hd.Idx[3]].X, HdMdW, endMd); }
        hd.ScrollY = hd.Zone == 3 ? HdScrollEnd : 0;
        void To(Visual v, Vector3 at) { if (move && !Reduced) v.StartAnimation("Offset", RwSpring(at, 600)); else { v.StopAnimation("Offset"); v.Offset = at; } }
        To(hd.Body, new Vector3(0, -hd.ScrollY, 0));
        To(hd.RowCc, new Vector3(-hd.XCc, HdCcY, 0));
        To(hd.RowQv, new Vector3(-hd.XQv, HdQvY, 0));
        To(hd.RowMd, new Vector3(-hd.XMd, HdMdY, 0));
        HdCcFade(hd, move);
        var r = HdRect(hd);
        CurToCocoon(hd.Cur, r.X, r.Y, r.W, r.H, r.R, move && !Reduced);
    }

    /// <summary>整页推到媒体排时控制中心那排会钻到左上页签面板底下：淡掉。</summary>
    private void HdCcFade(HdState hd, bool move)
    {
        float to = hd.ScrollY > HdScrollEnd / 2 ? 0 : 1;
        if (Math.Abs(hd.RowCc.Opacity - to) < 0.01f) return;
        if (move && !Reduced) hd.RowCc.StartAnimation("Opacity", CsS(to, 220, CsQuart)); else { hd.RowCc.StopAnimation("Opacity"); hd.RowCc.Opacity = to; }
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
            case 0:
                if (dir == Direction.Down) { hd.Zone = 1; break; }
                if (dir == Direction.Up) { Cue(Sfx.Back); HdClose(); return; }
                Cue(Sfx.Bump, pan: pan * 1.5f); return;
            case 1:
            case 2:
            case 3:
            {
                int z = hd.Zone, n = z == 1 ? hd.Cc.Count : z == 2 ? hd.Qv.Count : Math.Max(1, hd.Shots.Count);
                if (dir is Direction.Left or Direction.Right)
                {
                    int j = hd.Idx[z] + (dir == Direction.Right ? 1 : -1);
                    if (j < 0 || j >= n) { Cue(Sfx.Bump, pan: pan * 1.5f); return; }
                    hd.Idx[z] = j;
                    break;
                }
                if (dir == Direction.Up && z == 1) { hd.Zone = 0; break; }
                if (dir == Direction.Down && z == 3) { Cue(Sfx.Bump); return; }
                int to = dir == Direction.Up ? z - 1 : z + 1;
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
        var (list, scroll) = zone switch { 1 => (hd.Cc, hd.XCc), 2 => (hd.Qv, hd.XQv), _ => (hd.Md, hd.XMd) };
        int n = zone == 3 ? Math.Max(1, Math.Min(list.Count, Math.Max(1, hd.Shots.Count))) : list.Count;
        int best = 0; float bd = float.MaxValue;
        for (int i = 0; i < n; i++) { float d = Math.Abs(list[i].X - scroll + list[i].W / 2 - cx); if (d < bd) { bd = d; best = i; } }
        return best;
    }

    private void HdActivate()
    {
        if (_hd is not { } hd) return;
        switch (hd.Zone)
        {
            case 0: Cue(Sfx.None); hd.Zone = 1; HdFocus(hd, move: true); return;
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
        _ccLight = true;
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
            foreach (var vis in CcPageParts()) { vis.StopAnimation("Opacity"); vis.Opacity = 0; }
            _ccFadeClose = true;
            CloseControlCenter();
            if (_hd is { } hd) { _ = HdLoadNotices(hd, ask: false); _ = HdLoadShots(hd); }
            Log.Info($"home down ← {id}");
        });
        return true;
    }

    // ---------------- 触摸 ----------------

    private (uint Id, double X0, double Y0, float S0, int Axis, int Row, float X0Scroll)? _hdTouch;

    /// <summary>负一屏开着：接管点按和拖动；首页卡片排上往上划 = 打开负一屏。</summary>
    private bool HdPointerDown(PointerRoutedEventArgs e, Microsoft.UI.Input.PointerPoint pt)
    {
        if (!CsActive || _cs?.Page is not { Style: HomeStyle.Row, Tab: 0 } page || _csInsert != null || _rm != null || _rs != null || _rq != null || SpOpenNow || LsOpenNow) return false;
        var (x, y) = CsLocal(pt.Position.X, pt.Position.Y);
        if (_hd is not { Open: true } hd)
        {
            // 首页：只在卡片排上往上划才开（点按、横划照旧交给首页）
            if (y < RwY - 40) return false;
            _hdTouch = (pt.PointerId, x, y, 0, -1, -1, 0);
            return false;
        }
        int row = y + hd.ScrollY >= HdMdY && y + hd.ScrollY <= HdMdY + HdMdH ? 3 : y + hd.ScrollY >= HdQvY && y + hd.ScrollY <= HdQvY + HdQvW ? 2 : y + hd.ScrollY >= HdCcY && y + hd.ScrollY <= HdCcY + HdCcH ? 1 : 0;
        float s0 = row == 1 ? hd.XCc : row == 2 ? hd.XQv : row == 3 ? hd.XMd : 0;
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
            // 首页往上划
            if (t.Axis == -1 && dy < -90 && Math.Abs(dy) > Math.Abs(dx) * 1.4 && _cs?.Page is { Style: HomeStyle.Row } p)
            {
                _hdTouch = null;
                WithCue(Sfx.DetailIn, () => HdOpen(p));
                return false;
            }
            if (Math.Abs(dx) > 40) _hdTouch = null;
            return false;
        }
        int axis = t.Axis;
        if (axis == 0 && Math.Max(Math.Abs(dx), Math.Abs(dy)) > 12) axis = Math.Abs(dx) > Math.Abs(dy) ? 1 : 2;
        _hdTouch = t with { Axis = axis };
        if (axis == 1 && t.Row >= 1)
        {
            float end = t.Row switch
            {
                1 => Math.Max(0, HdEdge + HdCcItems.Length * HdCcStep - (HdCcStep - HdCcW) + HdEdge - CsW),
                2 => Math.Max(0, HdEdge + HdQvItems.Length * HdQvStep - (HdQvStep - HdQvW) + HdEdge - CsW),
                _ => Math.Max(0, HdEdge + hd.Md.Count * HdMdStep - (HdMdStep - HdMdW) + HdEdge - CsW),
            };
            float v = Math.Clamp(t.X0Scroll - (float)dx, -60, end + 60);
            var row = t.Row == 1 ? hd.RowCc : t.Row == 2 ? hd.RowQv : hd.RowMd;
            float ry = t.Row == 1 ? HdCcY : t.Row == 2 ? HdQvY : HdMdY;
            row.StopAnimation("Offset");
            row.Offset = new Vector3(-v, ry, 0);
            if (t.Row == 1) hd.XCc = v; else if (t.Row == 2) hd.XQv = v; else hd.XMd = v;
        }
        else if (axis == 2)
        {
            float v = Math.Clamp(t.S0 - (float)dy, -200, HdScrollEnd + 60);
            hd.Body.StopAnimation("Offset");
            hd.Body.Offset = new Vector3(0, -v, 0);
            hd.ScrollY = v;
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
            // 顶上再往下拉 = 回首页；否则落到最近的一档
            if (hd.ScrollY < -110) { WithCue(Sfx.Back, () => HdClose()); return true; }
            hd.ScrollY = hd.ScrollY > HdScrollEnd / 2 ? HdScrollEnd : 0;
            hd.Body.StartAnimation("Offset", RwSpring(new Vector3(0, -hd.ScrollY, 0), 300));
            HdCcFade(hd, true);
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
            return true;
        }
        // 点按
        WithCue(Sfx.Nav, () => HdTap(hd, x, y));
        return true;
    }

    private void HdTap(HdState hd, float x, float y)
    {
        float cy = y + hd.ScrollY;
        if (x >= HdTabs.X && x <= HdTabs.X + HdTabs.W && y >= HdTabs.Y && y <= HdTabs.Y + HdTabs.H)
        {
            if (x < HdTabs.X + 93) { HdClose(); Cue(Sfx.Back); } else Cue(Sfx.Bump);
            return;
        }
        int Hit(List<HdCard> list, float scroll) { for (int i = 0; i < list.Count; i++) if (x >= list[i].X - scroll && x <= list[i].X - scroll + list[i].W) return i; return -1; }
        if (cy >= HdCcY && cy <= HdCcY + HdCcH && Hit(hd.Cc, hd.XCc) is >= 0 and var a) { hd.Lock = false; hd.Zone = 1; hd.Idx[1] = a; HdFocus(hd, true); HdActivate(); return; }
        if (cy >= HdMdY && cy <= HdMdY + HdMdH && Hit(hd.Md, hd.XMd) is >= 0 and var m) { hd.Lock = false; hd.Zone = 3; hd.Idx[3] = m; HdFocus(hd, true); HdActivate(); return; }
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
