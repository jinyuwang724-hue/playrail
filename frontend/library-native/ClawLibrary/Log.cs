// 文件日志：<缓存目录>\logs\library.log，超过 2 MB 换新文件。任何地方出错都只记一笔，不让程序崩。
using System.Diagnostics;
using System.Text;

namespace ClawLibrary;

public static class Log
{
    private static readonly object Gate = new();
    private static string? _path;
    public static readonly Stopwatch Clock = Stopwatch.StartNew();

    public static void Init(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            _path = Path.Combine(dir, "library.log");
            if (File.Exists(_path) && new FileInfo(_path).Length > 2_000_000)
                File.Move(_path, Path.Combine(dir, "library.old.log"), true);
        }
        catch { _path = null; }
    }

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) { Write("WARN", message); Warned?.Invoke(message); }
    /// <summary>全按钮巡检（--state=recaudit）收集这段时间的警告。</summary>
    public static event Action<string>? Warned;
    public static void Error(string message, Exception? ex = null)
    {
        Write("ERROR", ex == null ? message : $"{message}: {ex}");
        GpuLost.Seen(ex);
    }

    private static void Write(string level, string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}";
        Debug.Write(line);
        if (_path == null) return;
        lock (Gate)
        {
            try { File.AppendAllText(_path, line, Encoding.UTF8); } catch { }
        }
    }
}

/// <summary>
/// 12-13：系统页里更新显卡驱动时，安装程序换驱动，GPU 设备没了（DXGI_ERROR_DEVICE_REMOVED 一类），
/// 游戏库所有画面都画不出来，约 50 秒后崩掉。这里看到第一次就 3 秒后自己重开（AppInstance.Restart），
/// 系统页开着时带上 --resume=updates，重开后直接回到「更新」看结果。连着重开 3 次还丢就不再重开。
/// </summary>
internal static class GpuLost
{
    public static volatile string ResumeArg = "";
    private static int _fired;

    public static bool Is(Exception? ex)
    {
        for (var e = ex; e != null; e = e.InnerException)
            if ((uint)e.HResult is 0x887A0005 or 0x887A0006 or 0x887A0007 or 0x8899000C) return true;
        return false;
    }

    public static void Seen(Exception? ex)
    {
        if (!Is(ex) || Interlocked.Exchange(ref _fired, 1) == 1) return;
        int n = Program.Args.Where(a => a.StartsWith("--gpu-restart=")).Select(a => int.TryParse(a[14..], out var k) ? k : 0).FirstOrDefault();
        if (n >= 3) { Log.Warn("GPU device lost again after 3 restarts: not restarting"); return; }
        string args = (ResumeArg + $" --gpu-restart={n + 1}").Trim();
        Log.Info($"GPU device lost (0x{ex!.HResult:X8}): restarting in 3 s with [{args}]");
        new Thread(() =>
        {
            Thread.Sleep(3000);
            try { var r = Microsoft.Windows.AppLifecycle.AppInstance.Restart(args); Log.Warn($"restart after GPU loss failed: {r}"); }
            catch (Exception e) { Log.Warn($"restart after GPU loss failed: {e.Message}"); }
        }) { IsBackground = true }.Start();
    }
}
