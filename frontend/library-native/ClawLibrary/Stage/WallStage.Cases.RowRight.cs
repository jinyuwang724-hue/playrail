// 右上顶栏的排版（12-22 jinyu：等距分布）：蓝牙 / Wi-Fi / 电量 / 时间，相邻两项看得见的边缘（含贴纸白边）都隔 RwItemGap，
// 两端离面板边都是 RwSidePad。从右往左排，右边缘固定；
// 蓝牙占一个固定宽度的位置，各状态的图标在里面居中。
using ClawLibrary.Data;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private const float RwItemGap = 22, RwSidePad = 32;
    /// <summary>贴纸白边的宽度：顶栏图标描 10 宽的边（外侧 5），电池在自己的单位里描 8（外侧 4）。</summary>
    private const float RwStickerEdge = 5, RbEdge = 4, RwBatK = 0.9f;
    /// <summary>Wi-Fi 看得见的宽度，和圆点中心离左边缘多远（最外圈弧 29.5 + 半线宽 2.6 + 白边 5；右边是圆点 4.7 + 白边 5）。</summary>
    private const float RwWifiDot = 37.1f, RwWifiW = RwWifiDot + 9.7f;

    /// <summary>蓝牙的固定位置宽度（含白边）：不管什么状态，图标都在这里面居中，换状态时中心线和面板宽度都不动（12-22 jinyu）。</summary>
    private const float RwBtSlot = 45;

    /// <summary>都是看得见的左边缘；Left = 面板左边。</summary>
    private readonly record struct RwRightLay(float Left, float BtX, float WifiX, float BatX, float TimeX);

    private RwRightLay RwRightLayout(RwChrome? rw, float clockW)
    {
        var bat = RbOverride ?? rw?.Bat ?? _rwBat;
        bool disc = bat.HasBattery && (bat.Charging || bat.OnAc);   // 正极是带标记的圆片，比普通正极宽
        float batW = (RbW + (disc ? 18 : 5.8f) + RbEdge * 2) * RwBatK;
        float time = RwPanelRRight - RwSidePad - clockW;
        float batX = time - RwItemGap - batW;
        float wifi = batX - RwItemGap - RwWifiW;
        var bt = rw?.Bt ?? _rwBt;
        float btX = bt == BtIcon.Off ? wifi : wifi - RwItemGap - RwBtSlot;
        return new(MathF.Round(btX - RwSidePad), btX, wifi, batX, time);
    }
}
