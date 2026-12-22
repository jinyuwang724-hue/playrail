// 测试用：用 Windows.Graphics.Capture 录本窗口 DWM 合成出来的每一帧（显示器刷新率），半分辨率存 JPEG。
// 用来逐帧检查形变动画（真实速度下的闪烁、跳变），而不是靠截屏工具慢慢截。只由 Bench 的 rec* 状态调用。
using System.Diagnostics;
using Microsoft.Graphics.Canvas;
using Microsoft.UI.Xaml;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;

namespace ClawLibrary.Stage;

public sealed class FrameRecorder
{
    private readonly List<(CanvasRenderTarget rt, long qpc)> _frames = new();
    private readonly object _gate = new();
    private Direct3D11CaptureFramePool? _pool;
    private GraphicsCaptureSession? _session;
    private CanvasDevice _dev = null!;
    private bool _on;
    public long StartQpc;
    /// <summary>原分辨率（看清晰度用）；默认半分辨率。</summary>
    public bool Full;
    /// <summary>只留这块（窗口像素），录长一点的演示用；MinGapMs 跳过太密的帧。</summary>
    public Windows.Foundation.Rect? Crop;
    public double MinGapMs;
    /// <summary>最多留几帧（截静帧用）；0 = 不限。</summary>
    public int MaxFrames;
    private long _keptQpc;

    public static double QpcMs(long qpc) => qpc * 1000.0 / Stopwatch.Frequency;

    /// <summary>录 window 所在的整块显示器。</summary>
    public bool Display;
    /// <summary>只数帧（量帧率用），不拷贝。</summary>
    public bool CountOnly;
    private int _count;
    private long _lastQpc;
    /// <summary>只数帧时顺带记下最长的帧间隔和超过 25 ms 的次数（量卡顿）。</summary>
    public double MaxGapMs, MaxGapAtMs;
    public int LongGaps;
    public readonly List<string> Gaps = new();
    /// <summary>只数帧时每一帧的时间（QPC），一段录像里切几段分别量（不用每段重开录像：开录像本身会让窗口顿一下）。</summary>
    public readonly List<long> Times = new();
    public (double Fps, string Gaps, int Long) Slice(long q0, long q1)
    {
        List<long> t; lock (Times) t = Times.Where(x => x >= q0 && x <= q1).ToList();
        var gs = new List<string>(); int n = 0;
        for (int i = 1; i < t.Count; i++) { double g = QpcMs(t[i] - t[i - 1]); if (g > 25) { n++; gs.Add($"{g:0}@{QpcMs(t[i] - q0):0}"); } }
        return (t.Count / (QpcMs(q1 - q0) / 1000), "[" + string.Join(" ", gs) + "]", n);
    }
    public int StopCount() { _on = false; _session?.Dispose(); _pool?.Dispose(); return _count; }

