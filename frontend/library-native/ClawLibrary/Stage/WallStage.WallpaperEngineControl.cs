using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace ClawLibrary.Stage;

// 让 Wallpaper Engine 只在游戏库首页亮着时播放：首页在前台、背景是 WE 场景 / 网页的实时画面 → play；
// 其他时候（离开首页、切到别的程序 / 游戏、视频壁纸由游戏库自己播）→ pause。
// WE 随 Steam 以管理员身份运行，普通权限的 -control 会被它忽略，所以用 runas 起 wallpaper64.exe -control。
// WE 全局要设「其他程序最大化时：继续运行」，否则游戏库盖着时它自己又停了。
// 每秒对一次状态（不靠激活事件：最小化 / 显示桌面时不一定来），WE 重启过（pid 变了）就重新发。
public sealed partial class WallStage
{
    private string? _weCtlLast;
    private int _weCtlPid;
    private nint _weCtlHwnd;
    private Timer? _weCtlTimer;
    private volatile bool _weCtlWant;
    private int _weCtlPauseAt;

    /// <summary>WE 换了壁纸会自己重新开播：配置一变就当没发过，下一秒按该有的状态再发。</summary>
    private void WeControlReset() => _weCtlLast = null;

    /// <summary>UI 线程上算「该不该播」，后台计时器负责发命令。</summary>
    private void WeControl(string cmd)
    {
        _weCtlWant = cmd == "play";
        if (_weCtlTimer != null) return;
        _weCtlHwnd = WinRT.Interop.WindowNative.GetWindowHandle(_window);
        _weCtlTimer = new Timer(_ => WeCtlTick(), null, 0, 1000);
    }

    private void WeCtlTick()
    {
        try
        {
            int pid = 0;
            var ps = Process.GetProcessesByName("wallpaper64");
            foreach (var p in ps) { if (pid == 0) pid = p.Id; p.Dispose(); }
            if (pid == 0) { _weCtlLast = null; _weCtlPid = 0; return; }
            if (_prefs.CocoonBg != 3)
            {
                // 背景不是 WE：不管它，之前让它停的就放开（交回 WE 自己的规则）
                if (_weCtlLast == "pause") { _weCtlLast = null; WeControlNow("play"); }
                _weCtlLast = null;
                return;
            }
            nint fg = (nint)GetForegroundWindow();
            bool front = fg == _weCtlHwnd && !IsIconic(fg) && IsWindowVisible(fg);   // 显示桌面 / 最小化后前台句柄可能还是游戏库
            bool play = _weCtlWant && front;
            if (!front && _weIconsHidden) _dq.TryEnqueue(() => WeIcons(hide: false));   // 显示桌面 / 切走时激活事件不一定来
            string cmd = play ? "play" : "pause";
            if (pid != _weCtlPid) { _weCtlPid = pid; _weCtlLast = null; }
            if (cmd == _weCtlLast) { _weCtlPauseAt = 0; return; }
            if (!play && _weCtlLast == "play" && ++_weCtlPauseAt < 2) return;   // 翻页 / 弹窗来回切时别连发：pause 连着 2 秒才发
            _weCtlPauseAt = 0;
            _weCtlLast = cmd;
            WeControlNow(cmd);
        }
        catch (System.Exception ex) { Log.Warn($"wallpaper engine control tick: {ex.Message}"); }
    }

    private static void WeControlNow(string cmd)
    {
        try
        {
            if (!WallpaperEngineSource.Running()) return;
            string? exe = WallpaperEngineSource.InstallDirs().Select(d => Path.Combine(d, "wallpaper64.exe")).FirstOrDefault(File.Exists);
            if (exe == null) return;
            using var p = Process.Start(new ProcessStartInfo(exe, $"-control {cmd}")
            {
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = Path.GetDirectoryName(exe)!,
            });
            Log.Info($"wallpaper engine control {cmd}");
        }
        catch (System.Exception ex) { Log.Warn($"wallpaper engine control {cmd}: {ex.Message}"); }
    }
}
