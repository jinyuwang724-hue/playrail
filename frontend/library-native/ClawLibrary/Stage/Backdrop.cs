// 首次启动引导（WallStage.Oobe.cs）的背景：斜着交错滑动的胶片封面墙。
// 四条胶片图集在后台线程拼好（每条 12 张 600×900 封面），每帧按时间平移、旋转 15° 画到整屏，再压一层暗色。
// 画布不低于 1 倍像素、总像素不超过 1920×1080，再拉伸到全屏。
using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using Windows.Foundation;
using Windows.UI;

namespace ClawLibrary.Stage;

public sealed class Backdrop : IDisposable
{
    private const float LaneOverlap = .86f, Angle = -15 * MathF.PI / 180, Velocity = 28, Darkness = .7f;
    private static readonly Color Accent = Gfx.Rgba(0xfd, 0x5c, 0x47);

    private readonly Gfx _g;
    public readonly ContainerVisual Root;
    private readonly CompositionSurfaceBrush _brush;
    private readonly object _gate = new();
    private CompositionDrawingSurface? _surface;
    private CanvasRenderTarget? _frame;
    private int _cw, _ch;
    private bool _running, _dirty = true, _stop;
    private double _time;
    public float Dpi = 1;

    private string[] _coverPaths = Array.Empty<string>();
    private CanvasRenderTarget[]? _atlases;
    private Action<Action>? _post;
    private int _version, _pendingWidth;

    public Backdrop(Gfx g)
    {
        _g = g;
        Root = g.Container();
        _brush = g.C.CreateSurfaceBrush();
        _brush.Stretch = CompositionStretch.Fill;
        Root.Children.InsertAtTop(g.Sprite(g.Solid(Theme.Bg)));
        Root.Children.InsertAtTop(g.Sprite(_brush));
    }

    /// <summary>按视口建画布。</summary>
    public void Build(float w, float h)
    {
        double scale = Math.Max(Dpi, 1);
        double px = w * scale * h * scale, maxPixels = 1920 * 1080;
        if (px > maxPixels) scale *= Math.Sqrt(maxPixels / px);
        int cw = Math.Max(1, (int)Math.Round(w * scale)), ch = Math.Max(1, (int)Math.Round(h * scale));
        if (cw == _cw && ch == _ch && _surface != null) { LoadAtlases(); return; }
        lock (_gate)
        {
            _cw = cw; _ch = ch;
            _frame?.Dispose(); _frame = null;
            try
            {
                _surface = _g.Surface(cw, ch);
                _brush.Surface = _surface;
                using (var ds = CanvasComposition.CreateDrawingSession(_surface)) ds.Clear(Theme.Bg);
                _dirty = true;
            }
            catch (Exception ex) { Log.Error("film surface", ex); _surface = null; }
        }
        Log.Info($"film backdrop canvas {cw}x{ch} (pixel ratio {scale:F3})");
        LoadAtlases(force: true);
    }

    /// <summary>开 / 停（停的时候画面定在最后一帧）。</summary>
    public void Run(bool on)
    {
        lock (_gate) { if (on && !_running) _dirty = true; _running = on; }
    }

    /// <summary>还要不要逐帧画。</summary>
    public bool NeedsFrames => !_stop && _surface != null && ((_running && _atlases != null) || _dirty);

    /// <summary>画一帧（UI 线程，合成器的帧上）。</summary>
    public void FrameNow(double dtMs)
    {
        lock (_gate)
        {
            if (_stop || _surface == null) return;
            bool animate = _running && _atlases != null;
            if (!animate && !_dirty) return;
            if (animate) _time += dtMs / 1000;
            _dirty = false;
            try
            {
                _frame ??= new CanvasRenderTarget(_g.Device, _cw, _ch, 96);
                using (var ds = _frame.CreateDrawingSession()) DrawWall(ds);
                using (var ds = CanvasComposition.CreateDrawingSession(_surface)) ds.DrawImage(_frame);
            }
            catch (Exception ex) { Log.Error("film frame", ex); _surface = null; }
        }
    }

