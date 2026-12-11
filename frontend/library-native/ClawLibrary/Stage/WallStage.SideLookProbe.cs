// 右上下拉面板外观自测（--state=recsidelook，只读）：亮色、暗色各打开一次拍一张，然后关上。不改任何开关和数值；暗色模式最后改回原值。
using ClawLibrary.Engine;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    /// <summary>12-11 实验：右顶栏胶囊本身直接画成快捷面板的大小（--state=recbigcap）。</summary>
    internal static bool RwBigCap;
    internal static Microsoft.UI.Composition.Visual? RwBigCapSrc;
    internal static float RwBigCapBlurDp;

    internal async Task RecBigCapAsync()
    {
        await Task.Delay(3000);
        string dir = Path.Combine(App.CacheDir, "rec");
        bool was = _prefs.CocoonDark;
        try
        {
            foreach (bool dark in new[] { false, true })
            {
                ApplyCocoonDark(dark);
                await Task.Delay(800);
                Microsoft.UI.Composition.ContainerVisual? top = null;
                if (_cs?.Page is { Rw: { } rwb } pgb)
                {
                    // 12-11 jinyu「得把右顶栏提到最顶层去看」：胶囊和它的焦点框挪到整个首页最上面（卡片、按钮之上），玻璃取整页画面（含卡片）
                    top = G.Container(relative: false);
                    top.Size = new System.Numerics.Vector2(CsW, CsH);
                    _cs.Root.Children.InsertAtTop(top);
                    foreach (var v in new Microsoft.UI.Composition.Visual[] { rwb.PanelR, rwb.RGlow, rwb.RLine, rwb.RRim }) { (v.Parent as Microsoft.UI.Composition.ContainerVisual)?.Children.Remove(v); top.Children.InsertAtTop(v); }
                    RwBigCapSrc = pgb.Root;
                }
                RwBigCap = true;
                // 12-11 jinyu「在这个基础上加一些模糊」：同一块胶囊按几档额外模糊各拍一张（0 = 原参数）
                foreach (float xb in new[] { 0f, 6f, 12f, 20f })
                {
                    RwBigCapBlurDp = xb;
                    if (_cs?.Page is { Rw: not null } pg) RwPaintPanels(pg);
                    await Task.Delay(1500);
                    var r = new FrameRecorder { Full = true };
                    if (r.Start(HostWindow)) { await Task.Delay(250); Log.Info($"recbigcap {dark} blur {xb}: {await r.StopAndSaveAsync(Path.Combine(dir, "bigcap-" + (dark ? "dark" : "light") + "-b" + xb), System.Diagnostics.Stopwatch.GetTimestamp())} frames"); }
                }
                RwBigCapBlurDp = 0;
                RwBigCap = false;
                RwBigCapSrc = null;
                if (_cs?.Page is { Rw: { } rwr })
                {
                    Microsoft.UI.Composition.Visual after = rwr.PanelL;
                    foreach (var v in new Microsoft.UI.Composition.Visual[] { rwr.PanelR, rwr.RGlow, rwr.RLine, rwr.RRim }) { (v.Parent as Microsoft.UI.Composition.ContainerVisual)?.Children.Remove(v); rwr.Ui.Children.InsertAbove(v, after); after = v; }
                }
                if (_cs?.Page is { Rw: not null } pg2) RwPaintPanels(pg2);
                if (top != null) { _cs?.Root.Children.Remove(top); top.Dispose(); }
                await Task.Delay(1000);
            }
        }
        catch (Exception ex) { Log.Error("recbigcap", ex); }
        RwBigCap = false;
        ApplyCocoonDark(was);
        Log.Info("recbigcap done");
    }

    internal async Task RecSideLookAsync()
    {
        await Task.Delay(3000);
        string dir = Path.Combine(App.CacheDir, "rec");
        bool was = _prefs.CocoonDark;
        try
        {
            foreach (bool dark in new[] { false, true })
            {
                ApplyCocoonDark(dark);
                await Task.Delay(800);
                PadRT();
                await Task.Delay(1500);
                var r = new FrameRecorder { Full = true };
                if (r.Start(HostWindow)) { await Task.Delay(250); Log.Info($"recsidelook {dark}: {await r.StopAndSaveAsync(Path.Combine(dir, "sidelook-" + (dark ? "dark" : "light")), System.Diagnostics.Stopwatch.GetTimestamp())} frames"); }
                Back();
                await Task.Delay(1000);
            }
        }
        catch (Exception ex) { Log.Error("recsidelook", ex); }
        ApplyCocoonDark(was);
        Log.Info("recsidelook done");
    }
}
