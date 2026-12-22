using System;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Geometry;
using Windows.UI;
using ClawLibrary.Data;

namespace ClawLibrary.Stage;

/// <summary>
/// 12-22 jinyu：有游戏在下载时，首页右上角的圆形下载钮换成那款游戏的封面，外圈一道进度环。
/// 后台每隔一会儿问一次 Steam（下载中 1 s，没在下 4 s，Steam 没开 10 s），变了才重画那颗钮。
/// </summary>
public sealed partial class WallStage
{
    private sealed record DlBadgeState(uint AppId, float Progress, bool Paused);
    private DlBadgeState? _dlBadge;
    private bool _dlBadgeLoop;
    /// <summary>自测用（--state=recdl --dlbadge）：不为 null 时替代 Steam 的真实状态。</summary>
    private DlBadgeState? _dlBadgeFake;
    private bool _dlBadgeFakeOn;
    /// <summary>上一次画钮时封面已经画上了没有（没有就下一拍再画）。</summary>
    private bool _dlBadgeArtShown;

    private void DlBadgeEnsureLoop()
    {
        if (_dlBadgeLoop) return;
        _dlBadgeLoop = true;
        _ = DlBadgeLoop();
    }

    private async Task DlBadgeLoop()
    {
        while (true)
        {
            int wait = 10000;
            try
            {
                var snap = await SteamDownloads.Poll();
                DlBadgeState? next = null;
                if (snap != null)
                {
                    wait = 4000;
                    var (id, item) = DlCurrent(snap);
                    if (id != 0 && item is not { Completed: true })
                    {
                        var ov = snap.Ov is { } o && o.AppId == id ? o : null;
                        float pct = ov != null && ov.Total > 0 ? (float)(ov.Done / (double)ov.Total)
                            : ov != null ? (float)(ov.Percent / 100)
                            : item is { Total: > 0 } ? (float)(item.Done / (double)item.Total) : 0;
                        bool paused = ov == null || ov.Paused || item is { Paused: true };
                        next = new DlBadgeState(id, Math.Clamp(pct, 0, 1), paused);
                        wait = 1000;
                    }
                }
                if (_dlBadgeFake != null || _dlBadgeFakeOn) { _dlBadgeFakeOn = _dlBadgeFake != null; next = _dlBadgeFake; wait = 500; }
                var cur = _dlBadge;
                bool changed = (cur == null) != (next == null)
                    || cur != null && next != null && (cur.AppId != next.AppId || cur.Paused != next.Paused || MathF.Abs(cur.Progress - next.Progress) >= 0.002f);
                // 封面图第一次是异步加载的：还没到手就继续每拍重画，直到画上为止
                if (next != null && !_dlBadgeArtShown) { DlBadgeArt(next.AppId); changed = true; }
                if (changed)
                {
                    _dlBadge = next;
                    foreach (var (page, cg) in _cg.ToList())
                        if (page.Rw is { } rw) CgPaintDl(page, cg, rw);
                }
            }
            catch (Exception ex) { Log.Warn($"dl badge: {ex.Message}"); }
            await Task.Delay(wait);
        }
    }

    private CanvasBitmap? DlBadgeArt(uint id)
    {
        var g = DlGame(id);
        string? path = g?.Art is { } k ? (k.Has('q') ? k.File('q') : k.Has('p') ? k.File('p') : null) : null;
        path ??= $"https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps/{id}/library_600x900.jpg";
        return AgBitmapOf(path);
    }

    /// <summary>圆钮里的封面（裁成圆、居中铺满）+ 外圈进度环；暂停时封面压暗、中间两道竖杠。</summary>
    private void CgDrawDlBadge(CanvasDrawingSession ds, float cx, float cy, DlBadgeState b, Color ink, bool shadow)
    {
        float rCover = CgR - 9, rRing = CgR - 4.5f, stroke = 5f;
        _dlBadgeArtShown = false;
        if (DlBadgeArt(b.AppId) is { } bmp)
        {
            _dlBadgeArtShown = true;
            var sz = bmp.Size;
            float side = (float)Math.Min(sz.Width, sz.Height);
            var src = new Windows.Foundation.Rect((sz.Width - side) / 2, (sz.Height - side) / 2, side, side);
            using var clip = CanvasGeometry.CreateCircle(ds.Device, cx, cy, rCover);
            using (ds.CreateLayer(1, clip))
            {
                ds.DrawImage(bmp, new Windows.Foundation.Rect(cx - rCover, cy - rCover, rCover * 2, rCover * 2), src);
                if (b.Paused) ds.FillCircle(cx, cy, rCover, Color.FromArgb(120, 0, 0, 0));
            }
        }
        else CgDrawDownloadGlyph(ds, cx, cy, ink, shadow);
        if (b.Paused)
        {
            ds.DrawLine(cx - 5.5f, cy - 9, cx - 5.5f, cy + 9, Microsoft.UI.Colors.White, 4.4f, RwRoundStroke);
            ds.DrawLine(cx + 5.5f, cy - 9, cx + 5.5f, cy + 9, Microsoft.UI.Colors.White, 4.4f, RwRoundStroke);
        }

        // 进度环：底轨淡，进度那段用主题渐变，从 12 点顺时针走
        ds.DrawCircle(cx, cy, rRing, Color.FromArgb(shadow || CocoonPalette.Dark ? (byte)70 : (byte)90, ink.R, ink.G, ink.B), stroke);
        if (b.Progress > 0.003f)
        {
            float sweep = MathF.PI * 2 * MathF.Min(b.Progress, 0.9999f);
            using var pb = new CanvasPathBuilder(ds.Device);
            pb.BeginFigure(cx, cy - rRing);
            pb.AddArc(new Vector2(cx, cy), rRing, rRing, -MathF.PI / 2, sweep);
            pb.EndFigure(CanvasFigureLoop.Open);
            using var arc = CanvasGeometry.CreatePath(pb);
            using var br = new CanvasLinearGradientBrush(ds.Device, RwC1, RwC2) { StartPoint = new Vector2(cx - rRing, cy - rRing), EndPoint = new Vector2(cx + rRing, cy + rRing) };
            ds.DrawGeometry(arc, br, stroke, RwRoundStroke);
        }
    }
}
