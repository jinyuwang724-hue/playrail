// 12-09 jinyu：所有拨动开关换成「液态玻璃开关」（demo：claude.ai/artifact/VnCqkS1bHwdu4YF76zAWsh）。
// 形状：宽不变，高 = 宽 × 58/120（原来 76/120），圆球离边 = 宽 × 4/120（原来 11），圆球保持正圆（我们的特点）。
// 动效（参考 glass.mt512.qzz.io / Kyant LiquidToggle 的做法，代码是自己写的）：
//   一碰：圆球放大到 1.7 倍、白色面淡掉变成透明玻璃——球里看到的是被压扁、糊开的轨道（先是一条亮带再展开），边上把外面的底折进来一圈暗边；
//   位置走临界阻尼弹簧（ω = √1000），放大 / 缩回走欠阻尼弹簧（ω = √250，ζ 0.6 / 0.7），越快横向拉得越长、纵向压扁一点；
//   到位后缩回原大小、变回白色。
// 做法：画开关的地方统一调 ApToggle(ds, …, key)。画之前用 ApHost(sprite) 说明这张画布挂在哪个 SpriteVisual 上，
// 同一个 key 的开关在两次重画之间从关变开（或反过来），就在那个 sprite 下面挂一层小画布逐帧画动画，这次重画不画静态的开关；
// 动画画完停在最终状态，下次重画时拿掉、换回静态。降低动态效果时直接画静态。
using System.Diagnostics;
using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using Windows.UI;
using Colors = Microsoft.UI.Colors;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private const float ApTgPress = 1.7f;

    /// <summary>开关几何：高、圆球离边、圆球直径（按宽度等比）。</summary>
    private static (float H, float G, float D) ApTgGeo(float w)
    {
        float h = MathF.Round(w * 58f / 120f), g = MathF.Max(2, MathF.Round(w * 4f / 120f));
        return (h, g, h - 2 * g);
    }

    private sealed class ApTg
    {
        public float X, Cy, W;
        public bool On;
        public SpriteVisual? V;
        public CompositionDrawingSurface? S;
        public CanvasRenderTarget? Samp, Blur;
        public bool Running;
        public float R, Pad;
        public float F, Fv, Ft, P, Pv, Pt, Sx = 1, Sxv, Sxt = 1, Sy = 1, Syv, Syt = 1, Vel, Velv, Velt;

        public void RemoveOverlay()
        {
            Running = false;
            if (V != null) { try { V.Parent?.Children.Remove(V); V.Dispose(); } catch (ObjectDisposedException) { } }
            S?.Dispose(); Samp?.Dispose(); Blur?.Dispose();
            V = null; S = null; Samp = null; Blur = null;
        }
    }

    private readonly Dictionary<SpriteVisual, Dictionary<string, ApTg>> _apTg = new();
    private readonly List<ApTg> _apTgLive = new();
    private SpriteVisual? _apHost;
    private string _apPrefix = "";
    private HashSet<string>? _apSeen;
    private readonly Stopwatch _apClock = Stopwatch.StartNew();
    private double _apLast;
    private bool _apHooked;

    private readonly struct ApHostScope : IDisposable
    {
        private readonly WallStage _s; private readonly SpriteVisual? _prev; private readonly string _prevPrefix; private readonly HashSet<string>? _prevSeen;
        public ApHostScope(WallStage s, SpriteVisual host, string prefix)
        {
            _s = s; _prev = s._apHost; _prevPrefix = s._apPrefix; _prevSeen = s._apSeen;
            s._apHost = host; s._apPrefix = prefix; s._apSeen = new();
        }
        public void Dispose()
        {
            if (_s._apHost is { } host && _s._apSeen is { } seen && _s._apTg.TryGetValue(host, out var m))
                foreach (var k in m.Keys.ToList())
                    if (!seen.Contains(k)) { m[k].RemoveOverlay(); _s._apTgLive.Remove(m[k]); m.Remove(k); }
            _s._apHost = _prev; _s._apPrefix = _prevPrefix; _s._apSeen = _prevSeen;
        }
    }

    /// <summary>接下来画的开关在哪个 sprite 的画布上（用 using 包住这次重画）。prefix 区分同一个 sprite 上换过的不同页面。</summary>
    private ApHostScope ApHost(SpriteVisual host, string prefix = "") => new(this, host, prefix);

    /// <summary>画一个开关：左边 x、竖直中心 cy、宽 w。key 用来认出「同一个开关」（一般是行标题）。</summary>
    private void ApToggle(CanvasDrawingSession ds, float x, float cy, float w, bool on, string? key)
    {
        if (_apHost is { } host && key != null && _apSeen != null)
        {
            key = _apPrefix + "|" + key;
            _apSeen.Add(key);
            if (!_apTg.TryGetValue(host, out var m)) _apTg[host] = m = new();
            if (m.TryGetValue(key, out var t))
            {
                bool same = MathF.Abs(t.X - x) < 0.5f && MathF.Abs(t.Cy - cy) < 0.5f && MathF.Abs(t.W - w) < 0.5f;
                if (!same)
                {
                    // 换了位置（比如这一行多了 / 少了第二行字）：在新位置照样走动画
                    bool flip = t.On != on;
                    t.RemoveOverlay(); _apTgLive.Remove(t); m[key] = t = new ApTg { X = x, Cy = cy, W = w, On = on };
                    if (flip && !Reduced) { ApTgStart(host, t, ds.Transform); return; }
                }
                else if (t.On != on && !Reduced) { t.On = on; ApTgStart(host, t, ds.Transform); return; }
                else if (t.Running) { t.On = on; return; }   // 动画还在走，盖着呢
                else { t.RemoveOverlay(); t.On = on; }
            }
            else m[key] = new ApTg { X = x, Cy = cy, W = w, On = on };
        }
        ApTgStatic(ds, x, cy, w, on);
    }

    /// <summary>静止的开关：轨道（开 = 主题渐变，关 = systemFill）+ 白色圆球和一点投影。</summary>
    private void ApTgStatic(CanvasDrawingSession ds, float x, float cy, float w, bool on)
    {
        var (h, g, d) = ApTgGeo(w);
        float ty = cy - h / 2;
        if (on)
        {
            using var br = new CanvasLinearGradientBrush(ds.Device, RwC1, RwC2) { StartPoint = new Vector2(x, ty), EndPoint = new Vector2(x + w, ty + h) };
            ds.FillRoundedRectangle(x, ty, w, h, h / 2, h / 2, br);
        }
        else CpToggleOffTrack(ds, x, ty, w, h, 4);
        float kx = on ? x + w - g - d / 2 : x + g + d / 2, k = d / 54f;
        RsSoftShadow(ds, kx - d / 2, cy - d / 2 + 3 * k, d, d, d / 2, 4 * k, 0.22f);
        ds.FillCircle(kx, cy, d / 2, CpKnobFill(on));
    }

    private void ApTgStart(SpriteVisual host, ApTg t, Matrix3x2 xf)
    {
        var (h, _, d) = ApTgGeo(t.W);
        if (t.V == null)
        {
            float R = CsRaster, pad = MathF.Ceiling(d * 0.75f + 10);
            t.R = R; t.Pad = pad;
            // 画布坐标 → sprite 坐标：ds.Transform = 平移(o) × 缩放(R)
            float s = xf.M11 == 0 ? 1 : xf.M11;
            var o = new Vector2(xf.M31 / s, xf.M32 / s);
            float lw = t.W + pad * 2, lh = h + pad * 2;
            t.S = G.Surface((int)MathF.Ceiling(lw * R), (int)MathF.Ceiling(lh * R));
            t.V = G.Sprite(G.C.CreateSurfaceBrush(t.S), relative: false);
            t.V.Size = new Vector2(lw, lh);
            t.V.Offset = new Vector3(t.X - pad + o.X, t.Cy - h / 2 - pad + o.Y, 0);
            t.V.Comment = "liquid-toggle";
            host.Children.InsertAtTop(t.V);
            t.F = t.On ? 0 : 1; t.Fv = 0;
            t.P = 0; t.Pv = 0; t.Sx = t.Sy = 1; t.Sxv = t.Syv = 0; t.Vel = t.Velv = 0;
        }
        t.Ft = t.On ? 1 : 0;
        t.Pt = 1; t.Sxt = t.Syt = ApTgPress;
        t.Running = true;
        if (!_apTgLive.Contains(t)) _apTgLive.Add(t);
        // 这时外面那张画布的绘制会话还开着（同一个设备不能同时开两个合成绘制会话），第一帧排到这次重画之后马上画
        _dq.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.High, () => { if (t.V != null) try { ApTgDraw(t); } catch (Exception ex) { Log.Warn($"liquid toggle draw: {ex.Message}"); } });
        if (!_apHooked)
        {
            _apHooked = true;
            _apLast = _apClock.Elapsed.TotalSeconds;
            Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += ApTgFrame;
        }
    }

    private void ApTgFrame(object? sender, object e)
    {
        double now = _apClock.Elapsed.TotalSeconds;
        float dt = (float)Math.Min(0.05, now - _apLast);
        _apLast = now;
        for (int i = _apTgLive.Count - 1; i >= 0; i--)
        {
            var t = _apTgLive[i];
            if (t.V == null) { _apTgLive.RemoveAt(i); continue; }
            bool busy = ApTgStep(t, dt);
            try { ApTgDraw(t); } catch (Exception ex) { Log.Warn($"liquid toggle draw: {ex.Message}"); busy = false; }
            if (!busy) { t.Running = false; _apTgLive.RemoveAt(i); }
        }
        if (_apTgLive.Count == 0 && _apHooked)
        {
            _apHooked = false;
            Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= ApTgFrame;
        }
    }

    // ---- 弹簧（解析解，与帧间隔无关） ----
    private static (float X, float V) ApCritical(float x, float v, float target, float dt, float w)
    {
        float d = x - target, e = MathF.Exp(-w * dt), c = v + w * d;
        return (target + (d + c * dt) * e, c * e - w * (d + c * dt) * e);
    }

    private static (float X, float V) ApUnder(float x, float v, float target, float dt, float w, float z)
    {
        float d = x - target, wd = w * MathF.Sqrt(1 - z * z), e = MathF.Exp(-z * w * dt), c = MathF.Cos(wd * dt), s = MathF.Sin(wd * dt);
        float b = (v + z * w * d) / wd, nx = e * (d * c + b * s);
        return (target + nx, -z * w * nx + e * (-d * wd * s + b * wd * c));
    }

    private static readonly float ApWFrac = MathF.Sqrt(1000), ApWScale = MathF.Sqrt(250), ApWVel = MathF.Sqrt(300);

    private static bool ApTgStep(ApTg t, float dt)
    {
        static bool Near(float a, float b, float v) => MathF.Abs(a - b) < 0.002f && MathF.Abs(v) < 0.002f;
        bool busy = false;
        // 到位 → 缩回、变回白
        if (t.Pt == 1 && MathF.Abs(t.Ft - t.F) < 0.02f) { t.Pt = 0; t.Sxt = t.Syt = 1; }
        if (!Near(t.F, t.Ft, t.Fv)) { (t.F, t.Fv) = ApCritical(t.F, t.Fv, t.Ft, dt, ApWFrac); busy = true; t.Velt = t.Fv; }
        else { t.F = t.Ft; t.Fv = 0; t.Velt = 0; }
        if (!Near(t.P, t.Pt, t.Pv)) { (t.P, t.Pv) = ApCritical(t.P, t.Pv, t.Pt, dt, ApWFrac); busy = true; } else { t.P = t.Pt; t.Pv = 0; }
        if (!Near(t.Sx, t.Sxt, t.Sxv)) { (t.Sx, t.Sxv) = ApUnder(t.Sx, t.Sxv, t.Sxt, dt, ApWScale, 0.6f); busy = true; } else { t.Sx = t.Sxt; t.Sxv = 0; }
        if (!Near(t.Sy, t.Syt, t.Syv)) { (t.Sy, t.Syv) = ApUnder(t.Sy, t.Syv, t.Syt, dt, ApWScale, 0.7f); busy = true; } else { t.Sy = t.Syt; t.Syv = 0; }
        if (!Near(t.Vel, t.Velt, t.Velv)) { (t.Vel, t.Velv) = ApUnder(t.Vel, t.Velv, t.Velt, dt, ApWVel, 0.5f); busy = true; } else { t.Vel = t.Velt; t.Velv = 0; }
        return busy;
    }

    private void ApTgDraw(ApTg t)
    {
        if (t.S == null) return;
        var (h, g, d) = ApTgGeo(t.W);
        float R = t.R, pad = t.Pad, w = t.W, f = Math.Clamp(t.F, 0, 1), p = Math.Clamp(t.P, 0, 1);
        var dev = G.Device;
        int pw = (int)t.S.Size.Width, ph = (int)t.S.Size.Height;
        var xf = Matrix3x2.CreateTranslation(pad, pad) * Matrix3x2.CreateScale(R);
        // 圆球几何：位置 + 放大 + 速度拉伸
        float span = w - 2 * g - d, cx = g + d / 2 + f * span, cy = h / 2;
        float v = t.Vel / 50f, ax = Math.Clamp(0.75f * v, -0.2f, 0.2f), ay = Math.Clamp(0.25f * v, -0.2f, 0.2f);
        float sx = t.Sx / (1 - MathF.Abs(ax)), sy = t.Sy * (1 - MathF.Abs(ay));
        float kw = d * sx, kh = d * sy, kr = MathF.Min(kw, kh) / 2;

        void Track(CanvasDrawingSession s)
        {
            s.FillRoundedRectangle(0, 0, w, h, h / 2, h / 2, GfFill);
            if (f > 0.001f)
                using (var br = new CanvasLinearGradientBrush(s.Device, RwC1, RwC2) { StartPoint = Vector2.Zero, EndPoint = new Vector2(w, h), Opacity = f })
                    s.FillRoundedRectangle(0, 0, w, h, h / 2, h / 2, br);
        }

        // 玻璃里要看到的底：卡片底色 + 轨道，糊一下（参考 blur 8dp）
        byte[]? src = null;
        if (p > 0.01f)
        {
            t.Samp ??= new CanvasRenderTarget(dev, pw, ph, 96);
            t.Blur ??= new CanvasRenderTarget(dev, pw, ph, 96);
            using (var s = t.Samp.CreateDrawingSession()) { s.Clear(GfCardColor); s.Transform = xf; Track(s); }
            using (var s = t.Blur.CreateDrawingSession())
            {
                s.Clear(GfCardColor);
                using var bl = new GaussianBlurEffect { Source = t.Samp, BlurAmount = 6 * R, BorderMode = EffectBorderMode.Hard };
                s.DrawImage(bl);
            }
            src = t.Blur.GetPixelBytes();
        }

        using var ds = CanvasComposition.CreateDrawingSession(t.S);
        ds.Clear(Colors.Transparent);
        ds.Antialiasing = CanvasAntialiasing.Antialiased;
        ds.Transform = xf;
        Track(ds);
        // 投影：白球时明显，变玻璃时淡
        RsSoftShadow(ds, cx - kw / 2, cy - kh / 2 + 3, kw, kh, kr, 4 * d / 54f, 0.22f * (1 - p) + 0.08f * p);
        using var knob = CanvasGeometry.CreateRoundedRectangle(dev, cx - kw / 2, cy - kh / 2, kw, kh, kr, kr);
        if (src != null)
        {
            // 透镜：每个像素沿边的法线往外取底，越靠边偏得越多；里面的内容按按下程度缩放（横 2/3 → 0.75，竖 0 → 0.75）
            int x0 = (int)MathF.Floor((pad + cx - kw / 2) * R), y0 = (int)MathF.Floor((pad + cy - kh / 2) * R);
            int bw = (int)MathF.Ceiling(kw * R) + 2, bh = (int)MathF.Ceiling(kh * R) + 2;
            x0 = Math.Clamp(x0, 0, pw - 1); y0 = Math.Clamp(y0, 0, ph - 1);
            bw = Math.Min(bw, pw - x0); bh = Math.Min(bh, ph - y0);
            var buf = new byte[bw * bh * 4];
            float hx = kw * R / 2, hy = kh * R / 2, rr = kr * R, m = MathF.Min(hx, hy), band = m * 0.85f, amt = m;
            float ccx = (pad + cx) * R, ccy = (pad + cy) * R;
            float csx = 2f / 3f + (0.75f - 2f / 3f) * p, csy = 0.75f * p;
            for (int j = 0; j < bh; j++)
                for (int i = 0; i < bw; i++)
                {
                    float px = x0 + i + 0.5f - ccx, py = y0 + j + 0.5f - ccy;
                    float qx = MathF.Abs(px) - (hx - rr), qy = MathF.Abs(py) - (hy - rr);
                    float ox = MathF.Max(qx, 0), oy = MathF.Max(qy, 0);
                    float sd = MathF.Sqrt(ox * ox + oy * oy) + MathF.Min(MathF.Max(qx, qy), 0) - rr;
                    if (sd > 0) continue;
                    float nx, ny;
                    if (qx > 0 && qy > 0) { float l = MathF.Max(1e-4f, MathF.Sqrt(ox * ox + oy * oy)); nx = MathF.Sign(px) * ox / l; ny = MathF.Sign(py) * oy / l; }
                    else if (qx > qy) { nx = MathF.Sign(px); ny = 0; }
                    else { nx = 0; ny = MathF.Sign(py); }
                    float depth = -sd, off = 0;
                    if (depth < band) { float xx = 1 - depth / band; off = (1 - MathF.Sqrt(1 - xx * xx)) * amt; }
                    int sxp = Math.Clamp((int)(ccx + px * csx + nx * off), 0, pw - 1), syp = Math.Clamp((int)(ccy + py * csy + ny * off), 0, ph - 1);
                    int k = (syp * pw + sxp) * 4;
                    float B = src[k], Gc = src[k + 1], Rc = src[k + 2];
                    float L = 0.2126f * Rc + 0.7152f * Gc + 0.0722f * B;   // 饱和度 × 1.5
                    Rc = L + (Rc - L) * 1.5f; Gc = L + (Gc - L) * 1.5f; B = L + (B - L) * 1.5f;
                    float al = MathF.Min(1, depth / 1.2f) * p;
                    int o = (j * bw + i) * 4;
                    buf[o] = (byte)Math.Clamp(B * al, 0, 255);
                    buf[o + 1] = (byte)Math.Clamp(Gc * al, 0, 255);
                    buf[o + 2] = (byte)Math.Clamp(Rc * al, 0, 255);
                    buf[o + 3] = (byte)Math.Clamp(255 * al, 0, 255);
                }
            using var bmp = CanvasBitmap.CreateFromBytes(dev, buf, bw, bh, Windows.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized, 96, CanvasAlphaMode.Premultiplied);
            ds.Transform = Matrix3x2.Identity;
            ds.DrawImage(bmp, x0, y0);
            ds.Transform = xf;
            // 里面上沿一层内阴影（半径 4、往下 4、30 %）
            using (var cl = new CanvasCommandList(dev))
            {
                using (var s = cl.CreateDrawingSession())
                {
                    s.Transform = xf;
                    using var outer = CanvasGeometry.CreateRectangle(dev, cx - kw, cy - kh, kw * 2, kh * 2);
                    using var ring = outer.CombineWith(knob, Matrix3x2.Identity, CanvasGeometryCombine.Exclude);
                    s.FillGeometry(ring, 0, 6, Colors.Black);
                }
                using var bl = new GaussianBlurEffect { Source = cl, BlurAmount = 4 * R, BorderMode = EffectBorderMode.Soft };
                using var op = new OpacityEffect { Source = bl, Opacity = 0.3f * p };
                using (ds.CreateLayer(1, knob))
                {
                    ds.Transform = Matrix3x2.Identity;
                    ds.DrawImage(op);
                    ds.Transform = xf;
                }
            }
        }
        // 白色面：按下程度越高越透明
        var kc = CpKnobFill(f > 0.5f);
        ds.FillGeometry(knob, Color.FromArgb((byte)(255 * (1 - p)), kc.R, kc.G, kc.B));
        // 玻璃高光边（45° 光，细线，按下才有）
        if (p > 0.01f)
        {
            var stops = new[]
            {
                new CanvasGradientStop { Position = 0, Color = Color.FromArgb((byte)(230 * p), 255, 255, 255) },
                new CanvasGradientStop { Position = 0.45f, Color = Color.FromArgb((byte)(30 * p), 255, 255, 255) },
                new CanvasGradientStop { Position = 1, Color = Color.FromArgb((byte)(140 * p), 255, 255, 255) },
            };
            using var rim = new CanvasLinearGradientBrush(dev, stops) { StartPoint = new Vector2(cx - kw / 2, cy - kh / 2), EndPoint = new Vector2(cx + kw / 2, cy + kh / 2) };
            ds.DrawRoundedRectangle(cx - kw / 2 + 0.8f, cy - kh / 2 + 0.8f, kw - 1.6f, kh - 1.6f, MathF.Max(0, kr - 0.8f), MathF.Max(0, kr - 0.8f), rim, 1.6f);
        }
    }
}
