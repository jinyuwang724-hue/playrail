// 动效参数与缓动（数值与 src/engine/motion.ts 完全相同）。
// 合成线程上的动画用 CubicBezierEasingFunction / 关键帧；UI 线程这边用同一条曲线算「此刻相机在哪」。
namespace ClawLibrary.Engine;

public readonly record struct Bezier(float X1, float Y1, float X2, float Y2)
{
    /// <summary>与 CSS cubic-bezier 相同的定义，t → 进度。</summary>
    public double Ease(double x)
    {
        if (x <= 0) return 0;
        if (x >= 1) return 1;
        double cx = 3 * X1, bx = 3 * (X2 - X1) - cx, ax = 1 - cx - bx;
        double cy = 3 * Y1, by = 3 * (Y2 - Y1) - cy, ay = 1 - cy - by;
        double Sx(double t) => ((ax * t + bx) * t + cx) * t;
        double Sy(double t) => ((ay * t + by) * t + cy) * t;
        double Dx(double t) => (3 * ax * t + 2 * bx) * t + cx;
        double tt = x;
        for (int i = 0; i < 8; i++)
        {
            double e = Sx(tt) - x;
            if (Math.Abs(e) < 1e-6) return Sy(tt);
            double d = Dx(tt);
            if (Math.Abs(d) < 1e-6) break;
            tt -= e / d;
        }
        double lo = 0, hi = 1;
        tt = x;
        while (hi - lo > 1e-6) { if (Sx(tt) < x) lo = tt; else hi = tt; tt = (lo + hi) / 2; }
        return Sy(tt);
    }

    public static readonly Bezier Ease_ = new(0.25f, 0.1f, 0.25f, 1f);
    public static readonly Bezier EaseIn = new(0.42f, 0f, 1f, 1f);
    public static readonly Bezier EaseOut = new(0f, 0f, 0.58f, 1f);
    public static readonly Bezier EaseInOut = new(0.42f, 0f, 0.58f, 1f);
}

public static class Motion
{
    /// <summary>首次启动引导收起的缓动。</summary>
    public static readonly Bezier CameraEase = new(0.22f, 1f, 0.36f, 1f);
    /// <summary>降低动态效果时的淡出淡入总时长。</summary>
    public const double ReducedFadeMs = 180;
}
