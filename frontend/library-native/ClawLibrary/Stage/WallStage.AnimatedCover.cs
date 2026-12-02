// 首页（单行 / 网格）焦点卡的动态封面：焦点停 0.35 s 后找这款游戏的动图（Data/AnimatedCovers.cs），
// 后台按卡片放大后的像素大小解出每一帧（WIC 自己把增量帧合成整帧），盖在静态封面上面淡入播放；
// 焦点走开就淡出、停掉、放掉帧。只播焦点那一张——一屏六七张一起播内存和电都吃不消。
// 看不到时不播：窗口在后台 / 进了游戏、控制中心、游戏菜单、二级页开着、「降低动态效果」打开。
using System.Numerics;
using ClawLibrary.Data;
using ClawLibrary.Engine;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Colors = Microsoft.UI.Colors;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private sealed class AnState
    {
        public required CsPage Page;
        public required CsCase Case;
        public required string Key;
        public SpriteVisual? Sprite;
        public CompositionDrawingSurface? Surf;
        public List<(CanvasBitmap Bmp, int Ms)>? Frames;
        public int Frame;
        public DispatcherQueueTimer? Timer;
        public bool Disposed;
        public CancellationTokenSource Cts = new();
    }

    private AnState? _an;
    private int _anSeq;

    /// <summary>焦点换了（CsNoteSpot）：旧的淡出，新的等焦点停稳再找动图。</summary>
    private void AnFollow(CsPage p)
    {
        var c = p.Sel >= 0 && p.Cases.TryGetValue(p.Sel, out var cc) ? cc : null;
        var g = c?.Item;
        string? key = g == null ? null : g.Platform + ":" + g.Id;
        if (_an is { } cur && cur.Case == c && cur.Key == key) return;
        AnStop(fade: true);
        if (c == null || g == null || Reduced) return;
        int seq = ++_anSeq;
        string? sgdb = g.Platform == "steam" ? null : RwMetaOf(g).TryGetValue(LocalScrape.IdKey("sgdb"), out var sg) ? sg : null;
        After(350, () =>
        {
            if (seq != _anSeq || _cs?.Page != p || !p.Cases.TryGetValue(p.Sel, out var now) || now != c) return;
            _ = AnStart(p, c, g, key!, sgdb, seq);
        });
    }

    private async Task AnStart(CsPage p, CsCase c, LibraryItem g, string key, string? sgdb, int seq)
    {
        string? file;
        try { file = await AnimatedCovers.GetAsync(g.Platform, g.Id, sgdb); }
        catch (Exception ex) { Log.Warn($"animated cover {key}: {ex.Message}"); return; }
        if (file == null || seq != _anSeq || _cs?.Page != p) return;
        var st = new AnState { Page = p, Case = c, Key = key };
        _an = st;
        int px = (int)Math.Ceiling(c.Size.X * CsRaster * RwFocus), py = (int)Math.Ceiling(c.Size.Y * CsRaster * RwFocus);
        List<(CanvasBitmap, int)>? frames;
        try { frames = await Task.Run(() => AnDecode(file, px, py, st.Cts.Token)); }
        catch (OperationCanceledException) { frames = null; }
        catch (Exception ex) { Log.Warn($"animated cover decode {key}: {ex.Message}"); frames = null; }
        if (st.Disposed || _an != st || frames == null || frames.Count < 2)
        {
            if (frames != null) foreach (var (b, _) in frames) b.Dispose();
            if (_an == st) _an = null;
            return;
        }
        st.Frames = frames;
        if (c.Art.Parent is not ContainerVisual face) { AnStop(fade: false); return; }
        st.Surf = G.Surface(px, py);
        var brush = G.C.CreateSurfaceBrush(st.Surf);
        brush.Stretch = CompositionStretch.Fill;   // 帧就是按卡片比例解的（只收 2:3），不裁
        st.Sprite = G.Sprite(brush);
        st.Sprite.Opacity = 0;
        face.Children.InsertAbove(st.Sprite, c.Art);
        AnDraw(st);
        st.Sprite.StartAnimation("Opacity", CsS(1, 260, Bezier.EaseOut));
        st.Timer = _dq.CreateTimer();
        st.Timer.IsRepeating = false;
        st.Timer.Tick += (_, _) => AnTick(st);
        AnSchedule(st);
    }

    /// <summary>解帧：按卡片放大后的像素大小缩放；帧太多时隔帧抽（总量压在约 96 MB 以内）。</summary>
    private List<(CanvasBitmap, int)>? AnDecode(string file, int px, int py, CancellationToken token)
    {
        using var stream = File.OpenRead(file).AsRandomAccessStream();
        var dec = BitmapDecoder.CreateAsync(stream).AsTask(token).GetAwaiter().GetResult();
        int n = (int)dec.FrameCount;
        if (n < 2) return null;
        // 只收 2:3（首页卡片的比例），别的比例不拿来盖
        float ratio = dec.PixelWidth / (float)Math.Max(1, dec.PixelHeight);
        if (MathF.Abs(ratio - 2f / 3f) > 0.02f) return null;
        long perFrame = (long)px * py * 4;
        int step = Math.Max(1, (int)Math.Ceiling(n * perFrame / (96.0 * 1024 * 1024)));
        var list = new List<(CanvasBitmap, int)>();
        var tf = new BitmapTransform { ScaledWidth = (uint)px, ScaledHeight = (uint)py, InterpolationMode = BitmapInterpolationMode.Fant };
        int carry = 0;
        for (int i = 0; i < n; i++)
        {
            token.ThrowIfCancellationRequested();
            var frame = dec.GetFrameAsync((uint)i).AsTask(token).GetAwaiter().GetResult();
            int ms = AnFrameMs(frame);
            carry += ms;
            if (i % step != 0 && i != n - 1) continue;
            using var sb = frame.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, tf, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)
                .AsTask(token).GetAwaiter().GetResult();
            list.Add((CanvasBitmap.CreateFromSoftwareBitmap(G.Device, sb), carry));
            carry = 0;
        }
        return list;
    }

    private static int AnFrameMs(BitmapFrame frame)
    {
        try
        {
            var props = frame.BitmapProperties.GetPropertiesAsync(new[] { "/ANMF/FrameDuration" }).AsTask().GetAwaiter().GetResult();
            if (props.TryGetValue("/ANMF/FrameDuration", out var v) && Convert.ToInt32(v.Value) is > 0 and var ms) return Math.Max(16, ms);
        }
        catch { }
        try
        {
            var props = frame.BitmapProperties.GetPropertiesAsync(new[] { "/grctlext/Delay" }).AsTask().GetAwaiter().GetResult();
            if (props.TryGetValue("/grctlext/Delay", out var v) && Convert.ToInt32(v.Value) is > 0 and var cs) return Math.Max(20, cs * 10);
        }
        catch { }
        return 50;
    }

    private bool AnVisible(AnState st) =>
        !st.Disposed && _windowActive && !_ccOpen && _rm == null && _rs == null && !Reduced && _cs?.Page == st.Page
        && st.Page.Cases.TryGetValue(st.Page.Sel, out var c) && c == st.Case;

    private void AnSchedule(AnState st)
    {
        if (st.Timer == null || st.Frames == null) return;
        st.Timer.Interval = TimeSpan.FromMilliseconds(st.Frames[st.Frame].Ms);
        st.Timer.Start();
    }

    private void AnTick(AnState st)
    {
        if (st.Disposed || st.Frames == null) return;
        if (_cs?.Page != st.Page || !st.Page.Cases.TryGetValue(st.Page.Sel, out var c) || c != st.Case) { if (_an == st) AnStop(fade: true); return; }
        if (!AnVisible(st)) return;   // 停在当前帧；AnResume 再接着走（RwTick 每秒看一次）
        st.Frame = (st.Frame + 1) % st.Frames.Count;
        AnDraw(st);
        AnSchedule(st);
    }

    /// <summary>每秒（RwTick）和焦点变化时：看得见了就接着播。</summary>
    private void AnResume()
    {
        if (_an is { Disposed: false, Timer: { IsRunning: false } } st && AnVisible(st)) AnSchedule(st);
    }

    private void AnDraw(AnState st)
    {
        if (st.Surf == null || st.Frames == null) return;
        try
        {
            using var ds = CanvasComposition.CreateDrawingSession(st.Surf);
            ds.Clear(Colors.Transparent);
            ds.DrawImage(st.Frames[st.Frame].Bmp);
        }
        catch (Exception ex) when (ex is ObjectDisposedException || G.Device.IsDeviceLost(ex.HResult)) { AnStop(fade: false); }
    }

    private void AnStop(bool fade)
    {
        if (_an is not { } st) return;
        _an = null;
        st.Disposed = true;
        st.Cts.Cancel();
        st.Timer?.Stop();
        void Release()
        {
            try
            {
                if (st.Sprite != null) { (st.Sprite.Parent as ContainerVisual)?.Children.Remove(st.Sprite); st.Sprite.Dispose(); }
                st.Surf?.Dispose();
                if (st.Frames != null) foreach (var (b, _) in st.Frames) b.Dispose();
            }
            catch (ObjectDisposedException) { }
        }
        if (fade && st.Sprite != null && !Reduced)
        {
            st.Sprite.StartAnimation("Opacity", CsS(0, 180, Bezier.EaseOut));
            After(220, Release);
        }
        else Release();
    }
}
