// 搜索索引（12-23 jinyu：像搜索引擎那样，记得个大概也能搜到；新加的游戏要自动有）。匹配规则在 Data/GameSearch.cs，别名在 Data/SearchNames.cs。
// 不看游戏是怎么来的：游戏库在前台时每分钟对一遍名单，多了、改名了就重建索引（拼音、首字母、错字马上可用），再去补别名；没网就过十分钟再试。
using ClawLibrary.Data;

namespace ClawLibrary.Stage;

public sealed partial class WallStage
{
    private GameSearch? _find;
    private string _findSig = "";
    private bool _findBusy;
    private DateTime _findRetry;
    private Dictionary<string, (List<string> Names, List<uint> Tags)>? _findSteam;
    private int _findSteamCount;

    private static string SearchNamesPath => Path.Combine(App.CacheDir, "search-names.json");
    private static string SearchTagsPath => Path.Combine(App.CacheDir, "search-tags.json");

    private static string? SearchSteamId(LibraryItem g, Dictionary<string, string> meta)
    {
        string id = g.Platform == "steam" ? g.Id : meta.GetValueOrDefault(LocalScrape.IdKey("steam"), "");
        return uint.TryParse(id, out var n) && n < 0x80000000 ? id : null;   // 大的是非 Steam 快捷方式
    }

    private async Task SearchIndexLoopAsync()
    {
        await Task.Delay(8000);   // 让开启动
        while (true)
        {
            try { if (GetForegroundWindow() == _windowHandle) await SearchIndexRefresh(); }
            catch (Exception ex) { Log.Error("search index", ex); }
            await Task.Delay(60_000);
        }
    }

    /// <summary>名单变了就在后台重建索引，再联网补缺的别名，补到了再建一次。</summary>
    private async Task SearchIndexRefresh()
    {
        if (_findBusy) return;
        _findBusy = true;
        try
        {
            await SearchIndexBuild();
            if (DateTime.UtcNow < _findRetry) return;
            var ask = _lib.Games.Where(g => g.Kind == ItemKind.Game).Select(g =>
            {
                var m = RwMetaOf(g);
                return new SearchNames.Query(g.Id, _rwOrigTitle.GetValueOrDefault(g.Id, g.Title), SearchSteamId(g, m), m.GetValueOrDefault(LocalScrape.IdKey("vndb")));
            }).ToList();
            bool ok = await Task.Run(async () => await SearchNames.FillTagsAsync(SearchTagsPath) & await SearchNames.FillAsync(SearchNamesPath, ask));
            if (!ok) _findRetry = DateTime.UtcNow.AddMinutes(10);
            await SearchIndexBuild();
        }
        finally { _findBusy = false; }
    }

    private async Task SearchIndexBuild()
    {
        var (sig, docs) = SearchDocs();
        if (sig == _findSig && _find != null) return;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var ix = await Task.Run(() => new GameSearch(docs()));
        _find = ix;
        _findSig = sig;
        Log.Info($"search index: {_lib.Games.Count} games in {sw.ElapsedMilliseconds} ms");
        if (_srState is { } s && s.Query.Length > 0) { string q = s.Query; s.Query = ""; SrSearch(s, q); }   // 正开着搜索：结果跟着更新
    }

    /// <summary>名单的指纹和（在后台线程上展开的）索引内容。</summary>
    private (string Sig, Func<List<GameSearch.Doc>> Docs) SearchDocs()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var games = _lib.Games.Where(g => g.Kind == ItemKind.Game).Select(g =>
        {
            var m = RwMetaOf(g);
            double recent = g.LastPlayed is { } t ? Math.Clamp(1 - (now - t) / (86400.0 * 180), 0, 1) : 0;
            return (g.Id, Steam: SearchSteamId(g, m), Names: new[] { g.Title, _rwOrigTitle.GetValueOrDefault(g.Id), m.GetValueOrDefault("original"), g.Main, g.Kicker, g.Tail },
                Extra: m.GetValueOrDefault("developer") ?? g.Subtitle, Bonus: recent * 0.7 + (g.Installed ? 0.3 : 0));
        }).ToList();
        var h = new HashCode();
        foreach (var g in games) { h.Add(g.Id); h.Add(g.Names[0]); h.Add(g.Names[2]); h.Add((int)(g.Bonus * 10)); }
        string sig = $"{games.Count}:{h.ToHashCode()}:{Volatile.Read(ref SearchNames.Version)}", root = _steamRoot ?? "";
        return (sig, () =>
        {
            var ids = games.Select(g => g.Steam).OfType<string>().ToHashSet();
            if (root.Length > 0 && (_findSteam == null || _findSteamCount != ids.Count)) { _findSteam = Steam.LocalizedNames(root, ids); _findSteamCount = ids.Count; }
            var tags = SearchNames.Tags(SearchTagsPath);
            return games.Select(g =>
            {
                var st = g.Steam != null && _findSteam != null ? _findSteam.GetValueOrDefault(g.Steam) : default;
                return new GameSearch.Doc(g.Id, g.Names.Concat(st.Names ?? new()).Concat(SearchNames.Of(SearchNamesPath, g.Id)), g.Extra, g.Bonus,
                    st.Tags?.Select(t => tags.GetValueOrDefault(t)).OfType<string>().ToList());
            }).ToList();
        });
    }

    /// <summary>搜索：最像的在前。索引还没好（刚启动就搜）就当场建。</summary>
    private List<LibraryItem> SearchItems(string query)
    {
        if (_find == null) { var (sig, docs) = SearchDocs(); _find = new GameSearch(docs()); _findSig = sig; }
        return _find.Find(query).Select(id => _lib.ById.GetValueOrDefault(id)).OfType<LibraryItem>().ToList();
    }
}
