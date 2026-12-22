// Cocoon 主题色：预设、自定义取色，变更后刷新所有在场表面（12-16 jinyu：只保留 Cocoon 一套界面）。
namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private void ApplyCocoonPreset(int index)
    {
        index = Math.Clamp(index, 0, CocoonPalette.Presets.Length - 1);
        _cpSwatchFocus = index;
        if (_prefs.CocoonTheme == index) return;
        SaveUi(_prefs with { CocoonTheme = index });
        RefreshCocoonThemeVisuals();
    }

    private void ApplyCocoonCustom(string startHex, string endHex, int? harmony = null)
    {
        var next = _prefs with
        {
            CocoonTheme = -1,
            CocoonCustomStart = startHex.ToLowerInvariant(),
            CocoonCustomEnd = endHex.ToLowerInvariant(),
            CocoonHarmony = harmony ?? _prefs.CocoonHarmony,
        };
        SaveUi(next);
        RefreshCocoonThemeVisuals();
    }

    /// <summary>Cocoon 主题色变更后立即刷新所有在场表面、焦点框缓存、侧栏与单行首页。</summary>
    private void RefreshCocoonThemeVisuals()
    {
        CurClearCache();
        foreach (var cv in _cpViews.Values)
        {
            cv.HeadKey = cv.LeftKey = cv.SelKey = cv.ListKey = "";
            CurRefreshTheme(cv.Cur);
        }
        if (_cgp != null)
        {
            _cgp.HeadKey = _cgp.LeftKey = _cgp.SelKey = _cgp.PanelLiveKey = _cgp.ListKey = "";
            _cgp.ModalHeadKey = _cgp.ModalBodyKey = _cgp.ModalListKey = "";
            CurRefreshTheme(_cgp.Cur);
            CurRefreshTheme(_cgp.ModalCur);
        }
        if (_csh != null)
        {
            _csh.HeadKey = _csh.LeftKey = "";
            if (_csh.FavS != null) CshPaintFavSurf(_csh.FavS, CsRaster);
            CurRefreshTheme(_csh.Cur);
            CurRefreshTheme(_csh.VCur);
            CurRefreshTheme(_csh.MCur);
            if (CshActive) CshRefresh();
        }
        if (_sp != null) SpDispose(instant: true);
        if (_ls is { Open: true } ls) { LsBuildRows(ls); CurRefreshTheme(ls.Cur); }
        if (_cs?.Page is { } page && page.Rw is { Disposed: false } rw)
        {
            rw.Drawn = "";
            if (rw.Sharp != null) RwPaintPanels(page);
            RwPaintRing(rw);
            RwPaintCursorStatic(page);
            if (rw.XCur != null) CurRefreshTheme(rw.XCur);
            CgRefreshTheme(page);
            foreach (var csCase in page.Cases.Values)
                if (csCase.Label != null) { csCase.Label.Parent?.Children.Remove(csCase.Label); csCase.Label.Dispose(); csCase.Label = null; }
            RwMarkRunning(page);
        }
        if (_ak != null) AkPaint(_ak);
        if (_stOpen) Repaint();
        else if (CpActive) CpPaint();
    }
}
