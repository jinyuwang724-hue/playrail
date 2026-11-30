// Steam / 本地页（单行样式的网格）的工具行（11-30 jinyu：不放在顶栏那一级、不用顶栏的磨砂，用 Cocoon 自己的容器）：
//   顶栏下面、网格上面单独一行：左边两颗 Cocoon 下拉胶囊（白底、淡投影、细描边、右边小三角）——排序、筛选；
//   右边是焦点游戏的名字和游玩信息，写法照 Steam 库：「游戏时间 12.5 小时 · 最后运行 11月24日」。
//   焦点：网格第一行按 ↑ 先到排序胶囊（← → 在两颗之间），再 ↑ 才进页签面板；↓ 回网格。
//   A 在胶囊上换到下一项，网格原地重排，焦点留在胶囊上。两项存在 ui.ini（gridSort / gridFilter），Steam 和本地共用。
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
    private static readonly string[] CgSorts = { "最近游玩", "按名称", "按游戏时间" };
    private static readonly string[] CgFilters = { "全部游戏", "已安装", "玩过的", "没玩过的" };
    /// <summary>PanelFocus 里胶囊的编号（页签是 0–2）。</summary>
    private const int CgSortFocus = 10, CgFilterFocus = 11;
    private const float CgBarY = 150, CgBarH = 92, CgY = 164, CgH = 64, CgGap = 18;

    private sealed class CgState
    {
        public SpriteVisual Bar = null!, Cur = null!;
        public CompositionDrawingSurface? BarSurf, CurSurf;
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
        var cg = new CgState { Bar = Sp(), Cur = Sp() };
        _cg[page] = cg;
        // 工具行跟着页面内容走（切页签时和网格一起滑），焦点括号在它上面
        page.Content.Children.InsertAtTop(cg.Bar);
        page.Content.Children.InsertAtTop(cg.Cur);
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
        foreach (var s in new[] { cg.BarSurf, cg.CurSurf }) s?.Dispose();
    }

    /// <summary>工具行：两颗 Cocoon 下拉胶囊 + 焦点游戏的名字和游玩信息；焦点在胶囊上时画括号。</summary>
    private void CgPaint(CsPage page)
    {
        if (!_cg.TryGetValue(page, out var cg) || page.Rw is not { } rw) return;
        float R = CsRaster, x0 = RgX0;
        cg.BarSurf ??= G.Surface((int)Math.Ceiling(CsW * R), (int)Math.Ceiling(CgBarH * R));
        ((CompositionSurfaceBrush)cg.Bar.Brush).Surface = cg.BarSurf;
        cg.Bar.Size = new Vector2(CsW, CgBarH);
        cg.Bar.Offset = new Vector3(0, CgBarY, 0);
        using (var ds = CanvasComposition.CreateDrawingSession(cg.BarSurf))
        {
            ds.Clear(Colors.Transparent);
            ds.Transform = Matrix3x2.CreateTranslation(0, -CgBarY) * Matrix3x2.CreateScale(R);
            float x = x0;
            cg.SortBox = (x, CgPillW(CgSorts[_prefs.GridSort]));
            RsPaintPickPill(ds, x, CgY, cg.SortBox.W, CgH, CgSorts[_prefs.GridSort], false, 28);
            x += cg.SortBox.W + CgGap;
            cg.FilterBox = (x, CgPillW(CgFilters[_prefs.GridFilter]));
            RsPaintPickPill(ds, x, CgY, cg.FilterBox.W, CgH, CgFilters[_prefs.GridFilter], false, 28);
            // 右边：焦点游戏
            if (page.Sel >= 0 && page.Sel < page.Items.Count) CgPaintInfo(ds, page.Items[page.Sel], x + cg.FilterBox.W + 60, x0 + RgCols * RgW + (RgCols - 1) * RgGapX);
        }
        int f = rw.PanelFocus;
        if (f is CgSortFocus or CgFilterFocus)
        {
            var box = f == CgSortFocus ? cg.SortBox : cg.FilterBox;
            float pad = 40;
            cg.CurSurf ??= G.Surface((int)Math.Ceiling(700 * R), (int)Math.Ceiling((CgH + pad * 2) * R));
            ((CompositionSurfaceBrush)cg.Cur.Brush).Surface = cg.CurSurf;
            cg.Cur.Size = new Vector2(700, CgH + pad * 2);
            cg.Cur.Offset = new Vector3(box.X - pad, CgY - pad, 0);
            using (var ds = CanvasComposition.CreateDrawingSession(cg.CurSurf))
            {
                ds.Clear(Colors.Transparent);
                ds.Transform = Matrix3x2.CreateScale(R);
                RaFocusRect(ds, pad, pad, box.W, CgH, CgH / 2);
            }
            cg.Cur.StopAnimation("Opacity");
            cg.Cur.Opacity = 1;
        }
        else cg.Cur.Opacity = 0;
    }

    private static float CgPillW(string value)
    {
        using var tf = new CanvasTextFormat { FontFamily = RmFont(value), FontSize = 28, FontWeight = RsWt(value), WordWrapping = CanvasWordWrapping.NoWrap };
        using var lay = new CanvasTextLayout(CanvasDevice.GetSharedDevice(), value, tf, 1000, CgH);
        float k = CgH / 84f;
        return (float)lay.LayoutBounds.Width + 30 * k + 70 * k;
    }

    /// <summary>
    /// 焦点游戏：名字（粗）+ 游玩信息（照 Steam 库的写法：「游戏时间 12.5 小时」「最后运行 11月24日」，没玩过写「从未运行」），右对齐。
    /// 字压在壁纸上：白字 + 柔和投影。
    /// </summary>
    private void CgPaintInfo(CanvasDrawingSession ds, LibraryItem g, float left, float right)
    {
        var parts = new List<string>();
        if (g.PlaytimeH is double h && h > 0) parts.Add(h < 1 ? $"游戏时间 {Math.Max(1, (int)Math.Round(h * 60))} 分钟" : $"游戏时间 {h:0.#} 小时");
        if (g.LastPlayed is long ts && ts > 0)
        {
            var d = DateTimeOffset.FromUnixTimeSeconds(ts).LocalDateTime.Date;
            var today = DateTime.Today;
            string when = d == today ? "今天" : d == today.AddDays(-1) ? "昨天" : d.Year == today.Year ? $"{d.Month}月{d.Day}日" : $"{d.Year}年{d.Month}月{d.Day}日";
            parts.Add($"最后运行 {when}");
        }
        else parts.Add("从未运行");
        if (!g.Installed) parts.Add("未安装");
        string meta = string.Join("  ·  ", parts);
        float w = Math.Max(100, right - left), cy = CgY + CgH / 2;
        using var cl = new CanvasCommandList(ds);
        using (var s = cl.CreateDrawingSession())
        {
            s.Transform = ds.Transform;
            using var mf = new CanvasTextFormat { FontFamily = RmFont(meta), FontSize = 26, FontWeight = RsWt(meta, 500), WordWrapping = CanvasWordWrapping.NoWrap, HorizontalAlignment = CanvasHorizontalAlignment.Right, VerticalAlignment = CanvasVerticalAlignment.Center };
            float metaW;
            using (var lay = new CanvasTextLayout(s, meta, mf, w, CgH)) metaW = (float)lay.LayoutBounds.Width;
            s.DrawText(meta, new Windows.Foundation.Rect(left, CgY, w, CgH), Color.FromArgb(225, 255, 255, 255), mf);
            using var tf = new CanvasTextFormat
            {
                FontFamily = RmFont(g.Title), FontSize = 34, FontWeight = RsWt(g.Title, 700), WordWrapping = CanvasWordWrapping.NoWrap,
                HorizontalAlignment = CanvasHorizontalAlignment.Right, VerticalAlignment = CanvasVerticalAlignment.Center,
                TrimmingGranularity = CanvasTextTrimmingGranularity.Character, TrimmingSign = CanvasTrimmingSign.Ellipsis,
            };
            s.DrawText(g.Title, new Windows.Foundation.Rect(left, CgY, Math.Max(40, w - metaW - 28), CgH), Colors.White, tf);
        }
        using (var sh = new Microsoft.Graphics.Canvas.Effects.ShadowEffect { Source = cl, BlurAmount = 6 * CsRaster, ShadowColor = Color.FromArgb(170, 0, 0, 0) })
        {
            var t = ds.Transform; ds.Transform = Matrix3x2.CreateTranslation(0, 2 * CsRaster); ds.DrawImage(sh); ds.Transform = t;
        }
        { var t = ds.Transform; ds.Transform = Matrix3x2.Identity; ds.DrawImage(cl); ds.Transform = t; }
        _ = cy;
    }

    /// <summary>网格第一行按 ↑：先到排序胶囊（没挂工具行时返回 false，交给原来的进页签面板）。</summary>
    private bool CgEnterFromGrid(CsPage p, RwChrome rw)
    {
        if (!_cg.ContainsKey(p)) return false;
        foreach (var v in new Visual[] { rw.Glow, rw.Line, rw.Rim }) v.Opacity = 0;
        rw.PanelFocus = CgSortFocus;
        RwLayoutGrid(p, animate: true);   // 焦点卡缩回
        CuePan(0);
        CgPaint(p);
        return true;
    }

    /// <summary>焦点在胶囊上：← → 在两颗之间，↑ 进页签面板，↓ 回网格。处理了返回 true。</summary>
    private bool CgMove(CsPage p, RwChrome rw, Direction dir)
    {
        if (!_cg.ContainsKey(p)) return false;
        int f = rw.PanelFocus;
        if (f is not (CgSortFocus or CgFilterFocus)) return false;
        switch (dir)
        {
            case Direction.Right when f == CgSortFocus: rw.PanelFocus = CgFilterFocus; CuePan(0.3f); break;
            case Direction.Left when f == CgFilterFocus: rw.PanelFocus = CgSortFocus; CuePan(-0.3f); break;
            case Direction.Up:
                rw.PanelFocus = Math.Max(0, Array.IndexOf(RwTabs, p.Tab));
                RwRingTo(rw, rw.PanelFocus, show: true, move: false);
                CuePan(0);
                break;
            case Direction.Down:
                if (p.Items.Count == 0) { Cue(Sfx.Bump); return true; }
                rw.PanelFocus = -1;
                foreach (var v in new Visual[] { rw.Glow, rw.Line, rw.Rim }) v.Opacity = 1;
                RwLayoutGrid(p, animate: true);
                CuePan(0);
                break;
            default: Cue(Sfx.Bump); return true;
        }
        CgPaint(p);
        return true;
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