    /// <summary>封面来源是 Steam 的 600×900 竖封面。</summary>
    public void SetFilmCovers(IEnumerable<string> paths, Action<Action> post)
    {
        var next = paths.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        _post = post;
        if (_coverPaths.SequenceEqual(next, StringComparer.OrdinalIgnoreCase)) return;
        _coverPaths = next;
        if (next.Length == 0) Release();
        else LoadAtlases(force: true);
    }

    private void LoadAtlases(bool force = false)
    {
        var post = _post;
        var paths = _coverPaths;
        int width = _cw;
        if (post == null || width == 0 || _ch == 0 || paths.Length == 0) return;
        if (!force && (_atlases != null || _pendingWidth == width)) return;
        int version = ++_version;
        _pendingWidth = width;
        _ = Task.Run(async () =>
        {
            CanvasRenderTarget[]? ready = null;
            try
            {
                ready = await BuildAtlases(paths, width);
                var complete = ready;
                post(() =>
                {
                    if (_stop || version != _version) { DisposeAtlases(complete); return; }
                    lock (_gate)
                    {
                        DisposeAtlases(_atlases);
                        _atlases = complete;
                        _pendingWidth = 0;
                        _dirty = true;
                    }
                });
            }
            catch (Exception ex)
            {
                DisposeAtlases(ready);
                post(() => { if (version == _version) _pendingWidth = 0; });
                Log.Warn($"film covers: {ex.Message}");
            }
        });
    }

    private async Task<CanvasRenderTarget[]> BuildAtlases(string[] paths, int width)
    {
        const int lanes = 4, framesPerLane = 12;
        int coverW = Math.Clamp(width / 10, 120, 184), coverH = coverW * 3 / 2;
        int edge = Math.Max(17, coverW / 9);
        int pitch = coverW + 9;
        int band = coverH + edge * 2;
        int atlasW = pitch * framesPerLane, atlasH = band;
        const int holeInset = 5, holeShort = 8, holeLong = 14, holeStep = 32;
        int count = Math.Min(lanes * framesPerLane, paths.Length);
        var selected = Enumerable.Range(0, count).Select(i => paths[i * paths.Length / count]).ToArray();
        var atlases = new CanvasRenderTarget[lanes];
        try
        {
            for (int lane = 0; lane < lanes; lane++)
            {
                var atlas = new CanvasRenderTarget(_g.Device, atlasW, atlasH, 96);
                atlases[lane] = atlas;
                using (var ds = atlas.CreateDrawingSession())
                {
                    ds.Clear(Gfx.Rgba(0x0b, 0x0c, 0x11));
                    ds.FillRectangle(0, 0, atlasW, edge, Gfx.Rgba(0x18, 0x1a, 0x20));
                    ds.FillRectangle(0, edge + coverH, atlasW, edge, Gfx.Rgba(0x18, 0x1a, 0x20));
                    ds.DrawLine(0, edge - 1, atlasW, edge - 1, Gfx.Rgba(0x4b, 0x49, 0x4d), 1);
                    ds.DrawLine(0, edge + coverH, atlasW, edge + coverH, Gfx.Rgba(0x4b, 0x49, 0x4d), 1);
                    for (int x = 9; x < atlasW; x += holeStep)
                    {
                        ds.FillRoundedRectangle(new Rect(x, holeInset, holeLong, holeShort), 2, 2, Gfx.Rgba(0x6e, 0x70, 0x77));
                        ds.FillRoundedRectangle(new Rect(x, band - holeInset - holeShort, holeLong, holeShort), 2, 2, Gfx.Rgba(0x6e, 0x70, 0x77));
                    }
                }
                for (int frame = 0; frame < framesPerLane; frame++)
                {
                    if (selected.Length == 0) break;
                    var path = selected[(lane * framesPerLane + frame) % selected.Length];
                    try
                    {
                        using var cover = await CanvasBitmap.LoadAsync(_g.Device, path, 96);
                        float x = frame * pitch + 4, y = edge;
                        using var ds = atlas.CreateDrawingSession();
                        ds.DrawImage(cover, new Rect(x, y, coverW, coverH), cover.Bounds, 1, CanvasImageInterpolation.HighQualityCubic);
                        ds.DrawRectangle(new Rect(x + .5, y + .5, coverW - 1, coverH - 1), Gfx.Rgba(0x8a, 0x88, 0x84), 1);
                    }
                    catch (Exception ex) { Log.Warn($"film cover {Path.GetFileName(Path.GetDirectoryName(path))}: {ex.Message}"); }
                }
            }
            return atlases;
        }
        catch { DisposeAtlases(atlases); throw; }
    }

