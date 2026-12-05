// 12-05 jinyu「为成就面板、游戏详情面板做一下液态玻璃的适配」：首页上浮起来的大面板——二级页（成就页、游戏配置……）
// 和游戏菜单的卡片——液态玻璃开着时也做成玻璃，和首页顶栏 / 成就小面板同一套：
//   · 底下垫同一层玻璃（GlassSync：实时折射 + 模糊，跟着背景动图走），玻璃跟着面板的开合缩放、淡入淡出；
//   · 面板自己的画布里只画一层半透明底色托住字（亮色近白、暗色深灰，字色不用改），边上一圈上亮下淡的细亮边，不画投影；
//   · 面板里的分组卡片也换成半透明（不然大块实心卡把玻璃全挡住）。
// 从控制中心上面打开的二级页（overCc）不在首页那棵树里，玻璃取不到背景的位置，还是原来的实心面板。
using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.UI.Composition;
using Windows.UI;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    /// <summary>当前打开的二级页面板是玻璃（分组卡片照着换成半透明）。</summary>
    private bool _pgSheetGlass;

    private bool PgGlassOn(CsPage? page) => RwGlass && page?.Rw is { Disposed: false, Sharp: not null, Soft: not null };

    /// <summary>玻璃面板的底：半透明底色 + 细亮边（上亮、两边淡、底边再亮一点），不画投影。</summary>
    private static void PgPaintBase(CanvasDrawingSession ds, float x, float y, float w, float h, float r)
    {
        bool dark = CocoonPalette.Dark;
        var tint = dark ? Color.FromArgb(196, 0x22, 0x23, 0x28) : Color.FromArgb(185, 0xFA, 0xFA, 0xFB);   // 背后是亮壁纸时字也要看得清
        ds.FillRoundedRectangle(x, y, w, h, r, r, tint);
        var stops = new[]
        {
            new CanvasGradientStop { Position = 0, Color = Color.FromArgb(dark ? (byte)90 : (byte)230, 255, 255, 255) },
            new CanvasGradientStop { Position = MathF.Min(0.4f, 90 / MathF.Max(h, 1)), Color = Color.FromArgb(dark ? (byte)18 : (byte)70, 255, 255, 255) },
            new CanvasGradientStop { Position = 1, Color = Color.FromArgb(dark ? (byte)40 : (byte)140, 255, 255, 255) },
        };
        using var edge = new CanvasLinearGradientBrush(ds.Device, stops) { StartPoint = new Vector2(0, y), EndPoint = new Vector2(0, y + h) };
        ds.DrawRoundedRectangle(x + 0.75f, y + 0.75f, w - 1.5f, h - 1.5f, r, r, edge, 1.5f);
    }

    /// <summary>面板里的分组卡片（玻璃版）：一层很淡的白、细分隔线、顶上一条亮线。</summary>
    private static void PgPaintGroup(CanvasDrawingSession ds, float x, float w, float y0, float y1, IEnumerable<float> seps, float sepH, float r)
    {
        bool dark = CocoonPalette.Dark;
        float h = y1 - y0;
        ds.FillRoundedRectangle(x, y0, w, h, r, r, dark ? Color.FromArgb(46, 0, 0, 0) : Color.FromArgb(120, 255, 255, 255));   // 暗色：卡片比面板再深一点（浅了在亮壁纸上字发虚）
        var sep = dark ? Color.FromArgb(70, 0, 0, 0) : Color.FromArgb(22, 0, 0, 0);
        foreach (var sy in seps) ds.FillRectangle(x, sy + MathF.Max(0, (sepH - 1.5f) / 2), w, 1.5f, sep);
        var stops = new[]
        {
            new CanvasGradientStop { Position = 0, Color = Color.FromArgb(dark ? (byte)50 : (byte)200, 255, 255, 255) },
            new CanvasGradientStop { Position = MathF.Min(0.4f, 50 / MathF.Max(h, 1)), Color = Color.FromArgb(dark ? (byte)10 : (byte)40, 255, 255, 255) },
            new CanvasGradientStop { Position = 1, Color = Color.FromArgb(dark ? (byte)16 : (byte)70, 255, 255, 255) },
        };
        using var edge = new CanvasLinearGradientBrush(ds.Device, stops) { StartPoint = new Vector2(0, y0), EndPoint = new Vector2(0, y1) };
        ds.DrawRoundedRectangle(x + 0.75f, y0 + 0.75f, w - 1.5f, h - 1.5f, r, r, edge, 1.5f);
    }

    /// <summary>
    /// 在面板精灵下面垫玻璃（面板的位置、大小已经设好以后调）。GlassSync 只让玻璃跟着面板的位置和不透明度；
    /// 这两种面板开合都是以中心缩放，这里再让玻璃的 Scale / CenterPoint 也跟着面板。
    /// </summary>
    private void PgGlassUnder(CsPage page, SpriteVisual panel, float x, float y, float w, float h, float r)
    {
        if (page.Rw is not { } rw) return;
        float R = rw.Raster > 0 ? rw.Raster : CsRaster;
        GlassSync(panel, (x, y, w, h, r, 0), R, rw);
        if (!_glass.TryGetValue(panel, out var g)) return;
        var d = new Vector3(x, y, 0) - panel.Offset;
        foreach (var v in new Visual?[] { g.Wall, g.Video, g.Live?.Root })
        {
            if (v == null) continue;
            var cp = G.C.CreateExpressionAnimation("s.CenterPoint - d");
            cp.SetReferenceParameter("s", panel);
            cp.SetVector3Parameter("d", d);
            v.StartAnimation("CenterPoint", cp);
            var sc = G.C.CreateExpressionAnimation("s.Scale");
            sc.SetReferenceParameter("s", panel);
            v.StartAnimation("Scale", sc);
        }
    }
}
