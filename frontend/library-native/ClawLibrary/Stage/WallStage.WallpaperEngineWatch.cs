// 12-18 jinyu：在 Wallpaper Engine 里换了动态壁纸，首页背景还是原来的静态图。
//   原因：背景只在首页建好时取一次，之后 WE 换壁纸 / WE 晚于游戏库启动 / 回到游戏库都不会重新取。
//   这里补三处：① 盯着 WE 的 config.json（换壁纸时 WE 会写它）；② 游戏库回到前台时再看一眼；
//   ③ 前台时每 10 秒看 WE 进程开没开（开机时 WE 常比游戏库晚起来）。壁纸变了才重新载入，没变什么都不做。
//   视频背景在游戏库退到后台时停播，回来再播（之前一直在后台解码）。
namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private readonly List<FileSystemWatcher> _weWatch = new();
    private int _weKickGen;
    private bool _weRunning;

    private void WeWatchStart()
    {
        WeIconsRecover();
        WeControl("pause");   // 起控制计时器：首页亮出实时画面前 WE 先停着
        _weRunning = WallpaperEngineSource.Running();
        foreach (var dir in WallpaperEngineSource.InstallDirs())
        {
            try
            {
                var w = new FileSystemWatcher(dir, "config.json") { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName };
                FileSystemEventHandler h = (_, e) => { Log.Info($"wallpaper engine config {e.ChangeType}"); _weLiveStale = 0; WeKick(600); WeControlReset(); _ = System.Threading.Tasks.Task.Delay(3000).ContinueWith(_ => WeControlReset()); };
                w.Changed += h; w.Created += h; w.Renamed += (_, _) => WeKick(600);
                w.EnableRaisingEvents = true;
                _weWatch.Add(w);
                Log.Info($"wallpaper engine watch {dir}");
            }
            catch (Exception ex) { Log.Warn($"wallpaper engine watch {dir}: {ex.Message}"); }
        }
    }

    /// <summary>过一会儿（等 WE 写完 config.json）看背景变没变；连着来的只算最后一次。</summary>
    private void WeKick(int delayMs)
    {
        _dq.TryEnqueue(() =>
        {
            int gen = ++_weKickGen;
            After(delayMs, () => { if (gen == _weKickGen) RwBgRecheck(); });
        });
    }

    /// <summary>10 秒一次（只在前台）：WE 开了 / 关了就重新取背景。</summary>
    private void WeTick()
    {
        if (!_windowActive) return;
        bool run = WallpaperEngineSource.Running();
        if (run == _weRunning) return;
        _weRunning = run;
        Log.Info($"wallpaper engine {(run ? "started" : "stopped")}");
        WeKick(run ? 2500 : 300);   // WE 刚起来要一会儿才把壁纸放上桌面
    }

    /// <summary>该用的背景和现在显示的不一样就重新载入（外观里没换，但桌面壁纸 / WE 换了）。</summary>
    private void RwBgRecheck()
    {
        if (_cs?.Page is not { Rw: { Disposed: false } } page) { Log.Info($"background recheck skipped (page={_cs?.Page != null})"); return; }
        try
        {
            var src = RwBgSource(page);
            if (RwBgKey(src) == _rwWallKey) { Log.Info($"background recheck: unchanged {src.Path}"); return; }
            Log.Info($"background changed: {src.Path} video={src.Video}");
            RwLoadWallpaper(page, entry: false);
        }
        catch (Exception ex) { Log.Error("background recheck", ex); }
    }

    private void WeOnWindowActive(bool active)
    {
        if (!active) { WeIcons(hide: false); WeControl("pause"); }   // 一离开游戏库就还原桌面图标（回来时 RwTick 再藏）
        if (active) WeKick(300);
    }
}
