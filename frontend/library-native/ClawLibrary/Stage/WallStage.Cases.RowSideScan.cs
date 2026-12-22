// 右侧栏 Wi-Fi / 蓝牙二级页的真实搜索（12-22 jinyu：「有实际搜索吗？为什么看不到转圈」）：
// Wi-Fi 打开就 ScanAsync 一次；蓝牙用 DeviceWatcher 搜已配对 + 附近的设备（经典 + 低功耗），初次枚举完或 15 秒后停。
// 标题右边的加载圈（和启动画面同一个，见 WallStage.LaunchCurtain.cs）只在扫描真的在跑时出现，扫完就淡出。
using System.Numerics;
using ClawLibrary.Data;
using ClawLibrary.Engine;
using Windows.Devices.Enumeration;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private const float SpSpinS = 36;
    private Microsoft.UI.Composition.SpriteVisual? _spSpin;
    private SpState? _spSpinOwner;
    private DeviceWatcher? _spBtWatch;
    private int _spBtGen;
    private readonly Dictionary<string, QamWireless.Entry> _spBtDevs = new();
    private string? _spPairing;
    private bool _spBtRepaint;

    /// <summary>标题右边的加载圈：on = 扫描开始，off = 扫描结束（淡出）。</summary>
    private void SpSpinner(SpState sp, bool on)
    {
        if (on)
        {
            if (_spSpin == null || _spSpinOwner != sp)
            {
                _spSpin?.Parent?.Children.Remove(_spSpin);
                _spSpin = G.Sprite(G.C.CreateSurfaceBrush(), relative: false);   // 只当容器用：圈的各片是它的子层
                ((Microsoft.UI.Composition.CompositionSurfaceBrush)_spSpin.Brush).Surface = null;
                _spSpin.Size = new Vector2(SpSpinS, SpSpinS);
                BuildCurtainSpinner(_spSpin, SpSpinS);
                sp.Sub.Children.InsertAtTop(_spSpin);
                _spSpinOwner = sp;
            }
            _spSpin.Offset = new Vector3(SpBX + SpBW - 6 - SpSpinS, SpTileY + 26 - SpSpinS / 2, 0);
            _spSpin.StopAnimation("Opacity");
            if (!_spSpin.IsVisible) { _spSpin.Opacity = 0; _spSpin.IsVisible = true; }
            _spSpin.StartAnimation("Opacity", CsS(1, 160, Engine.Bezier.EaseOut));
            Log.Info($"side panel scan start ({sp.SubPage})");
        }
        else if (_spSpin != null && _spSpinOwner == sp && _spSpin.IsVisible)
        {
            var v = _spSpin;
            v.StartAnimation("Opacity", CsS(0, 200, Engine.Bezier.EaseOut));
            After(220, () => { if (v == _spSpin && v.Opacity < 0.05f) v.IsVisible = false; });
            Log.Info($"side panel scan done ({sp.SubPage})");
        }
    }

    /// <summary>离开蓝牙页 / 关面板：停掉搜索和加载圈。</summary>
    private void SpScanStop(SpState sp)
    {
        _spBtGen++;
        if (_spBtWatch is { } w)
        {
            _spBtWatch = null;
            try { if (w.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted) w.Stop(); } catch { }
        }
        if (_spSpin != null) { _spSpin.StopAnimation("Opacity"); _spSpin.Opacity = 0; _spSpin.IsVisible = false; }
    }

    private async Task SpScanWifiSpin(SpState sp, Func<Task> scan)
    {
        SpSpinner(sp, true);
        try { await scan(); }
        finally { SpSpinner(sp, false); }
    }

    /// <summary>蓝牙搜索：DeviceWatcher 一边找一边往列表里加（≈ 每 250 ms 重画一次），初次枚举完或 15 秒后停。</summary>
    private void SpBtScan(SpState sp)
    {
        SpScanStop(sp);
        if (_spBt != true) return;
        int gen = _spBtGen;
        _spBtDevs.Clear();
        DeviceWatcher w;
        try { w = QamWireless.WatchBluetooth(); }
        catch (Exception ex) { Log.Warn($"side panel bluetooth watch: {ex.Message}"); return; }
        _spBtWatch = w;
        bool Live() => gen == _spBtGen && _sp == sp && sp.SubPage == "bt";
        void Put(DeviceInformation d)
        {
            var e = QamWireless.Bluetooth(d);
            if (string.IsNullOrWhiteSpace(d.Name)) return;
            _dq.TryEnqueue(() => { if (!Live()) return; _spBtDevs[d.Id] = e; SpBtRepaintSoon(sp); });
        }
        var byId = new Dictionary<string, DeviceInformation>();
        w.Added += (_, d) => { lock (byId) byId[d.Id] = d; Put(d); };
        w.Updated += (_, u) =>
        {
            DeviceInformation? d; lock (byId) byId.TryGetValue(u.Id, out d);
            if (d == null) return;
            d.Update(u); Put(d);
        };
        w.Removed += (_, u) => { lock (byId) byId.Remove(u.Id); _dq.TryEnqueue(() => { if (Live() && _spBtDevs.Remove(u.Id)) SpBtRepaintSoon(sp); }); };
        void Done(string why) => _dq.TryEnqueue(() =>
        {
            if (gen != _spBtGen) return;
            try { if (w.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted) w.Stop(); } catch { }
            if (_spBtWatch == w) _spBtWatch = null;
            Log.Info($"side panel bluetooth scan {why}: {_spBtDevs.Count} devices");
            if (Live()) { SpSpinner(sp, false); SpBuildSub(sp); SpPaintSub(sp); }
        });
        w.EnumerationCompleted += (_, _) => Done("complete");
        w.Stopped += (_, _) => Done("stopped");
        After(15000, () => { if (gen == _spBtGen && _spBtWatch == w) Done("timeout"); });
        SpSpinner(sp, true);
        try { w.Start(); }
        catch (Exception ex) { Log.Warn($"side panel bluetooth watch start: {ex.Message}"); Done("failed"); }
    }

    private void SpBtRepaintSoon(SpState sp)
    {
        if (_spBtRepaint) return;
        _spBtRepaint = true;
        After(250, () =>
        {
            _spBtRepaint = false;
            if (_sp == sp && sp.SubPage == "bt") { SpBuildSub(sp); SpPaintSub(sp); }
        });
    }

    /// <summary>列表：连着的在前，然后已配对，最后附近的；同名只留一个（经典 / 低功耗各报一次）。</summary>
    private IEnumerable<QamWireless.Entry> SpBtList() => _spBtDevs.Values
        .OrderByDescending(e => e.Connected).ThenByDescending(e => e.Saved).ThenBy(e => e.Name, StringComparer.CurrentCulture)
        .DistinctBy(e => e.Name);

    private static string SpBtIcon(QamWireless.Entry e) => e.Icon switch
    {
        "controller" => "qam.pad",
        "headphones" or "speaker" => "qam.headphones",
        _ => "qam.bt",
    };

    private string SpBtRight(QamWireless.Entry e) => _spPairing == e.Id ? (e.Saved ? "正在连接…" : "正在配对…") : e.Connected ? "已连接" : e.Saved ? "已配对" : "";

    /// <summary>A：附近的设备 → 配对（要确认 / 显示 PIN 的直接接受，PIN 用提示条显示）；已配对没连的 → 在面板里直接连（Data/BtConnect.cs）。</summary>
    private void SpBtActivate(SpState sp, string rowId)
    {
        var e = _spBtDevs.Values.FirstOrDefault(d => "bt:" + d.Id == rowId);
        if (e == null || e.Connected || _spPairing != null) { Cue(Sfx.Bump); return; }
        if (e.Saved)
        {
            Cue(Sfx.Activate);
            _spPairing = e.Id;
            SpBuildSub(sp); SpPaintSub(sp);
            _ = Task.Run(async () =>
            {
                var r = BtConnect.Result.Failed;
                try { r = await BtConnect.ConnectAsync(e); } catch (Exception ex) { Log.Warn($"side panel bluetooth connect: {ex.Message}"); }
                Log.Info($"side panel bluetooth connect {e.Name}: {r}");
                _dq.TryEnqueue(() =>
                {
                    _spPairing = null;
                    if (r == BtConnect.Result.NeedsDevice) Toast($"「{e.Name}」没有回应：按一下它的电源键或主页键，它会自己连上");
                    else if (r == BtConnect.Result.Failed) Toast($"没有连上「{e.Name}」");
                    if (_sp == sp && sp.SubPage == "bt") SpBtScan(sp);
                });
            });
            return;
        }
        if (e.Device is not { } dev) { Cue(Sfx.Bump); return; }
        Cue(Sfx.Activate);
        _spPairing = e.Id;
        SpBuildSub(sp); SpPaintSub(sp);
        _ = Task.Run(async () =>
        {
            DevicePairingResultStatus st = DevicePairingResultStatus.Failed;
            try
            {
                var custom = dev.Pairing.Custom;
                void Req(DeviceInformationCustomPairing _, DevicePairingRequestedEventArgs a)
                {
                    if (a.PairingKind == DevicePairingKinds.DisplayPin) _dq.TryEnqueue(() => Toast($"在「{e.Name}」上输入 {a.Pin}"));
                    a.Accept();
                }
                custom.PairingRequested += Req;
                try
                {
                    var r = await custom.PairAsync(DevicePairingKinds.ConfirmOnly | DevicePairingKinds.ConfirmPinMatch | DevicePairingKinds.DisplayPin);
                    st = r.Status;
                }
                finally { custom.PairingRequested -= Req; }
            }
            catch (Exception ex) { Log.Warn($"side panel bluetooth pair: {ex.Message}"); }
            Log.Info($"side panel bluetooth pair {e.Name}: {st}");
            _dq.TryEnqueue(() =>
            {
                _spPairing = null;
                if (st is not (DevicePairingResultStatus.Paired or DevicePairingResultStatus.AlreadyPaired)) Toast($"没有配对上「{e.Name}」");
                if (_sp == sp && sp.SubPage == "bt") SpBtScan(sp);
            });
        });
    }

    /// <summary>探针 --state=recscan：打开右侧栏，进 Wi-Fi 页录扫描（转圈出现到淡出），再进蓝牙页录搜索。只读，不连不配对。</summary>
    internal async Task RecScanAsync()
    {
        await Task.Delay(2500);
        string dir = Path.Combine(App.CacheDir, "rec");
        async Task Rec(string name, Func<Task> act, int tail)
        {
            var r = new FrameRecorder();
            if (!r.Start(HostWindow)) { await act(); await Task.Delay(tail); return; }
            long m = System.Diagnostics.Stopwatch.GetTimestamp();
            await Task.Delay(120);
            await act();
            await Task.Delay(tail);
            Log.Info($"recscan {name}: {await r.StopAndSaveAsync(Path.Combine(dir, "scan-" + name), m)} frames");
        }
        try
        {
            PadRT(); await Task.Delay(800);
            Move(Direction.Right); await Task.Delay(150); Move(Direction.Left); await Task.Delay(300);
            await Rec("wifi", () => { Activate(); return Task.CompletedTask; }, 5000);
            Back(); await Task.Delay(500);
            Move(Direction.Right); await Task.Delay(300);
            await Rec("bt", () => { Activate(); return Task.CompletedTask; }, 9000);
            Back(); await Task.Delay(400); PadRT(); await Task.Delay(600);
        }
        catch (Exception ex) { Log.Error("recscan", ex); }
        Log.Info("recscan done");
    }
}
