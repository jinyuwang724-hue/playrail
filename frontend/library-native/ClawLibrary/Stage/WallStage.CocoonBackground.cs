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
    private readonly record struct RwBgSrc(string? Path, bool Video, bool Cover);

    private readonly Dictionary<string, string?> _rwHero = new();

    /// <summary>这一页现在该用什么当背景。</summary>
    private RwBgSrc RwBgSource(CsPage page)
    {
        switch (_prefs.CocoonBg)
        {
            case 0:
                if (page.Sel >= 0 && page.Sel < page.Items.Count && RwHeroArt(page.Items[page.Sel]) is { } hero) return new RwBgSrc(hero, false, true);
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

    private string RwBgKey(RwBgSrc s) => $"{s.Path}|{(s.Path != null && File.Exists(s.Path) ? File.GetLastWriteTimeUtc(s.Path).Ticks : 0)}|{s.Cover}|{CsRaster}";

    /// <summary>外观与主题里换了背景：当前首页马上重新取。</summary>
    private void RwBgChanged()
    {
        if (_cs?.Page is { Style: HomeStyle.Row } p && p.Rw is { Disposed: false }) RwLoadWallpaper(p, entry: false);
    }

    /// <summary>
    /// 游戏横幅画成背景（11-28 jinyu：放大糊掉的整图垫底很丑；逐列拉伸又会拉出竖条纹）：
    ///   横幅按宽铺满、完整显示在顶部。下面是一片很平滑的色场：取横幅下部 30 % 那一带，先缩成 16 × 1 个色块（每块是那一段的平均色），
    ///   再双线性放大回整屏宽、大半径柔化——得到一条和横幅下部颜色左右对应、但没有任何细节和条纹的横向渐变；
    ///   竖向从横幅里接出来，往屏幕底部慢慢压暗。横幅自己下沿 34 % 按平滑曲线渐隐进这片色场。
    /// </summary>
    private static void RwDrawCoverBg(CanvasDrawingSession ds, CanvasBitmap bmp, int pw, int ph)
    {
        var b = bmp.Bounds;
        double k = pw / b.Width;
        float hh = (float)(b.Height * k);
        if (hh >= ph * 0.92f)
        {
            double cover = Math.Max(pw / b.Width, ph / b.Height);
            ds.DrawImage(bmp, new Windows.Foundation.Rect((pw - b.Width * cover) / 2, (ph - b.Height * cover) / 2, b.Width * cover, b.Height * cover), b, 1, CanvasImageInterpolation.HighQualityCubic);
            return;
        }
        var dev = ds.Device;
        float scale = pw / 1920f;
        // 1. 色块：横幅下部 30 % → 先模糊再缩成 16×1（先糊再缩，平均色不会被个别亮点带偏）
        var band = new Windows.Foundation.Rect(b.X, b.Bottom - b.Height * 0.3, b.Width, b.Height * 0.3);
        using var tiny = new CanvasRenderTarget(dev, 16, 1, 96);
        using (var bandCl = new CanvasCommandList(dev))
        {
            using (var s = bandCl.CreateDrawingSession()) s.DrawImage(bmp, new Windows.Foundation.Rect(0, 0, 256, 32), band, 1, CanvasImageInterpolation.HighQualityCubic);
            using var pre = new GaussianBlurEffect { Source = bandCl, BlurAmount = 10, BorderMode = EffectBorderMode.Hard };
            using var s2 = tiny.CreateDrawingSession();
            s2.DrawImage(pre, new Windows.Foundation.Rect(0, 0, 16, 1), new Windows.Foundation.Rect(0, 0, 256, 32), 1, CanvasImageInterpolation.HighQualityCubic);
        }
        // 2. 色场：16×1 双线性放大到整屏，再柔化一遍去掉折线感
        float fieldTop = hh * 0.55f;
        using (var field = new CanvasCommandList(dev))
        {
            using (var s = field.CreateDrawingSession())
                s.DrawImage(tiny, new Windows.Foundation.Rect(-pw / 32.0, fieldTop, pw + pw / 16.0, ph - fieldTop + 200 * scale), new Windows.Foundation.Rect(0, 0, 16, 1), 1, CanvasImageInterpolation.Linear);
            using var smooth = new GaussianBlurEffect { Source = field, BlurAmount = 70 * scale, BorderMode = EffectBorderMode.Hard, Optimization = EffectOptimization.Quality };
            using (ds.CreateLayer(1f, new Windows.Foundation.Rect(0, fieldTop, pw, ph - fieldTop)))
                ds.DrawImage(smooth);
        }
        // 3. 往下压暗（平滑曲线，色标多一点免得出色带）
        var stops = new[]
        {
            new CanvasGradientStop { Position = 0f, Color = Windows.UI.Color.FromArgb(0, 0, 0, 0) },
            new CanvasGradientStop { Position = 0.25f, Color = Windows.UI.Color.FromArgb(22, 0, 0, 0) },
            new CanvasGradientStop { Position = 0.5f, Color = Windows.UI.Color.FromArgb(56, 0, 0, 0) },
            new CanvasGradientStop { Position = 0.75f, Color = Windows.UI.Color.FromArgb(88, 0, 0, 0) },
            new CanvasGradientStop { Position = 1f, Color = Windows.UI.Color.FromArgb(108, 0, 0, 0) },
        };
        using (var dim = new CanvasLinearGradientBrush(ds, stops) { StartPoint = new Vector2(0, hh * 0.8f), EndPoint = new Vector2(0, ph) })
            ds.FillRectangle(0, hh * 0.8f, pw, ph - hh * 0.8f, dim);
        // 4. 横幅，下沿 34 % 按 smoothstep 渐隐
        using var hero = new CanvasCommandList(dev);
        using (var s = hero.CreateDrawingSession()) s.DrawImage(bmp, new Windows.Foundation.Rect(0, 0, pw, hh), b, 1, CanvasImageInterpolation.HighQualityCubic);
        const int N = 9;
        var mstops = new CanvasGradientStop[N];
        for (int i = 0; i < N; i++)
        {
            float t = i / (float)(N - 1), a = 1 - t * t * (3 - 2 * t);
            mstops[i] = new CanvasGradientStop { Position = t, Color = Windows.UI.Color.FromArgb((byte)(a * 255), 255, 255, 255) };
        }
        float f0 = hh * 0.66f;
        using var mask = new CanvasCommandList(dev);
        using (var s = mask.CreateDrawingSession())
        {
            s.FillRectangle(0, 0, pw, f0, Microsoft.UI.Colors.White);
            using var g = new CanvasLinearGradientBrush(s, mstops) { StartPoint = new Vector2(0, f0), EndPoint = new Vector2(0, hh) };
            s.FillRectangle(0, f0, pw, hh - f0 + 1, g);
        }
        using var masked = new AlphaMaskEffect { Source = hero, AlphaMask = mask };
        ds.DrawImage(masked);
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
