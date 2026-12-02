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
            if (_cs?.Page is not { Style: HomeStyle.Row } p) throw new InvalidOperationException("not row home");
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
}
