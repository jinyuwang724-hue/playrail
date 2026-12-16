using System.Numerics;
using ClawLibrary.Engine;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private readonly TouchPointerGesture _pagePointer = new();
    private TouchSurface _settingsTouchSurface;
    private string? _settingsTouchKey;

    private TouchSurface PointerSurface
    {
        get
        {
            if (_ob != null) return new(1, (int)_obStep, _obLang);
            if (_lm is { Leaving: false }) return new(3);
            if (_agOpen) return new(4, (int)_agPage * 100 + _agTab, _agOffKind == null ? 0 : 1);
            if (_shOpen) return new(5, _shTab * 4 + (_shViewer ? 1 : 0) + (_shFilterOpen ? 2 : 0), (int)_shStyle + _shVersion * 10, _shViewer ? ShViewerShot()?.Path : null);

            if (_gpOpen || GsPadPicking) return new(7, _gpCat, (int?)_gpPicker?.Level ?? -1,
                $"{_gsItem?.Id}:{_gpPicker?.Source}:{_gpPicker?.Tab}:{_gpPicker?.Act}:{_gpPicker?.Group}");
            if (_stOpen) return new(8, _stCat, _stVersion, _gsItem?.Id);
            if (_syOpen) return new(9, _syUpdatesOpen ? 1 : 0, _syVersion);
            if (_perfOpen) return new(10, _perfCurveEdit ? 1 : 0, _perfVersion);
            if (_dsOpen) return new(11);
            if (_ccOpen) return new(12);
            return new(13, _cs?.Page?.Tab ?? 0);
        }
    }

    private static bool PointerEditor(object source)
    {
        for (var element = source as DependencyObject; element != null; element = VisualTreeHelper.GetParent(element))
            if (element is TextBox or PasswordBox) return true;
        return false;
    }

    private bool UseSettingsPointer(double x, double y)
    {
        if (CgpActive || !SettingsPageOpen || _agOpen || _shOpen || GsArtMode) return false;
        if (!GsPadMapMode) return true;
        // Embedded controller diagram and the settings above it have separate hit maps.
        return x / _ccK < StRightX || SettingsTargetAt(x, y) != null;
    }

    private string? SettingsTouchIdentity(SettingsPointerTarget? target)
    {
        if (target is not { } hit) return null;
        if (SettingsHasList && hit.Kind is not (SettingsTargetKind.Category or SettingsTargetKind.Action))
            return hit.Row >= 0 && hit.Row < SettingsRows.Count ? SettingsRows[hit.Row].EditId ?? SettingsRows[hit.Row].Title : null;
        return $"{hit.Kind}:{hit.Row}:{hit.Choice}";
    }

    private double SettingsGpX(double screenX) => screenX / _ccK - (GsPadPicking ? GsPadDx : 0);
}
