// Cocoon 还没适配的页面实拍（--state=recgaps）：左侧栏进设置，在一行上弹出设置行打字框（不提交），
// 然后打开「添加游戏」（匹配页 → 选第一个候选进封面页 → X 分类页）和「编辑本地游戏」（有本地游戏时取第一款）。
// 只看不存：打字框用 B 取消，添加 / 编辑页一路 B 退出，不按「完成」。帧存 %LOCALAPPDATA%\ClawLibrary\rec\gaps-*。
using ClawLibrary.Engine;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    internal async Task RecGapsAsync()
    {
        await Task.Delay(2500);
        var style = _prefs.Home;
        string dir = Path.Combine(App.CacheDir, "rec");
        async Task Still(string name)
        {
            await Task.Delay(600);
            var r = new FrameRecorder { Full = true };
            if (!r.Start(HostWindow)) return;
            await Task.Delay(200);
            Log.Info($"recgaps {name}: {await r.StopAndSaveAsync(Path.Combine(dir, "gaps-" + name), System.Diagnostics.Stopwatch.GetTimestamp())} frames");
        }
        try
        {
            if (_cs != null && _prefs.Home != HomeStyle.Row) { SaveUi(_prefs with { Home = HomeStyle.Row }); CsMorphStyle(); await Task.Delay(1500); }
            PadView(); await Task.Delay(900);
            if (!LsOpenNow) throw new InvalidOperationException("panel not open");
            for (int i = 0; i < 6; i++) { Move(Direction.Up); await Task.Delay(120); }
            for (int i = 0; i < 5; i++) { Move(Direction.Down); await Task.Delay(200); }
            if (LsOpenNow) Activate();
            await Task.Delay(1400);
            if (!_stOpen) throw new InvalidOperationException("settings not open");
            // 设置行打字框：进右列走到第二行，直接弹出（和小黄鸭配置名称 / Magpie 预设名称 / 性能显示颜色是同一个框）
            Move(Direction.Right); await Task.Delay(500);
            Move(Direction.Down); await Task.Delay(400);
            StEditText("Playrail 示例文字 123", _ => { });
            await Task.Delay(900);
            await Still("stedit");
            StEditEnd(false); await Task.Delay(400);
            if (_stZone == 1) { Back(); await Task.Delay(400); }
            // 添加游戏
            await LgRefresh();
            AgOpenNew(Program.Args.FirstOrDefault(a => a.StartsWith("--exe="))?[6..] ?? @"C:\Windows\notepad.exe");
            await Task.Delay(9000);
            await Still("add-match");
            Activate(); await Task.Delay(9000);
            await Still("add-art");
            PadX(); await Task.Delay(1200);
            await Still("add-category");
            for (int i = 0; i < 4 && _agDraft != null; i++) { Back(); await Task.Delay(600); }
            // 编辑本地游戏
            if (LgGames().FirstOrDefault() is { } g)
            {
                AgOpenEdit(g); await Task.Delay(6000);
                await Still("edit-art");
                for (int i = 0; i < 4 && _agDraft != null; i++) { Back(); await Task.Delay(600); }
            }
            else Log.Info("recgaps: no local games to edit");
            for (int i = 0; i < 4 && !LsOpenNow; i++) { if (!_ccOpen) break; Back(); await Task.Delay(500); }
            if (LsOpenNow) { PadView(); await Task.Delay(500); }
        }
        catch (Exception ex) { Log.Error("recgaps", ex); }
        if (_cs != null && style != HomeStyle.Row) { SaveUi(_prefs with { Home = style }); CsMorphStyle(); }
        Log.Info("recgaps done");
    }
}
