// 添加 / 重新识别游戏实拍（--state=recadd）：只看不存——确认页、整个文件夹都不按 Y，最后 B 一路退出。
// 选程序（根 / D:\gal）→ 识别中 → 确认 → 封面 → 选匹配（末世孤雄1）→ 整个文件夹（识别到一半）→ 编辑一款本地游戏 → 封面管理 → 重新识别。
// 帧存 %LOCALAPPDATA%\ClawLibrary\rec\add-*。--galdir= 改游戏文件夹（默认 D:\gal）。
using ClawLibrary.Engine;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    internal async Task RecAddAsync()
    {
        await Task.Delay(2500);
        var style = _prefs.Home;
        string dir = Path.Combine(App.CacheDir, "rec");
        string gal = Program.Args.FirstOrDefault(a => a.StartsWith("--galdir="))?[9..] ?? @"D:\gal";
        async Task Still(string name)
        {
            await Task.Delay(500);
            var r = new FrameRecorder { Full = true };
            if (!r.Start(HostWindow)) return;
            await Task.Delay(200);
            Log.Info($"recadd {name}: {await r.StopAndSaveAsync(Path.Combine(dir, "add-" + name), System.Diagnostics.Stopwatch.GetTimestamp())} frames");
        }
        async Task UntilTop(string title, int ms)
        {
            for (int t = 0; t < ms; t += 250) { if (_rs is { } rs && rs.Stack.Count > 0 && rs.Stack[^1].Title == title) return; await Task.Delay(250); }
            Log.Info($"recadd: timeout waiting for {title}");
        }
        string? FirstExe(string sub) => Directory.Exists(Path.Combine(gal, sub)) ? Directory.EnumerateFiles(Path.Combine(gal, sub), "*.exe", SearchOption.AllDirectories).OrderByDescending(f => new FileInfo(f).Length).FirstOrDefault() : null;
        try
        {
            if (_cs != null && _prefs.Home != HomeStyle.Row) { SaveUi(_prefs with { Home = HomeStyle.Row }); CsMorphStyle(); await Task.Delay(1500); }
            await LgRefresh();
            if (!CaOpenSheet(CaBrowsePage(null))) throw new InvalidOperationException("no row page");
            await Task.Delay(1200);
            await Still("browse-root");
            RsPush(CaBrowsePage(gal)); await Task.Delay(1500);
            await Still("browse-gal");
            // 单个：甜蜜女友+（没加过的话）
            if (FirstExe("甜蜜女友+") is { } exe1)
            {
                CaStartSingle(exe1);
                await Task.Delay(1800);
                await Still("identify");
                await UntilTop("添加游戏", 40000);
                await Task.Delay(2500);   // 等图下来
                await Still("confirm");
                if (_rs?.Stack[^1].Paint != null)
                {
                    for (int i = 0; i < 2; i++) { Move(Direction.Down); await Task.Delay(250); }
                    Activate(); await Task.Delay(3000);
                    await Still("art");
                    Back(); await Task.Delay(600);
                }
                Back(); await Task.Delay(800);   // 确认页 B 退回选程序（不保存）
            }
            if (FirstExe("【PC】末世孤雄1") is { } exe2)
            {
                CaStartSingle(exe2);
                await UntilTop("选择匹配", 40000);
                await Task.Delay(2000);
                await Still("match");
                Back(); await Task.Delay(800);
            }
            CaStartBatch(gal);
            await Task.Delay(30000);
            await Still("batch");
            RsCloseAll(instant: true);
            await Task.Delay(800);
            // 编辑一款本地游戏
            var item = CsList(3).FirstOrDefault(x => x.Platform == "local");
            if (item != null && _cs?.Page is { } p)
            {
                RsOpen(item, p, RsEditPage(item, p)); await Task.Delay(1200);
                await Still("edit");
                RsPush(RaPage(item)); await Task.Delay(1500);
                Activate(); await Task.Delay(6000);
                await Still("edit-art");
                Back(); await Task.Delay(600);
                CaRescrape(item);
                await UntilTop("重新识别", 40000);
                await Task.Delay(2500);
                await Still("rescrape");
                RsCloseAll(instant: true);
            }
            else Log.Info("recadd: no local game");
        }
        catch (Exception ex) { Log.Error("recadd", ex); }
        RsCloseAll(instant: true);
        if (_cs != null && style != HomeStyle.Row) { SaveUi(_prefs with { Home = style }); CsMorphStyle(); }
        Log.Info("recadd done");
    }
}
