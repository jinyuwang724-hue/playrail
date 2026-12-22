// 搜索页（12-02 jinyu：搜索做成单独一页）：主页 / Steam / 本地页左上的搜索圆钮按 A 打开。
// Cocoon 二级页面板：顶上一条搜索框（打开就进输入），下面是结果，一行一款：
//   竖封面小图 · 游戏名 · 平台（Steam / 本地 / 文件夹 / Xbox）· 右边「开始」（主题色）或「安装」（灰）；正在玩的写「继续」。
// ↑↓ 在搜索框和结果之间走，A 在结果上直接开始 / 安装（面板先收起），A 在搜索框上重新输入，B 退出。
// 12-22 jinyu：不再另弹输入卡，直接在搜索框里打字（WallStage.CocoonSearch.Input.cs），边打边出结果。
using System.Numerics;
using ClawLibrary.Data;
using ClawLibrary.Engine;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Windows.UI;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private sealed class SrState
    {
        public string Query = "";
        public List<LibraryItem> Results = new();
        /// <summary>-1 = 焦点在搜索框上。</summary>
        public int Sel = -1;
        public bool Searched;
    }

    private const float SrRowH = 150, SrFieldH = 104;

    private void SrOpen(CsPage page)
    {
        var s = new SrState();
        Cue(Sfx.ModalShow);
        _ = SearchIndexRefresh();
        RsOpen(new LibraryItem { Id = "__search", Title = "搜索", Kind = ItemKind.Game }, page, SrPage(s));
        After(200, () => SrEdit(s));   // 打开就能打字
    }

    private RsPage SrPage(SrState s) => new()
    {
        Title = "搜索",
        NoY = true,
        Build = () => new(),
        Paint = ds => SrPaint(ds, s),
        Move = dir =>
        {
            int n = s.Results.Count;
            if (SrTyping(s))
            {
                if (dir is Direction.Left or Direction.Right) return SrCaretStep(dir == Direction.Right ? 1 : -1);
                if (dir != Direction.Down || n == 0) return false;
                SrStop();
                s.Sel = 0;
                return true;
            }
            if (dir == Direction.Up && s.Sel > -1) { s.Sel--; return true; }
            if (dir == Direction.Down && s.Sel < n - 1) { s.Sel++; return true; }
            return false;
        },
        Activate = () => SrActivate(s),
        Click = (x, y) => SrClick(s, x, y),
        // 正在打字、已经有字：B 先收起键盘，字和结果留着；没打字就直接退出
        BackHook = () => { if (!SrTyping(s) || s.Query.Length == 0) return false; SrStop(); return true; },
        Closed = SrClosed,
    };

    private void SrActivate(SrState s)
    {
        if (SrTyping(s))
        {
            SrStop();
            s.Sel = s.Results.Count > 0 ? 0 : -1;
            Cue(Sfx.Positive);
            return;
        }
        if (s.Sel < 0 || s.Sel >= s.Results.Count) { SrEdit(s); return; }
        var g = s.Results[s.Sel];
        RsCloseAll();
        if (RunningGame(g.Id) is { } running) { ResumeGame(running); return; }
        Cue(Sfx.Activate);
        LaunchOrInstall(g);
    }

    /// <summary>触屏 / 鼠标：点搜索框接着打；点结果选中，点右边的按钮（或已选中的那行）直接开始；点别处收起键盘。</summary>
    private bool SrClick(SrState s, float x, float y)
    {
        bool inX = x >= CaX && x <= CaX + CaW;
        if (inX && y >= CaTop && y <= CaTop + SrFieldH) { s.Sel = -1; SrEdit(s); return true; }
        var (ly, top, count) = SrView(s);
        if (inX && count > 0 && y >= ly && y < ly + count * SrRowH)
        {
            int i = top + (int)((y - ly) / SrRowH);
            bool go = i == s.Sel || x >= CaX + CaW - 40 - 150;
            SrStop();
            s.Sel = i;
            if (go) _dq.TryEnqueue(() => { if (_rs is { } rs && rs.Item.Id == "__search") SrActivate(s); });
            return true;
        }
        if (!SrTyping(s)) return false;
        SrStop();
        return true;
    }

    /// <summary>结果列表：起始 y、第一行是第几款、露出几行。</summary>
    private static (float Y, int Top, int Count) SrView(SrState s)
    {
        float ly = CaTop + SrFieldH + 28;
        int vis = Math.Max(1, (int)((CaBottom - ly) / SrRowH));
        int top = Math.Clamp(s.Sel - vis + 1, 0, Math.Max(0, s.Results.Count - vis));
        return (ly, top, Math.Min(vis, s.Results.Count - top));
    }

    private void SrSearch(SrState s, string text)
    {
        string q = text.Trim();
        if (q == s.Query) return;
        s.Query = q;
        s.Searched = q.Length > 0;
        s.Results = s.Searched ? SearchItems(q).Where(g => g.Kind == ItemKind.Game).Take(60).ToList() : new();
        s.Sel = -1;
        RsPaintSoon();
    }

    private static string SrPlatform(LibraryItem g) => g.Platform switch
    {
        "steam" => "Steam", "xbox" => "Xbox", "folder" => "文件夹", _ => "本地",
    };

    private void SrPaint(CanvasDrawingSession ds, SrState s)
    {
        // 搜索框
        float sy = CaTop;
        ScCard(ds, CaX, sy, CaW, SrFieldH);
        CaSearchGlyph(ds, CaX + 62, sy + SrFieldH / 2);
        if (!SrTyping(s)) SrDrawText(ds, s.Query, SrTextX, sy, trim: true);   // 打字时文字在自己那层（SrPaintText）
        if (s.Searched) CaChip(ds, $"{s.Results.Count} 款", CaX + CaW - 40, sy + SrFieldH / 2, 0);
        if (s.Sel < 0) RaFocusRect(ds, CaX, sy, CaW, SrFieldH, 30);
        if (!s.Searched) return;
        if (s.Results.Count == 0) { RaEmpty(ds, CaX + CaW / 2, SrTyping(s) ? 490 : 700, $"没有找到「{(s.Query.Length > 24 ? s.Query[..24] + "…" : s.Query)}」", 1); return; }
        // 结果
        var (ly, top, count) = SrView(s);
        ScCard(ds, CaX, ly, CaW, SrRowH * count);
        for (int k = 0; k < count; k++)
        {
            int i = top + k;
            var g = s.Results[i];
            float y = ly + k * SrRowH, cy = y + SrRowH / 2;
            if (k > 0) ds.FillRectangle(CaX + 30, y - 1, CaW - 60, 2, RsLine);
            string? cover = g.Art is { } a && a.Has('p') ? a.File('p') : LaunchArtFiles(g).Portrait;
            CaArtSlot(ds, cover, CaX + 34, y + 15, 80, 120, 12);
            CaText(ds, g.Title, CaX + 144, y + 30, CaW - 560, 52, 36, RmInk, wrap: false);
            CaChipLeft(ds, SrPlatform(g), CaX + 144, y + 108, 0);
            // 右边：开始 / 安装 / 继续
            bool running = RunningGame(g.Id) != null;
            string act = running ? "继续" : g.Installed ? "开始" : "安装";
            float aw = 150, ah = 64, ax = CaX + CaW - 40 - aw, ay = cy - ah / 2;
            if (g.Installed || running)
            {
                using var br = new Microsoft.Graphics.Canvas.Brushes.CanvasLinearGradientBrush(ds.Device, RwC1, RwC2) { StartPoint = new Vector2(ax, ay), EndPoint = new Vector2(ax + aw, ay) };
                ds.FillRoundedRectangle(ax, ay, aw, ah, ah / 2, ah / 2, br);
            }
            else ds.FillRoundedRectangle(ax, ay, aw, ah, ah / 2, ah / 2, Ck(Color.FromArgb(255, 0xE6, 0xE6, 0xEB)));
            using (var tf = new CanvasTextFormat { FontFamily = RmFont(act), FontSize = 30, FontWeight = RsWt(act, 600), HorizontalAlignment = CanvasHorizontalAlignment.Center, VerticalAlignment = CanvasVerticalAlignment.Center })
                ds.DrawText(act, new Windows.Foundation.Rect(ax, ay, aw, ah), g.Installed || running ? Color.FromArgb(255, 255, 255, 255) : RmInk, tf);
            if (i == s.Sel) RaFocusRect(ds, CaX, y, CaW, SrRowH, k == 0 || k == count - 1 ? 30 : 12);
        }
    }
}
