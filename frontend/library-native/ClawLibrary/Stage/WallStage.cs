// 舞台：游戏库窗口里的全部界面都画在合成视觉层上（Cocoon 一套界面：单行首页 / Steam / 本地网格、左右侧栏、各设置页）。
// 这里放公用的部分：视口尺寸、游戏库数据、输入分发（手柄 / 键盘 / 鼠标 / 触屏）、计时器、提示。
// 输入的顺序：首次启动引导 → 启动画面 → 控制中心（设置类页面）→ 游戏库页面（WallStage.Cases*.cs）。
using System.Numerics;
using System.Runtime.InteropServices;
using ClawLibrary.Data;
using ClawLibrary.Engine;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI;
using DispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;
using DispatcherQueuePriority = Microsoft.UI.Dispatching.DispatcherQueuePriority;

namespace ClawLibrary.Stage;

public sealed partial class WallStage : IDisposable
{
    private sealed class Tween
    {
        public double From, To, Ms; public long Start; public Bezier Ease;
        public double At(long now) => From + (To - From) * Ease.Ease(Math.Min(1, (now - Start) / Ms));
        public bool Done(long now) => now - Start >= Ms;
    }

    public readonly Gfx G;
    public readonly ImageCache Images = new();
    public readonly Chrome Chrome;
    public long NowMs => Log.Clock.ElapsedMilliseconds;

    private readonly RootElement _rootEl;
    private readonly Window _window;
    private readonly nint _windowHandle;
    private readonly DispatcherQueue _dq;
    private Library _lib = new();
    /// <summary>游戏库页面那一层；控制中心（设置类页面）和提示在它上面的 _top 里。</summary>
    private readonly ContainerVisual _root;
    private SpriteVisual _hud = null!;

    public View View;
    private bool _reducedLocal;
    private readonly Windows.UI.ViewManagement.UISettings _ui = new();
    private bool _hudOn;
    private bool _loopOn;
    private long _lastFrame;
    private Input.GamepadPoller? _pad;
    public bool FirstFrameLogged;

    public bool Reduced => _reducedLocal || !_ui.AnimationsEnabled;

    public WallStage(RootElement rootEl, Window window)
    {
        _rootEl = rootEl;
        _window = window;
        _windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(window);
        _dq = DispatcherQueue.GetForCurrentThread();
        var host = ElementCompositionPreview.GetElementVisual(rootEl.Surface);
        G = new Gfx(host.Compositor);
        Chrome = new Chrome(G);
        _top = G.C.CreateContainerVisual();
        _top.RelativeSizeAdjustment = Vector2.One;
        _root = G.C.CreateContainerVisual();
        _root.RelativeSizeAdjustment = Vector2.One;
        _top.Children.InsertAtTop(_root);
        ElementCompositionPreview.SetElementChildVisual(rootEl.Surface, _top);
        G.DeviceReplaced += () => _dq.TryEnqueue(() => { RefreshScreensaverClock(force: true); CsRebuild(); });
    }

    public LibraryItem? Lookup(string id) => _lib.ById.TryGetValue(id, out var it) ? it : null;

    // ---------------- 启动 ----------------

    public void Start()
    {
        var t0 = NowMs;
        Measure();
        ApplyUiPrefsBeforeLoad();
        RwVideoPrewarm();   // 12-18：上次的视频壁纸先开始解码，和游戏库加载并行（首页建好时第一帧已经在了）
        LoadLibrary();
        ApplyTabPrefs();
        if (Program.Args.FirstOrDefault(a => a.StartsWith("--export-web=")) is { } exp)
        {
            WebExport.Write(_lib, exp["--export-web=".Length..]);
            Application.Current.Exit();
            return;
        }
        InitServices();
        _hud = G.Sprite(G.C.CreateSurfaceBrush(), relative: false);
        _hud.IsVisible = false;
        _top.Children.InsertAtTop(_hud);
        Log.Info($"library: {_lib.Games.Count} games, view {View.Width}x{View.Height} dpi {Chrome.Dpi} ({NowMs - t0}ms)");
        CsStart();
        Log.Info($"library built ({NowMs - t0}ms in stage, {App.SinceProcessStartMs():F0}ms since process start)");

        if (ShouldShowOobe()) OpenOobe();
        PrepareStartupShield();
        // 第一帧真正画出来的时刻
        EventHandler<object>? first = null;
        first = (_, _) =>
        {
            CompositionTarget.Rendering -= first;
            FirstFrameLogged = true; PlayStartupSound();
            BeginStartupReadiness();
            After(1500, () => { try { PrewarmControlCenter(); } catch (Exception ex) { Log.Error("prewarm", ex); } });
            Log.Info($"first frame: {App.SinceProcessStartMs():F0}ms since process start");
        };
        CompositionTarget.Rendering += first;
        Images.AllLoaded += () => Log.Info($"visible covers decoded: {App.SinceProcessStartMs():F0}ms since process start (cache {Images.Count})");

        HookInput();
        _pad = new Input.GamepadPoller(_dq, this, () => IsForeground());
        _pad.Start();
        StartServiceTimers();
        StartScreensaverTimer();
        StartHomeAudio();
        _rootEl.Focus(FocusState.Programmatic);
        _rootEl.XamlRoot.Changed += (_, _) => { try { OnResize(); } catch (Exception ex) { Log.Error("resize", ex); } };
        _ = BuildMissingArtAsync();
        _ = CountShotsAsync();
        if (_prefs.SourceXbox) After(500, () => _ = RefreshPlatformLibrary("xbox", quiet: true));
        if (Program.Args.Contains("--hud")) ToggleHud();
        if (Program.Args.FirstOrDefault(a => a.StartsWith("--state=")) is { } state) _ = Bench.StateAsync(this, state[8..]);
        if (Program.Args.Contains("--resume=updates")) _ = ResumeUpdatesAsync();
    }

