// 12-05 jinyu：液态玻璃只给浮在内容上的控件和导航用，内容容器（二级页、游戏菜单）还是实心底；
// 容器里的控件换成「玻璃家族」的样子。底下是实心面板，真折射看不出差别，所以不跑实时玻璃，只画玻璃按钮的外观：
// 通透一点的底（上浅下深一点）、上亮下淡的细高光边、顶上一抹反光、轻投影。带颜色的（保存）是同样的高光叠在主题色上。
// 只在「面板：液态玻璃」时用；选磨砂时还是原来的样子。
using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.UI.Composition;
using Windows.UI;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    /// <summary>玻璃家族按钮（胶囊 / 圆角块）。tint = null 是无色玻璃；给两种颜色就是带颜色的玻璃（上 → 下渐变）。</summary>
    // ---------------- 12-09：圆形返回钮（jinyu 选的 demo D：claude.ai/artifact/3CKUW3i81USAn9vDPqD5iy） ----------------
    // 照苹果 Regular 液态玻璃：只放一个 ‹（chevron.backward），没有 B 提示、没有描边；
    // 实色底上：亮色 = 白玻璃 + 极淡投影，暗色 = 比底亮一点的深色玻璃 + 淡投影；一根 45° 光的细镜面高光（左上、右下亮，左下、右上留空）。
    private const float ApBackD = 74;

    /// <summary>圆形返回钮：左上角 (x, y)，直径 74。chevronOnly = 底下已经垫了真玻璃，只画箭头。</summary>
    private void ApBackButton(CanvasDrawingSession ds, float x, float y, bool chevronOnly = false)
    {
        float d = ApBackD, r = d / 2, cx = x + r, cy = y + r;
        bool dark = CocoonPalette.Dark;
        if (!chevronOnly)
        {
            RsSoftShadow(ds, x, y + 4, d, d, r, 8, dark ? 0.16f : 0.05f);
            ds.FillCircle(cx, cy, r, dark ? Color.FromArgb(255, 0x2B, 0x2B, 0x2E) : Color.FromArgb(255, 0xF9, 0xF9, 0xFB));
            // 镜面高光：亮度 = |边的朝向 · 45° 光|²，× 0.55，1 px，叠在边里面
            const int N = 96;
            for (int i = 0; i < N; i++)
            {
                float a0 = i * MathF.Tau / N, a1 = (i + 1) * MathF.Tau / N, am = (a0 + a1) / 2;
                float dd = (MathF.Cos(am) + MathF.Sin(am)) * 0.70710677f, it = dd * dd * (dark ? 0.55f : 0.9f);
                if (it < 0.01f) continue;
                using var pb = new CanvasPathBuilder(ds.Device);
                float rr = r - 0.5f;
                pb.BeginFigure(cx + rr * MathF.Cos(a0), cy + rr * MathF.Sin(a0));
                pb.AddArc(new Vector2(cx + rr * MathF.Cos(a1 + 0.012f), cy + rr * MathF.Sin(a1 + 0.012f)), rr, rr, 0, CanvasSweepDirection.Clockwise, CanvasArcSize.Small);
                pb.EndFigure(CanvasFigureLoop.Open);
                using var g = CanvasGeometry.CreatePath(pb);
                ds.DrawGeometry(g, Color.FromArgb((byte)(255 * MathF.Min(1, it)), 255, 255, 255), 1f);
            }
        }
        // chevron.backward：高 = 直径 × 0.40，宽 = 高 × 0.52，线宽 5.4，往左挪一点做视觉居中
        float hh = d * 0.40f, ww = hh * 0.52f, ox = d * 0.035f;
        using (var pb = new CanvasPathBuilder(ds.Device))
        {
            pb.BeginFigure(cx + ww / 2 - ox, cy - hh / 2); pb.AddLine(cx - ww / 2 - ox, cy); pb.AddLine(cx + ww / 2 - ox, cy + hh / 2);
            pb.EndFigure(CanvasFigureLoop.Open);
            using var chev = CanvasGeometry.CreatePath(pb);
            ds.DrawGeometry(chev, RmInk, 5.4f, RwRoundStroke);
        }
    }

    // ---------------- 12-11：首页那套玻璃的控件（jinyu：「主页怎么弄你就怎么弄」）----------------
    // 实色底上看不到折射，玻璃控件 = 平的底色 + 一根 45° 细高光（照 LiquidGlass.cs：0.5dp、白 50 %、强度 |法线 · 45°|²），没有投影、没有边缘光晕。
    private static void ApGlassRim(CanvasDrawingSession ds, float x, float y, float w, float h, float r, float alpha = 0.5f)
    {
        r = MathF.Min(r, MathF.Min(w, h) / 2);
        float cx = x + w / 2, cy = y + h / 2, hx = w / 2 - r, hy = h / 2 - r, inset = 0.6f;
        // 沿周长走：四段直边 + 四个圆角，每小段按自己的法线算亮度
        var segs = new List<(Vector2 A, Vector2 B, Vector2 N)>();
        void Arc(float ox, float oy, float a0, float a1)
        {
            int n = Math.Max(4, (int)(r * MathF.Abs(a1 - a0) / 3));
            for (int i = 0; i < n; i++)
            {
                float t0 = a0 + (a1 - a0) * i / n, t1 = a0 + (a1 - a0) * (i + 1) / n, tm = (t0 + t1) / 2;
                segs.Add((new(ox + (r - inset) * MathF.Cos(t0), oy + (r - inset) * MathF.Sin(t0)), new(ox + (r - inset) * MathF.Cos(t1), oy + (r - inset) * MathF.Sin(t1)), new(MathF.Cos(tm), MathF.Sin(tm))));
            }
        }
        void Line(Vector2 a, Vector2 b, Vector2 nrm) { int n = Math.Max(1, (int)(Vector2.Distance(a, b) / 6)); for (int i = 0; i < n; i++) segs.Add((Vector2.Lerp(a, b, (float)i / n), Vector2.Lerp(a, b, (float)(i + 1) / n), nrm)); }
        float L = x + inset, T = y + inset, Rr = x + w - inset, B = y + h - inset;
        Arc(cx + hx, cy - hy, -MathF.PI / 2, 0); if (hy > 0) Line(new(Rr, cy - hy), new(Rr, cy + hy), new(1, 0));
        Arc(cx + hx, cy + hy, 0, MathF.PI / 2); if (hx > 0) Line(new(cx + hx, B), new(cx - hx, B), new(0, 1));
        Arc(cx - hx, cy + hy, MathF.PI / 2, MathF.PI); if (hy > 0) Line(new(L, cy + hy), new(L, cy - hy), new(-1, 0));
        Arc(cx - hx, cy - hy, MathF.PI, MathF.PI * 1.5f); if (hx > 0) Line(new(cx - hx, T), new(cx + hx, T), new(0, -1));
        foreach (var (a, b, nrm) in segs)
        {
            float d = (nrm.X + nrm.Y) * 0.70710677f, it = d * d * alpha;
            if (it < 0.01f) continue;
            ds.DrawLine(a, b, Color.FromArgb((byte)(255 * MathF.Min(1, it)), 255, 255, 255), 1.1f);
        }
    }
    /// <summary>右侧栏的玻璃底色：开关关着 = 卡片色，下拉胶囊 = 比卡片亮 / 暗一档。</summary>
    // 12-11 右上面板整块是首页那种玻璃时（CocoonPalette.ForcedDark）：里面的控件是透明玻璃 = 白 14 % + 细高光
    private static Color ApTileOff => CocoonPalette.ForcedDark ? Color.FromArgb(36, 255, 255, 255) : CocoonPalette.Dark ? Color.FromArgb(255, 0x2C, 0x2C, 0x2E) : Color.FromArgb(255, 0xFF, 0xFF, 0xFF);
    private static Color ApPickFill => CocoonPalette.ForcedDark ? Color.FromArgb(36, 255, 255, 255) : CocoonPalette.Dark ? Color.FromArgb(255, 0x3A, 0x3A, 0x3C) : Color.FromArgb(255, 0xF2, 0xF2, 0xF7);

    private void GfPill(CanvasDrawingSession ds, float x, float y, float w, float h, float r, Color? tintA = null, Color? tintB = null)
    {
        var dev = ds.Device;
        bool dark = CocoonPalette.Dark;
        // 12-08 iOS 27：靠更清楚的边（外圈一道压暗的细边）分层，投影收小；暗色玻璃更亮，顶上的高光更亮
        RsSoftShadow(ds, x, y + 4, w, h, r, 8, tintA != null ? 0.26f : dark ? 0.22f : 0.06f);
        using var g = CanvasGeometry.CreateRoundedRectangle(dev, x, y, w, h, r, r);
        Color a, b;
        if (tintA is { } ta) { a = ta; b = tintB ?? ta; }
        else if (dark) { a = Color.FromArgb(255, 0x5A, 0x5B, 0x62); b = Color.FromArgb(255, 0x48, 0x49, 0x50); }
        else { a = Color.FromArgb(255, 0xFF, 0xFF, 0xFF); b = Color.FromArgb(255, 0xF1, 0xF2, 0xF5); }
        using (var fill = new CanvasLinearGradientBrush(dev, a, b) { StartPoint = new Vector2(0, y), EndPoint = new Vector2(0, y + h) })
            ds.FillGeometry(g, fill);
        using (ds.CreateLayer(1, g))
        {
            // 顶上一抹反光：上半截从淡白到透明
            byte top = tintA != null ? (byte)70 : dark ? (byte)40 : (byte)0;
            if (top > 0)
                using (var sheen = new CanvasLinearGradientBrush(dev, Color.FromArgb(top, 255, 255, 255), Color.FromArgb(0, 255, 255, 255)) { StartPoint = new Vector2(0, y), EndPoint = new Vector2(0, y + h * 0.55f) })
                    ds.FillRectangle(x, y, w, h * 0.55f, sheen);
        }
        // 高光边：顶边最亮，两侧淡下去，底边再亮一点（光从上面打下来、玻璃底边折回一点）
        var stops = new[]
        {
            new CanvasGradientStop { Position = 0, Color = Color.FromArgb(tintA != null ? (byte)220 : dark ? (byte)175 : (byte)255, 255, 255, 255) },
            new CanvasGradientStop { Position = 0.45f, Color = Color.FromArgb(tintA != null ? (byte)30 : dark ? (byte)18 : (byte)60, 255, 255, 255) },
            new CanvasGradientStop { Position = 1, Color = Color.FromArgb(tintA != null ? (byte)90 : dark ? (byte)46 : (byte)140, 255, 255, 255) },
        };
        using var edge = new CanvasLinearGradientBrush(dev, stops) { StartPoint = new Vector2(0, y), EndPoint = new Vector2(0, y + h) };
        ds.DrawRoundedRectangle(x + 0.9f, y + 0.9f, w - 1.8f, h - 1.8f, MathF.Max(0, r - 0.9f), MathF.Max(0, r - 0.9f), edge, 1.8f);
        // 外圈压暗的细边（iOS 27）：暗色更深，亮色淡灰
        ds.DrawRoundedRectangle(x - 0.5f, y - 0.5f, w + 1, h + 1, r + 0.5f, r + 0.5f, Color.FromArgb(dark ? (byte)150 : (byte)40, 0, 0, 0), 1.2f);
    }
    // ---------------- 12-08：纯色实体底 + 玻璃控件（jinyu：背景全用纯色实体，按钮、开关用液态玻璃；选中态照 iOS 27） ----------------
    /// <summary>浮窗：纯色，不画渐变和高光边。暗色 #1E1F23（不是纯黑），亮色 #F2F2F7。</summary>
    // 12-08 取色对齐苹果系统色。浮窗在暗色下用「抬升」那组（iOS 弹出的面板就是这组）：
    //   底 systemBackground(elevated) #1C1C1E / 卡 secondarySystemBackground(elevated) #2C2C2E / 选中 systemGray4 #3A3A3C；
    //   亮色 systemGroupedBackground #F2F2F7 / 白卡 / systemGray4 #D1D1D6。分隔线 opaqueSeparator #38383A / #C6C6C8。
    //   文字 label / secondaryLabel（60 %）/ tertiaryLabel（30 %）；强调色 systemBlue #0A84FF / #007AFF；轨道 systemFill。
    /// <summary>实色面板里的分组卡圆角：和浮窗圆角同心（浮窗 64 − 卡片离浮窗边 20 = 44，约合 iOS 26 分组列表的 25 pt）。</summary>
    private const float ApCardR = 44;
    /// <summary>实色卡片（不画投影 / 渐变 / 高光边）。</summary>
    private static readonly bool ApSolid = true;
    private static Color GfSheetColor => CocoonPalette.Dark ? Color.FromArgb(255, 0x1C, 0x1C, 0x1E) : Color.FromArgb(255, 0xF2, 0xF2, 0xF7);
    private static Color GfCardColor => CocoonPalette.Dark ? Color.FromArgb(255, 0x2C, 0x2C, 0x2E) : Color.FromArgb(255, 0xFF, 0xFF, 0xFF);
    private static Color GfSeparator => CocoonPalette.Dark ? Color.FromArgb(255, 0x38, 0x38, 0x3A) : Color.FromArgb(255, 0xC6, 0xC6, 0xC8);
    private static Color GfLabel => CocoonPalette.Dark ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(255, 0, 0, 0);
    private static Color GfLabel2 => CocoonPalette.Dark ? Color.FromArgb(153, 0xEB, 0xEB, 0xF5) : Color.FromArgb(153, 0x3C, 0x3C, 0x43);
    private static Color GfLabel3 => CocoonPalette.Dark ? Color.FromArgb(77, 0xEB, 0xEB, 0xF5) : Color.FromArgb(77, 0x3C, 0x3C, 0x43);
    private static Color GfTint => CocoonPalette.Dark ? Color.FromArgb(255, 0x0A, 0x84, 0xFF) : Color.FromArgb(255, 0x00, 0x7A, 0xFF);
    private static Color GfFill => CocoonPalette.Dark ? Color.FromArgb(92, 0x78, 0x78, 0x80) : Color.FromArgb(51, 0x78, 0x78, 0x80);
    /// <summary>secondarySystemFill（#787880 暗 32 % / 亮 16 %）：输入框、下拉胶囊、圆钮。</summary>
    private static Color GfFill2 => CocoonPalette.Dark ? Color.FromArgb(82, 0x78, 0x78, 0x80) : Color.FromArgb(41, 0x78, 0x78, 0x80);
    /// <summary>tertiarySystemFill（#767680 暗 24 % / 亮 12 %）：灰色按钮、占位底。</summary>
    private static Color GfFill3 => CocoonPalette.Dark ? Color.FromArgb(61, 0x76, 0x76, 0x80) : Color.FromArgb(31, 0x76, 0x76, 0x80);
    /// <summary>列表行被选中 / 手柄焦点：卡片里一块圆角高亮（iOS 列表选中），不再用括号框。</summary>
    private static Color GfRowSel => CocoonPalette.Dark ? Color.FromArgb(255, 0x3A, 0x3A, 0x3C) : Color.FromArgb(255, 0xD1, 0xD1, 0xD6);

    private bool RsBareNow => _rs is { Bare: true } r && r.Stack.Count > 0 && r.Stack[^1].Bare;

    private void GfSheet(CanvasDrawingSession ds, float x, float y, float w, float h, float r)
        => ds.FillRoundedRectangle(x, y, w, h, r, r, GfSheetColor);

    /// <summary>分组卡：纯色，比浮窗亮一级，没有投影、描边、高光。</summary>
    private void GfPlatter(CanvasDrawingSession ds, float x, float y, float w, float h, float r, List<float>? seps)
    {
        ds.FillRoundedRectangle(x, y, w, h, r, r, GfCardColor);
        if (seps == null) return;
        // 分隔线照 iOS：从文字起点画到右边（图标下面不画），1 px
        foreach (var sy in seps) ds.FillRectangle(x + 142, sy + 1.5f, w - 142, 1.2f, GfSeparator);
    }

}
