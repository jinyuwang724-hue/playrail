// 启动看守：从游戏库启动一款游戏后盯着它的窗口，给启动画面报状态，并把前台交给游戏。
// 为什么要交前台：Steam / 启动器拉起的游戏不是前台进程开的，Windows 不让它自己抢前台，
// 游戏库还占着前台时游戏窗口就被压在后面。游戏库自己是前台，它把前台交出去是被允许的。
// 状态：Starting（按下）→ WindowShown（游戏窗口到了前台）/ Failed（90 秒没等到窗口）/ Cancelled（B、或又启动了别的）。
// 找窗口：Steam 游戏看安装目录里的进程，本地游戏看包装进程 / exe 所在目录；
// Xbox 和别的启动器：启动之后新起的、不是启动器 / 常用软件的进程拿到了前台，就算是游戏。
// 12-18：Steam 自己的「启动中…」进度窗不让它露出来——游戏库在加载画面期间置顶并把前台拿回来（手柄输入要前台）；
// Steam 别的窗（启动选项、云存档冲突、账号在别处登录…）要用户操作，一出现就让开。
// 取消（B / ✕）= 连游戏一起结束：后台的 launch_cancel_game 结束这次启动后才起来的、exe 在游戏目录里的进程，盯 30 秒。
using ClawLibrary.Data;

namespace ClawLibrary.Stage;

public enum LaunchState { Starting, WindowShown, Failed, Cancelled }

public sealed partial class WallStage
{
    private sealed class LaunchWatch
    {
        public required LibraryItem Item;
        public string? Folder;
        public DateTime Started;
        public long StartedFileTime;
        public required Microsoft.UI.Dispatching.DispatcherQueueTimer Timer;
        public bool Done;
        public int Handoffs;
        public DateTime? HelperGone;   // Steam 的弹窗（启动选项 / 账号在别处）关掉、前台回到游戏库的时刻
        public bool SawHelper;
        public bool Covering;          // 置顶盖住 Steam 的「启动中…」窗
        public int CoverTries;
        public HashSet<nint> SteamBefore = [];   // 启动前就开着的 Steam 窗（主窗口之类），不算弹窗
        public long StartedUnix;
        // 窗口出来后的「落定」阶段：加载画面先留在游戏后面，游戏稳稳占住前台 2.5 秒才悄悄撤掉；
        // 其间游戏换窗口（启动小窗 → 正式窗口、切全屏）前台掉回游戏库时，看到的还是加载画面，并把前台再交给新窗口。
        public bool Settling;
        public DateTime SettleStart;
        public DateTime? StableSince;
        public int Rehands;
    }

    private LaunchWatch? _launch;
    private const double LaunchWatchGiveUpSeconds = 90;

    /// <summary>启动画面订阅：每次启动先报 Starting，最后报一次结束状态（窗口 = 游戏窗口，没等到是 0）。</summary>
    internal event Action<LibraryItem, LaunchState, nint>? LaunchStateChanged;

    internal LibraryItem? LaunchingItem => _launch is { Done: false } w ? w.Item : null;

    private void WatchLaunch(LibraryItem item, string? folder)
    {
        if (_launch is { Done: false } old) FinishLaunch(old, LaunchState.Cancelled, 0, "replaced");
        var timer = _dq.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(300);
        var w = _launch = new LaunchWatch
        {
            Item = item, Folder = string.IsNullOrEmpty(folder) ? null : Path.TrimEndingDirectorySeparator(folder),
            Started = DateTime.Now, StartedFileTime = DateTime.Now.AddSeconds(-2).ToFileTime(), Timer = timer,
            StartedUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            SteamBefore = OpenWindows.List().Where(x => IsSteamName(x.Process)).Select(x => x.Hwnd).ToHashSet(),
        };
        timer.Tick += (_, _) => LaunchWatchTick(w);
        timer.Start();
        Log.Info($"launch watch {item.Id} folder={w.Folder ?? "-"}");
        ShowLaunchCurtain(item);
        LaunchStateChanged?.Invoke(item, LaunchState.Starting, 0);
    }

    private DateTime _launchAbortAt;
    private string? _launchAbortId;

