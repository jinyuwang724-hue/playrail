// 控制中心：从左侧栏（或负一屏、设置入口）进的全屏设置类页面（性能 / 手柄 / 显示与声音 / 系统 / 设置 / 相册 / 添加游戏）都挂在这一层上。
// 这一层在游戏库页面（_root）下面：开的时候游戏库淡出，关的时候淡回来。底是浅色渐变（WallStage.LightPages.cs），页面照 Cocoon 画。
// 输入先到这里，再按开着的页面分发。读数（功耗等）每秒刷新一次，只在这一层开着时走。
using System.Numerics;
using ClawLibrary.Data;
using ClawLibrary.Engine;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using Windows.UI;
using Colors = Microsoft.UI.Colors;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private bool _ccFadeClose;
    /// <summary>页面按 1280×800 设计、放大 1.5 倍到 1920×1200；_ccK = 设计 px → DIP。</summary>
    private const float CcBoost = 1.5f;
    private const double CcCloseMs = 280;
    private static readonly Bezier CcScrollEase = new(0.42f, 0f, 0.58f, 1f);
    private static readonly Bezier CcCloseEase = new(0.4f, 0f, 0.2f, 1f);
    private static readonly Bezier EaseOutCss = new(0f, 0f, 0.58f, 1f);
    private static readonly Color CcWhite = Gfx.Rgba(0xf4, 0xf4, 0xf5);
    /// <summary>页面字色：浅色页（_ccLight）是墨色。</summary>
    private Color CcText => _ccLight ? LtInk : CcWhite;

    private ContainerVisual _top = null!;
    private ContainerVisual? _cc;
    private SpriteVisual _ccDim = null!;
    private bool _ccOpen;
    private int _ccVersion;
    private float _ccK = 1;
    private DispatcherQueueTimer? _ccTimer;
    /// <summary>游戏库里最后选中的游戏（相册、添加游戏等按它预选）。</summary>
    private string? _ccGameId, _ccGameArt;
    private SystemInfo.NetState _ccNet;

    public bool ControlCenterOpen => _ccOpen;

    /// <summary>≡：页面开着 = 关掉；单行首页 = 游戏菜单。</summary>
    public void ToggleControlCenter() => WithCue(Sfx.None, () =>
    {
        if (ConsumeScreensaverWake()) return;
        if (_ob != null) return;
        MarkInput();
        if (_ccOpen) { CloseControlCenter(); return; }
        if (LsMenuKey()) return;
        Cue(Sfx.Bump);
    });

    /// <summary>启动后空闲时先把这一层建好（藏着），第一次进页面不卡。</summary>
    public void PrewarmControlCenter()
    {
        if (_ccOpen) return;
        EnsureControlCenterVisuals();
        CcMeasure();
    }

    // ---------------- 开 / 关 ----------------

    /// <param name="quiet">保留参数：现在一律是游戏库在 240 ms 里淡出、页面自己淡入。</param>
    private void OpenControlCenter(bool quiet = true)
    {
        ExitScreensaver();
        NowPlayingYield();
        Cue(Sfx.ModalShow);
        long t0 = NowMs;
        CgDismissOverlays();
        _ccLight = true;
        _ccOpen = true;
        ++_ccVersion;
        EnsureControlCenterVisuals();
        CcMeasure();
        _ = SyRefresh();   // 系统页的读数先在后台取好，进系统页时直接有内容
        _cc!.StopAnimation("Opacity");
        _cc.Opacity = 1;
        _cc.IsVisible = true;
        LtApplyBg();
        _ = PerfRefresh(true);
        _ccTimer ??= CcMakeTimer();
        _ccTimer.Start();
        double ms = Reduced ? 1 : 240;
        _root.StartAnimation("Opacity", G.Scalar(1, 0, ms, EaseOutCss));
        int v = _ccVersion;
        After(ms + 10, () => { if (v == _ccVersion && _ccOpen) { _root.IsVisible = false; _root.StopAnimation("Opacity"); _root.Opacity = 1; } });
        Log.Info($"control center open ({NowMs - t0}ms)");
    }

    /// <summary>B 退到底 / ≡：关掉页面，游戏库 0.28 s 淡回来。</summary>
    private void CloseControlCenter()
    {
        if (!_ccOpen || _cc == null) return;
        Cue(Sfx.MenuOut);
        ClosePerf(instant: true);
        CloseGamepad(instant: true);
        CloseDisplay(instant: true);
        CloseSystem(instant: true);
        CloseSettingsPage(instant: true);
        CloseShots(instant: true);
        _stFromLibrary = false;
        _lsFrom = null;
        _ccOpen = false;
        _ccFadeClose = false;
        int v = ++_ccVersion;
        _ccTimer?.Stop();
        _root.StopAnimation("Opacity");
        _root.IsVisible = true;
        double ms = Reduced ? 1 : CcCloseMs;
        _root.Opacity = 0;
        _root.StartAnimation("Opacity", G.Scalar(0, 1, ms, CcCloseEase));   // 不再写 Opacity：动画进行中写这个属性会把动画停掉
        After(ms + 10, () => { if (v == _ccVersion) HideControlCenter(); });
        Log.Info("control center close");
    }

    private void HideControlCenter()
    {
        if (_cc == null) return;
        _ccLight = false;
        LtApplyBg();
        CpReset();
        ClosePerf(instant: true);
        CloseGamepad(instant: true);
        CloseDisplay(instant: true);
        CloseSystem(instant: true);
        CloseSettingsPage(instant: true);
        CloseShots(instant: true);
        _cc.IsVisible = false;
        _top.Children.Remove(_cc); _top.Children.InsertBelow(_cc, _root);   // 放回游戏库下面（「窗口」页直接唤出时临时挪到了上面）
        _cc.StopAnimation("Opacity");
        _cc.Opacity = 1;
    }

    /// <summary>页面让位 / 回来时一起淡的部件：现在这一层没有自己的主页了，留空。</summary>
    private IEnumerable<Visual> CcPageParts() { yield break; }

    // ---------------- 输入 ----------------

    private void CcMove(Direction dir)
    {
        if (CtpMove(dir)) return;
        if (CpMove(dir) || CgpMove(dir)) return;   // Cocoon 样式页面
        if (_agOpen) { AgMove(dir); return; }
        if (_perfOpen) { PerfMove(dir); return; }
        if (_gpOpen) { GpMove(dir); return; }
        if (_dsOpen) { DsMove(dir); return; }
        if (_syOpen) { SyMove(dir); return; }
        if (_stOpen) { StMove(dir); return; }
        if (_shOpen) { ShMove(dir); return; }
        Cue(Sfx.Bump);
    }

    private void CcActivate()
    {
        if (CtpActivate()) return;
        if (CpActivate() || CgpActivate()) return;
        if (_agOpen) { AgActivate(); return; }
        if (_perfOpen) { PerfActivate(); return; }
        if (_gpOpen) { GpActivate(); return; }
        if (_dsOpen) { DsActivate(); return; }
        if (_syOpen) { SyActivate(); return; }
        if (_stOpen) { StActivate(); return; }
        if (_shOpen) { ShActivate(); return; }
        Cue(Sfx.None);
    }

    /// <summary>Y：各设置页保留自己的操作；游戏库里 = 焦点游戏的设置。</summary>
    public void PadY()
    {
        if (ConsumeScreensaverWake()) return;
        MarkInput();
        if (_ob != null) return;
        if (_ccOpen && _rsOverCc && _rs != null) { RsSave(); return; }
        if (_ccOpen && CtpPadY()) return;
        if (_ccOpen && _agOpen) { AgY(); return; }
        if (_ccOpen && _gpOpen) { GpPadButton(isY: true); return; }
        if (_ccOpen && _ak != null) { AkPad("Y"); return; }
        if (_ccOpen && _stOpen) { StResetFocused(); return; }
        if (_ccOpen && _shOpen) { ShY(); return; }
        if (_ccOpen && _dsOpen)
        {
            if ((!CpActive || _cpZone == 1) && _dsFocus >= 0 && _dsFocus < _dsRows.Count && _dsRows[_dsFocus].Reset != null)
                ResetSettingRow(_dsRows[_dsFocus]);
            return;
        }
        if (_ccOpen && (_perfOpen || _syOpen)) return;
        if (_ccOpen) return;
        if (CsActive) CsGameSettings();
    }

    /// <summary>View：相册里 = 按游戏筛选；单行首页 = 开 / 关左侧栏；其余开关帧时间读数。</summary>
    public void PadView()
    {
        if (ConsumeScreensaverWake()) return;
        MarkInput();
        if (_ob != null) return;
        if (_ccOpen && _shOpen) { ShToggleFilter(); return; }
        if (LsView()) return;   // 单行首页：View 开 / 关左侧栏（控制中心）
        ToggleHud();
    }

    /// <summary>X：页面各自的操作；单行首页上 = 退出正在跑的游戏 / 排序下拉。</summary>
    public void PadX()
    {
        if (ConsumeScreensaverWake()) return;
        MarkInput();
        if (_ob != null) return;
        if (_ccOpen && CtpPadX()) return;
        if (_ccOpen && _agOpen) { MarkInput(); AgX(); return; }
        if (_ccOpen && _gpOpen) { MarkInput(); GpPadButton(isY: false); return; }
        if (_ccOpen && _shOpen) { ShX(); return; }
        if ((SpOpenNow || LsOpenNow) && !_ccOpen) return;   // 单行首页侧栏开着
        if (!_ccOpen && CsActive && (_rq != null || RwQuitFocused())) return;   // 单行：焦点卡正在跑 → 退出游戏小窗
        if (!_ccOpen && CsActive && _rs == null && _rm == null && _cs?.Page is { Tab: 0 or 2 or 3 } gp && CgPadX(gp)) return;   // 单行主页 / Steam / 本地：X 展开或收起排序下拉
    }

    /// <summary>B：交给开着的页面（各自退一层）；没有页面接 = false，由调用方收起这一层。</summary>
    private bool CcBack()
    {
        if (CtpBack()) return true;
        if (CpBack() || CgpBack()) return true;
        if (_agOpen) { AgBack(); return true; }
        if (_perfOpen) { PerfBack(); return true; }
        if (_gpOpen) { GpBack(); return true; }
        if (_dsOpen) { DsBack(); return true; }
        if (_syOpen) { SyBack(); return true; }
        if (_stOpen) { StBack(); return true; }
        if (_shOpen) { ShBack(); return true; }
        return false;
    }

    /// <summary>点一下：交给开着的页面。</summary>
    private void CcClick(double sx, double sy)
    {
        if (_agOpen) { AgClick(sx, sy); return; }
        if (_shOpen) { ShClick(sx, sy); return; }
        if (_stOpen && GsOverlayClick(sx, sy)) return;
        if (_stOpen && StCategoryClick(sx, sy)) return;
        if (_dsOpen || _syOpen || _stOpen || _perfOpen || _gpOpen) SettingsClick(sx, sy);
    }

    // ---------------- 视觉 ----------------

    private void EnsureControlCenterVisuals()
    {
        if (_cc != null) return;
        _cc = G.Container();
        _cc.IsVisible = false;
        _top.Children.InsertBelow(_cc, _root);
        _ccDim = G.Sprite(G.Solid(Gfx.Rgba(0, 0, 0, 1)));
        _cc.Children.InsertAtTop(_ccDim);
    }

    private void CcMeasure()
    {
        float vw = (float)View.Width, vh = (float)View.Height;
        // 设计 px → DIP：1920×1200 物理像素下 1:1，再放大 1.5 倍
        _ccK = MathF.Min(vw * Chrome.Dpi / 1920f, vh * Chrome.Dpi / 1200f) / Chrome.Dpi * CcBoost;
    }

    private CompositionRoundedRectangleGeometry RoundRect(float w, float h, float r)
    {
        var g = G.C.CreateRoundedRectangleGeometry();
        g.Size = new Vector2(w, h);
        g.CornerRadius = new Vector2(r, r);
        return g;
    }

    private CompositionDrawingSurface CcDraw(float w, float h, float raster, Action<CanvasDrawingSession> paint)
    {
        var surface = G.Surface((int)Math.Ceiling(w * raster), (int)Math.Ceiling(h * raster));
        using var ds = CanvasComposition.CreateDrawingSession(surface);
        ds.Clear(Colors.Transparent);
        ds.Transform = Matrix3x2.CreateScale(raster);
        ds.TextAntialiasing = CanvasTextAntialiasing.Grayscale;
        paint(ds);
        return surface;
    }

    private static void CcSet(SpriteVisual v, ICompositionSurface s)
    {
        var brush = (CompositionSurfaceBrush)v.Brush;
        if (brush.Surface != s) (brush.Surface as IDisposable)?.Dispose();
        brush.Surface = s;
    }

    private ScalarKeyFrameAnimation ToScalar(float to, double ms, Bezier ease, double delay = 0)
    {
        var a = G.C.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(1, to, G.Ease(ease));
        a.Duration = Gfx.Ms(ms);
        if (delay > 0) a.DelayTime = Gfx.Ms(delay);
        return a;
    }

    private ScalarKeyFrameAnimation Keys(double ms, params (float at, float value, Bezier? ease)[] keys)
    {
        var a = G.C.CreateScalarKeyFrameAnimation();
        foreach (var (at, value, ease) in keys) a.InsertKeyFrame(Math.Clamp(at, 0f, 1f), value, ease is { } e ? G.Ease(e) : G.Linear);
        a.Duration = Gfx.Ms(ms);
        return a;
    }

    private ScalarKeyFrameAnimation Delayed(ScalarKeyFrameAnimation a, double delayMs)
    {
        a.DelayTime = Gfx.Ms(delayMs);
        a.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        return a;
    }

    private static float Lerp(float a, float b, double t) => (float)(a + (b - a) * t);

    // ---------------- 顶栏图标（Wi-Fi） ----------------

    private const float CcIconStroke = 1.35f;

    private static readonly CanvasStrokeStyle CcRound = new()
    {
        StartCap = CanvasCapStyle.Round, EndCap = CanvasCapStyle.Round, LineJoin = CanvasLineJoin.Round,
    };

    /// <summary>Wi-Fi：底部一个点 + 三道弧，信号几格就亮几道（暗的 25 %）；没连上 = 全暗加一道斜线；有线 = 一台显示器。</summary>
    private void CcIconNet(CanvasDrawingSession ds, Color c)
    {
        var dim = Gfx.WithAlpha(c, 0.25);
        if (!_ccNet.Wlan && _ccNet.Wired)
        {
            ds.DrawRoundedRectangle(2, 3.5f, 14, 9.5f, 1.8f, 1.8f, c, CcIconStroke);
            ds.DrawLine(9, 13, 9, 15.5f, c, CcIconStroke, CcRound);
            ds.DrawLine(5.5f, 15.5f, 12.5f, 15.5f, c, CcIconStroke, CcRound);
            return;
        }
        bool on = _ccNet.Wlan;
        int lit = !on ? 0 : _ccNet.Bars >= 4 ? 3 : _ccNet.Bars == 3 ? 2 : _ccNet.Bars == 2 ? 1 : 0;
        var center = new Vector2(9, 15);
        ds.FillCircle(center.X, center.Y - 0.3f, 1.5f, on ? c : dim);
        float[] radii = { 4.3f, 8f, 11.6f };
        for (int i = 0; i < 3; i++)
        {
            using var pb = new CanvasPathBuilder(ds);
            float a0 = -MathF.PI * 0.75f, sweep = MathF.PI * 0.5f, r = radii[i];
            pb.BeginFigure(center + new Vector2(MathF.Cos(a0), MathF.Sin(a0)) * r);
            pb.AddArc(center, r, r, a0, sweep);
            pb.EndFigure(CanvasFigureLoop.Open);
            using var g = CanvasGeometry.CreatePath(pb);
            ds.DrawGeometry(g, i < lit ? c : dim, CcIconStroke, CcRound);
        }
        if (!on) ds.DrawLine(3, 3, 15, 15, c, CcIconStroke, CcRound);
    }

    // ---------------- 读数 ----------------

    private DispatcherQueueTimer CcMakeTimer()
    {
        var t = _dq.CreateTimer();
        t.Interval = TimeSpan.FromSeconds(1);
        t.IsRepeating = true;
        t.Tick += (_, _) =>
        {
            try { if (_ccOpen && !_perfOpen) _ = PerfRefresh(true); }   // 开着就记功耗，进性能页时曲线已经有一段
            catch (Exception ex) { Log.Error("control center timer", ex); }
        };
        return t;
    }

    /// <summary>电源动作交给工具箱后台（带关机 / 重启动画）。</summary>
    private async Task CcRequestAnimatedPower(string action)
    {
        try { _agent ??= new(); await _agent.Call("power_action", System.Text.Json.Nodes.JsonValue.Create(action)); }
        catch (Exception ex) { Log.Error("animated power action", ex); Toast("电源操作未完成：" + ex.Message); }
    }
}
