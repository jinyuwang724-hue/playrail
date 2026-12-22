// 首页往下「媒体与相册」下面接的商店几排（12-05 jinyu 选的：大促横幅、愿望单在打折、限时免费领取、愿望单即将发售）。
// 数据在 Data/StoreFeeds.cs（按商店分来源，以后接 Epic 账号只补来源）。没有内容的排不显示，下面的排往上接，整页能滚到的底跟着变。
// 每排横着滚，↑↓ 换排；卡片：上面是商店横图（原比例），下面一块玻璃写名字和价格 / 时间。A = 打开商店页（Steam 走客户端，Epic 走浏览器）。
using System.Numerics;
using ClawLibrary.Data;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI.Composition;
using Windows.UI;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private static readonly (string Kind, string Title)[] HdRowKinds =
    {
        ("deal", "今日特惠"), ("soon", "愿望单即将发售"), ("sale", "愿望单在打折"), ("free", "限时免费领取"),   // 12-05 jinyu：大促横幅删掉，换成今日特惠
    };
    private const float HdStW = 448, HdStStep = 484, HdStR = 24, HdStText = 96;
    // 12-05 jinyu：大促不用玻璃面板、不居中——当一排的大标题，左对齐直接写在暗背景上；焦点框只框住字（左右各留 HdBnPad）
    private const float HdBnW = CsW - 2 * HdEdge, HdBnH = 150, HdBnR = 24, HdBnPad = 24;
    private const float HdTitleGap = 52, HdRowGap = 60;   // 标题顶到卡片顶；上一排卡片底到下一排标题顶（和上面三排一样）

    private sealed class HdRow
    {
        public required int Zone;
        public required string Kind, Title;
        public required ContainerVisual Box;
        public required SpriteVisual TitleV;
        public CompositionDrawingSurface? TitleS;
        public readonly List<HdCard> Cards = new();
        public List<StoreItem> Items = new();
        public StoreEvent? Event;
        public bool Shown;
        public float Y, TitleY, X, W, H, R, ImgH;
    }

    private StoreFeeds.Snapshot? _hdStore;
    private long _hdStoreAt;

    private void HdRowsBuild(HdState hd)
    {
        for (int i = 0; i < HdRowKinds.Length; i++)
        {
            var (kind, title) = HdRowKinds[i];
            var box = G.Container(relative: false);
            box.Size = new Vector2(CsW, CsH);
            box.IsVisible = false;
            var tv = G.Sprite(G.C.CreateSurfaceBrush(), relative: false);
            tv.IsVisible = false;
            hd.Body.Children.InsertAtTop(tv);
            hd.Body.Children.InsertAtTop(box);
            float imgH = kind == "free" ? HdStW * 9 / 16 : MathF.Round(HdStW * 215 / 460);
            hd.Rows.Add(kind == "event"
                ? new HdRow { Zone = 4 + i, Kind = kind, Title = title, Box = box, TitleV = tv, W = HdBnW, H = HdBnH, R = HdBnR }
                : new HdRow { Zone = 4 + i, Kind = kind, Title = title, Box = box, TitleV = tv, W = HdStW, H = imgH + HdStText, R = HdStR, ImgH = imgH });
        }
    }

    private static HdRow? HdRowOf(HdState hd, int zone) => zone >= 4 && zone - 4 < hd.Rows.Count && hd.Rows[zone - 4] is { Shown: true } r ? r : null;

    private static List<int> HdZones(HdState hd)
    {
        var z = new List<int> { 1, 2, 3 };
        foreach (var r in hd.Rows) if (r.Shown) z.Add(r.Zone);
        return z;
    }

    private static float HdRowEnd(HdRow r) => r.Kind == "event" ? 0 : Math.Max(0, HdEdge + r.Cards.Count * HdStStep - (HdStStep - r.W) + HdEdge - CsW);

    /// <summary>按有没有内容排位置：没内容的排不显示，下面的往上接。</summary>
    private void HdLayoutRows(HdState hd)
    {
        float y = HdMdY + HdMdH + HdRowGap, bottom = HdMdY + HdMdH;
        foreach (var r in hd.Rows)
        {
            r.Box.IsVisible = r.TitleV.IsVisible = r.Shown;
            if (!r.Shown) continue;
            r.TitleY = y;
            r.Y = r.Title.Length > 0 ? y + HdTitleGap : y;
            r.X = Math.Clamp(r.X, 0, HdRowEnd(r));
            r.Box.StopAnimation("Offset");
            r.Box.Offset = new Vector3(-r.X, r.Y, 0);
            r.TitleV.Offset = new Vector3(0, r.TitleY, 0);
            bottom = r.Y + r.H;
            y = bottom + HdRowGap;
        }
        hd.End = Math.Max(HdScrollEnd, bottom + HdBottomGap - CsH);
    }

    // ---------------- 数据 ----------------

    private async Task HdLoadStore(HdState hd)
    {
        if (_hdStore is { } cached) HdApplyStore(hd, cached);
        long now = Environment.TickCount64;
        if (_hdStore != null && now - _hdStoreAt < 15 * 60_000) return;
        _hdStoreAt = now;
        try
        {
            var snap = await Task.Run(async () =>
            {
                string? sid = null;
                var root = Steam.Root();
                var dir = root == null ? null : Steam.UserDir(root);
                if (dir != null && uint.TryParse(Path.GetFileName(dir), out var acct)) sid = (76561197960265728UL + acct).ToString();
                return await StoreFeeds.LoadAsync(new StoreContext(sid), max: 10);
            });
            _hdStore = snap;
            Log.Info($"home down store: sale {snap.Sale.Count}, free {snap.Free.Count}, soon {snap.Soon.Count}, deals {snap.Deals.Count}");
            if (_hd == hd && hd.Open) HdApplyStore(hd, snap);
        }
        catch (Exception ex) { Log.Warn($"home down store: {ex.Message}"); }
    }

    private void HdApplyStore(HdState hd, StoreFeeds.Snapshot snap)
    {
        foreach (var r in hd.Rows)
        {
            r.Event = r.Kind == "event" ? snap.Event : null;
            if (r.Kind == "event")
            {
                // 有官方宣传图：一张 16:9 的卡（和下面几排卡同宽），字写在卡右边；没有图：只有字
                bool art = r.Event?.Image != null;
                r.H = art ? MathF.Round(HdStW * 9 / 16) : HdBnH;
                r.R = art ? HdStR : HdBnR;
                foreach (var c0 in r.Cards) c0.H = r.H;
            }
            r.Items = r.Kind switch { "sale" => snap.Sale, "deal" => snap.Deals, "free" => snap.Free, "soon" => snap.Soon, _ => new() };
            int n = r.Kind == "event" ? (r.Event != null ? 1 : 0) : r.Items.Count;
            r.Shown = n > 0;
            while (r.Cards.Count > n)
            {
                var c = r.Cards[^1];
                r.Cards.RemoveAt(r.Cards.Count - 1);
                GlassDrop(c.V);
                try { r.Box.Children.Remove(c.V); c.S?.Dispose(); c.V.Dispose(); } catch (ObjectDisposedException) { }
            }
            while (r.Cards.Count < n) r.Cards.Add(HdNewCard(r.Box, HdEdge + r.Cards.Count * HdStStep, r.W, r.H));
        }
        HdLayoutRows(hd);
        if (hd.Zone >= 4 && HdRowOf(hd, hd.Zone) == null) hd.Zone = 3;
        if (hd.Zone >= 4 || hd.ScrollY > hd.End) HdFocus(hd, move: false);
        // 一排一帧地画（一次把几十块玻璃都建出来，合成器那一帧会顿）
        var rows = hd.Rows.Where(r => r.Shown).ToList();
        void Step(int k)
        {
            if (_hd != hd || !hd.Open || k >= rows.Count) { if (_hd == hd) HdCull(hd); return; }
            long t = System.Diagnostics.Stopwatch.GetTimestamp();
            HdPaintRow(hd, rows[k]);
            HdSlow("paint store " + rows[k].Kind, t);
            HdCull(hd);
            After(16, () => Step(k + 1));
        }
        Step(0);
    }

    // ---------------- 画 ----------------

    /// <summary>onlyWaiting：只重画上次图还没到的卡（图到了以后的重画）。</summary>
    private void HdPaintRow(HdState hd, HdRow r, bool onlyWaiting = false)
    {
        if (!onlyWaiting && r.Kind != "event")
        {
            using var ds = HdDraw(ref r.TitleS, r.TitleV, CsW, 56);
            HdText(ds, r.Title, HdEdge, 0, 32, 600, HdWhite);
        }
        for (int i = 0; i < r.Cards.Count; i++)
        {
            var c = r.Cards[i];
            if (onlyWaiting && !c.Wait) continue;
            if (r.Kind == "event") { HdPaintEvent(hd, r, c); continue; }
            if (i >= r.Items.Count) continue;
            var it = r.Items[i];
            var img = it.Image != null ? HdImage(it.Image) : null;
            c.Wait = it.Image != null && img == null;
            HdPanel(hd, ref c.S, c.V, c.X, 0, c.W, c.H, r.R, new Vector2(0, HdRestAt(r.H)), ds =>
            {
                using (var clip = CanvasGeometry.CreateRoundedRectangle(ds, 0, 0, c.W, c.H, r.R, r.R))
                using (ds.CreateLayer(1, clip))
                {
                    ds.FillRectangle(0, 0, c.W, r.ImgH, Color.FromArgb(40, 255, 255, 255));
                    if (img != null) HdDrawFit(ds, img, 0, 0, c.W, r.ImgH);
                }
                float ty = r.ImgH + 14;
                HdText(ds, it.Title, 24, ty, 24, 600, HdWhite, c.W - 48);
                HdStoreLine(ds, r.Kind, it, 24, ty + 40, c.W - 48);
            });
        }
    }

    private void HdPaintEvent(HdState hd, HdRow r, HdCard c)
    {
        if (r.Event is not { } e) return;
        var now = DateTimeOffset.Now;
        bool on = now >= e.Start;
        string sub = on ? $"进行中 · {HdLeft(e.End - now, "还剩")}" : $"{e.Start.ToLocalTime():M月d日 HH:mm} 开始 · {HdLeft(e.Start - now, "还有")}";
        if (e.Image != null) { HdPaintEventArt(hd, r, c, e, sub); return; }
        using (var t = HdDraw(ref r.TitleS, r.TitleV, 8, 8)) { }
        float tw, sw;
        using (var dev = new CanvasCommandList(CanvasDevice.GetSharedDevice()))
        using (var m = dev.CreateDrawingSession())
        {
            using (var l = TextKit.Layout(m, e.Name, TextKit.Ui(700), 56, 2000, CanvasHorizontalAlignment.Left)) tw = (float)l.LayoutBounds.Width;
            using (var l = TextKit.Layout(m, sub, TextKit.Ui(500), 26, 2000, CanvasHorizontalAlignment.Left)) sw = (float)l.LayoutBounds.Width;
        }
        GlassDrop(c.V);
        c.X = HdEdge - HdBnPad;
        c.W = r.W = MathF.Min(HdBnW, MathF.Ceiling(MathF.Max(tw, sw)) + 2 * HdBnPad);
        c.V.Offset = new Vector3(c.X, 0, 0);
        using var ds = HdDraw(ref c.S, c.V, c.W, c.H);
        HdText(ds, e.Name, HdBnPad, 14, 56, 700, HdWhite, c.W - 2 * HdBnPad);
        HdText(ds, sub, HdBnPad, 92, 26, 500, HdDim, c.W - 2 * HdBnPad);
    }

    /// <summary>有官方图：卡里只有图（和下面几排一样的玻璃边、圆角），名字和时间写在卡右边的暗背景上，和卡竖直居中。</summary>
    private void HdPaintEventArt(HdState hd, HdRow r, HdCard c, StoreEvent e, string sub)
    {
        var img = HdImage(e.Image!);
        c.Wait = img == null;
        c.X = HdEdge;
        c.W = r.W = HdStW;
        c.V.Offset = new Vector3(c.X, 0, 0);
        HdPanel(hd, ref c.S, c.V, c.X, 0, c.W, c.H, r.R, new Vector2(0, HdRestAt(r.H)), ds =>
        {
            using var clip = CanvasGeometry.CreateRoundedRectangle(ds, 0, 0, c.W, c.H, r.R, r.R);
            using (ds.CreateLayer(1, clip))
            {
                ds.FillRectangle(0, 0, c.W, c.H, Color.FromArgb(40, 255, 255, 255));
                if (img != null) HdDrawFit(ds, img, 0, 0, c.W, c.H);
            }
        });
        using var t = HdDraw(ref r.TitleS, r.TitleV, CsW, c.H);
        float tx = HdEdge + c.W + 44, ty = c.H / 2 - 56;
        HdText(t, e.Name, tx, ty, 56, 700, HdWhite, CsW - tx - HdEdge);
        HdText(t, sub, tx, ty + 78, 26, 500, HdDim, CsW - tx - HdEdge);
    }

    private static string HdLeft(TimeSpan t, string word)
    {
        if (t.TotalHours < 1) return $"{word}不到 1 小时";
        if (t.TotalDays < 1) return $"{word} {(int)Math.Ceiling(t.TotalHours)} 小时";
        return $"{word} {(int)Math.Ceiling(t.TotalDays)} 天";
    }

    /// <summary>卡片第二行：打折 = 折扣 + 现价 + 划掉的原价 + 截止；免费 = 免费 + 划掉的原价 + 截止 / 开始；即将发售 = 日期 + 还有几天。</summary>
    private static void HdStoreLine(CanvasDrawingSession ds, string kind, StoreItem it, float x, float y, float w)
    {
        var now = DateTimeOffset.Now;
        float cx = x;
        void Run(string s, float size, ushort weight, Color col, bool strike = false)
        {
            using var l = TextKit.Layout(ds, s, TextKit.Ui(weight), size, 1000, CanvasHorizontalAlignment.Left);
            ds.DrawTextLayout(l, cx, y, col);
            float lw = (float)l.LayoutBounds.Width;
            if (strike) ds.DrawLine(cx, y + size * 0.72f, cx + lw, y + size * 0.72f, col, 1.5f);
            cx += lw + 12;
        }
        string? right = null;
        switch (kind)
        {
            case "sale":
            case "deal":
            {
                using (var l = TextKit.Layout(ds, $"-{it.Discount}%", TextKit.Ui(700), 20, 200, CanvasHorizontalAlignment.Left))
                {
                    float pw = (float)l.LayoutBounds.Width + 16;
                    ds.FillRoundedRectangle(cx, y - 1, pw, 30, 8, 8, Color.FromArgb(56, 255, 255, 255));
                    ds.DrawTextLayout(l, cx + 8, y + 2, HdWhite);
                    cx += pw + 12;
                }
                if (it.Price != null) Run(it.Price, 22, 600, HdWhite);
                if (it.OldPrice != null) Run(it.OldPrice, 20, 400, HdDim, strike: true);
                if (it.End is { } end) right = $"到 {end.ToLocalTime():M月d日}";
                break;
            }
            case "free":
            {
                bool later = it.Start > now;
                Run(later ? "即将免费" : "免费", 22, 600, HdWhite);
                if (it.OldPrice != null) Run(it.OldPrice, 20, 400, HdDim, strike: true);
                right = later && it.Start is { } s ? $"{it.Store} · {s.ToLocalTime():M月d日}开始" : it.End is { } e ? $"{it.Store} · 到 {e.ToLocalTime():M月d日}" : it.Store;
                break;
            }
            default:
            {
                if (it.Release is { } rel && rel > now)
                {
                    Run(rel.ToLocalTime().ToString("yyyy年M月d日"), 22, 600, HdWhite);
                    right = HdLeft(rel - now, "还有");
                }
                else Run(string.IsNullOrEmpty(it.ReleaseNote) ? "即将推出" : it.ReleaseNote!, 22, 500, HdWhite);
                break;
            }
        }
        if (right != null) HdText(ds, right, x, y + 2, 20, 400, HdDim, w, CanvasHorizontalAlignment.Right);
    }

    /// <summary>图按原比例放进框里：比例差不多（3 % 以内）就铺满（裁掉的不到 3 %），差得多就整张放进去、两边留底色。</summary>
    private static void HdDrawFit(CanvasDrawingSession ds, CanvasBitmap img, float x, float y, float w, float h)
    {
        var b = img.Size;
        double ra = b.Width / b.Height, rb = w / h;
        if (Math.Abs(ra / rb - 1) < 0.03) { HdDrawCover(ds, img, x, y, w, h); return; }
        double k = Math.Min(w / b.Width, h / b.Height), dw = b.Width * k, dh = b.Height * k;
        ds.DrawImage(img, new Windows.Foundation.Rect(x + (w - dw) / 2, y + (h - dh) / 2, dw, dh), new Windows.Foundation.Rect(0, 0, b.Width, b.Height));
    }

    // ---------------- 输入 ----------------

    private void HdOpenStore(HdState hd, int zone, int k)
    {
        if (HdRowOf(hd, zone) is not { } r) { Cue(Sfx.Bump); return; }
        string? url = r.Kind == "event" ? r.Event?.Url : k < r.Items.Count ? r.Items[k].Url : null;
        if (url == null) { Cue(Sfx.Bump); return; }
        Cue(Sfx.Launch);
        HdShell(url);
    }

    /// <summary>速览卡片锁着（二次确认）时点到别处：先解锁。</summary>
    private void HdUnlock(HdState hd)
    {
        if (!hd.Lock) return;
        int i = hd.Idx[2];
        hd.Lock = false;
        hd.Top[i] = 0;
        HdPaintQv(hd, i);
    }
}
