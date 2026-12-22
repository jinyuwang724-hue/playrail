// 手柄页右上角的连接状态：机身手柄一枚胶囊，外接手柄每只一枚（没有 = 一枚「未连接」）。
// 页面开着时每秒在后台看一眼设备树（Data/PadDevices.cs），变了才重画。只看不能操作，不进焦点。
using System.Numerics;
using ClawLibrary.Data;
using ClawLibrary.Engine;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Composition;
using Windows.UI;
using Colors = Microsoft.UI.Colors;
using Rect = Windows.Foundation.Rect;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private PadStatus? _padStat, _padStatFake;   // Fake：自测用（--state=recpads）
    private int _padStatTicks;
    private bool _padStatBusy;

    private void PadStatPoll()
    {
        _padStatTicks = 0;
        if (_padStatBusy) return;
        _padStatBusy = true;
        var fake = _padStatFake;
        _ = Task.Run(() =>
        {
            PadStatus? s = null;
            try { s = fake ?? PadDevices.Read(); }
            catch (Exception ex) { Log.Error("pad status", ex); }
            _dq.TryEnqueue(() =>
            {
                _padStatBusy = false;
                if (s == null || s.Key == _padStat?.Key) return;
                _padStat = s;
                Log.Info($"pads: {s.Key}");
                if (CgpActive && _cgp is { } v && v.Root.IsVisible) CgpPaintPads(v);
            });
        });
    }

    private void CgpPaintPads(CgpView v)
    {
        string key = $"{_padStat?.Key}|{CsRaster}|{CocoonThemeStamp}";
        if (v.PadsKey == key) return;
        v.PadsKey = key;
        const float h = 74, gap = 16, pad = 20, x0 = CpListX - pad, y0 = 36 - pad;
        using var ds = CanvasComposition.CreateDrawingSession(CpSurf(ref v.PadsS, v.Pads, x0, y0, CpListW + pad * 2, h + pad * 2));
        ds.Clear(Colors.Transparent);
        if (_padStat is not { } st) return;
        ds.Transform = Matrix3x2.CreateTranslation(-x0, -y0) * Matrix3x2.CreateScale(CsRaster);
        ds.Antialiasing = CanvasAntialiasing.Antialiased;

        var chips = new List<(string Name, string State, bool On)> { ("内置手柄", st.BuiltIn ? "已连接" : "未连接", st.BuiltIn) };
        if (st.External.Length == 0) chips.Add(("外接手柄", "未连接", false));
        else if (st.External.Length <= 2) foreach (var p in st.External) chips.Add((p.Name, (p.Bluetooth ? "蓝牙" : "USB") + (st.External.Length > 1 ? "" : p.Bluetooth ? "已连接" : " 已连接"), true));
        else chips.Add(("外接手柄", $"已连接 {st.External.Length} 个", true));

        // 右对齐；名字太长时外接的几枚平分剩下的宽度，名字截短
        const float left = 86, mid = 16, right = 30;
        float Fixed(string state) => left + mid + CpTextW(ds, state, 26) + right;
        float first = Fixed(chips[0].State) + CpTextW(ds, chips[0].Name, 28);
        float each = (CpListW - first - gap * (chips.Count - 1)) / (chips.Count - 1);
        float x = CpListX + CpListW;
        for (int i = chips.Count - 1; i >= 0; i--)
        {
            var (name, state, on) = chips[i];
            float fix = Fixed(state), nw = CpTextW(ds, name, 28);
            if (i > 0) nw = Math.Min(nw, each - fix);
            float w = fix + nw;
            x -= w;
            CpCard(ds, x, 36, w, h, null, h / 2);
            CgpDrawCatIcon(ds, "pad", x + 50, 36 + h / 2, on ? RmInk : RsSub);
            using (var nf = new CanvasTextFormat { FontFamily = RmFont(name), FontSize = 28, FontWeight = RsWt(name, 500), VerticalAlignment = CanvasVerticalAlignment.Center, WordWrapping = CanvasWordWrapping.NoWrap, TrimmingGranularity = CanvasTextTrimmingGranularity.Character, TrimmingSign = CanvasTrimmingSign.Ellipsis })
                ds.DrawText(name, new Rect(x + left, 36, nw + 2, h), on ? RmInk : RsSub, nf);
            using (var sf = new CanvasTextFormat { FontFamily = RmFont(state), FontSize = 26, FontWeight = RsWt(state, 500), VerticalAlignment = CanvasVerticalAlignment.Center, WordWrapping = CanvasWordWrapping.NoWrap })
                ds.DrawText(state, new Rect(x + left + nw + mid, 36, w, h), on ? CpAccentInk : RsSub, sf);
            x -= gap;
        }
    }

    /// <summary>自测：真实状态一张，再换几种假状态各一张。帧存 rec\pads-*。</summary>
    internal async Task RecPadsAsync()
    {
        await Task.Delay(2500);
        string dir = Path.Combine(App.CacheDir, "rec");
        async Task Still(string name)
        {
            await Task.Delay(1500);
            var r = new FrameRecorder { Full = true };
            if (!r.Start(HostWindow)) return;
            await Task.Delay(200);
            Log.Info($"recpads {name}: {await r.StopAndSaveAsync(Path.Combine(dir, "pads-" + name), System.Diagnostics.Stopwatch.GetTimestamp())} frames");
        }
        try
        {
            PadView(); await Task.Delay(900);
            for (int i = 0; i < 7; i++) { Move(Direction.Up); await Task.Delay(110); }
            Move(Direction.Down); await Task.Delay(200);
            if (LsOpenNow) Activate();
            await Task.Delay(1500);
            if (!_gpOpen) throw new InvalidOperationException("gamepad not open");
            await Still("real");
            _padStatFake = new(true, [new("Xbox 手柄", true)]); await Still("bt");
            _padStatFake = new(true, [new("DualSense 手柄", false), new("Nintendo Switch Wireless Pro Controller (Left)", true)]); await Still("two");
            _padStatFake = new(false, [new("A", false), new("B", false), new("C", true)]); await Still("three");
        }
        catch (Exception ex) { Log.Error("recpads", ex); }
        _padStatFake = null;
        Log.Info("recpads done");
    }
}
