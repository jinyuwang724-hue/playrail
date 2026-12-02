// 搜索页（12-02 jinyu：搜索做成单独一页）：主页 / Steam / 本地页左上的搜索圆钮按 A 打开。
// Cocoon 二级页面板：顶上一条搜索框（打开就进输入），下面是结果，一行一款：
//   竖封面小图 · 游戏名 · 平台（Steam / 本地 / 文件夹 / Xbox）· 右边「开始」（主题色）或「安装」（灰）；正在玩的写「继续」。
// ↑↓ 在搜索框和结果之间走，A 在结果上直接开始 / 安装（面板先收起），A 在搜索框上重新输入，B 退出。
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
        RsOpen(new LibraryItem { Id = "__search", Title = "搜索", Kind = ItemKind.Game }, page, SrPage(s));
        After(260, () => SrEdit(s));   // 打开就能打字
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
            if (dir == Direction.Up && s.Sel > -1) { s.Sel--; return true; }
            if (dir == Direction.Down && s.Sel < n - 1) { s.Sel++; return true; }
            return false;
        },
        Activate = () =>
        {
            if (s.Sel < 0 || s.Sel >= s.Results.Count) { SrEdit(s); return; }
            var g = s.Results[s.Sel];
            RsCloseAll();
            if (RunningGame(g.Id) is { } running) { ResumeGame(running); return; }
            Cue(Sfx.Activate);
            LaunchOrInstall(g);
        },
    };

    private void SrEdit(SrState s)
    {
        if (_rs is not { } rs || rs.Stack.Count == 0 || rs.Stack[^1].Title != "搜索") return;
        RsBeginEdit(rs, new RsRow
        {
            Kind = RsKind.Field, Title = "搜索", Value = s.Query,
            Commit = q =>
            {
                s.Query = q.Trim();
                s.Searched = s.Query.Length > 0;
                s.Results = s.Searched ? SearchItems(s.Query).Where(g => g.Kind == ItemKind.Game).Take(60).ToList() : new();
                s.Sel = s.Results.Count > 0 ? 0 : -1;
                RsPaintSoon();
            },
        });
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
        bool empty = s.Query.Length == 0;
        CaText(ds, empty ? "游戏名" : s.Query, CaX + 116, sy + SrFieldH / 2 - 24, CaW - 300, 48, 36, empty ? RsSub : RmInk, wrap: false);
        if (s.Searched) CaChip(ds, $"{s.Results.Count} 款", CaX + CaW - 40, sy + SrFieldH / 2, 0);
        if (s.Sel < 0) RaFocusRect(ds, CaX, sy, CaW, SrFieldH, 30);
        if (!s.Searched) return;
        if (s.Results.Count == 0) { RaEmpty(ds, CaX + CaW / 2, 700, $"没有找到「{s.Query}」", 1); return; }
        // 结果
        float ly = sy + SrFieldH + 28;
        int vis = Math.Max(1, (int)((CaBottom - ly) / SrRowH));
        int top = Math.Clamp(s.Sel - vis + 1, 0, Math.Max(0, s.Results.Count - vis));
        int count = Math.Min(vis, s.Results.Count - top);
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
