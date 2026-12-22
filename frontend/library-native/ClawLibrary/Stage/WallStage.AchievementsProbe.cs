// 成就页自测（--state=recach，只读）：单行首页往右找第一款有成就数据的游戏，Y 开菜单，进「成就」，
// 拍 列表 / 往下走 / 切到筛选 / 已解锁 / 未解锁 几张，再 B 退回。不启动、不改任何东西。
using ClawLibrary.Data;
using ClawLibrary.Engine;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    internal async Task RecAchAsync()
    {
        await Task.Delay(2500);
        string dir = Path.Combine(App.CacheDir, "rec");
        async Task Still(string name)
        {
            await Task.Delay(700);
            var r = new FrameRecorder { Full = true };
            if (!r.Start(HostWindow)) return;
            await Task.Delay(200);
            Log.Info($"recach {name}: {await r.StopAndSaveAsync(Path.Combine(dir, "ach-" + name), System.Diagnostics.Stopwatch.GetTimestamp())} frames");
        }
        try
        {
            if (_cs?.Page is not { } p) throw new InvalidOperationException("not row home");
            for (int guard = 0; guard < 30 && p.Sel < p.Items.Count && !Achievements.Available(p.Items[p.Sel].Platform, p.Items[p.Sel].Id); guard++)
            {
                Move(Direction.Right); await Task.Delay(350);
            }
            if (p.Sel >= p.Items.Count || !Achievements.Available(p.Items[p.Sel].Platform, p.Items[p.Sel].Id)) throw new InvalidOperationException("no game with achievements");
            Log.Info($"recach game {p.Items[p.Sel].Title} ({p.Items[p.Sel].Id})");
            RmShow(p); await Task.Delay(1200);
            await Still("menu");
            Move(Direction.Down); await Task.Delay(400);
            if (_rm is not { } rm || rm.Acts[rm.Sel] != RmActAch) throw new InvalidOperationException("no achievements row");
            Activate(); await Task.Delay(3500);
            await Still("list");
            for (int i = 0; i < 9; i++) { Move(Direction.Down); await Task.Delay(250); }
            await Still("scrolled");
            Move(Direction.Left); await Task.Delay(300);
            Move(Direction.Down); await Task.Delay(1500);
            await Still("unlocked");
            Move(Direction.Down); await Task.Delay(1500);
            await Still("locked");
            Back(); await Task.Delay(900);
            if (_rm != null) { Back(); await Task.Delay(700); }
        }
        catch (Exception ex) { Log.Error("recach", ex); }
        Log.Info("recach done");
    }

    /// <summary>
    /// 切游戏时成就面板常驻自测（--state=recachsw，只读）：慢切（每次等内容换完）、快切（150 ms 一下）各录一段，
    /// 同时每 15 ms 记一次面板不透明度和里面两张内容的不透明度，最后焦点回到第一张。
    /// </summary>
    internal async Task RecAchSwitchAsync()
    {
        await Task.Delay(4500);
        string dir = Path.Combine(App.CacheDir, "rec");
        try
        {
            if (_cs?.Page is not { Rw: not null } p || !_ri.TryGetValue(p, out var ri)) throw new InvalidOperationException("not row home");
            Log.Info($"recachsw start: {p.Items.Count} games, up={ri.AchRect != null} opacity={ri.Ach.Opacity:0.00} glass={RwGlass}");
            async Task Run(string name, Direction d, int count, int gap, int tail)
            {
                // 只录面板这一块（四周多留 40），整屏原图存不下这么多帧
                double k = HostWindow.AppWindow.Size.Width / (double)CsW;
                var r = new FrameRecorder { Full = true, Crop = new Windows.Foundation.Rect(Math.Floor((RiAchP.X - 40) * k), Math.Floor((RiAchP.Y - 40) * k), Math.Ceiling((RiAchP.W + 78) * k), Math.Ceiling((RiAchP.H + 80) * k)) };
                if (!r.Start(HostWindow)) { Log.Warn("recachsw: recorder"); return; }
                long m = System.Diagnostics.Stopwatch.GetTimestamp();
                float min = 1; int gone = 0, swaps = 0; int cur = ri.AchCur; bool stop = false;
                async Task Watch()
                {
                    while (!stop)
                    {
                        min = MathF.Min(min, ri.Ach.Opacity);
                        if (ri.AchRect == null) gone++;
                        if (ri.AchCur != cur) { cur = ri.AchCur; swaps++; }
                        await Task.Delay(15);
                    }
                }
                var w = Watch();
                for (int i = 0; i < count; i++) { Move(d); await Task.Delay(gap); }
                await Task.Delay(tail);
                stop = true; await w;
                Log.Info($"recachsw {name}: sel={p.Sel} title={ri.AchItem?.Title} body={ri.AchBodyKey} swaps={swaps} minPanel={min:0.00} gone={gone} frames={await r.StopAndSaveAsync(Path.Combine(dir, "achsw-" + name), m)}");
            }
            await Run("slow", Direction.Right, 4, 900, 300);
            await Run("fast", Direction.Right, 8, 150, 1200);
            await Run("back", Direction.Left, 12, 220, 1200);
        }
        catch (Exception ex) { Log.Error("recachsw", ex); }
        Log.Info("recachsw done");
    }
}
