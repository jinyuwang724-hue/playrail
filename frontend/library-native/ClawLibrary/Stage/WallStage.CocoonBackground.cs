// Cocoon 首页背景（11-28 jinyu：外观与主题 › 背景）：游戏封面 / 桌面壁纸（兼容 Wallpaper Engine）/ 自定义图片或视频。
//   游戏封面 = 焦点游戏的横幅大图，按原比例完整铺在顶部，下面用它自己放大模糊、压暗的色场接上（不裁切，见 design-full-cover-art）；
//   焦点停 0.26 秒再换，新背景在旧背景上淡入。视频（WE 视频壁纸、自定义视频）在首页那一页静音循环播放，
//   顶部玻璃条的磨砂取视频第一帧；网格页（Steam / 本地）用压暗的第一帧，不播。
using System.Numerics;
using ClawLibrary.Data;
using ClawLibrary.Engine;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    /// <summary>Anim：游戏封面背景时这款游戏已经转好的动态横幅（有就不画静态的清晰横幅层，由动图那层盖上）。</summary>
    private readonly record struct RwBgSrc(string? Path, bool Video, bool Cover, string? Anim = null, bool Poster = false, nint Live = 0);

    private readonly Dictionary<string, string?> _rwHero = new();

    /// <summary>这一页现在该用什么当背景。</summary>
    private RwBgSrc RwBgSource(CsPage page)
    {
        switch (_prefs.CocoonBg)
        {
            case 0:
                if (page.Sel >= 0 && page.Sel < page.Items.Count && RwHeroArt(page.Items[page.Sel]) is { } hero)
                {
                    var g = page.Items[page.Sel];
                    var anim = Reduced ? null : AnimatedCovers.HeroCached(g.Platform, g.Id);
                    if (anim == null) return new RwBgSrc(hero, false, true);
                    // 12-03 jinyu：有动态横幅就不让静态横幅出现——底图直接用动图那一帧（首帧图），动图从同一帧开始播
                    if (AnimatedCovers.PosterCached(anim) is { } poster) return new RwBgSrc(poster, false, true, anim, Poster: true);
                    _ = AnimatedCovers.PosterAsync(anim);   // 还没截好：这次先用静态横幅，下次就有了
                    return new RwBgSrc(hero, false, true, anim);
                }
                break;
            case 2:
                if (_prefs.CocoonBgPath is { Length: > 0 } cp && File.Exists(cp))
                {
                    if (WallpaperEngineSource.IsVideo(cp))
                    {
                        string play = BgVideoPlayable(cp) ?? cp;
                        if (!RwVideoCrashed(play)) return new RwBgSrc(play, true, false);
                        if (RwPosterFile(cp) is { } pf && File.Exists(pf)) return new RwBgSrc(pf, false, false);
                        break;
                    }
                    return new RwBgSrc(cp, false, false);
                }
                break;
        }
        if (_prefs.CocoonBg == 3 && WallpaperEngineSource.Current() is { } we)
        {
            if (we.Video)
            {
                // 12-18：4K / 120 帧的视频先转成屏幕大小 60 帧再播（原片硬解太重，Intel 驱动会崩）；没转好之前先用预览图
                // 转码期间先播原片（12-18 jinyu：预览图分辨率低还不动；崩溃的真因是后台线程画面撞车，已修），转好了 RwBgRecheck 换过去
                string play = BgVideoPlayable(we.File) ?? we.File;
                if (!RwVideoCrashed(play)) return new RwBgSrc(play, true, false);
                return new RwBgSrc(we.Preview ?? RwWallpaperPath(), false, false);
            }
            // 12-18：WE 在跑就直接用它画好的画面（场景 / 网页也会动）；抓不了（或视频壁纸被 WE 暂停了）才自己播视频 / 用预览图
            if (!we.Video && WeLiveWindow(we) is { } h and not 0) return new RwBgSrc(we.File, false, false, Live: h);
            return new RwBgSrc(we.File, we.Video, false);
        }
        return new RwBgSrc(RwWallpaperPath(), false, false);
    }

    /// <summary>游戏的横幅大图（Steam library_hero / 自己加的 _hero），没有就用宽封面。</summary>
    private string? RwHeroArt(LibraryItem g)
    {
        if (_rwHero.TryGetValue(g.Id, out var p)) return p;
        try
        {
            if (_steamRoot != null) p = Steam.ArtSources(_steamRoot, _steamUser, g.Id).Hero;
            if (p == null && g.Art is { } k && k.Has('h')) p = k.File('h');
            p ??= CsWideArt(g);
        }
        catch { p = null; }
        _rwHero[g.Id] = p;
        return p;
    }

    /// <summary>焦点换了（游戏封面背景）：停 0.26 秒还在这款游戏上才换背景，快速翻过去的不加载。</summary>
    private void RwBgFollow(CsPage page)
    {
        if (_prefs.CocoonBg != 0 || page.Rw is not { Disposed: false } rw) return;
        int sel = page.Sel;
        After(260, () =>
        {
            if (rw.Disposed || page.Sel != sel || _cs?.Page != page) return;
            var src = RwBgSource(page);
            if (RwBgKey(src) == _rwWallKey) return;
            RwLoadWallpaper(page, entry: false);
        });
    }

    // 12-03：底图总是画静态清晰横幅（动图盖在上面），和有没有动图无关，动图转好时不用整张底图重画
    private string RwBgKey(RwBgSrc s) => $"{s.Path}|{(s.Path != null && File.Exists(s.Path) ? File.GetLastWriteTimeUtc(s.Path).Ticks : 0)}|{s.Cover}|{s.Live}|{CsRaster}";

    /// <summary>外观与主题里换了背景：当前首页马上重新取。</summary>
    private void RwBgChanged()
    {
        if (_cs?.Page is { } p && p.Rw is { Disposed: false }) RwLoadWallpaper(p, entry: false);
    }

    /// <summary>
    /// 游戏横幅画成背景（11-29 jinyu：横幅要大，至少盖到未选中封面的上沿；横幅和模糊之间的过渡要柔，不能僵）：
    ///   横幅等比放大到屏高 90 %，宽出屏幕的部分左右居中裁掉（11-30 jinyu：改回 0.1.361 的样子）；
    ///   下面两层叠着：① 同一张横幅的大半径模糊版，竖向拉到盖满整屏；② 清晰的横幅，从 70 % 到 97 % 渐隐。
    ///   往下的压暗不在背景里，是首页上一层跟着页面滑的渐变（RiPaintFloor，12-04 jinyu：不要横幅下面那块按颜色铺的色场）。
    /// </summary>
    // ---------------- 横幅压高光（12-03 jinyu：P3R 大片纯白 + 电光蓝很刺眼；业界做法是压高光、不整体压暗） ----------------
    // 每个通道过一条软膝曲线：0.62 以下原样，往上用指数曲线收到最高 0.86（膝点处斜率 = 1，看不出折点）。
    // 中间调和颜色基本不动，只是纯白 / 纯色不再顶满。静态横幅、首帧图、动图每一帧都走这条曲线，所以接得上。
    private const float RwToneKnee = 0.62f, RwToneCeil = 0.86f;
    private static readonly float[] RwToneTable = MakeToneTable();

    private static float[] MakeToneTable()
    {
        const int N = 64;
        var t = new float[N];
        double a = 1.0, k = RwToneKnee, c = RwToneCeil, den = 1 - Math.Exp(-a);
        for (int i = 0; i < N; i++)
        {
            double x = i / (double)(N - 1);
            t[i] = (float)(x <= k ? x : k + (c - k) * (1 - Math.Exp(-a * (x - k) / (1 - k))) / den);
        }
        return t;
    }

    /// <summary>横幅压高光（TableTransfer，用完要 Dispose）。</summary>
    internal static TableTransferEffect RwTone(Windows.Graphics.Effects.IGraphicsEffectSource src) => new()
    {
        Source = src, RedTable = RwToneTable, GreenTable = RwToneTable, BlueTable = RwToneTable, AlphaDisable = true, ClampOutput = true,
    };

    /// <summary>横幅等比放大到至少这么高（屏高的比例）。12-05 jinyu：卡片下面那条模糊带去掉 → 铺满整屏，往下只靠 RiFloor 渐变压暗。</summary>
    internal const float RwHeroFill = 1f;

    private static void RwDrawCoverBg(CanvasDrawingSession ds, CanvasBitmap bmp0, int pw, int ph, bool sharp = true)
    {
        using var bmp = RwTone(bmp0);
        var b = bmp0.Bounds;
        var dev = ds.Device;
        float scale = pw / 1920f;
        double k = Math.Max(pw / b.Width, ph * RwHeroFill / b.Height);   // 12-05 jinyu：铺满整屏，下面不再有模糊带
        float hw = (float)(b.Width * k), hh = (float)(b.Height * k), hx = (pw - hw) / 2;
        var heroRect = new Windows.Foundation.Rect(hx, 0, hw, hh);
        if (hh >= ph * 0.98f)
        {
            double cover = Math.Max(pw / b.Width, ph / b.Height);
            ds.DrawImage(bmp, new Windows.Foundation.Rect((pw - b.Width * cover) / 2, (ph - b.Height * cover) / 2, b.Width * cover, b.Height * cover), b, 1, CanvasImageInterpolation.HighQualityCubic);
            return;
        }
        // 12-04 jinyu：横幅下面不再铺按横幅颜色取的色场（那块棕色），也不在这里压暗——压暗改成首页上一层跟着页面滑的渐变（RiPaintFloor），
        // 最底下正好接上往下滑那部分的暗度。
        // ② 模糊横幅：竖向拉到盖满整屏（糊过看不出拉伸），横幅下面一直到底都是它，没有色块
        using var hero = new CanvasCommandList(dev);
        using (var s = hero.CreateDrawingSession()) s.DrawImage(bmp, heroRect, b, 1, CanvasImageInterpolation.HighQualityCubic);
        using (var tall = new CanvasCommandList(dev))
        {
            using (var s = tall.CreateDrawingSession()) s.DrawImage(bmp, new Windows.Foundation.Rect(hx, 0, hw, ph + 80 * scale), b, 1, CanvasImageInterpolation.HighQualityCubic);
            using var blurred = new GaussianBlurEffect { Source = tall, BlurAmount = 34 * scale, BorderMode = EffectBorderMode.Hard, Optimization = EffectOptimization.Quality };
            ds.DrawImage(blurred);
        }
        // ③ 清晰横幅：50 % → 92 % 渐隐（有动态横幅时这层由动图那层画，见 WallStage.AnimatedHero.cs）
        if (!sharp) return;
        using (var m = RwFadeMask(dev, pw, hh, hh * 0.7f, hh * 0.97f))
        using (var masked = new AlphaMaskEffect { Source = hero, AlphaMask = m })
            ds.DrawImage(masked);
    }

    /// <summary>竖向遮罩：from 以上全显，from → to 按 smootherstep 淡到 0。</summary>
    private static CanvasCommandList RwFadeMask(CanvasDevice dev, int pw, float hh, float from, float to)
    {
        const int N = 13;
        var st = new CanvasGradientStop[N];
        for (int i = 0; i < N; i++)
        {
            float t = i / (float)(N - 1), e = t * t * t * (t * (t * 6 - 15) + 10);
            st[i] = new CanvasGradientStop { Position = t, Color = Windows.UI.Color.FromArgb((byte)((1 - e) * 255), 255, 255, 255) };
        }
        var cl = new CanvasCommandList(dev);
        using var s = cl.CreateDrawingSession();
        s.FillRectangle(0, 0, pw, from, Microsoft.UI.Colors.White);
        using var g = new CanvasLinearGradientBrush(s, st) { StartPoint = new Vector2(0, from), EndPoint = new Vector2(0, to) };
        s.FillRectangle(0, from, pw, to - from + 1, g);
        return cl;
    }

    // ---------------- 视频背景 ----------------

    private sealed class RwVideoState
    {
        public required string Path;
        public MediaPlayer? Player;
        /// <summary>12-18：WE 实时画面（Windows.Graphics.Capture 抓 WE 的渲染窗口），和 Player 二选一。</summary>
        public WeCapture? Cap;
        public bool Paused;
        public required SpriteVisual Sprite;
        public CanvasRenderTarget? Frame;
        public CompositionDrawingSurface? Surf;
        public int Pw, Ph;
        public readonly TaskCompletionSource<CanvasBitmap?> First = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Disposed;
        public bool Broken;
        public int Errors;
        public long LastCopy;
        public int Pending;
        /// <summary>开机底图：播稳 1.2 秒后存一帧（第一帧硬解出来常是撕裂的），连同播放位置；下次打开先显示它，视频从同一位置接着播。</summary>
        public string? PosterFile;
        public bool PosterSaved;
        public long FirstAt;
    }

    private RwVideoState? _rwVideo;

    // 12-18：媒体线程 / 抓屏线程来的帧统一合并回界面线程画（同 AhScheduleFrame）。CompositionGraphicsDevice 同一时间只能开一个
    // 绘制会话，后台线程直接画会和界面线程撞（0x80131509），撞多了 resize / 液态玻璃也跟着失败，甚至卡死。最多排队一帧，不积压。
    private void RwVideoSchedule(RwVideoState st, Action draw)
    {
        if (st.Disposed || System.Threading.Interlocked.Exchange(ref st.Pending, 1) != 0) return;
        if (!_dq.TryEnqueue(() =>
        {
            System.Threading.Interlocked.Exchange(ref st.Pending, 0);
            try { draw(); } catch (Exception ex) { Log.Warn($"video wallpaper draw: {ex.Message}"); }
        }))
            System.Threading.Interlocked.Exchange(ref st.Pending, 0);
    }

    private static string VideoGuardFile => Path.Combine(App.CacheDir, "video-guard");
    private static string? _videoCrashed;

    /// <summary>启动时读一次：上次开着这个视频时进程没活过 15 秒（崩了）。</summary>
    private static bool RwVideoCrashed(string path)
    {
        try
        {
            _videoCrashed ??= RwVideoGuardCrashed();
            if (!string.Equals(_videoCrashed, path, StringComparison.OrdinalIgnoreCase)) return false;
            if (!_videoCrashLogged) { _videoCrashLogged = true; Log.Warn($"video wallpaper skipped (library crashed while playing it last time): {path}"); }
            return true;
        }
        catch { return false; }
    }
    private static bool _videoCrashLogged;

    /// <summary>
    /// 上次留下的记录：只有那个进程真的崩了（Windows 应用程序日志里有它的 1000 号错误）才算——
    /// 升级安装、任务管理器结束进程也会留下记录，不能当成崩溃。返回崩时在播的视频路径，没崩返回空串。
    /// </summary>
    private static string RwVideoGuardCrashed()
    {
        try
        {
            if (!File.Exists(VideoGuardFile)) return "";
            var parts = File.ReadAllText(VideoGuardFile).Trim().Split('|', 2);
            File.Delete(VideoGuardFile);
            if (parts.Length != 2 || !int.TryParse(parts[0], out int pid)) return "";
            // wevtutil 查应用程序日志最近 2 天的 1000 号错误（不额外引 EventLog 包）；事件里进程 ID 是十六进制
            var psi = new System.Diagnostics.ProcessStartInfo("wevtutil.exe",
                "qe Application /q:\"*[System[Provider[@Name='Application Error'] and EventID=1000 and TimeCreated[timediff(@SystemTime) <= 172800000]]]\" /c:30 /rd:true /f:xml")
            { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
            using var proc = System.Diagnostics.Process.Start(psi)!;
            string xml = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(3000);
            string hex = $"'ProcessId'>0x{pid:x}<";
            foreach (var ev in xml.Split("</Event>"))
                if (ev.Contains("ClawLibrary.exe", StringComparison.OrdinalIgnoreCase) && ev.Contains(hex, StringComparison.OrdinalIgnoreCase))
                {
                    Log.Warn($"video wallpaper: library pid {pid} crashed while playing {parts[1]}");
                    // 崩过一次就一直跳过这个视频，记在单独的文件里
                    File.WriteAllText(VideoGuardFile + "-crashed", parts[1]);
                    return parts[1];
                }
        }
        catch (Exception ex) { Log.Warn($"video guard: {ex.Message}"); }
        try { return File.Exists(VideoGuardFile + "-crashed") ? File.ReadAllText(VideoGuardFile + "-crashed").Trim() : ""; } catch { return ""; }
    }

    private void RwVideoGuard(string path)
    {
        try
        {
            File.WriteAllText(VideoGuardFile, $"{Environment.ProcessId}|{path}");
            After(15000, () => { try { if (_rwVideo is { Disposed: false, Broken: false } v && v.Path == path) File.Delete(VideoGuardFile); } catch { } });
        }
        catch { }
    }

    private RwVideoState RwVideoOpen(string path)
    {
        if (_rwVideo is { Disposed: false } v && v.Path == path) return v;
        RwVideoClose();
        var player = new MediaPlayer { IsLoopingEnabled = true, IsMuted = true, IsVideoFrameServerEnabled = true, AutoPlay = true };
        var sprite = G.Sprite(G.C.CreateSurfaceBrush(), relative: false);
        sprite.Size = new Vector2(CsW, CsH);
        var st = new RwVideoState { Path = path, Player = player, Sprite = sprite };
        player.VideoFrameAvailable += (_, _) => RwVideoSchedule(st, () => RwVideoFrame(st));
        player.MediaFailed += (_, e) => { Log.Warn($"video wallpaper {path}: {e.ErrorMessage}"); st.First.TrySetResult(null); };
        st.PosterFile = RwPosterFile(path);
        if (st.PosterFile != null && File.Exists(st.PosterFile) && File.Exists(st.PosterFile + ".pos")
            && long.TryParse(File.ReadAllText(st.PosterFile + ".pos"), out long posMs) && posMs > 0)
        {
            st.PosterSaved = true;
            player.MediaOpened += (pl, _) => { try { pl.PlaybackSession.Position = TimeSpan.FromMilliseconds(posMs); } catch { } };
        }
        player.Source = MediaSource.CreateFromUri(new Uri(path));
        _rwVideo = st;
        RwVideoGuard(path);
        try { File.WriteAllText(LastVideoFile, path); } catch { }
        Log.Info($"video wallpaper open {path}");
        return st;
    }

    private void RwVideoFrame(RwVideoState st)
    {
        if (st.Disposed || st.Broken) return;
        long now = Environment.TickCount64;
        if (st.First.Task.IsCompleted && now - st.LastCopy < 15) return;
        st.LastCopy = now;
        try
        {
            var dev = G.Device;
            if (st.Player == null) return;
            uint vw = st.Player.PlaybackSession.NaturalVideoWidth, vh = st.Player.PlaybackSession.NaturalVideoHeight;
            if (vw == 0 || vh == 0) return;
            float k = Math.Min(1f, 1920f / vw);
            int fw = Math.Max(2, (int)(vw * k)), fh = Math.Max(2, (int)(vh * k));
            lock (st)
            {
                if (st.Disposed) return;
                if (st.Frame == null || (int)st.Frame.SizeInPixels.Width != fw || (int)st.Frame.SizeInPixels.Height != fh)
                {
                    st.Frame?.Dispose();
                    st.Frame = new CanvasRenderTarget(dev, fw, fh, 96);
                }
                // 12-18：解码线程上拷帧要拿 D2D 的设备锁——UI 线程同时在用同一个设备画，不锁会在 Intel 驱动里崩（igd10umt64xe 0xc0000005）
                using (dev.Lock()) st.Player.CopyFrameToVideoSurface(st.Frame);
                if (st.FirstAt == 0) { st.FirstAt = now; Log.Info($"video wallpaper first frame {(DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds:0} ms since process start"); }
                if (!st.PosterSaved && st.PosterFile != null && now - st.FirstAt > 1200)
                {
                    st.PosterSaved = true;
                    var shot = new CanvasRenderTarget(dev, fw, fh, 96);
                    using (var ds = shot.CreateDrawingSession()) ds.DrawImage(st.Frame);
                    long pos = (long)st.Player.PlaybackSession.Position.TotalMilliseconds;
                    string pf = st.PosterFile;
                    _ = Task.Run(async () => { try { await RwPosterSave(shot, pf); File.WriteAllText(pf + ".pos", pos.ToString()); } finally { shot.Dispose(); } });
                }
                if (!st.First.Task.IsCompleted)
                {
                    var copy = new CanvasRenderTarget(dev, fw, fh, 96);
                    using (var ds = copy.CreateDrawingSession()) ds.DrawImage(st.Frame);
                    if (!st.First.TrySetResult(copy)) copy.Dispose();
                }
                if (st.Surf != null && st.Pw > 0)
                {
                    using var ds = CanvasComposition.CreateDrawingSession(st.Surf);
                    var b = st.Frame.Bounds;
                    double cover = Math.Max(st.Pw / b.Width, st.Ph / b.Height);
                    ds.DrawImage(st.Frame, new Windows.Foundation.Rect((st.Pw - b.Width * cover) / 2, (st.Ph - b.Height * cover) / 2, b.Width * cover, b.Height * cover), b, 1, CanvasImageInterpolation.Linear);
                }
            }
            st.Errors = 0;
        }
        catch (Exception ex)
        {
            if (++st.Errors <= 3 || st.Errors % 100 == 0) Log.Warn($"video wallpaper frame 0x{ex.HResult:X8}: {ex.Message} ({st.Errors})");
            if (st.Errors >= 30)
            {
                // 一直拷不出来（显卡设备丢了 / 解码器不认）：停掉，背景留在最后一帧，别一直重试把驱动拖崩
                st.Broken = true;
                Log.Warn($"video wallpaper stopped after {st.Errors} frame errors: {st.Path}");
                _dq.TryEnqueue(() => { try { st.Player?.Pause(); } catch { } });
            }
        }
    }

    /// <summary>首页那一页：把视频层插在壁纸上面、组件层下面（换页时跟着页面走）。</summary>
    private void RwVideoAttach(CsPage page, RwVideoState st)
    {
        if (page.Rw is not { Disposed: false } rw) return;
        int pw = (int)Math.Ceiling(CsW * CsRaster), ph = (int)Math.Ceiling(CsH * CsRaster);
        lock (st)
        {
            if (st.Surf == null || st.Pw != pw || st.Ph != ph)
            {
                st.Surf?.Dispose();
                st.Surf = G.Surface(pw, ph);
                st.Pw = pw; st.Ph = ph;
                ((CompositionSurfaceBrush)st.Sprite.Brush).Surface = st.Surf;
            }
        }
        (st.Sprite.Parent as ContainerVisual)?.Children.Remove(st.Sprite);
        rw.Back.Children.InsertAbove(st.Sprite, rw.Wall);
        st.Sprite.IsVisible = true;
        if (st.Player != null && st.Player.PlaybackSession.PlaybackState != MediaPlaybackState.Playing) st.Player.Play();
        st.Paused = false;
    }

    private void RwVideoClose()
    {
        if (_rwVideo is not { } st) return;
        _rwVideo = null;
        lock (st)
        {
            st.Disposed = true;
            try
            {
                st.Player?.Pause();
                st.Player?.Dispose();
                st.Cap?.Dispose();
                if (st.Cap is { Desktop: true }) WeIcons(hide: false);
                if (st.Cap != null) WeControl("pause");
                (st.Sprite.Parent as ContainerVisual)?.Children.Remove(st.Sprite);
                st.Sprite.Dispose();
                st.Surf?.Dispose();
                st.Frame?.Dispose();
            }
            catch (ObjectDisposedException) { }
        }
        if (!st.First.TrySetResult(null) && st.First.Task.Result is { } f0) f0.Dispose();   // 首帧归视频状态管，关了才放
    }

    /// <summary>不在首页 / 窗口退到后台时停播，回来再播（省电）。</summary>
    private void RwVideoPause(bool pause)
    {
        if (_rwVideo is not { Disposed: false } st) return;
        st.Paused = pause;
        if (st.Cap is { Desktop: true }) WeIcons(hide: !pause);
        WeControl(st.Cap != null && !pause ? "play" : "pause");   // 视频壁纸游戏库自己播，WE 一直停着
        try { if (pause) st.Player?.Pause(); else if (st.Sprite.Parent != null) st.Player?.Play(); } catch { }
    }
}
