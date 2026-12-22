// 12-18 jinyu：首页背景直接用 Wallpaper Engine 在桌面上实时画的画面（场景 / 网页 / 视频都一样会动），不再自己渲染一遍。
//   WE 把壁纸画在 Progman 下 WorkerW 里的一个子窗口（类名 WPE…）上，这里用 Windows.Graphics.Capture 抓这个窗口，
//   每来一帧就拷进首页视频层那张面（和视频背景共用 RwVideoState：同一个挂载、首帧、暂停、玻璃取样）。
//   12-18 实测：系统只肯抓顶层窗口，WE 那个是子窗口抓不了 → 改抓整个桌面（Progman），抓的时候把桌面图标那层藏掉，游戏库不在前台就还原。
//   WE 默认「其他程序全屏时暂停」，游戏库全屏盖上去它就停了，抓到的是不动的一帧：
//   需要在 WE 里给 ClawLibrary.exe 加一条「聚焦时 → 继续运行」的程序规则。没加规则时：
//   视频壁纸 2.5 秒内只来一帧 → 当作 WE 被暂停，退回游戏库自己播视频；场景就停在那一帧（比 160 px 的预览图清楚）。
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Composition;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    internal sealed class WeCapture : IDisposable
    {
        public required GraphicsCaptureItem Item;
        public required Direct3D11CaptureFramePool Pool;
        public required GraphicsCaptureSession Session;
        public int Frames;
        /// <summary>WE 窗口是子窗口抓不了，改抓整个桌面（Progman）：抓的时候把桌面图标藏起来。</summary>
        public bool Desktop;
        public long Start = Environment.TickCount64;
        public void Dispose()
        {
            try { Session.Dispose(); } catch { }
            try { Pool.Dispose(); } catch { }
        }
    }

    /// <summary>抓不了的 WE 窗口（建不出抓取项）。</summary>
    private readonly HashSet<nint> _weLiveBad = new();
    /// <summary>视频壁纸时 WE 被暂停了（只来一帧）：这个窗口先不抓，游戏库自己播；WE 设置变了再试。</summary>
    private nint _weLiveStale;

    /// <summary>该不该抓 WE 的实时画面：WE 的渲染窗口在、能抓、没被判成暂停。</summary>
    private nint WeLiveWindow(WallpaperEngineSource.Wall we)
    {
        if (Reduced) return 0;
        nint h = WallpaperEngineSource.RenderWindow();
        if (h == 0 || _weLiveBad.Contains(h)) return 0;
        if (we.Video && h == _weLiveStale) return 0;
        return h;
    }

    private RwVideoState? RwLiveOpen(nint hwnd, bool videoWall)
    {
        string key = $"live:{hwnd}";
        if (_rwVideo is { Disposed: false } v && v.Path == key) return v;
        RwVideoClose();
        GraphicsCaptureItem? item = null;
        try { item = GraphicsCaptureItem.TryCreateFromWindowId(new Windows.UI.WindowId { Value = (ulong)hwnd }); }
        catch (Exception ex) { Log.Warn($"wallpaper engine live: {ex.Message}"); }
        bool desktop = false;
        if (item == null)
        {
            // 12-18：WE 的渲染窗口是 Progman 下的子窗口，系统只肯抓顶层窗口 → 抓整个桌面，抓的时候藏掉桌面图标
            try { item = GraphicsCaptureItem.TryCreateFromWindowId(new Windows.UI.WindowId { Value = (ulong)WallpaperEngineSource.Desktop() }); } catch { }
            desktop = item != null && WallpaperEngineSource.DesktopIcons() != 0;
            if (!desktop) item = null;
        }
        if (item == null) { _weLiveBad.Add(hwnd); Log.Warn($"wallpaper engine live: cannot capture window {hwnd}"); return null; }
        var dev = G.Device;
        var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(dev, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, item.Size);
        var session = pool.CreateCaptureSession(item);
        try { session.IsCursorCaptureEnabled = false; } catch { }
        try { session.IsBorderRequired = false; } catch { }
        var sprite = G.Sprite(G.C.CreateSurfaceBrush(), relative: false);
        sprite.Size = new System.Numerics.Vector2(CsW, CsH);
        var st = new RwVideoState { Path = key, Sprite = sprite };
        st.Cap = new WeCapture { Item = item, Pool = pool, Session = session, Desktop = desktop };
        if (desktop && _windowActive) WeIcons(hide: true);
        pool.FrameArrived += (p, _) => RwVideoSchedule(st, () => RwLiveFrame(st, p));   // 界面线程上取帧画（见 RwVideoSchedule）
        item.Closed += (_, _) => { Log.Info("wallpaper engine live: window closed"); WeKick(500); };
        _rwVideo = st;
        session.StartCapture();
        Log.Info($"wallpaper engine live open {hwnd} {item.Size.Width}x{item.Size.Height}{(desktop ? " via desktop" : "")}");
        if (videoWall)
            After(2500, () =>
            {
                if (st.Disposed || _rwVideo != st || st.Cap is not { } c || c.Frames > 1) return;
                Log.Info($"wallpaper engine live: {c.Frames} frame(s) in 2.5 s, WE paused → play the video ourselves");
                _weLiveStale = hwnd;
                RwBgRecheck();
            });
        return st;
    }

    private void RwLiveFrame(RwVideoState st, Direct3D11CaptureFramePool pool)
    {
        using var f = pool.TryGetNextFrame();
        if (f == null || st.Disposed || st.Cap is not { } cap) return;
        cap.Frames++;
        if (cap.Desktop && (!_weIconsHidden || Environment.TickCount64 - _weIconsHiddenAt < 40)) return;   // 图标还没藏掉的帧不要
        if (st.Paused && st.First.Task.IsCompleted) return;   // 看不到：帧照收（不收会堵住），不画
        try
        {
            var dev = G.Device;
            using var src = CanvasBitmap.CreateFromDirect3D11Surface(dev, f.Surface);
            var sz = src.SizeInPixels;
            if (sz.Width == 0 || sz.Height == 0) return;
            float k = Math.Min(1f, 1920f / sz.Width);
            int fw = Math.Max(2, (int)(sz.Width * k)), fh = Math.Max(2, (int)(sz.Height * k));
            lock (st)
            {
                if (st.Disposed) return;
                if (!st.First.Task.IsCompleted)
                {
                    // 首帧留一份（磨砂玻璃 / 网格页的压暗版用）；之后每帧直接画进首页那张面，不再中转
                    var copy = new CanvasRenderTarget(dev, fw, fh, 96);
                    using (var ds = copy.CreateDrawingSession()) ds.DrawImage(src, new Windows.Foundation.Rect(0, 0, fw, fh), src.Bounds);
                    if (!st.First.TrySetResult(copy)) copy.Dispose();
                }
                if (st.Surf != null && st.Pw > 0)
                {
                    using var ds = CanvasComposition.CreateDrawingSession(st.Surf);
                    var b = src.Bounds;
                    double cover = Math.Max(st.Pw / b.Width, st.Ph / b.Height);
                    ds.DrawImage(src, new Windows.Foundation.Rect((st.Pw - b.Width * cover) / 2, (st.Ph - b.Height * cover) / 2, b.Width * cover, b.Height * cover), b, 1, CanvasImageInterpolation.Linear);
                }
            }
        }
        catch (Exception ex) { Log.Warn($"wallpaper engine live frame: {ex.Message}"); }
    }

    // ---------------- 桌面图标（抓整个桌面时藏起来） ----------------

    private bool _weIconsHidden, _weIconsExitHook;
    private long _weIconsHiddenAt;
    private static string IconsMarker => Path.Combine(App.CacheDir, "we-icons-hidden");

    /// <summary>藏 / 还原桌面图标。只还原自己藏的；用户本来就关了图标的不动。藏着时留一个标记文件，游戏库被强关也能在下次启动时还原。</summary>
    private void WeIcons(bool hide)
    {
        if (hide && (nint)GetForegroundWindow() != WinRT.Interop.WindowNative.GetWindowHandle(_window)) hide = false;   // 不在前台（显示桌面等）就别藏
        if (hide == _weIconsHidden) return;
        nint dv = WallpaperEngineSource.DesktopIcons();
        if (dv == 0) return;
        if (hide && !WallpaperEngineSource.Visible(dv)) return;
        WallpaperEngineSource.Show(dv, !hide);
        _weIconsHidden = hide;
        if (hide) _weIconsHiddenAt = Environment.TickCount64;
        try { if (hide) File.WriteAllText(IconsMarker, ""); else File.Delete(IconsMarker); } catch { }
        if (hide && !_weIconsExitHook)
        {
            _weIconsExitHook = true;
            AppDomain.CurrentDomain.ProcessExit += (_, _) => { if (_weIconsHidden) WallpaperEngineSource.Show(WallpaperEngineSource.DesktopIcons(), true); if (_weCtlLast == "play") WeControlNow("pause"); };
        }
    }

    /// <summary>启动时：上次藏了图标没还原（被强关）就还原。</summary>
    private void WeIconsRecover()
    {
        try
        {
            if (_weIconsHidden || !File.Exists(IconsMarker)) return;   // 这次已经藏了（首页先建好）：不是上次留下的
            WallpaperEngineSource.Show(WallpaperEngineSource.DesktopIcons(), true);
            File.Delete(IconsMarker);
            Log.Info("desktop icons restored (left hidden last time)");
        }
        catch { }
    }
}
