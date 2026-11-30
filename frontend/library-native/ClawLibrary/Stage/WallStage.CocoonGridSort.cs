// Steam / 本地页（单行样式的网格）的排序与筛选（11-30 jinyu：不要子页面，直接放在页面上）：
//   顶栏左上页签面板右边两颗和它同一种磨砂容器的胶囊：「排序图标 + 最近游玩 ▾」「漏斗图标 + 全部 ▾」。
//   焦点：网格第一行按 ↑ 进页签面板，页签最右再按 → 到排序胶囊、再 → 到筛选胶囊；← 回去，↓ 回网格。
//   A 在胶囊上直接换到下一项（排序：最近游玩 / 名称 / 游玩时长；筛选：全部 / 已安装 / 玩过 / 没玩过），网格原地重排，焦点留在胶囊上。
//   两项存在 ui.ini（gridSort / gridFilter），Steam 和本地共用。
using System.Numerics;
using ClawLibrary.Data;
using ClawLibrary.Engine;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using Windows.UI;
using Colors = Microsoft.UI.Colors;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private static readonly string[] CgSorts = { "最近游玩", "名称", "游玩时长" };
    private static readonly string[] CgFilters = { "全部", "已安装", "玩过", "没玩过" };
    /// <summary>PanelFocus 里胶囊的编号（页签是 0–2）。</summary>
    private const int CgSortFocus = 10, CgFilterFocus = 11;
    private const float CgX0 = 330, CgY = 23, CgH = 112, CgGap = 18;

    private sealed class CgState
    {
        public SpriteVisual Sort = null!, Filter = null!, Cur = null!;
        public CompositionDrawingSurface? SortSurf, FilterSurf, CurSurf;
        public (float X, float W) SortBox, FilterBox;
    }

    private readonly Dictionary<CsPage, CgState> _cg = new();
    /// <summary>A 换了排序 / 筛选、页面重建以后，焦点回到这颗胶囊上。</summary>
    private int _cgFocusNext = -1;

    private List<LibraryItem> CgSortFilter(IEnumerable<LibraryItem> items)
    {
        var list = _prefs.GridFilter switch
        {
            1 => items.Where(g => g.Installed),
            2 => items.Where(g => g.LastPlayed is > 0 || g.PlaytimeH is > 0),
            3 => items.Where(g => g.LastPlayed is not > 0 && g.PlaytimeH is not > 0),
            _ => items,
        };
        return _prefs.GridSort switch
        {
            1 => list.OrderBy(g => g.Title, StringComparer.Create(new System.Globalization.CultureInfo("zh-CN"), true)).ToList(),
            2 => list.OrderByDescending(g => g.PlaytimeH ?? 0).ThenByDescending(g => g.LastPlayed ?? long.MinValue).ToList(),
            _ => list.ToList(),   // 进来时已经按最近游玩排好
        };
    }

    /// <summary>Steam / 本地页搭好以后挂上两颗胶囊。</summary>
    private void CgAttach(CsPage page)
    {
        if (page.Tab is not (2 or 3) || page.Rw is not { } rw || _cg.ContainsKey(page)) return;
        SpriteVisual Sp() => G.Sprite(G.C.CreateSurfaceBrush(), relative: false);
        var cg = new CgState { Sort = Sp(), Filter = Sp(), Cur = Sp() };
        _cg[page] = cg;
        foreach (var v in new Visual[] { cg.Sort, cg.Filter, cg.Cur }) rw.Ui.Children.InsertAtTop(v);
        cg.Cur.Opacity = 0;
        if (_cgFocusNext >= 0)
        {
            rw.PanelFocus = _cgFocusNext;
            _cgFocusNext = -1;
            foreach (var v in new Visual[] { rw.Glow, rw.Line, rw.Rim, rw.RGlow, rw.RLine, rw.RRim }) v.Opacity = 0;
            RwLayoutGrid(page, animate: false);
        }
        CgPaint(page);
    }

    private void CgDispose(CsPage page)
    {
        if (!_cg.Remove(page, out var cg)) return;
        foreach (var s in new[] { cg.SortSurf, cg.FilterSurf, cg.CurSurf }) s?.Dispose();
    }

    /// <summary>两颗胶囊（同顶部面板的磨砂）和焦点括号。磨砂按壁纸取，壁纸换了跟着 RwPaintPanels 重画。</summary>
    private void CgPaint(CsPage page)
    {
        if (!_cg.TryGetValue(page, out var cg) || page.Rw is not { Sharp: not null, Soft: not null } rw) return;
        float x = CgX0;
        cg.SortBox = CgPill(rw, ref cg.SortSurf, cg.Sort, x, CgSorts[_prefs.GridSort], sort: true);
        x += cg.SortBox.W + CgGap;
        cg.FilterBox = CgPill(rw, ref cg.FilterSurf, cg.Filter, x, CgFilters[_prefs.GridFilter], sort: false);
        int f = rw.PanelFocus;
        if (f is CgSortFocus or CgFilterFocus)
        {
            var box = f == CgSortFocus ? cg.SortBox : cg.FilterBox;
            float pad = 40;
            float R = CsRaster;
            cg.CurSurf ??= G.Surface((int)Math.Ceiling(1000 * R), (int)Math.Ceiling((CgH + pad * 2) * R));
            ((CompositionSurfaceBrush)cg.Cur.Brush).Surface = cg.CurSurf;
            cg.Cur.Size = new Vector2(1000, CgH + pad * 2);
            cg.Cur.Offset = new Vector3(box.X - pad, CgY - pad, 0);
            using (var ds = CanvasComposition.CreateDrawingSession(cg.CurSurf))
            {
                ds.Clear(Colors.Transparent);
                ds.Transform = Matrix3x2.CreateScale(R);
                RaFocusRect(ds, pad, pad, box.W, CgH, 36);
            }
            cg.Cur.StopAnimation("Opacity");
            cg.Cur.Opacity = 1;
        }
        else cg.Cur.Opacity = 0;
    }

    private (float X, float W) CgPill(RwChrome rw, ref CompositionDrawingSurface? surf, SpriteVisual sprite, float x, string value, bool sort)
    {
        float padX = 34, icon = 40, gapI = 16, caret = 30;
        float textW;
        using (var tf0 = new CanvasTextFormat { FontFamily = RmFont(value), FontSize = 34, FontWeight = RsWt(value, 500), WordWrapping = CanvasWordWrapping.NoWrap })
        using (var lay = new CanvasTextLayout(G.Device, value, tf0, 1000, CgH)) textW = (float)lay.LayoutBounds.Width;
        float w = padX + icon + gapI + textW + 14 + caret + padX - 6;
        var box = (X: x, Y: CgY, W: w, H: CgH, R: 36f, Kind: 0);
        RwPanel(rw, ref surf, sprite, box, rw.Raster, ds =>
        {
            var ink = RwInk;
            float cy = CgY + CgH / 2, ix = x + padX;
            if (sort)
            {
                // 排序：三条由长到短的横线
                for (int k = 0; k < 3; k++) ds.FillRoundedRectangle(ix, cy - 15 + k * 12, icon - k * 11, 6, 3, 3, ink);
            }
            else
            {
                // 筛选：漏斗
                using var pb = new CanvasPathBuilder(ds.Device);
                pb.BeginFigure(ix, cy - 16); pb.AddLine(ix + icon, cy - 16); pb.AddLine(ix + icon * 0.6f, cy + 2);
                pb.AddLine(ix + icon * 0.6f, cy + 16); pb.AddLine(ix + icon * 0.4f, cy + 11); pb.AddLine(ix + icon * 0.4f, cy + 2);
                pb.EndFigure(CanvasFigureLoop.Closed);
                using var funnel = CanvasGeometry.CreatePath(pb);
                ds.FillGeometry(funnel, ink);
            }
            using var tf = new CanvasTextFormat { FontFamily = RmFont(value), FontSize = 34, FontWeight = RsWt(value, 500), WordWrapping = CanvasWordWrapping.NoWrap, VerticalAlignment = CanvasVerticalAlignment.Center };
            float tx = ix + icon + gapI;
            ds.DrawText(value, new Windows.Foundation.Rect(tx, CgY, textW + 6, CgH), ink, tf);
            // ▾
            float cx = tx + textW + 14 + caret / 2;
            using var tri = new CanvasPathBuilder(ds.Device);
            tri.BeginFigure(cx - 9, cy - 4); tri.AddLine(cx + 9, cy - 4); tri.AddLine(cx, cy + 7); tri.EndFigure(CanvasFigureLoop.Closed);
            using var g = CanvasGeometry.CreatePath(tri);
            ds.FillGeometry(g, ink);
        });
        return (x, w);
    }

    /// <summary>页签面板里横着走：最右的页签再往右到排序、筛选胶囊。处理了返回 true。</summary>
    private bool CgMove(CsPage p, RwChrome rw, Direction dir)
    {
        if (!_cg.ContainsKey(p)) return false;
        int f = rw.PanelFocus;
        if (f is CgSortFocus or CgFilterFocus)
        {
            if (dir == Direction.Right && f == CgSortFocus) { rw.PanelFocus = CgFilterFocus; CuePan(0.4f); CgPaint(p); return true; }
            if (dir == Direction.Left && f == CgFilterFocus) { rw.PanelFocus = CgSortFocus; CuePan(-0.4f); CgPaint(p); return true; }
            if (dir == Direction.Left && f == CgSortFocus)
            {
                var shown = RwTabsShown();
                rw.PanelFocus = Array.IndexOf(RwTabs, shown[^1]);
                CuePan(-0.4f);
                CgPaint(p);
                RwRingTo(rw, rw.PanelFocus, show: true, move: false);
                return true;
            }
            if (dir == Direction.Right) { Cue(Sfx.Bump, pan: 0.6f); return true; }
            return false;   // ↓ 回网格、↑ 撞墙：交给原来的处理
        }
        if (dir == Direction.Right && f >= 0 && RwTabsShown() is { Count: > 0 } tabs && RwTabs[f] == tabs[^1])
        {
            RwRingTo(rw, f, show: false, move: false);
            rw.PanelFocus = CgSortFocus;
            CuePan(0.4f);
            CgPaint(p);
            return true;
        }
        return false;
    }

    /// <summary>A 在胶囊上：换到下一项，当前页原地重排，焦点留在这颗胶囊上。</summary>
    private bool CgActivate(CsPage p, RwChrome rw)
    {
        int f = rw.PanelFocus;
        if (f != CgSortFocus && f != CgFilterFocus) return false;
        var next = f == CgSortFocus ? _prefs with { GridSort = (_prefs.GridSort + 1) % CgSorts.Length } : _prefs with { GridFilter = (_prefs.GridFilter + 1) % CgFilters.Length };
        Cue(Sfx.Activate);
        _csSpotForce = CsSpotItem()?.Id;
        _cgFocusNext = f;
        SaveUi(next);
        CsRebuild();
        return true;
    }
}