    /// <summary>刚取消过这款（1.2 秒内）：再来的「启动」多半是取消那一下的连按 / 点穿，不当真。</summary>
    internal bool JustAbortedLaunch(LibraryItem item) => _launchAbortId == item.Id && (DateTime.Now - _launchAbortAt).TotalSeconds < 1.2;

    /// <summary>B / ✕：取消这次启动——收起加载画面、丢掉会话，并结束已经 / 将要起来的游戏进程。</summary>
    internal void AbortLaunch()
    {
        if (_launch is { Done: true, Settling: true } settled) { EndSettle(settled, animate: true); return; }   // 游戏窗口已经出来了：只收画面，不关游戏
        if (_launch is not { Done: false } w) return;
        _launchAbortAt = DateTime.Now; _launchAbortId = w.Item.Id;
        var item = w.Item;
        string? folder = w.Folder ?? (item.Platform == "steam" && _steamRoot != null ? Steam.InstallDirs(_steamRoot).GetValueOrDefault(item.Id) : null);
        Cue(Sfx.Back);
        FinishLaunch(w, LaunchState.Cancelled, 0, "cancelled");
        if (_game is { } g && g.Item.Id == item.Id)
        {
            Log.Info($"game session {g.Item.Id} dropped (launch cancelled)");
            _game = null; _gameTimer?.Stop(); ClearSteamEntry(g);
            RefreshRunningGameActions(g.Item.Id);
        }
        if (folder != null) _ = EndLaunchedGameAsync(item, folder, w.StartedUnix);
        else Log.Info($"launch cancel {item.Id}: no game folder (only the screen closes)");
    }

    /// <summary>取消后盯 30 秒：游戏目录里这次启动之后起来的进程一出现就结束；结束过一次后连续 4 次没有新的就停。</summary>
    private async Task EndLaunchedGameAsync(LibraryItem item, string folder, long since)
    {
        _agent ??= new AgentClient();
        var until = DateTime.Now.AddSeconds(30);
        int killed = 0, quiet = 0;
        while (DateTime.Now < until)
        {
            if (_launch is { Done: false } again && again.Item.Id == item.Id) return;   // 又启动了同一款
            try
            {
                var res = await _agent.Call("launch_cancel_game", System.Text.Json.Nodes.JsonValue.Create(folder), System.Text.Json.Nodes.JsonValue.Create(since));
                int n = res is System.Text.Json.Nodes.JsonArray a ? a.Count : 0;
                if (n > 0) { killed += n; quiet = 0; Log.Info($"launch cancel {item.Id}: ended {res!.ToJsonString()}"); }
                else if (killed > 0 && ++quiet >= 4) break;
            }
            catch (Exception ex) { Log.Warn($"launch cancel {item.Id}: {ex.Message}"); return; }
            await Task.Delay(600);
        }
        Log.Info($"launch cancel {item.Id}: done, ended {killed} process(es)");
    }

    private void LaunchWatchTick(LaunchWatch w)
    {
        if (_launch != w) { w.Timer.Stop(); return; }
        if (w.Done) { if (w.Settling) SettleTick(w); else w.Timer.Stop(); return; }
        nint hwnd = FindLaunchWindow(w);
        if ((DateTime.Now - w.Started).TotalSeconds > LaunchWatchGiveUpSeconds)
        {
            // 窗口出来了但前台一直在别处（用户切走了）：算启动成功，只是没替它拿前台
            FinishLaunch(w, hwnd != 0 ? LaunchState.WindowShown : LaunchState.Failed, hwnd, "timeout");
            return;
        }
        if (hwnd == 0) { WatchSteamDialog(w); return; }
        if (w.Covering) { w.Covering = false; (_window as MainWindow)?.CoverLaunch(false); }
        nint fg = LibraryWindow.Foreground;
        if (fg == hwnd || LibraryWindow.OwnsForeground(hwnd)) { FinishLaunch(w, LaunchState.WindowShown, hwnd, "game has foreground"); return; }
        GetWindowThreadProcessId(fg, out uint fgPid);
        // 前台在别人手里（Steam 的同步 / 账号对话框、用户切走了）：不抢，接着等它回到游戏库或游戏
        if (fg != 0 && fgPid != (uint)Environment.ProcessId) return;
        (_window as MainWindow)?.HandOffForeground();
        bool ok = LibraryWindow.BringForward(hwnd) || LibraryWindow.BringForward(hwnd, unlock: true);
        w.Handoffs++;
        Log.Info($"launch watch {w.Item.Id} hand foreground hwnd={hwnd} ok={ok} try={w.Handoffs}");
        if (ok) FinishLaunch(w, LaunchState.WindowShown, hwnd, "handed foreground");
    }

