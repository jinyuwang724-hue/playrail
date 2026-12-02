// 单行首页迭代（11-30 jinyu：之前照 Cocoon 抄得太像，这次九成按我的审美改）：
//   ① 片名台：焦点游戏的标志（Steam 库标志 / 自己加的 _logo）落在横幅左下、卡片上方；没有标志就用大字游戏名。
//      下面一行只写有用的：上次玩是什么时候、一共玩了多久。焦点停 0.2 秒才换，换的时候淡出淡入、往上浮 12。
//      左边一片很淡的暗角托住标志，横幅再花也看得清。
//   ② 光台：焦点卡下面一摊主题色的光（两色横向渐变的椭圆，大半径模糊），跟着焦点弹簧滑过去——卡片像站在灯下。
//   ③ 景深：没选中的卡缩到 0.94、压暗一点，焦点卡 1.15 不变，前后层次更清楚。
using System.Numerics;
using ClawLibrary.Data;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using Windows.UI;
using Colors = Microsoft.UI.Colors;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    // 片名台：左对齐第一张卡，底边在焦点卡放大后的上沿上面
    private const float RiX = RwX, RiW = 760, RiH = 300, RiBottom = RwY - RwH * (RwFocus - 1) / 2 - 34;
    private const float RiY = RiBottom - RiH;
    private const float RwUnfocused = 0.94f, RwUnfocusedDim = 0.2f;

    // 光台：焦点卡底边往下、比卡宽一圈
    private const float RpW = 640, RpH = 190;

    private sealed class RiState
    {
        public SpriteVisual Ident = null!, Shade = null!, Pool = null!;
        public CompositionDrawingSurface? IdentSurf, ShadeSurf, PoolSurf;
        public string Key = "";
        public int Seq;
        /// <summary>标志下面那颗成就胶囊（设计坐标，点它进成就页）；没有成就时为 null。</summary>
        public Windows.Foundation.Rect? AchRect;
        public LibraryItem? AchItem;
    }

    private readonly Dictionary<CsPage, RiState> _ri = new();

    /// <summary>首页（单行）搭好以后挂上片名台、暗角和光台。</summary>
    private void RiAttach(CsPage page)
    {
        if (page.Tab != 0 || page.Rw is not { } rw || _ri.ContainsKey(page)) return;
        SpriteVisual Sp() => G.Sprite(G.C.CreateSurfaceBrush(), relative: false);
        var ri = new RiState { Ident = Sp(), Shade = Sp(), Pool = Sp() };
        _ri[page] = ri;
        // 暗角在背景层（壁纸上、面板下），片名和光台在内容层最底下（卡片下面）
        rw.Ui.Children.InsertAtBottom(ri.Shade);
        page.Content.Children.InsertAtBottom(ri.Ident);
        page.Content.Children.InsertAtBottom(ri.Pool);
        RiPaintShade(ri);
        RiPaintPool(ri, null);
        ri.Ident.Opacity = 0;
        RiPoolTo(page, move: false);
        RiFollow(page, delay: 0);
    }

    private void RiDispose(CsPage page)
    {
        if (!_ri.Remove(page, out var ri)) return;
        foreach (var s in new[] { ri.IdentSurf, ri.ShadeSurf, ri.PoolSurf }) s?.Dispose();
    }

    private CompositionDrawingSurface RiSurf(ref CompositionDrawingSurface? surf, SpriteVisual v, float x, float y, float w, float h)
    {
        float R = CsRaster;
        surf ??= G.Surface((int)Math.Ceiling(w * R), (int)Math.Ceiling(h * R));
        ((CompositionSurfaceBrush)v.Brush).Surface = surf;
        v.Size = new Vector2(w, h);
        v.Offset = new Vector3(x, y, 0);
        return surf;
    }

    /// <summary>左下暗角：从左下角往右上淡开，只为托住片名，几乎看不出来。</summary>
    private void RiPaintShade(RiState ri)
    {
        float w = 1500, h = 1000, y = CsH - h;   // 画布比渐变大一圈：渐变在画布边以内就淡完，不留硬边
        using var ds = CanvasComposition.CreateDrawingSession(RiSurf(ref ri.ShadeSurf, ri.Shade, 0, y, w, h));
        ds.Clear(Colors.Transparent);
        ds.Transform = Matrix3x2.CreateScale(CsRaster);
        using var br = new CanvasRadialGradientBrush(ds, new[]
        {
            new CanvasGradientStop { Position = 0, Color = Color.FromArgb(110, 0, 0, 0) },
            new CanvasGradientStop { Position = 0.5f, Color = Color.FromArgb(40, 0, 0, 0) },
            new CanvasGradientStop { Position = 1, Color = Color.FromArgb(0, 0, 0, 0) },
        }) { Center = new Vector2(80, h - 380), RadiusX = 1150, RadiusY = 560 };
        ds.FillRectangle(0, 0, w, h, br);
    }

    /// <summary>
    /// 光台：扁椭圆，大半径模糊。颜色取焦点游戏封面的三段（左 / 中 / 右的平均色，提一点饱和、压住太暗的），
    /// 横向渐变混在一起（11-30 jinyu：不用主题色，用封面颜色混合）；没有封面时退回主题两色。
    /// </summary>
    private void RiPaintPool(RiState ri, Color[]? colors)
    {
        float pad = 90;
        using var ds = CanvasComposition.CreateDrawingSession(RiSurf(ref ri.PoolSurf, ri.Pool, ri.Pool.Offset.X, ri.Pool.Offset.Y, RpW + pad * 2, RpH + pad * 2));
        ds.Clear(Colors.Transparent);
        ds.Transform = Matrix3x2.CreateScale(CsRaster);
        colors ??= new[] { RwC1, RwC2 };
        using var cl = new CanvasCommandList(ds);
        using (var s = cl.CreateDrawingSession())
        {
            s.Transform = ds.Transform;
            var stops = colors.Select((c, i) => new CanvasGradientStop { Position = colors.Length == 1 ? 0 : i / (float)(colors.Length - 1), Color = c }).ToArray();
            using var br = new CanvasLinearGradientBrush(s, stops) { StartPoint = new Vector2(pad, 0), EndPoint = new Vector2(pad + RpW, 0) };
            s.FillEllipse(pad + RpW / 2, pad + RpH / 2, RpW / 2, RpH / 2, br);
        }
        using var blur = new GaussianBlurEffect { Source = cl, BlurAmount = 46 * CsRaster, BorderMode = EffectBorderMode.Soft };
        var t = ds.Transform; ds.Transform = Matrix3x2.Identity;
        ds.DrawImage(blur);
        ds.Transform = t;
    }

    /// <summary>封面取色：先大半径模糊，再缩到 3×4 取每一列的平均色；饱和 ×1.3、亮度不低于 0.55。</summary>
    private static Color[]? RiCoverColors(CanvasBitmap cover)
    {
        try
        {
            using var rt = new CanvasRenderTarget(cover.Device, 3, 4, 96);
            using (var ds = rt.CreateDrawingSession())
            using (var blur = new GaussianBlurEffect { Source = cover, BlurAmount = (float)(cover.Size.Width / 12), BorderMode = EffectBorderMode.Hard })
                ds.DrawImage(blur, new Windows.Foundation.Rect(0, 0, 3, 4), cover.Bounds, 1, CanvasImageInterpolation.HighQualityCubic);
            var px = rt.GetPixelColors();
            var outC = new Color[3];
            for (int x = 0; x < 3; x++)
            {
                double r = 0, g = 0, b = 0;
                for (int y = 0; y < 4; y++) { var c = px[y * 3 + x]; r += c.R; g += c.G; b += c.B; }
                outC[x] = RiBoost(Color.FromArgb(255, (byte)(r / 4), (byte)(g / 4), (byte)(b / 4)));
            }
            return outC;
        }
        catch (Exception ex) { Log.Warn($"cover colors: {ex.Message}"); return null; }
    }

    private static Color RiBoost(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        double h = d == 0 ? 0 : max == r ? ((g - b) / d % 6) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        h = (h * 60 + 360) % 360;
        double s = max == 0 ? 0 : d / max, v = max;
        s = s < 0.08 ? s : Math.Clamp(s * 1.4, 0.5, 1); v = Math.Clamp(v, 0.6, 0.92);   // 浅色封面也要有颜色：饱和保底 0.5（本来就是灰的不硬染色）
        double cc = v * s, xx = cc * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - cc;
        var (r1, g1, b1) = h < 60 ? (cc, xx, 0d) : h < 120 ? (xx, cc, 0d) : h < 180 ? (0d, cc, xx) : h < 240 ? (0d, xx, cc) : h < 300 ? (xx, 0d, cc) : (cc, 0d, xx);
        return Color.FromArgb(255, (byte)((r1 + m) * 255), (byte)((g1 + m) * 255), (byte)((b1 + m) * 255));
    }

    /// <summary>光台跟着焦点卡：中心对准焦点卡底边下面一点。</summary>
    private void RiPoolTo(CsPage page, bool move)
    {
        if (!_ri.TryGetValue(page, out var ri)) return;
        int n = Math.Max(1, page.Items.Count), s = Math.Clamp(page.Sel, 0, n - 1);
        float cx = RwSlotX(s, RwScrollIndex(s, n)) + RwW / 2, bottom = RwY + RwH + RwH * (RwFocus - 1) / 2;
        float pad = 90;
        var to = new Vector3(cx - RpW / 2 - pad, bottom - RpH * 0.35f - pad, 0);   // 光从卡片底边下面漫出来
        if (move && !Reduced) ri.Pool.StartAnimation("Offset", RwSpring(to, 900));
        else { ri.Pool.StopAnimation("Offset"); ri.Pool.Offset = to; }
        bool show = page.Items.Count > 0 && (page.Rw?.PanelFocus ?? -1) < 0;
        ri.Pool.StartAnimation("Opacity", CsS(show ? 0.95f : 0, 220, CsQuart));
    }

    /// <summary>焦点换了：停一会儿还在这款上才换片名（快速翻过去的不加载）。</summary>
    private void RiFollow(CsPage page, int delay = 200)
    {
        if (!_ri.TryGetValue(page, out var ri)) return;
        int seq = ++ri.Seq, sel = page.Sel;
        After(delay, () =>
        {
            if (ri.Seq != seq || page.Sel != sel || page.Rw is not { Disposed: false }) return;
            var g = sel >= 0 && sel < page.Items.Count ? page.Items[sel] : null;
            _ = RiShow(page, ri, g, seq);
        });
    }

    private async Task RiShow(CsPage page, RiState ri, LibraryItem? g, int seq)
    {
        AchievementSet? ach = null;
        if (g != null && Achievements.Available(g.Platform, g.Id))
            try { ach = await Achievements.SummaryAsync(g.Platform, g.Id); } catch { }
        if (ri.Seq != seq) return;
        string key = g == null ? "" : $"{g.Id}|{g.Title}|{g.LastPlayedDays}|{g.PlaytimeH}|{ach?.Unlocked}/{ach?.Total}";
        if (key == ri.Key) return;
        CanvasBitmap? logo = null;
        Color[]? colors = null;
        if (g != null)
        {
            var files = LaunchArtFiles(g);
            if (files.Logo is { } path)
            {
                try { logo = await CanvasBitmap.LoadAsync(G.Device, path); }
                catch (Exception ex) { Log.Warn($"ident logo {g.Id}: {ex.Message}"); }
            }
            string? cover = files.Portrait ?? (g.Art is { } k && k.Has('p') ? k.File('p') : null);
            if (cover != null)
            {
                try { using var cb = await CanvasBitmap.LoadAsync(G.Device, cover); colors = RiCoverColors(cb); }
                catch (Exception ex) { Log.Warn($"ident cover {g.Id}: {ex.Message}"); }
            }
        }
        if (ri.Seq != seq || page.Rw is not { Disposed: false }) { logo?.Dispose(); return; }
        ri.Key = key;
        // 先淡出、换内容、再从下面 12 浮上来淡入
        bool had = ri.Ident.Opacity > 0.01f;
        double outMs = had && !Reduced ? 120 : 0;
        if (outMs > 0) ri.Ident.StartAnimation("Opacity", CsS(0, outMs, CsQuart));
        After(outMs, () =>
        {
            if (ri.Seq != seq) { logo?.Dispose(); return; }
            RiPaintIdent(ri, g, logo, ach);
            logo?.Dispose();
            // 光台换成这款封面的颜色：先压暗再亮回来，颜色不会硬切
            if ((page.Rw?.PanelFocus ?? -1) < 0 && !Reduced)
            {
                ri.Pool.Opacity = 0.25f;
                RiPaintPool(ri, colors);
                ri.Pool.StartAnimation("Opacity", CsS(0.95f, 420, CsQuart));
            }
            else RiPaintPool(ri, colors);
            if (g == null) return;
            var at = new Vector3(RiX, RiY, 0);
            if (Reduced) { ri.Ident.Offset = at; ri.Ident.Opacity = 1; return; }
            ri.Ident.Offset = at + new Vector3(0, 12, 0);
            ri.Ident.StartAnimation("Offset", CsV3(at, 380, CsQuart));
            ri.Ident.StartAnimation("Opacity", CsS(1, 260, CsQuart));
        });
    }

    private const float RiAchH = 52;

    /// <summary>成就胶囊：暗色半透明底 + 白奖杯 + 「已解锁 / 总数」+ 一条细进度（主题色）。</summary>
    private void RiPaintAch(CanvasDrawingSession ds, RiState ri, LibraryItem g, AchievementSet ach)
    {
        var dev = ds.Device;
        string text = $"{ach.Unlocked} / {ach.Total}";
        using var f = new CanvasTextFormat { FontFamily = RwPoppins, FontSize = 26, WordWrapping = CanvasWordWrapping.NoWrap };
        using var tl = new CanvasTextLayout(dev, text, f, 400, 60);
        float tw = (float)tl.LayoutBounds.Width;
        const float barW = 120;
        float w = 22 + 30 + 12 + tw + 18 + barW + 24, y = RiH - RiAchH;
        ds.FillRoundedRectangle(0, y, w, RiAchH, RiAchH / 2, RiAchH / 2, Color.FromArgb(110, 0, 0, 0));
        ds.DrawRoundedRectangle(0.75f, y + 0.75f, w - 1.5f, RiAchH - 1.5f, RiAchH / 2, RiAchH / 2, Color.FromArgb(46, 255, 255, 255), 1.5f);
        using (var cup = AcTrophy(dev, 22 + 15, y + RiAchH / 2, 0.72f)) ds.FillGeometry(cup, Colors.White);
        ds.DrawTextLayout(tl, 22 + 30 + 12, y + (RiAchH - (float)tl.LayoutBounds.Height) / 2 - (float)tl.LayoutBounds.Y, Colors.White);
        float bx = 22 + 30 + 12 + tw + 18, by = y + RiAchH / 2 - 4;
        ds.FillRoundedRectangle(bx, by, barW, 8, 4, 4, Color.FromArgb(70, 255, 255, 255));
        float frac = Math.Clamp(ach.Unlocked / (float)ach.Total, 0, 1);
        if (frac > 0)
        {
            using var br = new Microsoft.Graphics.Canvas.Brushes.CanvasLinearGradientBrush(dev, RwC1, RwC2) { StartPoint = new Vector2(bx, 0), EndPoint = new Vector2(bx + barW, 0) };
            ds.FillRoundedRectangle(bx, by, MathF.Max(8, barW * frac), 8, 4, 4, br);
        }
        ri.AchRect = new Windows.Foundation.Rect(RiX, RiY + y, w, RiAchH);
        ri.AchItem = g;
    }

    /// <summary>点到首页的成就胶囊：打开这款游戏的成就页。</summary>
    private bool RiAchClick(CsPage page, float x, float y)
    {
        if (!_ri.TryGetValue(page, out var ri) || ri.AchRect is not { } r || ri.AchItem is not { } g || ri.Ident.Opacity < 0.5f) return false;
        if (x < r.X - 10 || x > r.X + r.Width + 10 || y < r.Y - 10 || y > r.Y + r.Height + 10) return false;
        Cue(Sfx.ModalShow);
        RsOpen(g, page, AcPage(g));
        return true;
    }

    /// <summary>
    /// 片名台：标志底边贴在焦点卡放大后上沿往上 34 处，左对齐第一张卡。
    /// 标志大小按「面积」统一（11-30）：宽扁的、方的标志看起来一样分量——等效边长约 330，最宽 700、最高 240，不放大超过原图 2 倍。
    /// </summary>
    private void RiPaintIdent(RiState ri, LibraryItem? g, CanvasBitmap? logo, AchievementSet? ach = null)
    {
        using var ds = CanvasComposition.CreateDrawingSession(RiSurf(ref ri.IdentSurf, ri.Ident, RiX, RiY, RiW, RiH));
        ds.Clear(Colors.Transparent);
        ri.AchRect = null;
        ri.AchItem = null;
        if (g == null) return;
        ds.Transform = Matrix3x2.CreateScale(CsRaster);
        // 有成就：标志底下留一行放成就胶囊（12-02 jinyu：主页也显示成就，点了进成就页）
        float bottom = ach is { Total: > 0 } ? RiH - RiAchH - 16 : RiH;
        if (ach is { Total: > 0 }) RiPaintAch(ds, ri, g, ach);
        using var art = new CanvasCommandList(ds);
        using (var s = art.CreateDrawingSession())
        {
            s.Transform = ds.Transform;
            if (logo != null)
            {
                double w0 = logo.Size.Width, h0 = logo.Size.Height;
                double k = 330 / Math.Sqrt(w0 * h0);
                k = Math.Min(k, Math.Min(700 / w0, 240 / h0));
                k = Math.Min(k, 2.0);
                float lw = (float)(w0 * k), lh = (float)(h0 * k);
                s.DrawImage(logo, new Windows.Foundation.Rect(0, bottom - lh, lw, lh), logo.Bounds, 1, CanvasImageInterpolation.HighQualityCubic);
            }
            else
            {
                using var tf = new CanvasTextFormat
                {
                    FontFamily = RmFont(g.Title), FontSize = 76, FontWeight = RsWt(g.Title, 700),
                    WordWrapping = CanvasWordWrapping.Wrap, TrimmingGranularity = CanvasTextTrimmingGranularity.Character, TrimmingSign = CanvasTrimmingSign.Ellipsis,
                    VerticalAlignment = CanvasVerticalAlignment.Bottom,
                };
                s.DrawText(g.Title, new Windows.Foundation.Rect(0, bottom - 200, RiW - 40, 200), Colors.White, tf);
            }
        }
        using (var shadow = new ShadowEffect { Source = art, BlurAmount = 10 * CsRaster, ShadowColor = Color.FromArgb(150, 0, 0, 0) })
        {
            var t = ds.Transform; ds.Transform = Matrix3x2.CreateTranslation(0, 3 * CsRaster);
            ds.DrawImage(shadow);
            ds.Transform = t;
        }
        { var t = ds.Transform; ds.Transform = Matrix3x2.Identity; ds.DrawImage(art); ds.Transform = t; }
    }
}
