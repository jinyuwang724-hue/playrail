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
        RiPaintPool(ri);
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

    /// <summary>光台：主题两色横向渐变的扁椭圆，大半径模糊。</summary>
    private void RiPaintPool(RiState ri)
    {
        float pad = 90;
        using var ds = CanvasComposition.CreateDrawingSession(RiSurf(ref ri.PoolSurf, ri.Pool, 0, 0, RpW + pad * 2, RpH + pad * 2));
        ds.Clear(Colors.Transparent);
        ds.Transform = Matrix3x2.CreateScale(CsRaster);
        using var cl = new CanvasCommandList(ds);
        using (var s = cl.CreateDrawingSession())
        {
            s.Transform = ds.Transform;
            using var br = new CanvasLinearGradientBrush(s, RwC1, RwC2) { StartPoint = new Vector2(pad, 0), EndPoint = new Vector2(pad + RpW, 0) };
            s.FillEllipse(pad + RpW / 2, pad + RpH / 2, RpW / 2, RpH / 2, br);
        }
        using var blur = new GaussianBlurEffect { Source = cl, BlurAmount = 46 * CsRaster, BorderMode = EffectBorderMode.Soft };
        var t = ds.Transform; ds.Transform = Matrix3x2.Identity;
        ds.DrawImage(blur);
        ds.Transform = t;
        ri.Pool.Opacity = 0.8f;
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
        bool show = (page.Rw?.PanelFocus ?? -1) < 0;
        ri.Pool.StartAnimation("Opacity", CsS(show ? 0.8f : 0, 220, CsQuart));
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
        string key = g == null ? "" : $"{g.Id}|{g.Title}|{g.LastPlayedDays}|{g.PlaytimeH}";
        if (key == ri.Key) return;
        CanvasBitmap? logo = null;
        if (g != null && LaunchArtFiles(g).Logo is { } path)
        {
            try { logo = await CanvasBitmap.LoadAsync(G.Device, path); }
            catch (Exception ex) { Log.Warn($"ident logo {g.Id}: {ex.Message}"); }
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
            RiPaintIdent(ri, g, logo);
            logo?.Dispose();
            if (g == null) return;
            var at = new Vector3(RiX, RiY, 0);
            if (Reduced) { ri.Ident.Offset = at; ri.Ident.Opacity = 1; return; }
            ri.Ident.Offset = at + new Vector3(0, 12, 0);
            ri.Ident.StartAnimation("Offset", CsV3(at, 380, CsQuart));
            ri.Ident.StartAnimation("Opacity", CsS(1, 260, CsQuart));
        });
    }

    private void RiPaintIdent(RiState ri, LibraryItem? g, CanvasBitmap? logo)
    {
        using var ds = CanvasComposition.CreateDrawingSession(RiSurf(ref ri.IdentSurf, ri.Ident, RiX, RiY, RiW, RiH));
        ds.Clear(Colors.Transparent);
        if (g == null) return;
        ds.Transform = Matrix3x2.CreateScale(CsRaster);
        string meta = RiMeta(g);
        float metaH = meta.Length > 0 ? 50 : 0;
        float boxH = RiH - metaH - 14, boxW = RiW - 40;
        // 标志 / 片名，底边对齐在说明行上面
        using var art = new CanvasCommandList(ds);
        float artBottom = boxH;
        using (var s = art.CreateDrawingSession())
        {
            s.Transform = ds.Transform;
            if (logo != null)
            {
                double k = Math.Min(boxW / logo.Size.Width, (boxH * 0.8) / logo.Size.Height);
                k = Math.Min(k, 2.0);
                float lw = (float)(logo.Size.Width * k), lh = (float)(logo.Size.Height * k);
                s.DrawImage(logo, new Windows.Foundation.Rect(0, artBottom - lh, lw, lh), logo.Bounds, 1, CanvasImageInterpolation.HighQualityCubic);
            }
            else
            {
                using var tf = new CanvasTextFormat
                {
                    FontFamily = RmFont(g.Title), FontSize = 72, FontWeight = RsWt(g.Title, 700),
                    WordWrapping = CanvasWordWrapping.Wrap, TrimmingGranularity = CanvasTextTrimmingGranularity.Character, TrimmingSign = CanvasTrimmingSign.Ellipsis,
                    VerticalAlignment = CanvasVerticalAlignment.Bottom, LineSpacing = 80, LineSpacingBaseline = 64,
                };
                s.DrawText(g.Title, new Windows.Foundation.Rect(0, artBottom - 170, boxW, 170), Colors.White, tf);
            }
        }
        // 投影：同一张图的黑色模糊版垫在下面，任何横幅上都读得清
        using (var shadow = new ShadowEffect { Source = art, BlurAmount = 10 * CsRaster, ShadowColor = Color.FromArgb(150, 0, 0, 0) })
        {
            var t = ds.Transform; ds.Transform = Matrix3x2.CreateTranslation(0, 3 * CsRaster);
            ds.DrawImage(shadow);
            ds.Transform = t;
        }
        { var t = ds.Transform; ds.Transform = Matrix3x2.Identity; ds.DrawImage(art); ds.Transform = t; }
        if (meta.Length > 0)
        {
            using var mf = new CanvasTextFormat { FontFamily = RmFont(meta), FontSize = 30, FontWeight = RsWt(meta, 500), WordWrapping = CanvasWordWrapping.NoWrap };
            using var cl = new CanvasCommandList(ds);
            using (var s = cl.CreateDrawingSession()) { s.Transform = ds.Transform; s.DrawText(meta, new Windows.Foundation.Rect(2, boxH + 14, RiW, metaH), Color.FromArgb(235, 255, 255, 255), mf); }
            using (var sh = new ShadowEffect { Source = cl, BlurAmount = 6 * CsRaster, ShadowColor = Color.FromArgb(170, 0, 0, 0) })
            {
                var t = ds.Transform; ds.Transform = Matrix3x2.CreateTranslation(0, 2 * CsRaster); ds.DrawImage(sh); ds.Transform = t;
            }
            { var t = ds.Transform; ds.Transform = Matrix3x2.Identity; ds.DrawImage(cl); ds.Transform = t; }
        }
    }

    /// <summary>说明行：只写有信息量的——什么时候玩过、一共多久；正在玩写「正在游玩」。</summary>
    private string RiMeta(LibraryItem g)
    {
        var parts = new List<string>();
        if (RunningGame(g.Id) != null) parts.Add("正在游玩");
        else if (g.LastPlayedDays is int d) parts.Add(d == 0 ? "今天玩过" : d == 1 ? "昨天玩过" : d < 30 ? $"{d} 天前玩过" : d < 365 ? $"{d / 30} 个月前玩过" : "很久没玩了");
        if (g.PlaytimeH is double h && h > 0) parts.Add(h < 1 ? $"共 {Math.Max(1, (int)Math.Round(h * 60))} 分钟" : $"共 {h:0.#} 小时");
        if (!g.Installed) parts.Add("未安装");
        return string.Join("  ·  ", parts);
    }
}
