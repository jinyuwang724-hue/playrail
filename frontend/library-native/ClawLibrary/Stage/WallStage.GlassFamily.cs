// 12-05 jinyu：液态玻璃只给浮在内容上的控件和导航用，内容容器（二级页、游戏菜单）还是实心底；
// 容器里的控件换成「玻璃家族」的样子。底下是实心面板，真折射看不出差别，所以不跑实时玻璃，只画玻璃按钮的外观：
// 通透一点的底（上浅下深一点）、上亮下淡的细高光边、顶上一抹反光、轻投影。带颜色的（保存）是同样的高光叠在主题色上。
// 只在「面板：液态玻璃」时用；选磨砂时还是原来的样子。
using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Geometry;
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
}
