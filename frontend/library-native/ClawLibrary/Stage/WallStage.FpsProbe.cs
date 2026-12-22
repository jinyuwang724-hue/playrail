// 12-22 jinyu「120 Hz 的屏幕只有 60 帧的动画很卡」：把各处动画按真实速度走一遍，量每段动画真正出了多少帧（--state=fps）。
// 一次录像从头录到尾，按时间切段；每段只看有画面在动的那几截（隔 60 ms 以上没有新帧算停住，不计入帧率，但动画开头的停顿单独记）。
using System.Diagnostics;
using ClawLibrary.Engine;
using Microsoft.UI.Xaml.Media;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    internal async Task FpsAllAsync()
    {
        await Task.Delay(4000);
        var rec = new FrameRecorder { CountOnly = true };
        if (!rec.Start(HostWindow)) return;
        await Task.Delay(1500);

        async Task Seg(string name, Func<Task> act)
        {
            MarkInput();
            long t0 = Stopwatch.GetTimestamp();
            bool on = true; double ui = 0;
            async Task Beat() { long last = Stopwatch.GetTimestamp(); while (on) { await Task.Delay(4); long now = Stopwatch.GetTimestamp(); ui = Math.Max(ui, FrameRecorder.QpcMs(now - last)); last = now; } }
            var beat = Beat();
            await act();
            long t1 = Stopwatch.GetTimestamp();
            on = false; await beat;
            List<long> t; lock (rec.Times) t = rec.Times.Where(x => x >= t0 && x <= t1).ToList();
            var g = new List<double>();
            for (int i = 1; i < t.Count; i++) g.Add(FrameRecorder.QpcMs(t[i] - t[i - 1]));
            var move = g.Where(x => x < 60).OrderBy(x => x).ToList();
            if (move.Count < 3) { Log.Info($"fps {name}: no motion ({t.Count} frames)"); return; }
            double P(double q) => move[(int)Math.Min(move.Count - 1, move.Count * q)];
            Log.Info($"fps {name}: {move.Count * 1000 / move.Sum():0} fps | median {P(.5):0.0} p95 {P(.95):0.0} | >12.5ms {move.Count(x => x > 12.5) * 100 / move.Count}% >20ms {move.Count(x => x > 20)} >60ms [{string.Join(" ", g.Where(x => x >= 60).Select(x => x.ToString("0")))}] | first {FrameRecorder.QpcMs(t[0] - t0):0} ui {ui:0} | {t.Count} frames");
        }
        async Task Keys(Direction d, int n, int ms) { for (int i = 0; i < n; i++) { Move(d); await Task.Delay(ms); } }
        async Task Do(Action a, int ms) { a(); await Task.Delay(ms); }
        async Task Home() { for (int i = 0; i < 8 && (_ccOpen || _rs != null || _sp != null || _hd != null || LsAnyPageOpen); i++) { Back(); await Task.Delay(900); } }

        try
        {
            for (int k = 0; k < 4 && _cs?.Page is { Tab: not 0 }; k++) { CsSwitchTab(-1); await Task.Delay(1200); }
            if (_cs?.Page is not { Tab: 0 }) { Log.Info("fps: not home"); return; }
            var dwm = Dwm.Read();
            {
                int n = 0; void T(object? s, object e) => n++;
                CompositionTarget.Rendering += T; await Task.Delay(1500); CompositionTarget.Rendering -= T;
                var (rate, missed) = Dwm.Rate(dwm, Dwm.Read());
                Log.Info($"fps clock: xaml rendering {n / 1.5:0}/s, dwm {rate:0}/s missed {missed}, bg {_prefs.CocoonBg} video {_rwVideo != null} {_rwVideo?.Path} hero {_ah != null}");
            }
            await Seg("home-idle", () => Task.Delay(1500));
            await Seg("home-right-step", () => Keys(Direction.Right, 3, 600));
            await Seg("home-right-hold", () => Keys(Direction.Right, 6, 130));
            await Seg("home-left-hold", () => Keys(Direction.Left, 9, 130));
            await Task.Delay(500);
            for (int r = 0; r < 2; r++)
            {
                await Seg("down-open", () => Do(() => Move(Direction.Down), 800));
                await Seg("down-scroll", async () => { await Keys(Direction.Down, 3, 350); await Keys(Direction.Up, 3, 350); });
                await Seg("down-close", () => Do(() => Back(), 800));
                await Home(); await Task.Delay(400);
            }
            await Seg("tab-next", () => Do(() => CsSwitchTab(1), 900));
            await Seg("grid-move", async () => { await Keys(Direction.Right, 3, 200); await Keys(Direction.Down, 3, 350); await Keys(Direction.Up, 3, 350); });
            await Seg("tab-prev", () => Do(() => CsSwitchTab(-1), 900));
            for (int k = 0; k < 4 && _cs?.Page is { Tab: not 0 }; k++) { CsSwitchTab(-1); await Task.Delay(1200); }
            if (_cs?.Page is { } p)
            {
                await Seg("menu-open", () => Do(() => RmShow(p), 800));
                await Seg("menu-move", async () => { await Keys(Direction.Down, 3, 200); await Keys(Direction.Up, 3, 200); });
                await Seg("menu-close", () => Do(() => Back(), 700));
                await Home();
                await Seg("side-open", () => Do(() => SpOpen(p), 800));
                await Seg("side-move", async () => { await Keys(Direction.Down, 5, 180); await Keys(Direction.Up, 5, 180); });
                await Seg("side-close", () => Do(() => Back(), 700));
                await Home();
                await Seg("left-open", () => Do(() => LsOpen(p, 0), 800));
                await Seg("left-move", async () => { await Keys(Direction.Down, 4, 180); await Keys(Direction.Up, 4, 180); });
                await Seg("left-close", () => Do(() => Back(), 700));
                await Home();
                await Seg("download-open", () => Do(() => DlOpen(p), 900));
                await Seg("download-close", () => Do(() => Back(), 800));
                await Home();
                foreach (var id in new[] { "perf", "pad", "disp", "sys", "set", "shot" })
                {
                    if (_cs?.Page is not { } q) break;
                    LsOpen(q, 0); await Task.Delay(700);
                    if (_ls is not { } ls) continue;
                    await Seg(id + "-open", () => Do(() => LsGo(ls, id), 1000));
                    await Task.Delay(700);
                    await Seg(id + "-cats", async () => { await Keys(Direction.Down, 2, 450); await Keys(Direction.Up, 2, 450); });
                    if (id != "shot") Activate(); else Move(Direction.Right);
                    await Task.Delay(400);
                    await Seg(id + "-rows", async () => { await Keys(Direction.Down, 6, 220); await Keys(Direction.Up, 6, 220); });
                    await Seg(id + "-back", () => Do(() => Back(), 800));
                    await Home();
                }
            }
            if (_cs?.Page is { } h && h.Items.Count > 0)
            {
                // 只看启动画面的动画，不真的启动
                await Seg("curtain-in", () => Do(() => ShowLaunchCurtain(h.Items[h.Sel]), 900));
                await Seg("curtain-spin", () => Task.Delay(1200));
                await Seg("curtain-out", () => Do(() => DropLaunchCurtain(animate: true), 800));
            }
        }
        catch (Exception ex) { Log.Error("fps", ex); }
        rec.StopCount();
        Log.Info("fps done");
    }
}
