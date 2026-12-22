// 屏保的触发：只在游戏库静置时启动，画面见 WallStage.CocoonScreensaver.cs。
// 一秒检查一次空闲和时间，轮换时才更新合成层；静止期间不添加逐帧绘制。
using System.Numerics;
using ClawLibrary.Engine;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private DispatcherQueueTimer? _screensaverTimer;
    private bool _screensaverActive, _screensaverStopped;
    private long _screensaverNextSwitch, _screensaverPauseUntil;
    private const long SsHoldMs = 12_000, SsBatteryHoldMs = 30_000;
    private const double SsPanMs = 15_000;
    private long CcSaverHoldMs => _screensaverPowerWanted ? SsBatteryHoldMs : SsHoldMs;

    internal bool ScreensaverActive => _screensaverActive;
    private bool ScreensaverForeground => _windowActive && IsForeground();

    private void StartScreensaverTimer()
    {
        if (_screensaverTimer != null) return;
        _screensaverStopped = false;
        _lastInput = NowMs;
        _screensaverTimer = _dq.CreateTimer();
        _screensaverTimer.Interval = TimeSpan.FromSeconds(1);
        _screensaverTimer.IsRepeating = true;
        _screensaverTimer.Tick += (_, _) =>
        {
            try { ScreensaverTick(); }
            catch (Exception ex) { Log.Error("screensaver", ex); ExitScreensaver(); }
        };
        _screensaverTimer.Start();
    }

    /// <summary>有页面、菜单、侧栏开着，或刚有输入：不进屏保（开着的屏保也退出）。</summary>
    private bool ScreensaverCovered => _cs == null || _ccOpen || LsOpenNow || SpOpenNow || _rq != null || _rs != null || _rm != null || CpActive || _cgp != null;

    private bool ScreensaverBlocked => ScreensaverCovered || _drag != null || NowMs < _screensaverPauseUntil;

    private void ScreensaverTick()
    {
        if (_screensaverStopped) return;
        UpdateScreensaverPower();
        bool foreground = ScreensaverForeground;
        if (_screensaverActive)
        {
            // 退到后台立即退出，回来后重新计算空闲时间。
            if (!_prefs.Screensaver || !foreground || ScreensaverCovered)
            {
                ExitScreensaver();
                _lastInput = NowMs;
                return;
            }
            RefreshScreensaverClock();
            if (NowMs >= _screensaverNextSwitch) CcSaverShow();
            return;
        }
        if (!foreground || ScreensaverBlocked)
        {
            _lastInput = NowMs;
            return;
        }
        if (ScreensaverPolicy.CanStart(_prefs.Screensaver, foreground, false, NowMs, _lastInput, _prefs.ScreensaverIdleSeconds))
            EnterScreensaver();
    }

    /// <summary>只消费唤醒动作；调用方收到 true 后须直接返回，不能接着启动游戏或切换设置。</summary>
    public bool ConsumeScreensaverWake()
    {
        if (!_screensaverActive) return false;
        ExitScreensaver();
        MarkInput();
        return true;
    }

    private bool EnterScreensaver()
    {
        if (_screensaverActive || _screensaverStopped || !ScreensaverForeground || ScreensaverBlocked) return false;
        if (_lm != null) return false;
        if (!CcSaverEnter()) return false;
        _screensaverActive = true;
        UpdateScreensaverPower();
        CcSaverShow(first: true);
        Log.Info("screensaver entered");
        return true;
    }

    private void ExitScreensaver()
    {
        if (!_screensaverActive) return;
        _screensaverActive = false;
        UpdateScreensaverPower();
        CcSaverExit();
        _lastInput = NowMs;
        Log.Info("screensaver exited");
    }

    /// <summary>游戏启动窗口出现前暂缓自动屏保；切到后台时也会重新计时。</summary>
    private void HoldScreensaverForLaunch()
    {
        ExitScreensaver();
        _screensaverPauseUntil = NowMs + 90_000;
        _lastInput = NowMs;
    }

    private void OnScreensaverWindowActivation(bool active)
    {
        if (!active)
        {
            ExitScreensaver();
            _screensaverWakeKey = null;
            _screensaverWakePointers.Clear();
            GamepadInputBlocked = false;
        }
        _lastInput = NowMs;
    }

    private void RefreshScreensaverClock(bool force = false)
    {
        if (_screensaverActive && _ccSs != null) CcSaverPaintClock(force);
    }

    private void StopScreensaver()
    {
        _screensaverStopped = true;
        _screensaverTimer?.Stop();
        _screensaverTimer = null;
        ExitScreensaver();
    }
}
