// 右上下拉面板外观自测（--state=recsidelook，只读）：亮色、暗色各打开一次拍一张，然后关上。不改任何开关和数值；暗色模式最后改回原值。
using ClawLibrary.Engine;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    /// <summary>12-11 实验：右顶栏胶囊本身直接画成快捷面板的大小（--state=recbigcap）。</summary>
    internal static bool RwBigCap;
    internal static Microsoft.UI.Composition.Visual? RwBigCapSrc;
    internal static float RwBigCapBlurDp;
    /// <summary>成就小面板和右上圆按钮提到大玻璃上面（12-11 jinyu 否了：要它们留在底下透出来），默认关。</summary>
    internal static bool RwBigCapLiftUi;
    /// <summary>快捷面板开着：胶囊只画玻璃，时间 / 电量 / Wi-Fi 那一行由面板自己画（能聚焦）。</summary>
    internal static bool RwBigCapBare;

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
                var lifted = new List<(List<Microsoft.UI.Composition.Visual> Group, Microsoft.UI.Composition.ContainerVisual Parent, Microsoft.UI.Composition.Visual? Prev)>();
                if (_cs?.Page is { Rw: { } rwb } pgb)
                {
                    // 12-11 jinyu「得把右顶栏提到最顶层去看」：胶囊和它的焦点框挪到整个首页最上面（卡片之上），玻璃取整页画面（含卡片）
                    top = G.Container(relative: false);
                    top.Size = new System.Numerics.Vector2(CsW, CsH);
                    _cs.Root.Children.InsertAtTop(top);
                    foreach (var v in new Microsoft.UI.Composition.Visual[] { rwb.PanelR, rwb.RGlow, rwb.RLine, rwb.RRim }) { (v.Parent as Microsoft.UI.Composition.ContainerVisual)?.Children.Remove(v); top.Children.InsertAtTop(v); }
                    RwBigCapSrc = pgb.Root;
                    // 12-11 jinyu「要记得显示成就，icon」：成就小面板和右上那排圆按钮（连同各自的玻璃底）再提到胶囊上面，不被模糊
                    var up = new List<Microsoft.UI.Composition.SpriteVisual>();
                    if (RwBigCapLiftUi) {
                    if (_ri.TryGetValue(pgb, out var ri)) up.Add(ri.Ach);
                    if (_cg.TryGetValue(pgb, out var cg)) up.AddRange(new[] { cg.Dl, cg.Dice, cg.Sort, cg.Filter });
                    }
                    foreach (var v in up)
                    {
                        if (v.Parent is not Microsoft.UI.Composition.ContainerVisual par) continue;
                        var mine = new HashSet<Microsoft.UI.Composition.Visual> { v };
                        if (_glass.TryGetValue(v, out var gl)) { mine.Add(gl.Wall); mine.Add(gl.Video); if (gl.Live != null) mine.Add(gl.Live.Root); if (gl.Fading != null) mine.Add(gl.Fading); }
                        var kids = par.Children.ToList();
                        var group = kids.Where(mine.Contains).ToList();
                        int first = kids.IndexOf(group[0]);
                        Microsoft.UI.Composition.Visual? prev = null;
                        for (int i = first - 1; i >= 0; i--) if (!mine.Contains(kids[i])) { prev = kids[i]; break; }
                        foreach (var x in group) { par.Children.Remove(x); top.Children.InsertAtTop(x); }
                        lifted.Add((group, par, prev));
                    }
                }
                RwBigCap = true;
                // 12-11 jinyu「单独展示一下 +2 +4 +6」：同一块胶囊按几档额外模糊各拍一张
                foreach (float xb in new[] { 2f, 4f, 6f })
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
                for (int k = 0; k < lifted.Count; k++)
                {
                    var (group, par, prev) = lifted[k];
                    var after = prev;
                    foreach (var x in group)
                    {
                        top?.Children.Remove(x);
                        if (x.Parent != null) continue; if (after == null) par.Children.InsertAtBottom(x); else if (after.Parent == par) par.Children.InsertAbove(x, after); else par.Children.InsertAtTop(x);
                        after = x;
                    }
                }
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
        RwBigCapSrc = null;
        ApplyCocoonDark(was);
        Log.Info("recbigcap done");
    }

    /// <summary>12-12 封面管理 › 背景截图（--state=recart）：挑一款有动态背景的 Steam 游戏，亮 / 暗各拍一张，帧存 rec/art-{light|dark}。</summary>
    internal async Task RecArtAsync()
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
                if (_cs?.Page is not { } p) break;
                var item = p.Items.FirstOrDefault(x => x.Platform == "steam" && x.Id == "1938090") ?? p.Items.FirstOrDefault(x => x.Platform == "steam" && ClawLibrary.Data.AnimatedCovers.HeroCached(x.Platform, x.Id) != null);
                if (item != null) await ClawLibrary.Data.AnimatedCovers.HeroAsync(item.Platform, item.Id, null);
                if (item == null) { Log.Info("recart: no animated game"); break; }
                RsOpen(item, p, RsEditPage(item, p)); await Task.Delay(1200);
                var art = RaPage(item);
                RsPush(art); await Task.Delay(1200);
                art.Tab?.Invoke(2); RsPaintSoon();
                MarkInput();
                await Task.Delay(14000);
                MarkInput();
                var r = new FrameRecorder { Full = true };
                if (r.Start(HostWindow)) { await Task.Delay(250); await r.StopAndSaveAsync(Path.Combine(dir, "art-" + (dark ? "dark" : "light")), System.Diagnostics.Stopwatch.GetTimestamp()); }
                if (!dark)
                {
                    // 选另一张动图：看转圈和立即生效，拍完恢复原来的选择
                    var old = ClawLibrary.Data.AnimatedCovers.HeroPick(item.Platform, item.Id);
                    art.Move?.Invoke(Direction.Right); art.Move?.Invoke(Direction.Right); RsPaintSoon();
                    await Task.Delay(400);
                    art.Activate?.Invoke(); RsPaintSoon();
                    await Task.Delay(700);
                    var r2 = new FrameRecorder { Full = true };
                    if (r2.Start(HostWindow)) { await Task.Delay(250); await r2.StopAndSaveAsync(Path.Combine(dir, "art-saving"), System.Diagnostics.Stopwatch.GetTimestamp()); }
                    await Task.Delay(12000);
                    var r3 = new FrameRecorder { Full = true };
                    if (r3.Start(HostWindow)) { await Task.Delay(250); await r3.StopAndSaveAsync(Path.Combine(dir, "art-saved"), System.Diagnostics.Stopwatch.GetTimestamp()); }
                    Log.Info($"recart pick {old} -> {ClawLibrary.Data.AnimatedCovers.HeroPick(item.Platform, item.Id)}");
                    ClawLibrary.Data.AnimatedCovers.SetPick(item.Platform, item.Id, old);
                    await ClawLibrary.Data.AnimatedCovers.HeroAsync(item.Platform, item.Id, null);
                }
                RsCloseAll(instant: true);
                await Task.Delay(800);
            }
        }
        catch (Exception ex) { Log.Error("recart", ex); }
        RsCloseAll(instant: true);
        ApplyCocoonDark(was);
        Log.Info("recart done");
    }

    /// <summary>12-12 电量图标逐个状态截图（--state=recbattery）：亮 / 暗各一遍，帧存 rec/bat-{light|dark}-{名字}。</summary>
    internal async Task RecBatteryAsync()
    {
        await Task.Delay(3000);
        string dir = Path.Combine(App.CacheDir, "rec");
        bool was = _prefs.CocoonDark;
        var states = new (string N, ClawLibrary.Data.BatteryState B)[]
        {
            ("100", new(true, 100, false, false)), ("80", new(true, 80, false, false)), ("55", new(true, 55, false, false)), ("35", new(true, 35, false, false)),
            ("20", new(true, 20, false, false)), ("9", new(true, 9, false, false)), ("0", new(true, 0, false, false)),
            ("chg45", new(true, 45, true, true)), ("chg90", new(true, 90, true, true)), ("full", new(true, 100, false, true)),
            ("hold80", new(true, 80, false, true)), ("ac", new(false, 0, false, true)),
        };
        try
        {
            // 屏幕熄了也能拍：离屏把右上胶囊的内容（Wi-Fi · 电量 · 时间）画到一张图上，背景用一亮一暗两种
            if (_cs?.Page is { Rw: { } rw })
            {
                var dev = Microsoft.Graphics.Canvas.CanvasDevice.GetSharedDevice();
                foreach (bool dark in new[] { false, true })
                    foreach (var (n, b) in states)
                    {
                        RbOverride = b;
                        using var rt = new Microsoft.Graphics.Canvas.CanvasRenderTarget(dev, 300, 112, 192);
                        using (var ds = rt.CreateDrawingSession())
                        {
                            using var bg = dark
                                ? new Microsoft.Graphics.Canvas.Brushes.CanvasLinearGradientBrush(dev, Windows.UI.Color.FromArgb(255, 0x1D, 0x2A, 0x44), Windows.UI.Color.FromArgb(255, 0x3B, 0x2E, 0x55)) { StartPoint = new(0, 0), EndPoint = new(300, 112) }
                                : new Microsoft.Graphics.Canvas.Brushes.CanvasLinearGradientBrush(dev, Windows.UI.Color.FromArgb(255, 0xC9, 0xA2, 0x4A), Windows.UI.Color.FromArgb(255, 0xE9, 0xA6, 0xC3)) { StartPoint = new(0, 0), EndPoint = new(300, 112) };
                            ds.FillRectangle(0, 0, 300, 112, bg);
                            ds.FillRoundedRectangle(4, 4, 292, 104, 36, 36, Windows.UI.Color.FromArgb(46, 255, 255, 255));
                            ds.DrawRoundedRectangle(4, 4, 292, 104, 36, 36, Windows.UI.Color.FromArgb(97, 255, 255, 255), 1);
                            ds.Transform = System.Numerics.Matrix3x2.CreateTranslation(-1530, -23);
                            RwDrawRight(ds, rw, 0, "12:54", "上午", Windows.UI.Color.FromArgb(255, 0xF6, 0xF7, 0xFA));
                        }
                        Directory.CreateDirectory(dir);
                        await rt.SaveAsync(Path.Combine(dir, "batoff-" + (dark ? "dark" : "light") + "-" + n + ".png"));
                    }
            }
        }
        catch (Exception ex) { Log.Error("recbattery", ex); }
        RbOverride = null;
        ApplyCocoonDark(was);
        if (_cs?.Page is { Rw: not null } pg3) RwPaintPanels(pg3);
        Log.Info("recbattery done");
    }

    /// <summary>12-12 快捷面板开 / 关动画录屏（--state=recsideoc）：开两次、关两次，帧存 rec/oc-open1|close1|open2|close2。</summary>
    internal async Task RecSideOcAsync()
    {
        await Task.Delay(3000);
        _spDry = true;
        string dir = Path.Combine(App.CacheDir, "rec");
        async Task Rec(string name, Action act, int tail)
        {
            var r = new FrameRecorder();
            if (!r.Start(HostWindow)) { act(); await Task.Delay(tail); return; }
            long m = System.Diagnostics.Stopwatch.GetTimestamp();
            await Task.Delay(80);
            act();
            await Task.Delay(tail);
            Log.Info($"recsideoc {name}: {await r.StopAndSaveAsync(Path.Combine(dir, "oc-" + name), m)} frames, max gap {r.MaxGapMs:0} ms");
        }
        try
        {
            for (int i = 1; i <= 2; i++)
            {
                await Rec("open" + i, PadRT, 700);
                await Task.Delay(800);
                await Rec("close" + i, Back, 600);
                await Task.Delay(1200);
            }
        }
        catch (Exception ex) { Log.Error("recsideoc", ex); }
        Log.Info("recsideoc done");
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
