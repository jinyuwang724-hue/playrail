// 负一屏自测（--state=rechd，只读）：单行首页 ↓ 打开负一屏，焦点走控制中心、速览（锁进新闻 / 好友，不按第二下）、媒体，B 退回首页。
// 不进任何页面、不跳转；截图存到 %LOCALAPPDATA%\ClawLibrary\rec\hd-*。
using ClawLibrary.Engine;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    /// <summary>实时液态玻璃自测（--state=reclg）：首页静止截一张，往右换两张卡录背景淡入时的玻璃，再停住截图。</summary>
    internal async Task RecLgAsync()
    {
        await Task.Delay(3500);
        string dir = Path.Combine(App.CacheDir, "rec");
        async Task Still(string name)
        {
            await Task.Delay(900);
            var r = new FrameRecorder { Full = true };
            if (!r.Start(HostWindow)) return;
            await Task.Delay(250);
            Log.Info($"reclg {name}: {await r.StopAndSaveAsync(Path.Combine(dir, "lg-" + name), System.Diagnostics.Stopwatch.GetTimestamp())} frames");
        }
        try
        {
            Log.Info($"reclg glass={RwGlass} live={LgLiveOn} panels={_glass.Count} livepanels={_glass.Values.Count(g => g.Live != null)}");
            await Still("a");
            var r = new FrameRecorder { Full = true };
            if (r.Start(HostWindow))
            {
                long m = System.Diagnostics.Stopwatch.GetTimestamp();
                await Task.Delay(100);
                Move(Direction.Right);
                await Task.Delay(700);
                Log.Info($"reclg switch: {await r.StopAndSaveAsync(Path.Combine(dir, "lg-switch"), m)} frames");
            }
            await Still("b");
            Move(Direction.Right); await Task.Delay(1500);
            await Still("c");
            Move(Direction.Left); await Task.Delay(300); Move(Direction.Left); await Task.Delay(1500);
        }
        catch (Exception ex) { Log.Error("reclg", ex); }
        Log.Info("reclg done");
    }

    internal async Task RecHdAsync()
    {
        await Task.Delay(3000);
        string dir = Path.Combine(App.CacheDir, "rec");
        async Task Still(string name)
        {
            await Task.Delay(900);
            var r = new FrameRecorder { Full = true };
            if (!r.Start(HostWindow)) return;
            await Task.Delay(250);
            Log.Info($"rechd {name}: {await r.StopAndSaveAsync(Path.Combine(dir, "hd-" + name), System.Diagnostics.Stopwatch.GetTimestamp())} frames");
        }
        async Task Rec(string name, Func<Task> act, int tail)
        {
            var r = new FrameRecorder();
            if (!r.Start(HostWindow)) { await act(); await Task.Delay(tail); return; }
            long m = System.Diagnostics.Stopwatch.GetTimestamp();
            await Task.Delay(120);
            await act();
            await Task.Delay(tail);
            Log.Info($"rechd {name}: {await r.StopAndSaveAsync(Path.Combine(dir, "hd-" + name), m)} frames");
        }
        async Task Keys(params (Direction D, int Ms)[] steps) { foreach (var (d, ms) in steps) { Move(d); await Task.Delay(ms); } }
        try
        {
            if (_cs?.Page is not { Style: HomeStyle.Row }) { Log.Info("rechd: not row home"); return; }
            await Rec("open", () => Keys((Direction.Down, 50)), 900);
            await Task.Delay(4000);   // 新闻 / 好友 / 截图读完
            await Still("cc");
            Activate(); await Task.Delay(1800);
            await Still("perf");
            Back(); await Task.Delay(1500);
            await Still("back-from-perf");
            await Rec("ccrow", () => Keys((Direction.Right, 260), (Direction.Right, 260), (Direction.Right, 260), (Direction.Right, 400)), 400);
            await Still("ccend");
            await Keys((Direction.Left, 200), (Direction.Left, 200), (Direction.Left, 200), (Direction.Left, 300));
            await Rec("toqv", () => Keys((Direction.Down, 500)), 300);
            await Still("qv-news");
            await Rec("locknews", async () => { Activate(); await Task.Delay(400); await Keys((Direction.Down, 300), (Direction.Down, 300)); }, 300);
            await Still("news-locked");
            Back(); await Task.Delay(400);
            await Keys((Direction.Right, 400));
            Activate(); await Task.Delay(300);
            await Keys((Direction.Down, 250), (Direction.Down, 250), (Direction.Down, 250), (Direction.Down, 250), (Direction.Down, 250), (Direction.Down, 250));
            await Still("friends-locked");
            Back(); await Task.Delay(300);
            await Keys((Direction.Right, 300), (Direction.Right, 300));
            await Still("qv-disk");
            await Keys((Direction.Right, 300));
            Activate(); await Task.Delay(300);
            await Still("ach-locked");
            Activate(); await Task.Delay(2500);
            await Still("ach-page");
            Back(); await Task.Delay(800);
            Back(); await Task.Delay(300);
            await Rec("tomedia", () => Keys((Direction.Down, 500)), 300);
            await Still("media");
            Activate(); await Task.Delay(2500);
            await Still("album");
            Back(); await Task.Delay(1500);
            await Still("back-from-album");
            await Rec("up", () => Keys((Direction.Up, 400), (Direction.Up, 400), (Direction.Up, 400)), 300);
            await Still("tabs");
            await Rec("close", () => { Back(); return Task.CompletedTask; }, 900);
            await Still("home");
        }
        catch (Exception ex) { Log.Error("rechd", ex); }
        Log.Info("rechd done");
    }
}
