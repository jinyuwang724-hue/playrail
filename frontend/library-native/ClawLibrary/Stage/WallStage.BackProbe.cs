// 返回钮 / 设置页返回自测（--state=recback）：亮色、暗色各一遍——首页左上齿轮进设置页拍一张，按 B 退回并录下过程（看会不会露出控制中心首页），
// 再开当前游戏的二级页拍一张。会临时改「暗色模式」，最后改回原来的值。
using ClawLibrary.Engine;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    internal async Task RecBackAsync()
    {
        await Task.Delay(3000);
        string dir = Path.Combine(App.CacheDir, "rec");
        bool was = _prefs.CocoonDark;
        async Task Still(string name)
        {
            await Task.Delay(1200);
            var r = new FrameRecorder { Full = true };
            if (!r.Start(HostWindow)) return;
            await Task.Delay(250);
            Log.Info($"recback {name}: {await r.StopAndSaveAsync(Path.Combine(dir, "back-" + name), System.Diagnostics.Stopwatch.GetTimestamp())} frames");
        }
        async Task Clip(string name, Action act, int ms)
        {
            var r = new FrameRecorder { Full = true };
            if (!r.Start(HostWindow)) return;
            await Task.Delay(80);
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            act();
            await Task.Delay(ms);
            Log.Info($"recback {name}: {await r.StopAndSaveAsync(Path.Combine(dir, "back-" + name), t0)} frames");
        }
        try
        {
            foreach (bool dark in new[] { false, true })
            {
                string m = dark ? "dark" : "light";
                ApplyCocoonDark(dark);
                await Task.Delay(800);
                CgOpenSettings();
                await Still("set-" + m);
                await Clip("setback-" + m, () => StBack(), 700);
                await Task.Delay(800);
                Log.Info($"recback after back ({m}): ccOpen={_ccOpen} stOpen={_stOpen}");
                if (CsList(3).FirstOrDefault() is { } item && _cs?.Page is { } p) RsOpen(item, p, RsEditPage(item, p));
                await Still("sheet-" + m);
                RsCloseAll(instant: true);
                await Task.Delay(1000);
            }
        }
        catch (Exception ex) { Log.Error("recback", ex); }
        ApplyCocoonDark(was);
        Log.Info("recback done");
    }
}
