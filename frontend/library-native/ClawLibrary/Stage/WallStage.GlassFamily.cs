// 12-05 jinyu：液态玻璃只给浮在内容上的控件和导航用，内容容器（二级页、游戏菜单）还是实心底；
// 容器里的控件换成「玻璃家族」的样子。底下是实心面板，真折射看不出差别，所以不跑实时玻璃，只画玻璃按钮的外观：
// 通透一点的底（上浅下深一点）、上亮下淡的细高光边、顶上一抹反光、轻投影。带颜色的（保存）是同样的高光叠在主题色上。
// 只在「面板：液态玻璃」时用；选磨砂时还是原来的样子。
using System.Numerics;
using ClawLibrary.Data;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Media;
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
    // ---------------- 12-06：配玻璃按钮的页面底（照 iOS 26 / Apple Games 的做法） ----------------
    // 苹果的全屏页：底是不透明的系统底色（暗色纯黑、亮色 #F2F2F7），游戏的横幅图铺满顶上、往下渐隐进底色；
    // 内容分组是实心的次级底色卡（暗色 #1C1C1E、亮色白），没有投影、没有描边，靠底色差分层；
    // 液态玻璃只给浮在上面的控件（返回、选中的筛选）。不在内容上再叠磨砂 / 玻璃。

    /// <summary>页面底：不用纯黑（暗色原则：亮色组件的渐变镜像过来）。亮色 #F4F4F8 → #EBEBF0，暗色 #1B1C21 → #111215，都是上浅下深的细渐变。</summary>
    private CompositionBrush RsBaseBrush()
    {
        bool dark = CocoonPalette.Dark;
        return G.LinearGradient(180, CsW, CsH,
            (0, dark ? Color.FromArgb(255, 0x1B, 0x1C, 0x21) : Color.FromArgb(255, 0xF4, 0xF4, 0xF8)),
            (1, dark ? Color.FromArgb(255, 0x11, 0x12, 0x15) : Color.FromArgb(255, 0xEB, 0xEB, 0xF0)));
    }

    /// <summary>顶上的横幅图：铺满宽度、不裁（等比），往下渐隐进底色；本身压到 55 % 让上面的标题和按钮读得清。</summary>
    private SpriteVisual RsHeroSprite(LibraryItem g, out LoadedImageSurface? surf)
    {
        surf = null;
        const float h = CsW * 620f / 1920f;
        var sp = G.Sprite(G.Solid(Color.FromArgb(0, 0, 0, 0)), relative: false);
        sp.Size = new Vector2(CsW, h);
        string? path = g.Art is { } k ? (k.Has('h') ? k.File('h') : k.Has('g') ? k.File('g') : null) : null;
        if (path == null) return sp;
        float R = CsRaster;
        surf = Images.AcquireReuse(path, (int)Math.Ceiling(CsW * R), (int)Math.Ceiling(h * R));
        var src = G.C.CreateSurfaceBrush(surf);
        src.Stretch = CompositionStretch.Uniform;
        src.VerticalAlignmentRatio = 0;
        var fade = G.C.CreateLinearGradientBrush();
        fade.StartPoint = new Vector2(0, 0);
        fade.EndPoint = new Vector2(0, 1);
        float top = CocoonPalette.Dark ? 0.55f : 0.42f;
        fade.ColorStops.Add(G.C.CreateColorGradientStop(0, Color.FromArgb((byte)(255 * top), 255, 255, 255)));
        fade.ColorStops.Add(G.C.CreateColorGradientStop(0.4f, Color.FromArgb((byte)(255 * top * 0.85f), 255, 255, 255)));
        fade.ColorStops.Add(G.C.CreateColorGradientStop(1, Color.FromArgb(0, 255, 255, 255)));
        var mask = G.C.CreateMaskBrush();
        mask.Source = src;
        mask.Mask = fade;
        sp.Brush = mask;
        return sp;
    }

    /// <summary>分组卡：实心次级底色，没有投影和描边；组内分隔线从内容起点画到右边。</summary>
    private void GfPlatter(CanvasDrawingSession ds, float x, float y, float w, float h, float r, List<float>? seps)
    {
        bool dark = CocoonPalette.Dark;
        // 亮色：白 → #FAFAFC 的细渐变 + 很淡的投影；暗色镜像同一套：#2A2B31 → #232429，投影深一点，顶边一道淡高光
        RsSoftShadow(ds, x + 6, y + 10, w - 12, h, r, 18, dark ? 0.35f : 0.08f);
        using (var fill = new CanvasLinearGradientBrush(ds.Device, dark ? Color.FromArgb(255, 0x2A, 0x2B, 0x31) : Color.FromArgb(255, 0xFF, 0xFF, 0xFF), dark ? Color.FromArgb(255, 0x23, 0x24, 0x29) : Color.FromArgb(255, 0xFA, 0xFA, 0xFC)) { StartPoint = new Vector2(0, y), EndPoint = new Vector2(0, y + h) })
            ds.FillRoundedRectangle(x, y, w, h, r, r, fill);
        if (dark) ds.DrawLine(x + r, y + 1, x + w - r, y + 1, Color.FromArgb(22, 255, 255, 255), 1.5f);
        if (seps == null) return;
        var line = dark ? Color.FromArgb(255, 0x36, 0x37, 0x3D) : Color.FromArgb(255, 0xE6, 0xE6, 0xEB);
        foreach (var sy in seps) ds.FillRectangle(x + 40, sy + 1, w - 40, 1.5f, line);
    }
}
