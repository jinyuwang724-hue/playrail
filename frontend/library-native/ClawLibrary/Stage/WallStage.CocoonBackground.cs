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
    private readonly record struct RwBgSrc(string? Path, bool Video, bool Cover, string? Anim = null, bool Poster = false);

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
                if (_prefs.CocoonBgPath is { Length: > 0 } cp && File.Exists(cp)) return new RwBgSrc(cp, WallpaperEngineSource.IsVideo(cp), false);
                break;
        }
        if (WallpaperEngineSource.Current() is { } we) return new RwBgSrc(we.File, we.Video, false);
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
    private string RwBgKey(RwBgSrc s) => $"{s.Path}|{(s.Path != null && File.Exists(s.Path) ? File.GetLastWriteTimeUtc(s.Path).Ticks : 0)}|{s.Cover}|{CsRaster}";

    /// <summary>外观与主题里换了背景：当前首页马上重新取。</summary>
    private void RwBgChanged()
    {
        if (_cs?.Page is { Style: HomeStyle.Row } p && p.Rw is { Disposed: false }) RwLoadWallpaper(p, entry: false);
    }

    /// <summary>
    /// 游戏横幅画成背景（11-29 jinyu：横幅要大，至少盖到未选中封面的上沿；横幅和模糊之间的过渡要柔，不能僵）：
    ///   横幅等比放大到屏高 90 %，宽出屏幕的部分左右居中裁掉（11-30 jinyu：改回 0.1.361 的样子）；
    ///   下面三层叠着：① 横幅下部取 16 段平均色的平滑色场（往下慢慢压暗）；② 同一张横幅的大半径模糊版，
    ///   从横幅 45 % 高处开始出现、到底边渐隐；③ 清晰的横幅，从 50 % 到 92 % 渐隐。
    ///   于是往下看是「清晰 → 渐渐变糊 → 只剩颜色」，没有一条明显的分界。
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

    private static void RwDrawCoverBg(CanvasDrawingSession ds, CanvasBitmap bmp0, int pw, int ph, bool sharp = true)
    {
        using var bmp = RwTone(bmp0);
        var b = bmp0.Bounds;
        var dev = ds.Device;
        float scale = pw / 1920f;
        double k = Math.Max(pw / b.Width, ph * 0.9 / b.Height);   // 11-29：再放大，模糊区压到卡片后面（卡片上沿约 0.6 屏高）
        float hw = (float)(b.Width * k), hh = (float)(b.Height * k), hx = (pw - hw) / 2;
        var heroRect = new Windows.Foundation.Rect(hx, 0, hw, hh);
        if (hh >= ph * 0.98f)
        {
            double cover = Math.Max(pw / b.Width, ph / b.Height);
            ds.DrawImage(bmp, new Windows.Foundation.Rect((pw - b.Width * cover) / 2, (ph - b.Height * cover) / 2, b.Width * cover, b.Height * cover), b, 1, CanvasImageInterpolation.HighQualityCubic);
            return;
        }
        // ① 色场：只取屏幕里看得见的那段横幅的下部 30 %
        double visX = b.X + (-hx) / k, visW = pw / k;
        var band = new Windows.Foundation.Rect(visX, b.Bottom - b.Height * 0.3, visW, b.Height * 0.3);
        using var tiny = new CanvasRenderTarget(dev, 16, 1, 96);
        using (var bandCl = new CanvasCommandList(dev))
        {
            using (var s = bandCl.CreateDrawingSession()) s.DrawImage(bmp, new Windows.Foundation.Rect(0, 0, 256, 32), band, 1, CanvasImageInterpolation.HighQualityCubic);
            using var pre = new GaussianBlurEffect { Source = bandCl, BlurAmount = 10, BorderMode = EffectBorderMode.Hard };
            using var s2 = tiny.CreateDrawingSession();
            s2.DrawImage(pre, new Windows.Foundation.Rect(0, 0, 16, 1), new Windows.Foundation.Rect(0, 0, 256, 32), 1, CanvasImageInterpolation.HighQualityCubic);
        }
        float fieldTop = hh * 0.62f;
        using (var field = new CanvasCommandList(dev))
        {
            using (var s = field.CreateDrawingSession())
                s.DrawImage(tiny, new Windows.Foundation.Rect(-pw / 32.0, fieldTop, pw + pw / 16.0, ph - fieldTop + 200 * scale), new Windows.Foundation.Rect(0, 0, 16, 1), 1, CanvasImageInterpolation.Linear);
            using var smooth = new GaussianBlurEffect { Source = field, BlurAmount = 70 * scale, BorderMode = EffectBorderMode.Hard, Optimization = EffectOptimization.Quality };
            using (ds.CreateLayer(1f, new Windows.Foundation.Rect(0, fieldTop, pw, ph - fieldTop)))
                ds.DrawImage(smooth);
        }
        // ② 模糊横幅：45 % → 100 % 渐隐
        using var hero = new CanvasCommandList(dev);
        using (var s = hero.CreateDrawingSession()) s.DrawImage(bmp, heroRect, b, 1, CanvasImageInterpolation.HighQualityCubic);
        using (var blurred = new GaussianBlurEffect { Source = hero, BlurAmount = 34 * scale, BorderMode = EffectBorderMode.Hard, Optimization = EffectOptimization.Quality })
        using (var m = RwFadeMask(dev, pw, hh, hh * 0.66f, hh))
        using (var masked = new AlphaMaskEffect { Source = blurred, AlphaMask = m })
            ds.DrawImage(masked);
        // 往下压暗（盖在色场和模糊层上，清晰横幅不受影响）
        var stops = new[]
        {
            new CanvasGradientStop { Position = 0f, Color = Windows.UI.Color.FromArgb(0, 0, 0, 0) },
            new CanvasGradientStop { Position = 0.3f, Color = Windows.UI.Color.FromArgb(24, 0, 0, 0) },
            new CanvasGradientStop { Position = 0.6f, Color = Windows.UI.Color.FromArgb(60, 0, 0, 0) },
            new CanvasGradientStop { Position = 1f, Color = Windows.UI.Color.FromArgb(104, 0, 0, 0) },
        };
        using (var dim = new CanvasLinearGradientBrush(ds, stops) { StartPoint = new Vector2(0, hh * 0.72f), EndPoint = new Vector2(0, ph) })
            ds.FillRectangle(0, hh * 0.72f, pw, ph - hh * 0.72f, dim);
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
        public required MediaPlayer Player;
        public required SpriteVisual Sprite;
        public CanvasRenderTarget? Frame;
        public CompositionDrawingSurface? Surf;
        public int Pw, Ph;
        public readonly TaskCompletionSource<CanvasBitmap?> First = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Disposed;
    }

    private RwVideoState? _rwVideo;

    private RwVideoState RwVideoOpen(string path)
    {
        if (_rwVideo is { Disposed: false } v && v.Path == path) return v;
        RwVideoClose();
        var player = new MediaPlayer { IsLoopingEnabled = true, IsMuted = true, IsVideoFrameServerEnabled = true, AutoPlay = true };
        var sprite = G.Sprite(G.C.CreateSurfaceBrush(), relative: false);
        sprite.Size = new Vector2(CsW, CsH);
        var st = new RwVideoState { Path = path, Player = player, Sprite = sprite };
        player.VideoFrameAvailable += (_, _) => RwVideoFrame(st);
        player.MediaFailed += (_, e) => { Log.Warn($"video wallpaper {path}: {e.ErrorMessage}"); st.First.TrySetResult(null); };
        player.Source = MediaSource.CreateFromUri(new Uri(path));
        _rwVideo = st;
        Log.Info($"video wallpaper open {path}");
        return st;
    }

    private void RwVideoFrame(RwVideoState st)
    {
        if (st.Disposed) return;
        try
        {
            var dev = G.Device;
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
                st.Player.CopyFrameToVideoSurface(st.Frame);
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
        }
        catch (Exception ex) { Log.Warn($"video wallpaper frame: {ex.Message}"); }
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
        rw.Root.Children.InsertAbove(st.Sprite, rw.Wall);
        st.Sprite.IsVisible = true;
        if (st.Player.PlaybackSession.PlaybackState != MediaPlaybackState.Playing) st.Player.Play();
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
                st.Player.Pause();
                st.Player.Dispose();
                (st.Sprite.Parent as ContainerVisual)?.Children.Remove(st.Sprite);
                st.Sprite.Dispose();
                st.Surf?.Dispose();
                st.Frame?.Dispose();
            }
            catch (ObjectDisposedException) { }
        }
        st.First.TrySetResult(null);
    }

    /// <summary>不在首页 / 窗口退到后台时停播，回来再播（省电）。</summary>
    private void RwVideoPause(bool pause)
    {
        if (_rwVideo is not { Disposed: false } st) return;
        try { if (pause) st.Player.Pause(); else if (st.Sprite.Parent != null) st.Player.Play(); } catch { }
    }
}
