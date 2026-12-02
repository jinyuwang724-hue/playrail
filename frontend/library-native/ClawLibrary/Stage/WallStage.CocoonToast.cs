// 没有 Cocoon 页面开着时的提示（首页、游戏库、启动画面……）：和页面里同一颗白胶囊（CpToast），
// 画在最上层（_top，控制中心和墙之上）底部居中，上浮淡入，2.4 s 后淡出。
// 12-02 jinyu：旧版通知提示框（agent show_notice → ClawInput --notice 的系统通知条、手柄 / 桌面模式切换 OSD、
// 充电提示）全部删掉，一个不留；游戏库里所有提示都走这里或页面里的胶囊。
using System.Numerics;
using ClawLibrary.Engine;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using Windows.UI;
using Colors = Microsoft.UI.Colors;
using Rect = Windows.Foundation.Rect;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private ContainerVisual? _gtRoot;
    private SpriteVisual? _gt;
    private CompositionDrawingSurface? _gtS;
    private int _gtGen;

    private void GlobalToast(string text)
    {
        if (_top == null) return;
        if (_gtRoot == null || _gt == null)
        {
            _gtRoot = G.Container(relative: false);
            _gt = G.Sprite(G.C.CreateSurfaceBrush(), relative: false);
            _gt.Opacity = 0;
            _gtRoot.Children.InsertAtTop(_gt);
        }
        // 每次都放到最上面：控制中心、启动画面后加进 _top 的层不会盖住它
        if (_gtRoot.Parent is ContainerVisual p) p.Children.Remove(_gtRoot);
        _top.Children.InsertAtTop(_gtRoot);
        float k = CsK;
        _gtRoot.Scale = new Vector3(k, k, 1);
        _gtRoot.Offset = new Vector3((float)(View.Width - CsW * k) / 2, (float)(View.Height - CsH * k) / 2, 0);

        float R = CsRaster, h = 84, pad = 30;
        float tw;
        using (var f0 = new CanvasTextFormat { FontFamily = RmFont(text), FontSize = 30, FontWeight = RsWt(text, 500), WordWrapping = CanvasWordWrapping.NoWrap })
        using (var l0 = new CanvasTextLayout(G.Device, text, f0, 1400, 100)) tw = (float)l0.LayoutBounds.Width;
        float w = Math.Min(1500, tw + 130), x = CsW / 2 - w / 2, y = CpBottom - h - 30;
        string kind = NoticeKind(text);
        using (var ds = CanvasComposition.CreateDrawingSession(CpSurf(ref _gtS, _gt, x - pad, y - pad, w + pad * 2, h + pad * 2)))
        {
            ds.Clear(Colors.Transparent);
            ds.Transform = Matrix3x2.CreateTranslation(pad - x, pad - y) * Matrix3x2.CreateScale(R);
            ds.Antialiasing = CanvasAntialiasing.Antialiased;
            CpCard(ds, x, y, w, h, null, h / 2);
            var c1 = kind == "error" ? Color.FromArgb(255, 0xFF, 0x7A, 0x84) : kind == "warning" ? Color.FromArgb(255, 0xFF, 0xC1, 0x6B) : RwC1;
            var c2 = kind == "error" ? RmRed : kind == "warning" ? Color.FromArgb(255, 0xF0, 0x8A, 0x24) : RwC2;
            using (var br = new CanvasLinearGradientBrush(ds.Device, c1, c2) { StartPoint = new Vector2(x + 26, y + 22), EndPoint = new Vector2(x + 66, y + 62) })
                ds.FillCircle(x + 46, y + h / 2, 18, br);
            ds.FillCircle(x + 46, y + h / 2, 6, Color.FromArgb(255, 0xFA, 0xFA, 0xFA));
            using var f = new CanvasTextFormat { FontFamily = RmFont(text), FontSize = 30, FontWeight = RsWt(text, 500), VerticalAlignment = CanvasVerticalAlignment.Center, WordWrapping = CanvasWordWrapping.NoWrap, TrimmingGranularity = CanvasTextTrimmingGranularity.Character, TrimmingSign = CanvasTrimmingSign.Ellipsis };
            ds.DrawText(text, new Rect(x + 84, y, w - 110, h), RmInk, f);
        }
        int gen = ++_gtGen;
        var sprite = _gt;
        var home = sprite.Offset;
        sprite.StopAnimation("Opacity");
        if (Reduced) sprite.Opacity = 1;
        else
        {
            sprite.Offset = home + new Vector3(0, 24, 0);
            sprite.StartAnimation("Offset", CsV3(home, 220, new Bezier(0.2f, 0.8f, 0.2f, 1f)));
            sprite.StartAnimation("Opacity", CsS(1, 160, Bezier.EaseOut));
        }
        After(2400, () => { if (_gtGen == gen) sprite.StartAnimation("Opacity", CsS(0, 220, Bezier.EaseOut)); });
    }
}
