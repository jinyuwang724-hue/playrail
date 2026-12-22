// 搜索用的别名：每款游戏的中英日文名、别名、简称。游戏一进库就自动补（Steam 装的、手动加的都一样），不用维护：
//   1. Steam 自己存在本机的各语言名字（appinfo.vdf），断网也有；
//   2. 有网时去 Wikidata（按 Steam 编号，没有编号的按名字）和 VNDB（视觉小说）取一次，存进 search-names.json，之后断网照用。
// 只发 Steam 编号 / 游戏名，不带任何账号信息。取不到就记下时间过后再试；名字改了会重新取。
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ClawLibrary.Data;

public static class SearchNames
{
    /// <summary>Steam：商店编号（快捷方式没有）；Vndb：刮削时认出的编号。</summary>
    public sealed record Query(string Id, string Title, string? Steam, string? Vndb);
    private sealed record Saved(string Title, DateTime At, List<string> Names);

    private static readonly object Gate = new();
    private static Dictionary<string, Saved>? _saved;
    private static readonly HttpClient Http = Client();
    private static int _busy;
    /// <summary>每次补到新名字加一，搜索索引看它决定要不要重建。</summary>
    public static int Version;

    private static HttpClient Client()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(40) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("GameLibrarySearch", "1.0"));
        return c;
    }

    private static Dictionary<string, Saved> Load(string file)
    {
        if (_saved != null) return _saved;
        var map = new Dictionary<string, Saved>();
        try
        {
            if (File.Exists(file))
                foreach (var (id, v) in JsonNode.Parse(File.ReadAllText(file))!.AsObject())
                    map[id] = new Saved(v!["title"]!.GetValue<string>(), DateTime.Parse(v["at"]!.GetValue<string>(), null, System.Globalization.DateTimeStyles.RoundtripKind),
                        v["names"]!.AsArray().Select(n => n!.GetValue<string>()).ToList());
        }
        catch (Exception ex) { Log.Warn($"search names: {ex.Message}"); }
        return _saved = map;
    }

    public static List<string> Of(string file, string id)
    {
        lock (Gate) return Load(file).TryGetValue(id, out var s) ? s.Names : new();
    }

    /// <summary>缺名字的（新加的、改了名的、太久没更新的）去取一次。同时只跑一个；返回 false = 网络不通，晚点再叫。</summary>
    public static async Task<bool> FillAsync(string file, List<Query> games)
    {
        List<Query> todo;
        lock (Gate)
        {
            var saved = Load(file);
            todo = games.Where(g => g.Title.Length > 0 && (!saved.TryGetValue(g.Id, out var s) || s.Title != g.Title
                || DateTime.UtcNow - s.At > TimeSpan.FromDays(s.Names.Count > 0 ? 90 : 14))).ToList();
        }
        if (todo.Count == 0) return true;
        if (Interlocked.Exchange(ref _busy, 1) == 1) return true;
        try
        {
            int got = 0;
            foreach (var part in todo.Chunk(60))
            {
                var found = part.ToDictionary(g => g.Id, _ => new List<string>());
                if (!await Wikidata(part, found) || !await Vndb(part, found)) return false;
                lock (Gate)
                {
                    var saved = Load(file);
                    foreach (var g in part) saved[g.Id] = new Saved(g.Title, DateTime.UtcNow, found[g.Id].Select(n => n.Trim()).Where(n => n.Length is > 0 and <= 80).Distinct(StringComparer.OrdinalIgnoreCase).Take(40).ToList());
                    Write(file, saved);
                }
                got += found.Count(f => f.Value.Count > 0);
                Version++;
            }
            Log.Info($"search names: {todo.Count} looked up, {got} with aliases");
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or JsonException or InvalidOperationException)
        {
            Log.Info($"search names: {ex.GetType().Name}, will retry");
            return false;
        }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    // ---------------- 商店标签：编号 → 中文名（农场模拟、竞速、仙侠……），全站一份，取一次存着 ----------------

    private static Dictionary<uint, string>? _tags;

    public static Dictionary<uint, string> Tags(string file)
    {
        lock (Gate)
        {
            if (_tags != null) return _tags;
            var map = new Dictionary<uint, string>();
            try
            {
                if (File.Exists(file)) foreach (var t in JsonNode.Parse(File.ReadAllText(file))!.AsArray()) map[t!["tagid"]!.GetValue<uint>()] = t["name"]!.GetValue<string>();
            }
            catch (Exception ex) { Log.Warn($"search tags: {ex.Message}"); }
            return _tags = map;
        }
    }

    public static async Task<bool> FillTagsAsync(string file)
    {
        if (File.Exists(file) && DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < TimeSpan.FromDays(90) && Tags(file).Count > 0) return true;
        try
        {
            string json = await Http.GetStringAsync("https://store.steampowered.com/tagdata/populartags/schinese");
            if (JsonNode.Parse(json) is not JsonArray { Count: > 0 }) return false;
            string tmp = file + ".tmp";
            await File.WriteAllTextAsync(tmp, json);
            File.Move(tmp, file, overwrite: true);
            lock (Gate) _tags = null;
            Version++;
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or JsonException) { return false; }
    }

    private static void Write(string file, Dictionary<string, Saved> saved)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string tmp = file + ".tmp";
        using (var st = File.Create(tmp))
        using (var w = new Utf8JsonWriter(st, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            foreach (var (id, s) in saved)
            {
                w.WriteStartObject(id);
                w.WriteString("title", s.Title);
                w.WriteString("at", s.At.ToString("o"));
                w.WriteStartArray("names");
                foreach (var n in s.Names) w.WriteStringValue(n);
                w.WriteEndArray();
                w.WriteEndObject();
            }
            w.WriteEndObject();
        }
        File.Move(tmp, file, overwrite: true);
    }

    // ---------------- Wikidata ----------------

    private const string Langs = "\"zh\",\"zh-hans\",\"zh-cn\",\"zh-hant\",\"zh-tw\",\"zh-hk\",\"en\",\"ja\",\"mul\"";

    private static async Task<bool> Wikidata(Query[] games, Dictionary<string, List<string>> found)
    {
        var bySteam = games.Where(g => g.Steam != null).ToLookup(g => g.Steam!, g => g.Id);
        if (bySteam.Count > 0)
        {
            string vals = string.Join(' ', bySteam.Select(g => $"\"{g.Key}\""));
            await Sparql($"SELECT DISTINCT ?k ?l WHERE {{ VALUES ?k {{ {vals} }} ?i wdt:P1733 ?k . ?i rdfs:label|skos:altLabel ?l . FILTER(LANG(?l) IN ({Langs})) }}",
                (k, l) => { foreach (var id in bySteam[k]) found[id].Add(l); });
        }
        // 手动加的：名字（任一语言的正名 / 别名）完全一样、而且是电子游戏的那一项
        var byName = games.Where(g => g.Steam == null && g.Title.Length >= 2).ToLookup(g => g.Title, g => g.Id);
        if (byName.Count > 0)
        {
            string Lit(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", " ").Replace("\r", " ") + "\"";
            string vals = string.Join(' ', byName.SelectMany(g => new[] { "zh", "zh-hans", "zh-cn", "en", "ja", "mul" }.Select(l => $"({Lit(g.Key)} {Lit(g.Key)}@{l})")));
            await Sparql($"SELECT DISTINCT ?k ?l WHERE {{ VALUES (?k ?n) {{ {vals} }} ?i rdfs:label|skos:altLabel ?n . ?i wdt:P31/wdt:P279? wd:Q7889 . ?i rdfs:label|skos:altLabel ?l . FILTER(LANG(?l) IN ({Langs})) }}",
                (k, l) => { foreach (var id in byName[k]) found[id].Add(l); });
        }
        return true;
    }

    private static async Task Sparql(string query, Action<string, string> row)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://query.wikidata.org/sparql") { Content = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("query", query) }) };
        req.Headers.Accept.ParseAdd("application/sparql-results+json");
        using var resp = await Http.SendAsync(req);
        resp.EnsureSuccessStatusCode();
        var node = JsonNode.Parse(await resp.Content.ReadAsStringAsync());
        foreach (var b in node!["results"]!["bindings"]!.AsArray()) row(b!["k"]!["value"]!.GetValue<string>(), b["l"]!["value"]!.GetValue<string>());
    }

    // ---------------- VNDB ----------------

    private static async Task<bool> Vndb(Query[] games, Dictionary<string, List<string>> found)
    {
        void Take(JsonNode? vn, string id)
        {
            if (vn == null) return;
            var l = found[id];
            if (vn["title"]?.GetValue<string>() is { } t) l.Add(t);
            foreach (var a in vn["aliases"]?.AsArray() ?? new()) if (a != null) l.Add(a.GetValue<string>());
            foreach (var x in vn["titles"]?.AsArray() ?? new())
                if (x?["lang"]?.GetValue<string>() is "ja" or "en" or "zh-Hans" or "zh-Hant" && x["title"]?.GetValue<string>() is { } n) { l.Add(n); if (x["lang"]!.GetValue<string>() == "ja" && x["latin"]?.GetValue<string>() is { } r) l.Add(r); }
        }
        var steam = games.Where(g => g.Steam != null && g.Vndb == null).ToLookup(g => g.Steam!, g => g.Id);
        if (steam.Count > 0)
        {
            string or = string.Join(',', steam.Select(g => $"[\"extlink\",\"=\",[\"steam\",{g.Key}]]"));
            var r = await VndbPost("release", $"{{\"filters\":[\"or\",{or}],\"fields\":\"extlinks{{id,name}},vns{{id,title,aliases,titles{{title,latin,lang}}}}\",\"results\":100}}");
            foreach (var rel in r["results"]!.AsArray())
                foreach (var app in rel!["extlinks"]!.AsArray().Where(e => e!["name"]!.GetValue<string>() == "steam").Select(e => e!["id"]!.ToString()).Distinct())
                    if (rel["vns"]!.AsArray() is { Count: 1 } one) foreach (var id in steam[app]) Take(one[0], id);
        }
        var known = games.Where(g => g.Vndb is { } v && v.Length > 1 && v[0] == 'v' && v[1..].All(char.IsDigit)).ToLookup(g => g.Vndb!, g => g.Id);
        if (known.Count > 0)
        {
            string or = string.Join(',', known.Select(g => $"[\"id\",\"=\",\"{g.Key}\"]"));
            var r = await VndbPost("vn", $"{{\"filters\":[\"or\",{or}],\"fields\":\"title,aliases,titles{{title,latin,lang}}\",\"results\":100}}");
            foreach (var vn in r["results"]!.AsArray()) foreach (var id in known[vn!["id"]!.GetValue<string>()]) Take(vn, id);
        }
        return true;
    }

    private static async Task<JsonNode> VndbPost(string what, string body)
    {
        using var resp = await Http.PostAsync("https://api.vndb.org/kana/" + what, new StringContent(body, Encoding.UTF8, "application/json"));
        resp.EnsureSuccessStatusCode();
        return JsonNode.Parse(await resp.Content.ReadAsStringAsync())!;
    }
}
