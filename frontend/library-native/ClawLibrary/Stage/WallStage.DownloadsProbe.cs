// 下载页自测（--state=recdl）：首页打开下载页拍一张，往下走几格再拍，B 退出；
// 再给一款没装的 Steam 游戏开安装页拍一张（--dlapp=<appid> 指定，默认第一款没装的）。
// 加 --dlgo 才真的按「安装」（会真的开始下载），之后拍安装页 / 下载页。
using ClawLibrary.Engine;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    internal async Task RecDlAsync()
    {
        await Task.Delay(3000);
        string dir = Path.Combine(App.CacheDir, "rec");
        async Task Still(string name)
        {
            await Task.Delay(500);
            var r = new FrameRecorder { Full = true };
            if (!r.Start(HostWindow)) return;
            await Task.Delay(200);
            Log.Info($"recdl {name}: {await r.StopAndSaveAsync(Path.Combine(dir, "dl-" + name), System.Diagnostics.Stopwatch.GetTimestamp())} frames");
        }
        try
        {
            if (_cs?.Page is not { } p) throw new InvalidOperationException("no page");
            DlOpen(p); await Task.Delay(3000);
            await Still("page");
            Move(Direction.Right); await Task.Delay(300);
            for (int i = 0; i < 4; i++) { Move(Direction.Down); await Task.Delay(300); }
            await Still("down");
            Back(); await Task.Delay(500);   // 右列 → 左列
            for (int i = 0; i < 4; i++) { Move(Direction.Down); await Task.Delay(300); }
            await Still("nav-done");
            Back(); await Task.Delay(900);
            if (Program.Args.Contains("--dlbrowse"))
            {
                // 「浏览未安装的游戏」：跳到全部游戏 › 未安装，拍一张后把筛选还原
                int oldFilter = _prefs.GridFilter, oldTab = _cs!.Tab;
                DlOpen(p); await Task.Delay(2500);
                if (_dl is { } ds0) { ds0.Zone = 1; ds0.SelKey = "idle"; } Activate(); await Task.Delay(2500);
                await Still("browse");
                if (_prefs.GridFilter != oldFilter) SaveUi(_prefs with { GridFilter = oldFilter });
                if (_cs!.Tab != oldTab) CsGoTab(oldTab); else CsRebuild();
                await Task.Delay(1500);
                await Still("restored");
                return;
            }

            string? want = Program.Args.FirstOrDefault(a => a.StartsWith("--dlapp="))?[8..];
            var g = _lib.Games.FirstOrDefault(x => x.Platform == "steam" && !x.Installed && (want == null || x.Id == want));
            if (g == null) throw new InvalidOperationException("no uninstalled steam game " + want);
            Log.Info($"recdl install page {g.Id} {g.Title}");
            DiOpen(g); await Task.Delay(3500);
            await Still("install");
            if (Program.Args.Contains("--dlgo"))
            {
                Activate(); await Task.Delay(1200);
                await Still("starting");
                await Task.Delay(6000);
                await Still("after");
                if (_rs == null) { DlOpen(p); await Task.Delay(3500); }
                await Still("downloading");
                await Task.Delay(5000);
                await Still("downloading2");
            }
            while (_rs != null) { Back(); await Task.Delay(700); }
        }
        catch (Exception ex) { Log.Error("recdl", ex); }
        Log.Info("recdl done");
    }
}
