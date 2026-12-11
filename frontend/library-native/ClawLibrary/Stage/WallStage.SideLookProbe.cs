// 右上下拉面板外观自测（--state=recsidelook，只读）：亮色、暗色各打开一次拍一张，然后关上。不改任何开关和数值；暗色模式最后改回原值。
using ClawLibrary.Engine;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    /// <summary>12-11 实验：右顶栏胶囊本身直接画成快捷面板的大小（--state=recbigcap）。</summary>
    internal static bool RwBigCap;

    internal async Task RecBigCapAsync()
    {
        await Task.Delay(3000);
        string dir = Path.Combine(App.CacheDir, "rec");
        bool was = _prefs.CocoonDark;
        try
        {
            foreach (bool dark in new[] { false, true })
            {
                ApplyCocoonDark(dark);
                await Task.Delay(800);
                RwBigCap = true;
                if (_cs?.Page is { Rw: not null } pg) RwPaintPanels(pg);
                await Task.Delay(1500);
                var r = new FrameRecorder { Full = true };
                if (r.Start(HostWindow)) { await Task.Delay(250); Log.Info($"recbigcap {dark}: {await r.StopAndSaveAsync(Path.Combine(dir, "bigcap-" + (dark ? "dark" : "light")), System.Diagnostics.Stopwatch.GetTimestamp())} frames"); }
                RwBigCap = false;
                if (_cs?.Page is { Rw: not null } pg2) RwPaintPanels(pg2);
                await Task.Delay(1000);
            }
        }
        catch (Exception ex) { Log.Error("recbigcap", ex); }
        RwBigCap = false;
        ApplyCocoonDark(was);
        Log.Info("recbigcap done");
    }

    internal async Task RecSideLookAsync()
    {
        await Task.Delay(3000);
        string dir = Path.Combine(App.CacheDir, "rec");
        bool was = _prefs.CocoonDark;
        try
        {
            foreach (bool dark in new[] { false, true })
            {
                ApplyCocoonDark(dark);
                await Task.Delay(800);
                PadRT();
                await Task.Delay(1500);
                var r = new FrameRecorder { Full = true };
                if (r.Start(HostWindow)) { await Task.Delay(250); Log.Info($"recsidelook {dark}: {await r.StopAndSaveAsync(Path.Combine(dir, "sidelook-" + (dark ? "dark" : "light")), System.Diagnostics.Stopwatch.GetTimestamp())} frames"); }
                Back();
                await Task.Delay(1000);
            }
        }
        catch (Exception ex) { Log.Error("recsidelook", ex); }
        ApplyCocoonDark(was);
        Log.Info("recsidelook done");
    }
}
