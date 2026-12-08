// 「单行」样式 › 游戏菜单 › 成就：和其他二级页同一张大面板。
//   左栏：完整竖封面、已解锁 / 总数 + 进度条、三个筛选（全部 / 已解锁 / 未解锁，右边是个数）；
//   右栏：一张卡片里一行一个成就——图标、名字、说明，行尾是解锁日期 / 全球解锁率（稀有的用主题色）。
//   排序：已解锁按时间新的在前，未解锁按解锁率高的在前，没解锁的隐藏成就放最后、不露名字和说明。
// 手柄：↑↓ 走、←→ 在筛选和列表之间跳、LB / RB 换筛选；触屏：点筛选、点行、上下拖滚动；B 返回。
using System.Numerics;
using ClawLibrary.Data;
using ClawLibrary.Engine;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Windows.UI;
using Colors = Microsoft.UI.Colors;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private sealed class AcState
    {
        public AchievementSet? Set;
        public bool Busy = true;
        public int Filter;            // 0 全部、1 已解锁、2 未解锁
        public int Zone = 1;          // 0 筛选、1 列表
        public int Idx;               // 列表焦点
        public int Top;               // 列表第一行
        public float DragAcc;
        /// <summary>打开时焦点落到这条成就上（负一屏「成就」卡跳过来）。</summary>
        public string? FocusId;
    }

    private static readonly string[] AcFilters = { "全部", "已解锁", "未解锁" };
    private const float AcLeftX = 124, AcLeftW = 420, AcCoverW = 300, AcCoverH = 450, AcCoverY = 200;
    private const float AcFilterY = 846, AcFilterH = 76, AcFilterPitch = 84;
    private const float AcListX = 586, AcListW = 1210, AcListY = 200, AcRowH = 124, AcSep = 4, AcListBottom = 1100;
    private static int AcVisible => (int)((AcListBottom - AcListY + AcSep) / (AcRowH + AcSep));

    /// <summary>
    /// 成就从哪读：Steam / Xbox 游戏就是它自己；本地加的游戏（比如自己装的汉化版）在 Steam 库里有同名游戏的，
    /// 用那款 Steam 游戏的成就（12-02：首页第一款是本地版 LimeLight Lemonade Jam，Steam 上也有）。
    /// </summary>
    private (string? Platform, string Id) AchSrc(LibraryItem g)
    {
        if (g.Platform is "steam" or "xbox") return (g.Platform, g.Id);
        string key = AchTitleKey(g.Title);
        if (key.Length == 0) return (g.Platform, g.Id);
        var hit = _lib.Games.FirstOrDefault(s => s.Kind == ItemKind.Game && s.Platform == "steam" && AchTitleKey(s.Title) == key);
        return hit != null ? ("steam", hit.Id) : (g.Platform, g.Id);
    }

    private static string AchTitleKey(string? t) => t == null ? "" : new string(t.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private RsPage AcPage(LibraryItem g, string? focusId = null)
    {
        var a = new AcState { FocusId = focusId };
        var page = new RsPage
        {
            Title = "成就",
            Build = () => new(),
            NoY = true,
            Bare = RwGlass,
            Paint = ds => AcPaint(ds, a, g),
            Move = dir => AcMove(a, dir),
            Activate = () => Cue(Sfx.Bump),
            Tab = delta => AcSetFilter(a, (a.Filter + delta + AcFilters.Length) % AcFilters.Length),
            Click = (x, y) => AcClick(a, x, y),
            FocusRect = () => AcFocusRect(a),
            Drag = dy => AcDrag(a, dy),
        };
        _ = AcLoad(a, g);
        return page;
    }

    private async Task AcLoad(AcState a, LibraryItem g)
    {
        try { var (sp, sid) = AchSrc(g); a.Set = await Achievements.LoadAsync(sp, sid); }
        catch (Exception ex) { Log.Warn($"achievements {g.Id}: {ex.Message}"); }
        a.Busy = false;
        if (a.FocusId is { } fid)
        {
            int i = AcList(a).FindIndex(x => x.Id == fid);
            if (i >= 0) { a.Idx = i; a.Top = Math.Max(0, i - AcVisible / 2); }
            a.FocusId = null;
        }
        RsPaintSoon();
    }

    private static List<Achievement> AcList(AcState a)
    {
        if (a.Set is not { } set) return new();
        IEnumerable<Achievement> all = set.List;
        if (a.Filter == 1) all = all.Where(x => x.Unlocked);
        else if (a.Filter == 2) all = all.Where(x => !x.Unlocked);
        return all.OrderByDescending(x => x.Unlocked)
            .ThenBy(x => !x.Unlocked && x.Hidden)
            .ThenByDescending(x => x.Unlocked ? x.UnlockTime : 0)
            .ThenByDescending(x => x.Percent ?? -1)
            .ToList();
    }

    private void AcSetFilter(AcState a, int f)
    {
        a.Filter = f;
        a.Idx = 0;
        a.Top = 0;
    }

    // ---------------- 画 ----------------

    // 12-08：液态玻璃浮窗（RsBareNow）用苹果系统色的文字灰阶和强调色
    private Color AcInk => RsBareNow ? GfLabel : RmInk;
    private Color AcSub => RsBareNow ? GfLabel2 : RsSub;
    private Color AcAccent => CpAccentInk;   // 主题色不变（jinyu 12-08）

    /// <summary>12-08：焦点框交给面板自己的焦点（流光 + 弹簧移动，和首页一样），这里只给位置。</summary>
    private (float X, float Y, float W, float H, float R)? AcFocusRect(AcState a)
    {
        if (a.Zone == 0) return (AcLeftX, AcFilterY + a.Filter * AcFilterPitch, AcLeftW, AcFilterH, RsBareNow ? 22 : AcFilterH / 2);
        int n = AcList(a).Count;
        if (n == 0) return null;
        int idx = Math.Clamp(a.Idx, 0, n - 1);
        return (AcListX, AcListY + (idx - a.Top) * (AcRowH + AcSep), AcListW, AcRowH, 30);
    }

    private void AcPaint(CanvasDrawingSession ds, AcState a, LibraryItem g)
    {
        var dev = ds.Device;
        // 左栏：完整封面（按原比例放进 300×450 的框，不裁）
        float cx = AcLeftX + AcLeftW / 2;
        string? art = g.Art is { } kit ? (kit.Has('p') ? kit.File('p') : kit.Has('q') ? kit.File('q') : null) : null;
        var cover = AgBitmapOf(art);
        if (cover != null)
        {
            double s = Math.Min(AcCoverW / cover.Size.Width, AcCoverH / cover.Size.Height);
            float iw = (float)(cover.Size.Width * s), ih = (float)(cover.Size.Height * s);
            float ix = cx - iw / 2, iy = AcCoverY + AcCoverH - ih;
            RsSoftShadow(ds, ix + 6, iy + 14, iw - 12, ih, iw * RwRound, 16, CocoonPalette.Dark ? 0.5f : 0.28f);
            using var rr = CanvasGeometry.CreateRoundedRectangle(dev, ix, iy, iw, ih, iw * RwRound, iw * RwRound);
            using (ds.CreateLayer(1, rr)) ds.DrawImage(cover, new Windows.Foundation.Rect(ix, iy, iw, ih), cover.Bounds, 1, CanvasImageInterpolation.HighQualityCubic);
        }
        else ds.FillRoundedRectangle(cx - AcCoverW / 2, AcCoverY, AcCoverW, AcCoverH, AcCoverW * RwRound, AcCoverW * RwRound, Ck(Color.FromArgb(255, 0xE2, 0xE3, 0xE7)));

        // 已解锁 / 总数 + 进度条
        int done = a.Set?.Unlocked ?? 0, total = a.Set?.Total ?? 0;
        float py = AcCoverY + AcCoverH + 44;
        if (total > 0)
        {
            using var bigF = new CanvasTextFormat { FontFamily = RwPoppinsB, FontSize = 72, FontWeight = new Windows.UI.Text.FontWeight(700), WordWrapping = CanvasWordWrapping.NoWrap };
            using var smallF = new CanvasTextFormat { FontFamily = RwPoppins, FontSize = 40, WordWrapping = CanvasWordWrapping.NoWrap };
            using var big = new CanvasTextLayout(dev, done.ToString(), bigF, 400, 100);
            using var small = new CanvasTextLayout(dev, $"/ {total}", smallF, 400, 100);
            float bw = (float)big.LayoutBounds.Width, sw = (float)small.LayoutBounds.Width, gap = 14;
            float x0 = cx - (bw + gap + sw) / 2;
            ds.DrawTextLayout(big, x0, py, AcInk);
            ds.DrawTextLayout(small, x0 + bw + gap, py + (float)(big.LayoutBounds.Height - small.LayoutBounds.Height) - 8, AcSub);
            float by = py + 112, bwid = AcLeftW - 40, bx = AcLeftX + 20;
            if (RsBareNow) ds.FillRoundedRectangle(bx, by, bwid, 14, 7, 7, GfFill);
            else if (CocoonPalette.Dark) DkWell(ds, bx, by, bwid, 14, 7);
            else ds.FillRoundedRectangle(bx, by, bwid, 14, 7, 7, CpTrack);
            float frac = Math.Clamp(done / (float)total, 0, 1);
            if (frac > 0)
            {
                float fw = MathF.Max(14, bwid * frac);
                using (var br = new CanvasLinearGradientBrush(dev, RwC1, RwC2) { StartPoint = new Vector2(bx, 0), EndPoint = new Vector2(bx + fw, 0) })
                    ds.FillRoundedRectangle(bx, by, fw, 14, 7, 7, br);
            }
        }

        // 筛选
        // 12-08 第三版（jinyu：选中还是 Cocoon 味——横贯整列的凸起胶囊 + 紫字）：照 iPadOS / iOS 27 侧栏选中——
        // 平的圆角块（不是胶囊、不凸起、没投影），焦点不在这组时是灰块、字照常；手柄焦点在这组时块变主题色、字变白。
        bool seg = RsBareNow;
        for (int i = 0; i < AcFilters.Length; i++)
        {
            float y = AcFilterY + i * AcFilterPitch;
            bool sel = i == a.Filter;
            if (sel && !seg)
            {
                if (RwGlass) GfPill(ds, AcLeftX, y, AcLeftW, AcFilterH, AcFilterH / 2);   // 12-05：玻璃家族按钮
                else if (CocoonPalette.Dark) DkRaised(ds, AcLeftX, y, AcLeftW, AcFilterH, AcFilterH / 2);
                else
                {
                    RsSoftShadow(ds, AcLeftX, y + 5, AcLeftW, AcFilterH, AcFilterH / 2, 9, 0.16f);
                    ds.FillRoundedRectangle(AcLeftX, y, AcLeftW, AcFilterH, AcFilterH / 2, AcFilterH / 2, Color.FromArgb(255, 0xFC, 0xFC, 0xFD));
                }
            }
            // 12-08：焦点框回来（jinyu「加上焦点框看看」）：选中块一直是灰的，焦点用焦点框表示
            bool hot = false;
            if (seg && sel) { ds.FillRoundedRectangle(AcLeftX, y, AcLeftW, AcFilterH, 22, 22, GfRowSel); }
            var ink = seg ? (hot ? Color.FromArgb(255, 255, 255, 255) : AcInk) : sel ? AcAccent : AcInk;
            using var f = new CanvasTextFormat { FontFamily = RwCjk, FontSize = 34, VerticalAlignment = CanvasVerticalAlignment.Center };
            ds.DrawText(AcFilters[i], new Windows.Foundation.Rect(AcLeftX + 40, y, AcLeftW - 160, AcFilterH), ink, f);
            int n = i switch { 0 => total, 1 => done, _ => total - done };
            if (a.Set != null)
            {
                using var fn = new CanvasTextFormat { FontFamily = RwPoppins, FontSize = 30, HorizontalAlignment = CanvasHorizontalAlignment.Right, VerticalAlignment = CanvasVerticalAlignment.Center };
                ds.DrawText(n.ToString(), new Windows.Foundation.Rect(AcLeftX + AcLeftW - 160, y, 124, AcFilterH), hot ? Color.FromArgb(210, 255, 255, 255) : sel && !seg ? ink : AcSub, fn);
            }
        }

        // 右栏：列表
        var list = AcList(a);
        if (list.Count == 0)
        {
            RaEmpty(ds, AcListX + AcListW / 2, (AcListY + AcListBottom) / 2, a.Busy ? "正在读取…" : a.Set == null ? "没读到成就" : a.Filter == 1 ? "还没有解锁" : "全部解锁了", 1);
            return;
        }
        a.Idx = Math.Clamp(a.Idx, 0, list.Count - 1);
        int vis = AcVisible;
        a.Top = Math.Clamp(a.Top, 0, Math.Max(0, list.Count - vis));
        if (a.Zone == 1)
        {
            if (a.Idx < a.Top) a.Top = a.Idx;
            if (a.Idx >= a.Top + vis) a.Top = a.Idx - vis + 1;
        }
        int shown = Math.Min(vis, list.Count - a.Top);
        float cardH = shown * AcRowH + (shown - 1) * AcSep;
        var seps = new List<float>();
        for (int k = 1; k < shown; k++) seps.Add(AcListY + k * (AcRowH + AcSep) - AcSep);
        CpCard(ds, AcListX, AcListY, AcListW, cardH, seps);
        bool rowSel = RsBareNow && a.Zone == 1;
        if (rowSel)
        {
            float fy = AcListY + (a.Idx - a.Top) * (AcRowH + AcSep);
            // 12-08（jinyu 质疑内缩圆角块）：iOS 列表的选中是整行铺满，贴卡片左右边，首末行跟卡片圆角；盖住上下分隔线
            using var card = CanvasGeometry.CreateRoundedRectangle(dev, AcListX, AcListY, AcListW, cardH, 30, 30);
            using (ds.CreateLayer(1, card)) ds.FillRectangle(AcListX, fy - AcSep - 2, AcListW, AcRowH + AcSep * 2 + 4, GfRowSel);
        }
        for (int k = 0; k < shown; k++)
        {
            int i = a.Top + k;
            AcPaintRow(ds, list[i], AcListX, AcListY + k * (AcRowH + AcSep));
        }
        // 上下还有：卡片边上一个小箭头
        if (a.Top + shown < list.Count) AcChevron(ds, AcListX + AcListW / 2, AcListY + cardH + 22, down: true);
    }

    private void AcPaintRow(CanvasDrawingSession ds, Achievement x, float x0, float y)
    {
        var dev = ds.Device;
        bool secret = x.Hidden && !x.Unlocked;
        const float icon = 88;
        float ix = x0 + 26, iy = y + (AcRowH - icon) / 2;
        using (var rr = CanvasGeometry.CreateRoundedRectangle(dev, ix, iy, icon, icon, 16, 16))
        {
            var bmp = secret ? null : AgBitmapOf(x.Unlocked ? x.Icon : x.IconGray ?? x.Icon);
            if (bmp != null)
                using (ds.CreateLayer(x.Unlocked || x.IconGray != null ? 1f : 0.45f, rr))
                    ds.DrawImage(bmp, new Windows.Foundation.Rect(ix, iy, icon, icon), bmp.Bounds, 1, CanvasImageInterpolation.HighQualityCubic);
            else
            {
                ds.FillGeometry(rr, Ck(Color.FromArgb(255, 0xE2, 0xE3, 0xE7)));
                if (secret)
                {
                    using var f = new CanvasTextFormat { FontFamily = RwPoppinsB, FontSize = 44, FontWeight = new Windows.UI.Text.FontWeight(700), HorizontalAlignment = CanvasHorizontalAlignment.Center, VerticalAlignment = CanvasVerticalAlignment.Center };
                    ds.DrawText("?", new Windows.Foundation.Rect(ix, iy, icon, icon), AcSub, f);
                }
            }
        }

        // 行尾：解锁日期（已解锁）/ 解锁率
        float right = x0 + AcListW - 36, tailW = 0;
        string? date = x.Unlocked && x.UnlockTime > 0 ? DateTimeOffset.FromUnixTimeSeconds(x.UnlockTime).ToLocalTime().ToString("yyyy-MM-dd") : null;
        string? pct = x.Percent is { } p ? (p < 10 ? p.ToString("0.0") : p.ToString("0")) + " %" : null;
        bool rare = x.Percent is < 5;
        if (date != null || pct != null)
        {
            tailW = 200;
            using var fd = new CanvasTextFormat { FontFamily = RwPoppins, FontSize = 28, HorizontalAlignment = CanvasHorizontalAlignment.Right, VerticalAlignment = CanvasVerticalAlignment.Center, WordWrapping = CanvasWordWrapping.NoWrap };
            if (date != null && pct != null)
            {
                ds.DrawText(date, new Windows.Foundation.Rect(right - tailW, y + 18, tailW, 44), AcInk, fd);
                ds.DrawText(pct, new Windows.Foundation.Rect(right - tailW, y + 62, tailW, 44), rare ? AcAccent : AcSub, fd);
            }
            else ds.DrawText(date ?? pct!, new Windows.Foundation.Rect(right - tailW, y, tailW, AcRowH), date != null ? AcInk : rare ? AcAccent : AcSub, fd);
        }

        // 名字 + 说明
        float tx = ix + icon + 28, tw = right - tailW - 24 - tx;
        string name = secret ? "隐藏成就" : x.Name;
        var nameInk = x.Unlocked ? AcInk : RsBareNow ? GfLabel2 : Ck(Color.FromArgb(255, 0x4A, 0x4C, 0x54));
        using var fname = new CanvasTextFormat { FontFamily = RmFont(name), FontSize = 34, FontWeight = RsWt(name), WordWrapping = CanvasWordWrapping.NoWrap, TrimmingGranularity = CanvasTextTrimmingGranularity.Character, TrimmingSign = CanvasTrimmingSign.Ellipsis, VerticalAlignment = CanvasVerticalAlignment.Center };
        if (secret || string.IsNullOrWhiteSpace(x.Desc))
        {
            ds.DrawText(name, new Windows.Foundation.Rect(tx, y, tw, AcRowH), nameInk, fname);
            return;
        }
        ds.DrawText(name, new Windows.Foundation.Rect(tx, y + 14, tw, 50), nameInk, fname);
        using var fdesc = new CanvasTextFormat { FontFamily = RmFont(x.Desc), FontSize = 26, WordWrapping = CanvasWordWrapping.NoWrap, TrimmingGranularity = CanvasTextTrimmingGranularity.Character, TrimmingSign = CanvasTrimmingSign.Ellipsis, VerticalAlignment = CanvasVerticalAlignment.Center };
        ds.DrawText(x.Desc, new Windows.Foundation.Rect(tx, y + 64, tw, 44), AcSub, fdesc);
    }

    private void AcChevron(CanvasDrawingSession ds, float cx, float cy, bool down)
    {
        using var pb = new CanvasPathBuilder(ds.Device);
        float d = down ? 1 : -1;
        pb.BeginFigure(cx - 14, cy - 6 * d); pb.AddLine(cx, cy + 6 * d); pb.AddLine(cx + 14, cy - 6 * d); pb.EndFigure(CanvasFigureLoop.Open);
        using var g = CanvasGeometry.CreatePath(pb);
        ds.DrawGeometry(g, AcSub, 5, RwRoundStroke);
    }

    /// <summary>奖杯（菜单「成就」行的贴纸图标）：杯身 + 两边把手 + 杯脚 + 底座。</summary>
    private static CanvasGeometry AcTrophy(ICanvasResourceCreator dev, float cx, float cy, float k)
    {
        using var pb = new CanvasPathBuilder(dev);
        pb.BeginFigure(cx - 15 * k, cy - 20 * k);
        pb.AddLine(cx + 15 * k, cy - 20 * k);
        pb.AddLine(cx + 15 * k, cy - 6 * k);
        pb.AddCubicBezier(new Vector2(cx + 15 * k, cy + 6 * k), new Vector2(cx + 8 * k, cy + 10 * k), new Vector2(cx, cy + 10 * k));
        pb.AddCubicBezier(new Vector2(cx - 8 * k, cy + 10 * k), new Vector2(cx - 15 * k, cy + 6 * k), new Vector2(cx - 15 * k, cy - 6 * k));
        pb.EndFigure(CanvasFigureLoop.Closed);
        using var cup = CanvasGeometry.CreatePath(pb);
        using var hl = CanvasGeometry.CreateEllipse(dev, cx - 17 * k, cy - 10 * k, 7 * k, 8 * k);
        using var hlr = hl.Stroke(4.5f * k);
        using var hr = CanvasGeometry.CreateEllipse(dev, cx + 17 * k, cy - 10 * k, 7 * k, 8 * k);
        using var hrr = hr.Stroke(4.5f * k);
        using var stem = CanvasGeometry.CreateRectangle(dev, cx - 3.5f * k, cy + 8 * k, 7 * k, 8 * k);
        using var foot = CanvasGeometry.CreateRoundedRectangle(dev, cx - 13 * k, cy + 15 * k, 26 * k, 7 * k, 3 * k, 3 * k);
        var acc = cup.CombineWith(hlr, Matrix3x2.Identity, CanvasGeometryCombine.Union);
        foreach (var part in new[] { hrr, stem, foot })
        {
            var u = acc.CombineWith(part, Matrix3x2.Identity, CanvasGeometryCombine.Union);
            acc.Dispose();
            acc = u;
        }
        return acc;
    }

    // ---------------- 输入 ----------------

    private bool AcMove(AcState a, Direction dir)
    {
        int n = AcList(a).Count;
        switch (dir)
        {
            case Direction.Left:
                if (a.Zone == 0) return false;
                a.Zone = 0;
                return true;
            case Direction.Right:
                if (a.Zone == 1 || n == 0) return false;
                a.Zone = 1;
                return true;
        }
        int d = dir == Direction.Down ? 1 : -1;
        if (a.Zone == 0)
        {
            int f = a.Filter + d;
            if (f < 0 || f >= AcFilters.Length) return false;
            AcSetFilter(a, f);
            return true;
        }
        int j = a.Idx + d;
        if (j < 0 || j >= n) return false;
        a.Idx = j;
        return true;
    }

    private bool AcClick(AcState a, float x, float y)
    {
        if (x >= AcLeftX && x <= AcLeftX + AcLeftW && y >= AcFilterY && y < AcFilterY + AcFilters.Length * AcFilterPitch)
        {
            int f = (int)((y - AcFilterY) / AcFilterPitch);
            if (f == a.Filter) return false;
            AcSetFilter(a, f);
            a.Zone = 0;
            return true;
        }
        if (x >= AcListX && x <= AcListX + AcListW && y >= AcListY && y <= AcListBottom)
        {
            int i = a.Top + (int)((y - AcListY) / (AcRowH + AcSep));
            if (i >= AcList(a).Count) return false;
            a.Idx = i;
            a.Zone = 1;
            return true;
        }
        return false;
    }

    /// <summary>上下拖：每拖过一行高滚一行（焦点留在可见范围里）。返回是否要重画。</summary>
    private bool AcDrag(AcState a, float dy)
    {
        int n = AcList(a).Count, vis = AcVisible;
        if (n <= vis) return false;
        a.DragAcc += dy;
        bool moved = false;
        while (MathF.Abs(a.DragAcc) >= AcRowH + AcSep)
        {
            int step = a.DragAcc > 0 ? -1 : 1;
            a.DragAcc += step * (AcRowH + AcSep);
            int top = Math.Clamp(a.Top + step, 0, n - vis);
            if (top == a.Top) { a.DragAcc = 0; break; }
            a.Top = top;
            moved = true;
        }
        if (moved)
        {
            a.Zone = 1;
            a.Idx = Math.Clamp(a.Idx, a.Top, a.Top + vis - 1);
        }
        return moved;
    }
}
