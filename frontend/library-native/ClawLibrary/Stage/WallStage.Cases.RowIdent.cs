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
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using Windows.UI;
using Colors = Microsoft.UI.Colors;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    // 片名台：左对齐第一张卡，底边在焦点卡放大后的上沿上面
    private static readonly float RiX = 38;
    private const float RiW = 760, RiH = 300, RiBottom = RwY - RwH * (RwFocus - 1) / 2 - 34;
    private const float RiY = RiBottom - RiH;
    private const float RiPad = 80;
    private const float RwUnfocused = 0.94f, RwUnfocusedDim = 0.2f;

    // 光台：焦点卡底边往下、比卡宽一圈
    private const float RpW = 640, RpH = 190;

    private sealed class RiState
    {
        public SpriteVisual Ident = null!, Shade = null!, Pool = null!, Ach = null!, Top = null!, Floor = null!;
        /// <summary>成就面板里的内容（字、图标、进度），挂在 Ach 里面：换游戏时两张交叉淡换，面板本身不动。AchCur = 正在显示哪张。</summary>
        public readonly SpriteVisual[] AchBody = new SpriteVisual[2];
        public readonly CompositionDrawingSurface?[] AchBodySurf = new CompositionDrawingSurface?[2];
        public int AchCur;
        public string AchBodyKey = "";
        public CompositionDrawingSurface? IdentSurf, ShadeSurf, PoolSurf, AchSurf, TopSurf;
        public string Key = "";
        public int Seq;
        /// <summary>右侧成就小面板（设计坐标，点它进成就页）；没有成就时为 null。</summary>
        public Windows.Foundation.Rect? AchRect;
        public LibraryItem? AchItem;
        public AchievementSet? AchSet;
        public List<(Achievement A, CanvasBitmap? Icon)> AchRecent = new();
    }

    private readonly Dictionary<CsPage, RiState> _ri = new();

    /// <summary>首页（单行）搭好以后挂上片名台、暗角和光台。</summary>
    private void RiAttach(CsPage page)
    {
        if (page.Tab != 0 || page.Rw is not { } rw || _ri.ContainsKey(page)) return;
        SpriteVisual Sp() => G.Sprite(G.C.CreateSurfaceBrush(), relative: false);
        var ri = new RiState { Ident = Sp(), Shade = Sp(), Pool = Sp(), Ach = Sp(), Top = Sp() };
        _ri[page] = ri;
        // 暗角在背景层（壁纸上、面板下），片名和光台在内容层最底下（卡片下面）
        rw.Mid.Children.InsertAtBottom(ri.Shade);
        rw.Mid.Children.InsertAtBottom(ri.Top);
        RiPaintTop(ri);
        ri.Floor = RiFloor(page);
        rw.Mid.Children.InsertAtTop(ri.Floor);
        page.Content.Children.InsertAtBottom(ri.Ident);
        page.Content.Children.InsertAtBottom(ri.Pool);
        page.Content.Children.InsertAtBottom(ri.Ach);
        ri.Ach.Opacity = 0;
        for (int i = 0; i < 2; i++)
        {
            ri.AchBody[i] = Sp();
            ri.AchBody[i].Opacity = i == ri.AchCur ? 1 : 0;
            ri.Ach.Children.InsertAtTop(ri.AchBody[i]);
        }
        RiPaintShade(ri);
        RiPaintPool(ri, null);
        ri.Ident.Opacity = 0;
        RiPoolTo(page, move: false);
        RiFollow(page, delay: 0);
    }

    private void RiDispose(CsPage page)
    {
        if (!_ri.Remove(page, out var ri)) return;
        foreach (var s in new[] { ri.IdentSurf, ri.ShadeSurf, ri.PoolSurf, ri.AchSurf, ri.TopSurf, ri.AchBodySurf[0], ri.AchBodySurf[1] }) s?.Dispose();
        foreach (var r in ri.AchRecent) r.Icon?.Dispose();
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

    /// <summary>
    /// 顶边托底（12-03 jinyu：P3R 这类大白横幅上顶栏看不清）：只在屏幕最上面 260 一条，很淡的黑往下缓动淡开，
    /// 和 Apple TV / PS5 主页一样只托住有界面的那一条边，画面中间不动。
    /// </summary>
    private void RiPaintTop(RiState ri)
    {
        float w = CsW, h = 260;
        using var ds = CanvasComposition.CreateDrawingSession(RiSurf(ref ri.TopSurf, ri.Top, 0, 0, w, h));
        ds.Clear(Colors.Transparent);
        ds.Transform = Matrix3x2.CreateScale(CsRaster);
        const int N = 9;
        var st = new CanvasGradientStop[N];
        for (int i = 0; i < N; i++)
        {
            float t = i / (float)(N - 1), e = 1 - t;
            st[i] = new CanvasGradientStop { Position = t, Color = Color.FromArgb((byte)(40 * e * e * e), 0, 0, 0) };   // 顶上约 16 %，三次方缓动淡到 0
        }
        using var br = new CanvasLinearGradientBrush(ds, st) { StartPoint = new Vector2(0, 0), EndPoint = new Vector2(0, h) };
        ds.FillRectangle(0, 0, w, h, br);
    }

    /// <summary>
    /// 首页底部的渐变压暗（12-04 jinyu：横幅下面不再铺颜色，做成往下渐暗，最底下正好接上往下滑那部分的暗度，看着是一整张连着的页面）。
    /// 一张两屏高的渐变：首页这一屏从 55 % 高处开始往下渐暗，到屏幕底边是 HdFloorDim；再往下（往下滑那部分）一直是这个暗度。
    /// 它在背景层上面（rw.Mid 最上，玻璃也取得到），y 绑在首页内容层上——内容往上滑，这层渐变一起往上走。
    /// </summary>
    private SpriteVisual RiFloor(CsPage page)
    {
        var br = G.C.CreateLinearGradientBrush();
        br.MappingMode = CompositionMappingMode.Absolute;
        br.StartPoint = new Vector2(0, CsH * 0.55f);
        br.EndPoint = new Vector2(0, CsH);
        const int N = 12;
        for (int i = 0; i <= N; i++)
        {
            float t = i / (float)N, e = t * t * t * (t * (t * 6 - 15) + 10);
            br.ColorStops.Add(G.C.CreateColorGradientStop(t, Color.FromArgb((byte)(HdFloorDim * e * 255), 6, 6, 10)));
        }
        br.ExtendMode = CompositionGradientExtendMode.Clamp;
        var v = G.Sprite(br, relative: false);
        v.Size = new Vector2(CsW, CsH * 6);   // 12-05：往下接了商店几排，整页能滚到 CsH + 1700 多；渐变 Clamp，底下一直是 HdFloorDim
        var e2 = G.C.CreateExpressionAnimation("Vector3(0, c.Offset.Y, 0)");
        e2.SetReferenceParameter("c", page.Content);
        v.StartAnimation("Offset", e2);
        return v;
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

    /// <summary>取色：先大半径模糊，再缩到 3×4 取每一列的平均色；饱和 ×1.3、亮度不低于 0.55。bottom &gt; 0 时只取图的下面这一段（横幅）。</summary>
    private static Color[]? RiCoverColors(CanvasBitmap cover, double bottom = 0)
    {
        try
        {
            using var rt = new CanvasRenderTarget(cover.Device, 3, 4, 96);
            using (var ds = rt.CreateDrawingSession())
            using (var blur = new GaussianBlurEffect { Source = cover, BlurAmount = (float)(cover.Size.Width / 12), BorderMode = EffectBorderMode.Hard })
            {
                var src = cover.Bounds;
                if (bottom > 0) src = new Windows.Foundation.Rect(src.X, src.Bottom - src.Height * bottom, src.Width, src.Height * bottom);
                ds.DrawImage(blur, new Windows.Foundation.Rect(0, 0, 3, 4), src, 1, CanvasImageInterpolation.HighQualityCubic);
            }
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
        float cx = RwSlotX(s, RwScrollOf(page)) + RwW / 2, bottom = RwY + RwH + RwH * (RwFocus - 1) / 2;
        float pad = 90;
        var to = new Vector3(cx - RpW / 2 - pad, bottom - RpH * 0.35f - pad, 0);   // 光从卡片底边下面漫出来
        if (move && !Reduced) ri.Pool.StartAnimation("Offset", RwSpring(to, 900));
        else { ri.Pool.StopAnimation("Offset"); ri.Pool.Offset = to; }
        bool show = page.Items.Count > 0 && RwCardFocus(page);
        ri.Pool.StartAnimation("Opacity", CsS(show ? 0.95f : 0, 220, CsQuart));
        // 12-03 jinyu：焦点移到左上 / 搜索那排按钮时成就面板也留着（光台跟着焦点卡，没有焦点卡就收起）
        if (ri.AchRect != null) ri.Ach.StartAnimation("Opacity", CsS(page.Items.Count > 0 ? 1 : 0, 220, CsQuart));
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
        if (g != null && AchSrc(g) is var (sp, sid) && Achievements.Available(sp, sid))
            try { ach = await Achievements.SummaryAsync(sp, sid); } catch { }
        if (ri.Seq != seq) return;
        string key = g == null ? "" : $"{g.Id}|{g.Title}|{g.LastPlayedDays}|{g.PlaytimeH}|{ach?.Unlocked}/{ach?.Total}";
        if (key == ri.Key) return;
        CanvasBitmap? logo = null;
        Color[]? colors = null;
        var recent = new List<(Achievement A, CanvasBitmap? Icon)>();
        if (ach is { Total: > 0 })
            foreach (var a in ach.List.Where(a => a.Unlocked).OrderByDescending(a => a.UnlockTime).Take(RiAchRows))
            {
                CanvasBitmap? icon = null;
                if (a.Icon is { } url)
                    try { if (await AgFetchThumb(url) is { } file) icon = await CanvasBitmap.LoadAsync(G.Device, file); }
                    catch (Exception ex) { Log.Warn($"ach icon {g!.Id}: {ex.Message}"); }
                recent.Add((a, icon));
            }
        void FreeIcons() { foreach (var r in recent) r.Icon?.Dispose(); }
        if (g != null)
        {
            var files = LaunchArtFiles(g);
            if (files.Logo is { } path)
            {
                try { logo = await CanvasBitmap.LoadAsync(G.Device, path); }
                catch (Exception ex) { Log.Warn($"ident logo {g.Id}: {ex.Message}"); }
            }
            // 12-03 jinyu：光台取横幅背景的颜色（横幅下部，和底部色场同一段），整体更和谐；没有横幅才退回封面
            var heroAnim = Reduced ? null : AnimatedCovers.HeroCached(g.Platform, g.Id);
            if (((heroAnim != null ? AnimatedCovers.PosterCached(heroAnim) : null) ?? RwHeroArt(g)) is { } hero)
            {
                try { using var hb = await CanvasBitmap.LoadAsync(G.Device, hero); colors = RiCoverColors(hb, bottom: 0.4); }
                catch (Exception ex) { Log.Warn($"ident hero colors {g.Id}: {ex.Message}"); }
            }
            string? cover = files.Portrait ?? (g.Art is { } k && k.Has('p') ? k.File('p') : null);
            if (colors == null && cover != null)
            {
                try { using var cb = await CanvasBitmap.LoadAsync(G.Device, cover); colors = RiCoverColors(cb); }
                catch (Exception ex) { Log.Warn($"ident cover {g.Id}: {ex.Message}"); }
            }
        }
        if (ri.Seq != seq || page.Rw is not { Disposed: false }) { logo?.Dispose(); FreeIcons(); return; }
        ri.Key = key;
        // 片名先淡出、换内容、再从下面 12 浮上来淡入；成就面板一直在，只有里面的内容交叉淡换（12-22 jinyu：切游戏时面板不要消失又出现）
        bool had = ri.Ident.Opacity > 0.01f;
        double outMs = had && !Reduced ? 120 : 0;
        if (outMs > 0) ri.Ident.StartAnimation("Opacity", CsS(0, outMs, CsQuart));
        After(outMs, () =>
        {
            if (ri.Seq != seq) { logo?.Dispose(); FreeIcons(); return; }
            RiPaintIdent(ri, g, logo);
            logo?.Dispose();
            foreach (var r in ri.AchRecent) r.Icon?.Dispose();
            // 12-03 jinyu：每款游戏都有成就面板、大小一样；没有成就的显示「无成就」
            bool hasAch = g != null && ach is { Total: > 0 };
            ri.AchSet = hasAch ? ach : null;
            ri.AchItem = g;
            ri.AchRecent = recent;
            bool achUp = g != null && ri.AchRect != null;   // 面板已经在屏幕上：只换内容
            bool painted = false;
            try
            {
                if (achUp) painted = RiPaintAchBody(page, ri, swap: true);
                else
                {
                    // 第一次出来：先把不透明度落成 0 再画，玻璃底图直接用新背景（见 GlassSync）
                    ri.Ach.StopAnimation("Offset");
                    if (!Reduced) { ri.Ach.StopAnimation("Opacity"); ri.Ach.Opacity = 0; }
                    painted = RiPaintAch(page, ri);
                }
            }
            catch (Exception ex) { Log.Warn($"ach panel: {ex.Message}"); }
            // 光台换成这款封面的颜色：先压暗再亮回来，颜色不会硬切
            if (RwCardFocus(page) && !Reduced)
            {
                ri.Pool.Opacity = 0.25f;
                RiPaintPool(ri, colors);
                ri.Pool.StartAnimation("Opacity", CsS(0.95f, 420, CsQuart));
            }
            else RiPaintPool(ri, colors);
            if (g == null) { ri.Ach.StopAnimation("Opacity"); ri.Ach.Opacity = 0; ri.AchRect = null; return; }   // 一款游戏都没有
            var at = new Vector3(RiX - RiPad, RiY - RiPad, 0);
            var achAt = ri.Ach.Offset;
            bool achShow = painted;
            if (Reduced) { ri.Ident.Offset = at; ri.Ident.Opacity = 1; if (!achUp) { ri.Ach.Offset = achAt; ri.Ach.Opacity = achShow ? 1 : 0; } return; }
            ri.Ident.Offset = at + new Vector3(0, 12, 0);
            ri.Ident.StartAnimation("Offset", CsV3(at, 380, CsQuart));
            ri.Ident.StartAnimation("Opacity", CsS(1, 260, CsQuart));
            if (achUp) return;
            ri.Ach.StopAnimation("Opacity");
            ri.Ach.Opacity = 0;
            if (achShow)
            {
                ri.Ach.Offset = achAt + new Vector3(0, 12, 0);
                ri.Ach.StartAnimation("Offset", CsV3(achAt, 380, CsQuart));
                ri.Ach.StartAnimation("Opacity", CsS(1, 260, CsQuart));
            }
        });
    }

    // 成就小面板（12-02 jinyu：成就放右侧，显示最近的成就；再调对齐和大小）：
    //   和右上角状态面板同一种磨砂（RwPanel），右边缘对齐 1882、宽 386、圆角 36，底边和左边游戏标志齐平；
    //   顶上「奖杯 + 已解锁 / 总数」，下面一条通栏进度，再下面最近解锁的几个（图标、名字、日期）。留白一律 26。
    private const float RiAchR = 1882, RiAchW = 4 * 74 + 3 * 14,   // 12-05：386 → 和上面四颗圆钮（下载 / 随机 / 排序 / 筛选）一样宽
        RiAchPad = 26, RiAchHead = 92, RiAchRowH = 80, RiAchIcon = 56;
    private const int RiAchRows = 3;
    private static float RiAchPanelH(int rows) => RiAchPad + RiAchHead + (rows > 0 ? 8 + rows * RiAchRowH : 0) + (rows > 0 ? 10 : RiAchPad);

    /// <summary>首页背景换了（RwPaintPanels）：成就面板的磨砂跟着重取；之前壁纸没就绪没画出来的，现在浮出来。</summary>
    private void RiRepaintAch(CsPage page)
    {
        if (!_ri.TryGetValue(page, out var ri) || ri.AchItem == null) return;
        bool was = ri.AchRect != null;
        bool ok = false;
        try { ok = RiPaintAch(page, ri); } catch (Exception ex) { Log.Warn($"ach panel: {ex.Message}"); }
        if (!ok || was || page.Tab != 0) return;
        if (Reduced) { ri.Ach.Opacity = 1; return; }
        ri.Ach.StartAnimation("Opacity", CsS(1, 260, CsQuart));
    }

    private bool RiPaintAch(CsPage page, RiState ri)
    {
        ri.AchRect = null;
        if (ri.AchItem == null || page.Rw is not { Disposed: false, Sharp: not null, Soft: not null } rw) return false;
        LgOn = RwGlass;
        RwPanel(rw, ref ri.AchSurf, ri.Ach, RiAchP, rw.Raster > 0 ? rw.Raster : CsRaster, null);
        RiPaintAchBody(page, ri, swap: false);
        ri.AchRect = new Windows.Foundation.Rect(RiAchP.X, RiAchP.Y, RiAchP.W, RiAchP.H);
        return true;
    }

    /// <summary>成就面板的位置：大小固定成三行的高度，换游戏时面板不跳。</summary>
    private static readonly (float X, float Y, float W, float H, float R, int Kind) RiAchP =
        (RiAchR - RiAchW, RiBottom - RiAchPanelH(RiAchRows), RiAchW, RiAchPanelH(RiAchRows), 36f, 0);

    /// <summary>
    /// 只画成就面板里面的内容。swap = 换了游戏：画到另一张上，和旧的交叉淡换；否则（背景换了、第一次出来）在原来那张上重画。
    /// </summary>
    private bool RiPaintAchBody(CsPage page, RiState ri, bool swap)
    {
        if (ri.AchItem is not { } item || page.Rw is not { Disposed: false, Sharp: not null, Soft: not null } rw) return false;
        var ach = ri.AchSet is { Total: > 0 } a0 ? a0 : null;
        var recent = ach == null ? new List<(Achievement A, CanvasBitmap? Icon)>() : ri.AchRecent;
        var (x, y, w, h, _, _) = RiAchP;
        float R = rw.Raster > 0 ? rw.Raster : CsRaster;
        LgOn = RwGlass;
        var (ink, _) = CgPillInk(rw, x, y, w, h, R);
        var sub = Color.FromArgb(150, ink.R, ink.G, ink.B);
        // 两款都没有成就（都是「无成就」）时内容一样，不用淡换
        string bodyKey = ach == null ? "none" : $"{item.Id}|{ach.Unlocked}/{ach.Total}";
        bool fade = swap && !Reduced && bodyKey != ri.AchBodyKey;
        ri.AchBodyKey = bodyKey;
        int cur = fade ? 1 - ri.AchCur : ri.AchCur;
        var (px0, py0, pw, ph) = RwPanelPx(rw, RiAchP, R);
        ref var surf = ref ri.AchBodySurf[cur];
        if (surf == null || (int)surf.Size.Width != pw || (int)surf.Size.Height != ph) { surf?.Dispose(); surf = G.Surface(pw, ph); }
        using (var ds0 = CanvasComposition.CreateDrawingSession(surf))
        {
            ds0.Clear(Colors.Transparent);
            RwPanelContent(ds0, px0, py0, pw, ph, R, RwGlass ? LgBright(rw, x, y, w, h, R) : 0, Draw);
        }
        var body = ri.AchBody[cur];
        ((CompositionSurfaceBrush)body.Brush).Surface = surf;
        body.Size = new Vector2(pw / R, ph / R);
        if (fade)
        {
            var old = ri.AchBody[ri.AchCur];
            ri.AchCur = cur;
            body.StopAnimation("Opacity");
            body.Opacity = 0;
            body.StartAnimation("Opacity", CsS(1, 220, CsQuart));
            old.StartAnimation("Opacity", CsS(0, 220, CsQuart));
        }
        return true;

        void Draw(CanvasDrawingSession ds)
        {
            var dev = ds.Device;
            float l = x + RiAchPad, r = x + w - RiAchPad;
            if (ach == null)
            {
                // 没有成就：奖杯 + 「无成就」居中
                float cy = y + h / 2;
                using (var cup = AcTrophy(dev, x + w / 2, cy - 30, 1.3f)) ds.FillGeometry(cup, sub);
                using var fe = new CanvasTextFormat { FontFamily = RwCjk, FontSize = 28, HorizontalAlignment = CanvasHorizontalAlignment.Center, VerticalAlignment = CanvasVerticalAlignment.Center, WordWrapping = CanvasWordWrapping.NoWrap };
                ds.DrawText("无成就", new Windows.Foundation.Rect(x, cy + 22, w, 44), sub, fe);
                return;
            }
            // 顶行：奖杯 + 「10」大字 +「/ 56」小字，同一条基线
            float hy = y + RiAchPad + 26;
            using (var cup = AcTrophy(dev, l + 17, hy, 0.86f)) ds.FillGeometry(cup, ink);
            using var fBig = new CanvasTextFormat { FontFamily = RwPoppins, FontSize = 38, FontWeight = new Windows.UI.Text.FontWeight(600), WordWrapping = CanvasWordWrapping.NoWrap };
            using var fSmall = new CanvasTextFormat { FontFamily = RwPoppins, FontSize = 26, WordWrapping = CanvasWordWrapping.NoWrap };
            using var tBig = new CanvasTextLayout(dev, ach.Unlocked.ToString(), fBig, 300, 60);
            using var tSmall = new CanvasTextLayout(dev, $"/ {ach.Total}", fSmall, 300, 60);
            // 按墨迹框对齐（LineMetrics 在 AOT 下取不了，12-02 0.1.390 因此整段片名台画不出来）：大字墨迹居中在 hy，小字墨迹底边和大字齐平
            var bBig = tBig.DrawBounds; var bSmall = tSmall.DrawBounds;
            float tx = l + 34 + 16, ty = hy - (float)(bBig.Y + bBig.Height / 2);
            float inkBottom = ty + (float)(bBig.Y + bBig.Height);
            ds.DrawTextLayout(tBig, tx, ty, ink);
            ds.DrawTextLayout(tSmall, tx + (float)(bBig.X + bBig.Width) + 10, inkBottom - (float)(bSmall.Y + bSmall.Height), sub);
            // 通栏进度
            float by = y + RiAchPad + 68;
            ds.FillRoundedRectangle(l, by, r - l, 8, 4, 4, Color.FromArgb(46, ink.R, ink.G, ink.B));
            float frac = Math.Clamp(ach.Unlocked / (float)ach.Total, 0, 1);
            if (frac > 0)
            {
                using var br = new CanvasLinearGradientBrush(dev, RwC1, RwC2) { StartPoint = new Vector2(l, 0), EndPoint = new Vector2(r, 0) };
                ds.FillRoundedRectangle(l, by, MathF.Max(8, (r - l) * frac), 8, 4, 4, br);
            }
            // 一个都没解锁：下面留白处写「尚未解锁」（面板大小不变）
            if (recent.Count == 0)
            {
                using var fz = new CanvasTextFormat { FontFamily = RwCjk, FontSize = 25, HorizontalAlignment = CanvasHorizontalAlignment.Center, VerticalAlignment = CanvasVerticalAlignment.Center, WordWrapping = CanvasWordWrapping.NoWrap };
                float top = y + RiAchPad + RiAchHead;
                ds.DrawText("尚未解锁", new Windows.Foundation.Rect(x, top, w, y + h - top - RiAchPad / 2), sub, fz);
            }
            // 最近解锁
            float ry = y + RiAchPad + RiAchHead + 8;
            foreach (var (a, bmp) in recent)
            {
                float iy = ry + (RiAchRowH - RiAchIcon) / 2;
                using (var rr = CanvasGeometry.CreateRoundedRectangle(dev, l, iy, RiAchIcon, RiAchIcon, 14, 14))
                {
                    if (bmp != null)
                        using (ds.CreateLayer(1f, rr))
                            ds.DrawImage(bmp, new Windows.Foundation.Rect(l, iy, RiAchIcon, RiAchIcon), bmp.Bounds, 1, CanvasImageInterpolation.HighQualityCubic);
                    else ds.FillGeometry(rr, Color.FromArgb(40, ink.R, ink.G, ink.B));
                }
                float nx = l + RiAchIcon + 18, nw = r - nx;
                using var fn = new CanvasTextFormat { FontFamily = RmFont(a.Name), FontSize = 25, FontWeight = RsWt(a.Name), WordWrapping = CanvasWordWrapping.NoWrap, TrimmingGranularity = CanvasTextTrimmingGranularity.Character, TrimmingSign = CanvasTrimmingSign.Ellipsis, VerticalAlignment = CanvasVerticalAlignment.Center };
                string date = a.UnlockTime > 0 ? DateTimeOffset.FromUnixTimeSeconds(a.UnlockTime).ToLocalTime().ToString("yyyy-MM-dd") : "";
                if (date.Length == 0) ds.DrawText(a.Name, new Windows.Foundation.Rect(nx, iy, nw, RiAchIcon), ink, fn);
                else
                {
                    ds.DrawText(a.Name, new Windows.Foundation.Rect(nx, iy - 2, nw, 32), ink, fn);
                    using var fd = new CanvasTextFormat { FontFamily = RwPoppins, FontSize = 20, WordWrapping = CanvasWordWrapping.NoWrap, VerticalAlignment = CanvasVerticalAlignment.Center };
                    ds.DrawText(date, new Windows.Foundation.Rect(nx, iy + 30, nw, 26), sub, fd);
                }
                ry += RiAchRowH;
            }
        }
    }

    /// <summary>点到首页的成就面板：打开这款游戏的成就页。</summary>
    private bool RiAchClick(CsPage page, float x, float y)
    {
        if (!_ri.TryGetValue(page, out var ri) || ri.AchRect is not { } r) return false;
        if (x < r.X - 10 || x > r.X + r.Width + 10 || y < r.Y - 10 || y > r.Y + r.Height + 10) return false;
        return RiAchOpen(page);
    }

    /// <summary>打开焦点游戏的成就页（没有成就数据就不开）。触屏点面板、手柄焦点在面板上按 A 都走这里。</summary>
    private bool RiAchOpen(CsPage page)
    {
        if (!_ri.TryGetValue(page, out var ri) || ri.AchItem is not { } g || ri.AchSet == null || ri.Ach.Opacity < 0.5f) return false;
        Cue(Sfx.ModalShow);
        RsOpen(g, page, AcPage(g));
        return true;
    }

    /// <summary>
    /// 片名台：标志底边贴在焦点卡放大后上沿往上 34 处，左对齐第一张卡。
    /// 标志大小（12-03）：裁掉透明边后统一宽 520，太高的按最高 230 收住（之前 11-30 按面积统一，宽度参差）。
    /// </summary>
    private const float RiLogoW = 520, RiLogoMaxH = 230;

    /// <summary>标志图里真正有墨迹（alpha &gt; 8）的范围，像素坐标。</summary>
    private static Windows.Foundation.Rect RiLogoInk(CanvasBitmap logo)
    {
        try
        {
            int w = (int)logo.SizeInPixels.Width, h = (int)logo.SizeInPixels.Height;
            var px = logo.GetPixelBytes();
            int x0 = w, y0 = h, x1 = -1, y1 = -1;
            for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
                if (px[(j * w + i) * 4 + 3] > 8) { if (i < x0) x0 = i; if (i > x1) x1 = i; if (j < y0) y0 = j; if (j > y1) y1 = j; }
            if (x1 < x0 || y1 < y0) return logo.Bounds;
            // 像素 → DIP（Bounds 用的单位）
            double sx = logo.Size.Width / w, sy = logo.Size.Height / h;
            return new Windows.Foundation.Rect(x0 * sx, y0 * sy, (x1 - x0 + 1) * sx, (y1 - y0 + 1) * sy);
        }
        catch { return logo.Bounds; }
    }

    private void RiPaintIdent(RiState ri, LibraryItem? g, CanvasBitmap? logo)
    {
        // 画布四周多留 RiPad：标志后面的暗晕不会被画布边切出直边
        using var ds = CanvasComposition.CreateDrawingSession(RiSurf(ref ri.IdentSurf, ri.Ident, RiX - RiPad, RiY - RiPad, RiW + 2 * RiPad, RiH + 2 * RiPad));
        ds.Clear(Colors.Transparent);
        if (g == null) return;
        ds.Transform = Matrix3x2.CreateTranslation(RiPad, RiPad) * Matrix3x2.CreateScale(CsRaster);
        float bottom = RiH;
        using var art = new CanvasCommandList(ds);
        using (var s = art.CreateDrawingSession())
        {
            s.Transform = ds.Transform;
            if (logo != null)
            {
                // 12-03 jinyu：所有标志统一宽度。先裁掉四周透明边（各家标志留白不一样），再缩到同一宽度；
                // 特别高的（方形 / 竖排）宽度照样会让它太高，就按最高 RiLogoMaxH 收住，这类会窄一些。
                var src = RiLogoInk(logo);
                double w0 = src.Width, h0 = src.Height;
                double k = RiLogoW / w0;
                k = Math.Min(k, RiLogoMaxH / h0);
                float lw = (float)(w0 * k), lh = (float)(h0 * k);
                s.DrawImage(logo, new Windows.Foundation.Rect(0, bottom - lh, lw, lh), src, 1, CanvasImageInterpolation.HighQualityCubic);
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
        // 12-03：亮横幅上白色标志看不清——先垫一圈很宽很淡的暗晕，再叠原来那层贴身投影
        using (var halo = new ShadowEffect { Source = art, BlurAmount = 34 * CsRaster, ShadowColor = Color.FromArgb(80, 0, 0, 0) })
        {
            var t = ds.Transform; ds.Transform = Matrix3x2.Identity;
            ds.DrawImage(halo);
            ds.Transform = t;
        }
        using (var shadow = new ShadowEffect { Source = art, BlurAmount = 10 * CsRaster, ShadowColor = Color.FromArgb(150, 0, 0, 0) })
        {
            var t = ds.Transform; ds.Transform = Matrix3x2.CreateTranslation(0, 3 * CsRaster);   // 只往下错 3（art 里已经带了 RiPad 平移）
            ds.DrawImage(shadow);
            ds.Transform = t;
        }
        { var t = ds.Transform; ds.Transform = Matrix3x2.Identity; ds.DrawImage(art); ds.Transform = t; }
    }
}
