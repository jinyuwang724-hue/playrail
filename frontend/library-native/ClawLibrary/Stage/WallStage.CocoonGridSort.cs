// 单行首页与 Steam / 本地网格页的顶栏下方控制行（照 Cocoon 布局）：
//   右顶栏下方（右对齐 PanelR 右缘 1882）：[ ☰ 排序 ] + [ ⏚ / ⏚ 筛选 ]，使用与 Cocoon 一致的 Kind 1 磨砂胶囊；
//   左顶栏下方（左对齐 PanelL 左缘 38）：对称放置 [ 🔍 ] 磨砂圆钮，点击 / 按 A 原位展开搜索胶囊。
//   排序与筛选统一采用 Cocoon 标准下拉容器（RsPaintOptionCard + 160 ms 下滑展开 + 流动四角括号焦点），
//   不再使用点击循环切换，也不在工具行里显示游戏名称和游玩时间。
using System.Numerics;
using ClawLibrary.Data;
using ClawLibrary.Engine;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Colors = Microsoft.UI.Colors;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private static readonly string[] CgSorts = { "最近游玩", "按名称", "按游戏时间" };
    private static readonly string[] CgFilters = { "全部游戏", "已安装", "玩过的", "没玩过的" };

    /// <summary>PanelFocus 里次级顶栏按钮的编号（左上面板页签是 0–2）。</summary>
    private const int CgSearchFocus = 9, CgSortFocus = 10, CgFilterFocus = 11, CgAddFocus = 7, CgSetFocus = 8;
    /// <summary>12-05 jinyu：右边再加两个（Steam 下载、随机一款），四颗正好和下面成就面板一样宽；成就面板也能拿到焦点。</summary>
    private const int CgAchFocus = 12, CgDlFocus = 13, CgDiceFocus = 14;
    /// <summary>次级顶栏从左到右：搜索、添加游戏、设置 | 下载、随机、排序、筛选。</summary>
    private static readonly int[] CgOrder = { CgSearchFocus, CgAddFocus, CgSetFocus, CgDlFocus, CgDiceFocus, CgSortFocus, CgFilterFocus };
    private static bool CgIsRight(int f) => f is CgDlFocus or CgDiceFocus or CgSortFocus or CgFilterFocus;
    private static bool CgIsBar(int f) => Array.IndexOf(CgOrder, f) >= 0;

    // 几何（1920×1200 设计单位）：贴在 PanelL / PanelR 下方，左右各对齐 38 / 1882，高 74 全圆角胶囊
    private const float CgY = 162, CgH = 74, CgR = 37, CgGap = 14, CgOptH = 74, CgDropGap = 12;
    private const float CgSearchX = 38, CgSearchEditW = 500, CgDropPad = 24;

    private sealed class CgState
    {
        public SpriteVisual Search = null!, Add = null!, Set = null!, Sort = null!, Filter = null!, Drop = null!, Empty = null!, Dl = null!, Dice = null!;
        public CompositionDrawingSurface? SearchSurf, AddSurf, SetSurf, SortSurf, FilterSurf, DropSurf, EmptySurf, DlSurf, DiceSurf;
        public (float X, float W) DlBox, DiceBox;
        /// <summary>从成就面板 ↑ 回到顶栏哪一颗（上次从哪颗 ↓ 下来的）。</summary>
        public int AchUp = CgDlFocus;
        public CurSet Cur = null!;
        public (float X, float W) SearchBox, AddBox, SetBox, SortBox, FilterBox;
        /// <summary>当前展开的下拉类型：-1 = 未展开，0 = 排序，1 = 筛选。</summary>
        public int DropKind = -1, DropSel;
        public (float X, float Y, float W, float H) DropRect;
        public int DropGen;
        public bool DrawnEmpty;
    }

    private readonly Dictionary<CsPage, CgState> _cg = new();
    /// <summary>排序 / 筛选确认后重建页面时恢复的焦点编号（-1 = 回到游戏卡）。</summary>
    private int _cgFocusNext = -1;
    /// <summary>单行样式下的搜索关键词（为空表示未搜索）。</summary>
    private string? _cgQuery;
    private bool _cgSearchOpen;
    private TextBox? _cgSearchBox;

    private bool CgHasDrop(CsPage p) => _cg.TryGetValue(p, out var cg) && cg.DropKind >= 0;

    private List<LibraryItem> CgSortFilter(IEnumerable<LibraryItem> items)
    {
        IEnumerable<LibraryItem> list = items;
        if (!string.IsNullOrWhiteSpace(_cgQuery))
        {
            string q = _cgQuery.Trim();
            list = list.Where(i => Contains(i.Title, q) || Contains(i.Main, q) || Contains(i.Kicker, q) || Contains(i.Tail, q) || Contains(i.Subtitle, q));
        }
        list = _prefs.GridFilter switch
        {
            1 => list.Where(g => g.Installed),
            2 => list.Where(g => g.LastPlayed is > 0 || g.PlaytimeH is > 0),
            3 => list.Where(g => g.LastPlayed is not > 0 && g.PlaytimeH is not > 0),
            _ => list,
        };
        return _prefs.GridSort switch
        {
            1 => list.OrderBy(g => g.Title, StringComparer.Create(new System.Globalization.CultureInfo("zh-CN"), true)).ToList(),
            2 => list.OrderByDescending(g => g.PlaytimeH ?? 0).ThenByDescending(g => g.LastPlayed ?? long.MinValue).ToList(),
            _ => list.ToList(),   // 进来时已经按最近游玩排好
        };
    }

    /// <summary>主页与 Steam / 本地页搭好以后挂上左搜索、右排序/筛选与 Cocoon 下拉容器。</summary>
    private void CgAttach(CsPage page)
    {
        if (page.Tab is not (0 or 2 or 3) || page.Rw is not { } rw || _cg.ContainsKey(page)) return;
        SpriteVisual Sp() => G.Sprite(G.C.CreateSurfaceBrush(), relative: false);
        var cg = new CgState
        {
            Search = Sp(), Add = Sp(), Set = Sp(), Sort = Sp(), Filter = Sp(), Drop = Sp(), Empty = Sp(), Dl = Sp(), Dice = Sp(),
        };
        _cg[page] = cg;
        // 放在 Content 顶层：既盖在封面卡片上方（下拉卡不被封面挡住），开菜单 / 侧栏时也会随 Content 整层模糊
        foreach (var v in new Visual[] { cg.Empty, cg.Search, cg.Add, cg.Set, cg.Dl, cg.Dice, cg.Sort, cg.Filter, cg.Drop }) page.Content.Children.InsertAtTop(v);
        cg.Drop.Opacity = 0;
        cg.Empty.Opacity = 0;
        cg.Cur = CurNew(page.Content);

        int nextFocus = _cgFocusNext;
        _cgFocusNext = -1;
        // 搜索框开着时页面被重建（游戏库刷新）：焦点跟着留在搜索框上
        if (_cgSearchOpen) nextFocus = CgSearchFocus;
        // 筛选或搜索后列表为空：自动把焦点留在工具按钮上，避免焦点掉进空列表
        if (nextFocus < 0 && page.Items.Count == 0 && rw.PanelFocus < 0)
            nextFocus = !string.IsNullOrEmpty(_cgQuery) ? CgSearchFocus : CgFilterFocus;

        if (nextFocus >= 0)
        {
            rw.PanelFocus = nextFocus;
            foreach (var v in new Visual[] { rw.Glow, rw.Line, rw.Rim, rw.RGlow, rw.RLine, rw.RRim }) v.Opacity = 0;
            if (page.Tab == 0) CsLayoutRow(page, animate: false); else RwLayoutGrid(page, animate: false);
        }
        CgPaint(page);
    }

    private void CgDispose(CsPage page)
    {
        if (!_cg.Remove(page, out var cg)) return;
        if (_cgSearchOpen && _cs?.Page == page) CgSearchHideBox();
        foreach (var s in new[] { cg.SearchSurf, cg.AddSurf, cg.SetSurf, cg.SortSurf, cg.FilterSurf, cg.DropSurf, cg.EmptySurf, cg.DlSurf, cg.DiceSurf }) s?.Dispose();
    }

    // ---------------- 绘制：磨砂胶囊、图标与空态 ----------------

    private void CgPaint(CsPage page)
    {
        if (!_cg.TryGetValue(page, out var cg) || page.Rw is not { } rw) return;

        // 1. 布局：左边 搜索 / 添加游戏 / 设置 三个圆钮从 38 起；右边 排序 / 筛选 两个圆钮右对齐 1882（12-02：右边只用图标，不写字）
        cg.SearchBox = (CgSearchX, CgH);
        cg.AddBox = (CgSearchX + (CgH + CgGap), CgH);
        cg.SetBox = (CgSearchX + 2 * (CgH + CgGap), CgH);
        cg.FilterBox = (RwPanelRRight - CgH, CgH);
        cg.SortBox = (cg.FilterBox.X - CgGap - CgH, CgH);
        cg.DiceBox = (cg.SortBox.X - CgGap - CgH, CgH);
        cg.DlBox = (cg.DiceBox.X - CgGap - CgH, CgH);
        bool sortActive = _prefs.GridSort > 0, filterActive = _prefs.GridFilter > 0;
        var accent = CocoonPalette.Current.SelectedOption;

        // 2. 五个磨砂圆钮；排序 / 筛选不是默认值时图标换成主题色
        CgPaintFrostedPill(rw, ref cg.SearchSurf, cg.Search, cg.SearchBox.X, CgH, (ds, ink, shadow) => CgDrawSearchGlyph(ds, cg.SearchBox.X + CgH / 2, CgY + CgH / 2, ink, shadow));
        CgPaintFrostedPill(rw, ref cg.AddSurf, cg.Add, cg.AddBox.X, CgH, (ds, ink, shadow) => CgDrawPlusGlyph(ds, cg.AddBox.X + CgH / 2, CgY + CgH / 2, ink, shadow));
        CgPaintFrostedPill(rw, ref cg.SetSurf, cg.Set, cg.SetBox.X, CgH, (ds, ink, shadow) => CgDrawGearGlyph(ds, cg.SetBox.X + CgH / 2, CgY + CgH / 2, ink, shadow));
        CgPaintFrostedPill(rw, ref cg.DlSurf, cg.Dl, cg.DlBox.X, CgH, (ds, ink, shadow) => CgDrawDownloadGlyph(ds, cg.DlBox.X + CgH / 2, CgY + CgH / 2, ink, shadow));
        CgPaintFrostedPill(rw, ref cg.DiceSurf, cg.Dice, cg.DiceBox.X, CgH, (ds, ink, shadow) => CgDrawDiceGlyph(ds, cg.DiceBox.X + CgH / 2, CgY + CgH / 2, ink, shadow));
        CgPaintFrostedPill(rw, ref cg.SortSurf, cg.Sort, cg.SortBox.X, CgH, (ds, ink, shadow) => CgDrawSortBarsGlyph(ds, cg.SortBox.X + CgH / 2, CgY + CgH / 2, sortActive ? accent : ink, shadow));
        CgPaintFrostedPill(rw, ref cg.FilterSurf, cg.Filter, cg.FilterBox.X, CgH, (ds, ink, shadow) => CgDrawFunnelGlyph(ds, cg.FilterBox.X + CgH / 2, CgY + CgH / 2, filterActive ? accent : ink, shadow));

        // 3. 空列表提示
        CgPaintEmpty(page, cg);

        // 4. 更新焦点括号位置
        CgSyncCursor(page, cg, rw, move: false);
    }

    private static float CgMeasureText(string text, float fontSize, int weight)
    {
        using var tf = new CanvasTextFormat { FontFamily = RmFont(text), FontSize = fontSize, FontWeight = RsWt(text, (ushort)weight), WordWrapping = CanvasWordWrapping.NoWrap };
        using var lay = new CanvasTextLayout(CanvasDevice.GetSharedDevice(), text, tf, 1000, CgH);
        return (float)lay.LayoutBounds.Width;
    }

    /// <summary>图标 + 文字的胶囊宽度（照参考图：左留 24 + 图标 26 + 距 14 + 文字 + 右留 28）。</summary>
    private static float CgPillW(string text) => MathF.Ceiling(CgMeasureText(text, 27, 600) + 92f);

    /// <summary>按背景磨砂像素的真实相对亮度决定胶囊内图标与文字用深墨还是白字。</summary>
    private static (Color Ink, bool Shadow) CgPillInk(RwChrome rw, float x, float y, float w, float h, float R)
    {
        if (LgOn) return LgInk(rw, x, y, w, h, R);
        if (CocoonPalette.Dark) return (Color.FromArgb(255, 0xF6, 0xF7, 0xFA), false);
        if (rw.Live) return (LiveInkLight, false);
        if (rw.Soft == null) return (Color.FromArgb(255, 0xF6, 0xF7, 0xFA), true);
        try
        {
            int x0 = Math.Max(0, (int)(x * R)), y0 = Math.Max(0, (int)(y * R));
            int pw = Math.Min((int)rw.Soft.SizeInPixels.Width - x0, (int)(w * R));
            int ph = Math.Min((int)rw.Soft.SizeInPixels.Height - y0, (int)(h * R));
            if (pw <= 0 || ph <= 0) return (Color.FromArgb(255, 0x1E, 0x1E, 0x24), false);
            var px = rw.Soft.GetPixelBytes(x0, y0, pw, ph);
            static float ToLin(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
            double sumLum = 0; int n = 0;
            for (int i = 0; i < px.Length; i += 4 * 8)
            {
                float gb = px[i] / 255f, gg = px[i + 1] / 255f, gr = px[i + 2] / 255f;
                // 与 RwPanel Kind 1 同一份柔和磨砂混合公式
                gr += (0.43f - gr) * 0.2f; gg += (0.43f - gg) * 0.2f; gb += (0.49f - gb) * 0.2f;
                sumLum += 0.2126f * ToLin(gr) + 0.7152f * ToLin(gg) + 0.0722f * ToLin(gb);
                n++;
            }
            if (n == 0) return (Color.FromArgb(255, 0x1E, 0x1E, 0x24), false);
            float avgLum = (float)(sumLum / n);
            float darkCr = (avgLum + 0.05f) / (0.016f + 0.05f);
            float lightCr = (0.935f + 0.05f) / (avgLum + 0.05f);
            if (lightCr >= darkCr * 0.92f) return (Color.FromArgb(255, 0xF6, 0xF7, 0xFA), true);
            return (Color.FromArgb(255, 0x1E, 0x1E, 0x24), false);
        }
        catch { return (Color.FromArgb(255, 0x1E, 0x1E, 0x24), false); }
    }

    /// <summary>绘制一颗与 Cocoon 参考图一致的 Kind 1 磨砂胶囊（壁纸未就绪时先用半透明兜底）。</summary>
    private void CgPaintFrostedPill(RwChrome rw, ref CompositionDrawingSurface? surf, SpriteVisual sprite, float x, float w, Action<CanvasDrawingSession, Color, bool> drawContent)
    {
        float R = rw.Raster > 0 ? rw.Raster : CsRaster;
        LgOn = RwGlass;
        var (ink, shadow) = CgPillInk(rw, x, CgY, w, CgH, R);
        Color rim = LgOn ? Colors.Transparent : CocoonPalette.Dark || shadow ? Color.FromArgb(44, 255, 255, 255) : Color.FromArgb(72, 255, 255, 255);

        if (rw.Sharp != null && rw.Soft != null)
        {
            RwPanel(rw, ref surf, sprite, (x, CgY, w, CgH, CgR, 1), R, ds =>
            {
                ds.DrawRoundedRectangle(x + 0.5f, CgY + 0.5f, w - 1, CgH - 1, CgR, CgR, rim, 1f);
                drawContent(ds, ink, shadow);
            });
            return;
        }

        // 壁纸还在异步解码：先画半透明占位，壁纸就绪后 RwPaintPanels 会立刻换上真实磨砂
        float pad = 12;
        int pw = (int)Math.Ceiling((w + pad * 2) * R), ph = (int)Math.Ceiling((CgH + pad * 2) * R);
        if (surf == null || (int)surf.Size.Width != pw || (int)surf.Size.Height != ph) { surf?.Dispose(); surf = G.Surface(pw, ph); }
        using (var ds = CanvasComposition.CreateDrawingSession(surf))
        {
            ds.Clear(Colors.Transparent);
            ds.Transform = Matrix3x2.CreateTranslation(pad - x, pad - CgY) * Matrix3x2.CreateScale(R);
            ds.Antialiasing = CanvasAntialiasing.Antialiased;
            var bg = CocoonPalette.Dark ? Color.FromArgb(165, 36, 37, 43) : Color.FromArgb(150, 224, 226, 234);
            ds.FillRoundedRectangle(x, CgY, w, CgH, CgR, CgR, bg);
            ds.DrawRoundedRectangle(x + 0.5f, CgY + 0.5f, w - 1, CgH - 1, CgR, CgR, rim, 1f);
            drawContent(ds, ink, shadow);
        }
        ((CompositionSurfaceBrush)sprite.Brush).Surface = surf;
        sprite.Size = new Vector2(w + pad * 2, CgH + pad * 2);
        sprite.Offset = new Vector3(x - pad, CgY - pad, 0);
    }

    /// <summary>搜索展开打字态：Cocoon 白色 / 暗色浮起输入胶囊 + 主题色边框。</summary>
    private void CgPaintSearchInput(CgState cg, float x, float w)
    {
        float R = CsRaster, pad = 20;
        int pw = (int)Math.Ceiling((w + pad * 2) * R), ph = (int)Math.Ceiling((CgH + pad * 2) * R);
        if (cg.SearchSurf == null || (int)cg.SearchSurf.Size.Width != pw || (int)cg.SearchSurf.Size.Height != ph)
        { cg.SearchSurf?.Dispose(); cg.SearchSurf = G.Surface(pw, ph); }
        using (var ds = CanvasComposition.CreateDrawingSession(cg.SearchSurf))
        {
            ds.Clear(Colors.Transparent);
            ds.Transform = Matrix3x2.CreateTranslation(pad - x, pad - CgY) * Matrix3x2.CreateScale(R);
            ds.Antialiasing = CanvasAntialiasing.Antialiased;
            if (CocoonPalette.Dark) DkPop(ds, x, CgY, w, CgH, CgR);
            else
            {
                RsSoftShadow(ds, x, CgY + 4, w, CgH, CgR, 8, 0.20f);
                ds.FillRoundedRectangle(x, CgY, w, CgH, CgR, CgR, Color.FromArgb(255, 0xFC, 0xFC, 0xFD));
            }
            ds.DrawRoundedRectangle(x + 1.25f, CgY + 1.25f, w - 2.5f, CgH - 2.5f, CgR - 1f, CgR - 1f, CocoonPalette.Current.SelectedOption, 2.5f);
            float cy = CgY + CgH / 2;
            CgDrawSearchGlyph(ds, x + 37, cy, CocoonPalette.Current.SelectedOption, false);
            if (_cgSearchBox == null || string.IsNullOrEmpty(_cgSearchBox.Text))
            {
                using var phf = new CanvasTextFormat { FontFamily = RmFont("搜索游戏"), FontSize = 27, FontWeight = RsWt("搜索游戏", 500), VerticalAlignment = CanvasVerticalAlignment.Center, WordWrapping = CanvasWordWrapping.NoWrap };
                ds.DrawText("搜索游戏…", new Windows.Foundation.Rect(x + 70, CgY, w - 130, CgH), RsSub, phf);
            }
            CgDrawClearGlyph(ds, x + w - 37, cy, RsSub, false);
        }
        ((CompositionSurfaceBrush)cg.Search.Brush).Surface = cg.SearchSurf;
        cg.Search.Size = new Vector2(w + pad * 2, CgH + pad * 2);
        cg.Search.Offset = new Vector3(x - pad, CgY - pad, 0);
    }

    private void CgDrawSearchContent(CanvasDrawingSession ds, float x, float w, Color ink, bool shadow)
    {
        float cy = CgY + CgH / 2;
        if (string.IsNullOrEmpty(_cgQuery) || w <= CgH + 1)
        {
            CgDrawSearchGlyph(ds, x + w / 2, cy, ink, shadow);
            return;
        }
        CgDrawSearchGlyph(ds, x + 36, cy, CocoonPalette.Current.SelectedOption, shadow);
        var rect = new Windows.Foundation.Rect(x + 66, CgY, Math.Max(40, w - 122), CgH);
        using var tf = new CanvasTextFormat
        {
            FontFamily = RmFont(_cgQuery), FontSize = 27, FontWeight = RsWt(_cgQuery, 600),
            VerticalAlignment = CanvasVerticalAlignment.Center, WordWrapping = CanvasWordWrapping.NoWrap,
            TrimmingGranularity = CanvasTextTrimmingGranularity.Character, TrimmingSign = CanvasTrimmingSign.Ellipsis,
        };
        if (shadow) ds.DrawText(_cgQuery, new Windows.Foundation.Rect(rect.X, rect.Y + 1.4, rect.Width, rect.Height), Color.FromArgb(72, 0x10, 0x12, 0x18), tf);
        ds.DrawText(_cgQuery, rect, ink, tf);
        CgDrawClearGlyph(ds, x + w - 34, cy, ink, shadow);
    }

    private static void CgDrawSortContent(CanvasDrawingSession ds, float x, float w, string label, Color ink, bool shadow)
    {
        float cy = CgY + CgH / 2;
        CgDrawSortBarsGlyph(ds, x + 36, cy, ink, shadow);
        var rect = new Windows.Foundation.Rect(x + 62, CgY, Math.Max(40, w - 86), CgH);
        using var tf = new CanvasTextFormat
        {
            FontFamily = RmFont(label), FontSize = 27, FontWeight = RsWt(label, 600),
            VerticalAlignment = CanvasVerticalAlignment.Center, WordWrapping = CanvasWordWrapping.NoWrap,
        };
        if (shadow) ds.DrawText(label, new Windows.Foundation.Rect(rect.X, rect.Y + 1.4, rect.Width, rect.Height), Color.FromArgb(72, 0x10, 0x12, 0x18), tf);
        ds.DrawText(label, rect, ink, tf);
    }

    private static void CgDrawFilterContent(CanvasDrawingSession ds, float x, float w, string? activeLabel, Color ink, bool shadow)
    {
        float cy = CgY + CgH / 2;
        if (activeLabel == null)
        {
            CgDrawFunnelGlyph(ds, x + w / 2, cy, ink, shadow);
            return;
        }
        CgDrawFunnelGlyph(ds, x + 36, cy, CocoonPalette.Current.SelectedOption, shadow);
        var rect = new Windows.Foundation.Rect(x + 62, CgY, Math.Max(40, w - 86), CgH);
        using var tf = new CanvasTextFormat
        {
            FontFamily = RmFont(activeLabel), FontSize = 27, FontWeight = RsWt(activeLabel, 600),
            VerticalAlignment = CanvasVerticalAlignment.Center, WordWrapping = CanvasWordWrapping.NoWrap,
        };
        if (shadow) ds.DrawText(activeLabel, new Windows.Foundation.Rect(rect.X, rect.Y + 1.4, rect.Width, rect.Height), Color.FromArgb(72, 0x10, 0x12, 0x18), tf);
        ds.DrawText(activeLabel, rect, ink, tf);
    }

    /// <summary>搜索放大镜图标（矢量圆头）。</summary>
    private static void CgDrawSearchGlyph(CanvasDrawingSession ds, float cx, float cy, Color ink, bool shadow)
    {
        void Paint(float dy, Color col)
        {
            float rx = cx - 2.5f, ry = cy - 2.5f + dy, r = 11.5f;
            ds.DrawCircle(rx, ry, r, col, 4.2f);
            ds.DrawLine(rx + r * 0.72f, ry + r * 0.72f, cx + 13.5f, cy + 13.5f + dy, col, 4.4f, RwRoundStroke);
        }
        if (shadow) Paint(1.4f, Color.FromArgb(72, 0x10, 0x12, 0x18));
        Paint(0, ink);
    }

    /// <summary>排序三横杠图标（照 Cocoon 参考图：上宽、中次之、下短居中圆头）。</summary>
    private static void CgDrawSortBarsGlyph(CanvasDrawingSession ds, float cx, float cy, Color ink, bool shadow)
    {
        void Paint(float dy, Color col)
        {
            ds.DrawLine(cx - 12f, cy - 8.5f + dy, cx + 12f, cy - 8.5f + dy, col, 4.2f, RwRoundStroke);
            ds.DrawLine(cx - 7.5f, cy + dy, cx + 7.5f, cy + dy, col, 4.2f, RwRoundStroke);
            ds.DrawLine(cx - 3.0f, cy + 8.5f + dy, cx + 3.0f, cy + 8.5f + dy, col, 4.2f, RwRoundStroke);
        }
        if (shadow) Paint(1.4f, Color.FromArgb(72, 0x10, 0x12, 0x18));
        Paint(0, ink);
    }

    /// <summary>筛选漏斗图标（矢量圆头）。</summary>
    private static void CgDrawFunnelGlyph(CanvasDrawingSession ds, float cx, float cy, Color ink, bool shadow)
    {
        using var pb = new CanvasPathBuilder(ds.Device);
        pb.BeginFigure(cx - 12.5f, cy - 10f);
        pb.AddLine(cx + 12.5f, cy - 10f);
        pb.AddLine(cx + 3.2f, cy + 1.5f);
        pb.AddLine(cx + 3.2f, cy + 11.5f);
        pb.AddLine(cx - 3.2f, cy + 8.5f);
        pb.AddLine(cx - 3.2f, cy + 1.5f);
        pb.EndFigure(CanvasFigureLoop.Closed);
        using var geo = CanvasGeometry.CreatePath(pb);
        if (shadow)
        {
            var t = ds.Transform;
            ds.Transform = Matrix3x2.CreateTranslation(0, 1.4f) * t;
            ds.DrawGeometry(geo, Color.FromArgb(72, 0x10, 0x12, 0x18), 3.6f, RwRoundStroke);
            ds.Transform = t;
        }
        ds.DrawGeometry(geo, ink, 3.6f, RwRoundStroke);
    }

    private static void CgDrawClearGlyph(CanvasDrawingSession ds, float cx, float cy, Color ink, bool shadow)
    {
        void Paint(float dy, Color col)
        {
            ds.DrawLine(cx - 7.5f, cy - 7.5f + dy, cx + 7.5f, cy + 7.5f + dy, col, 3.6f, RwRoundStroke);
            ds.DrawLine(cx + 7.5f, cy - 7.5f + dy, cx - 7.5f, cy + 7.5f + dy, col, 3.6f, RwRoundStroke);
        }
        if (shadow) Paint(1.2f, Color.FromArgb(72, 0x10, 0x12, 0x18));
        Paint(0, ink);
    }

    /// <summary>添加游戏：圆头粗加号。</summary>
    private static void CgDrawPlusGlyph(CanvasDrawingSession ds, float cx, float cy, Color ink, bool shadow)
    {
        void Paint(float dy, Color col)
        {
            ds.DrawLine(cx - 13, cy + dy, cx + 13, cy + dy, col, 5.5f, RwRoundStroke);
            ds.DrawLine(cx, cy - 13 + dy, cx, cy + 13 + dy, col, 5.5f, RwRoundStroke);
        }
        if (shadow) Paint(1.4f, Color.FromArgb(72, 0x10, 0x12, 0x18));
        Paint(0, ink);
    }

    /// <summary>Steam 下载：向下箭头落进托盘。</summary>
    private static void CgDrawDownloadGlyph(CanvasDrawingSession ds, float cx, float cy, Color ink, bool shadow)
    {
        void Paint(float dy, Color col)
        {
            float y = cy + dy;
            ds.DrawLine(cx, y - 14, cx, y + 4, col, 4f, RwRoundStroke);
            ds.DrawLine(cx - 8.5f, y - 4.5f, cx, y + 4, col, 4f, RwRoundStroke);
            ds.DrawLine(cx + 8.5f, y - 4.5f, cx, y + 4, col, 4f, RwRoundStroke);
            ds.DrawLine(cx - 13, y + 13, cx + 13, y + 13, col, 4f, RwRoundStroke);
        }
        if (shadow) Paint(1.4f, Color.FromArgb(72, 0x10, 0x12, 0x18));
        Paint(0, ink);
    }

    /// <summary>随机一款：骰子（圆角方框 + 斜着三个点）。</summary>
    private static void CgDrawDiceGlyph(CanvasDrawingSession ds, float cx, float cy, Color ink, bool shadow)
    {
        void Paint(float dy, Color col)
        {
            float y = cy + dy;
            ds.DrawRoundedRectangle(cx - 13.5f, y - 13.5f, 27, 27, 7, 7, col, 3.6f);
            for (int k = -1; k <= 1; k++) ds.FillCircle(cx + k * 6.5f, y - k * 6.5f, 2.7f, col);
        }
        if (shadow) Paint(1.4f, Color.FromArgb(72, 0x10, 0x12, 0x18));
        Paint(0, ink);
    }

    /// <summary>随机一款：从当前列表里随便挑一张（不挑现在这张），焦点回到卡片上落在它身上。</summary>
    private void CgRandom(CsPage p)
    {
        int n = p.Items.Count;
        if (n < 2) { Cue(Sfx.Bump); return; }
        int j = Random.Shared.Next(n - 1);
        if (j >= p.Sel) j++;
        p.Prev = p.Sel; p.Sel = j; p.Ai = j; p.InRecent = false;
        RwPanelLeave(p);
        CsNoteSpot();
    }

    /// <summary>首页成就面板能不能拿焦点：显示出来了就能（没有成就的「无成就」也能停，按 A 只提示）。</summary>
    private bool CgAchShown(CsPage p) => p.Tab == 0 && _ri.TryGetValue(p, out var ri) && ri.AchRect != null && ri.AchItem != null && ri.Ach.Opacity > 0.5f;

    /// <summary>设置：八齿齿轮（外圈齿 + 中心镂空）。</summary>
    private static void CgDrawGearGlyph(CanvasDrawingSession ds, float cx, float cy, Color ink, bool shadow)
    {
        void Paint(float dy, Color col)
        {
            float y = cy + dy;
            for (int k = 0; k < 8; k++)
            {
                float a = k * MathF.PI / 4;
                ds.DrawLine(cx + 10 * MathF.Cos(a), y + 10 * MathF.Sin(a), cx + 16 * MathF.Cos(a), y + 16 * MathF.Sin(a), col, 6, RwRoundStroke);
            }
            ds.DrawCircle(cx, y, 9.5f, col, 5);
        }
        if (shadow) Paint(1.4f, Color.FromArgb(72, 0x10, 0x12, 0x18));
        Paint(0, ink);
    }

    private void CgPaintEmpty(CsPage page, CgState cg)
    {
        if (page.Items.Count > 0)
        {
            if (cg.DrawnEmpty) { cg.Empty.Opacity = 0; cg.DrawnEmpty = false; }
            return;
        }
        cg.DrawnEmpty = true;
        string msg = !string.IsNullOrEmpty(_cgQuery) ? $"没有找到「{_cgQuery}」"
            : _prefs.GridFilter > 0 ? $"没有{CgFilters[_prefs.GridFilter]}游戏" : "这里还没有游戏";
        float R = CsRaster, w = 800, h = 110;
        cg.EmptySurf ??= G.Surface((int)Math.Ceiling(w * R), (int)Math.Ceiling(h * R));
        using (var ds = CanvasComposition.CreateDrawingSession(cg.EmptySurf))
        {
            ds.Clear(Colors.Transparent);
            ds.Transform = Matrix3x2.CreateScale(R);
            using var tf = new CanvasTextFormat
            {
                FontFamily = RmFont(msg), FontSize = 34, FontWeight = RsWt(msg, 500),
                HorizontalAlignment = CanvasHorizontalAlignment.Center, VerticalAlignment = CanvasVerticalAlignment.Center,
            };
            ds.DrawText(msg, new Windows.Foundation.Rect(0, 2, w, h), Color.FromArgb(120, 0, 0, 0), tf);
            ds.DrawText(msg, new Windows.Foundation.Rect(0, 0, w, h), Color.FromArgb(230, 255, 255, 255), tf);
        }
        ((CompositionSurfaceBrush)cg.Empty.Brush).Surface = cg.EmptySurf;
        cg.Empty.Size = new Vector2(w, h);
        cg.Empty.Offset = new Vector3((CsW - w) / 2, page.Tab == 0 ? 520 : 540, 0);
        cg.Empty.Opacity = 1;
    }

    // ---------------- Cocoon 下拉展开容器 ----------------

    private (float X, float W) CgBoxFor(CgState cg, int focus) => focus switch
    {
        CgSearchFocus => cg.SearchBox,
        CgAddFocus => cg.AddBox,
        CgSetFocus => cg.SetBox,
        CgSortFocus => cg.SortBox,
        CgDlFocus => cg.DlBox,
        CgDiceFocus => cg.DiceBox,
        _ => cg.FilterBox,
    };

    private void CgSyncCursor(CsPage page, CgState cg, RwChrome rw, bool move)
    {
        if (cg.DropKind >= 0)
        {
            var r = cg.DropRect;
            CurToCocoon(cg.Cur, r.X, r.Y + cg.DropSel * CgOptH, r.W, CgOptH, 22, move);
            if (!cg.Cur.Shown) CurShow(cg.Cur, true, 120);
            return;
        }
        if (_cgSearchOpen)
        {
            if (cg.Cur.Shown) CurShow(cg.Cur, false, 100);
            return;
        }
        int f = rw.PanelFocus;
        if (f == CgAchFocus && _ri.TryGetValue(page, out var ri) && ri.AchRect is { } ar)
        {
            CurToCocoon(cg.Cur, (float)ar.X, (float)ar.Y, (float)ar.Width, (float)ar.Height, 36, move);
            if (!cg.Cur.Shown) CurShow(cg.Cur, true, 120);
        }
        else if (CgIsBar(f))
        {
            var box = CgBoxFor(cg, f);
            CurToCocoon(cg.Cur, box.X, CgY, box.W, CgH, CgR, move);
            if (!cg.Cur.Shown) CurShow(cg.Cur, true, 120);
        }
        else if (cg.Cur.Shown) CurShow(cg.Cur, false, 120);
    }

    private void CgHideCursor(CsPage page)
    {
        if (!_cg.TryGetValue(page, out var cg)) return;
        if (cg.DropKind >= 0) CgDropClose(page, animate: false, restoreCursor: false);
        if (cg.Cur.Shown) CurShow(cg.Cur, false, 120);
    }

    /// <summary>在排序 / 筛选胶囊正下方下滑展开 Cocoon 标准选项卡（RsPaintOptionCard）。</summary>
    private void CgDropOpen(CsPage page, int kind, bool fromTouch = false)
    {
        if (!_cg.TryGetValue(page, out var cg) || page.Rw is not { } rw) return;
        if (_cgSearchOpen) CgSearchClose(page, clear: false);
        // 点到已经展开的那颗胶囊：收起
        if (cg.DropKind == kind) { CgDropClose(page, animate: true, restoreCursor: !fromTouch); return; }

        string[] opts = kind == 0 ? CgSorts : CgFilters;
        int cur = kind == 0 ? _prefs.GridSort : _prefs.GridFilter;
        var box = kind == 0 ? cg.SortBox : cg.FilterBox;

        float dropW = MathF.Max(box.W, kind == 0 ? 256f : 236f);
        float dropX = Math.Clamp(box.X + box.W - dropW, CgSearchX, RwPanelRRight - dropW);
        float dropY = CgY + CgH + CgDropGap;
        float dropH = opts.Length * CgOptH;

        cg.DropKind = kind;
        cg.DropSel = Math.Clamp(cur, 0, opts.Length - 1);
        cg.DropRect = (dropX, dropY, dropW, dropH);
        cg.DropGen++;

        int focus = kind == 0 ? CgSortFocus : CgFilterFocus;
        if (rw.PanelFocus != focus)
        {
            RwRingTo(rw, rw.PanelFocus, show: false, move: false);
            foreach (var v in new Visual[] { rw.Glow, rw.Line, rw.Rim }) v.Opacity = 0;
            rw.PanelFocus = focus;
            if (page.Tab == 0) CsLayoutRow(page, animate: true); else RwLayoutGrid(page, animate: true);
        }

        CgPaintDropCard(cg, opts, cur);
        cg.Drop.CenterPoint = new Vector3(dropW / 2 + CgDropPad, CgDropPad, 0);
        cg.Drop.StopAnimation("Opacity");
        cg.Drop.StopAnimation("Scale");
        if (Reduced) { cg.Drop.Opacity = 1; cg.Drop.Scale = Vector3.One; }
        else
        {
            var ease = new Bezier(0.2f, 1f, 0.3f, 1f);
            cg.Drop.Opacity = 0;
            cg.Drop.Scale = new Vector3(1, 0.6f, 1);
            cg.Drop.StartAnimation("Opacity", CsS(1, 160, ease));
            cg.Drop.StartAnimation("Scale", CsV3(Vector3.One, 160, ease));
        }

        Cue(Sfx.MenuIn);
        if (!fromTouch) CgSyncCursor(page, cg, rw, move: true);
        else if (cg.Cur.Shown) CurShow(cg.Cur, false, 80);
    }

    private void CgPaintDropCard(CgState cg, string[] opts, int cur)
    {
        var (x, y, w, h) = cg.DropRect;
        float R = CsRaster, pad = CgDropPad;
        int pw = (int)Math.Ceiling((w + pad * 2) * R), ph = (int)Math.Ceiling((h + pad * 2) * R);
        if (cg.DropSurf == null || (int)cg.DropSurf.Size.Width != pw || (int)cg.DropSurf.Size.Height != ph)
        { cg.DropSurf?.Dispose(); cg.DropSurf = G.Surface(pw, ph); }
        using (var ds = CanvasComposition.CreateDrawingSession(cg.DropSurf))
        {
            ds.Clear(Colors.Transparent);
            ds.Transform = Matrix3x2.CreateTranslation(pad - x, pad - y) * Matrix3x2.CreateScale(R);
            ds.Antialiasing = CanvasAntialiasing.Antialiased;
            var row = new RsRow { Kind = RsKind.Pick, Title = "", Options = opts, Current = () => cur };
            RsPaintOptionCard(ds, row, x, y, w, CgOptH, 28);
        }
        ((CompositionSurfaceBrush)cg.Drop.Brush).Surface = cg.DropSurf;
        cg.Drop.Size = new Vector2(w + pad * 2, h + pad * 2);
        cg.Drop.Offset = new Vector3(x - pad, y - pad, 0);
    }

    private void CgDropClose(CsPage page, bool animate, bool restoreCursor = true)
    {
        if (!_cg.TryGetValue(page, out var cg) || cg.DropKind < 0) return;
        cg.DropKind = -1;
        cg.DropGen++;
        cg.Drop.StopAnimation("Opacity");
        cg.Drop.StopAnimation("Scale");
        if (animate && !Reduced)
        {
            cg.Drop.StartAnimation("Opacity", CsS(0, 110, Bezier.EaseOut));
            cg.Drop.StartAnimation("Scale", CsV3(new Vector3(1, 0.8f, 1), 110, Bezier.EaseOut));
        }
        else cg.Drop.Opacity = 0;

        if (restoreCursor && page.Rw is { } rw) CgSyncCursor(page, cg, rw, move: animate);
        else if (cg.Cur.Shown) CurShow(cg.Cur, false, 80);
    }

    private void CgDropConfirm(CsPage page, int choice, bool fromTouch = false)
    {
        if (!_cg.TryGetValue(page, out var cg) || cg.DropKind < 0) return;
        int kind = cg.DropKind;
        var next = kind == 0 ? _prefs with { GridSort = choice } : _prefs with { GridFilter = choice };
        Cue(Sfx.Positive);
        CgDropClose(page, animate: false, restoreCursor: false);
        if (next == _prefs)
        {
            if (!fromTouch && page.Rw is { } rw) CgSyncCursor(page, cg, rw, move: true);
            else if (fromTouch && page.Rw is { } rw2 && page.Items.Count > 0)
            {
                rw2.PanelFocus = -1;
                RwCursorShow(page, true);
                if (page.Tab == 0) CsLayoutRow(page, animate: true); else RwLayoutGrid(page, animate: true);
            }
            return;
        }
        _csSpotForce = CsSpotItem()?.Id;
        _cgFocusNext = fromTouch ? -1 : (kind == 0 ? CgSortFocus : CgFilterFocus);
        SaveUi(next);
        CsRebuild();
    }

    /// <summary>切页 / 开侧栏 / 开菜单前收起展开中的下拉和搜索框。</summary>
    private void CgDismissOverlays()
    {
        if (_cgSearchOpen && _cs?.Page is { } sp) CgSearchClose(sp, clear: false);
        if (_cs?.Page is { } p && _cg.TryGetValue(p, out var cg) && cg.DropKind >= 0) CgDropClose(p, animate: false, restoreCursor: false);
    }

    // ---------------- 内联搜索（左顶栏下方搜索圆钮原位展开） ----------------

    private void CgEnsureSearchBox()
    {
        if (_cgSearchBox != null) return;
        _cgSearchBox = new TextBox
        {
            MinHeight = 0,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            VerticalContentAlignment = VerticalAlignment.Center,
            IsSpellCheckEnabled = false,
            IsTextPredictionEnabled = false,
            Visibility = Visibility.Collapsed,
        };
        CgStyleSearchBox();
        _cgSearchBox.KeyDown += (_, e) =>
        {
            if (!_cgSearchOpen || _cs?.Page is not { } p) return;
            switch (e.Key)
            {
                case Windows.System.VirtualKey.Enter: e.Handled = true; CgSearchSubmit(p, jumpToCards: true); break;
                case Windows.System.VirtualKey.Escape: e.Handled = true; CgSearchClose(p, clear: true); break;
                case Windows.System.VirtualKey.Down: e.Handled = true; CgSearchSubmit(p, jumpToCards: true); break;
            }
        };
        void HideClear()
        {
            if (FindChild(_cgSearchBox!, "DeleteButton") is FrameworkElement b && b.MaxWidth != 0)
            { b.MaxWidth = 0; b.Opacity = 0; b.IsHitTestVisible = false; }
        }
        _cgSearchBox.Loaded += (_, _) => HideClear();
        _cgSearchBox.TextChanged += (_, _) =>
        {
            HideClear();
            if (_cgSearchOpen && _cs?.Page is { } p && _cg.TryGetValue(p, out var cg)) CgPaintSearchInput(cg, cg.SearchBox.X, cg.SearchBox.W);
        };
        _cgSearchBox.GotFocus += (_, _) => HideClear();
        HookTouchKeyboard(_cgSearchBox);
        _rootEl.Overlay.Children.Add(_cgSearchBox);
    }

    private void CgStyleSearchBox()
    {
        if (_cgSearchBox == null) return;
        _cgSearchBox.RequestedTheme = CocoonPalette.Dark ? ElementTheme.Dark : ElementTheme.Light;
        var clear = new SolidColorBrush(Colors.Transparent);
        var ink = new SolidColorBrush(RmInk);
        foreach (var key in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused", "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused" })
            _cgSearchBox.Resources[key] = clear;
        foreach (var key in new[] { "TextControlForeground", "TextControlForegroundPointerOver", "TextControlForegroundFocused" })
            _cgSearchBox.Resources[key] = ink;
        _cgSearchBox.Foreground = ink;
    }

    private void CgPlaceSearchBox()
    {
        if (!_cgSearchOpen || _cs == null || _cgSearchBox == null) return;
        var o = _cs.Root.Offset;
        float k = _cs.K;
        float left = CgSearchX + 68, width = CgSearchEditW - 128;
        _cgSearchBox.FontSize = Math.Max(12, 27 * k);
        _cgSearchBox.Width = width * k;
        _cgSearchBox.Height = CgH * 0.72 * k;
        Canvas.SetLeft(_cgSearchBox, o.X + left * k);
        Canvas.SetTop(_cgSearchBox, o.Y + (CgY + CgH * 0.14f) * k);
        _cgSearchBox.Visibility = Visibility.Visible;
    }

    private void CgSearchHideBox()
    {
        _cgSearchOpen = false;
        if (_cgSearchBox != null) _cgSearchBox.Visibility = Visibility.Collapsed;
        _rootEl.Focus(FocusState.Programmatic);
    }

    private void CgSearchOpen(CsPage page)
    {
        if (!_cg.TryGetValue(page, out var cg) || page.Rw is not { } rw) return;
        if (cg.DropKind >= 0) CgDropClose(page, animate: false, restoreCursor: false);
        CgEnsureSearchBox();
        CgStyleSearchBox();
        _cgSearchOpen = true;
        if (rw.PanelFocus != CgSearchFocus)
        {
            RwRingTo(rw, rw.PanelFocus, show: false, move: false);
            foreach (var v in new Visual[] { rw.Glow, rw.Line, rw.Rim }) v.Opacity = 0;
            rw.PanelFocus = CgSearchFocus;
            if (page.Tab == 0) CsLayoutRow(page, animate: true); else RwLayoutGrid(page, animate: true);
        }
        _cgSearchBox!.Text = _cgQuery ?? "";
        CgPaint(page);
        CgPlaceSearchBox();
        Cue(Sfx.ModalShow);
        FocusTextBox(_cgSearchBox, () => _cgSearchOpen);
    }

    private void CgSearchSubmit(CsPage page, bool jumpToCards)
    {
        if (!_cgSearchOpen || _cgSearchBox == null) return;
        string q = _cgSearchBox.Text.Trim();
        CgSearchHideBox();
        if (q.Length == 0)
        {
            bool had = !string.IsNullOrEmpty(_cgQuery);
            _cgQuery = null;
            if (had)
            {
                _cgFocusNext = jumpToCards ? -1 : CgSearchFocus;
                CsRebuild();
            }
            else
            {
                CgPaint(page);
                if (jumpToCards && page.Items.Count > 0) RwPanelLeave(page);
            }
            return;
        }
        _cgQuery = q;
        Cue(Sfx.Positive);
        _cgFocusNext = jumpToCards ? -1 : CgSearchFocus;
        CsRebuild();
    }

    private void CgSearchClose(CsPage page, bool clear)
    {
        bool wasOpen = _cgSearchOpen;
        CgSearchHideBox();
        if (clear && !string.IsNullOrEmpty(_cgQuery))
        {
            _cgQuery = null;
            Cue(Sfx.Back);
            _cgFocusNext = CgSearchFocus;
            CsRebuild();
            return;
        }
        if (wasOpen)
        {
            Cue(Sfx.Back);
            CgPaint(page);
        }
    }

    private void CgClearSearch(CsPage page, bool keepFocus = false)
    {
        if (string.IsNullOrEmpty(_cgQuery) && !_cgSearchOpen) return;
        CgSearchHideBox();
        _cgQuery = null;
        Cue(Sfx.Back);
        _cgFocusNext = keepFocus ? CgSearchFocus : -1;
        CsRebuild();
    }

    // ---------------- 手柄导航与快捷键 ----------------

    /// <summary>从游戏卡片（首页单行或网格第一行）按 ↑：按卡片横向位置落到搜索或排序按钮。</summary>
    private bool CgEnterFromCards(CsPage p, RwChrome rw)
    {
        if (!_cg.TryGetValue(p, out var cg)) return false;
        if (rw.XFocus) { HandOff(rw.XCur); RwXFocus(p, false, quiet: true); }
        else RwHandCard(rw);
        int selIdx = Math.Clamp(p.Sel, 0, Math.Max(0, p.Items.Count - 1));
        float cardCx = p.Tab == 0
            ? RwSlotX(selIdx, RwScrollIndex(selIdx, Math.Max(1, p.Items.Count))) + RwW / 2
            : RgX0 + (Math.Clamp(p.Sel, 0, Math.Max(0, p.Items.Count - 1)) % RgCols) * (RgW + RgGapX) + RgW / 2;
        foreach (var v in new Visual[] { rw.Glow, rw.Line, rw.Rim }) v.Opacity = 0;
        // 12-09 jinyu：以前只要有成就面板，哪张卡 ↑ 都到成就上（12-05 的规则），左边几张也一样，不直觉。
        // 现在按「正上方」：卡片和成就面板横向有重叠（卡片在面板下面）才到成就；否则到左上那组图标（搜索 / 添加 / 设置）里横向最近的一个。
        // 没有成就面板时照旧：屏幕右半到排序，左半到左上图标。
        float half = (p.Tab == 0 ? RwW : RgW) / 2;
        bool underAch = CgAchShown(p) && _ri.TryGetValue(p, out var ri) && ri.AchRect is { } ar
            && cardCx + half > (float)ar.X && cardCx - half < (float)(ar.X + ar.Width);
        int NearestLeft()
        {
            int best = CgSearchFocus; float bd = float.MaxValue;
            foreach (int f in new[] { CgSearchFocus, CgAddFocus, CgSetFocus })
            {
                var b = CgBoxFor(cg, f);
                float d = MathF.Abs(b.X + b.W / 2 - cardCx);
                if (b.W > 0 && d < bd) { bd = d; best = f; }
            }
            return best;
        }
        rw.PanelFocus = underAch ? CgAchFocus : !CgAchShown(p) && cardCx > CsW * 0.5f ? CgSortFocus : NearestLeft();
        Log.Info($"cards up: card {selIdx} x {cardCx - half:0}..{cardCx + half:0} -> focus {rw.PanelFocus}");
        if (p.Tab == 0) CsLayoutRow(p, animate: true); else RwLayoutGrid(p, animate: true);
        CuePan(rw.PanelFocus is CgSearchFocus or CgAddFocus or CgSetFocus ? -0.4f : 0.4f);
        if (rw.PanelFocus == CgAchFocus) cg.AchUp = CgDlFocus;
        CgSyncCursor(p, cg, rw, move: false);
        return true;
    }

    /// <summary>从左上面板页签按 ↓：落到正下方的搜索按钮。</summary>
    private bool CgEnterFromTabs(CsPage p, RwChrome rw)
    {
        if (!_cg.TryGetValue(p, out var cg)) return false;
        RwHandRing(rw.PanelFocus);
        RwRingTo(rw, rw.PanelFocus, show: false, move: false);
        rw.PanelFocus = CgSearchFocus;
        CuePan(-0.4f);
        CgSyncCursor(p, cg, rw, move: false);
        return true;
    }

    /// <summary>焦点在次级顶栏或下拉框时处理方向键。</summary>
    private bool CgMove(CsPage p, RwChrome rw, Direction dir)
    {
        if (!_cg.TryGetValue(p, out var cg)) return false;
        if (_cgSearchOpen)
        {
            if (dir == Direction.Down) { CgSearchSubmit(p, jumpToCards: true); return true; }
            Cue(Sfx.None);
            return true;
        }
        if (cg.DropKind >= 0)
        {
            int n = cg.DropKind == 0 ? CgSorts.Length : CgFilters.Length;
            if (dir is Direction.Up or Direction.Down)
            {
                int next = cg.DropSel + (dir == Direction.Down ? 1 : -1);
                if (next < 0 || next >= n) { Cue(Sfx.Bump); return true; }
                cg.DropSel = next;
                Cue(Sfx.Nav);
                CgSyncCursor(p, cg, rw, move: true);
                return true;
            }
            Cue(Sfx.Bump);
            return true;
        }
        int f = rw.PanelFocus;
        if (f == CgAchFocus)
        {
            switch (dir)
            {
                case Direction.Up: rw.PanelFocus = CgIsRight(cg.AchUp) ? cg.AchUp : CgDlFocus; CuePan(0.4f); break;
                case Direction.Left: rw.PanelFocus = CgSetFocus; CuePan(-0.4f); break;   // 左边没有别的，跳到顶栏左边那组最右一颗
                case Direction.Down:
                    if (p.Items.Count == 0) { Cue(Sfx.Bump); return true; }
                    RwPanelLeave(p);
                    return true;
                default: Cue(Sfx.Bump, pan: 0.6f); return true;
            }
            CgSyncCursor(p, cg, rw, move: true);
            return true;
        }
        if (!CgIsBar(f)) return false;
        switch (dir)
        {
            case Direction.Left or Direction.Right:
            {
                int at = Array.IndexOf(CgOrder, f) + (dir == Direction.Right ? 1 : -1);
                if (at < 0 || at >= CgOrder.Length) { Cue(Sfx.Bump, pan: dir == Direction.Left ? -0.6f : 0.6f); return true; }
                rw.PanelFocus = CgOrder[at];
                CuePan(at / (float)(CgOrder.Length - 1) - 0.5f);
                break;
            }
            case Direction.Up:
                HandOff(cg.Cur);
                if (cg.Cur.Shown) CurShow(cg.Cur, false, 120);
                rw.PanelFocus = Math.Max(0, Array.IndexOf(RwTabs, p.Tab));
                RwRingTo(rw, rw.PanelFocus, show: true, move: false);
                CuePan(-0.4f);
                return true;
            case Direction.Down:
                if (CgIsRight(f) && CgAchShown(p)) { cg.AchUp = f; rw.PanelFocus = CgAchFocus; CuePan(0.4f); break; }
                if (p.Items.Count == 0) { Cue(Sfx.Bump); return true; }
                RwPanelLeave(p);
                return true;
            default:
                Cue(Sfx.Bump);
                return true;
        }
        CgSyncCursor(p, cg, rw, move: true);
        return true;
    }

    /// <summary>A：在搜索 / 排序 / 筛选按钮或下拉选项上激活。</summary>
    private bool CgActivate(CsPage p, RwChrome rw)
    {
        if (!_cg.TryGetValue(p, out var cg)) return false;
        if (_cgSearchOpen) { CgSearchSubmit(p, jumpToCards: true); return true; }
        if (cg.DropKind >= 0) { CgDropConfirm(p, cg.DropSel, fromTouch: false); return true; }
        switch (rw.PanelFocus)
        {
            case CgSearchFocus: SrOpen(p); return true;
            case CgAddFocus: Cue(Sfx.ModalShow); CaOpenSheet(CaBrowsePage(null)); return true;
            case CgSetFocus: CgOpenSettings(); return true;
            case CgDlFocus: Cue(Sfx.Launch); HdShell("steam://open/downloads"); return true;
            case CgDiceFocus: CgRandom(p); return true;
            case CgAchFocus: if (!RiAchOpen(p)) Cue(Sfx.Bump); return true;
            case CgSortFocus: CgDropOpen(p, 0, fromTouch: false); return true;
            case CgFilterFocus: CgDropOpen(p, 1, fromTouch: false); return true;
            default: return false;
        }
    }

    /// <summary>B：搜索框收起 → 下拉收起 → 退出顶栏 / 清空搜索。</summary>
    private bool CgBack(CsPage p, RwChrome rw)
    {
        if (!_cg.TryGetValue(p, out var cg)) return false;
        if (_cgSearchOpen) { CgSearchClose(p, clear: false); return true; }
        if (cg.DropKind >= 0) { Cue(Sfx.Back); CgDropClose(p, animate: true, restoreCursor: true); return true; }
        if (rw.PanelFocus >= 0 && p.Items.Count == 0)
        {
            if (!string.IsNullOrEmpty(_cgQuery)) { CgClearSearch(p, keepFocus: false); return true; }
            if (_prefs.GridFilter > 0)
            {
                Cue(Sfx.Back);
                SaveUi(_prefs with { GridFilter = 0 });
                CsRebuild();
                return true;
            }
        }
        if (rw.PanelFocus < 0 && !string.IsNullOrEmpty(_cgQuery)) { CgClearSearch(p, keepFocus: false); return true; }
        return false;
    }

    /// <summary>X（焦点卡未运行时）：一键展开或收起排序下拉容器。</summary>
    private bool CgPadX(CsPage p)
    {
        if (!_cg.TryGetValue(p, out var cg)) return false;
        if (_cgSearchOpen) { CgSearchClose(p, clear: false); return true; }
        if (cg.DropKind >= 0) { Cue(Sfx.Back); CgDropClose(p, animate: true, restoreCursor: false); if (p.Items.Count > 0) RwPanelLeave(p); return true; }
        CgDropOpen(p, 0, fromTouch: false);
        return true;
    }

    // ---------------- 触屏 / 鼠标点击 ----------------

    private static bool CgHitBox((float X, float W) box, float x, float y) =>
        x >= box.X - 6 && x <= box.X + box.W + 6 && y >= CgY - 6 && y <= CgY + CgH + 6;

    /// <summary>单行样式下的顶部面板、次级按钮、下拉选项卡与搜索框点击命中。处理了返回 true。</summary>
    private bool CgClick(CsPage p, float x, float y)
    {
        if (!_cg.TryGetValue(p, out var cg) || p.Rw is not { } rw) return false;

        // 1. 搜索输入态开着：点 ✕ 清空并收起，点框内重新聚焦，点外面提交 / 收起
        if (_cgSearchOpen)
        {
            if (CgHitBox(cg.SearchBox, x, y))
            {
                if (x >= cg.SearchBox.X + cg.SearchBox.W - 64) CgSearchClose(p, clear: true);
                else if (_cgSearchBox != null) FocusTextBox(_cgSearchBox, () => _cgSearchOpen);
                return true;
            }
            CgSearchSubmit(p, jumpToCards: false);
            return true;
        }

        // 2. 下拉选项卡开着：点中选项即生效；点到另一颗胶囊直接切换下拉；点别处收起
        if (cg.DropKind >= 0)
        {
            var r = cg.DropRect;
            int n = cg.DropKind == 0 ? CgSorts.Length : CgFilters.Length;
            if (x >= r.X && x <= r.X + r.W && y >= r.Y && y <= r.Y + r.H)
            {
                int k = Math.Clamp((int)Math.Floor((y - r.Y) / CgOptH), 0, n - 1);
                CgDropConfirm(p, k, fromTouch: true);
                return true;
            }
            if (CgHitBox(cg.AddBox, x, y)) { Cue(Sfx.ModalShow); CaOpenSheet(CaBrowsePage(null)); return true; }
            if (CgHitBox(cg.SetBox, x, y)) { CgOpenSettings(); return true; }
            if (CgHitBox(cg.SortBox, x, y)) { CgDropOpen(p, 0, fromTouch: true); return true; }
            if (CgHitBox(cg.FilterBox, x, y)) { CgDropOpen(p, 1, fromTouch: true); return true; }
            if (CgHitBox(cg.DlBox, x, y)) { CgDropClose(p, animate: true, restoreCursor: false); Cue(Sfx.Launch); HdShell("steam://open/downloads"); return true; }
            if (CgHitBox(cg.DiceBox, x, y)) { CgDropClose(p, animate: true, restoreCursor: false); CgRandom(p); return true; }
            Cue(Sfx.Back);
            CgDropClose(p, animate: true, restoreCursor: false);
            if (p.Items.Count > 0)
            {
                rw.PanelFocus = -1;
                RwCursorShow(p, true);
                if (p.Tab == 0) CsLayoutRow(p, animate: true); else RwLayoutGrid(p, animate: true);
            }
            return true;
        }

        // 3. 左上面板页签点击
        if (x >= RwPanelL.X && x <= RwPanelL.X + RwPanelL.W && y >= RwPanelL.Y && y <= RwPanelL.Y + RwPanelL.H)
        {
            var shown = RwTabsShown();
            for (int i = 0; i < RwTabs.Length; i++)
            {
                if (!shown.Contains(RwTabs[i])) continue;
                float cx = RwTabX0 + i * RwTabPitch;
                if (MathF.Abs(x - cx) <= RwTabPitch / 2f)
                {
                    if (RwTabs[i] != p.Tab) CsGoTab(RwTabs[i]);
                    return true;
                }
            }
            return true;
        }

        // 4. 次级顶栏三颗胶囊点击
        if (CgHitBox(cg.SearchBox, x, y))
        {
            if (!string.IsNullOrEmpty(_cgQuery) && x >= cg.SearchBox.X + cg.SearchBox.W - 58) CgClearSearch(p, keepFocus: false);
            else SrOpen(p);
            return true;
        }
        if (CgHitBox(cg.SortBox, x, y)) { CgDropOpen(p, 0, fromTouch: true); return true; }
        if (CgHitBox(cg.FilterBox, x, y)) { CgDropOpen(p, 1, fromTouch: true); return true; }
        if (CgHitBox(cg.DlBox, x, y)) { Cue(Sfx.Launch); HdShell("steam://open/downloads"); return true; }
        if (CgHitBox(cg.DiceBox, x, y)) { CgRandom(p); return true; }

        return false;
    }

    private void CgRefreshTheme(CsPage page)
    {
        if (!_cg.TryGetValue(page, out var cg)) return;
        CurRefreshTheme(cg.Cur);
        CgStyleSearchBox();
        CgPaint(page);
        if (cg.DropKind >= 0)
        {
            string[] opts = cg.DropKind == 0 ? CgSorts : CgFilters;
            int cur = cg.DropKind == 0 ? _prefs.GridSort : _prefs.GridFilter;
            CgPaintDropCard(cg, opts, cur);
        }
    }

    /// <summary>设置圆钮：和左侧栏「设置」一样进 Cocoon 样式的设置页。</summary>
    private void CgOpenSettings()
    {
        Cue(Sfx.ModalShow);
        _ccLight = true;
        CpReset();
        OpenControlCenter(quiet: true);
        LtApplyBg();
        OpenSettingsPage();
        if (!CpSettingsIds.Contains(_stCat)) StCategoryJump(0);
    }
}
