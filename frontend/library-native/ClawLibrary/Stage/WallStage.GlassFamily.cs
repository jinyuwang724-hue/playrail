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
    private static Color GfSheetColor => CocoonPalette.Dark ? Color.FromArgb(255, 0x1E, 0x1F, 0x23) : Color.FromArgb(255, 0xF2, 0xF2, 0xF7);
    private static Color GfCardColor => CocoonPalette.Dark ? Color.FromArgb(255, 0x2B, 0x2C, 0x31) : Color.FromArgb(255, 0xFF, 0xFF, 0xFF);
    /// <summary>列表行被选中 / 手柄焦点：卡片里一块圆角高亮（iOS 列表选中），不再用括号框。</summary>
    private static Color GfRowSel => CocoonPalette.Dark ? Color.FromArgb(255, 0x3D, 0x3E, 0x45) : Color.FromArgb(255, 0xE4, 0xE4, 0xEA);

    private bool RsBareNow => _rs is { Bare: true } r && r.Stack.Count > 0 && r.Stack[^1].Bare;

    private void GfSheet(CanvasDrawingSession ds, float x, float y, float w, float h, float r)
        => ds.FillRoundedRectangle(x, y, w, h, r, r, GfSheetColor);

    /// <summary>分组卡：纯色，比浮窗亮一级，没有投影、描边、高光。</summary>
    private void GfPlatter(CanvasDrawingSession ds, float x, float y, float w, float h, float r, List<float>? seps)
    {
        bool dark = CocoonPalette.Dark;
        ds.FillRoundedRectangle(x, y, w, h, r, r, GfCardColor);
        if (seps == null) return;
        var line = dark ? Color.FromArgb(255, 0x3A, 0x3B, 0x41) : Color.FromArgb(255, 0xE5, 0xE5, 0xEA);
        foreach (var sy in seps) ds.FillRectangle(x + 40, sy + 1, w - 40, 1.5f, line);
    }

    /// <summary>
    /// 分段筛选（iOS 27 标签栏 / 分段控件）：几项装在一个玻璃胶囊里，选中那项是玻璃里压深的一块（iOS 27 选中变深）；
    /// 手柄焦点在这一组上时，选中那块再描一圈亮的高光边。
    /// </summary>
    private void GfSegments(CanvasDrawingSession ds, float x, float y0, float w, float itemH, float pitch, int count, int sel, bool focused)
    {
        const float pad = 6;
        float h = (count - 1) * pitch + itemH + pad * 2;
        GfPill(ds, x - pad, y0 - pad, w + pad * 2, h, itemH / 2 + pad);
        float sy = y0 + sel * pitch;
        bool dark = CocoonPalette.Dark;
        ds.FillRoundedRectangle(x, sy, w, itemH, itemH / 2, itemH / 2, dark ? Color.FromArgb(120, 0, 0, 0) : Color.FromArgb(26, 0, 0, 0));
        if (focused)
            ds.DrawRoundedRectangle(x + 1.5f, sy + 1.5f, w - 3, itemH - 3, itemH / 2 - 1.5f, itemH / 2 - 1.5f, Color.FromArgb(dark ? (byte)200 : (byte)255, 255, 255, 255), 3);
    }
}
