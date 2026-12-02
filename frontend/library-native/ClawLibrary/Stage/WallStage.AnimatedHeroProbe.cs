// 动态横幅背景 + 首页右侧成就小面板自测（--state=recanim，只读，会联网下载动图并转码进缓存）：
// 单行首页焦点停在第一款，等动态横幅转好挂上（最多 120 s），录 1 秒（ani-hero）；再点一下右侧成就小面板进成就页拍一张（ani-ach）。
using ClawLibrary.Engine;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private int _recBg0;

    internal async Task RecAnimAsync()
    {
        await Task.Delay(2500);
        string dir = Path.Combine(App.CacheDir, "rec");
        async Task Rec(string name, int ms)
        {
            var r = new FrameRecorder { Full = true };
            if (!r.Start(HostWindow)) return;
            await Task.Delay(ms);
            Log.Info($"recanim {name}: {await r.StopAndSaveAsync(Path.Combine(dir, "ani-" + name), System.Diagnostics.Stopwatch.GetTimestamp())} frames");
        }
        try
        {
            if (_cs?.Page is not { Style: HomeStyle.Row } p) throw new InvalidOperationException("not row home");
            _recBg0 = _prefs.CocoonBg; int bg0 = _recBg0;
            if (bg0 != 0) { SaveUi(_prefs with { CocoonBg = 0 }); RwBgChanged(); }
            var t0 = System.Diagnostics.Stopwatch.StartNew();
            while (t0.ElapsedMilliseconds < 120000 && _ah is not { Shown: true }) await Task.Delay(500);
            Log.Info($"recanim hero: {(_ah is { Shown: true } a ? a.Path : "none")} after {t0.ElapsedMilliseconds} ms");
            await Task.Delay(1200);
            await Rec("hero", 1000);
            if (_ri.TryGetValue(p, out var ri) && ri.AchRect is { } r)
            {
                RiAchClick(p, (float)(r.X + r.Width / 2), (float)(r.Y + r.Height / 2));
                await Task.Delay(2500);
                await Rec("ach", 300);
                Back(); await Task.Delay(800);
            }
            else Log.Info("recanim: no achievement panel");
        }
        catch (Exception ex) { Log.Error("recanim", ex); }
        if (_prefs.CocoonBg != _recBg0) { SaveUi(_prefs with { CocoonBg = _recBg0 }); }
        Log.Info("recanim done");
    }
}