    private void DrawWall(CanvasDrawingSession ds)
    {
        ds.Clear(Gfx.Rgba(0x08, 0x09, 0x0f));
        if (_atlases is { Length: > 0 } atlases)
        {
            float sin = MathF.Abs(MathF.Sin(Angle)), cos = MathF.Abs(MathF.Cos(Angle));
            float period = atlases[0].SizeInPixels.Width, band = atlases[0].SizeInPixels.Height;
            float lanePitch = band * LaneOverlap;
            float axisExtent = cos * _cw + sin * _ch, crossExtent = sin * _cw + cos * _ch;
            float crossStart = (_ch - crossExtent) / 2 - band;
            float axisPad = (axisExtent - _cw) / 2 + band;
            int rows = (int)Math.Ceiling((crossExtent + 2 * band) / lanePitch) + 1;
            var transform = ds.Transform;
            ds.Transform = Matrix3x2.CreateRotation(Angle, new Vector2(_cw / 2f, _ch / 2f));
            for (int row = 0; row < rows; row++)
            {
                float cross = crossStart + row * lanePitch;
                int direction = row % 2 == 0 ? 1 : -1;
                double travel = row * 287.0 + direction * _time * Velocity;
                float phase = (float)((travel % period + period) % period);
                var atlas = atlases[row % atlases.Length];
                for (float axis = -axisPad - period + phase; axis < _cw + axisPad; axis += period)
                    ds.DrawImage(atlas, axis, cross);
            }
            ds.Transform = transform;
        }
        var tint = Gfx.Rgba((byte)(Accent.R * .28f), (byte)(Accent.G * .28f), (byte)(Accent.B * .28f));
        ds.FillRectangle(0, 0, _cw, _ch, Gfx.WithAlpha(tint, Darkness * .82f));
        using var shade = new CanvasLinearGradientBrush(_g.Device, new[] {
            new CanvasGradientStop { Position = 0, Color = Gfx.WithAlpha(Gfx.Rgba(0, 0, 0), Darkness * .11f) },
            new CanvasGradientStop { Position = .6f, Color = Gfx.WithAlpha(Gfx.Rgba(0, 0, 0), Darkness * .37f) },
            new CanvasGradientStop { Position = 1, Color = Gfx.WithAlpha(Gfx.Rgba(0, 0, 0), Darkness * .75f) },
        }) { StartPoint = Vector2.Zero, EndPoint = new Vector2(_cw, _ch) };
        ds.FillRectangle(0, 0, _cw, _ch, shade);
    }

    private static void DisposeAtlases(CanvasRenderTarget[]? atlases)
    {
        if (atlases == null) return;
        foreach (var atlas in atlases) atlas?.Dispose();
    }

    private void Release()
    {
        ++_version;
        _pendingWidth = 0;
        lock (_gate) { DisposeAtlases(_atlases); _atlases = null; _dirty = true; }
    }

    public void Dispose()
    {
        _stop = true;
        ++_version;
        lock (_gate)
        {
            DisposeAtlases(_atlases); _atlases = null;
            _frame?.Dispose(); _frame = null;
            _surface = null;
        }
    }
}
