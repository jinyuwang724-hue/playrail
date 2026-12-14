// 「单行」首页的右侧栏（11-21 jinyu 定稿：Cocoon 样式的快捷面板，原型 artifacts/side-panel/cocoon-side-panels-v3.html）。
// 数值从 jinyu 的 Cocoon 视频逐帧量（1920×1080），换到我们 1920×1200 的设计单位：横向不变，面板只拉长中间的分组卡片。
//   入口：右上状态胶囊（R1 / 点胶囊）；再按 R1、B、点面板外关闭。左栏不做，L1 不响应。
//   开：同一个元素从胶囊变成面板——先横向展开到面板宽（~40 ms，底色从灰磨砂渐到白），再向下展开到满高（~130 ms）；
//       内容不淡入，靠裁剪边界揭开；状态行原地不动。关：先收高再收宽（~90 ms）。全程弹簧、可打断。
//   快捷区：两行 × 5 个直径 120 的圆形开关；亮度 / 音量两行滑块；下面一张分组卡片：功耗刻度条 + 帧率上限 / 分辨率 / 刷新率三行下拉。
//   焦点：和首页卡片、二级页同一套四角括号（光晕、沿周长流光、弹簧、橡皮筋）；功耗那一行不画括号，只把刻度条点亮成紫色。
// 只参考 Cocoon 的数值和行为，没有用它的代码或素材。
using System.Numerics;
using System.Text.Json.Nodes;
using ClawLibrary.Data;
using ClawLibrary.Engine;
using ClawLibrary.Input;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Input;
using Windows.Devices.Radios;
using Windows.UI;
using Colors = Microsoft.UI.Colors;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    // ---------------- 几何（设计单位 1920×1200） ----------------
    private const float SpBlurPlusDp = 6;   // 12-11：+2，jinyu「再加 4」→ 6
    private const float SpL1 = 1114, SpR = 1882, SpT = 23, SpH0 = 112, SpRad = 36;
    private const float SpH1 = CsH - 38 - SpT;                 // 底边留 38
    private const float SpBX = 1154, SpBW = 688;                // 面板里内容的左边和宽（左右各留 40）
    private const float SpTile = 120, SpTileGX = 22, SpTileGY = 18, SpTileY = 151;
    private const float SpSlH = 76, SpBriY = 427, SpVolY = 521;
    private const float SpTrackX0 = SpBX + 76 + 30, SpTrackX1 = SpBX + SpBW - 76 - 30, SpTrackW = SpTrackX1 - SpTrackX0;
    private const float SpGY0 = 617, SpGY1 = CsH - 62;          // 分组卡片（中间区域：比视频多出来的 120 都给它）
    private const float SpPwH = 138, SpSepH = 2;
    private const float SpPickW = 262, SpPickH = 56, SpOptH = 62, SpPickX = SpBX + SpBW - 14 - SpPickW;
    private const float SpMeterX = SpBX + 26, SpMeterPitch = 21, SpMeterBase = SpGY0 + 126;
    private const int SpWMin = 5, SpWMax = 35;
    private static float SpPickPitch => (SpGY1 - (SpGY0 + SpPwH)) / 3;
    private static float SpPickY(int i) => SpGY0 + SpPwH + SpSepH + i * SpPickPitch;
    private static float SpPickRowH => SpPickPitch - SpSepH;
    private const float SpSubY = 217, SpSubRowH = 84;

    private static Color SpOn1 => CocoonPalette.Current.SoftStart;
    private static Color SpOn2 => CocoonPalette.Current.Deep;
    private static Color SpTileInk => Ck(Color.FromArgb(255, 0x2A, 0x2A, 0x31));
    private static Color SpMute => Ck(Color.FromArgb(255, 0x5D, 0x5D, 0x68));

    private static readonly (string Id, string Icon)[] SpTiles =
    {
        ("wifi", "qam.wifi"), ("bt", "qam.bt"), ("osd", "sp.osd"), ("pad", "qam.pad"), ("gear", "sp.gear"),
        ("shot", "qam.shot"), ("kbd", "qam.kbd"), ("pwr", "qam.off"),
    };
    private static readonly string[] SpPicks = { "fps", "res", "hz" };

    private sealed class SpState
    {
        /// <summary>12-11：面板整块是首页顶栏那种液态玻璃（设置 › 外观 › 面板 = 液态玻璃时）。</summary>
        public bool Glass;
        public SpriteVisual? GlassAnchor;
        /// <summary>打开前胶囊 / 胶囊焦点环的不透明度（关掉后放回去）。</summary>
        public float[]? CapOp;
        /// <summary>12-11：右顶栏胶囊本身挪进面板裁剪里、画成面板大小（面板就是胶囊长出来的那块玻璃）。</summary>
        public bool CapLifted;
        public CompositionDrawingSurface? GlassRimSurf;
        public required ContainerVisual Root, Panel, Body, Sub;
        public required SpriteVisual Fill, Status, Static, PwText, PwChev, Glow, Line, Line2, Rim, Drop;
        public required CompositionPropertySet P;
        public required CsPage Page;
        public float L0;
        public bool Open = true;
        public int Gen;
        public string Focus = "t:wifi";
        public string? SubPage, SubFrom, Armed;
        /// <summary>展开着的下拉是第几个选项行（-1 = 没有），焦点在哪个选项、向上还是向下展开。</summary>
        public int Drop_ = -1, DropSel;
        public bool DropUp;
        public CurSet? CurS;
        public CompositionDrawingSurface? StatusSurf, StaticSurf, PwTextSurf, PwChevSurf, SubSurf, DropSurf;
        public readonly Dictionary<string, (SpriteVisual Off, SpriteVisual On, CompositionDrawingSurface SOff, CompositionDrawingSurface SOn)> Tiles = new();
        public readonly SpriteVisual[] Knob = new SpriteVisual[2], Fill_ = new SpriteVisual[2];
        public readonly List<CompositionDrawingSurface> Owned = new();
        public readonly ContainerVisual[] Ticks = new ContainerVisual[SpWMax - SpWMin + 1];
        public ContainerVisual Roll = null!;
        public SpriteVisual? RollCur;
        public readonly SpriteVisual[] PickBg = new SpriteVisual[3];
        public readonly ContainerVisual[] PickVal = new ContainerVisual[3];
        public readonly SpriteVisual?[] PickCur = new SpriteVisual?[3];
        public readonly CompositionDrawingSurface?[] PickBgSurf = new CompositionDrawingSurface?[3];
        public string StatusKey = "";
        public Microsoft.UI.Dispatching.DispatcherQueueTimer? Tick;
        public int Polls;
        public string? PwSubDrawn;
        public bool CurShown, StaticMuted, PadMouse;
        public int OsdLevel = -1;
        public readonly string?[] PickText = new string?[3];
        public List<(string Id, string Icon, string Title, string Right, bool Toggle, bool On)> SubRows = new();
    }

    private SpState? _sp;
    private SettingsWriteQueue? _spWrites;
    // 最近一次读到的系统状态（跨开关面板留着：下次一打开就是对的值，后台读回来再更正）
    private JsonObject? _spState, _spDraft, _spGs;
    private LibraryItem? _spGame;
    private bool? _spWifi, _spBt;
    private bool _spMouse;
    private int _spTdp = 15;
    private (int W, int H)[] _spResList = Array.Empty<(int W, int H)>();
    private (int W, int H) _spRes;
    private List<QamWireless.Entry> _spNets = new();
    private List<string> _spBtNames = new();

    private bool SpOpenNow => _sp is { Open: true };

    // ---------------- 入口（R1 / 点胶囊） ----------------

    /// <summary>LB / RB：侧栏开着时不响应（关着时照旧切 主页 / Steam / 本地）。处理了返回 true。</summary>
    private bool SpSwitchTab(int delta)
    {
        if (!SpOpenNow) return false;
        Cue(Sfx.None);
        return true;
    }

    /// <summary>RT（右扳机，11-21 jinyu：侧栏用 RT 唤出）：单行首页开 / 关右侧栏。</summary>
    public void PadRT() => WithCue(Sfx.None, () =>
    {
        if (_ob != null || _ccOpen) return;
        if (ConsumeScreensaverWake()) return;
        if (LsOpenNow) { Cue(Sfx.Bump); return; }
        MarkInput();
        if (MorphIntercept()) return;
        if (!CsActive || _cs?.Page is not { Style: HomeStyle.Row } p || _csInsert != null || _csSearchOpen || _cgSearchOpen || _rm != null || _rs != null || _rq != null) return;
        if (_spEdit != null) return;
        CgDismissOverlays();
        if (SpOpenNow) SpClose(); else SpOpen(p);
    });

    private float SpPillLeft()
    {
        var now = DateTime.Now;
        float w = RwClockWidth(G.Device, RwClock(now), now.Hour < 12 ? "上午" : "下午");
        return 1496 - MathF.Round(w - RwClockW0);
    }

    /// <summary>首页搭好后在后台把右侧栏搭好、读一次状态（藏着）：按 R1 时直接开始动画，不用等现画（第一次现画要 ~130 ms）。</summary>
    private void SpPrewarm(CsPage p)
    {
        if (_cs?.Page != p || p.Rw is not { Disposed: false } || _sp is { } cur && cur.Page == p && cur.Root.Parent == _cs.Root) return;
        if (_sp is { Open: true }) return;
        SpDispose(instant: true);
        var sp = SpBuild(p);
        sp.Open = false;
        sp.Root.IsVisible = false;
        _sp = sp;
        SpPaintAll(sp);
        SpFocusTo(sp, "t:wifi", move: false);
        foreach (var v in SpCursorVis(sp)) v.Opacity = 0;
        _ = SpRefresh(sp, first: true);
    }

    /// <summary>12-12：面板玻璃的模糊在「和胶囊一样」与「再加 SpBlurPlusDp」之间动画（展开加、收起退），首尾都和胶囊对得上。</summary>
    private void SpGlassBlur(SpState sp, bool open, bool instant = false)
    {
        if (sp.GlassAnchor is not { } ga || !_glass.TryGetValue(ga, out var g) || g.Live is not { BlurFullPx: > 0 } lv || lv.Layer.Effect is not CompositionEffectBrush eb) return;
        float to = open ? lv.BlurFullPx : lv.BlurBasePx;
        try
        {
            eb.StopAnimation("Blur.BlurAmount");
            if (instant || Reduced) eb.Properties.InsertScalar("Blur.BlurAmount", to);
            else eb.StartAnimation("Blur.BlurAmount", CsS(to, open ? 280 : 160, Bezier.EaseOut, open ? 40 : 0));
        }
        catch (Exception ex) { Log.Warn($"side panel blur anim: {ex.Message}"); }
    }

    /// <summary>12-11：右顶栏胶囊挪进面板（画成面板大小、取整页画面）/ 放回顶栏原处、原大小。</summary>
    private void SpCapLift(SpState sp, bool up)
    {
        if (sp.Page.Rw is not { } rw || sp.CapLifted == up) return;
        sp.CapLifted = up;
        var v = rw.PanelR;
        try
        {
            (v.Parent as ContainerVisual)?.Children.Remove(v);
            if (up) sp.Panel.Children.InsertAtBottom(v);
            else if (rw.PanelL.Parent == rw.Ui) rw.Ui.Children.InsertAbove(v, rw.PanelL);
            else rw.Ui.Children.InsertAtTop(v);
            // 12-11 jinyu「快捷面板上的 icon、容器，模糊在此基础上再加 2，增强可视度」：面板开着时这块玻璃比全局再多 SpBlurPlusDp
            RwBigCap = up; RwBigCapBare = up; RwBigCapSrc = up ? sp.Page.Root : null; RwBigCapBlurDp = up ? SpBlurPlusDp : 0;
            if (!rw.Disposed) RwPaintPanels(sp.Page);
        }
        catch (Exception ex) { Log.Warn($"side panel capsule lift: {ex.Message}"); RwBigCap = RwBigCapBare = false; RwBigCapSrc = null; }
    }

    /// <summary>收好后藏起来：裁剪回到胶囊大小、子页 / 下拉还原，下次打开直接用。</summary>
    private static void SpCapRestore(SpState sp)
    {
        if (sp.Page.Rw is not { } rw || sp.CapOp is not { } op) return;
        var vs = new Visual[] { rw.PanelR, rw.RGlow, rw.RLine, rw.RRim };
        try { for (int i = 0; i < vs.Length; i++) vs[i].Opacity = i == 0 ? 1 : op[i]; } catch (ObjectDisposedException) { }
        sp.CapOp = null;
    }

    private void SpHide(SpState sp)
    {
        sp.Root.IsVisible = false;
        SpCapRestore(sp);
        foreach (var k in new[] { "l", "h" }) sp.P.StopAnimation(k);
        sp.L0 = SpPillLeft();
        sp.P.InsertScalar("l0", sp.L0);
        sp.P.InsertScalar("l", sp.L0);
        sp.P.InsertScalar("h", SpH0);
        if (sp.SubPage != null) { sp.SubPage = null; sp.Armed = null; sp.Body.StopAnimation("Opacity"); sp.Sub.StopAnimation("Opacity"); sp.Body.Opacity = 1; sp.Sub.Opacity = 0; }
        foreach (var v in SpCursorVis(sp)) { v.StopAnimation("Opacity"); v.Opacity = 0; }
        sp.CurShown = false;
    }

    private void SpOpen(CsPage p)
    {
        if (_cs == null || p.Rw == null) return;
        Cue(Sfx.MenuIn);
        var sp = _sp;
        bool fresh = false;
        if (sp == null || sp.Page != p || sp.Root.Parent != _cs.Root)
        {
            SpDispose(instant: true);
            sp = SpBuild(p);
            _sp = sp;
            SpPaintAll(sp);
            fresh = true;
        }
        bool hidden = !sp.Root.IsVisible;
        sp.Open = true; sp.Gen++;
        // 胶囊和它的焦点光晕 / 描边一起藏掉：面板就是胶囊长出来的，不能在玻璃里再透出一块胶囊的影子
        // 12-11 jinyu：面板就是右顶栏胶囊本身——胶囊挪到面板裁剪最底下、画成面板大小（玻璃取整页画面，卡片 / 成就 / 图标都在底下透出来），
        // 裁剪从胶囊大小展开；胶囊的焦点光晕 / 描边 / 圆环藏掉
        // 12-12：胶囊（和焦点光晕 / 描边 / 圆环）一下藏掉——面板玻璃和胶囊亮度、模糊、透镜都一样，起点就是胶囊本身；淡出反而会被面板玻璃取进去，透出一块胶囊影子
        if (sp.Glass && p.Rw is { } rwc) { var vs = new Visual[] { rwc.PanelR, rwc.RGlow, rwc.RLine, rwc.RRim }; if (sp.CapOp == null) sp.CapOp = vs.Select(v => v.Opacity).ToArray(); foreach (var v in vs) { v.StopAnimation("Opacity"); v.Opacity = 0; } }
        if (sp.Glass && sp.GlassAnchor is { } ga && p.Rw is { } rwg)
            try { GlassSync(ga, (SpL1, SpT, SpR - SpL1, SpH1, SpRad, 0), CsRaster, rwg, src: p.Root, lensMin: SpH0, lumFrom: rwg.PanelR, extraBlur: SpBlurPlusDp); } catch (Exception ex) { Log.Warn($"side panel glass: {ex.Message}"); }
        if (hidden) SpGlassBlur(sp, false, instant: true);
        SpGlassBlur(sp, true);
        if (hidden)
        {
            if (!fresh) SpHide(sp);
            sp.Status.Opacity = 1; sp.Body.Opacity = 0;   // 淡入起点（SpAnimOpen）；顶上时间那一行和胶囊同一行，不淡
            sp.Root.IsVisible = true;
            SpPaintStatus(sp);
            SpFocusTo(sp, "t:wifi", move: false);
            foreach (var v in SpCursorVis(sp)) v.Opacity = 0;
            SpCursorShow(sp, true, Reduced ? 1 : 120, delay: Reduced ? 0 : 140);
        }
        else
        {
            // 正在关：原地反向，接着展开（弹簧从当前值走）
            SpFocusTo(sp, "t:wifi", move: false);
            SpCursorShow(sp, true, 120);
        }
        RwCursorShow(p, false);
        SpAnimOpen(sp, true);
        SpStartTimers(sp);
        _ = SpRefresh(sp, first: fresh);
        Log.Info("side panel open");
    }

    private void SpClose(bool instant = false)
    {
        if (_sp is not { Open: true } sp) return;
        if (_spEdit != null) SpEditEnd(sp);
        Cue(Sfx.MenuOut);
        sp.Open = false;
        int gen = ++sp.Gen;
        GamepadPoller.RepeatOverrideMs = 0;
        SpDropClose(sp, animate: false);
        sp.Tick?.Stop();
        SpCursorShow(sp, false, 60);
        if (sp.Page.Rw is { PanelFocus: < 0 }) RwCursorShow(sp.Page, true);
        if (instant || Reduced) { SpHide(sp); return; }
        SpAnimOpen(sp, false);
        SpGlassBlur(sp, false);
        After(260, () => { if (_sp == sp && !sp.Open && sp.Gen == gen) SpHide(sp); });   // 收回胶囊大小后藏面板、放回胶囊（两者一样，看不出交接）
        Log.Info("side panel close");
    }
    private void SpDispose(bool instant)
    {
        if (_sp is not { } sp) return;
        _sp = null;
        GamepadPoller.RepeatOverrideMs = 0;
        sp.Tick?.Stop();
        try
        {
            SpCapRestore(sp);
            if (sp.GlassAnchor is { } ga) GlassDrop(ga);
            sp.GlassRimSurf?.Dispose();
            _cs?.Root.Children.Remove(sp.Root);
            foreach (var s in sp.Owned) s.Dispose();
            foreach (var s in new[] { sp.StatusSurf, sp.StaticSurf, sp.PwTextSurf, sp.PwChevSurf, sp.SubSurf, sp.DropSurf }) s?.Dispose();
            foreach (var s in sp.PickBgSurf) s?.Dispose();
            foreach (var t in sp.Tiles.Values) { t.SOff.Dispose(); t.SOn.Dispose(); }
            sp.Root.Dispose();
        }
        catch (ObjectDisposedException) { }
    }

    // ---------------- 开 / 关动效 ----------------

    private void SpSpring(CompositionObject o, string prop, float to, float k, float zeta = 1, double delay = 0)
    {
        if (Reduced) { if (o is CompositionPropertySet ps) { ps.StopAnimation(prop); ps.InsertScalar(prop, to); } return; }
        var a = G.C.CreateSpringScalarAnimation();
        a.DampingRatio = zeta;
        a.Period = TimeSpan.FromSeconds(1 / Math.Sqrt(k));   // 合成器的弹簧 ω = 1 / Period（实测）
        a.FinalValue = to;
        if (delay > 0) a.DelayTime = Gfx.Ms(delay);
        try { o.StartAnimation(prop, a); }
        catch (Exception ex) { Log.Warn($"side panel spring {prop}: {ex.Message}"); o.StartAnimation(prop, CsS(to, 120, CsQuart, delay)); }
    }

    /// <summary>
    /// 开：横向（刚度 4200，~40 ms）→ 30 ms 后纵向（1250，~130 ms）；关：纵向先收（2600），50 ms 后横向收（5200）。
    /// 都是从当前值起的临界阻尼弹簧，中途反向不跳。
    /// </summary>
    private void SpAnimOpen(SpState sp, bool open)
    {
        if (open)
        {
            // 12-12 jinyu「打开和关闭的动画优化一下」：横向略软一点、纵向带一点点回弹；内容晚 40 ms 淡入，不再跟着裁剪硬切出来
            SpSpring(sp.P, "l", SpL1, 2600, 0.92f);
            SpSpring(sp.P, "h", SpH1, 900, 0.84f, delay: 20);
            foreach (var v in new Visual[] { sp.SubPage == null ? sp.Body : sp.Sub }) { v.StopAnimation("Opacity"); if (Reduced) v.Opacity = 1; else v.StartAnimation("Opacity", CsS(1, 170, Bezier.EaseOut, 40)); }
        }
        else
        {
            // 内容先 90 ms 淡掉，裁剪纵向收、再横向收回胶囊
            foreach (var v in new Visual[] { sp.SubPage == null ? sp.Body : sp.Sub }) { v.StopAnimation("Opacity"); if (Reduced) v.Opacity = 0; else v.StartAnimation("Opacity", CsS(0, 90, Bezier.EaseOut)); }
            SpSpring(sp.P, "h", SpH0, 2000);
            SpSpring(sp.P, "l", sp.L0, 4000, delay: 40);
        }
    }

    // ---------------- 搭画面 ----------------

    /// <summary>玻璃面板上画东西时按暗色取色（字、图标浅色）；不是玻璃时什么都不做。</summary>
    private static IDisposable? SpInk(SpState? sp) => sp is { Glass: true } ? CocoonPalette.ForceDarkScope() : null;

    private SpState SpBuild(CsPage p)
    {
        bool glass = RwGlass && p.Rw?.Sharp != null;
        using var _ink = glass ? CocoonPalette.ForceDarkScope() : null;
        SpriteVisual Sp() => G.Sprite(G.C.CreateSurfaceBrush(), relative: false);
        var root = G.Container(relative: false);
        root.Size = new Vector2(CsW, CsH);
        var panel = G.Container(relative: false);
        panel.Size = new Vector2(CsW, CsH);
        var body = G.Container(relative: false);
        body.Size = new Vector2(CsW, CsH);
        var sub = G.Container(relative: false);
        sub.Size = new Vector2(CsW, CsH);
        sub.Opacity = 0;
        var props = G.C.CreatePropertySet();
        float l0 = SpPillLeft();
        props.InsertScalar("l", l0);
        props.InsertScalar("h", SpH0);
        props.InsertScalar("l0", l0);
        props.InsertScalar("pw", _spTdp);
        props.InsertScalar("foc", 0);
        props.InsertColor("c0", Color.FromArgb(0, 110, 110, 116));
        props.InsertColor("c1", Color.FromArgb(247, 0xF4, 0xF5, 0xF8));
        var fill = G.Sprite(SpPanelBrush(), relative: false);
        fill.Offset = new Vector3(SpL1, SpT, 0);
        fill.Size = new Vector2(SpR - SpL1, SpH1);
        var sp = new SpState
        {
            Root = root, Panel = panel, Body = body, Sub = sub, Fill = fill, Status = Sp(), Static = Sp(), PwText = Sp(), PwChev = Sp(),
            Glow = Sp(), Line = Sp(), Line2 = Sp(), Rim = Sp(), Drop = Sp(), P = props, Page = p, L0 = l0,
        };
        // 底色跟着横向展开的进度从胶囊的灰磨砂（就是下面首页那块胶囊）淡到面板色
        var prog = G.C.CreateExpressionAnimation($"Clamp((p.l0 - p.l) / (p.l0 - {F(SpL1)}), 0, 1)");
        prog.SetReferenceParameter("p", props);
        fill.StartAnimation("Opacity", prog);
        // 裁剪：面板的圆角矩形，左边和高度由弹簧驱动
        var geo = G.C.CreateRoundedRectangleGeometry();
        geo.CornerRadius = new Vector2(SpRad);
        var off = G.C.CreateExpressionAnimation($"Vector2(p.l, {F(SpT)})");
        off.SetReferenceParameter("p", props);
        var size = G.C.CreateExpressionAnimation($"Vector2({F(SpR)} - p.l, p.h)");
        size.SetReferenceParameter("p", props);
        geo.StartAnimation("Offset", off);
        geo.StartAnimation("Size", size);
        panel.Clip = G.C.CreateGeometricClip(geo);

        sp.Glass = glass;
        panel.Children.InsertAtTop(fill);
        ContainerVisual ink = panel;
        if (glass)
        {
            fill.IsVisible = false;
            // 12-11 jinyu：容器用右上顶栏同款液态玻璃——同一个 GlassSync（模糊 2dp、透镜 0.2、饱和 1.5、压黑 5 %），满尺寸垫在面板裁剪里，
            // 展开时由裁剪揭开；面板精灵本身只画首页那根 0.5dp 的 45° 细高光。
            var anchor = Sp();
            float gw = SpR - SpL1, gh = SpH1;
            // 12-12 jinyu「展开前后要保持面板的一致」：细高光边不再只画在整块面板外沿（展开途中裁剪的左边、下边没有边，胶囊却四周都有），
            // 改成九宫格跟着裁剪走：一小块圆角矩形的高光（ApGlassRim，和胶囊同一条 |n·45°|² 细边），四角不拉伸、直边拉长——直边上的高光本来就是常数
            float n0 = SpRad * 2 + 24, ins = SpRad + 6;
            var rs = G.Surface((int)Math.Ceiling(n0 * CsRaster), (int)Math.Ceiling(n0 * CsRaster));
            using (var ds = CanvasComposition.CreateDrawingSession(rs))
            {
                ds.Clear(Colors.Transparent);
                ds.Transform = Matrix3x2.CreateScale(CsRaster);
                ApGlassRim(ds, 0, 0, n0, n0, SpRad);
            }
            var nine = G.C.CreateNineGridBrush();
            var rsb = G.C.CreateSurfaceBrush(rs); rsb.Stretch = CompositionStretch.Fill;
            nine.Source = rsb;
            nine.SetInsets(ins * CsRaster);
            nine.SetInsetScales(1 / CsRaster);
            var rim = G.Sprite(nine, relative: false);
            var rimOff = G.C.CreateExpressionAnimation($"Vector3(p.l, {F(SpT)}, 0)");
            rimOff.SetReferenceParameter("p", props);
            rim.StartAnimation("Offset", rimOff);
            var rimSize = G.C.CreateExpressionAnimation($"Vector2({F(SpR)} - p.l, p.h)");
            rimSize.SetReferenceParameter("p", props);
            rim.StartAnimation("Size", rimSize);
            anchor.Size = new Vector2(gw, gh);
            anchor.Offset = new Vector3(SpL1, SpT, 0);
            sp.GlassAnchor = anchor; sp.GlassRimSurf = rs;
            panel.Children.InsertAtTop(anchor);
            panel.Children.InsertAtTop(rim);
            // 取画面 = 整页（壁纸、卡片、左上面板都在里面，面板自己在页面外面不会取到自己）；透镜弯边按顶栏胶囊的高度算，和胶囊一样
            // 12-12：0.1.416.54 打开时把胶囊挪进面板、现场重画成面板大小——实时玻璃要整个重搭，打开后 0.7 s 以上面板是透明的（jinyu 报 bug）。
            // 改回预先搭好的一块，参数和放大的胶囊完全一样：同一个 GlassSync、透镜按自己的短边（lensMin 0）、亮度按整块面板背后、取整页画面、
            // 模糊比全局多 SpBlurPlusDp。面板跟着首页预热，打开只是揭开裁剪，不再现搭。
            // 12-12 jinyu「展开前后要保持面板的一致」：亮度 / 彩度直接用胶囊的（压暗、补对比那层一样），透镜弯边按胶囊高度（边上折射一样），
            // 模糊从胶囊那么多起、展开时再加到 +SpBlurPlusDp（SpGlassBlur），收起时退回去
            try { GlassSync(anchor, (SpL1, SpT, gw, gh, SpRad, 0), CsRaster, p.Rw!, src: p.Root, lensMin: SpH0, lumFrom: p.Rw!.PanelR, extraBlur: SpBlurPlusDp); } catch (Exception ex) { Log.Warn($"side panel glass: {ex.Message}"); }
            // 字的淡阴影：试过 LayerVisual + DropShadow，整层内容不显示（0.1.416.44），先不加——玻璃本身最多压 12 % 暗保证对比
        }
        ink.Children.InsertAtTop(sp.Status);
        ink.Children.InsertAtTop(body);
        ink.Children.InsertAtTop(sub);
        body.Children.InsertAtTop(sp.Static);
        // 快捷开关：关的样子在下、开的样子在上，切换只淡入淡出上面那层（200 ms）
        for (int i = 0; i < SpTiles.Length; i++)
        {
            var (x, y) = SpTileXY(i);
            var vOff = Sp(); var vOn = Sp();
            float pad = 24, w = SpTile + pad * 2;
            foreach (var v in new[] { vOff, vOn }) { v.Size = new Vector2(w, w); v.Offset = new Vector3(x - pad, y - pad, 0); v.CenterPoint = new Vector3(w / 2, w / 2, 0); body.Children.InsertAtTop(v); }
            int px = (int)Math.Ceiling(w * CsRaster);
            var sOff = G.Surface(px, px); var sOn = G.Surface(px, px);
            ((CompositionSurfaceBrush)vOff.Brush).Surface = sOff;
            ((CompositionSurfaceBrush)vOn.Brush).Surface = sOn;
            vOn.Opacity = 0;
            sp.Tiles[SpTiles[i].Id] = (vOff, vOn, sOff, sOn);
        }
        // 滑块：渐变填充（按滑钮位置横向缩放）+ 滑钮（弹簧）
        for (int k = 0; k < 2; k++)
        {
            float cy = (k == 0 ? SpBriY : SpVolY) + SpSlH / 2;
            var fillV = Sp();
            var fs = G.Surface((int)Math.Ceiling(SpTrackW * CsRaster), (int)Math.Ceiling(8 * CsRaster));
            sp.Owned.Add(fs);
            using (var ds = CanvasComposition.CreateDrawingSession(fs))
            {
                ds.Clear(Colors.Transparent);
                ds.Transform = Matrix3x2.CreateScale(CsRaster);
                using var br = new CanvasLinearGradientBrush(ds.Device, RwC1, SpOn2) { StartPoint = new Vector2(0, 0), EndPoint = new Vector2(SpTrackW, 0) };
                ds.FillRoundedRectangle(0, 0, SpTrackW, 8, 4, 4, br);
            }
            ((CompositionSurfaceBrush)fillV.Brush).Surface = fs;
            ((CompositionSurfaceBrush)fillV.Brush).Stretch = CompositionStretch.Fill;
            fillV.Size = new Vector2(SpTrackW, 8);
            fillV.Offset = new Vector3(SpTrackX0, cy - 4, 0);
            var knob = Sp();
            float kp = 12, kw = 56 + kp * 2;
            var ks = G.Surface((int)Math.Ceiling(kw * CsRaster), (int)Math.Ceiling(kw * CsRaster));
            sp.Owned.Add(ks);
            using (var ds = CanvasComposition.CreateDrawingSession(ks))
            {
                ds.Clear(Colors.Transparent);
                ds.Transform = Matrix3x2.CreateTranslation(kp, kp) * Matrix3x2.CreateScale(CsRaster);
                // 12-11：白色玻璃胶囊；暗色不画投影，亮色只一层极淡的（白钮在浅底上要看得见）
                if (!CocoonPalette.Dark) SpShadow(ds, -4, 10, 64, 40, 20, 5, Color.FromArgb(18, 0, 0, 0));
                ds.FillRoundedRectangle(-4, 8, 64, 40, 20, 20, Color.FromArgb(255, 0xFF, 0xFF, 0xFF));
                ApGlassRim(ds, -4, 8, 64, 40, 20);
            }
            ((CompositionSurfaceBrush)knob.Brush).Surface = ks;
            knob.Size = new Vector2(kw, kw);
            knob.CenterPoint = new Vector3(kw / 2, kw / 2, 0);
            knob.Offset = new Vector3(SpTrackX0 - 28 - kp, cy - 28 - kp, 0);
            var scale = G.C.CreateExpressionAnimation($"Vector3(Clamp((k.Offset.X + {F(28 + kp)} - {F(SpTrackX0)}) / {F(SpTrackW)}, 0, 1), 1, 1)");
            scale.SetReferenceParameter("k", knob);
            fillV.StartAnimation("Scale", scale);
            body.Children.InsertAtTop(fillV);
            body.Children.InsertAtTop(knob);
            sp.Fill_[k] = fillV; sp.Knob[k] = knob;
        }
        // 功耗：标题 / 读数、‹ ›、滚动数字、刻度（每根三层：灰底、深色亮、紫色亮；亮不亮按弹簧值 pw，焦点时深色换成紫色）
        body.Children.InsertAtTop(sp.PwText);
        body.Children.InsertAtTop(sp.PwChev);
        var chevOp = G.C.CreateExpressionAnimation("p.foc");
        chevOp.SetReferenceParameter("p", props);
        sp.PwChev.StartAnimation("Opacity", chevOp);
        sp.Roll = G.Container(relative: false);
        sp.Roll.Offset = new Vector3(SpRollX, SpRollY, 0);
        sp.Roll.Size = new Vector2(92, 66);
        sp.Roll.Clip = G.C.CreateInsetClip(0, 0, 0, 0);
        body.Children.InsertAtTop(sp.Roll);
        for (int w = SpWMin; w <= SpWMax; w++)
        {
            bool tall = w is 8 or 15 or 25 or 35;
            float th = tall ? 32 : 18, tx = SpMeterX + (w - SpWMin) * SpMeterPitch;
            var box = G.Container(relative: false);
            box.Offset = new Vector3(tx, SpMeterBase - th, 0);
            box.Size = new Vector2(6, th);
            box.CenterPoint = new Vector3(3, th, 0);
            for (int layer = 0; layer < 3; layer++)
            {
                CompositionBrush brush = layer switch
                {
                    0 => glass ? G.Solid(Color.FromArgb(90, 255, 255, 255)) : CocoonPalette.Dark ? G.Solid(DkRgb(0x45464E)) : G.Solid(Color.FromArgb(255, 0xD6, 0xD7, 0xDD)),   // 面板换明暗时整个重建
                    1 => CocoonPalette.Dark ? G.Solid(DkRgb(0xE6E7EC)) : G.Solid(Color.FromArgb(255, 0x2B, 0x2B, 0x33)),
                    _ => SpVGrad(CpKnobStart, SpOn2),
                };
                var v = G.Sprite(brush, relative: false);
                v.Size = new Vector2(6, th);
                var rr = G.C.CreateRoundedRectangleGeometry(); rr.Size = new Vector2(6, th); rr.CornerRadius = new Vector2(3);
                v.Clip = G.C.CreateGeometricClip(rr);
                if (layer > 0)
                {
                    string lit = $"Clamp((p.pw - {F(w - 0.5f)}) * 6, 0, 1)";
                    var op = G.C.CreateExpressionAnimation(layer == 1 ? $"{lit} * (1 - p.foc)" : $"{lit} * p.foc");
                    op.SetReferenceParameter("p", props);
                    v.StartAnimation("Opacity", op);
                }
                box.Children.InsertAtTop(v);
            }
            sp.Ticks[w - SpWMin] = box;
            body.Children.InsertAtTop(box);
        }
        for (int i = 0; i < 3; i++)
        {
            var bg = Sp();
            body.Children.InsertAtTop(bg);
            sp.PickBg[i] = bg;
            var val = G.Container(relative: false);
            float cy = SpPickY(i) + SpPickRowH / 2;
            val.Offset = new Vector3(SpPickX + 4, cy - SpPickH / 2, 0);
            val.Size = new Vector2(SpPickW - 50, SpPickH);
            val.Clip = G.C.CreateInsetClip(0, 0, 0, 0);
            body.Children.InsertAtTop(val);
            sp.PickVal[i] = val;
        }
        // 焦点框在内容上面、下拉卡片在最上面（括号缩到选项上时要压在卡片上）
        panel.Children.InsertAtTop(sp.Drop);
        sp.Drop.Opacity = 0;
        foreach (var v in SpCursorVis(sp)) panel.Children.InsertAtTop(v);
        root.Children.InsertAtTop(panel);
        _cs!.Root.Children.InsertAtTop(root);
        return sp;
    }

    private const float SpRollX = SpBX + SpBW - 26 - 22 - 34 - 92, SpRollY = SpGY0 + 12;

    /// <summary>
    /// 面板底色（Cocoon 视频逐像素取，不是纯白）：竖向渐变，上 #FAFAFA → 中 #F6F7FA → 下 #F2F6FA，略偏冷；
    /// 底边往里 10 px 压暗到 #E7EAF1。视频里的 y 换到我们的面板：中段多出来的 120 加在中间。
    /// </summary>
    private CompositionLinearGradientBrush SpPanelBrush()
    {
        static Color C(int rgb) => Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8 & 0xFF), (byte)(rgb & 0xFF));
        var g = G.C.CreateLinearGradientBrush();
        g.StartPoint = new Vector2(0, 0); g.EndPoint = new Vector2(0, 1);
        float H = SpH1;
        // 暗色：上 #2C2D33 → 下 #222328，底边往里压暗到 #1B1C20（面板换明暗时整个重建，不用登记）
        var stops = CocoonPalette.Dark
            ? new (float, int)[] { (0, 0x2C2D33), (400 - SpT, 0x27282D), (1000 - SpT + 120, 0x222328), (H - 10, 0x222328), (H, 0x1B1C20) }
            : new (float, int)[] { (0, 0xFAFAFA), (60 - SpT, 0xFAFAFA), (400 - SpT, 0xF6F7FA), (600 - SpT + 120, 0xF6F7FA), (1000 - SpT + 120, 0xF2F6FA), (H - 10, 0xF2F6FA), (H, 0xE7EAF1) };
        stops = new (float, int)[] { (0, CocoonPalette.Dark ? 0x1C1C1E : 0xF2F2F7) };   // 12-11 jinyu：实色面板（和设置页同一组）
        foreach (var (y, c) in stops)
            g.ColorStops.Add(G.C.CreateColorGradientStop(Math.Clamp(y / H, 0, 1), C(c)));
        return g;
    }

    private CompositionLinearGradientBrush SpVGrad(Color a, Color b)
    {
        var g = G.C.CreateLinearGradientBrush();
        g.StartPoint = new Vector2(0, 0); g.EndPoint = new Vector2(0, 1);
        g.ColorStops.Add(CkStop(0, a));
        g.ColorStops.Add(CkStop(1, b));
        return g;
    }

    /// <summary>拿掉一个自带画布的小精灵（滚动数字、胶囊里的值），连画布一起释放。</summary>
    private static void SpDropVis(ContainerVisual parent, Visual v)
    {
        try
        {
            if (v.Parent == parent) parent.Children.Remove(v);
            if (v is SpriteVisual s && s.Brush is CompositionSurfaceBrush b) { (b.Surface as IDisposable)?.Dispose(); b.Dispose(); }
            v.Dispose();
        }
        catch (ObjectDisposedException) { }
    }

    private static string F(float v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    private static (float X, float Y) SpTileXY(int i) => (SpBX + i % 5 * (SpTile + SpTileGX), SpTileY + i / 5 * (SpTile + SpTileGY));

    private static IEnumerable<Visual> SpCursorVis(SpState sp) => new Visual[] { sp.Glow, sp.Line, sp.Line2, sp.Rim };

    private void SpShadow(CanvasDrawingSession ds, float x, float y, float w, float h, float r, float blur, Color c)
    {
        using var cl = new CanvasCommandList(ds.Device);
        using (var s = cl.CreateDrawingSession()) { s.Transform = ds.Transform; s.FillRoundedRectangle(x, y, w, h, r, r, c); }
        using var bl = new GaussianBlurEffect { Source = cl, BlurAmount = blur * CsRaster, BorderMode = EffectBorderMode.Soft };
        var t = ds.Transform; ds.Transform = Matrix3x2.Identity; ds.DrawImage(bl); ds.Transform = t;
    }

    // ---------------- 画 ----------------

    private void SpPaintAll(SpState sp)
    {
        SpPaintStatus(sp);
        SpPaintStatic(sp);
        for (int i = 0; i < SpTiles.Length; i++) SpPaintTile(sp, i);
        SpApplyTiles(sp, animate: false);
        SpApplySliders(sp, animate: false);
        SpPaintPwText(sp);
        SpPaintChev(sp);
        SpRollTo(sp, _spTdp, 0);
        sp.P.InsertScalar("pw", _spTdp);
        for (int i = 0; i < 3; i++) { SpPaintPickBg(sp, i); SpSetPickVal(sp, i, 0); }
    }

    private CompositionDrawingSurface SpSurf(ref CompositionDrawingSurface? surf, SpriteVisual v, float x, float y, float w, float h)
    {
        float R = CsRaster;
        int pw = (int)Math.Ceiling(w * R), ph = (int)Math.Ceiling(h * R);
        if (surf == null || (int)surf.Size.Width != pw || (int)surf.Size.Height != ph) { surf?.Dispose(); surf = G.Surface(pw, ph); }
        ((CompositionSurfaceBrush)v.Brush).Surface = surf;
        v.Size = new Vector2(w, h);
        v.Offset = new Vector3(x, y, 0);
        return surf;
    }

    /// <summary>状态行：和首页右上胶囊一模一样的图标和时间，画在面板上（面板盖住胶囊后它原地不动）。</summary>
    private void SpPaintStatus(SpState sp)
    {
        using var _ink = SpInk(sp);
        if (sp.Page.Rw is not { } rw) return;
        var now = DateTime.Now;
        string clock = RwClock(now), ampm = now.Hour < 12 ? "上午" : "下午";
        float dx = MathF.Round(RwClockWidth(G.Device, clock, ampm) - RwClockW0);
        sp.StatusKey = RwStatusKey(rw);
        float x0 = 1300, y0 = SpT, w = SpR - x0, h = SpH0;
        var surf = SpSurf(ref sp.StatusSurf, sp.Status, x0, y0, w, h);
        using var ds = CanvasComposition.CreateDrawingSession(surf);
        ds.Clear(Colors.Transparent);
        ds.Transform = Matrix3x2.CreateTranslation(-x0, -y0) * Matrix3x2.CreateScale(CsRaster);
        ds.Antialiasing = CanvasAntialiasing.Antialiased;
        RwDrawRight(ds, rw, -dx, clock, ampm, RmInk);   // 快捷面板是白卡（暗色模式下深灰），时间跟着换色
    }

    /// <summary>不随数值动的部分：滑块两端圆按钮和轨道、分组卡片（照二级页）、功耗单位。</summary>
    private void SpPaintStatic(SpState sp)
    {
        using var _ink = SpInk(sp);
        float x0 = SpBX - 30, y0 = SpTileY - 30, w = SpBW + 60, h = SpGY1 - y0 + 30;
        var surf = SpSurf(ref sp.StaticSurf, sp.Static, x0, y0, w, h);
        using var ds = CanvasComposition.CreateDrawingSession(surf);
        ds.Clear(Colors.Transparent);
        ds.Transform = Matrix3x2.CreateTranslation(-x0, -y0) * Matrix3x2.CreateScale(CsRaster);
        bool muted = Bool(_spState?["system"]?["muted"]);
        for (int k = 0; k < 2; k++)
        {
            float y = k == 0 ? SpBriY : SpVolY, cy = y + SpSlH / 2;
            foreach (var (cx, icon) in new[] { (SpBX + 38, k == 0 ? "sp.sunlo" : muted ? "qam.mute" : "sp.vol0"), (SpBX + SpBW - 38, k == 0 ? "qam.sun" : "qam.vol") })
            {
                SpIcon(ds, icon, cx, cy, 34, SpMute, 2);   // 12-11：只留图标（次要色）
            }
            DkWell(ds, SpTrackX0 - 2, cy - 5, SpTrackW + 4, 10, 5);
        }
        var seps = new List<float> { SpGY0 + SpPwH };
        for (int i = 1; i < 3; i++) seps.Add(SpGY0 + SpPwH + i * SpPickPitch);
        if (sp.Glass)
        {
            ds.FillRoundedRectangle(SpBX, SpGY0, SpBW, SpGY1 - SpGY0, RsGroupR, RsGroupR, Color.FromArgb(16, 255, 255, 255));
            ApGlassRim(ds, SpBX, SpGY0, SpBW, SpGY1 - SpGY0, RsGroupR);
            foreach (var sy in seps) ds.FillRectangle(SpBX + 26, sy + SpSepH / 2 - 0.6f, SpBW - 52, 1.2f, Color.FromArgb(40, 255, 255, 255));
        }
        else RsPaintGroupAt(ds, SpBX, SpBW, SpGY0, SpGY1, seps, SpSepH);
        using var uf = new CanvasTextFormat { FontFamily = RwPoppins, FontSize = 26, FontWeight = new Windows.UI.Text.FontWeight(600), VerticalAlignment = CanvasVerticalAlignment.Bottom };
        ds.DrawText("W", new Windows.Foundation.Rect(SpRollX + 96, SpRollY, 40, 66 - 10), Ck(Color.FromArgb(255, 0x5F, 0x61, 0x68)), uf);
    }

    private bool SpTileOn(string id) => id switch
    {
        "wifi" => _spWifi == true,
        "bt" => _spBt == true,
        "osd" => SpOsdLevel() > 0,
        "pad" => !_spMouse,
        _ => false,
    };

    private void SpPaintTile(SpState sp, int i)
    {
        using var _ink = SpInk(sp);
        var (id, icon) = SpTiles[i];
        if (id == "pad" && _spMouse) icon = "qam.mouse";
        if (id == "osd") icon = $"sp.osd{SpOsdLevel()}";
        var t = sp.Tiles[id];
        float pad = 24, c = pad + SpTile / 2;
        using (var ds = CanvasComposition.CreateDrawingSession(t.SOff))
        {
            ds.Clear(Colors.Transparent);
            ds.Transform = Matrix3x2.CreateScale(CsRaster);
            ds.FillCircle(c, c, SpTile / 2, ApTileOff);   // 12-11：玻璃开关（首页那套：平的底 + 45° 细高光）
            ApGlassRim(ds, pad, pad, SpTile, SpTile, SpTile / 2);
            SpIcon(ds, icon, c, c, 46, SpTileInk, 2.2f);
        }
        using (var ds = CanvasComposition.CreateDrawingSession(t.SOn))
        {
            ds.Clear(Colors.Transparent);
            ds.Transform = Matrix3x2.CreateScale(CsRaster);
            using var br = new CanvasLinearGradientBrush(ds.Device, SpOn1, SpOn2) { StartPoint = new Vector2(pad + 20, pad), EndPoint = new Vector2(pad + SpTile - 20, pad + SpTile) };
            ds.FillCircle(c, c, SpTile / 2, br);
            ApGlassRim(ds, pad, pad, SpTile, SpTile, SpTile / 2);
            SpIcon(ds, icon, c, c, 46, Colors.White, 2.2f);
        }
    }

    private void SpApplyTiles(SpState sp, bool animate)
    {
        foreach (var (id, _) in SpTiles)
        {
            var on = sp.Tiles[id].On;
            float want = SpTileOn(id) ? 1 : 0;
            if (MathF.Abs(on.Opacity - want) < 0.01f && !animate) continue;
            if (animate && !Reduced) on.StartAnimation("Opacity", CsS(want, 200, Bezier.EaseOut));
            else { on.StopAnimation("Opacity"); on.Opacity = want; }
        }
    }

    /// <summary>当前性能显示档位：0 关，1 简洁，2 标准，3 详细，4 完整。</summary>
    private int SpOsdLevel() => Bool(_spDraft?["osd"]?["enabled"]) ? Math.Clamp((int)SpNum(_spDraft?["osd"], "level", 1), 1, 4) : 0;

    private int SpLevel(int k)
    {
        var s = _spState?["system"];
        if (k == 1 && Bool(s?["muted"])) return 0;
        return (int)Math.Clamp(SpNum(s, k == 0 ? "brightness" : "volume", 50), 0, 100);
    }

    /// <summary>滑钮到位：临界阻尼弹簧，单步约 150 ms，不回弹；填充跟着滑钮走（表达式）。</summary>
    private void SpApplySliders(SpState sp, bool animate, int only = -1)
    {
        for (int k = 0; k < 2; k++)
        {
            if (only >= 0 && k != only) continue;
            float cy = (k == 0 ? SpBriY : SpVolY) + SpSlH / 2, kp = 12;
            var to = new Vector3(SpTrackX0 + SpTrackW * SpLevel(k) / 100f - 28 - kp, cy - 28 - kp, 0);
            if (animate && !Reduced) sp.Knob[k].StartAnimation("Offset", RwSpring(to, 900));
            else RwJump(sp.Knob[k], to);
        }
    }

    private static double SpNum(JsonNode? root, string path, double fallback = 0)
    {
        JsonNode? n = root;
        foreach (var part in path.Split('.')) { if (n is not JsonObject o) return fallback; n = o[part]; }
        return n is JsonValue v && (v.TryGetValue(out double d) || (v.TryGetValue(out int i) && (d = i) == i) || (v.TryGetValue(out long l) && (d = l) == l)) ? d : fallback;
    }

    /// <summary>功耗采样（后台每秒一次）：灰字显示最近约 10 秒的平均值，整数（11-22 jinyu：不要瞬时值、不要小数）。跨开关面板保留，打开时直接用。</summary>
    private readonly Queue<(long T, double W)> _spPwSamples = new();
    private const long SpPwWindowMs = 10_000;

    private void SpPowerSample()
    {
        double w = SpNum(_spState, "power.actual.package", -1);
        if (w < 0) return;
        long now = Environment.TickCount64;
        _spPwSamples.Enqueue((now, w));
        while (_spPwSamples.Count > 1 && now - _spPwSamples.Peek().T > SpPwWindowMs) _spPwSamples.Dequeue();
    }

    /// <summary>窗口内的平均；窗口里没有新采样（面板关了很久）就用最近那一个，不先显示空。</summary>
    private double? SpPowerAvg()
    {
        if (_spPwSamples.Count == 0) return null;
        long now = Environment.TickCount64;
        var recent = _spPwSamples.Where(s => now - s.T <= SpPwWindowMs).ToList();
        return recent.Count > 0 ? recent.Average(s => s.W) : _spPwSamples.Last().W;
    }

    private string SpPwSub()
    {
        string who = _spGame?.Title ?? "全局";
        if (who.Length > 12) who = who[..11] + "…";
        double act = SpNum(_spState, "power.actual.package", -1), temp = SpNum(_spState, "power.live.cpuTemp", -1);
        var parts = new List<string> { who };
        if (SpPowerAvg() is double avg) parts.Add($"平均 {avg:0} W");
        if (temp > 0) parts.Add($"{temp:0} °C");
        return string.Join(" · ", parts);
    }

    private void SpPaintPwText(SpState sp)
    {
        using var _ink = SpInk(sp);
        float x0 = SpBX + 20, y0 = SpGY0 + 8, w = 440, h = 80;
        var surf = SpSurf(ref sp.PwTextSurf, sp.PwText, x0, y0, w, h);
        using var ds = CanvasComposition.CreateDrawingSession(surf);
        ds.Clear(Colors.Transparent);
        ds.Transform = Matrix3x2.CreateTranslation(-x0, -y0) * Matrix3x2.CreateScale(CsRaster);
        using (var tf = new CanvasTextFormat { FontFamily = RwCjk, FontSize = 28, FontWeight = RsWt("功耗"), WordWrapping = CanvasWordWrapping.NoWrap })
            ds.DrawText("功耗", SpBX + 26, SpGY0 + 12, RmInk, tf);
        string sub = SpPwSub();
        using var sf = new CanvasTextFormat { FontFamily = RmFont(sub), FontSize = 20, FontWeight = new Windows.UI.Text.FontWeight(500), WordWrapping = CanvasWordWrapping.NoWrap, TrimmingGranularity = CanvasTextTrimmingGranularity.Character, TrimmingSign = CanvasTrimmingSign.Ellipsis };
        // 12-12 jinyu：玻璃上原来的灰字看不清，改成 78 % 白（亮色实体面板仍用 RsSub）
        ds.DrawText(sub, new Windows.Foundation.Rect(SpBX + 26, SpGY0 + 52, 410, 30), sp.Glass ? Color.FromArgb(200, 0xF4, 0xF5, 0xF8) : RsSub, sf);
    }

    private void SpPaintChev(SpState sp)
    {
        using var _ink = SpInk(sp);
        float x0 = SpRollX - 40, y0 = SpRollY, w = SpBX + SpBW - x0, h = 66;
        var surf = SpSurf(ref sp.PwChevSurf, sp.PwChev, x0, y0, w, h);
        using var ds = CanvasComposition.CreateDrawingSession(surf);
        ds.Clear(Colors.Transparent);
        ds.Transform = Matrix3x2.CreateTranslation(-x0, -y0) * Matrix3x2.CreateScale(CsRaster);
        float cy = SpRollY + 36;
        SpIcon(ds, "qam.l", SpRollX - 15, cy, 22, SpOn2, 2.5f);
        SpIcon(ds, "qam.r", SpBX + SpBW - 26 - 11, cy, 22, SpOn2, 2.5f);
    }

    private CompositionDrawingSurface SpTextSurf(string text, float w, float h, float size, string font, ushort weight, Color c, bool right, out Vector2 dim)
    {
        var surf = G.Surface((int)Math.Ceiling(w * CsRaster), (int)Math.Ceiling(h * CsRaster));
        using (var ds = CanvasComposition.CreateDrawingSession(surf))
        {
            ds.Clear(Colors.Transparent);
            ds.Transform = Matrix3x2.CreateScale(CsRaster);
            using var f = new CanvasTextFormat { FontFamily = font, FontSize = size, FontWeight = new Windows.UI.Text.FontWeight(weight), VerticalAlignment = CanvasVerticalAlignment.Center, HorizontalAlignment = right ? CanvasHorizontalAlignment.Right : CanvasHorizontalAlignment.Left, WordWrapping = CanvasWordWrapping.NoWrap, TrimmingGranularity = CanvasTextTrimmingGranularity.Character, TrimmingSign = CanvasTrimmingSign.Ellipsis };
            ds.DrawText(text, new Windows.Foundation.Rect(0, 0, w, h), c, f);
        }
        dim = new Vector2(w, h);
        return surf;
    }

    /// <summary>功耗数字：按方向上下滚动换位（220 ms，新的从下 / 上 60 % 处进来，旧的反向出去）。</summary>
    private void SpRollTo(SpState sp, int value, int dir)
    {
        using var _ink = SpInk(sp);
        var surf = SpTextSurf(value.ToString(), 92, 66, 60, RwPoppinsB, 700, RmInk, true, out var dim);
        var v = G.Sprite(G.C.CreateSurfaceBrush(surf), relative: false);
        v.Size = dim;
        sp.Roll.Children.InsertAtTop(v);
        var old = sp.RollCur;
        sp.RollCur = v;
        var ease = new Bezier(0.2f, 1f, 0.3f, 1f);
        if (dir == 0 || Reduced)
        {
            if (old != null) SpDropVis(sp.Roll, old);
            return;
        }
        v.Offset = new Vector3(0, dir * 40, 0);
        v.Opacity = 0;
        v.StartAnimation("Offset", CsV3(Vector3.Zero, 220, ease));
        v.StartAnimation("Opacity", CsS(1, 220, ease));
        // 连按时还没走完的旧数字：直接拿掉，只留正在出去的这一个
        foreach (var c in sp.Roll.Children.ToList()) if (c != v && c != old) SpDropVis(sp.Roll, c);
        if (old != null)
        {
            old.StartAnimation("Offset", CsV3(new Vector3(0, -dir * 40, 0), 220, ease));
            old.StartAnimation("Opacity", CsS(0, 220, ease));
            After(240, () => SpDropVis(sp.Roll, old));
        }
    }

    // ---------------- 选项行（帧率上限 / 分辨率 / 刷新率）：二级页的下拉组件 ----------------

    private static readonly int[] SpFps = { 0, 30, 40, 60 };

    private (string Title, string[] Options, int Current) SpPick(int i)
    {
        switch (SpPicks[i])
        {
            case "fps":
            {
                int now = (int)SpNum(_spState, "system.fpsLimit");
                var list = SpFps.Append(now).Distinct().Order().ToArray();
                return ("帧率上限", list.Select(f => f == 0 ? "不限" : f.ToString()).ToArray(), Array.IndexOf(list, now));
            }
            case "res":
            {
                var list = _spResList.Length > 0 ? _spResList : new[] { _spRes.W > 0 ? _spRes : (W: 1920, H: 1200) };
                int cur = Math.Max(0, Array.FindIndex(list, r => r == _spRes));
                return ("分辨率", list.Select(r => $"{r.W}×{r.H}").ToArray(), cur);
            }
            default:
            {
                var rates = SpRates();
                double hz = SpNum(_spState, "system.refresh");
                if (rates.Count == 0) rates.Add(hz > 0 ? hz : 60);
                int cur = Math.Max(0, rates.IndexOf(hz));
                return ("刷新率", rates.Select(r => $"{r:0} Hz").ToArray(), cur);
            }
        }
    }

    private List<double> SpRates() =>
        (_spState?["system"]?["refreshRates"] as JsonArray)?.Select(n => n is JsonValue v && v.TryGetValue(out double x) ? x : 0).Where(x => x >= 40).Distinct().OrderByDescending(x => x).ToList() ?? new();

    private void SpPaintPickBg(SpState sp, int i)
    {
        using var _ink = SpInk(sp);
        float y = SpPickY(i), h = SpPickRowH, x0 = SpBX, pad = 12;
        var surf = SpSurf(ref sp.PickBgSurf[i], sp.PickBg[i], x0 - pad, y - pad, SpBW + pad * 2, h + pad * 2);
        using var ds = CanvasComposition.CreateDrawingSession(surf);
        ds.Clear(Colors.Transparent);
        ds.Transform = Matrix3x2.CreateTranslation(pad - x0, pad - y) * Matrix3x2.CreateScale(CsRaster);
        var (title, _, _) = SpPick(i);
        using (var tf = new CanvasTextFormat { FontFamily = RmFont(title), FontSize = 28, FontWeight = RsWt(title), VerticalAlignment = CanvasVerticalAlignment.Center, WordWrapping = CanvasWordWrapping.NoWrap })
            ds.DrawText(title, new Windows.Foundation.Rect(SpBX + 26, y, 300, h), RmInk, tf);
        RsPaintPickPill(ds, SpPickX, y + h / 2 - SpPickH / 2, SpPickW, SpPickH, "", sp.Drop_ == i, 24, text: false, glass: true);
    }

    /// <summary>胶囊里的当前值：dir ≠ 0 时旧值往反方向滑出、新值从这边滑进来（200 ms、40 px）。</summary>
    private void SpSetPickVal(SpState sp, int i, int dir)
    {
        using var _ink = SpInk(sp);
        var (_, opts, cur) = SpPick(i);
        string text = cur >= 0 && cur < opts.Length ? opts[cur] : "";
        if (dir == 0 && sp.PickText[i] == text) return;
        sp.PickText[i] = text;
        var box = sp.PickVal[i];
        float w = box.Size.X;
        var surf = G.Surface((int)Math.Ceiling(w * CsRaster), (int)Math.Ceiling(SpPickH * CsRaster));
        using (var ds = CanvasComposition.CreateDrawingSession(surf))
        {
            ds.Clear(Colors.Transparent);
            ds.Transform = Matrix3x2.CreateTranslation(-(SpPickX + 4), -box.Offset.Y) * Matrix3x2.CreateScale(CsRaster);
            RsPaintPickText(ds, SpPickX, box.Offset.Y, SpPickW, SpPickH, text, 24);
        }
        var v = G.Sprite(G.C.CreateSurfaceBrush(surf), relative: false);
        v.Size = new Vector2(w, SpPickH);
        box.Children.InsertAtTop(v);
        var old = sp.PickCur[i];
        sp.PickCur[i] = v;
        foreach (var c in box.Children.ToList()) if (c != v && c != old) SpDropVis(box, c);
        if (old == null) return;
        if (dir == 0 || Reduced) { SpDropVis(box, old); return; }
        var ease = new Bezier(0.2f, 1f, 0.3f, 1f);
        v.Offset = new Vector3(dir * 40, 0, 0); v.Opacity = 0;
        v.StartAnimation("Offset", CsV3(Vector3.Zero, 200, ease));
        v.StartAnimation("Opacity", CsS(1, 200, ease));
        old.StartAnimation("Offset", CsV3(new Vector3(-dir * 40, 0, 0), 200, ease));
        old.StartAnimation("Opacity", CsS(0, 200, ease));
        After(220, () => SpDropVis(box, old));
    }

    // ---------------- 焦点 ----------------

    /// <summary>可聚焦的项：(编号, 行, 方框, 括号样式)。样式 c = 圆 / 胶囊（括号圆角 = 高的一半），row = 整行，none = 不画括号。</summary>
    private List<(string Id, int Row, float X, float Y, float W, float H, string Kind)> SpItems(SpState sp)
    {
        var l = new List<(string, int, float, float, float, float, string)>();
        if (sp.SubPage != null)
        {
            for (int i = 0; i < sp.SubRows.Count; i++) l.Add(($"r:{i}", i, SpBX, SpSubY + i * SpSubRowH, SpBW, SpSubRowH, "row"));
            return l;
        }
        for (int i = 0; i < SpTiles.Length; i++) { var (x, y) = SpTileXY(i); l.Add(($"t:{SpTiles[i].Id}", i / 5, x, y, SpTile, SpTile, "c")); }
        l.Add(("s:bri", 2, SpBX, SpBriY, SpBW, SpSlH, "c"));
        l.Add(("s:vol", 3, SpBX, SpVolY, SpBW, SpSlH, "c"));
        l.Add(("m:pw", 4, SpBX, SpGY0, SpBW, SpPwH, "none"));
        for (int i = 0; i < 3; i++) l.Add(($"o:{SpPicks[i]}", 5 + i, SpBX, SpPickY(i), SpBW, SpPickRowH, "row"));
        return l;
    }

    private void SpFocusTo(SpState sp, string id, bool move)
    {
        var items = SpItems(sp);
        var it = items.FirstOrDefault(e => e.Id == id);
        if (it.Id == null) { if (items.Count == 0) return; it = items[0]; }
        sp.Focus = it.Id;
        bool pw = it.Id == "m:pw";
        sp.P.StartAnimation("foc", CsS(pw ? 1 : 0, Reduced ? 1 : 140, Bezier.EaseOut));
        GamepadPoller.RepeatOverrideMs = it.Id.StartsWith("s:") ? 75 : pw ? 110 : 0;
        if (it.Kind == "none") { SpCursorShow(sp, false, 90); return; }
        SpCursorRect(sp, it.X, it.Y, it.W, it.H, it.Kind, move);
        if (sp.Open && !sp.CurShown && move) SpCursorShow(sp, true, 90);
    }

    private void SpCursorShow(SpState sp, bool on, double ms, double delay = 0)
    {
        sp.CurShown = on;
        foreach (var v in SpCursorVis(sp)) { v.StopAnimation("Opacity"); v.StartAnimation("Opacity", CsS(on ? 1 : 0, Math.Max(1, ms), Bezier.EaseOut, delay)); }
    }

    /// <summary>括号到一个方框：c 样式按圆形/胶囊同心半圆端头，opt / row 按各自圆角用统一 CurToCocoon 渲染。</summary>
    private void SpCursorRect(SpState sp, float x, float y, float w, float h, string kind, bool move)
    {
        float targetR = kind == "c" ? MathF.Min(w, h) / 2f : kind == "opt" ? 24f : h <= 90f ? 24f : 28f;
        CurToCocoon(SpCur(sp), x, y, w, h, targetR, move);
    }

    private CurSet SpCur(SpState sp) => sp.CurS ??= new CurSet { Glow = sp.Glow, Line = sp.Line, Line2 = sp.Line2, Rim = sp.Rim };

    // ---------------- 输入 ----------------

    private void SpMove(Direction dir)
    {
        if (_sp is not { Open: true } sp) { Cue(Sfx.None); return; }
        if (_spEdit != null) { Cue(Sfx.None); return; }
        int dx = dir == Direction.Left ? -1 : dir == Direction.Right ? 1 : 0, dy = dir == Direction.Up ? -1 : dir == Direction.Down ? 1 : 0;
        if (sp.Drop_ >= 0)
        {
            if (dy == 0) { Cue(Sfx.Bump); return; }
            int n = SpPick(sp.Drop_).Options.Length, to = sp.DropSel + dy;
            if (to < 0 || to >= n) { Cue(Sfx.Bump); return; }
            sp.DropSel = to;
            CuePan(0.4f);
            SpCursorRect(sp, SpPickX, SpDropY(sp) + to * SpOptH, SpPickW, SpOptH, "c", move: true);
            return;
        }
        var items = SpItems(sp);
        var cur = items.FirstOrDefault(e => e.Id == sp.Focus);
        if (cur.Id == null) { SpFocusTo(sp, items[0].Id, false); return; }
        if (dx != 0)
        {
            if (SpAdjust(sp, cur.Id, dx)) return;
            var row = items.Where(e => e.Row == cur.Row).ToList();
            int j = row.FindIndex(e => e.Id == cur.Id) + dx;
            if (j < 0 || j >= row.Count) { Cue(Sfx.Bump, pan: dx < 0 ? 0.2f : 0.8f); return; }
            if (sp.Armed != null) { sp.Armed = null; SpPaintSub(sp); }
            CuePan(0.5f);
            SpFocusTo(sp, row[j].Id, move: true);
            return;
        }
        int nr = cur.Row + dy;
        var next = items.Where(e => e.Row == nr).ToList();
        if (next.Count == 0) { Cue(Sfx.Bump, pan: 0.5f); return; }
        float cx = cur.X + cur.W / 2;
        var best = next.OrderBy(e => MathF.Abs(e.X + e.W / 2 - cx)).First();
        if (sp.Armed != null) { sp.Armed = null; SpPaintSub(sp); }
        CuePan(0.5f);
        SpFocusTo(sp, best.Id, move: true);
    }

    /// <summary>←→ 调值：滑块 ±5 %，功耗 ±1 W，选项行直接切换（到头不循环）。调了返回 true。</summary>
    private bool SpAdjust(SpState sp, string id, int d)
    {
        if (id.StartsWith("s:"))
        {
            int k = id == "s:bri" ? 0 : 1;
            int now = SpLevel(k), v = Math.Clamp(now + 5 * d, 0, 100);
            if (v == now && !(k == 1 && Bool(_spState?["system"]?["muted"]))) { Cue(Sfx.Bump); return true; }
            Cue(d > 0 ? Sfx.SliderUp : Sfx.SliderDown, MathF.Pow(2, v / 100f - 0.5f));
            SpSetLevel(sp, k, v);
            return true;
        }
        if (id == "m:pw") { SpSetTdp(sp, _spTdp + d); return true; }
        if (id.StartsWith("o:"))
        {
            int i = Array.IndexOf(SpPicks, id[2..]);
            var (_, opts, cur) = SpPick(i);
            int to = cur + d;
            if (to < 0 || to >= opts.Length) { Cue(Sfx.Bump); return true; }
            Cue(Sfx.Nav, pan: d < 0 ? 0.2f : 0.8f);
            SpChoose(sp, i, to);
            return true;
        }
        return false;
    }

    private void SpActivate()
    {
        if (_sp is not { Open: true } sp) { Cue(Sfx.None); return; }
        if (_spEdit != null) { Cue(Sfx.None); SpEditCommit(); return; }
        if (sp.Drop_ >= 0)
        {
            int i = sp.Drop_, sel = sp.DropSel;
            Cue(Sfx.Positive);
            SpDropClose(sp, animate: true);
            if (sel != SpPick(i).Current) SpChoose(sp, i, sel);
            return;
        }
        string f = sp.Focus;
        if (sp.SubPage != null) { SpSubActivate(sp, f); return; }
        if (f.StartsWith("t:")) { SpTileActivate(sp, f[2..]); return; }
        if (f == "s:vol") { SpToggleMute(sp); return; }
        if (f.StartsWith("o:")) { SpDropOpen(sp, Array.IndexOf(SpPicks, f[2..])); return; }
        Cue(Sfx.Bump);
    }

    private void SpBack()
    {
        if (_sp is not { Open: true } sp) return;
        if (_spEdit != null) { Cue(Sfx.Back); SpEditCancel(); return; }
        if (sp.Drop_ >= 0) { Cue(Sfx.Back); SpDropClose(sp, animate: true); return; }
        if (sp.SubPage != null) { Cue(Sfx.Back); SpSubLeave(sp); return; }
        SpClose();
    }

    // ---------------- 快捷开关 ----------------

    private void SpTileActivate(SpState sp, string id)
    {
        if (sp.Tiles.TryGetValue(id, out var t) && !Reduced)
        {
            var a = G.C.CreateVector3KeyFrameAnimation();
            a.InsertKeyFrame(0.35f, new Vector3(0.93f, 0.93f, 1), G.Ease(Bezier.EaseOut));
            a.InsertKeyFrame(1, Vector3.One, G.Ease(new Bezier(0.22f, 1f, 0.36f, 1f)));
            a.Duration = TimeSpan.FromMilliseconds(220);
            t.Off.StartAnimation("Scale", a); t.On.StartAnimation("Scale", a);
        }
        Log.Info($"side panel tile {id}");
        switch (id)
        {
            case "wifi": case "bt": case "pwr":
                Cue(Sfx.MenuIn);
                SpSubEnter(sp, id);
                return;
            case "osd":
            {
                // A 按顺序换档：关 → 简洁 → 标准 → 详细 → 完整 → 关（和设置里同一组档位）
                if (_spDraft is not { } d) { Cue(Sfx.Bump); return; }
                if (d["osd"] is not JsonObject osd) { osd = new JsonObject(); d["osd"] = osd; }
                int next = (SpOsdLevel() + 1) % 5;
                osd["enabled"] = next > 0;
                if (next > 0) osd["level"] = next;
                Cue(next > 0 ? Sfx.ToggleOn : Sfx.ToggleOff);
                SpQueue("save_power", JsonValue.Create(0), d.DeepClone());
                SpPaintTile(sp, Array.FindIndex(SpTiles, e => e.Id == "osd"));
                SpApplyTiles(sp, animate: true);
                return;
            }
            case "pad":
            {
                bool toMouse = !_spMouse;
                _spMouse = toMouse;
                Cue(toMouse ? Sfx.ToggleOff : Sfx.ToggleOn);
                SpPaintTile(sp, Array.FindIndex(SpTiles, e => e.Id == "pad"));
                SpApplyTiles(sp, animate: true);
                SpQueue("set_gamepad_mode", JsonValue.Create(toMouse ? "desktop" : "xinput"));
                // 切成键鼠后手柄不再驱动界面：面板收起
                if (toMouse) After(260, () => SpClose());
                return;
            }
            case "gear":
                // 系统设置（11-21 jinyu：不是 Playrail 设置）
                Cue(Sfx.Activate);
                SpClose(instant: true);
                SystemInfo.Open("ms-settings:");
                return;
            case "shot":
                SpClose(instant: true);
                After(150, async () =>
                {
                    string? path = await CaptureScreenshotAsync(0);
                    if (path == null) Toast(_shotNeedsPermission ? "截图没能保存：在游戏库里允许「屏幕截图」权限" : "截图没能保存");
                    else { Cue(Sfx.Shutter); Toast("已截图"); }
                });
                return;
            case "kbd":
                SpClose(instant: true);
                SpQueue("toggle_keyboard");
                return;
        }
    }

    // ---------------- 子页：Wi-Fi / 蓝牙 / 电源 ----------------

    private void SpSubEnter(SpState sp, string page)
    {
        sp.SubFrom = sp.Focus;
        sp.SubPage = page;
        sp.Armed = null;
        SpBuildSub(sp);
        SpPaintSub(sp);
        if (Reduced) { sp.Body.Opacity = 0; sp.Sub.Opacity = 1; }
        else
        {
            sp.Body.StartAnimation("Opacity", CsS(0, 90, Bezier.EaseOut));
            sp.Sub.StartAnimation("Opacity", CsS(1, 140, Bezier.EaseOut, 40));
        }
        SpFocusTo(sp, "r:0", move: true);
        if (page == "wifi") _ = SpScanWifi(sp);
        if (page == "bt") _ = SpScanBt(sp);
    }

    private void SpSubLeave(SpState sp)
    {
        sp.SubPage = null;
        sp.Armed = null;
        if (Reduced) { sp.Body.Opacity = 1; sp.Sub.Opacity = 0; }
        else
        {
            sp.Sub.StartAnimation("Opacity", CsS(0, 90, Bezier.EaseOut));
            sp.Body.StartAnimation("Opacity", CsS(1, 140, Bezier.EaseOut, 40));
        }
        SpFocusTo(sp, sp.SubFrom ?? "t:wifi", move: true);
    }

    private void SpBuildSub(SpState sp)
    {
        var rows = new List<(string, string, string, string, bool, bool)>();
        switch (sp.SubPage)
        {
            case "wifi":
                rows.Add(("toggle", "qam.wifi", "Wi-Fi", "", true, _spWifi == true));
                if (_spWifi == true)
                    foreach (var n in _spNets.Take(10))
                        rows.Add(("net:" + n.Id, $"sig:{Math.Clamp(n.Signal, 0, 4)}", n.Name,
                            _spConnecting == n.Id ? "正在连接…" : n.Connected ? "已连接" : n.Saved ? "已保存" : n.Secured ? "lock" : "", false, n.Connected));
                break;
            case "bt":
                rows.Add(("toggle", "qam.bt", "蓝牙", "", true, _spBt == true));
                if (_spBt == true)
                    foreach (var n in _spBtNames.Take(10)) rows.Add(("dev", n.Contains("Controller", StringComparison.OrdinalIgnoreCase) ? "qam.pad" : "qam.headphones", n, "已连接", false, true));
                break;
            default:
                rows.Add(("sleep", "qam.sleep", "睡眠", "", false, false));
                rows.Add(("restart", "qam.restart", "重启", "", false, false));
                rows.Add(("off", "qam.off", "关机", "", false, false));
                break;
        }
        sp.SubRows = rows;
    }

    private void SpPaintSub(SpState sp)
    {
        using var _ink = SpInk(sp);
        if (sp.SubPage == null) return;
        {
            var v = sp.Sub.Children.OfType<SpriteVisual>().FirstOrDefault();
            if (v == null) { v = G.Sprite(G.C.CreateSurfaceBrush(), relative: false); sp.Sub.Children.InsertAtTop(v); }
            float x0 = SpBX - 20, y0 = SpTileY - 10, w = SpBW + 40, h = SpGY1 - y0;
            var surf = SpSurf(ref sp.SubSurf, v, x0, y0, w, h);
            using var ds = CanvasComposition.CreateDrawingSession(surf);
            ds.Clear(Colors.Transparent);
            ds.Transform = Matrix3x2.CreateTranslation(-x0, -y0) * Matrix3x2.CreateScale(CsRaster);
            using var apHost = ApHost(v, sp.SubPage);
            string title = sp.SubPage switch { "wifi" => "Wi-Fi", "bt" => "蓝牙", _ => "电源" };
            using (var tf = new CanvasTextFormat { FontFamily = RmFont(title), FontSize = 32, FontWeight = RsWt(title), WordWrapping = CanvasWordWrapping.NoWrap })
                ds.DrawText(title, SpBX + 6, SpTileY + 6, RmInk, tf);
            for (int i = 0; i < sp.SubRows.Count; i++)
            {
                var (rid, icon, name, right, toggle, on) = sp.SubRows[i];
                float y = SpSubY + i * SpSubRowH, cy = y + SpSubRowH / 2;
                bool armed = sp.Armed == rid;
                var ink = armed ? RmRed : RmInk;
                if (icon.StartsWith("sig:")) SpSignal(ds, SpBX + 24, cy, int.Parse(icon[4..]));
                else SpIcon(ds, icon, SpBX + 24, cy, 36, armed ? RmRed : SpMute, 2);
                string label = armed ? "再按一次" + name : name;
                using (var nf = new CanvasTextFormat { FontFamily = RmFont(label), FontSize = 25, FontWeight = RsWt(label, 500), VerticalAlignment = CanvasVerticalAlignment.Center, WordWrapping = CanvasWordWrapping.NoWrap, TrimmingGranularity = CanvasTextTrimmingGranularity.Character, TrimmingSign = CanvasTrimmingSign.Ellipsis })
                    ds.DrawText(label, new Windows.Foundation.Rect(SpBX + 62, y, toggle ? 520 : 470, SpSubRowH), ink, nf);
                if (toggle)
                {
                    float tw = 84, tx = SpBX + SpBW - 6 - tw;
                    ApToggle(ds, tx, cy, tw, on, rid);   // 12-09：液态玻璃开关
                }
                else if (right == "lock") SpIcon(ds, "qam.lock", SpBX + SpBW - 24, cy, 26, SpMute, 2);
                else if (right.Length > 0)
                {
                    using var rf = new CanvasTextFormat { FontFamily = RmFont(right), FontSize = 22, FontWeight = RsWt(right, 500), HorizontalAlignment = CanvasHorizontalAlignment.Right, VerticalAlignment = CanvasVerticalAlignment.Center, WordWrapping = CanvasWordWrapping.NoWrap };
                    ds.DrawText(right, new Windows.Foundation.Rect(SpBX + 300, y, SpBW - 306, SpSubRowH), SpMute, rf);
                }
                if (i > 0) ds.FillRectangle(SpBX + 62, y - 1, SpBW - 68, 2, Ck(Color.FromArgb(255, 0xE6, 0xE7, 0xEA)));
            }
        }
    }

    private void SpSubActivate(SpState sp, string f)
    {
        int i = int.Parse(f[2..]);
        if (i < 0 || i >= sp.SubRows.Count) return;
        var row = sp.SubRows[i];
        switch (sp.SubPage)
        {
            case "wifi" or "bt" when row.Id == "toggle":
            {
                var kind = sp.SubPage == "wifi" ? RadioKind.WiFi : RadioKind.Bluetooth;
                bool next = !row.On;
                if (kind == RadioKind.WiFi) _spWifi = next; else _spBt = next;
                Cue(next ? Sfx.ToggleOn : Sfx.ToggleOff);
                SpBuildSub(sp); SpPaintSub(sp); SpApplyTiles(sp, animate: false);
                _ = SpSetRadio(sp, kind, next);
                return;
            }
            case "wifi" when row.Id.StartsWith("net:"):
            {
                var e = _spNets.FirstOrDefault(n => "net:" + n.Id == row.Id);
                if (e == null || e.Connected || _spConnecting != null) { Cue(Sfx.Bump); return; }
                // 企业网络（802.1X，要账号 / 证书）：侧栏里不做，交给系统设置
                if (e.Network?.SecuritySettings.NetworkAuthenticationType is Windows.Networking.Connectivity.NetworkAuthenticationType.Rsna or Windows.Networking.Connectivity.NetworkAuthenticationType.Wpa or Windows.Networking.Connectivity.NetworkAuthenticationType.Ihv && !e.Saved)
                { Cue(Sfx.Bump); Toast($"「{e.Name}」是企业网络：在系统设置里连接"); SystemInfo.Open("ms-settings:network-wifi"); return; }
                if (e.Secured && !e.Saved) { SpEditBegin(sp, e); return; }
                Cue(Sfx.Activate);
                _spConnecting = e.Id;
                SpBuildSub(sp); SpPaintSub(sp);
                _ = Task.Run(async () =>
                {
                    var st = Windows.Devices.WiFi.WiFiConnectionStatus.UnspecifiedFailure;
                    try { st = _spDry ? Windows.Devices.WiFi.WiFiConnectionStatus.Success : await QamWireless.Connect(e, null); } catch (Exception ex) { Log.Warn($"side panel wifi connect: {ex.Message}"); }
                    _dq.TryEnqueue(() =>
                    {
                        _spConnecting = null;
                        if (st != Windows.Devices.WiFi.WiFiConnectionStatus.Success) Toast($"没有连上「{e.Name}」");
                        if (_sp == sp && sp.SubPage == "wifi") { SpBuildSub(sp); SpPaintSub(sp); _ = SpScanWifi(sp); }
                    });
                });
                return;
            }
            case "pwr":
            {
                if (row.Id == "sleep")
                {
                    nint hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_window);
                    SpClose(instant: true);
                    if (!Program.Args.Contains("--power-dry")) After(300, () => SystemInfo.Sleep(hwnd));
                    return;
                }
                if (sp.Armed != row.Id) { sp.Armed = row.Id; Cue(Sfx.ModalShow); SpPaintSub(sp); return; }
                SpClose(instant: true);
                if (!Program.Args.Contains("--power-dry")) _ = CcRequestAnimatedPower(row.Id == "off" ? "shutdown" : "restart");
                return;
            }
        }
        Cue(Sfx.Bump);
    }

    private async Task SpSetRadio(SpState sp, RadioKind kind, bool on)
    {
        if (_spDry) return;
        try
        {
            if (await Radio.RequestAccessAsync() != RadioAccessStatus.Allowed) { Toast("没有切换：没有权限"); return; }
            foreach (var r in await Radio.GetRadiosAsync())
                if (r.Kind == kind)
                {
                    // 12-14 巡检：以前不看返回值，被系统拒绝（飞行模式、策略）时开关弹回去也没有一句话
                    var st = await r.SetStateAsync(on ? RadioState.On : RadioState.Off);
                    if (st != RadioAccessStatus.Allowed) Toast($"没有切换：系统不允许（{st}）");
                    break;
                }
        }
        catch (Exception ex) { Toast($"没有切换：{ex.Message}"); }
        await Task.Delay(600);
        if (_sp != sp) return;
        if (kind == RadioKind.WiFi && sp.SubPage == "wifi") await SpScanWifi(sp);
        if (kind == RadioKind.Bluetooth && sp.SubPage == "bt") await SpScanBt(sp);
    }

    private async Task SpScanWifi(SpState sp)
    {
        if (_spWifi != true) return;
        try { _spNets = await QamWireless.Wifi(); }
        catch (Exception ex) { Log.Warn($"side panel wifi scan: {ex.Message}"); }
        if (_sp != sp || sp.SubPage != "wifi") return;
        SpBuildSub(sp); SpPaintSub(sp);
    }

    private async Task SpScanBt(SpState sp)
    {
        try
        {
            var sel = Windows.Devices.Bluetooth.BluetoothDevice.GetDeviceSelectorFromConnectionStatus(Windows.Devices.Bluetooth.BluetoothConnectionStatus.Connected);
            var le = Windows.Devices.Bluetooth.BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(Windows.Devices.Bluetooth.BluetoothConnectionStatus.Connected);
            var a = await Windows.Devices.Enumeration.DeviceInformation.FindAllAsync(sel);
            var b = await Windows.Devices.Enumeration.DeviceInformation.FindAllAsync(le);
            _spBtNames = a.Select(d => d.Name).Concat(b.Select(d => d.Name)).Where(n => !string.IsNullOrEmpty(n)).Distinct().ToList();
        }
        catch (Exception ex) { Log.Warn($"side panel bluetooth: {ex.Message}"); }
        if (_sp != sp || sp.SubPage != "bt") return;
        SpBuildSub(sp); SpPaintSub(sp);
    }

    /// <summary>信号强度：四根由短到长的竖条，亮几根看格数。</summary>
    private static void SpSignal(CanvasDrawingSession ds, float cx, float cy, int bars)
    {
        for (int i = 0; i < 4; i++)
        {
            float h = 8 + i * 6, x = cx - 14 + i * 8;
            ds.FillRoundedRectangle(x, cy + 13 - h, 5, h, 2.5f, 2.5f, i < bars ? SpTileInk : Ck(Color.FromArgb(255, 0xC9, 0xCB, 0xD2)));
        }
    }

    // ---------------- Wi-Fi 密码（复用二级页的输入卡 + 系统触摸键盘） ----------------

    private sealed class SpEditState { public required QamWireless.Entry Net; public string? Note; public bool Err, Busy; }
    private SpEditState? _spEdit;
    private string? _spConnecting;

    private Visual[] SpEditFade(SpState sp) => new Visual[] { sp.Panel };

    /// <summary>Wi-Fi 密码用的输入框：样式照二级页输入框（透明底、无边框、深色字），只是字遮成圆点，不带显示密码按钮。</summary>
    private Microsoft.UI.Xaml.Controls.PasswordBox? _spPw;

    private Microsoft.UI.Xaml.Controls.PasswordBox SpEnsurePw()
    {
        if (_spPw != null) return _spPw;
        var box = new Microsoft.UI.Xaml.Controls.PasswordBox
        {
            MinHeight = 0,
            BorderThickness = new Microsoft.UI.Xaml.Thickness(0),
            Padding = new Microsoft.UI.Xaml.Thickness(0),
            VerticalContentAlignment = Microsoft.UI.Xaml.VerticalAlignment.Center,
            RequestedTheme = Microsoft.UI.Xaml.ElementTheme.Light,
            PasswordRevealMode = Microsoft.UI.Xaml.Controls.PasswordRevealMode.Hidden,
            Visibility = Microsoft.UI.Xaml.Visibility.Collapsed,
        };
        var bg = new Microsoft.UI.Xaml.Media.SolidColorBrush(Color.FromArgb(0, 0xFF, 0xFF, 0xFF));
        var ink = new Microsoft.UI.Xaml.Media.SolidColorBrush(RmInk);
        foreach (var key in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused" }) box.Resources[key] = bg;
        foreach (var key in new[] { "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused" }) box.Resources[key] = new Microsoft.UI.Xaml.Media.SolidColorBrush(Colors.Transparent);
        foreach (var key in new[] { "TextControlForeground", "TextControlForegroundPointerOver", "TextControlForegroundFocused" }) box.Resources[key] = ink;
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; SpEditCommit(); }
            else if (e.Key == Windows.System.VirtualKey.Escape) { e.Handled = true; SpEditCancel(); }
        };
        box.GotFocus += (_, _) => ShowTouchKeyboard();
        box.LostFocus += (_, _) => HideTouchKeyboardSoon();
        box.PasswordChanging += (s, e) => { if (e.IsContentChanging && s.FocusState != Microsoft.UI.Xaml.FocusState.Unfocused) SoundFx.Play(Sfx.Typing); };
        _rootEl.Overlay.Children.Add(box);
        return _spPw = box;
    }

    private void SpEditBegin(SpState sp, QamWireless.Entry e)
    {
        var box = SpEnsurePw();
        box.SelectionHighlightColor = CkSelectionBrush();
        var ed = new SpEditState { Net = e };
        _spEdit = ed;
        Cue(Sfx.Activate);
        EdShowCard(sp.Root, SpEditFade(sp), e.Name);
        var o = _cs!.Root.Offset;
        float k = _cs.K;
        box.Password = "";
        box.FontSize = Math.Max(12, 44 * k);
        box.Width = (RsFieldW - 70) * k;
        box.Height = (RsFieldH - 40) * k;
        Microsoft.UI.Xaml.Controls.Canvas.SetLeft(box, o.X + (RsFieldX + 35) * k);
        Microsoft.UI.Xaml.Controls.Canvas.SetTop(box, o.Y + (RsFieldY + 20) * k);
        box.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
        _dq.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (_spEdit != ed) return;
            box.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        });
        Log.Info("side panel wifi password");
    }

    private void SpEditRepaint(SpState sp, SpEditState ed) => EdShowCard(sp.Root, SpEditFade(sp), ed.Net.Name, ed.Note, ed.Err, animate: false);

    /// <summary>A / 回车 / 点 ▶✓：连接（WinRT WiFiAdapter.ConnectAsync + 密码，系统自己建 WPA2 / WPA3 个人版配置）。失败留在输入卡上可以重输。</summary>
    private void SpEditCommit()
    {
        if (_spEdit is not { Busy: false } ed || _sp is not { } sp || _spPw == null) return;
        string pwd = _spPw.Password;
        if (pwd.Length < 8) { Cue(Sfx.Bump); ed.Note = "至少 8 位"; ed.Err = true; SpEditRepaint(sp, ed); return; }
        Cue(Sfx.Activate);
        ed.Busy = true; ed.Note = "正在连接…"; ed.Err = false;
        SpEditRepaint(sp, ed);
        _ = Task.Run(async () =>
        {
            var st = Windows.Devices.WiFi.WiFiConnectionStatus.UnspecifiedFailure;
            try
            {
                if (_spDry) { await Task.Delay(900); st = Windows.Devices.WiFi.WiFiConnectionStatus.InvalidCredential; }
                else st = await QamWireless.Connect(ed.Net, pwd);
            }
            catch (Exception ex) { Log.Warn($"side panel wifi password connect: {ex.Message}"); }
            Log.Info($"side panel wifi connect {st}");
            _dq.TryEnqueue(() =>
            {
                if (_spEdit != ed || _sp != sp) return;
                ed.Busy = false;
                if (st == Windows.Devices.WiFi.WiFiConnectionStatus.Success)
                {
                    Cue(Sfx.Positive);
                    SpEditEnd(sp);
                    if (sp.SubPage == "wifi") _ = SpScanWifi(sp);
                    return;
                }
                Cue(Sfx.Error);
                ed.Err = true;
                ed.Note = st switch
                {
                    Windows.Devices.WiFi.WiFiConnectionStatus.InvalidCredential => "密码不对",
                    Windows.Devices.WiFi.WiFiConnectionStatus.Timeout => "连接超时",
                    Windows.Devices.WiFi.WiFiConnectionStatus.NetworkNotAvailable => "找不到这个网络",
                    _ => "没连上",
                };
                SpEditRepaint(sp, ed);
                if (_spPw != null) { _spPw.Focus(Microsoft.UI.Xaml.FocusState.Programmatic); _spPw.SelectAll(); }
            });
        });
    }

    private void SpEditCancel()
    {
        if (_sp is { } sp) SpEditEnd(sp);
    }

    private void SpEditEnd(SpState sp)
    {
        _spEdit = null;
        if (_spPw != null) { _spPw.Password = ""; _spPw.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed; }
        _rootEl.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        EdHideCard(sp.Root, SpEditFade(sp));
    }

    // ---------------- 下拉 ----------------

    private float SpDropY(SpState sp)
    {
        int n = SpPick(sp.Drop_).Options.Length;
        float capY = SpPickY(sp.Drop_) + SpPickRowH / 2 - SpPickH / 2;
        return sp.DropUp ? capY - 10 - n * SpOptH : capY + SpPickH + 10;
    }

    /// <summary>A：选项卡片在胶囊下面展开（放不下就向上），当前值蓝字；括号从整行缩到当前选项上。</summary>
    private void SpDropOpen(SpState sp, int i)
    {
        var (_, opts, cur) = SpPick(i);
        if (opts.Length < 2) { Cue(Sfx.Bump); return; }
        Cue(Sfx.Activate);
        sp.Drop_ = i;
        sp.DropSel = Math.Max(0, cur);
        float capY = SpPickY(i) + SpPickRowH / 2 - SpPickH / 2, h = opts.Length * SpOptH;
        sp.DropUp = capY + SpPickH + 10 + h > SpT + SpH1 - 12;
        float y0 = SpDropY(sp), pad = 20;
        var surf = SpSurf(ref sp.DropSurf, sp.Drop, SpPickX - pad, y0 - pad, SpPickW + pad * 2, h + pad * 2);
        using (var ds = CanvasComposition.CreateDrawingSession(surf))
        {
            ds.Clear(Colors.Transparent);
            ds.Transform = Matrix3x2.CreateTranslation(pad - SpPickX, pad - y0) * Matrix3x2.CreateScale(CsRaster);
            var row = new RsRow { Kind = RsKind.Pick, Title = "", Options = opts, Current = () => cur };
            RsPaintOptionCard(ds, row, SpPickX, y0, SpPickW, SpOptH, 24);
        }
        sp.Drop.CenterPoint = new Vector3(SpPickW / 2 + pad, sp.DropUp ? h + pad : pad, 0);
        sp.Drop.StopAnimation("Opacity"); sp.Drop.StopAnimation("Scale");
        if (Reduced) { sp.Drop.Opacity = 1; sp.Drop.Scale = Vector3.One; }
        else
        {
            var ease = new Bezier(0.2f, 1f, 0.3f, 1f);
            sp.Drop.Opacity = 0; sp.Drop.Scale = new Vector3(1, 0.6f, 1);
            sp.Drop.StartAnimation("Opacity", CsS(1, 160, ease));
            sp.Drop.StartAnimation("Scale", CsV3(Vector3.One, 160, ease));
        }
        SpPaintPickBg(sp, i);
        SpCursorRect(sp, SpPickX, y0 + sp.DropSel * SpOptH, SpPickW, SpOptH, "c", move: true);
    }

    private void SpDropClose(SpState sp, bool animate)
    {
        if (sp.Drop_ < 0) return;
        int i = sp.Drop_;
        sp.Drop_ = -1;
        SpPaintPickBg(sp, i);
        if (animate && !Reduced)
        {
            sp.Drop.StartAnimation("Opacity", CsS(0, 110, Bezier.EaseOut));
            sp.Drop.StartAnimation("Scale", CsV3(new Vector3(1, 0.8f, 1), 110, Bezier.EaseOut));
        }
        else { sp.Drop.StopAnimation("Opacity"); sp.Drop.Opacity = 0; }
        if (sp.Open) SpFocusTo(sp, $"o:{SpPicks[i]}", move: animate);
    }

    private void SpChoose(SpState sp, int i, int to)
    {
        int cur = SpPick(i).Current;
        int dir = to > cur ? 1 : -1;
        var sys = _spState?["system"] as JsonObject;
        switch (SpPicks[i])
        {
            case "fps":
            {
                var list = SpFps.Append((int)SpNum(_spState, "system.fpsLimit")).Distinct().Order().ToArray();
                int v = list[to];
                if (sys != null) sys["fpsLimit"] = v;
                SpQueue("set_fps_limit", JsonValue.Create(v));
                break;
            }
            case "res":
            {
                if (_spResList.Length == 0) return;
                var r = _spResList[to];
                _spRes = r;
                // 换分辨率要黑一下屏：连按时只换最后停下的那一档
                SpQueueDelayed("set_resolution", 600, JsonValue.Create(r.W), JsonValue.Create(r.H));
                break;
            }
            default:
            {
                var rates = SpRates();
                if (to >= rates.Count) return;
                if (sys != null) sys["refresh"] = rates[to];
                SpQueue("set_refresh_rate", JsonValue.Create(rates[to]));
                break;
            }
        }
        SpSetPickVal(sp, i, dir);
    }

    // ---------------- 写入（同一项只留最新一次，按顺序发） ----------------

    private void SpQueue(string method, params JsonNode?[] args) => SpQueueDelayed(method, 60, args);

    private void SpQueueDelayed(string method, int delayMs, params JsonNode?[] args)
    {
        if (_spDry) { Log.Info($"side panel dry write {method}"); return; }
        _spWrites ??= new SettingsWriteQueue(ex => Toast($"没有改成：{ex.Message}"), () => { if (_sp is { Open: true } s) _ = SpRefresh(s); });
        // save_power 第一个参数是占位（只为了让调用处统一），真正的参数是第二个
        var real = method == "save_power" && args.Length == 2 ? new[] { args[1] } : args;
        _ = _spWrites.Enqueue(method, delayMs, async () =>
        {
            _agent ??= new AgentClient();
            await _agent.Call(method, real);
        });
    }

    private void SpSetLevel(SpState sp, int k, int v)
    {
        if (_spState?["system"] is not JsonObject sys) return;
        string key = k == 0 ? "brightness" : "volume";
        bool unmute = k == 1 && Bool(sys["muted"]);
        sys[key] = v;
        if (unmute) { sys["muted"] = false; sp.StaticMuted = false; SpPaintStatic(sp); }
        SpQueue(k == 0 ? "set_brightness" : "set_volume", JsonValue.Create(v));
        SpApplySliders(sp, animate: true, only: k);
    }

    /// <summary>音量行按 A：静音 / 取消静音（滑钮滑到 0 / 回到原来的音量，左边图标跟着换）。</summary>
    private void SpToggleMute(SpState sp)
    {
        if (_spState?["system"] is not JsonObject sys) { Cue(Sfx.Bump); return; }
        bool m = !Bool(sys["muted"]);
        sys["muted"] = m;
        Cue(m ? Sfx.ToggleOff : Sfx.ToggleOn);
        SpQueue("set_mute", JsonValue.Create(m));
        sp.StaticMuted = m;
        SpPaintStatic(sp);
        SpApplySliders(sp, animate: true, only: 1);
    }

    private (int Lo, int Hi) SpTdpRange() => ((int)SpNum(_spState, "power.limits.tdpMin", 8), (int)SpNum(_spState, "power.limits.tdpMax", 35));

    private int SpTdpNow()
    {
        if (_spGame != null && _spGs?["power"]?["profile"] is JsonObject prof && Str(prof["mode"]) == "manual") return (int)SpNum(prof, "tdp", _spTdp);
        var d = _spDraft;
        if (d == null) return _spTdp;
        if (Bool(d["enabled"]) && Str(d["mode"]) == "manual") return (int)Math.Round(SpNum(d, "manual.tdp", _spTdp));
        double target = SpNum(_spState, "power.target.pl1", -1);
        return (int)Math.Round(target > 0 ? target : SpNum(d, "manual.tdp", _spTdp));
    }

    /// <summary>
    /// 功耗 ±1 W：游戏在运行（而且读到了它的配置）就改这款游戏的固定功耗档，否则改全局固定功耗。
    /// 数字按方向滚、刻度弹簧扫过去（刚度 500、阻尼比 0.8），新亮起的刻度拉高 1.35 倍再落回。
    /// </summary>
    private void SpSetTdp(SpState sp, int v)
    {
        var (lo, hi) = SpTdpRange();
        v = Math.Clamp(v, Math.Max(SpWMin, lo), Math.Min(SpWMax, hi));
        if (v == _spTdp) { Cue(Sfx.Bump); return; }
        int old = _spTdp, dir = Math.Sign(v - old);
        _spTdp = v;
        Cue(dir > 0 ? Sfx.SliderUp : Sfx.SliderDown, MathF.Pow(2, (v - SpWMin) / (float)(SpWMax - SpWMin) - 0.5f));
        SpSpring(sp.P, "pw", v, 500, 0.8f);
        SpRollTo(sp, v, dir);
        if (dir > 0 && !Reduced)
            for (int w = old + 1; w <= v; w++)
            {
                if (w < SpWMin || w > SpWMax) continue;
                var a = G.C.CreateVector3KeyFrameAnimation();
                a.InsertKeyFrame(0.35f, new Vector3(1, 1.35f, 1), G.Ease(Bezier.EaseOut));
                a.InsertKeyFrame(1, Vector3.One, G.Ease(new Bezier(0.3f, 0f, 0.5f, 1f)));
                a.Duration = TimeSpan.FromMilliseconds(260);
                a.DelayTime = Gfx.Ms(30 + (w - old - 1) * 110.0 / Math.Max(1, v - old));
                sp.Ticks[w - SpWMin].StartAnimation("Scale", a);
            }
        if (_spDry) { }
        else if (_spGame is { } g && _spGs?["power"] is JsonObject pw && Str(pw["exe"]) != null)
        {
            var prof = pw["profile"] as JsonObject ?? new JsonObject();
            var p = (JsonObject)prof.DeepClone();
            if (Str(p["mode"]) != "manual")
            {
                p["mode"] = "manual";
                p["freq"] = (int)SpNum(pw, "defaults.manual.freq", 0);
                if (p["boost"] == null) p["boost"] = (int)SpNum(pw, "defaults.boost", 1);
            }
            p["tdp"] = v;
            pw["profile"] = p.DeepClone();
            var req = new JsonObject { ["id"] = g.Id, ["platform"] = g.Platform, ["title"] = g.Title, ["exe"] = Str(_spGs["exe"]), ["magpieKey"] = Str(_spGs["magpie"]?["key"]) };
            _spWrites ??= new SettingsWriteQueue(ex => Toast($"没有改成：{ex.Message}"), () => { if (_sp is { Open: true } s) _ = SpRefresh(s); });
            _ = _spWrites.Enqueue("game_power", 150, async () => { _agent ??= new AgentClient(); await _agent.CallLong("game_settings_set", 40, req, JsonValue.Create("power"), p); });
        }
        else if (_spDraft is { } d)
        {
            d["enabled"] = true; d["mode"] = "manual";
            if (d["manual"] is not JsonObject m) { m = new JsonObject(); d["manual"] = m; }
            m["tdp"] = v;
            SpQueue("save_power", JsonValue.Create(0), d.DeepClone());
        }
    }

    // ---------------- 读状态 ----------------

    private void SpStartTimers(SpState sp)
    {
        sp.Tick?.Stop();
        sp.Tick = _dq.CreateTimer();
        sp.Tick.Interval = TimeSpan.FromMilliseconds(1000);
        sp.Tick.Tick += (_, _) =>
        {
            if (_sp != sp || !sp.Open) { sp.Tick?.Stop(); return; }
            if (sp.Page.Rw is { } rw && RwStatusKey(rw) != sp.StatusKey) SpPaintStatus(sp);
            _ = SpRefresh(sp);
        };
        sp.Tick.Start();
    }

    private bool _spReading;

    private async Task SpRefresh(SpState sp, bool first = false)
    {
        if (_spReading || _spWrites?.IsBusy == true || _spDrag != null || (_spDry && !first)) return;
        _spReading = true;
        long rev = _spWrites?.Revision ?? 0;
        try
        {
            _agent ??= new AgentClient();
            if (await _agent.Call("widget_state") is JsonObject s && _spWrites?.IsBusy != true && (_spWrites?.Revision ?? 0) == rev && _spDrag == null)
            {
                _spState = (JsonObject)s.DeepClone();
                SpPowerSample();
                _spDraft = s["power"]?["settings"]?.DeepClone() as JsonObject;
            }
            if (first || sp.Polls % 3 == 0)
            {
                try
                {
                    foreach (var r in await Radio.GetRadiosAsync())
                    {
                        if (r.Kind == RadioKind.WiFi) _spWifi = r.State == RadioState.On;
                        if (r.Kind == RadioKind.Bluetooth) _spBt = r.State == RadioState.On;
                    }
                }
                catch (Exception ex) { Log.Warn($"side panel radios: {ex.Message}"); }
            }
            if (first)
            {
                try
                {
                    if (await _agent.Call("get_display_state") is JsonObject d)
                    {
                        // 最多 8 档（从大到小），当前那档一定在里面：选项卡片向上展开时不顶出面板
                        var all = (d["resolutions"] as JsonArray)?.OfType<JsonArray>().Where(a => a.Count == 2).Select(a => (W: Int(a[0]), H: Int(a[1]))).Where(r => r.W > 0 && r.H > 0).Distinct().OrderByDescending(r => r.W * r.H).ToList() ?? new();
                        if (d["resolution"] is JsonArray cur0 && cur0.Count == 2) _spRes = (Int(cur0[0]), Int(cur0[1]));
                        var keep = all.Take(8).ToList();
                        if (_spRes.W > 0 && !keep.Contains(_spRes)) { if (keep.Count == 8) keep.RemoveAt(7); keep.Add(_spRes); }
                        _spResList = keep.OrderByDescending(r => r.W * r.H).ToArray();
                        if (d["resolution"] is JsonArray cur && cur.Count == 2) _spRes = (Int(cur[0]), Int(cur[1]));
                    }
                }
                catch (Exception ex) { Log.Warn($"side panel display: {ex.Message}"); }
                try { if (await _agent.Call("get_gamepad_state") is JsonObject g) _spMouse = (Str(g["chosen"]) ?? Str(g["mode"])) == "desktop"; }
                catch (Exception ex) { Log.Warn($"side panel gamepad: {ex.Message}"); }
            }
            // 正在运行的游戏：读它的功耗配置（功耗行改的是它）
            var game = _game?.Item;
            if (game == null && Str(_spState?["system"]?["game"]?["title"]) is { } title)
                game = _lib.Games.FirstOrDefault(i => string.Equals(i.Title, title, StringComparison.OrdinalIgnoreCase));
            if (game?.Id != _spGame?.Id || (game != null && (first || _spGs == null)))
            {
                _spGame = game;
                _spGs = null;
                if (game != null)
                    try { _spGs = await _agent.CallLong("game_settings_get", 30, new JsonObject { ["id"] = game.Id, ["platform"] = game.Platform, ["title"] = game.Title }) as JsonObject; }
                    catch (Exception ex) { Log.Warn($"side panel game power: {ex.Message}"); }
            }
        }
        catch (Exception ex) { Log.Warn($"side panel state: {ex.Message}"); }
        finally { _spReading = false; }
        sp.Polls++;
        if (_sp != sp || _spWrites?.IsBusy == true || _spDrag != null) return;
        SpApplyState(sp, first);
    }

    /// <summary>后台读回来的状态画上去：变了的才动（开关淡入淡出、滑钮弹过去、功耗数字滚动）。</summary>
    private void SpApplyState(SpState sp, bool first)
    {
        bool muted = Bool(_spState?["system"]?["muted"]);
        if (first || muted != sp.StaticMuted) { sp.StaticMuted = muted; SpPaintStatic(sp); }
        if (first || _spMouse != sp.PadMouse) { sp.PadMouse = _spMouse; SpPaintTile(sp, Array.FindIndex(SpTiles, e => e.Id == "pad")); }
        if (first || SpOsdLevel() != sp.OsdLevel) { sp.OsdLevel = SpOsdLevel(); SpPaintTile(sp, Array.FindIndex(SpTiles, e => e.Id == "osd")); }
        SpApplyTiles(sp, animate: !first);
        SpApplySliders(sp, animate: !first);
        int tdp = SpTdpNow();
        if (tdp != _spTdp)
        {
            int dir = Math.Sign(tdp - _spTdp);
            _spTdp = tdp;
            SpSpring(sp.P, "pw", tdp, 500, 0.8f);
            SpRollTo(sp, tdp, first ? 0 : dir);
        }
        if (sp.Drop_ < 0) for (int i = 0; i < 3; i++) SpSetPickVal(sp, i, 0);
        if (sp.SubPage is "wifi" or "bt" && sp.SubRows.Count > 0 && sp.SubRows[0].On != (sp.SubPage == "wifi" ? _spWifi == true : _spBt == true)) { SpBuildSub(sp); SpPaintSub(sp); }
        // 平均功耗（整数）：变了才重画
        string sub = SpPwSub();
        if (sub != sp.PwSubDrawn) { sp.PwSubDrawn = sub; SpPaintPwText(sp); }
    }

    // ---------------- 触控 / 鼠标 ----------------

    private (uint Id, string What, double X0, double Y0)? _spTouch;
    private string? _spDrag;

    /// <summary>按下：面板关着时点右上胶囊 = 开；开着时点面板外 / 状态行 = 关，滑块和刻度条按住拖，其他按下去松手时算点。</summary>
    private bool SpPointerDown(PointerRoutedEventArgs e, Microsoft.UI.Input.PointerPoint pt)
    {
        if (!CsActive || _cs?.Page is not { Style: HomeStyle.Row } page || _csInsert != null || _rm != null || _rs != null || _rq != null) return false;
        var (x, y) = CsLocal(pt.Position.X, pt.Position.Y);
        if (_spEdit != null)
        {
            // 输入卡开着：左上 ✕ 取消、右上 ▶✓ 连接，别处不响应（输入框自己接触摸）
            if (y >= 40 && y <= 134 && x >= 50 && x <= 200) WithCue(Sfx.Back, SpEditCancel);
            else if (y >= 40 && y <= 134 && x >= 1720 && x <= 1870) WithCue(Sfx.None, SpEditCommit);
            e.Handled = true;
            return true;
        }
        if (_sp is not { Open: true } sp)
        {
            if (x < SpPillLeft() || x > SpR || y < SpT || y > SpT + SpH0) return false;
            _spTouch = (pt.PointerId, "open", x, y);
        }
        else if (x < SpL1 || x > SpR || y < SpT || y > SpT + SpH1 || y < SpT + SpH0) { WithCue(Sfx.MenuOut, () => SpClose()); _spTouch = (pt.PointerId, "eat", x, y); }
        else if (sp.Drop_ >= 0) _spTouch = (pt.PointerId, "drop", x, y);
        else if (sp.SubPage == null && x >= SpTrackX0 - 24 && x <= SpTrackX1 + 24 && (y >= SpBriY && y <= SpBriY + SpSlH || y >= SpVolY && y <= SpVolY + SpSlH))
        {
            int k = y < SpVolY ? 0 : 1;
            _spDrag = k == 0 ? "s:bri" : "s:vol";
            _spTouch = (pt.PointerId, _spDrag, x, y);
            if (sp.Focus != _spDrag) SpFocusTo(sp, _spDrag, move: true);
            if (!Reduced) sp.Knob[k].StartAnimation("Scale", RwSpring(new Vector3(1.18f, 1.18f, 1), 900));   // 12-11：按住滑钮轻轻放大
            SpDragTo(sp, x);
        }
        else if (sp.SubPage == null && x >= SpMeterX - 16 && x <= SpMeterX + 30 * SpMeterPitch + 22 && y >= SpMeterBase - 48 && y <= SpMeterBase + 12)
        {
            _spDrag = "m:pw";
            _spTouch = (pt.PointerId, _spDrag, x, y);
            if (sp.Focus != _spDrag) SpFocusTo(sp, _spDrag, move: true);
            SpDragTo(sp, x);
        }
        else _spTouch = (pt.PointerId, "tap", x, y);
        _rootEl.CapturePointer(e.Pointer);
        e.Handled = true;
        return true;
    }

    private void SpDragTo(SpState sp, double x)
    {
        if (_spDrag == "m:pw")
        {
            int v = SpWMin + (int)Math.Round(Math.Clamp((x - SpMeterX - 3) / (30 * SpMeterPitch), 0, 1) * (SpWMax - SpWMin));
            if (v != _spTdp) WithCue(Sfx.None, () => SpSetTdp(sp, v));
            return;
        }
        int k = _spDrag == "s:bri" ? 0 : 1;
        int lv = (int)Math.Round(Math.Clamp((x - SpTrackX0) / SpTrackW, 0, 1) * 100);
        if (lv != SpLevel(k) || (k == 1 && Bool(_spState?["system"]?["muted"]))) SpSetLevel(sp, k, lv);
    }

    private bool SpPointerMove(PointerRoutedEventArgs e)
    {
        if (_spTouch is not { } t || e.Pointer.PointerId != t.Id) return false;
        e.Handled = true;
        if (_spDrag != null && _sp is { Open: true } sp)
        {
            var pt = e.GetCurrentPoint(_rootEl).Position;
            var (x, _) = CsLocal(pt.X, pt.Y);
            SpDragTo(sp, x);
        }
        return true;
    }

    private bool SpPointerUp(PointerRoutedEventArgs e, bool canceled = false)
    {
        if (_spTouch is not { } t || e.Pointer.PointerId != t.Id) return false;
        _spTouch = null;
        if (_spDrag is "s:bri" or "s:vol" && _sp is { } spk) spk.Knob[_spDrag == "s:bri" ? 0 : 1].StartAnimation("Scale", RwSpring(Vector3.One, 900));
        _spDrag = null;
        _rootEl.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
        if (canceled) return true;
        var pt = e.GetCurrentPoint(_rootEl).Position;
        var (x, y) = CsLocal(pt.X, pt.Y);
        bool tap = Math.Abs(x - t.X0) + Math.Abs(y - t.Y0) < 24;
        if (!tap) return true;
        if (t.What == "open") { if (_cs?.Page is { Style: HomeStyle.Row } p) WithCue(Sfx.MenuIn, () => SpOpen(p)); return true; }
        if (_sp is not { Open: true } sp) return true;
        if (t.What == "drop")
        {
            float y0 = SpDropY(sp);
            int n = SpPick(sp.Drop_).Options.Length, k = (int)Math.Floor((y - y0) / SpOptH);
            if (x >= SpPickX && x <= SpPickX + SpPickW && k >= 0 && k < n) { sp.DropSel = k; WithCue(Sfx.Positive, SpActivate); }
            else WithCue(Sfx.Back, () => SpDropClose(sp, animate: true));
            return true;
        }
        if (t.What != "tap") return true;
        var hit = SpItems(sp).FirstOrDefault(i => x >= i.X && x <= i.X + i.W && y >= i.Y && y <= i.Y + i.H);
        if (hit.Id == null) return true;
        WithCue(Sfx.Nav, () =>
        {
            if (sp.Focus != hit.Id) SpFocusTo(sp, hit.Id, move: true);
            if (hit.Id == "m:pw") return;
            if (hit.Id == "s:vol" && x < SpTrackX0 - 24) { SpToggleMute(sp); return; }
            if (hit.Id.StartsWith("s:")) return;
            SpActivate();
        });
        return true;
    }
}
