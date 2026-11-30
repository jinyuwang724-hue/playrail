// Steam / 本地页（单行样式的网格）的排序与筛选（11-30 jinyu）：网格里按 X 打开一张二级页：
//   排序：最近游玩 / 名称 / 游玩时长；筛选：全部 / 已安装 / 玩过 / 没玩过。
// 两项存在 ui.ini（gridSort / gridFilter），Steam 和本地共用；改了马上重排当前页，焦点留在原来那款游戏上。
using ClawLibrary.Data;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private static readonly string[] CgSorts = { "最近游玩", "名称", "游玩时长" };
    private static readonly string[] CgFilters = { "全部", "已安装", "玩过", "没玩过" };

    private List<LibraryItem> CgSortFilter(IEnumerable<LibraryItem> items)
    {
        var list = _prefs.GridFilter switch
        {
            1 => items.Where(g => g.Installed),
            2 => items.Where(g => g.LastPlayed is > 0 || g.PlaytimeH is > 0),
            3 => items.Where(g => g.LastPlayed is not > 0 && g.PlaytimeH is not > 0),
            _ => items,
        };
        return _prefs.GridSort switch
        {
            1 => list.OrderBy(g => g.Title, StringComparer.Create(new System.Globalization.CultureInfo("zh-CN"), true)).ToList(),
            2 => list.OrderByDescending(g => g.PlaytimeH ?? 0).ThenByDescending(g => g.LastPlayed ?? long.MinValue).ToList(),
            _ => list.ToList(),   // 进来时已经按最近游玩排好
        };
    }

    private void CgOpenSort(CsPage page)
    {
        Cue(Sfx.ModalShow);
        var item = page.Sel >= 0 && page.Sel < page.Items.Count ? page.Items[page.Sel] : new LibraryItem { Id = "__sort", Title = "排序与筛选", Kind = ItemKind.Game };
        RsOpen(item, page, new RsPage
        {
            Title = "排序与筛选",
            NoY = true,
            Build = () => new()
            {
                new RsRow
                {
                    Kind = RsKind.Pick, Icon = "filter", Title = "排序", Value = CgSorts[_prefs.GridSort],
                    Options = CgSorts, Current = () => _prefs.GridSort, Choose = i => CgApply(_prefs with { GridSort = i }),
                },
                new RsRow
                {
                    Kind = RsKind.Pick, Icon = "filter", Title = "筛选", Value = CgFilters[_prefs.GridFilter],
                    Options = CgFilters, Current = () => _prefs.GridFilter, Choose = i => CgApply(_prefs with { GridFilter = i }),
                },
            },
        });
    }

    /// <summary>存下来，当前页原地重排；焦点停在原来那款（筛掉了就回第一款）。</summary>
    private void CgApply(UiPrefs next)
    {
        if (next == _prefs) return;
        _csSpotForce = CsSpotItem()?.Id;
        SaveUi(next);
        CsRebuild();
        // 二级页挂在旧页面上：跟着新页面一起，内容不用重画
        RsRefresh();
    }
}
