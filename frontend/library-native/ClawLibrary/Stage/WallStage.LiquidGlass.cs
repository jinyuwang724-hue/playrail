// 液态玻璃面板（12-02 jinyu：首页 UI 换成液态玻璃试试，要 AndroidLiquidGlass 控制中心示例那种效果）。
//   设置 › 外观 › 面板：磨砂（原来的 RwPanel / LiveFrost 路径，原样保留）/ 液态玻璃（这里）。
//   做法和参数照 Kyant0/AndroidLiquidGlass 的 ControlCenterContent + RoundedRectRefractionShader：
//     · 不模糊，只做 vibrancy（饱和度 ×1.5），表面盖 5 % 黑；
//     · 透镜：离边 24dp 的带里，偏移 = (1 − √(1 − x²)) × 48dp（x = 1 − 深度 / 24dp），沿法线往里取样；
//       法线 = 半径取 min(圆角 × 1.5, 短边一半) 的圆角矩形梯度 + 指向中心的纵深分量，再归一；
//     · 高光：0.5dp 描边，白 50 %，强度 = |法线 · 45°|²；没有投影。
//   实现：每块面板的偏移量算成一张位移图（浮点），用 Win2D DisplacementMapEffect → ColorMatrix（饱和度 + 压黑）画进面板大小的面，
//   垫在面板精灵下面（面板精灵本身只剩高光和图标文字）。底图层画一次；在播动态横幅时，动图层每帧（AhFrame）重画，
//   透明度绑动图精灵，和 LiveFrost 一样跟背景同步淡入淡出。
//
//   折射公式改写自 AndroidLiquidGlass（https://github.com/Kyant0/AndroidLiquidGlass），
//   Copyright 2025 Kyant，Apache License 2.0（http://www.apache.org/licenses/LICENSE-2.0）。
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using Windows.UI;
using Colors = Microsoft.UI.Colors;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private bool RwGlass => _prefs.CocoonGlass == 1;
    /// <summary>最近一次画面板时液态玻璃开没开（给静态的字色函数用）。</summary>
    private static bool LgOn;
    /// <summary>正在画的这块玻璃面板上的字色（RwInk 先看它）。</summary>
    private static Color? LgInkOverride;

    // AndroidLiquidGlass ControlCenterContent 的参数（dp；1dp = RwDp 设计单位）
    private const float LgLensHeight = 24, LgLensAmount = 48, LgSaturation = 1.5f, LgDim = 0.05f;
    private const float LgHighlightWidth = 0.5f, LgHighlightAlpha = 0.5f, LgHighlightFalloff = 2f;
    private static readonly Vector2 LgHighlightDir = new(0.70710677f, 0.70710677f);   // 45°

    private sealed class GlassLayer
    {
        public required SpriteVisual Wall, Video;
        public required CompositionSurfaceBrush WallBrush, VideoBrush;
        public CompositionDrawingSurface? WallSurf, VideoSurf;
        public CanvasBitmap? Map;
        public string MapKey = "";
        public float MapScale;
        public (float X, float Y, float W, float H, float R, int Kind) P;
        public float Raster;
        public RwChrome? Rw;
    }

    private readonly Dictionary<SpriteVisual, GlassLayer> _glass = new();

    private static float LgSd(Vector2 q, Vector2 hs, float r)
    {
        var a = Vector2.Abs(q) - (hs - new Vector2(r));
        return Vector2.Max(a, Vector2.Zero).Length() - r + MathF.Min(MathF.Max(a.X, a.Y), 0);
    }

    /// <summary>圆角矩形 SDF 的解析梯度（AndroidLiquidGlass gradSdRoundedRect）。</summary>
    private static Vector2 LgGrad(Vector2 q, Vector2 hs, float r)
    {
        var c = Vector2.Abs(q) - (hs - new Vector2(r));
        var s = new Vector2(q.X < 0 ? -1 : 1, q.Y < 0 ? -1 : 1);
        if (c.X >= 0 || c.Y >= 0)
        {
            var m = Vector2.Max(c, Vector2.Zero);
            return m.LengthSquared() > 1e-10f ? s * Vector2.Normalize(m) : s * new Vector2(c.X >= c.Y ? 1 : 0, c.X >= c.Y ? 0 : 1);
        }
        float gx = c.X >= c.Y ? 1 : 0;
        return s * new Vector2(gx, 1 - gx);
    }

    private static float LgGradRadius(float r, Vector2 hs) => MathF.Min(r * 1.5f, MathF.Min(hs.X, hs.Y));

    /// <summary>面板像素循环里的高光：0.5dp 描边，白 50 % × |法线 · 45°|^2。返回不透明度（预乘白）。</summary>
    private static float LgHighlight(Vector2 q, Vector2 hs, float r, float depth, float R)
    {
        float w = LgHighlightWidth * RwDp;
        float aa = 0.75f / R;
        float t = Math.Clamp((depth - w * 0.5f) / (w * 0.5f + aa), 0, 1);
        float hl = 1 - t * t * (3 - 2 * t);
        if (hl <= 0) return 0;
        var n = LgGrad(q, hs, LgGradRadius(r, hs));
        float it = MathF.Pow(MathF.Abs(Vector2.Dot(n, LgHighlightDir)), LgHighlightFalloff);
        return LgHighlightAlpha * it * hl;
    }

    /// <summary>位移图：每个像素往哪儿取样（像素），编码成 0.5 ± 偏移 / 量程，DisplacementMapEffect 读红 / 绿通道。</summary>
    private void LgEnsureMap(GlassLayer g)
    {
        var p = g.P; float R = g.Raster;
        int w = Math.Max(1, (int)MathF.Ceiling(p.W * R)), h = Math.Max(1, (int)MathF.Ceiling(p.H * R));
        string key = $"{w}x{h}r{p.R}k{p.Kind}@{R}";
        if (g.Map != null && g.MapKey == key) return;
        g.Map?.Dispose();
        var hs = new Vector2(p.W / 2, p.H / 2);
        // 小胶囊（Kind 1：搜索 / 添加 / 排序…）照 AndroidLiquidGlass 的 LiquidButton：透镜 12dp / 24dp，大面板那套在小圆上会整颗变成弹珠
        float lensH = (p.Kind == 1 ? LgLensHeight / 2 : LgLensHeight) * RwDp, amount = (p.Kind == 1 ? LgLensAmount / 2 : LgLensAmount) * RwDp;
        float grR = LgGradRadius(p.R, hs);
        float scale = 2.1f * amount * R;
        var px = new float[w * h * 4];
        for (int j = 0; j < h; j++)
        for (int i = 0; i < w; i++)
        {
            var q = new Vector2((i + 0.5f) / R, (j + 0.5f) / R) - hs;
            float sd = MathF.Min(LgSd(q, hs, p.R), 0);
            Vector2 off = Vector2.Zero;
            if (-sd < lensH)
            {
                float x = 1 + sd / lensH;
                float d = (1 - MathF.Sqrt(MathF.Max(0, 1 - x * x))) * amount;
                var n = LgGrad(q, hs, grR) + (q.LengthSquared() > 1e-8f ? Vector2.Normalize(q) : Vector2.Zero);   // depthEffect
                if (n.LengthSquared() > 1e-8f) n = Vector2.Normalize(n);
                off = -d * n * R;   // 往里取样
            }
            int k = (j * w + i) * 4;
            px[k] = 0.5f + off.X / scale;
            px[k + 1] = 0.5f + off.Y / scale;
            px[k + 2] = 0;
            px[k + 3] = 1;
        }
        var bytes = MemoryMarshal.AsBytes(px.AsSpan()).ToArray();
        g.Map = CanvasBitmap.CreateFromBytes(G.Device, bytes, w, h, Windows.Graphics.DirectX.DirectXPixelFormat.R32G32B32A32Float, 96, CanvasAlphaMode.Ignore);
        g.MapScale = scale;
        g.MapKey = key;
    }

    private static readonly Matrix5x4 LgMatrix = LgVibrancy(LgSaturation, 1 - LgDim);

    /// <summary>AndroidLiquidGlass colorControls(saturation) 的矩阵（亮度权重 .213/.715/.072），再整体 × (1 − 5 %) 压黑。</summary>
    private static Matrix5x4 LgVibrancy(float s, float k)
    {
        float i = 1 - s, r = 0.213f * i, g = 0.715f * i, b = 0.072f * i;
        return new Matrix5x4
        {
            M11 = (r + s) * k, M12 = r * k, M13 = r * k, M14 = 0,
            M21 = g * k, M22 = (g + s) * k, M23 = g * k, M24 = 0,
            M31 = b * k, M32 = b * k, M33 = (b + s) * k, M34 = 0,
            M41 = 0, M42 = 0, M43 = 0, M44 = 1,
            M51 = 0, M52 = 0, M53 = 0, M54 = 0,
        };
    }

    /// <summary>把 src（已经换算到面板像素坐标）经过透镜和 vibrancy 画进面板大小的面，裁成圆角。</summary>
    private void LgRender(GlassLayer g, ref CompositionDrawingSurface? surf, ICanvasImage src)
    {
        LgEnsureMap(g);
        var p = g.P; float R = g.Raster;
        int w = Math.Max(1, (int)MathF.Ceiling(p.W * R)), h = Math.Max(1, (int)MathF.Ceiling(p.H * R));
        if (surf == null || (int)surf.Size.Width != w || (int)surf.Size.Height != h) { surf?.Dispose(); surf = G.Surface(w, h); }
        using var ds = CanvasComposition.CreateDrawingSession(surf);
        ds.Clear(Colors.Transparent);
        using var disp = new DisplacementMapEffect
        {
            Source = src, Displacement = g.Map, Amount = g.MapScale,
            XChannelSelect = EffectChannelSelect.Red, YChannelSelect = EffectChannelSelect.Green,
        };
        using var cm = new ColorMatrixEffect { Source = disp, ColorMatrix = LgMatrix, ClampOutput = true };
        using var geo = CanvasGeometry.CreateRoundedRectangle(ds, 0, 0, p.W * R, p.H * R, p.R * R, p.R * R);
        using (ds.CreateLayer(1f, geo)) ds.DrawImage(cm);
    }

    private void LgRenderWall(GlassLayer g)
    {
        if (g.Rw?.Sharp is not { } sharp) return;
        var p = g.P; float R = g.Raster;
        using var src = new Transform2DEffect { Source = sharp, TransformMatrix = Matrix3x2.CreateTranslation(-p.X * R, -p.Y * R) };
        LgRender(g, ref g.WallSurf, src);
        g.WallBrush.Surface = g.WallSurf;
    }

    private void LgRenderVideo(GlassLayer g, AhState ah)
    {
        if (ah.Frame == null) return;
        var p = g.P; float R = g.Raster;
        float vw = ah.VSize.X, vh = ah.VSize.Y;
        float k = MathF.Max(CsW / vw, CsH * 0.9f / vh);   // 和 AhFrame 同一套几何
        using var src = new Transform2DEffect
        {
            Source = ah.Frame,
            TransformMatrix = Matrix3x2.CreateScale(k * R) * Matrix3x2.CreateTranslation(((CsW - vw * k) / 2 - p.X) * R, -p.Y * R),
        };
        LgRender(g, ref g.VideoSurf, src);
        g.VideoBrush.Surface = g.VideoSurf;
    }

    /// <summary>RwPanel 画完一块面板后调：液态玻璃开着就在它下面垫底图层（+ 在播动图时的动图层），关着就藏起来。</summary>
    private void GlassSync(SpriteVisual panel, (float X, float Y, float W, float H, float R, int Kind) p, float raster, RwChrome rw)
    {
        _glass.TryGetValue(panel, out var g);
        if (!RwGlass || panel.Parent is not ContainerVisual host || rw.Sharp == null)
        {
            if (g != null) { g.Wall.IsVisible = false; g.Video.IsVisible = false; }
            return;
        }
        try
        {
            if (g == null)
            {
                var wb = G.C.CreateSurfaceBrush(); wb.Stretch = CompositionStretch.Fill;
                var vb = G.C.CreateSurfaceBrush(); vb.Stretch = CompositionStretch.Fill;
                g = new GlassLayer { Wall = G.Sprite(wb, relative: false), Video = G.Sprite(vb, relative: false), WallBrush = wb, VideoBrush = vb };
                _glass[panel] = g;
            }
            foreach (var v in new[] { g.Wall, g.Video })
                if (v.Parent != host) (v.Parent as ContainerVisual)?.Children.Remove(v);
            if (g.Video.Parent == null) host.Children.InsertBelow(g.Video, panel);
            if (g.Wall.Parent == null) host.Children.InsertBelow(g.Wall, g.Video);
            g.P = p; g.Raster = raster; g.Rw = rw;
            LgRenderWall(g);
            bool live = RwLive(rw) && _ah is { Frame: not null };
            if (live) LgRenderVideo(g, _ah!);

            var d = new Vector3(p.X, p.Y, 0) - panel.Offset;
            foreach (var v in new[] { g.Wall, g.Video })
            {
                v.Size = new Vector2(p.W, p.H);
                var off = G.C.CreateExpressionAnimation("s.Offset + d");
                off.SetReferenceParameter("s", panel);
                off.SetVector3Parameter("d", d);
                v.StartAnimation("Offset", off);
            }
            g.Wall.IsVisible = true;
            var op = G.C.CreateExpressionAnimation("s.Opacity");
            op.SetReferenceParameter("s", panel);
            g.Wall.StartAnimation("Opacity", op);
            g.Video.IsVisible = live;
            if (live)
            {
                var opv = G.C.CreateExpressionAnimation("s.Opacity * h.Opacity");
                opv.SetReferenceParameter("s", panel);
                opv.SetReferenceParameter("h", _ah!.Sprite);
                g.Video.StartAnimation("Opacity", opv);
            }
        }
        catch (Exception ex) { Log.Warn($"liquid glass: {ex.Message}"); if (g != null) { g.Wall.IsVisible = false; g.Video.IsVisible = false; } }
    }

    /// <summary>动态横幅每来一帧（AhFrame，UI 线程）：把在显示的动图层重画一遍。</summary>
    private void GlassVideoFrame(AhState ah)
    {
        if (_glass.Count == 0 || !RwGlass) return;
        foreach (var g in _glass.Values)
        {
            if (!g.Video.IsVisible || g.Rw is not { Disposed: false } rw || !ReferenceEquals(ah.Page.Rw, rw)) continue;
            try { LgRenderVideo(g, ah); }
            catch (Exception ex) { Log.Warn($"liquid glass frame: {ex.Message}"); g.Video.IsVisible = false; }
        }
    }

    /// <summary>页面拆掉时把垫在下面的玻璃层一起拆。</summary>
    private void GlassDropUnder(ContainerVisual root)
    {
        foreach (var (panel, g) in _glass.ToList())
        {
            if (panel.Parent != null && !IsUnder(panel, root)) continue;
            try
            {
                foreach (var v in new[] { g.Wall, g.Video }) { (v.Parent as ContainerVisual)?.Children.Remove(v); v.Dispose(); }
                g.WallSurf?.Dispose(); g.VideoSurf?.Dispose(); g.Map?.Dispose();
            }
            catch (ObjectDisposedException) { }
            _glass.Remove(panel);
        }
        static bool IsUnder(Visual v, ContainerVisual r) { for (var p = v.Parent; p != null; p = p.Parent) if (p == r) return true; return false; }
    }

    /// <summary>
    /// 玻璃上的字色（AndroidLiquidGlass AdaptiveLuminance 示例的规则）：面板背后的平均亮度 &gt; 0.5 用黑字，否则白字。
    /// 玻璃几乎全透明，固定一种字色在亮 / 暗背景上总有一边看不清。
    /// </summary>
    private static (Color Ink, bool Shadow) LgInk(RwChrome rw, float x, float y, float w, float h, float R)
    {
        var dark = (Color.FromArgb(255, 0x1E, 0x1E, 0x24), false);
        var light = (Color.FromArgb(255, 0xF6, 0xF7, 0xFA), false);
        try
        {
            if (rw.Sharp == null) return light;
            int x0 = Math.Max(0, (int)(x * R)), y0 = Math.Max(0, (int)(y * R));
            int pw = Math.Min((int)rw.Sharp.SizeInPixels.Width - x0, (int)(w * R));
            int ph = Math.Min((int)rw.Sharp.SizeInPixels.Height - y0, (int)(h * R));
            if (pw <= 0 || ph <= 0) return light;
            var px = rw.Sharp.GetPixelBytes(x0, y0, pw, ph);
            double sum = 0; int n = 0;
            for (int i = 0; i < px.Length; i += 4 * 7) { sum += (0.2126 * px[i + 2] + 0.7152 * px[i + 1] + 0.0722 * px[i]) / 255; n++; }
            return n > 0 && sum / n > 0.5 ? dark : light;
        }
        catch { return light; }
    }
}
