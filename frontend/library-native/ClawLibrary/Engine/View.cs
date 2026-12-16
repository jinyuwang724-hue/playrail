namespace ClawLibrary.Engine;

/// <summary>视口（DIP）。Scale 是旧版贴图栅格倍率（按宽度分档），LineX 是视口中线。</summary>
public readonly record struct View(double Width, double Height, double Scale, double LineX)
{
    public static double ScaleFor(double viewportWidth) => viewportWidth < 640 ? 0.52 : viewportWidth < 1100 ? 0.64 : 0.76;
}