    private void Measure()
    {
        var xr = _rootEl.XamlRoot;
        double w = Math.Max(1, xr.Size.Width), h = Math.Max(1, xr.Size.Height);
        View = new View(w, h, View.ScaleFor(w), w / 2);
        Chrome.Dpi = (float)xr.RasterizationScale;
        G.RasterScale = (float)(View.Scale * xr.RasterizationScale);
    }

    private void OnResize()
    {
        var old = View;
        float oldRs = G.RasterScale;
        Measure();
        if (old.Width == View.Width && old.Height == View.Height && Math.Abs(oldRs - G.RasterScale) < 1e-4) return;
        Log.Info($"resize {View.Width}x{View.Height}");
        // 12-15 巡检：在显示页改分辨率 / 缩放，窗口一变控制中心就被关掉、人被踢回游戏库；从侧栏进的页面关完再原样开回来
        string? reopen = _ccOpen ? _lsFrom : null;
        int reFocus = reopen == "disp" ? _dsFocus : -1;
        if (_ccOpen) CloseControlCenter();
        if (reopen != null) After(Reduced ? 1 : 420, () => { if (!_ccOpen) LsReopenPage(reopen, reFocus); });
        ObResize();
        RefreshScreensaverClock(force: true);
        CsResize();
    }

    private bool IsForeground()
    {
        return (_window as MainWindow)?.AcceptsGamepad != false && !ToolboxWindow.IsIconic(_windowHandle) && (GetForegroundWindow() == _windowHandle);
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();

    // ---------------- 数据 ----------------

    private string ArtRoot => Path.Combine(App.CacheDir, "art");

    private void LoadLibrary()
    {
        var steam = Steam.Root();
        var user = steam != null ? _connections.Steam is { } account ? Steam.UserDirForAccount(steam, account.Id) : Steam.UserDir(steam) : null;
        var stats = Steam.ReadPlayStats(user);
        Log.Info($"steam root={steam ?? "-"} user={user ?? "-"} stats={stats.Count}");
        var seed = Path.Combine(AppContext.BaseDirectory, "Assets", "library.json");
        var collections = Steam.ReadCollections(user);
        var owned = steam != null ? Steam.ReadOwnedApps(steam) : null;
        var installed = steam != null ? Steam.ReadInstalled(steam) : null;
        Log.Info($"steam owned apps={owned?.Count ?? 0} installed={installed?.Count ?? 0}");
        // 设置页手动加的游戏文件夹：已经是 Steam 非 Steam 快捷方式的不重复加
        var shortcuts = Steam.ShortcutPaths(user);
        // 本地游戏不在文件夹扫描里重复出现；封面缓存按原图版本定位，启动和库内刷新共用。
        var local = LocalGames.Read();
        shortcuts.AddRange(local.Select(l => l.Exe));
        _localArtDirs = local.ToDictionary(g => g.Id, LocalArtDirectory);
        var played = FolderGames.ReadPlayed();
        Library.FolderGames = _prefs.Folders.SelectMany(f => FolderGames.Scan(f, shortcuts))
            .Select(g => (g.Title, g.Exe, played.TryGetValue(FolderGames.IdOf(g.Exe), out var t) ? (long?)t : null)).ToList();
        // 首帧之后后台扫描 Xbox，不在启动时等待包枚举。
        Library.XboxLibrary = new();
        if (Library.FolderGames.Count > 0) Log.Info($"folder games: {Library.FolderGames.Count}");
        _lib = Library.Load(seed, stats, id => ArtKitBuilder.TryLoad(ArtDirectory(id)), collections, owned, installed, Steam.ShortcutTargets(user), local);
        _steamRoot = steam; _steamUser = user;
        LoadSteamCloudCache();
        WatchSteamInstalls();
        RestoreGameSession();
        if (_lib.Games.Count == 0)
        {
            Log.Warn("library empty");
            // 保留完整来源，安装范围切回「所有」时可以立即恢复被筛掉的游戏。
        }
    }

    private string? _steamRoot, _steamUser;

    /// <summary>缺封面套件的游戏：后台从 Steam 原图生成，生成一张就把墙上用到它的卡重画。</summary>
    private async Task BuildMissingArtBatchAsync()
    {
        if (_steamRoot == null) return;
        // 按墙上的顺序（最近玩过的在前）生成，先看得到的先有图
        var order = _lib.HomeTabs.FirstOrDefault(t => t.Id == "all")?.Items() ?? _lib.Games;
        var missing = order.Where(g => g.Kind == ItemKind.Game && g.Art == null && g.Platform != "folder" && g.Platform != "xbox").ToList();
        if (missing.Count == 0) return;
        Log.Info($"art kits missing: {missing.Count}; building");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        foreach (var g in missing)
        {
            try
            {
                var (portrait, hero) = Steam.ArtSources(_steamRoot, _steamUser, g.Id);
                string dir = ArtDirectory(g.Id);
                var kit = await Task.Run(() => ArtKitBuilder.BuildAsync(dir, portrait, hero, g.SeedFx, g.SeedColor));
                if (kit == null) { Log.Warn($"no art for {g.Id} {g.Title}"); continue; }
                g.OwnArt = kit;
                RefreshItem(g.Id);
            }
            catch (Exception ex) { Log.Error($"art kit {g.Id}", ex); }
        }
        Log.Info($"art kits built in {sw.ElapsedMilliseconds}ms");
    }

    private void RefreshItem(string id) => CsRefreshItem(id);

    // ---------------- 墙以外的视觉 ----------------

    // ---------------- 输入分发 ----------------

    public void Move(Direction dir) => WithCue(Sfx.Nav, () =>
    {
        if (ConsumeScreensaverWake()) return;
        MarkInput();
        NavHaptic(dir switch { Direction.Up => "moveUp", Direction.Down => "moveDown", Direction.Left => "moveLeft", _ => "moveRight" });
        if (_ob != null) { ObMove(dir); return; }
        if (LaunchMotionIntercept(false, dir)) { if (_lm?.Mode != LmMode.Playing) Cue(Sfx.None); return; }
        if (_rq is { OverCc: true }) { RqMove(dir); return; }
        if (_ccOpen && _rsOverCc && _rs != null) { RsMove(dir); return; }
        if (_ccOpen) { CcMove(dir); return; }
        if (CsActive) { CsMove(dir); return; }
        Cue(Sfx.None);
    });

    /// <summary>A：交给当前页面（游戏库里 = 选中 / 启动）。</summary>
    public void Activate() => WithCue(Sfx.Activate, () =>
    {
        // 屏保里按 A：回到首页并选中屏幕上那款（只唤醒，不启动）
        if (_screensaverActive && CcSaverWakeWithGame()) return;
        if (ConsumeScreensaverWake()) return;
        MarkInput();
        NavHaptic("confirm");
        if (_ob != null) { ObActivate(); return; }
        if (LaunchMotionIntercept(false, activate: true)) { if (_lm?.Mode != LmMode.Playing) Cue(Sfx.None); return; }
        if (RqOverCcInput("a")) return;
        if (_ccOpen && _rsOverCc && _rs != null) { RsActivate(); return; }
        if (_ccOpen) { CcActivate(); return; }
        if (CsActive) { CsActivate(); return; }
        Cue(Sfx.None);
    });

    /// <summary>B：页面退一层；游戏库首页上（有游戏在跑时）回到游戏。</summary>
    public void Back() => WithCue(Sfx.Back, () =>
    {
        if (ConsumeScreensaverWake()) return;
        MarkInput();
        NavHaptic("back");
        if (_ob != null) { ObBack(); return; }
        if (LaunchMotionIntercept(true)) return;
        if (RqOverCcInput("b")) return;
        if (_ccOpen && _rsOverCc && _rs != null) { RsBack(); return; }
        if (_ccOpen) { if (!CcBack()) CloseControlCenter(); return; }
        if (CsActive && CsBack()) return;
        if (_npBar != null && _game is { } now) { ResumeGame(now); return; }
        Cue(Sfx.Bump);
    });

    /// <summary>LB / RB：页面里换页签；游戏库首页上 RB 开右侧栏。</summary>
    public void SwitchTab(int delta) => WithCue(Sfx.Tab, () =>
    {
        if (_ob != null || LaunchMotionIntercept(false)) { Cue(Sfx.None); return; }
        if (ConsumeScreensaverWake()) return;
        MarkInput();
        if (RqOverCcInput("tab")) return;
        if (_ccOpen && _rsOverCc && _rs != null) { RsTab(delta); return; }
        if (_ccOpen && CtpSwitchTab(delta)) return;
        if (_ccOpen && _agOpen) { AgSwitchTab(delta); return; }   // 添加游戏页换图种
        if (_ccOpen && _gpOpen) { GpSwitchTab(delta); return; }   // 手柄页「选择指令」里 LB / RB 换页签
        if (_ccOpen && _stOpen && GsOverlayTab(delta)) return;     // 游戏设置：按键选择换页签 / 封面换图种
        if (_ccOpen && _shOpen) { ShSwitchTab(delta); return; }   // 相册换游戏
        if (CsActive) { CsSwitchTab(delta); return; }
        Cue(Sfx.Bump);
    });

    private void LaunchOrInstall(LibraryItem item)
    {
        // 12-16：没装的 Steam 游戏开我们自己的安装页，不交出前台、不算启动
        if (item.Platform == "steam" && !item.Installed && item.ExePath == null && item.XboxAumid == null) { DiOpen(item); return; }
        if (JustAbortedLaunch(item)) { Log.Info($"launch {item.Id} ignored: just cancelled"); return; }
        if (InterceptLaunchWhilePlaying(item)) return;
        (_window as MainWindow)?.HandOffForeground();
        if (item.XboxAumid is string aumid) { _ = LaunchXboxGame(item, aumid); return; }
        if (item.ExePath is string exe)
        {
            string dir = string.IsNullOrEmpty(item.ExeStartDir) ? Path.GetDirectoryName(exe) ?? "" : item.ExeStartDir;
            if (StartViaGameSession(item, exe, dir, item.ExeArgs ?? "")) { FolderGames.MarkPlayed(item.Id); AfterGameLaunch(item); }
            else
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true, Arguments = item.ExeArgs ?? "", WorkingDirectory = dir });
                    FolderGames.MarkPlayed(item.Id);
                    AfterGameLaunch(item);
                }
                catch (Exception ex) { Cue(Sfx.Error); Toast($"「{item.Title}」没能启动：{ex.Message}"); }
            Log.Info($"launch folder game {item.Id} {exe}");
            return;
        }
        if (!uint.TryParse(item.Id, out var appid)) { Toast($"「{item.Title}」没有可用的启动方式"); return; }
        if (item.Platform != "steam")
        {
            // 本地游戏（Steam 里的非 Steam 快捷方式）：照快捷方式里的程序和参数，经 ClawGameSession 直接启动，运行状态才可靠
            if (Steam.ShortcutLaunch(_steamUser, item.Id) is { } sc && StartViaGameSession(item, sc.Exe, sc.StartDir, sc.Options))
                AfterGameLaunch(item);
            else
            {
                ulong gameId = ((ulong)appid << 32) | 0x02000000UL;
                SystemInfo.Open($"steam://rungameid/{gameId}");
                AfterGameLaunch(item);
            }
        }
        else if (item.Installed)
        {
            SystemInfo.Open($"steam://rungameid/{appid}");
            BeginLaunchSession(item, SessionSource.Steam);
            AfterGameLaunch(item);
        }
        else
        {
            // 12-16：不再跳 Steam 的安装窗口，开我们自己的安装页（选盘 → 交给 Steam 后台下载）
            DiOpen(item);
        }
        Log.Info($"launch {item.Id} {item.Platform} installed={item.Installed}");
    }

    private async Task LaunchXboxGame(LibraryItem item, string aumid)
    {
        try
        {
            await XboxGames.LaunchAsync(aumid);
            AfterGameLaunch(item);
        }
        catch (Exception ex) { SoundFx.Play(Sfx.Error); Toast($"「{item.Title}」没能启动：{ex.Message}"); }
    }


    // ---------------- 其他 ----------------

    public void Toast(string text)
    {
        _auditToasts?.Add(text);
        if (_cueDepth == 0) SoundFx.Play(Sfx.Toast);   // 输入引起的提示已经有那次输入的声音
        if (CpToast(text) || CgpToast(text) || CshToast(text)) { Log.Info($"toast (page): {text}"); return; }   // Cocoon 样式页面开着：页面里的小胶囊
        GlobalToast(text);   // 12-02 jinyu：旧的系统通知条（agent show_notice / ClawInput --notice）全部删掉，别处也是同一颗白胶囊
        Log.Info($"toast: {text}");
    }

    private static string NoticeKind(string text)
    {
        bool Has(params string[] words) => words.Any(text.Contains);
        if (Has("失败", "错误", "没能", "没有保存", "没有写进", "连不上", "无法", "不支持", "未连接")) return "error";
        if (Has("请先", "至少", "最多", "不能", "再按一次", "请稍", "需要", "未安装", "没有找到")) return "warning";
        if (Has("更新", "下载", "安装")) return "update";
        if (Has("账户", "连接 Steam", "连接 Xbox", "密钥", "API Key", "绑定", "登录")) return "account";
        if (Has("封面", "截图", "图片")) return "image";
        if (Has("音量", "声音", "麦克风", "静音")) return "sound";
        if (Has("游戏库", "识别", "文件夹", "集合", "列表")) return "library";
        if (Has("功耗", "电源", "充电", "电池", "休眠", "睡眠")) return "power";
        if (Has("桌面模式")) return "desktop";
        if (Has("手柄", "摇杆", "背键", "扳机", "映射", "震动")) return "gamepad";
        if (Has("游戏", "启动")) return "game";
        if (Has("设置", "恢复", "动态", "还原", "后台")) return "settings";
        if (Has("已", "完成", "成功")) return "success";
        return "info";
    }

    public void ToggleReducedMotion()
    {
        _reducedLocal = !_reducedLocal;
        _prefs = _prefs with { Reduced = _reducedLocal }; _prefs.Save();
        Toast(_reducedLocal ? "已降低动态效果" : "已恢复完整动效");
    }

    /// <summary>鼠标：点卡 = 聚焦并激活。</summary>

    /// <summary>鼠标 / 触屏点一下：交给当前页面。</summary>
    public void ClickAt(double sx, double sy)
    {
        if (ConsumeScreensaverWake()) return;
        MarkInput();
        if (_ob != null) { ObClick(sx, sy); return; }
        // 启动 / 正在游戏画面开着：点它自己的按钮，别的地方吞掉
        if (_curtain != null || (DateTime.Now - _launchAbortAt).TotalSeconds < 0.6) { LaunchCurtainClick(sx, sy); return; }
        if (_lm is { Leaving: false }) { LaunchMotionClick(sx, sy); return; }
        if (_ccOpen) { CcClick(sx, sy); return; }
        if (CsActive) CsClick(sx, sy);
    }

    /// <summary>拖动（屏幕 DIP）：交给游戏库页面。</summary>
    public void PanBy(double dx, double dy)
    {
        if (ConsumeScreensaverWake()) return;
        if (_ccOpen || !CsActive) return;
        MarkInput();
        CsDrag(dx, dy);
    }

    // ---------------- 帧时间读数 ----------------

    private readonly double[] _frames = new double[60];
    private int _frameCount, _frameIdx;
    private long _hudNext;
    private Dwm.Sample _dwmLast;

    private void EnsureLoop()
    {
        if (_loopOn) return;
        _loopOn = true;
        _lastFrame = 0;
        CompositionTarget.Rendering += OnRendering;
    }

    private void OnRendering(object? sender, object e)
    {
        long now = NowMs;
        double dt = _lastFrame == 0 ? 16 : Math.Min(50, now - _lastFrame);
        _lastFrame = now;
        if (_hudOn) { HudSample(dt); return; }
        CompositionTarget.Rendering -= OnRendering;
        _loopOn = false;
    }

    public void ToggleHud()
    {
        _hudOn = !_hudOn;
        _hud.IsVisible = _hudOn;
        _frameCount = 0;
        _dwmLast = Dwm.Read();
        if (_hudOn) EnsureLoop();
    }

    private void HudSample(double dt)
    {
        _frames[_frameIdx] = dt; _frameIdx = (_frameIdx + 1) % _frames.Length; _frameCount = Math.Min(_frameCount + 1, _frames.Length);
        long now = NowMs;
        if (now < _hudNext || _frameCount == 0) return;
        _hudNext = now + 500;
        double sum = 0, max = 0;
        for (int i = 0; i < _frameCount; i++) { sum += _frames[i]; max = Math.Max(max, _frames[i]); }
        double avg = sum / _frameCount;
        var d = Dwm.Read();
        var (fps, missed) = Dwm.Rate(_dwmLast, d);
        _dwmLast = d;
        var art = Chrome.Hud($"帧 {avg:F1} ms · 最长 {max:F1} ms · {Math.Round(1000 / avg)} fps · DWM {fps:F0} fps 掉帧 {missed} · 图 {Images.Count}");
        var brush = (CompositionSurfaceBrush)_hud.Brush;
        (brush.Surface as IDisposable)?.Dispose();
        brush.Surface = art.Surface;
        _hud.Size = art.Size;
        _hud.Offset = new Vector3(16, (float)View.Height - 14 - art.Size.Y, 0);
    }

    // ---------------- 输入：键盘、鼠标 ----------------

    private void HookInput()
    {
        _rootEl.KeyDown += (_, e) =>
        {
            try { OnKey(e); } catch (Exception ex) { Log.Error("key", ex); }
        };
        _rootEl.KeyUp += (_, e) => { if (_screensaverWakeKey == e.Key) { _screensaverWakeKey = null; e.Handled = true; } };
        _rootEl.PointerPressed += OnPointerPressed;
        _rootEl.PointerMoved += OnPointerMoved;
        _rootEl.PointerReleased += OnPointerReleased;
        _rootEl.PointerCanceled += OnPointerCanceled;
        _rootEl.PointerCaptureLost += OnPointerCanceled;
        _rootEl.PointerWheelChanged += (_, e) =>
        {
            if (ConsumeScreensaverWake()) { e.Handled = true; return; }
            MarkInput();
            var p = e.GetCurrentPoint(_rootEl).Properties;
            if (CgpActive)
            {
                if (!p.IsHorizontalMouseWheel) CgpWheel(p.MouseWheelDelta);
                e.Handled = true;
                return;
            }
            if (SettingsPageOpen && !_agOpen && !_shOpen && !GsArtMode)
            {
                if (!p.IsHorizontalMouseWheel) SettingsWheel(p.MouseWheelDelta);
                e.Handled = true;
                return;
            }
            if (_ccOpen)
            {
                CcWheel(p.MouseWheelDelta, p.IsHorizontalMouseWheel);
                e.Handled = true;
                return;
            }
            // 游戏库页面：滚轮一格 = 一步
            if (!p.IsHorizontalMouseWheel) Move(p.MouseWheelDelta > 0 ? Direction.Left : Direction.Right);
            e.Handled = true;
        };
    }

    private void OnKey(KeyRoutedEventArgs e)
    {
        if (_screensaverWakeKey != null) { e.Handled = true; return; }
        if (ConsumeScreensaverWake()) { _screensaverWakeKey = e.Key; e.Handled = true; return; }
        MarkInput();
        if (e.OriginalSource is Microsoft.UI.Xaml.Controls.TextBox) return;   // 搜索框里打字不当快捷键
        bool repeat = e.KeyStatus.RepeatCount > 1 || e.KeyStatus.WasKeyDown;
        switch (e.Key)
        {
            case VirtualKey.Up: Move(Direction.Up); break;
            case VirtualKey.Down: Move(Direction.Down); break;
            case VirtualKey.Left: Move(Direction.Left); break;
            case VirtualKey.Right: Move(Direction.Right); break;
            default:
                if (repeat) return;
                switch (e.Key)
                {
                    case VirtualKey.Enter: case VirtualKey.Space: Activate(); break;
                    case VirtualKey.Escape: case VirtualKey.Back: Back(); break;
                    case VirtualKey.M: case VirtualKey.Application: ToggleControlCenter(); break;
                    case VirtualKey.Y: PadY(); break;
                    case VirtualKey.Q: case VirtualKey.PageUp: SwitchTab(-1); break;
                    case VirtualKey.E: case VirtualKey.PageDown: SwitchTab(1); break;
                    case VirtualKey.F: ToggleHud(); break;
                    case VirtualKey.V: PadView(); break;
                    case VirtualKey.X: PadX(); break;
                    case VirtualKey.R: ToggleReducedMotion(); break;
                    case VirtualKey.T: PadRT(); break;
                    default: return;
                }
                break;
        }
        e.Handled = true;
    }

    private (double x, double y, ulong t, double vx, double vy, double moved, uint id)? _drag;
    /// <summary>这次拖动从哪按下的（滑动看总位移）。</summary>
    private (double x, double y) _dragFrom;
    /// <summary>手指从屏幕左边 64 DIP 以内往右划 = 返回（控制中心各页，和 B 一样）。贴着边框划会被 Windows 拿去开小组件，所以区域放宽一些。</summary>
    private (double x, double y, uint id)? _edge;
    private TouchSurface _edgeSurface;
    private const double EdgeBackPx = 64, EdgeBackMin = 80;

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(_rootEl);
        if (PointerEditor(e.OriginalSource)) return;
        if (_pagePointer.Active || _settingsGesture.Active || _edge != null) { e.Handled = true; return; }
        if ((!pt.IsInContact && !pt.Properties.IsLeftButtonPressed) || pt.Properties.IsRightButtonPressed || pt.Properties.IsMiddleButtonPressed) return;
        if (ConsumeScreensaverWake())
        {
            _screensaverWakePointers.Add(pt.PointerId);
            _rootEl.CapturePointer(e.Pointer);
            e.Handled = true;
            return;
        }
        MarkInput();
        if (_ob == null && (CtpPointerDown(e, pt) || CpPointerDown(e, pt) || CgpPointerDown(e, pt))) return;   // Cocoon 样式页面
        if (_ob == null && !_ccOpen && HdPointerDown(e, pt)) return;   // 单行首页负一屏
        if (_ob == null && !_ccOpen && LsPointerDown(e, pt)) return;   // 单行首页左侧栏
        if (_ob == null && !_ccOpen && SpPointerDown(e, pt)) return;   // 单行首页右侧栏
        if (_ob == null && _ccOpen && e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Touch && pt.Position.X <= EdgeBackPx)
        {
            MarkInput();
            _edge = (pt.Position.X, pt.Position.Y, pt.PointerId);
            _edgeSurface = PointerSurface;
            if (!_rootEl.CapturePointer(e.Pointer)) _edge = null;
            e.Handled = true;
            return;
        }
        // 添加游戏页叠在设置页上面：它的点按、拖动走下面通用那条（AgClick），不能让设置页的手势接走
        if (_ob == null && _lm is not { Leaving: false } && UseSettingsPointer(pt.Position.X, pt.Position.Y))
        {
            e.Handled = true;
            if ((!pt.IsInContact && !pt.Properties.IsLeftButtonPressed) || pt.Properties.IsRightButtonPressed || pt.Properties.IsMiddleButtonPressed) return;
            MarkInput();
            if (SettingsPointerBegin(pt.PointerId, pt.Position.X, pt.Position.Y))
            {
                if (!_rootEl.CapturePointer(e.Pointer)) { SettingsPointerCancel(pt.PointerId); return; }
                _rootEl.Focus(FocusState.Pointer);
            }
            return;
        }
        if (!_pagePointer.Begin(pt.PointerId, pt.Position.X, pt.Position.Y, PointerSurface)) return;
        _shFilterDragRemainder = 0;
        _drag = (pt.Position.X, pt.Position.Y, pt.Timestamp, 0, 0, 0, pt.PointerId);
        _dragFrom = (pt.Position.X, pt.Position.Y);
        CsDragEnd();
        if (!_rootEl.CapturePointer(e.Pointer)) { _pagePointer.Reset(); _drag = null; return; }
        _rootEl.Focus(FocusState.Pointer);
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var current = e.GetCurrentPoint(_rootEl);
        bool pointerMoved = _lastPointerPosition is not { } last ||
            (Math.Abs(current.Position.X - last.x) + Math.Abs(current.Position.Y - last.y) > 2);
        _lastPointerPosition = (current.Position.X, current.Position.Y);
        if (_screensaverWakePointers.Contains(current.PointerId)) { e.Handled = true; return; }
        if (pointerMoved)
        {
            if (ConsumeScreensaverWake())
            {
                if (current.IsInContact || current.Properties.IsLeftButtonPressed) _screensaverWakePointers.Add(current.PointerId);
                e.Handled = true; return;
            }
            MarkInput();
        }
        if (_ob != null) ObHover(current.Position.X, current.Position.Y);
        if (_lm is { Leaving: false }) LaunchMotionHover(current.Position.X, current.Position.Y);
        if (_edge?.id == e.Pointer.PointerId) { e.Handled = true; return; }
        if (CgpActive) CgpHover(current.Position.X, current.Position.Y);
        if (CtpPointerMove(e) || CpPointerMove(e) || CgpPointerMove(e)) return;
        if (HdPointerMove(e)) return;
        if (SpPointerMove(e)) return;
        if (_settingsGesture.Owns(e.Pointer.PointerId))
        {
            var point = e.GetCurrentPoint(_rootEl);
            SettingsPointerMove(point.PointerId, point.Position.X, point.Position.Y);
            e.Handled = true;
            return;
        }
        if (_drag is not { } d) return;
        var pt = e.GetCurrentPoint(_rootEl);
        if (pt.PointerId != d.id) return;
        var intent = _pagePointer.Move(pt.PointerId, pt.Position.X, pt.Position.Y, PointerSurface);
        if (intent is TouchResult.Canceled or TouchResult.None) { e.Handled = true; return; }
        double dx = pt.Position.X - d.x, dy = pt.Position.Y - d.y;
        double dt = Math.Max(1, (pt.Timestamp - d.t) / 1000.0);
        double moved = Math.Max(d.moved, Math.Max(Math.Abs(pt.Position.X - _dragFrom.x), Math.Abs(pt.Position.Y - _dragFrom.y)));
        _drag = (pt.Position.X, pt.Position.Y, pt.Timestamp, dx / dt * 1000, dy / dt * 1000, moved, d.id);
        if (intent != TouchResult.Tap)
        {
            if (_ob != null || _lm is { Leaving: false }) { }
            else if (_ccOpen) { if (intent == TouchResult.Vertical) CcDrag(dx, dy); }
            else PanBy(dx, dy);
        }
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_screensaverWakePointers.Remove(e.Pointer.PointerId))
        {
            _rootEl.ReleasePointerCapture(e.Pointer);
            e.Handled = true;
            return;
        }
        if (CtpPointerUp(e) || CpPointerUp(e) || CgpPointerUp(e)) return;
        if (HdPointerUp(e)) return;
        if (LsPointerUp(e)) return;
        if (SpPointerUp(e)) return;
        if (_edge is { } edge && edge.id == e.Pointer.PointerId)
        {
            var at = e.GetCurrentPoint(_rootEl).Position;
            _edge = null;
            _rootEl.ReleasePointerCapture(e.Pointer);
            e.Handled = true;
            if (PointerSurface != _edgeSurface) return;
            double ex = at.X - edge.x, ey = at.Y - edge.y;
            if (ex >= EdgeBackMin && Math.Abs(ey) < ex) Back();
            else if (Math.Abs(ex) + Math.Abs(ey) <= 8) ClickAt(at.X, at.Y);
            return;
        }
        if (_settingsGesture.Owns(e.Pointer.PointerId))
        {
            var point = e.GetCurrentPoint(_rootEl);
            SettingsPointerEnd(point.PointerId, point.Position.X, point.Position.Y);
            _rootEl.ReleasePointerCapture(e.Pointer);
            e.Handled = true;
            return;
        }
        if (_drag is not { } d) return;
        var pt = e.GetCurrentPoint(_rootEl);
        if (pt.PointerId != d.id) return;
        var result = _pagePointer.End(pt.PointerId, pt.Position.X, pt.Position.Y, PointerSurface);
        _drag = null;
        _rootEl.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
        if (result is TouchResult.None or TouchResult.Canceled) return;
        if (result == TouchResult.Tap) { ClickAt(pt.Position.X, pt.Position.Y); return; }
        if (_ob != null || _lm is { Leaving: false }) return;
        if (_ccOpen) { if (result == TouchResult.Horizontal) CcSwipe(pt.Position.X - _dragFrom.x, pt.Position.Y - _dragFrom.y); return; }
        CsDragEnd();
    }

    // ---------------- 计时 ----------------

    private void OnPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        _screensaverWakePointers.Remove(e.Pointer.PointerId);
        _pagePointer.Cancel(e.Pointer.PointerId);
        HdPointerUp(e, canceled: true);
        SpPointerUp(e, canceled: true);
        LsPointerUp(e, canceled: true);
        CtpPointerUp(e);
        CpPointerUp(e, canceled: true);
        CgpPointerUp(e, canceled: true);
        SettingsPointerCancel(e.Pointer.PointerId);
        if (_drag?.id == e.Pointer.PointerId) _drag = null;
        if (_edge?.id == e.Pointer.PointerId) _edge = null;
    }

    public DispatcherQueueTimer After(double ms, Action action)
    {
        var t = _dq.CreateTimer();
        t.Interval = TimeSpan.FromMilliseconds(Math.Max(1, ms));
        t.IsRepeating = false;
        // 计时器没人引用会被回收、到点也不响：响之前一直挂在这里
        _pendingTimers.Add(t);
        t.Tick += (s, _) =>
        {
            s.Stop();
            _pendingTimers.Remove(s);
            try { action(); } catch (Exception ex) { Log.Error("timer", ex); }
        };
        t.Start();
        return t;
    }

    private readonly HashSet<DispatcherQueueTimer> _pendingTimers = new();

    /// <summary>
    /// 下一帧画之前调一次，跟着屏幕刷新率走（12-22 jinyu：120 Hz 屏上动画要有 120 帧；计时器最细也就 16 ms 一次）。
    /// 每帧都要画的在回调里再排下一次；没人排就不占帧。
    /// </summary>
    private void NextFrame(Action action)
    {
        void Tick(object? s, object e)
        {
            CompositionTarget.Rendering -= Tick;
            if (_servicesDisposed) return;
            try { action(); } catch (Exception ex) { Log.Error("frame", ex); }
        }
        CompositionTarget.Rendering += Tick;
    }


    public void Dispose()
    {
        _pagePointer.Reset();
        DisposeStartupReadiness();
        DisposeShortcutMotion();
        _servicesDisposed = true;
        foreach (var w in _steamInstallWatch) w.Dispose();
        _connectCancel?.Cancel();
        _steamCloudLifetime.Cancel();
        StopScreensaver();
        foreach (var timer in new[] { _ccTimer, _stTimer, _perfTimer, _dsTimer, _syTimer, _gpLive, _serviceTimer }) timer?.Stop();
        _trayTimers.Clear();
        if (_loopOn) { CompositionTarget.Rendering -= OnRendering; _loopOn = false; }
        DisposeHomeAudio();
        _pad?.Dispose();
        _agent?.Dispose();
        _cpuFreq?.Dispose();
        foreach (var timer in _pendingTimers) timer.Stop();
        _pendingTimers.Clear();
    }

    internal Window HostWindow => _window;
}
