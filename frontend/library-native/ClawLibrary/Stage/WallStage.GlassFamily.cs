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
    private void GfPill(CanvasDrawingSession ds, float x, float y, float w, float h, float r, Color? tintA = null, Color? tintB = null)
    {
        var dev = ds.Device;
        bool dark = CocoonPalette.Dark;
        RsSoftShadow(ds, x, y + 6, w, h, r, 12, tintA != null ? 0.38f : dark ? 0.45f : 0.13f);
        using var g = CanvasGeometry.CreateRoundedRectangle(dev, x, y, w, h, r, r);
        Color a, b;
        if (tintA is { } ta) { a = ta; b = tintB ?? ta; }
        else if (dark) { a = Color.FromArgb(255, 0x45, 0x46, 0x4D); b = Color.FromArgb(255, 0x34, 0x35, 0x3B); }
        else { a = Color.FromArgb(255, 0xFF, 0xFF, 0xFF); b = Color.FromArgb(255, 0xF1, 0xF2, 0xF5); }
        using (var fill = new CanvasLinearGradientBrush(dev, a, b) { StartPoint = new Vector2(0, y), EndPoint = new Vector2(0, y + h) })
            ds.FillGeometry(g, fill);
        using (ds.CreateLayer(1, g))
        {
            // 顶上一抹反光：上半截从淡白到透明
            byte top = tintA != null ? (byte)70 : dark ? (byte)34 : (byte)0;
            if (top > 0)
                using (var sheen = new CanvasLinearGradientBrush(dev, Color.FromArgb(top, 255, 255, 255), Color.FromArgb(0, 255, 255, 255)) { StartPoint = new Vector2(0, y), EndPoint = new Vector2(0, y + h * 0.55f) })
                    ds.FillRectangle(x, y, w, h * 0.55f, sheen);
        }
        // 高光边：顶边最亮，两侧淡下去，底边再亮一点（光从上面打下来、玻璃底边折回一点）
        var stops = new[]
        {
            new CanvasGradientStop { Position = 0, Color = Color.FromArgb(tintA != null ? (byte)190 : dark ? (byte)120 : (byte)255, 255, 255, 255) },
            new CanvasGradientStop { Position = 0.45f, Color = Color.FromArgb(tintA != null ? (byte)30 : dark ? (byte)18 : (byte)60, 255, 255, 255) },
            new CanvasGradientStop { Position = 1, Color = Color.FromArgb(tintA != null ? (byte)90 : dark ? (byte)46 : (byte)140, 255, 255, 255) },
        };
        using var edge = new CanvasLinearGradientBrush(dev, stops) { StartPoint = new Vector2(0, y), EndPoint = new Vector2(0, y + h) };
        ds.DrawRoundedRectangle(x + 0.9f, y + 0.9f, w - 1.8f, h - 1.8f, MathF.Max(0, r - 0.9f), MathF.Max(0, r - 0.9f), edge, 1.8f);
        // 亮色模式外面再描一圈极淡的灰，白按钮放在近白的面板上才分得出边
        if (!dark && tintA == null) ds.DrawRoundedRectangle(x + 0.25f, y + 0.25f, w - 0.5f, h - 0.5f, r, r, Color.FromArgb(26, 0, 0, 0), 0.75f);
    }
    // ---------------- 12-06：配玻璃按钮的浮窗 ----------------
    // 成就页本来就是浮窗，不改成整页。原来的面板（实心平底 + 一圈硬描边 + 立体凸起的卡）和玻璃按钮是两套语言，放一起不搭。
    // 现在浮窗本身用和玻璃按钮同一套语言：上浅下深的细渐变、顶边最亮往下淡掉的高光边、顶上一抹很淡的反光、柔和的大投影；
    // 里面的分组卡是比浮窗亮一级的平板（iOS 的 inset grouped），不再凸起、不投影，只留一道顶边细高光。
    // 底下还是实心的（苹果：内容层不用玻璃），所以不跑实时折射。

    /// <summary>玻璃家族浮窗：暗色 #2B2C32 → #212227，亮色 #FBFBFD → #F1F1F4。</summary>
    private void GfSheet(CanvasDrawingSession ds, float x, float y, float w, float h, float r)
    {
        var dev = ds.Device;
        bool dark = CocoonPalette.Dark;
        using var g = CanvasGeometry.CreateRoundedRectangle(dev, x, y, w, h, r, r);
        using (var fill = new CanvasLinearGradientBrush(dev, dark ? Color.FromArgb(255, 0x2B, 0x2C, 0x32) : Color.FromArgb(255, 0xFB, 0xFB, 0xFD), dark ? Color.FromArgb(255, 0x21, 0x22, 0x27) : Color.FromArgb(255, 0xF1, 0xF1, 0xF4)) { StartPoint = new Vector2(0, y), EndPoint = new Vector2(0, y + h) })
            ds.FillGeometry(g, fill);
        using (ds.CreateLayer(1, g))
        using (var sheen = new CanvasLinearGradientBrush(dev, Color.FromArgb(dark ? (byte)16 : (byte)90, 255, 255, 255), Color.FromArgb(0, 255, 255, 255)) { StartPoint = new Vector2(0, y), EndPoint = new Vector2(0, y + 220) })
            ds.FillRectangle(x, y, w, 220, sheen);
        var stops = new[]
        {
            new CanvasGradientStop { Position = 0, Color = Color.FromArgb(dark ? (byte)80 : (byte)255, 255, 255, 255) },
            new CanvasGradientStop { Position = 0.25f, Color = Color.FromArgb(dark ? (byte)14 : (byte)70, 255, 255, 255) },
            new CanvasGradientStop { Position = 1, Color = Color.FromArgb(dark ? (byte)24 : (byte)120, 255, 255, 255) },
        };
        using var edge = new CanvasLinearGradientBrush(dev, stops) { StartPoint = new Vector2(0, y), EndPoint = new Vector2(0, y + h) };
        ds.DrawRoundedRectangle(x + 1, y + 1, w - 2, h - 2, r - 1, r - 1, edge, 2);
        if (!dark) ds.DrawRoundedRectangle(x + 0.25f, y + 0.25f, w - 0.5f, h - 0.5f, r, r, Color.FromArgb(22, 0, 0, 0), 0.75f);
    }

    /// <summary>浮窗里的分组卡：比浮窗亮一级的平板，不投影；暗色 #35363C → #303137 + 顶边细高光，亮色白 + 极淡灰边。</summary>
    private void GfPlatter(CanvasDrawingSession ds, float x, float y, float w, float h, float r, List<float>? seps)
    {
        var dev = ds.Device;
        bool dark = CocoonPalette.Dark;
        using (var fill = new CanvasLinearGradientBrush(dev, dark ? Color.FromArgb(255, 0x35, 0x36, 0x3C) : Color.FromArgb(255, 0xFF, 0xFF, 0xFF), dark ? Color.FromArgb(255, 0x30, 0x31, 0x37) : Color.FromArgb(255, 0xFD, 0xFD, 0xFE)) { StartPoint = new Vector2(0, y), EndPoint = new Vector2(0, y + h) })
            ds.FillRoundedRectangle(x, y, w, h, r, r, fill);
        if (dark) ds.DrawLine(x + r, y + 1, x + w - r, y + 1, Color.FromArgb(26, 255, 255, 255), 1.5f);
        else ds.DrawRoundedRectangle(x + 0.25f, y + 0.25f, w - 0.5f, h - 0.5f, r, r, Color.FromArgb(16, 0, 0, 0), 0.75f);
        if (seps == null) return;
        var line = dark ? Color.FromArgb(255, 0x40, 0x41, 0x47) : Color.FromArgb(255, 0xEA, 0xEA, 0xEE);
        foreach (var sy in seps) ds.FillRectangle(x + 40, sy + 1, w - 40, 1.5f, line);
    }
}
