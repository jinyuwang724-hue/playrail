// 屏幕矩形与范围（DIP）。
namespace ClawLibrary.Engine;

public readonly record struct Rect(double X, double Y, double Width, double Height)
{
    public double Cx => X + Width / 2;
    public double Cy => Y + Height / 2;
    public Bounds Bounds => new(X, X + Width, Y, Y + Height);
    public bool Contains(double x, double y) => x >= X && x < X + Width && y >= Y && y < Y + Height;
}

public readonly record struct Bounds(double Left, double Right, double Top, double Bottom)
{
    public bool Overlaps(Bounds b) => Left < b.Right && Right > b.Left && Top < b.Bottom && Bottom > b.Top;
    public Bounds Union(Bounds b) => new(Math.Min(Left, b.Left), Math.Max(Right, b.Right), Math.Min(Top, b.Top), Math.Max(Bottom, b.Bottom));
}
