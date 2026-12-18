// 启动看守：从游戏库启动一款游戏后盯着它的窗口，给启动画面报状态，并把前台交给游戏。
// 为什么要交前台：Steam / 启动器拉起的游戏不是前台进程开的，Windows 不让它自己抢前台，
// 游戏库还占着前台时游戏窗口就被压在后面。游戏库自己是前台，它把前台交出去是被允许的。
// 状态：Starting（按下）→ WindowShown（游戏窗口到了前台）/ Failed（90 秒没等到窗口）/ Cancelled（B、或又启动了别的）。
// 找窗口：Steam 游戏看安装目录里的进程，本地游戏看包装进程 / exe 所在目录；
// Xbox 和别的启动器：启动之后新起的、不是启动器 / 常用软件的进程拿到了前台，就算是游戏。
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
        };
        timer.Tick += (_, _) => LaunchWatchTick(w);
        timer.Start();
        Log.Info($"launch watch {item.Id} folder={w.Folder ?? "-"}");
        ShowLaunchCurtain(item);
        LaunchStateChanged?.Invoke(item, LaunchState.Starting, 0);
    }

    /// <summary>B / 启动画面收起：不再等这次启动（游戏照常在后台起来，只是不再替它拿前台）。</summary>
    internal void CancelLaunchWatch()
    {
        if (_launch is { Done: false } w) FinishLaunch(w, LaunchState.Cancelled, 0, "cancelled");
    }

    private void LaunchWatchTick(LaunchWatch w)
    {
        if (w.Done || _launch != w) { w.Timer.Stop(); return; }
        nint hwnd = FindLaunchWindow(w);
        if ((DateTime.Now - w.Started).TotalSeconds > LaunchWatchGiveUpSeconds)
        {
            // 窗口出来了但前台一直在别处（用户切走了）：算启动成功，只是没替它拿前台
            FinishLaunch(w, hwnd != 0 ? LaunchState.WindowShown : LaunchState.Failed, hwnd, "timeout");
            return;
        }
        if (hwnd == 0) { WatchSteamDialog(w); return; }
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
        if (_game is not { Pending: true, Source: SessionSource.Steam } g || g.Item.Id != w.Item.Id) { w.HelperGone = null; return; }
        nint fg = LibraryWindow.Foreground;
        GetWindowThreadProcessId(fg, out uint pid);
        if (pid == (uint)Environment.ProcessId)
        {
            if (!w.SawHelper) return;
            w.HelperGone ??= DateTime.Now;
            if ((DateTime.Now - w.HelperGone.Value).TotalSeconds >= 6) FinishLaunch(w, LaunchState.Cancelled, 0, "steam dialog dismissed");
            return;
        }
        w.HelperGone = null;
        try { using var p = System.Diagnostics.Process.GetProcessById((int)pid); if (LaunchHelpers.Contains(p.ProcessName)) w.SawHelper = true; }
        catch { }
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
        if (_launch == w || state != LaunchState.Cancelled) DropLaunchCurtain();
        if (state == LaunchState.Failed) Cue(Sfx.Error);
        LaunchStateChanged?.Invoke(w.Item, state, hwnd);
    }
}
