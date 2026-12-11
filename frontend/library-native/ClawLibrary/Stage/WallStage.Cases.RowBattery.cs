// 右上胶囊的电量图标（12-12 jinyu 选的 B 第二轮）：贴纸白边 + 整块彩色电池，没满那段同色深一档，
// 数字白字压在电池里（同色投影），电量条右端一道亮边，顶部高光、底部压暗；正极颜色跟电量。
// 颜色分档：> 20 绿、≤ 20 黄、≤ 10 红、0 红色「!」；充电橙色，正极变成圆片 + 闪电；
// 插着电没在充：≥ 95 绿色圆片 + 对勾，否则圆片里一个插头；没有电池 = 灰色电池 + 插头。
// 画在设计单位里（电池本体 48×30），外面按 k 缩放到顶栏大小。
using System.Numerics;
using ClawLibrary.Data;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI;
using Windows.UI;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private readonly record struct RbHue(Color A, Color B, Color C);
    private static Color RbC(uint rgb, byte a = 255) => Color.FromArgb(a, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    private static readonly RbHue RbGreen = new(RbC(0x8FF0A4), RbC(0x22C98A), RbC(0x0B7A5A));
    private static readonly RbHue RbAmber = new(RbC(0xFFE27A), RbC(0xFFA41B), RbC(0x9A5A00));
    private static readonly RbHue RbRed = new(RbC(0xFF9C92), RbC(0xFF4D42), RbC(0xA3201A));
    private static readonly RbHue RbOrange = new(RbC(0xFFCB9A), RbC(0xFF8526), RbC(0xA34B08));
    private static readonly RbHue RbGrey = new(RbC(0xE2E4EA), RbC(0xA9AEBB), RbC(0x5E6370));

    private const float RbW = 48, RbH = 30, RbR = 11;

    /// <summary>探针用：非空时代替真实电量（recbattery 逐个状态截图）。</summary>
    internal static BatteryState? RbOverride;

    /// <summary>左上角 (x, y)，缩放 k；电池本体 48k × 30k，右边正极（普通 ≈ 6k，带圆片 ≈ 18k）。</summary>
    private static void RwDrawBattery(CanvasDrawingSession ds, BatteryState bat, float x, float y, float k)
    {
        if (RbOverride is { } ov) bat = ov;
        var dev = ds.Device;
        var t0 = ds.Transform;
        ds.Transform = Matrix3x2.CreateScale(k) * Matrix3x2.CreateTranslation(x, y) * t0;
        try
        {
            bool ac = !bat.HasBattery;
            int pct = Math.Clamp(bat.Percent, 0, 100);
            // 0 无标记、1 闪电、2 对勾、3 插头
            int mark = ac ? 0 : bat.Charging ? 1 : bat.OnAc ? (pct >= 95 ? 2 : 3) : 0;
            var h = ac ? RbGrey : bat.Charging ? RbOrange : pct <= 10 ? RbRed : pct <= 20 ? RbAmber : RbGreen;
            float lv = ac ? 1 : pct == 0 ? 0 : MathF.Max(pct / 100f, 0.12f);
            float fw = RbW * lv;

            using var body = CanvasGeometry.CreateRoundedRectangle(dev, 0, 0, RbW, RbH, RbR, RbR);
            using var nub = mark != 0 ? CanvasGeometry.CreateCircle(dev, RbW + 9, RbH / 2, 9)
                                      : CanvasGeometry.CreateRoundedRectangle(dev, RbW + 1.2f, RbH / 2 - 5, 4.6f, 10, 2.3f, 2.3f);
            using (var all = body.CombineWith(nub, Matrix3x2.Identity, CanvasGeometryCombine.Union))
                RwSticker(ds, all, 8);

            using var fill = new CanvasLinearGradientBrush(dev, h.A, h.B) { StartPoint = new Vector2(0, 0), EndPoint = new Vector2(0, RbH) };
            if (mark != 0)
            {
                using var mb = new CanvasLinearGradientBrush(dev, h.A, h.B) { StartPoint = new Vector2(0, RbH / 2 - 7.4f), EndPoint = new Vector2(0, RbH / 2 + 7.4f) };
                ds.FillCircle(RbW + 9, RbH / 2, 7.4f, mb);
                RbMark(ds, mark, RbW + 9, RbH / 2, 0.82f);
            }
            else
            {
                bool full = lv >= 0.995f;
                ds.FillRoundedRectangle(RbW + 1.2f, RbH / 2 - 5, 4.6f, 10, 2.3f, 2.3f, full ? h.B : Color.FromArgb(140, h.C.R, h.C.G, h.C.B));
            }

            using (ds.CreateLayer(1, body))
            {
                using (var empty = new CanvasLinearGradientBrush(dev, Color.FromArgb(117, h.C.R, h.C.G, h.C.B), Color.FromArgb(168, h.C.R, h.C.G, h.C.B)) { StartPoint = new Vector2(0, 0), EndPoint = new Vector2(0, RbH) })
                    ds.FillRectangle(0, 0, RbW, RbH, empty);
                if (fw > 0) ds.FillRectangle(0, 0, fw, RbH, fill);
                if (lv > 0 && lv < 0.995f) ds.FillRectangle(fw - 1.6f, 0, 1.6f, RbH, Color.FromArgb(140, 255, 255, 255));
                using (var shade = new CanvasLinearGradientBrush(dev, Color.FromArgb(0, 0, 0, 0), Color.FromArgb(41, 0, 0, 0)) { StartPoint = new Vector2(0, RbH * 0.6f), EndPoint = new Vector2(0, RbH) })
                    ds.FillRectangle(0, 0, RbW, RbH, shade);
                using (var gloss = new CanvasLinearGradientBrush(dev, Color.FromArgb(153, 255, 255, 255), Color.FromArgb(20, 255, 255, 255)) { StartPoint = new Vector2(0, 1.6f), EndPoint = new Vector2(0, 1.6f + RbH * 0.45f) })
                    ds.FillRoundedRectangle(3, 1.6f, RbW - 6, RbH * 0.46f, RbR - 3, RbR - 3, gloss);
            }

            // 数字 / 「!」/ 插头：白色 + 同色深一档的轻投影
            using var cl = new CanvasCommandList(dev);
            using (var s = cl.CreateDrawingSession())
            {
                if (ac) RbPlug(s, RbW / 2, RbH / 2 + 0.5f, 1.15f);
                else
                {
                    string label = pct == 0 ? "!" : pct.ToString();
                    float fs = pct == 0 ? 22 : label.Length > 2 ? 17.5f : 20.5f;
                    using var tf = new CanvasTextFormat { FontFamily = RwPoppinsXb, FontSize = fs, FontWeight = new Windows.UI.Text.FontWeight(800), WordWrapping = CanvasWordWrapping.NoWrap };
                    using var tl = new CanvasTextLayout(dev, label, tf, 200, 100);
                    // 按墨迹居中（字体行高不对称）
                    var db = tl.DrawBounds;
                    float dx = RbW / 2 - (float)(db.X + db.Width / 2), dy = RbH / 2 + 0.3f - (float)(db.Y + db.Height / 2);
                    s.DrawTextLayout(tl, dx, dy, Colors.White);
                }
            }
            using (var sh = new ShadowEffect { Source = cl, BlurAmount = 0.7f * ds.Transform.M11, ShadowColor = Color.FromArgb(191, h.C.R, h.C.G, h.C.B) })
                ds.DrawImage(sh, 0, 0.8f);
            ds.DrawImage(cl);
        }
        finally { ds.Transform = t0; }
    }

    private static void RbMark(CanvasDrawingSession ds, int mark, float cx, float cy, float s)
    {
        var dev = ds.Device;
        var t0 = ds.Transform;
        ds.Transform = Matrix3x2.CreateScale(s) * Matrix3x2.CreateTranslation(cx, cy) * t0;
        try
        {
            if (mark == 1)
            {
                using var pb = new CanvasPathBuilder(dev);
                pb.BeginFigure(1.4f, -7.2f); pb.AddLine(-4.8f, 1.3f); pb.AddLine(-0.5f, 1.3f); pb.AddLine(-1.6f, 7.2f); pb.AddLine(4.8f, -1.5f); pb.AddLine(0.6f, -1.5f);
                pb.EndFigure(CanvasFigureLoop.Closed);
                using var g = CanvasGeometry.CreatePath(pb);
                ds.FillGeometry(g, Colors.White);
                ds.DrawGeometry(g, Colors.White, 0.9f, new CanvasStrokeStyle { LineJoin = CanvasLineJoin.Round });
            }
            else if (mark == 2)
            {
                using var pb = new CanvasPathBuilder(dev);
                pb.BeginFigure(-4.4f, 0.2f); pb.AddLine(-1.3f, 3.3f); pb.AddLine(4.6f, -3.2f);
                pb.EndFigure(CanvasFigureLoop.Open);
                using var g = CanvasGeometry.CreatePath(pb);
                ds.DrawGeometry(g, Colors.White, 2.6f, new CanvasStrokeStyle { LineJoin = CanvasLineJoin.Round, StartCap = CanvasCapStyle.Round, EndCap = CanvasCapStyle.Round });
            }
            else if (mark == 3) RbPlug(ds, 0, 0.2f, 0.8f);
        }
        finally { ds.Transform = t0; }
    }

    private static void RbPlug(CanvasDrawingSession ds, float cx, float cy, float s)
    {
        var dev = ds.Device;
        var t0 = ds.Transform;
        ds.Transform = Matrix3x2.CreateScale(s) * Matrix3x2.CreateTranslation(cx, cy) * t0;
        try
        {
            ds.FillRoundedRectangle(-5, -8, 2.6f, 5, 1.1f, 1.1f, Colors.White);
            ds.FillRoundedRectangle(2.4f, -8, 2.6f, 5, 1.1f, 1.1f, Colors.White);
            using var pb = new CanvasPathBuilder(dev);
            pb.BeginFigure(-7.5f, -3.6f); pb.AddLine(7.5f, -3.6f); pb.AddLine(7.5f, -0.6f);
            pb.AddArc(new Vector2(1.5f, 5.4f), 6, 6, 0, CanvasSweepDirection.Clockwise, CanvasArcSize.Small);
            pb.AddLine(-1.5f, 5.4f);
            pb.AddArc(new Vector2(-7.5f, -0.6f), 6, 6, 0, CanvasSweepDirection.Clockwise, CanvasArcSize.Small);
            pb.EndFigure(CanvasFigureLoop.Closed);
            using var g = CanvasGeometry.CreatePath(pb);
            ds.FillGeometry(g, Colors.White);
            ds.FillRoundedRectangle(-1.4f, 4.6f, 2.8f, 3.6f, 1, 1, Colors.White);
        }
        finally { ds.Transform = t0; }
    }
}
