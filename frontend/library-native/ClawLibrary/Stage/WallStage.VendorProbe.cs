// 12-15 探针 --state=recvendor：设置 › 禁用第三方软件，把 Intel 驱动与支持助手 解除禁用再禁用，
// 处理中 / 完成两个状态各截一张（rec\vendor-*.png）。会真的启停 Intel DSA 的服务。
using System.Text.Json.Nodes;
using ClawLibrary.Engine;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    internal async Task RecVendorAsync()
    {
        await Task.Delay(3000);
        string dir = Path.Combine(App.CacheDir, "rec");
        Directory.CreateDirectory(dir);
        async Task Shot(string name)
        {
            MarkInput();
            var r = new FrameRecorder { Full = true };
            if (r.Start(HostWindow)) { await Task.Delay(250); await r.StopAndSaveAsync(Path.Combine(dir, name), System.Diagnostics.Stopwatch.GetTimestamp()); }
        }
        _ccLight = true; CpReset(); OpenControlCenter(quiet: true); LtApplyBg(); _lsFrom = "set";
        OpenSettingsPage();
        await Task.Delay(2500);
        await StRefresh();
        var rows = SettingsRows;
        var cs = CpCats(rows);
        int at = cs.FindIndex(c => c.Name == "禁用第三方软件");
        if (at < 0) { Log.Info("recvendor: no category"); return; }
        CpGoCat(rows, cs, at);
        await Task.Delay(700);
        CcActivate();
        await Task.Delay(600);
        const string name = "Intel 驱动与支持助手";
        bool FocusRow() { int i = SettingsRows.FindIndex(r => r.Title == name); if (i < 0) return false; SettingsFocus = i; CpRepaint(); return true; }
        if (!FocusRow()) { Log.Info("recvendor: no row"); return; }
        await Task.Delay(800);
        await Shot("vendor-0-before");
        for (int round = 0; round < 2; round++)
        {
            FocusRow();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            CcActivate();
            await Task.Delay(500);
            FocusRow();
            await Shot($"vendor-{round + 1}a-busy");
            Log.Info($"recvendor round {round}: busy note={SettingsRows.FirstOrDefault(r => r.Title == name)?.Note}");
            while (sw.Elapsed.TotalSeconds < 90 && (_vendorBusy.Count > 0 || _vendorWant.Count > 0)) await Task.Delay(200);
            Log.Info($"recvendor round {round}: done in {sw.ElapsedMilliseconds} ms, note={SettingsRows.FirstOrDefault(r => r.Title == name)?.Note}");
            await Task.Delay(300);
            FocusRow();
            await Shot($"vendor-{round + 1}b-done");
            await Task.Delay(3200);
            FocusRow();
            await Shot($"vendor-{round + 1}c-after");
        }
        Log.Info("recvendor done");
    }
}

public sealed partial class WallStage
{
    /// <summary>--state=recvendorclip：同 recvendor，但把恢复 + 禁用整段连续录下来（只录列表那块，25 帧/秒），做演示动图。</summary>
    internal async Task RecVendorClipAsync()
    {
        await Task.Delay(3000);
        string dir = Path.Combine(App.CacheDir, "rec");
        _ccLight = true; CpReset(); OpenControlCenter(quiet: true); LtApplyBg(); _lsFrom = "set";
        OpenSettingsPage();
        await Task.Delay(2500);
        await StRefresh();
        var rows = SettingsRows;
        var cs = CpCats(rows);
        int at = cs.FindIndex(c => c.Name == "禁用第三方软件");
        if (at < 0) return;
        CpGoCat(rows, cs, at);
        await Task.Delay(700);
        CcActivate();
        await Task.Delay(600);
        const string name = "Intel 驱动与支持助手";
        bool FocusRow() { int i = SettingsRows.FindIndex(r => r.Title == name); if (i < 0) return false; SettingsFocus = i; CpRepaint(); return true; }
        if (!FocusRow()) return;
        await Task.Delay(1000);
        var rec = new FrameRecorder { Full = true, MinGapMs = 38, Crop = new Windows.Foundation.Rect(600, 130, 1300, 530) };
        if (!rec.Start(HostWindow)) return;
        var mark = System.Diagnostics.Stopwatch.GetTimestamp();
        await Task.Delay(800);
        for (int round = 0; round < 2; round++)
        {
            FocusRow();
            CcActivate();
            await Task.Delay(300);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < 60 && (_vendorBusy.Count > 0 || _vendorWant.Count > 0)) { FocusRow(); await Task.Delay(100); }
            await Task.Delay(3400);
            FocusRow();
            await Task.Delay(800);
        }
        int n = await rec.StopAndSaveAsync(Path.Combine(dir, "vendor-clip"), mark);
        Log.Info($"recvendorclip done ({n} frames)");
    }
}
