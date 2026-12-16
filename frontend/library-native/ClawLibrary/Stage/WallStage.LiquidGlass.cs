// 液态玻璃面板（12-02 jinyu：首页 UI 换成液态玻璃试试，要 AndroidLiquidGlass 控制中心示例那种效果）。
//   设置 › 外观 › 面板：磨砂（原来的 RwPanel / LiveFrost 路径，原样保留）/ 液态玻璃（这里）。
//   做法和参数照 Kyant0/AndroidLiquidGlass 的 ControlCenterContent + RoundedRectRefractionShader：
//     · 12-03 改成玻璃游乐场那组：模糊 2dp，透镜带宽 = 短边一半 × 0.2、折射量 = 短边 × 0.2，色散 0.3；vibrancy（饱和度 ×1.5），表面盖 5 % 黑；
//     · 透镜：离边 h 的带里，偏移 = (1 − √(1 − x²)) × 折射量（x = 1 − 深度 / h），沿法线往里取样；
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

    // 12-03 jinyu 定的参数（照 AndroidLiquidGlass 玻璃游乐场的滑块）：模糊 2dp，折射带宽 0.2（× 短边一半），折射量 0.2（× 短边），色散 0.3，
    // 圆角照设计稿不变；其余沿用控制中心款：饱和度 1.5、盖 5 % 黑、0.5dp 45° 高光、无投影。
    private const float LgBlurPlusDp = 2;
    private const float LgBlurDp = 2, LgLensHeightFrac = 0.2f, LgLensAmountFrac = 0.2f, LgDispersion = 0.3f, LgSaturation = 1.5f, LgDim = 0.05f;
    private const float LgHighlightWidth = 0.5f, LgHighlightAlpha = 0.5f, LgHighlightFalloff = 2f;
    private static readonly Vector2 LgHighlightDir = new(0.70710677f, 0.70710677f);   // 45°

    private sealed class GlassLayer
    {
        public required SpriteVisual Wall, Video;
        public required CompositionSurfaceBrush WallBrush, VideoBrush;
        public CompositionDrawingSurface? WallSurf, VideoSurf;
        /// <summary>正在淡出的旧玻璃底图（LgFadeOut）；面板内容换了要立刻拆掉。</summary>
        public SpriteVisual? Fading;
        /// <summary>面板所在容器到屏幕的位移（GlassSync 的 at）：烘图版取壁纸、算背后亮度时加上。</summary>
        public Vector2 At;
        /// <summary>12-11 右上快捷面板：实时取画面的根换成整页（含卡片和顶栏，不含面板自己）；透镜按顶栏胶囊的短边算（0 = 按自己的短边）。</summary>
        public Visual? Src;
        public float LensMin;
        /// <summary>12-12 在全局模糊之外再加的模糊（dp），快捷面板用。</summary>
        public float ExtraBlur;
        public CanvasBitmap? Map, MapR, MapB;   // 中间 / 红 / 蓝通道各一张（色散：红蓝往两边错开取样）
        public string MapKey = "";
        public float MapScale;
        public (float X, float Y, float W, float H, float R, int Kind) P;
        public float Raster;
        public RwChrome? Rw;
        /// <summary>面板背后的平均亮度（0–1，sRGB 亮度权重），亮度自适应用。</summary>
        public float Lum = 0.5f;
        /// <summary>动图层用的亮度：每隔几帧按动图画面重取，再平滑过去（AndroidLiquidGlass 是 1 秒动画）。</summary>
        public float LumV = -1, LumVTarget = 0.5f;
        /// <summary>面板背后的平均彩度（max − min，0–1）：背景本来就很艳时玻璃少加饱和（12-03 P3R 电光蓝面板刺眼）。</summary>
        public float Chroma, ChromaV = -1;
        /// <summary>字色现在是不是深色（带回差，避免在 0.5 附近来回跳）。</summary>
        public bool InkDark;
        /// <summary>实时玻璃（12-04）：每帧从背景层取画面，合成器里做折射；有它时底图层 / 动图层不显示。</summary>
        public GlassLive? Live;
    }

    /// <summary>播动态横幅时每块玻璃按画面定的字色（键 = 面板矩形），LgInk 先看这里；不在播就清掉。</summary>
    private static readonly Dictionary<(int, int, int, int), bool> LgLiveInk = new();
    private static (int, int, int, int) LgKey(float x, float y, float w, float h) => ((int)MathF.Round(x), (int)MathF.Round(y), (int)MathF.Round(w), (int)MathF.Round(h));
    private CanvasRenderTarget? _lgLumRt;
    private long _lgLumAt, _lgFrameAt;
    private const int LgLumDiv = 20;   // 取亮度用的缩小图：设计尺寸 / 20（96 × 60）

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


    /// <summary>
    /// 12-03 jinyu「白底上也要有液态玻璃的质感」（苹果 / AndroidLiquidGlass 的做法：纯白底没东西可折射，玻璃靠边缘光影认出来）：
    /// 面板背后越亮，字和图标的淡阴影越重（0 = 暗底，不加）。边缘照旧只有那条细白高光——12-03 jinyu 试过白底加亮带 / 投影，嫌边框粗、不锐利，撤了。
    /// </summary>
    private static float LgBright(RwChrome rw, float x, float y, float w, float h, float R)
    {
        float t = Math.Clamp((LgLum(rw, x, y, w, h, R) - 0.45f) / 0.4f, 0, 1);
        return t * t * (3 - 2 * t);
    }
    /// <summary>位移图：每个像素往哪儿取样（像素），编码成 0.5 ± 偏移 / 量程，DisplacementMapEffect 读红 / 绿通道。</summary>
    private void LgEnsureMap(GlassLayer g)
    {
        var p = g.P; float R = g.Raster;
        int w = Math.Max(1, (int)MathF.Ceiling(p.W * R)), h = Math.Max(1, (int)MathF.Ceiling(p.H * R));
        string key = $"{w}x{h}r{p.R}k{p.Kind}@{R}";
        if (g.Map != null && g.MapKey == key) return;
        g.Map?.Dispose(); g.MapR?.Dispose(); g.MapB?.Dispose();
        var hs = new Vector2(p.W / 2, p.H / 2);
        // 透镜按元素短边算（游乐场的做法）：大面板、小胶囊弯的比例一样
        float mn = MathF.Min(p.W, p.H);
        float lensH = LgLensHeightFrac * mn / 2, amount = LgLensAmountFrac * mn;
        float grR = LgGradRadius(p.R, hs);
        float scale = 2.1f * amount * R;
        var px = new float[w * h * 4];
        var pr = new float[w * h * 4];
        var pb = new float[w * h * 4];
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
            // 色散：AndroidLiquidGlass 的 7 段光谱取样，强度 ∝ x·y / (hx·hy)（越靠四角越强）；这里折成红 +0.6、蓝 −0.6 两次错位取样
            var dsp = LgDispersion * off * (q.X * q.Y / (hs.X * hs.Y)) * 0.6f;
            int k = (j * w + i) * 4;
            void Put(float[] a, Vector2 o) { a[k] = 0.5f + o.X / scale; a[k + 1] = 0.5f + o.Y / scale; a[k + 2] = 0; a[k + 3] = 1; }
            Put(px, off); Put(pr, off + dsp); Put(pb, off - dsp);
        }
        CanvasBitmap Bmp(float[] a) => CanvasBitmap.CreateFromBytes(G.Device, MemoryMarshal.AsBytes(a.AsSpan()).ToArray(), w, h, Windows.Graphics.DirectX.DirectXPixelFormat.R32G32B32A32Float, 96, CanvasAlphaMode.Ignore);
        g.Map = Bmp(px); g.MapR = Bmp(pr); g.MapB = Bmp(pb);
        g.MapScale = scale;
        g.MapKey = key;
    }

    /// <summary>
    /// 亮度自适应（12-03 jinyu，照 AndroidLiquidGlass AdaptiveLuminanceGlassContent）：背后平均亮度 L，l = sign(2L−1)·(2L−1)²；
    ///   背景亮：亮度 +lerp(0.1, 0.5, l)、对比度 lerp(1, 0, l)、模糊加到 2 倍 —— 玻璃变成乳白，配黑字；
    ///   背景暗：亮度 lerp(0.1, −0.2, −l)、对比度不变、模糊减到 1/4 —— 玻璃略压暗，配白字。
    ///   原版模糊是 8dp → 16 / 2dp，这里按同样的倍数套在 2dp 上。
    /// </summary>
    private static (float Brightness, float Contrast, float BlurDp) LgAdapt(float L)
    {
        float l = 2 * L - 1; l = MathF.Sign(l) * l * l;
        static float Lerp(float a, float b, float t) => a + (b - a) * t;
        // 12-03 jinyu：亮底上不再加模糊、压对比（那样就是一块毛玻璃）——苹果的做法是玻璃照样透明，靠边缘的光影（RwPanel 里的 LgBright 部分）认出形状
        // 12-04 jinyu「暗底上玻璃压成一块黑」：照苹果 HIG（Clear 玻璃底下够暗就不加压暗层；浅字在暗底上本来就够对比）——
        // 暗底不再往下压（原来 lerp(0.1, −0.2) 在亮度 0.05 时把玻璃压到纯黑），只留一点点提亮，让玻璃比背景略亮一层、和背景分得开
        // 12-11 jinyu「全局的液态玻璃面板容器都 +2 模糊」：所有玻璃在原来的基础上再加 LgBlurPlusDp
        return l > 0 ? (Lerp(0.1f, 0.03f, l), 1, LgBlurDp + LgBlurPlusDp)
                     : (Lerp(0.1f, 0.035f, -l), 1, LgBlurDp * Lerp(1, 0.25f, -l) + LgBlurPlusDp);
    }

    /// <summary>首页玻璃盖在一块纯色上的颜色（纯色没东西可折射，只剩 LgColor 的调色：亮度自适应 + 饱和 1.5 + 压黑 5 %）。</summary>
    private static Color LgOnSolid(Color c)
    {
        float r = c.R / 255f, g = c.G / 255f, b = c.B / 255f;
        float L = 0.2126f * r + 0.7152f * g + 0.0722f * b;
        var (br, ct, _) = LgAdapt(L);
        float k = ct * (1 - LgDim), off = (0.5f - 0.5f * ct + br) * (1 - LgDim);
        // 饱和 1.5（亮度权重 .213/.715/.072）
        float Sat(float ch) => L + (ch - L) * LgSaturation;
        byte O(float ch) => (byte)Math.Clamp((Sat(ch) * k + off) * 255 + 0.5f, 0, 255);
        return Color.FromArgb(255, O(r), O(g), O(b));
    }

    /// <summary>colorControls(brightness, contrast, saturation 1.5)，再整体 × (1 − 5 %) 压黑。</summary>
    private static Matrix5x4 LgColor(float L, float chroma = 0)
    {
        var (br, ct, _) = LgAdapt(L);
        // 背景彩度高（饱和的纯色大块）时饱和增强从 1.5 收到 1.0
        float t = Math.Clamp((chroma - 0.25f) / 0.35f, 0, 1); t = t * t * (3 - 2 * t);
        var m = LgVibrancy(LgSaturation + (1 - LgSaturation) * t, ct * (1 - LgDim));
        float off = (0.5f - 0.5f * ct + br) * (1 - LgDim);
        m.M51 = off; m.M52 = off; m.M53 = off;
        return m;
    }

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
    private void LgRender(GlassLayer g, ref CompositionDrawingSurface? surf, ICanvasImage src, float lum, float chroma)
    {
        LgEnsureMap(g);
        var p = g.P; float R = g.Raster;
        int w = Math.Max(1, (int)MathF.Ceiling(p.W * R)), h = Math.Max(1, (int)MathF.Ceiling(p.H * R));
        if (surf == null || (int)surf.Size.Width != w || (int)surf.Size.Height != h) { surf?.Dispose(); surf = G.Surface(w, h); }
        using var ds = CanvasComposition.CreateDrawingSession(surf);
        ds.Clear(Colors.Transparent);
        // 模糊 2dp → 透镜（红 / 绿 / 蓝各取一次，色散）→ 拼回三通道 → vibrancy + 压黑
        using var blur = new GaussianBlurEffect { Source = src, BlurAmount = LgAdapt(lum).BlurDp * RwDp * R, BorderMode = EffectBorderMode.Hard, Optimization = EffectOptimization.Balanced };
        DisplacementMapEffect Disp(CanvasBitmap? m) => new() { Source = blur, Displacement = m, Amount = g.MapScale, XChannelSelect = EffectChannelSelect.Red, YChannelSelect = EffectChannelSelect.Green };
        static Matrix5x4 Only(int c) => new() { M11 = c == 0 ? 1 : 0, M22 = c == 1 ? 1 : 0, M33 = c == 2 ? 1 : 0, M44 = 1 };
        using var dR = Disp(g.MapR); using var dG = Disp(g.Map); using var dB = Disp(g.MapB);
        using var cR = new ColorMatrixEffect { Source = dR, ColorMatrix = Only(0), AlphaMode = CanvasAlphaMode.Straight };
        using var cG = new ColorMatrixEffect { Source = dG, ColorMatrix = Only(1), AlphaMode = CanvasAlphaMode.Straight };
        using var cB = new ColorMatrixEffect { Source = dB, ColorMatrix = Only(2), AlphaMode = CanvasAlphaMode.Straight };
        using var rg = new ArithmeticCompositeEffect { Source1 = cR, Source2 = cG, MultiplyAmount = 0, Source1Amount = 1, Source2Amount = 1, Offset = 0, ClampOutput = true };
        using var rgb = new ArithmeticCompositeEffect { Source1 = rg, Source2 = cB, MultiplyAmount = 0, Source1Amount = 1, Source2Amount = 1, Offset = 0, ClampOutput = true };
        using var cm = new ColorMatrixEffect { Source = rgb, ColorMatrix = LgColor(lum, chroma), ClampOutput = true };
        using var geo = CanvasGeometry.CreateRoundedRectangle(ds, 0, 0, p.W * R, p.H * R, p.R * R, p.R * R);
        using (ds.CreateLayer(1f, geo))
        {
            ds.DrawImage(cm);
            // 整页统一字色：跟字色对不上的面板盖一层白 / 黑，补到够对比
            if (ReferenceEquals(LgPageRw, g.Rw) && LgTintFor(lum, LgPageDark) is var a && a > 0.01f)
                ds.FillRectangle(0, 0, p.W * R, p.H * R, LgPageDark ? Color.FromArgb((byte)(a * 255), 255, 255, 255) : Color.FromArgb((byte)(a * 255), 0, 0, 0));
        }
    }

    private void LgRenderWall(GlassLayer g)
    {
        if (g.Rw?.Sharp is not { } sharp) return;
        var p = g.P; float R = g.Raster;
        using var src = new Transform2DEffect { Source = sharp, TransformMatrix = Matrix3x2.CreateTranslation(-(p.X + g.At.X) * R, -(p.Y + g.At.Y) * R) };
        LgRender(g, ref g.WallSurf, src, g.Lum, g.Chroma);
        g.WallBrush.Surface = g.WallSurf;
    }

    private void LgRenderVideo(GlassLayer g, AhState ah)
    {
        if (ah.Frame == null) return;
        var p = g.P; float R = g.Raster;
        float vw = ah.VSize.X, vh = ah.VSize.Y;
        float k = MathF.Max(CsW / vw, CsH * RwHeroFill / vh);   // 和 AhFrame 同一套几何
        using var src = new Transform2DEffect
        {
            Source = ah.Frame,
            TransformMatrix = Matrix3x2.CreateScale(k * R) * Matrix3x2.CreateTranslation(((CsW - vw * k) / 2 - p.X - g.At.X) * R, -(p.Y + g.At.Y) * R),
        };
        LgRender(g, ref g.VideoSurf, src, g.LumV >= 0 ? g.LumV : g.Lum, g.ChromaV >= 0 ? g.ChromaV : g.Chroma);
        g.VideoBrush.Surface = g.VideoSurf;
    }

    internal static long LgSyncTicks;

    /// <summary>RwPanel 画完一块面板后调：液态玻璃开着就在它下面垫底图层（+ 在播动图时的动图层），关着就藏起来。</summary>
    private void GlassSync(SpriteVisual panel, (float X, float Y, float W, float H, float R, int Kind) p, float raster, RwChrome rw, Vector2 at = default, Visual? src = null, float lensMin = 0, SpriteVisual? lumFrom = null, float extraBlur = 0)
    {
        _glass.TryGetValue(panel, out var g);
        if (g != null) { g.Src = src; g.LensMin = lensMin; g.ExtraBlur = extraBlur; }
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
                g = new GlassLayer { Wall = G.Sprite(wb, relative: false), Video = G.Sprite(vb, relative: false), WallBrush = wb, VideoBrush = vb, Src = src, LensMin = lensMin, ExtraBlur = extraBlur };
                _glass[panel] = g;
            }
            foreach (var v in new[] { g.Wall, g.Video })
                if (v.Parent != host) (v.Parent as ContainerVisual)?.Children.Remove(v);
            if (g.Video.Parent == null) host.Children.InsertBelow(g.Video, panel);
            if (g.Wall.Parent == null) host.Children.InsertBelow(g.Wall, g.Video);
            g.P = p; g.Raster = raster; g.Rw = rw; g.At = at;
            g.Lum = LgLum(rw, p.X + at.X, p.Y + at.Y, p.W, p.H, raster, out g.Chroma);
            // 12-11 快捷面板是右顶栏胶囊长出来的同一块玻璃：亮度、彩度（决定压暗 / 饱和 / 模糊 / 补对比那层）直接用胶囊的
            if (lumFrom != null && _glass.TryGetValue(lumFrom, out var lf)) { g.Lum = lf.Lum; g.Chroma = lf.Chroma; }
            // 12-03 jinyu「切换时容器背景会闪黑一下」：背景是 360 ms 淡入换的，玻璃底图层却一下就换成新背景（新背景暗处就是一块黑）。
            // 背景在淡入换的时候，旧的玻璃底图留在上面跟着同样的曲线淡出。
            CompositionDrawingSurface? oldSurf = null;
            if (g.Fading is { } fading) { g.Fading = null; try { fading.Opacity = 0; fading.StopAnimation("Opacity"); fading.IsVisible = false; } catch (ObjectDisposedException) { } }
            long since = Environment.TickCount64 - _rwWallFadeAt;
            if (_rwWallFadeAt != 0 && since < 300 && !Reduced && panel.Opacity > 0.05f && g.WallSurf != null && g.Wall.IsVisible && ReferenceEquals(g.Rw, rw))
            { oldSurf = g.WallSurf; g.WallSurf = null; }
            bool live = RwLive(rw) && _ah is { Frame: not null };
            if (!live) { g.LumV = -1; g.ChromaV = -1; LgLiveInk.Remove(LgKey(p.X, p.Y, p.W, p.H)); }
            else if (g.LumV < 0) { g.LumV = g.LumVTarget = g.Lum; g.InkDark = g.Lum > 0.5f; }
            if (LgLiveOn)
            {
                oldSurf?.Dispose();
                long lt0 = System.Diagnostics.Stopwatch.GetTimestamp();
                LgSyncLive(g, panel, host, rw);
                LgSyncTicks += System.Diagnostics.Stopwatch.GetTimestamp() - lt0;
                g.Wall.IsVisible = false; g.Video.IsVisible = false;
                return;
            }
            if (g.Live != null) LgDropLive(g);
            LgRenderWall(g);
            if (oldSurf != null) LgFadeOut(g, panel, host, oldSurf, 360 - (int)since);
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
        catch (Exception ex) { Log.Warn($"liquid glass: {ex.Message}"); if (g != null) { g.Wall.IsVisible = false; g.Video.IsVisible = false; if (g.Live != null) g.Live.Root.IsVisible = false; } }
    }

    /// <summary>旧的玻璃底图盖在新的上面（动图层下面），和背景同一条曲线淡出，淡完拆掉。</summary>
    private void LgFadeOut(GlassLayer g, SpriteVisual panel, ContainerVisual host, CompositionDrawingSurface oldSurf, int ms)
    {
        var b = G.C.CreateSurfaceBrush(oldSurf); b.Stretch = CompositionStretch.Fill;
        var s = G.Sprite(b, relative: false);
        s.Size = new Vector2(g.P.W, g.P.H);
        var off = G.C.CreateExpressionAnimation("p.Offset + d");
        off.SetReferenceParameter("p", panel);
        off.SetVector3Parameter("d", new Vector3(g.P.X, g.P.Y, 0) - panel.Offset);
        s.StartAnimation("Offset", off);
        host.Children.InsertAbove(s, g.Wall);
        g.Fading = s;
        // 不透明度 = 面板的 × 淡出量（面板自己在淡入淡出时也跟着）；淡出量用和背景淡入同一条曲线
        var ps = G.C.CreatePropertySet();
        ps.InsertScalar("f", 1);
        var op = G.C.CreateExpressionAnimation("p.Opacity * ps.f");
        op.SetReferenceParameter("p", panel);
        op.SetReferenceParameter("ps", ps);
        s.StartAnimation("Opacity", op);
        ps.StartAnimation("f", CsS(0, Math.Max(60, ms), ClawLibrary.Engine.Bezier.EaseOut));
        After(Math.Max(60, ms) + 40, () => { if (ReferenceEquals(g.Fading, s)) g.Fading = null; try { host.Children.Remove(s); s.Dispose(); b.Dispose(); ps.Dispose(); oldSurf.Dispose(); } catch (ObjectDisposedException) { } });
    }

    /// <summary>动图第一帧出来：这一页的玻璃都挂上动图层（不重画面板图）。</summary>
    private void GlassGoLive(RwChrome rw, AhState ah)
    {
        foreach (var (panel, g) in _glass)
        {
            if (!ReferenceEquals(g.Rw, rw) || !(g.Wall.IsVisible || g.Live is { Root.IsVisible: true })) continue;
            try
            {
                if (g.LumV < 0) { g.LumV = g.LumVTarget = g.Lum; g.InkDark = g.Lum > 0.5f; }
                LgLiveInk[LgKey(g.P.X, g.P.Y, g.P.W, g.P.H)] = g.InkDark;
                if (g.Live != null) continue;   // 实时玻璃：动图本身就在背景层里，取画面时自然带上
                LgRenderVideo(g, ah);
                var opv = G.C.CreateExpressionAnimation("s.Opacity * h.Opacity");
                opv.SetReferenceParameter("s", panel);
                opv.SetReferenceParameter("h", ah.Sprite);
                g.Video.StartAnimation("Opacity", opv);
                g.Video.IsVisible = true;
            }
            catch (Exception ex) { Log.Warn($"liquid glass live: {ex.Message}"); g.Video.IsVisible = false; }
        }
    }


    // 12-03 jinyu「某个 UI 是黑字、另一个是白字，不统一」：整页的玻璃面板统一用一种字色，背景跟字色对不上的面板由玻璃自己压暗补对比。
    // 12-03 jinyu「图标是白边、别的元素是黑的，还是不统一」：首页图标（主页 / Steam / 文件夹 / Wi-Fi / 电量）本身是白描边彩色贴纸，
    // 深字永远跟它们对不上——字色固定成浅色，亮背景上由玻璃压暗补对比（visionOS 的做法），不再按背景切深 / 浅。
    private static RwChrome? LgPageRw;
    private static bool LgPageDark;
    private const float LgInkDarkMin = 0.6f, LgInkLightMax = 0.4f, LgTintMax = 0.12f;   // 最多只垫 12 % 暗（再多白底上就是一块灰板）；可读性靠字的阴影

    /// <summary>玻璃调色后大致的亮度（LgColor 的亮度 / 对比 / 压黑）。</summary>
    private static float LgOutLum(float L)
    {
        var (br, ct, _) = LgAdapt(L);
        return Math.Clamp((ct * (L - 0.5f) + 0.5f + br) * (1 - LgDim), 0, 1);
    }

    /// <summary>这块玻璃要配 深字（dark）/ 浅字 时，需要盖多少白 / 黑（0–1）才够对比。</summary>
    private static float LgTintFor(float L, bool dark)
    {
        float o = LgOutLum(L);
        float a = dark ? (o < LgInkDarkMin ? (LgInkDarkMin - o) / (1 - o) : 0) : (o > LgInkLightMax ? 1 - LgInkLightMax / o : 0);
        return Math.Min(a, LgTintMax);
    }

    /// <summary>定整页字色（现在固定浅字）；第一次定返回 true。</summary>
    private bool LgDecidePage(RwChrome rw, CsPage page)
    {
        if (!RwGlass || rw.Sharp == null) return false;
        bool changed = !ReferenceEquals(LgPageRw, rw) || LgPageDark;
        LgPageRw = rw; LgPageDark = false;
        return changed;
    }

    /// <summary>换了背景：前一张动图的实时字色 / 亮度作废，面板按新背景的静态亮度重新选字色（新动图起播后再接着实时取）。</summary>
    private void GlassResetLive(RwChrome rw)
    {
        foreach (var g in _glass.Values)
        {
            if (!ReferenceEquals(g.Rw, rw)) continue;
            LgLiveInk.Remove(LgKey(g.P.X, g.P.Y, g.P.W, g.P.H));
            g.LumV = -1; g.ChromaV = -1;
        }
        if (ReferenceEquals(LgPageRw, rw)) LgPageRw = null;   // 新背景重新定整页字色（不带回差）
    }

    /// <summary>动图停了：藏起动图层；整页字色按静态底图重新定，变了才重画面板。</summary>
    private void GlassGoStatic(RwChrome rw, CsPage page)
    {
        foreach (var g in _glass.Values)
        {
            if (!ReferenceEquals(g.Rw, rw)) continue;
            g.Video.IsVisible = false;
            LgLiveInk.Remove(LgKey(g.P.X, g.P.Y, g.P.W, g.P.H));
            g.LumV = -1; g.ChromaV = -1;
        }
        if (LgDecidePage(rw, page)) RwPaintPanels(page);
    }

    /// <summary>动态横幅每来一帧（AhFrame，UI 线程）：把在显示的动图层重画一遍。</summary>
    private void GlassVideoFrame(AhState ah)
    {
        if (_glass.Count == 0 || !RwGlass) return;
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        float dt = _lgFrameAt == 0 ? 0 : MathF.Min(0.1f, (float)((now - _lgFrameAt) / (double)System.Diagnostics.Stopwatch.Frequency));
        _lgFrameAt = now;
        // 大约每 0.15 秒按当前画面重取一次每块玻璃背后的亮度（缩成 96 × 60 一次读回来）
        bool sample = (now - _lgLumAt) / (double)System.Diagnostics.Stopwatch.Frequency > 0.15;
        byte[]? lum = null;
        if (sample)
        {
            _lgLumAt = now;
            try { lum = LgSampleVideo(ah); } catch (Exception ex) { Log.Warn($"liquid glass lum: {ex.Message}"); }
        }

        foreach (var g in _glass.Values)
        {
            if (!(g.Video.IsVisible || g.Live is { Root.IsVisible: true }) || g.Rw is not { Disposed: false } rw || !ReferenceEquals(ah.Page.Rw, rw)) continue;
            try
            {
                // 只有当前这张动图取亮度定字色；正在淡出的旧动图不再改字色（换背景时 GlassResetLive 已按新背景重选）
                if (ReferenceEquals(ah, _ah))
                {
                    if (lum != null) { g.LumVTarget = LgAvg(lum, g.P.X, g.P.Y, g.P.W, g.P.H) ?? g.Lum; g.ChromaV = LgAvgChroma(lum, g.P.X, g.P.Y, g.P.W, g.P.H) ?? g.Chroma; }
                    else if (g.LumV < 0) g.LumVTarget = g.Lum;
                    if (g.LumV < 0) g.LumV = g.LumVTarget;
                    g.LumV += (g.LumVTarget - g.LumV) * MathF.Min(1, dt / 0.33f);   // 约 1 秒平滑过去
                    // 字色带回差：过 0.56 换深字、低于 0.44 换浅字
                    bool dark = g.InkDark ? g.LumV > 0.44f : g.LumV > 0.56f;
                    var key = LgKey(g.P.X, g.P.Y, g.P.W, g.P.H);
                    LgLiveInk[key] = dark;
                    g.InkDark = dark;
                }
                if (g.Live == null) LgRenderVideo(g, ah);
            }
            catch (Exception ex) { Log.Warn($"liquid glass frame: {ex.Message}"); g.Video.IsVisible = false; }
        }
        // 整页字色按这一帧重新定；换了才重画面板（图标、文字烤在面板图里）
        if (lum != null && ReferenceEquals(ah, _ah) && ah.Page.Rw is { Disposed: false } prw && LgDecidePage(prw, ah.Page)) RwPaintPanels(ah.Page);
    }

    /// <summary>把动图这一帧按 AhFrame 的几何缩到 96 × 60 画一遍，读回像素（BGRA）。</summary>
    private byte[] LgSampleVideo(AhState ah)
    {
        int w = (int)(CsW / LgLumDiv), h = (int)(CsH / LgLumDiv);
        _lgLumRt ??= new CanvasRenderTarget(G.Device, w, h, 96);
        float vw = ah.VSize.X, vh = ah.VSize.Y;
        float k = MathF.Max(CsW / vw, CsH * RwHeroFill / vh);
        using (var ds = _lgLumRt.CreateDrawingSession())
        {
            ds.Clear(Colors.Transparent);
            ds.DrawImage(ah.Frame, new Windows.Foundation.Rect((CsW - vw * k) / 2 / LgLumDiv, 0, vw * k / LgLumDiv, vh * k / LgLumDiv), ah.Frame!.Bounds, 1, CanvasImageInterpolation.Linear);
        }
        return _lgLumRt.GetPixelBytes();
    }

    /// <summary>缩小图里一个设计矩形的平均彩度（max − min）。</summary>
    private float? LgAvgChroma(byte[] px, float x, float y, float w, float h)
    {
        int W = (int)(CsW / LgLumDiv), H = (int)(CsH / LgLumDiv);
        int x0 = Math.Clamp((int)(x / LgLumDiv), 0, W - 1), x1 = Math.Clamp((int)MathF.Ceiling((x + w) / LgLumDiv), x0 + 1, W);
        int y0 = Math.Clamp((int)(y / LgLumDiv), 0, H - 1), y1 = Math.Clamp((int)MathF.Ceiling((y + h) / LgLumDiv), y0 + 1, H);
        double sum = 0; int n = 0;
        for (int j = y0; j < y1; j++)
        for (int i = x0; i < x1; i++)
        {
            int k = (j * W + i) * 4;
            if (px[k + 3] < 200) continue;
            int mx = Math.Max(px[k], Math.Max(px[k + 1], px[k + 2])), mn = Math.Min(px[k], Math.Min(px[k + 1], px[k + 2]));
            sum += (mx - mn) / 255.0; n++;
        }
        return n > 0 ? (float)(sum / n) : null;
    }

    /// <summary>缩小图里一个设计矩形的平均亮度（只算有画面的像素；没有就返回 null）。</summary>
    private float? LgAvg(byte[] px, float x, float y, float w, float h)
    {
        int W = (int)(CsW / LgLumDiv), H = (int)(CsH / LgLumDiv);
        int x0 = Math.Clamp((int)(x / LgLumDiv), 0, W - 1), x1 = Math.Clamp((int)MathF.Ceiling((x + w) / LgLumDiv), x0 + 1, W);
        int y0 = Math.Clamp((int)(y / LgLumDiv), 0, H - 1), y1 = Math.Clamp((int)MathF.Ceiling((y + h) / LgLumDiv), y0 + 1, H);
        double sum = 0; int n = 0;
        for (int j = y0; j < y1; j++)
        for (int i = x0; i < x1; i++)
        {
            int k = (j * W + i) * 4;
            if (px[k + 3] < 200) continue;
            sum += (0.2126 * px[k + 2] + 0.7152 * px[k + 1] + 0.0722 * px[k]) / 255; n++;
        }
        return n > 0 ? (float)(sum / n) : null;
    }

    /// <summary>拆掉一块面板下面垫的玻璃层（面板不再要玻璃时，比如占位卡换成了截图）。</summary>
    private void GlassDrop(SpriteVisual panel)
    {
        if (!_glass.Remove(panel, out var g)) return;
        try
        {
            foreach (var v in new[] { g.Wall, g.Video }) { (v.Parent as ContainerVisual)?.Children.Remove(v); v.Dispose(); }
            LgDropLive(g);
            g.WallSurf?.Dispose(); g.VideoSurf?.Dispose(); g.Map?.Dispose(); g.MapR?.Dispose(); g.MapB?.Dispose();
        }
        catch (ObjectDisposedException) { }
    }

    /// <summary>页面拆掉时把垫在下面的玻璃层一起拆。</summary>
    private void GlassDropUnder(ContainerVisual root)
    {
        foreach (var (panel, _) in _glass.ToList())
        {
            if (panel.Parent != null && !IsUnder(panel, root)) continue;
            GlassDrop(panel);
        }
        static bool IsUnder(Visual v, ContainerVisual r) { for (var p = v.Parent; p != null; p = p.Parent) if (p == r) return true; return false; }
    }

    /// <summary>
    /// 玻璃上的字色（AndroidLiquidGlass AdaptiveLuminance 示例的规则）：面板背后的平均亮度 &gt; 0.5 用黑字，否则白字。
    /// 玻璃几乎全透明，固定一种字色在亮 / 暗背景上总有一边看不清。
    /// </summary>
    private static (Color Ink, bool Shadow) LgInk(RwChrome rw, float x, float y, float w, float h, float R)
        => (ReferenceEquals(LgPageRw, rw) ? LgPageDark : LgLiveInk.TryGetValue(LgKey(x, y, w, h), out var live) ? live : LgLum(rw, x, y, w, h, R) > 0.5f)
            ? (Color.FromArgb(255, 0x1E, 0x1E, 0x24), false) : (Color.FromArgb(255, 0xF6, 0xF7, 0xFA), false);

    /// <summary>面板背后底图的平均亮度（sRGB 亮度权重，0–1）。</summary>
    private static float LgLum(RwChrome rw, float x, float y, float w, float h, float R) => LgLum(rw, x, y, w, h, R, out _);

    private static CanvasRenderTarget? _lumSrc;
    private static byte[]? _lumPx;

    private static float LgLum(RwChrome rw, float x, float y, float w, float h, float R, out float chroma)
    {
        const float light = 0.3f;
        chroma = 0;
        try
        {
            if (rw.Sharp == null) return light;
            int x0 = Math.Max(0, (int)(x * R)), y0 = Math.Max(0, (int)(y * R));
            int pw = Math.Min((int)rw.Sharp.SizeInPixels.Width - x0, (int)(w * R));
            int ph = Math.Min((int)rw.Sharp.SizeInPixels.Height - y0, (int)(h * R));
            if (pw <= 0 || ph <= 0) return light;
            // 整张读回一次、一直复用到底图换掉（底图每换一次背景就是一张新的 CanvasRenderTarget，画好以后不再改；AhBake 往里烤动图帧时清掉缓存）。
            // 12-05：原来 250 ms 过期——往下滑那部分每按一次方向键重画焦点卡片都要重新读回整张，GPU 正忙着画玻璃，读回要等 150 ms 以上，画面就顿一下。
            int fw = (int)rw.Sharp.SizeInPixels.Width;
            if (!ReferenceEquals(_lumSrc, rw.Sharp) || _lumPx == null)
            {
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                _lumPx = rw.Sharp.GetPixelBytes(); _lumSrc = rw.Sharp;
                double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                if (ms > 8) Log.Info($"liquid glass lum readback {ms:0} ms");
            }
            var px = _lumPx;
            double sum = 0, cs = 0; int n = 0;
            for (int yy = y0; yy < y0 + ph; yy += 3)
            for (int xx = x0; xx < x0 + pw; xx += 7)
            {
                int i = (yy * fw + xx) * 4;
                sum += (0.2126 * px[i + 2] + 0.7152 * px[i + 1] + 0.0722 * px[i]) / 255; n++;
                cs += (Math.Max(px[i], Math.Max(px[i + 1], px[i + 2])) - Math.Min(px[i], Math.Min(px[i + 1], px[i + 2]))) / 255.0;
            }
            if (n > 0) chroma = (float)(cs / n);
            return n > 0 ? (float)(sum / n) : light;
        }
        catch { return light; }
    }
}
