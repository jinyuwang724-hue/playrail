// Cocoon 首页背景（11-28 jinyu：外观与主题 › 背景）：游戏封面 / 桌面壁纸（兼容 Wallpaper Engine）/ 自定义图片或视频。
//   游戏封面 = 焦点游戏的横幅大图，按原比例完整铺在顶部，下面用它自己放大模糊、压暗的色场接上（不裁切，见 design-full-cover-art）；
//   焦点停 0.26 秒再换，新背景在旧背景上淡入。视频（WE 视频壁纸、自定义视频）在首页那一页静音循环播放，
//   顶部玻璃条的磨砂取视频第一帧；网格页（Steam / 本地）用压暗的第一帧，不播。
using System.Numerics;
using ClawLibrary.Data;
using ClawLibrary.Engine;
using Microsoft.Graphics.Canvas;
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
    /// 游戏横幅画成背景：横幅按宽铺满、完整显示在顶部，下沿 30 % 渐隐；底下先铺同一张图放大到盖满屏、模糊 40、压到 55 % 亮度的色场。
    /// </summary>
    private static void RwDrawCoverBg(CanvasDrawingSession ds, CanvasBitmap bmp, int pw, int ph)
    {
        var b = bmp.Bounds;
        double cover = Math.Max(pw / b.Width, ph / b.Height);
        var fill = new Windows.Foundation.Rect((pw - b.Width * cover) / 2, (ph - b.Height * cover) / 2, b.Width * cover, b.Height * cover);
        using (var cl = new CanvasCommandList(ds))
        {
            using (var s = cl.CreateDrawingSession()) s.DrawImage(bmp, fill, b, 1, CanvasImageInterpolation.Linear);
            using var blur = new GaussianBlurEffect { Source = cl, BlurAmount = 40 * pw / 1920f, BorderMode = EffectBorderMode.Hard };
            using var dim = new ColorMatrixEffect { Source = blur, ColorMatrix = new Matrix5x4 { M11 = 0.55f, M22 = 0.55f, M33 = 0.55f, M44 = 1 } };
            ds.DrawImage(dim);
        }
        double k = pw / b.Width;
        float hh = (float)(b.Height * k);
        if (hh >= ph) { ds.DrawImage(bmp, fill, b, 1, CanvasImageInterpolation.HighQualityCubic); return; }
        using var hero = new CanvasCommandList(ds);
        using (var s = hero.CreateDrawingSession()) s.DrawImage(bmp, new Windows.Foundation.Rect(0, 0, pw, hh), b, 1, CanvasImageInterpolation.HighQualityCubic);
        using var mask = new CanvasCommandList(ds);
        using (var s = mask.CreateDrawingSession())
        using (var g = new Microsoft.Graphics.Canvas.Brushes.CanvasLinearGradientBrush(s, Microsoft.UI.Colors.White, Windows.UI.Color.FromArgb(0, 255, 255, 255)) { StartPoint = new Vector2(0, hh * 0.7f), EndPoint = new Vector2(0, hh) })
            s.FillRectangle(0, 0, pw, hh, g);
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
