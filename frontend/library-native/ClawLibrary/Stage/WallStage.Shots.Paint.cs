// 截图页的画法（设计 px，1280 × 800 舞台，× _ccK 到 DIP）。字号、透明度和别的子页同一套：标题 24 / 700，
// 小字节头 13 / 500 / 42 %，行字 17，读数小字 14，等宽数字 Cascadia Mono。图片用 LoadedImageSurface 按显示尺寸解码，
// 只给屏幕附近的格子取图，远了就还给图片缓存。
// 日历：每格一个 ContainerVisual（投影、连拍的两层、底色、图、字），焦点那格放大 1.06、投影亮起、图不压暗。
// 放映 / 冲印：同一套轮播（焦点居中，左右各露一张，再外面的淡掉），只是卡的尺寸、侧边缩放、倾斜不一样。
using System.Numerics;
using ClawLibrary.Data;
using ClawLibrary.Engine;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Colors = Microsoft.UI.Colors;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private static readonly FontSpec ShMono = TextKit.Num(400);

    private sealed class ShCard
    {
        public int Index;
        public ContainerVisual El = null!;
        public SpriteVisual Photo = null!, Shadow = null!;
        public SpriteVisual? Paper, Film;
        public LoadedImageSurface? Ref;
        public string PaperDrawn = "";
    }

    /// <summary>轮播的参数：卡的尺寸、相片在卡里的位置、卡顶、卡心距、两侧的缩放 / 透明度 / 下沉。</summary>
    private readonly record struct ShCarSpec(float CardW, float CardH, float PhotoX, float PhotoY, float PhotoW, float PhotoH, float Top, float Pitch, float Side, float SideOpacity, float SideDy, bool Tilt);

    private readonly Dictionary<int, ShCard> _shCards = new();
    private readonly List<(ShUnit Unit, SpriteVisual Sprite, float X)> _shThumbs = new();
    private readonly List<LoadedImageSurface?> _shThumbRefs = new();

    // 大图
    private ContainerVisual? _shV;
    private SpriteVisual _shVImg = null!;
    private LoadedImageSurface? _shVRef;

    private float ShRaster => _ccK * Chrome.Dpi;

    // ---------------- 整页 ----------------

    private void ShPaintAll()
    {
        CshRefresh();
    }

    // ---------------- 筛选面板 ----------------

    private const float ShFltW = 400, ShFltTop = 96, ShFltRow = 48, ShFltHead = 52, ShFltRows = 11;
    private float ShFltX => 1280 - 40 - ShFltW;
    /// <summary>筛选面板露出来的第一行（焦点超出时整窗挪）；点击命中用。</summary>
    private int _shFltFirst;

    /// <summary>
    /// 整个舞台压暗，右边一块深色面板（底色和功能坞的按钮同一种 zinc-950），一行一款游戏：名字 17、张数等宽 13；
    /// 焦点那行用功能坞焦点的近白底、深色字；正在筛的那行名字前一个小点。最多露 11 行，焦点走到边上整窗挪。
    /// </summary>
    private void ShPaintFilter()
    {
        if (_shFilterSprite == null) return;
        float k = _ccK, raster = ShRaster;
        int n = _shFilterItems.Count;
        int rows = (int)Math.Min(ShFltRows, n);
        _shFltFirst = Math.Clamp(_shFltFirst, Math.Max(0, _shFilterFocus - rows + 1), Math.Min(_shFilterFocus, Math.Max(0, n - rows)));
        float panelH = ShFltHead + rows * ShFltRow + 52;
        var ui = TextKit.Ui(400);
        var dark = Gfx.Rgba(9, 9, 11);
        CcSet(_shFilterSprite, CcDraw(1280, 800, raster, ds =>
        {
            ds.FillRectangle(0, 0, 1280, 800, Gfx.Rgba(0, 0, 0, 0.45));
            float px = ShFltX, py = ShFltTop;
            ds.FillRoundedRectangle(px, py, ShFltW, panelH, 18, 18, Gfx.Rgba(9, 9, 11, 0.86));
            PText(ds, $"按游戏筛选 · {ShCurrentTab?.Name}", TextKit.Ui(500), 13, Gfx.WithAlpha(CcText, 0.42), px + 24, py + 30, ShFltW - 48);
            for (int r = 0; r < rows; r++)
            {
                int i = _shFltFirst + r;
                var it = _shFilterItems[i];
                float ry = py + ShFltHead + r * ShFltRow;
                bool focus = i == _shFilterFocus, current = it.Key == _shFilter;
                if (focus) ds.FillRoundedRectangle(px + 10, ry + 2, ShFltW - 20, ShFltRow - 4, 12, 12, Gfx.Rgba(0xfa, 0xfa, 0xfa, 0.96));
                var ink = focus ? dark : Gfx.WithAlpha(CcText, 0.88);
                float cy = ry + ShFltRow / 2;
                if (current) ds.FillCircle(px + 30, cy, 3, ink);
                string count = it.Count.ToString();
                float cw = PWidth(ds, count, ShMono, 13);
                PText(ds, it.Name, ui, 17, ink, px + 42, cy, ShFltW - 42 - 24 - cw - 16);
                PText(ds, count, ShMono, 13, focus ? Gfx.Rgba(9, 9, 11, 0.55) : Gfx.WithAlpha(CcText, 0.45), px + ShFltW - 24 - cw, cy + 1, cw + 4);
            }
            // 上下还有没露出来的行：面板边上一道淡淡的提示
            if (_shFltFirst > 0) PText(ds, "↑", ui, 13, Gfx.WithAlpha(CcText, 0.42), px + ShFltW - 32, py + 30, 16);
            float fy = py + ShFltHead + rows * ShFltRow + 26;
            string more = _shFltFirst + rows < n ? $"还有 {n - _shFltFirst - rows} 款 ↓   " : "";
            PText(ds, $"{more}A 选定   B 关闭", TextKit.Ui(500), 13, Gfx.WithAlpha(CcText, 0.42), px + 24, fy, ShFltW - 48);
        }));
        _shFilterSprite.Size = new Vector2(1280 * k, 800 * k);
        _shFilterSprite.Offset = Vector3.Zero;
        _shFilterSprite.IsVisible = true;
    }

    // ---------------- 换排版 / 换游戏：整块重建 ----------------

    private void ShBuildBody()
    {
        CshRefresh();
    }

    /// <summary>还掉这一块用的所有图，清空。</summary>
    private void ShReleaseBody()
    {
        foreach (var u in _shUnits) ShUnitRelease(u);
        foreach (var c in _shCards.Values) { if (c.Ref != null) Images.Release(c.Ref); }
        _shCards.Clear();
        foreach (var r in _shThumbRefs) if (r != null) Images.Release(r);
        _shThumbRefs.Clear();
        _shThumbs.Clear();
        _shBody?.Children.RemoveAll();
    }

    private void ShReleaseAll()
    {
        CshReleaseAll();
        ShReleaseBody();
        if (_shVRef != null) { Images.Release(_shVRef); _shVRef = null; }
        if (_shV != null) { _shV.IsVisible = false; _shVImg.Brush = null; }
        _shViewer = false;
    }

    private void ShUnitRelease(ShUnit u)
    {
        if (u.Ref != null) { Images.Release(u.Ref); u.Ref = null; }
        if (u.Img != null) u.Img.Brush = null;
        if (u.Backs != null) foreach (var b in u.Backs) b.Brush = null;
    }

    // ---------------- 日历 ----------------

    // ---------------- 放映 / 冲印：轮播 ----------------

    // ---------------- 放映的小图条 ----------------


    // ---------------- 焦点变了 ----------------

    private void ShFocusChanged(int old)
    {
        if (_csh is { } cv) { _cshZone = 1; CshScrollAndFocus(cv, true); CshEnsureImages(cv); }
    }

    // ---------------- 大图 ----------------

    private void ShShowViewer(bool on)
    {
        CshShowViewer(on);
    }

    private void ShPaintViewer()
    {
        CshPaintViewer();
    }

}