    /// <summary>
    /// Steam 弹了窗（启动选项、账号在别处登录）又被关掉，游戏却没在 Steam 里跑起来：多半是点了取消，
    /// 不再转 90 秒，收起启动画面。正常启动时 Steam 先记下游戏在跑、再关「正在启动」小窗，会话早已不是待定。
    /// </summary>
    private void WatchSteamDialog(LaunchWatch w)
    {
        var mw = _window as MainWindow;
        nint fg = LibraryWindow.Foreground;
        GetWindowThreadProcessId(fg, out uint pid);
        bool mine = pid == (uint)Environment.ProcessId;
        // Steam 新开的、要用户操作的窗（不管在不在前台）：让开，别盖住
        var asks = OpenWindows.List().Where(x => !w.SteamBefore.Contains(x.Hwnd) && IsSteamName(x.Process) && !SteamProgressTitle(x.Title)).ToList();
        if (asks.Count > 0)
        {
            if (w.Covering) { w.Covering = false; mw?.CoverLaunch(false); Log.Info($"launch watch {w.Item.Id} steam asks: {asks[0].Title}"); }
            w.SawHelper = true; w.HelperGone = null;
            return;
        }
        if (!mine && IsSteamProcess(pid) && SteamProgressTitle(OpenWindows.Title(fg)))
        {
            // 只是 Steam 的「启动中…」：盖在加载画面下面，前台拿回来
            if (!w.Covering) { w.Covering = true; mw?.CoverLaunch(true); Log.Info($"launch watch {w.Item.Id} cover steam progress"); }
            if (w.CoverTries < 10 && _windowHandle != 0) { w.CoverTries++; LibraryWindow.BringForward(_windowHandle, unlock: true); }
            return;
        }
        if (_game is not { Pending: true, Source: SessionSource.Steam } g || g.Item.Id != w.Item.Id) { w.HelperGone = null; return; }
        if (mine && w.SawHelper)
        {
            w.HelperGone ??= DateTime.Now;
            if ((DateTime.Now - w.HelperGone.Value).TotalSeconds >= 6) FinishLaunch(w, LaunchState.Cancelled, 0, "steam dialog dismissed");
        }
    }

    private static readonly string[] SteamProgressTitles = ["启动中", "正在启动", "啟動中", "Launching", "Starting"];
    private static bool SteamProgressTitle(string? t) => t != null && SteamProgressTitles.Any(x => t.StartsWith(x, StringComparison.OrdinalIgnoreCase));

    private static bool IsSteamName(string? name) => name != null && name.StartsWith("steam", StringComparison.OrdinalIgnoreCase) && LaunchHelpers.Contains(name);

    private static bool IsSteamProcess(uint pid)
    {
        if (pid == 0) return false;
        try { using var p = System.Diagnostics.Process.GetProcessById((int)pid); return IsSteamName(p.ProcessName); }
        catch { return false; }
    }

    /// <summary>这次启动的游戏窗口（看得见的顶层窗口）；还没有就是 0。</summary>
    private nint FindLaunchWindow(LaunchWatch w)
    {
        if (_game is { } g && g.Item.Id == w.Item.Id && GameWindow(g) is var tracked && tracked != 0 && IsWindowVisible(tracked)) return tracked;
        var windows = OpenWindows.List();
        if (w.Folder != null && windows.FirstOrDefault(x => InGameFolder(x.Pid, w.Folder)) is { } inFolder && IsWindowVisible(inFolder.Hwnd))
            return inFolder.Hwnd;
        // Xbox / 启动器：启动之后新起的进程拿到了前台
        nint fg = LibraryWindow.Foreground;
        if (fg == 0 || !IsWindowVisible(fg) || GetWindowThreadProcessId(fg, out uint pid) == 0 || pid == (uint)Environment.ProcessId) return 0;
        string name;
        try { using var p = System.Diagnostics.Process.GetProcessById((int)pid); name = p.ProcessName; }
        catch { return 0; }
        if (LaunchHelpers.Contains(name) || LaunchNonGames.Contains(name) || name.Contains("launcher", StringComparison.OrdinalIgnoreCase)) return 0;
        return ReadGameProcessStart(pid) >= w.StartedFileTime ? fg : 0;
    }

