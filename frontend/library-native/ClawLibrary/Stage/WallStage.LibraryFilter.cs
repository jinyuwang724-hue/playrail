using ClawLibrary.Data;
using ClawLibrary.Engine;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private bool _libraryArtBuilding, _libraryArtBuildAgain;

    private void SetSteamInstalledOnly(bool installedOnly)
    {
        if (_prefs.SteamInstalledOnly == installedOnly) return;
        SaveUi(_prefs with { SteamInstalledOnly = installedOnly });
        Library.SteamInstalledOnly = installedOnly;
        ApplyLibrarySnapshot(_lib.Refilter(_steamRoot != null ? Steam.ReadInstalled(_steamRoot) : null));
        Log.Info($"Steam library scope applied immediately: installed only={installedOnly}, {_lib.Games.Count} games");
    }

    /// <summary>换上新的游戏库快照（Steam 范围、添加 / 移除本地游戏之后）：游戏库页面原地重建。</summary>
    private void ApplyLibrarySnapshot(Library next, bool preservePosition = false)
    {
        string? MatchId(string? id)
        {
            if (id == null || next.ById.ContainsKey(id)) return id;
            // Steam 接受快捷方式时可能分配新的编号；仍把它当作刚才那款本地游戏。
            string? exe = Lookup(id)?.LocalExePath;
            return exe == null ? id : next.Games.FirstOrDefault(g => string.Equals(g.LocalExePath, exe, StringComparison.OrdinalIgnoreCase))?.Id ?? id;
        }
        if (preservePosition) _ccGameId = MatchId(_ccGameId);
        _lib = next;
        if (_ccGameId != null && !_lib.Games.Any(g => g.Id == _ccGameId)) { _ccGameId = null; _ccGameArt = null; }
        _allTabs = null;
        ApplyTabPrefs();
        _ = BuildMissingArtAsync();
        Repaint();
        CsRebuild();
    }

    // 切换范围可能补进没有封面的游戏；把补图请求串行合并，避免和启动补图并发写同一套文件。
    private async Task BuildMissingArtAsync()
    {
        if (_libraryArtBuilding) { _libraryArtBuildAgain = true; return; }
        _libraryArtBuilding = true;
        try
        {
            do { _libraryArtBuildAgain = false; await BuildMissingArtBatchAsync(); }
            while (_libraryArtBuildAgain);
        }
        finally { _libraryArtBuilding = false; }
    }
}
