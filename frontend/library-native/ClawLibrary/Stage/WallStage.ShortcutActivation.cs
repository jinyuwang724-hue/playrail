namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    /// <summary>外部快捷入口：control-center = 打开左侧栏（控制中心），library = 关掉页面回游戏库。</summary>
    public void ActivateShortcut(string route)
    {
        Log.Info($"shortcut activation: {route}");
        if (route == "control-center")
        {
            if (_ccOpen) CloseControlCenter();
            if (_cs?.Page is { } p && !LsOpenNow) { SpClose(instant: true); LsOpen(p, 0); }
        }
        else if (route == "library" && _ccOpen) CloseControlCenter();
    }
}