    private void FinishLaunch(LaunchWatch w, LaunchState state, nint hwnd, string how)
    {
        if (w.Done) return;
        w.Done = true;
        w.Timer.Stop();
        Log.Info($"launch watch {w.Item.Id} {state} ({how}) after {(DateTime.Now - w.Started).TotalSeconds:F1}s hwnd={hwnd}");
        if (state == LaunchState.WindowShown && hwnd != 0)
        {
            BeginGameSession(w.Item, hwnd);   // Steam / 本地：记下窗口；Xbox：会话从这个进程开始
            if (_prefs.AfterLaunch == AfterLaunch.Hide && LibraryWindow.Foreground != _windowHandle) HideAfterLaunch();
        }
        else if (_game is { Pending: true } g && g.Item.Id == w.Item.Id)
        {
            // 没等到窗口就收起（按 B / 超时 / Steam 弹窗里点了取消）：丢掉待定会话，否则 2 分钟内再开别的游戏会被「先退出」拦住
            Log.Info($"game session {g.Item.Id} dropped ({state})");
            _game = null; _gameTimer?.Stop(); ClearSteamEntry(g);
            RefreshRunningGameActions(g.Item.Id);
        }
        if (w.Covering) { w.Covering = false; (_window as MainWindow)?.CoverLaunch(false); }
        if (state == LaunchState.WindowShown && _launch == w && _curtain is { Leaving: false })
        {
            w.Settling = true; w.SettleStart = DateTime.Now; w.StableSince = null;
            w.Timer.Start();
        }
        else if (_launch == w || state != LaunchState.Cancelled) DropLaunchCurtain();
        if (state == LaunchState.Failed) Cue(Sfx.Error);
        LaunchStateChanged?.Invoke(w.Item, state, hwnd);
    }

    private void SettleTick(LaunchWatch w)
    {
        double age = (DateTime.Now - w.SettleStart).TotalSeconds;
        if (_game is not { } g || g.Item.Id != w.Item.Id) { EndSettle(w, animate: LibraryWindow.Foreground == _windowHandle); return; }   // 游戏已经退了
        nint fg = LibraryWindow.Foreground;
        GetWindowThreadProcessId(fg, out uint fgPid);
        if (fgPid != (uint)Environment.ProcessId)
        {
            // 游戏（或别的程序）在前台、游戏库在后面：稳住 2.5 秒就把加载画面悄悄撤掉（看不见，不放动画）
            w.StableSince ??= DateTime.Now;
            if ((DateTime.Now - w.StableSince.Value).TotalSeconds >= 2.5 || age > 20) EndSettle(w, animate: false);
            return;
        }
        w.StableSince = null;
        nint game = GameWindow(g);
        if (game == 0) game = FindLaunchWindow(w);
        if (game != 0 && IsWindowVisible(game) && w.Rehands < 4)
        {
            (_window as MainWindow)?.HandOffForeground();
            bool ok = LibraryWindow.BringForward(game) || LibraryWindow.BringForward(game, unlock: true);
            w.Rehands++;
            Log.Info($"launch settle {w.Item.Id} foreground back to game hwnd={game} ok={ok} try={w.Rehands}");
            if (ok) { g.Hwnd = game; GetWindowThreadProcessId(game, out uint gp); g.WindowPid = gp; g.WindowStart = ReadGameProcessStart(gp); }
            return;
        }
        if (age > 20 || w.Rehands >= 4) EndSettle(w, animate: true);
    }

    private void EndSettle(LaunchWatch w, bool animate)
    {
        if (!w.Settling) return;
        w.Settling = false;
        w.Timer.Stop();
        Log.Info($"launch settle {w.Item.Id} done after {(DateTime.Now - w.SettleStart).TotalSeconds:F1}s (animate={animate}, rehands={w.Rehands})");
        DropLaunchCurtain(animate);
    }
}
