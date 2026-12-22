// 首页顶栏的蓝牙图标（12-22 jinyu：做成全套）。和 Wi-Fi / 电量同一种贴纸画法，都是 36 高（62–98）：
//   开着没连 = 灰色符文；刚连上 = 符文两侧的点轮流亮 1.6 s；连着 = 换成设备图标（耳机 / 音箱 / 手柄 / 键盘 / 鼠标 / 手机），
//   认不出种类的 = 蓝色符文 + 两侧两个点。
using System.Numerics;
using ClawLibrary.Data;
using ClawLibrary.Engine;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Geometry;
using Windows.UI;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private const int RwBtSteps = 8, RwBtStepMs = 200;
    /// <summary>刚连上的动效走到第几拍；-1 = 没在播。</summary>
    private int _rwBtPhase = -1;
    /// <summary>自测用（--state=recbt）：替代真实状态。</summary>
    private BtIcon? _rwBtFake;

    /// <summary>从「没连」变成「连着」时播一次；Windows 不告诉应用「正在连接」，能读到的只有连上那一刻。</summary>
    private void RwBtChanged(BtIcon old, BtIcon now)
    {
        if (now < BtIcon.Connected) { _rwBtPhase = -1; return; }
        if (old != BtIcon.Idle || _rwBtPhase >= 0) return;
        _rwBtPhase = 0;
        void Step()
        {
            if (_rwBtPhase < 0 || _servicesDisposed) return;
            _rwBtPhase = _rwBtPhase + 1 >= RwBtSteps ? -1 : _rwBtPhase + 1;
            if (_cs?.Page is { Rw: { Disposed: false, Sharp: not null } rw } page)
                try { if (RwStatusKey(rw) != rw.Drawn) RwPaintPanels(page); }
                catch (Exception ex) { Log.Error("row bluetooth", ex); rw.Drawn = ""; }
            if (_rwBtPhase >= 0) After(RwBtStepMs, Step);
        }
        After(RwBtStepMs, Step);
    }

    private static CanvasGeometry RwBtRune(CanvasDevice dev, float cx)
    {
        const float top = 62, bot = 98, hw = 8.5f;
        using var pb = new CanvasPathBuilder(dev);
        pb.BeginFigure(cx - hw, top + 9.5f);
        pb.AddLine(cx + hw, bot - 9.5f);
        pb.AddLine(cx, bot);
        pb.AddLine(cx, top);
        pb.AddLine(cx + hw, top + 9.5f);
        pb.AddLine(cx - hw, bot - 9.5f);
        pb.EndFigure(CanvasFigureLoop.Open);
        using var rune = CanvasGeometry.CreatePath(pb);
        using var st = new CanvasStrokeStyle { StartCap = CanvasCapStyle.Round, EndCap = CanvasCapStyle.Round, LineJoin = CanvasLineJoin.Round };
        return rune.Stroke(4.6f, st);
    }

    /// <summary>left = 固定位置（RwBtSlot）的左边缘，图标在里面居中。</summary>
    private static void RwDrawBt(CanvasDrawingSession ds, BtIcon kind, int phase, float left)
    {
        if (kind == BtIcon.Off) return;
        var dev = ds.Device;
        bool linking = phase >= 0;
        float cx = left + RwBtSlot / 2, cy = 80;
        CanvasLinearGradientBrush Grad(bool blue) => blue
            ? new(dev, Color.FromArgb(255, 0x8C, 0xC9, 0xF9), Color.FromArgb(255, 0x5B, 0xA3, 0xFF)) { StartPoint = new Vector2(0, 62), EndPoint = new Vector2(0, 98) }
            : new(dev, Color.FromArgb(255, 0xC6, 0xC8, 0xD0), Color.FromArgb(255, 0xA4, 0xA7, 0xB2)) { StartPoint = new Vector2(0, 62), EndPoint = new Vector2(0, 98) };
        using var blue = Grad(true);
        using var gray = Grad(false);

        if (linking || kind is BtIcon.Idle or BtIcon.Connected)
        {
            using var rune = RwBtRune(dev, cx);
            if (kind == BtIcon.Idle && !linking) { RwSticker(ds, rune, 10); ds.FillGeometry(rune, gray); return; }
            using var dl = CanvasGeometry.CreateCircle(dev, cx - 15.8f, cy, 3.4f);
            using var dr = CanvasGeometry.CreateCircle(dev, cx + 15.8f, cy, 3.4f);
            using var a = rune.CombineWith(dl, Matrix3x2.Identity, CanvasGeometryCombine.Union);
            using var all = a.CombineWith(dr, Matrix3x2.Identity, CanvasGeometryCombine.Union);
            RwSticker(ds, all, 10);
            ds.FillGeometry(rune, blue);
            ds.FillGeometry(dl, !linking || phase % 2 == 0 ? blue : gray);
            ds.FillGeometry(dr, !linking || phase % 2 == 1 ? blue : gray);
            return;
        }

        // 设备：实心外形做贴纸白边，镂空的细节露出白底
        CanvasGeometry solid;
        var holes = new List<CanvasGeometry>();
        CanvasGeometry RR(float x, float y, float rw, float rh, float r) => CanvasGeometry.CreateRoundedRectangle(dev, cx + x, cy + y, rw, rh, r, r);
        switch (kind)
        {
            case BtIcon.Headphones:
            {
                using var pb = new CanvasPathBuilder(dev);
                pb.BeginFigure(cx - 14, cy + 6);
                pb.AddLine(cx - 14, cy - 1.5f);
                pb.AddArc(new Vector2(cx + 14, cy - 1.5f), 14, 14, 0, CanvasSweepDirection.Clockwise, CanvasArcSize.Large);
                pb.AddLine(cx + 14, cy + 6);
                pb.EndFigure(CanvasFigureLoop.Open);
                using var path = CanvasGeometry.CreatePath(pb);
                using var band = path.Stroke(4.8f);
                using var l = RR(-18, 0, 10.5f, 18, 4.5f);
                using var r = RR(7.5f, 0, 10.5f, 18, 4.5f);
                using var t = band.CombineWith(l, Matrix3x2.Identity, CanvasGeometryCombine.Union);
                solid = t.CombineWith(r, Matrix3x2.Identity, CanvasGeometryCombine.Union);
                break;
            }
            case BtIcon.Speaker:
                solid = RR(-13, -18, 26, 36, 6);
                holes.Add(CanvasGeometry.CreateCircle(dev, cx, cy - 9.5f, 2.8f));
                using (var o = CanvasGeometry.CreateCircle(dev, cx, cy + 5.5f, 7.6f))
                using (var i = CanvasGeometry.CreateCircle(dev, cx, cy + 5.5f, 3.6f))
                    holes.Add(o.CombineWith(i, Matrix3x2.Identity, CanvasGeometryCombine.Exclude));
                break;
            case BtIcon.Gamepad:
            {
                using var pb = new CanvasPathBuilder(dev);
                pb.BeginFigure(cx - 10, cy - 14);
                pb.AddLine(cx + 10, cy - 14);
                pb.AddCubicBezier(new(cx + 17, cy - 14), new(cx + 19, cy - 8), new(cx + 20.5f, cy + 1));
                pb.AddCubicBezier(new(cx + 22, cy + 9), new(cx + 22.5f, cy + 15), new(cx + 17.5f, cy + 15));
                pb.AddCubicBezier(new(cx + 13, cy + 15), new(cx + 11.5f, cy + 7), new(cx + 7, cy + 7));
                pb.AddLine(cx - 7, cy + 7);
                pb.AddCubicBezier(new(cx - 11.5f, cy + 7), new(cx - 13, cy + 15), new(cx - 17.5f, cy + 15));
                pb.AddCubicBezier(new(cx - 22.5f, cy + 15), new(cx - 22, cy + 9), new(cx - 20.5f, cy + 1));
                pb.AddCubicBezier(new(cx - 19, cy - 8), new(cx - 17, cy - 14), new(cx - 10, cy - 14));
                pb.EndFigure(CanvasFigureLoop.Closed);
                solid = CanvasGeometry.CreatePath(pb);
                holes.Add(RR(-15, -5.4f, 11, 3.4f, 1.2f));
                holes.Add(RR(-11.2f, -9.2f, 3.4f, 11, 1.2f));
                holes.Add(CanvasGeometry.CreateCircle(dev, cx + 7, cy - 1.2f, 2.3f));
                holes.Add(CanvasGeometry.CreateCircle(dev, cx + 12, cy - 6.2f, 2.3f));
                break;
            }
            case BtIcon.Keyboard:
                solid = RR(-22, -14, 44, 28, 6);
                for (int row = 0; row < 2; row++)
                    for (int k = 0; k < 5; k++) holes.Add(RR(-16.8f + k * 7.4f, -9 + row * 7, 4, 4, 1.2f));
                holes.Add(RR(-9.4f, 5.4f, 18.8f, 4, 2));
                break;
            case BtIcon.Mouse:
                solid = RR(-12, -18, 24, 36, 12);
                holes.Add(RR(-2, -11.5f, 4, 9.5f, 2));
                break;
            default:   // 手机
                solid = RR(-11, -18, 22, 36, 5.5f);
                holes.Add(RR(-7, -13, 14, 21, 1.5f));
                holes.Add(RR(-3.5f, 11.6f, 7, 2.6f, 1.3f));
                break;
        }
        // 手柄、键盘比别的宽，收到 39，左右留白才和其他状态接近
        float k0 = kind == BtIcon.Gamepad ? 39 / 43f : kind == BtIcon.Keyboard ? 39 / 44f : 1;
        if (k0 < 1)
        {
            var m = Matrix3x2.CreateScale(k0, new Vector2(cx, cy));
            var s0 = solid; solid = s0.Transform(m); s0.Dispose();
            for (int n = 0; n < holes.Count; n++) { var h0 = holes[n]; holes[n] = h0.Transform(m); h0.Dispose(); }
        }
        using (solid)
        {
            RwSticker(ds, solid, 10);
            ds.FillGeometry(solid, blue);
            foreach (var h in holes) { ds.FillGeometry(h, RwWhite); h.Dispose(); }
        }
    }

    /// <summary>
    /// 自测：把右上顶栏按每种蓝牙状态 × 电量标记 × 时钟宽度画到透明画布上，逐列量看得见的间距写进日志；
    /// 蓝牙各状态另存一张图，最后拍两张真实首页。不改真实状态。
    /// </summary>
    internal async Task RecBtAsync()
    {
        await Task.Delay(4000);
        string dir = Path.Combine(App.CacheDir, "rec", "bt");
        Directory.CreateDirectory(dir);
        var old = RbOverride;
        try
        {
            if (_cs?.Page is not { Rw: { } rw }) throw new InvalidOperationException("no page");
            var bt0 = rw.Bt;
            var bats = new (string Name, BatteryState B)[] { ("bat", new(true, 80, false, false)), ("chg", new(true, 91, true, true)), ("ac", new(false, 0, false, true)) };
            try
            {
                foreach (var k in Enum.GetValues<BtIcon>())
                foreach (var (bn, b) in bats)
                foreach (var clock in new[] { "9:11", "12:58" })
                {
                    rw.Bt = k; RbOverride = b;
                    var lay = RwRightLayout(rw, RwClockWidth(G.Device, clock, "下午")); float left = lay.Left;
                    using var rt = new CanvasRenderTarget(G.Device, 500, 112, 192);
                    using (var ds = rt.CreateDrawingSession())
                    {
                        ds.Clear(Color.FromArgb(0, 0, 0, 0));
                        ds.Transform = Matrix3x2.CreateTranslation(-1390, -23);
                        RwDrawRight(ds, rw, clock, "下午", Color.FromArgb(255, 0xF6, 0xF7, 0xFA));
                    }
                    var px = rt.GetPixelBytes();
                    int W = (int)rt.SizeInPixels.Width, H = (int)rt.SizeInPixels.Height;
                    var runs = new List<(int A, int B)>();
                    for (int x = 0; x < W; x++)
                    {
                        bool hit = false;
                        for (int y = 0; y < H && !hit; y++) hit = px[(y * W + x) * 4 + 3] >= 160;
                        if (!hit) continue;
                        if (runs.Count > 0 && x - runs[^1].B <= 3) runs[^1] = (runs[^1].A, x); else runs.Add((x, x));
                    }
                    int items = k == BtIcon.Off ? 3 : 4;
                    var gaps = Enumerable.Range(1, items - 1).Select(i => ((runs[i].A - runs[i - 1].B - 1) / 2f).ToString("0.0"));
                    string all = string.Join(" ", gaps);
                    Log.Info($"recbt {k} {bn} {clock}: pad {1390 + runs[0].A / 2f - left:0.0} center {(items == 4 ? 1390 + (runs[0].A + runs[0].B + 1) / 4f - (lay.BtX + RwBtSlot / 2) : 0):0.00} gaps {all} pad {RwPanelRRight - 1390 - (runs[^1].B + 1) / 2f:0.0}");
                    if (bn == "bat" && clock == "12:58") await rt.SaveAsync(Path.Combine(dir, (int)k + ".png"));
                }
            }
            finally { rw.Bt = bt0; RbOverride = old; }
            foreach (var k in new[] { BtIcon.Headphones, BtIcon.Idle })
            {
                _rwBtFake = k; await Task.Delay(3600);
                var r = new FrameRecorder { Full = true };
                if (r.Start(HostWindow)) { await Task.Delay(150); await r.StopAndSaveAsync(Path.Combine(App.CacheDir, "rec", "bt-home" + (int)k), System.Diagnostics.Stopwatch.GetTimestamp()); }
            }
        }
        catch (Exception ex) { Log.Warn($"recbt: {ex.Message}"); }
        _rwBtFake = null;
        Log.Info("recbt done");
    }
}
