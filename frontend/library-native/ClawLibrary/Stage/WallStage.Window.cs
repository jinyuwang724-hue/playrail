// 窗口状态与后台读数：前台 / 后台、最后一次输入、时钟与电量（顶栏用）、账户头像、OOBE 胶片墙用的封面列表。
using ClawLibrary.Data;
using Microsoft.Graphics.Canvas;
using Microsoft.UI.Xaml;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private DispatcherQueueTimer? _serviceTimer;
    private bool _windowActive = true;
    private long _lastInput;
    /// <summary>顶栏的时钟与电量（10 秒读一次）和账户头像（后台解码）。</summary>
    private DateTime _clockNow = DateTime.Now;
    private BatteryState _battery;
    private CanvasBitmap? _avatar;

    /// <summary>有输入：记时间（屏保按它算空闲）。</summary>
    public void MarkInput() => _lastInput = NowMs;

    private void InitServices()
    {
        _battery = SystemInfo.Battery();
        _clockNow = DateTime.Now;
    }

    private void StartServiceTimers()
    {
        _serviceTimer = _dq.CreateTimer();
        _serviceTimer.Interval = TimeSpan.FromSeconds(10);
        _serviceTimer.IsRepeating = true;
        _serviceTimer.Tick += (_, _) =>
        {
            try { _clockNow = DateTime.Now; _battery = SystemInfo.Battery(); WeTick(); }
            catch (Exception ex) { Log.Error("status timer", ex); }
        };
        _serviceTimer.Start();
        WeWatchStart();
        var path = SystemInfo.AvatarPath();
        if (path != null)
            _ = Task.Run(async () =>
            {
                try
                {
                    var bmp = await CanvasBitmap.LoadAsync(G.Device, path);
                    _dq.TryEnqueue(() => _avatar = bmp);
                }
                catch (Exception ex) { Log.Warn($"avatar load: {ex.Message}"); }
            });
        _window.Activated += (_, e) =>
        {
            bool was = _windowActive;
            _windowActive = e.WindowActivationState != WindowActivationState.Deactivated;
            OnScreensaverWindowActivation(_windowActive);
            if (was != _windowActive) { GpOnWindowActive(_windowActive); WeOnWindowActive(_windowActive); }
        };
        _ = GpCheckDesktopMode();   // 启动时手柄就在桌面模式：同样先切成手柄模式
    }

    /// <summary>首次启动引导背景（胶片封面墙）用的竖封面：装了的、最近玩过的在前。</summary>
    private string[] FilmCoverPaths() => _lib.Games
        .Where(g => g.Art?.Has('q') == true)
        .OrderByDescending(g => g.Installed)
        .ThenBy(g => g.LastPlayedDays ?? int.MaxValue)
        .Select(g => g.Art!.File('q'))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    /// <summary>搜索：标题里含有这些字的游戏，最近玩过的在前。</summary>
    private List<LibraryItem> SearchItems(string query) => _lib.Games.OrderByDescending(g => g.LastPlayed)
        .Where(i => Contains(i.Title, query) || Contains(i.Main, query) || Contains(i.Kicker, query) || Contains(i.Tail, query) || Contains(i.Subtitle, query)).ToList();

    private static bool Contains(string? s, string q) => s != null && s.Contains(q, StringComparison.OrdinalIgnoreCase);

    private static DependencyObject? FindChild(DependencyObject root, string name)
    {
        int n = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var c = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            if (c is FrameworkElement fe && fe.Name == name) return c;
            if (FindChild(c, name) is { } hit) return hit;
        }
        return null;
    }

}