    public bool Start(Window window)
    {
        try
        {
            _dev = CanvasDevice.GetSharedDevice();
            var item = Display
                ? GraphicsCaptureItem.TryCreateFromDisplayId(new Windows.Graphics.DisplayId { Value = Microsoft.UI.Win32Interop.GetDisplayIdFromMonitor(MonitorFromWindow(WinRT.Interop.WindowNative.GetWindowHandle(window), 2)).Value })
                : GraphicsCaptureItem.TryCreateFromWindowId(new Windows.UI.WindowId { Value = window.AppWindow.Id.Value });
            if (item == null) { Log.Warn("recorder: no capture item"); return false; }
            _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_dev, DirectXPixelFormat.B8G8R8A8UIntNormalized, 3, item.Size);
            _pool.FrameArrived += OnFrame;
            _session = _pool.CreateCaptureSession(item);
            try { _session.IsCursorCaptureEnabled = false; } catch { }
            try { _session.IsBorderRequired = false; } catch { }
            Uncap(_session);
            StartQpc = Stopwatch.GetTimestamp();
            _on = true;
            _session.StartCapture();
            return true;
        }
        catch (Exception ex) { Log.Error("recorder start", ex); return false; }
    }

    /// <summary>
    /// 12-22：系统默认最多每 1/60 秒给一帧，120 Hz 屏上量出来永远封顶 60——放开成每次合成都给。
    /// IGraphicsCaptureSession5.MinUpdateInterval 要 24H2，工程用的 22621 投影里没有，按 vtable 调。
    /// </summary>
    private static unsafe void Uncap(GraphicsCaptureSession session)
    {
        try
        {
            nint unk = ((WinRT.IWinRTObject)session).NativeObject.ThisPtr;
            var iid = new Guid("67C0EA62-1F85-5061-925A-239BE0AC09CB");
            if (System.Runtime.InteropServices.Marshal.QueryInterface(unk, in iid, out nint s5) != 0) { Log.Warn("recorder: capped at 60 (no MinUpdateInterval)"); return; }
            int hr = ((delegate* unmanaged[Stdcall]<nint, long, int>)(*(void***)s5)[7])(s5, 10000);   // 1 ms
            System.Runtime.InteropServices.Marshal.Release(s5);
            if (hr != 0) Log.Warn($"recorder: MinUpdateInterval 0x{hr:X8}");
        }
        catch (Exception ex) { Log.Warn($"recorder uncap: {ex.Message}"); }
    }

    private void OnFrame(Direct3D11CaptureFramePool pool, object _)
    {
        using var frame = pool.TryGetNextFrame();
        if (frame == null || !_on) return;
        if (CountOnly)
        {
            long q = (long)(frame.SystemRelativeTime.TotalSeconds * Stopwatch.Frequency);
            if (_lastQpc != 0) { double g = QpcMs(q - _lastQpc); if (g > MaxGapMs) { MaxGapMs = g; MaxGapAtMs = QpcMs(q - StartQpc); } if (g > 25) { LongGaps++; lock (Gaps) Gaps.Add($"{g:0}@{QpcMs(q - StartQpc):0}"); } }
            _lastQpc = q;
            lock (Times) Times.Add(q);
            Interlocked.Increment(ref _count); return;
        }
        try
        {
            long qpc = (long)(frame.SystemRelativeTime.TotalSeconds * Stopwatch.Frequency);
            if (MaxFrames > 0) lock (_gate) if (_frames.Count >= MaxFrames) return;
            if (MinGapMs > 0 && _keptQpc != 0 && QpcMs(qpc - _keptQpc) < MinGapMs) return;
            _keptQpc = qpc;
            using var bmp = CanvasBitmap.CreateFromDirect3D11Surface(_dev, frame.Surface);
            var sz = bmp.SizeInPixels;
            if (Crop is { } c)
            {
                var cr = new CanvasRenderTarget(_dev, (float)c.Width, (float)c.Height, 96);
                using (var ds = cr.CreateDrawingSession())
                    ds.DrawImage(bmp, new Windows.Foundation.Rect(0, 0, c.Width, c.Height), c);
                lock (_gate) _frames.Add((cr, qpc));
                return;
            }
            uint div = Full ? 1u : 2u;
            var rt = new CanvasRenderTarget(_dev, sz.Width / div, sz.Height / div, 96);
            using (var ds = rt.CreateDrawingSession())
                ds.DrawImage(bmp, new Windows.Foundation.Rect(0, 0, sz.Width / div, sz.Height / div), new Windows.Foundation.Rect(0, 0, sz.Width, sz.Height));
            lock (_gate) _frames.Add((rt, qpc));
        }
        catch (Exception ex) { Log.Error("recorder frame", ex); }
    }

    /// <summary>停下并把帧写到 dir（文件名带相对 marks 的毫秒），返回帧数。</summary>
    public async Task<int> StopAndSaveAsync(string dir, long markQpc)
    {
        _on = false;
        _session?.Dispose();
        _pool?.Dispose();
        Directory.CreateDirectory(dir);
        foreach (var f in Directory.GetFiles(dir)) File.Delete(f);
        List<(CanvasRenderTarget rt, long qpc)> frames;
        lock (_gate) frames = _frames.ToList();
        int i = 0;
        var lines = new List<string>();
        foreach (var (rt, qpc) in frames)
        {
            double ms = QpcMs(qpc - markQpc);
            string name = $"f{i:D3}_{ms:+0000;-0000}ms.jpg";
            await rt.SaveAsync(Path.Combine(dir, Full ? Path.ChangeExtension(name, ".png") : name), Full ? CanvasBitmapFileFormat.Png : CanvasBitmapFileFormat.Jpeg, 0.85f);
            lines.Add($"{i}\t{ms:F1}");
            rt.Dispose();
            i++;
        }
        File.WriteAllLines(Path.Combine(dir, "frames.tsv"), lines);
        return frames.Count;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hwnd, uint flags);
}
