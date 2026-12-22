// 首页「游戏封面」背景的动态横幅（12-02 jinyu：动态封面做到游戏背景里）：
//   背景照旧是 RwDrawCoverBg 那套（横幅放大到屏高 90 %、下面模糊 + 色场），只是最上面那层清晰横幅换成会动的：
//   转好的 mp4（Data/AnimatedCovers.cs）用 MediaPlayer 帧服务器播，画进一张和横幅同位置、同大小的面，
//   用和静态清晰层一样的竖向渐隐（70 % → 97 % 横幅高）做遮罩。静音循环；看不到（不在首页、窗口后台、进游戏、
//   控制中心 / 二级页开着）就暂停；「降低动态效果」打开时不用。没有动图的游戏还是静态横幅。
using System.Numerics;
using ClawLibrary.Data;
using ClawLibrary.Engine;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using Windows.Media.Core;
using Windows.Media.Playback;
using Colors = Microsoft.UI.Colors;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private sealed class AhState
    {
        public required CsPage Page;
        public required string Path;
        public required MediaPlayer Player;
        public required SpriteVisual Sprite;
        public CanvasRenderTarget? Frame;
        /// <summary>解码器原样拷出来的一帧；压过高光（RwTone）再画进 Frame，背景、玻璃、取亮度都用 Frame。</summary>
        public CanvasRenderTarget? Raw;
        public CompositionDrawingSurface? Surf;
        public int Pending, Frames, PostSeek;
        public long StatT0, StatTicks; public int StatN;
        public Vector2 VSize;
        public bool Shown, Disposed;
        /// <summary>底图就是动图的首帧图：动图直接显示（不淡入），从同一帧开始播。</summary>
        public bool PosterUnder, Seeked;
    }

    private AhState? _ah;
    private int _ahSeq;

    /// <summary>背景要换（RwLoadWallpaper 开头）：不是同一个动图就淡掉旧的；这款还没转好就去取，取到了重画背景。</summary>
    private void AhSync(CsPage page, RwBgSrc src)
    {
        if (_ah is { } cur && (cur.Path != src.Anim || cur.Page != page)) AhStop(fade: true);
        if (!src.Cover || src.Anim != null || Reduced || _prefs.CocoonBg != 0) return;
        if (page.Sel < 0 || page.Sel >= page.Items.Count) return;
        var g = page.Items[page.Sel];
        if (g.Platform is not ("steam" or "local" or "folder")) return;
        string? sgdb = g.Platform == "steam" ? null : RwMetaOf(g).TryGetValue(LocalScrape.IdKey("sgdb"), out var sg) ? sg : null;
        int seq = ++_ahSeq, sel = page.Sel;
        _ = Task.Run(async () =>
        {
            string? mp4 = null;
            try { mp4 = await AnimatedCovers.HeroAsync(g.Platform, g.Id, sgdb); }
            catch (Exception ex) { Log.Warn($"animated hero {g.Id}: {ex.Message}"); }
            if (mp4 == null) return;
            _dq.TryEnqueue(() =>
            {
                // 转好时还停在这款上：重画背景（这次不画静态清晰层）并挂上动图
                if (seq != _ahSeq || page.Sel != sel || _cs?.Page != page || page.Rw is not { Disposed: false } || page.Tab != 0) return;
                RwLoadWallpaper(page, entry: false);
            });
        });
    }

    /// <summary>首页那一页：动图层插在壁纸上面、组件层下面，位置大小和静态横幅一样。</summary>
    private void AhAttach(CsPage page, string path, bool posterUnder = false)
    {
        if (page.Rw is not { Disposed: false } rw || Reduced) return;
        if (_ah is { Disposed: false } cur && cur.Path == path && cur.Page == page)
        {
            if (cur.Sprite.Parent == null) rw.Back.Children.InsertAbove(cur.Sprite, rw.Wall);
            AhPause(false);
            return;
        }
        AhStop(fade: true);
        var surfBrush = G.C.CreateSurfaceBrush();
        surfBrush.Stretch = CompositionStretch.Fill;
        // 12-05 jinyu：横幅铺满整屏、不再往下渐隐（下面不再有模糊层），往下的压暗是首页那层渐变（RiFloor）
        var sprite = G.Sprite(surfBrush, relative: false);
        sprite.Opacity = 0;
        sprite.IsVisible = false;
        var player = new MediaPlayer { IsLoopingEnabled = false, IsMuted = true, IsVideoFrameServerEnabled = true, AutoPlay = false };
        player.CommandManager.IsEnabled = false;   // 不进系统媒体控制（音量浮窗里不出现）
        var st = new AhState { Page = page, Path = path, Player = player, Sprite = sprite, PosterUnder = posterUnder };
        // 从首帧图那一帧开始播（底图就是这一帧，接得上）。片头常是黑场淡入：
        // 等跳转真正完成才接帧（之前收到的是第 0 帧，黑的，会闪一下）；循环也不回 0，而是回到这一帧。
        TimeSpan at = TimeSpan.Zero;
        player.PlaybackSession.SeekCompleted += (ps, _) =>
        {
            if (st.Disposed || st.Seeked) return;
            st.Seeked = true;
            try { player.Play(); } catch { }
        };
        player.MediaOpened += (mp, _) =>
        {
            try
            {
                at = AnimatedCovers.PosterAt(mp.PlaybackSession.NaturalDuration);
                if (at > TimeSpan.Zero) mp.PlaybackSession.Position = at;
                else { st.Seeked = true; if (!st.Disposed) mp.Play(); }
            }
            catch { }
        };
        player.MediaEnded += (mp, _) =>
        {
            try { if (!st.Disposed) { st.PostSeek = 0; mp.PlaybackSession.Position = at; mp.Play(); } } catch { }
        };
        player.VideoFrameAvailable += (_, _) => AhScheduleFrame(st, surfBrush);
        player.MediaFailed += (_, e) => Log.Warn($"animated hero play {path}: {e.ErrorMessage}");
        player.Source = MediaSource.CreateFromUri(new Uri(path));
        _ah = st;
        rw.Back.Children.InsertAbove(sprite, rw.Wall);
        Log.Info($"animated hero play {path}");
    }

    // VideoFrameAvailable 在媒体线程触发，而 G.GraphicsDevice 的 CreateDrawingSession 只能和界面绘制串行，
    // 统一合并回 UI 线程画（最多排队一帧，不积压），避免并发 CreateDrawingSession 抛 0x80131509。
    private void AhScheduleFrame(AhState st, CompositionSurfaceBrush brush)
    {
        if (st.Disposed || Interlocked.Exchange(ref st.Pending, 1) != 0) return;
        if (!_dq.TryEnqueue(() => { Interlocked.Exchange(ref st.Pending, 0); AhFrame(st, brush); }))
            Interlocked.Exchange(ref st.Pending, 0);
    }

    private void AhFrame(AhState st, CompositionSurfaceBrush brush)
    {
        if (st.Disposed) return;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        try { AhFrameCore(st, brush); }
        finally
        {
            long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
            st.StatTicks += t1 - t0; st.StatN++;
            if (st.StatT0 == 0) st.StatT0 = t1;
            double span = (t1 - st.StatT0) / (double)System.Diagnostics.Stopwatch.Frequency;
            if (span >= 5)
            {
                Log.Info($"animated hero fps {st.StatN / span:F1}, frame {st.StatTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / st.StatN:F1} ms");
                st.StatT0 = t1; st.StatTicks = 0; st.StatN = 0;
            }
        }
    }

    private void AhFrameCore(AhState st, CompositionSurfaceBrush brush)
    {
        if (st.Disposed) return;
        try
        {
            uint vw = st.Player.PlaybackSession.NaturalVideoWidth, vh = st.Player.PlaybackSession.NaturalVideoHeight;
            if (vw == 0 || vh == 0) return;
            if (!st.Seeked) return;   // 还没跳到首帧图那一帧：这帧是黑场片头、和底图对不上，不显示
            bool first = false;
            lock (st)
            {
                if (st.Disposed) return;
                if (st.Frame == null)
                {
                    st.Frame = new CanvasRenderTarget(G.Device, vw, vh, 96);
                    st.Raw = new CanvasRenderTarget(G.Device, vw, vh, 96);
                    using (var cd = st.Frame.CreateDrawingSession()) cd.Clear(Colors.Transparent);   // 新纹理里是显存里的旧内容（上一张背景），先清掉
                    using (var cd = st.Raw.CreateDrawingSession()) cd.Clear(Colors.Transparent);
                    st.Surf = G.Surface((int)vw, (int)vh);
                    st.VSize = new Vector2(vw, vh);
                }
                using (G.Device.Lock()) st.Player.CopyFrameToVideoSurface(st.Raw!);   // 设备锁，见 RwVideoFrame
                using (var fd = st.Frame.CreateDrawingSession())
                using (var tone = RwTone(st.Raw!))
                {
                    fd.Clear(Colors.Transparent);
                    fd.DrawImage(tone);
                }
                // 12-03 jinyu「容器背景会很快闪黑 / 闪一下旧背景」：跳转后头几帧拷出来的常是还没解出图的黑帧或旧显存，
                // 先只拷不显示，第 3 帧起才挂上（画面停在首帧图上，看不出来）
                if (++st.PostSeek < 3) return;
                first = !st.Shown;
                using (var ds = CanvasComposition.CreateDrawingSession(st.Surf!))
                {
                    ds.Clear(Colors.Transparent);
                    ds.DrawImage(st.Frame);
                }
                GlassVideoFrame(st);   // 液态玻璃的动图层跟着这一帧折射
                // 播了半秒左右（片头常是淡入黑场，不取第一帧）：把这一帧烤进背景底图，磨砂面板跟着动图取色
                if (++st.Frames == 15) AhBake(st);
            }
            if (first && !st.Disposed)
            {
                brush.Surface = st.Surf;
                // 和 RwDrawCoverBg 同一套几何：等比放大到屏高 90 %（至少铺满宽），左右居中
                float k = MathF.Max(CsW / vw, CsH * RwHeroFill / vh);
                float hw = vw * k, hh = vh * k;
                st.Sprite.Size = new Vector2(hw, hh);
                st.Sprite.Offset = new Vector3((CsW - hw) / 2, 0, 0);
                st.Sprite.IsVisible = true;
                st.Shown = true;
                // 面板换成实时：液态玻璃只挂上动图层（不重画面板，重画面板要整块算像素，会顿一下）；磨砂照旧重画
                if (st.Page.Rw is { Disposed: false } prw) { if (RwGlass) GlassGoLive(prw, st); else RwPaintPanels(st.Page); }
                // 底图是首帧图：画面一样，直接显示；底图是静态横幅（首帧图还没截好）才淡入
                if (Reduced || st.PosterUnder) st.Sprite.Opacity = 1;
                else st.Sprite.StartAnimation("Opacity", CsS(1, 280, Bezier.EaseOut));
            }
        }
        catch (Exception ex) { Log.Warn($"animated hero frame: {ex.Message}"); }
    }

    private CanvasRenderTarget? _ahBakedInto;

    /// <summary>
    /// 磨砂面板（顶栏、排序 / 筛选、右侧成就）是从背景底图 rw.Sharp / Soft 取色的；有动图时底图里没有清晰横幅那层，
    /// 面板颜色就和正在播的画面对不上（12-02 jinyu）。把动图的一帧按同一套几何和渐隐画进底图、重算模糊版，再重画面板。
    /// 同一张底图只烤一次（缓存复用时不会叠两遍）。
    /// </summary>
    private void AhBake(AhState st)
    {
        try
        {
            if (st.Frame == null || st.Page.Rw is not { Disposed: false } rw || !_rwWall.TryGetValue(0, out var w)) return;
            if (RwGlass) return;   // 液态玻璃有自己的动图层，底图里本来就有静态横幅，不用烤（烤完要整块重画面板，会顿）
            if (!ReferenceEquals(rw.Sharp, w.Sharp) || ReferenceEquals(_ahBakedInto, w.Sharp)) return;
            _ahBakedInto = w.Sharp;
            _lumPx = null;   // 底图改了，亮度缓存作废
            var dev = G.Device;
            int pw = (int)w.Sharp.SizeInPixels.Width, ph = (int)w.Sharp.SizeInPixels.Height;
            var b = st.Frame.Bounds;
            double k = Math.Max(pw / b.Width, ph * RwHeroFill / b.Height);
            float hw = (float)(b.Width * k), hh = (float)(b.Height * k);
            using (var ds = w.Sharp.CreateDrawingSession())
            using (var frame = new CanvasCommandList(dev))
            {
                using (var s = frame.CreateDrawingSession()) s.DrawImage(st.Frame, new Windows.Foundation.Rect((pw - hw) / 2, 0, hw, hh), b, 1, CanvasImageInterpolation.HighQualityCubic);
                ds.DrawImage(frame);
            }
            float R = pw / CsW;
            using (var ds = w.Soft.CreateDrawingSession())
            using (var blur = new Microsoft.Graphics.Canvas.Effects.GaussianBlurEffect { Source = w.Sharp, BlurAmount = 3 * RwDp * R, BorderMode = Microsoft.Graphics.Canvas.Effects.EffectBorderMode.Hard, Optimization = Microsoft.Graphics.Canvas.Effects.EffectOptimization.Quality })
            {
                ds.Clear(Colors.Transparent);
                ds.DrawImage(blur);
            }
            RwPaintPanels(st.Page);
        }
        catch (Exception ex) { Log.Warn($"animated hero bake: {ex.Message}"); }
    }

    /// <summary>看不到就停（RwTick 每秒一次 + 打开菜单 / 二级页时）。</summary>
    private void AhPause(bool pause)
    {
        if (_ah is not { Disposed: false } st) return;
        try
        {
            if (pause) { if (st.Player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing) st.Player.Pause(); }
            else if (st.Sprite.Parent != null && st.Player.PlaybackSession.PlaybackState != MediaPlaybackState.Playing) st.Player.Play();
        }
        catch { }
    }

    private void AhStop(bool fade)
    {
        if (_ah is not { } st) return;
        _ah = null;
        void Release()
        {
            lock (st)
            {
                st.Disposed = true;
                try
                {
                    st.Player.Pause();
                    st.Player.Dispose();
                    (st.Sprite.Parent as ContainerVisual)?.Children.Remove(st.Sprite);
                    st.Sprite.Dispose();
                    st.Surf?.Dispose();
                    st.Frame?.Dispose();
                    st.Raw?.Dispose();
                }
                catch (ObjectDisposedException) { }
            }
            // 动图停了：面板换回烤好的静态磨砂。
            // 新动图已经挂在同一行上就别把它的玻璃层藏掉（旧的淡出 340 ms 后才释放）
            try
            {
                if (st.Shown && st.Page.Rw is { Disposed: false } prw)
                {
                    if (RwGlass)
                    {
                        var nx = _ah;
                        bool newLive = nx is { Shown: true, Disposed: false } && ReferenceEquals(nx.Page.Rw, prw);
                        if (!newLive) GlassGoStatic(prw, st.Page);
                    }
                    else RwPaintPanels(st.Page);
                }
            }
            catch (Exception ex) { Log.Warn($"animated hero panels: {ex.Message}"); }
        }
        if (fade && st.Shown && !Reduced)
        {
            try { st.Sprite.StartAnimation("Opacity", CsS(0, 300, Bezier.EaseOut)); } catch (ObjectDisposedException) { }
            After(340, Release);
        }
        else Release();
    }
}
