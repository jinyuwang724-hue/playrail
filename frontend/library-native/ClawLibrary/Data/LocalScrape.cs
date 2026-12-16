// 本地游戏识别（11-29 jinyu 定的固定流程，原型在 tools/scrape-prototype，D:\gal 30 款规则版自动认对 23、认错 0）：
//   1 收集线索：exe 文件名 / 文件说明 / 公司名、引擎指纹、steam_appid.txt、文件夹名里的 (v12345) / RJ 号
//   2 名称清洗：一个文件夹出几个候选名；去版本词，续作标记（数字、Vol、SS、FD、+、II）保留
//   3 查数据库：视觉小说和引擎不明的查 VNDB；都查 Steam 国区和美区；拉丁字母名再查 SteamGridDB、LaunchBox 本地索引
//   4 判定：完全一致 100、去版本词 / Vol 后一致 90、包含 75、前缀 62；续作标记对不上最多 40；短 exe 名最多 70；
//          ≥ 90 且没有同分对手 = 自动，60–89 = 待确认，更低 = 没找到
//   5 按编号取：资料 Steam（中文）→ VNDB → Bangumi（日文原名精确匹配，中文简介）；
//          图按 Steam 标准五种（竖封面 600×900、横封面 920×430、背景 3840×1240、标志、图标），来源 SteamGridDB → Steam 官方 → VNDB
//   6 编号（Steam / VNDB / SteamGridDB / Bangumi）记在游戏库的 game-meta.json 里，重新识别从第 5 步开始。
using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ClawLibrary.Data;

public sealed class LsClue
{
    public string Folder = "", FolderName = "";
    public string? MainExe;
    public List<string> Exes = new(), Texts = new();
    public Dictionary<string, string> Ids = new();
    public string? Company, Engine;
    /// <summary>vn / rpg / pc</summary>
    public string Kind = "pc";
}

public sealed record LsName(string Name, string Why);

public sealed class LsCand
{
    public string Source = "", Id = "", Name = "";
    public List<string> Titles = new();
    public string Year = "";
    public List<string> Dev = new();
    /// <summary>选匹配页的小图（VNDB 封面 / Steam 胶囊图），可能为空。</summary>
    public string? Thumb;
    /// <summary>选匹配页第二行：中文名（有的话）。</summary>
    public string? Zh;
    public string Key => $"{Source}:{Id}";
}

public sealed class LsScored
{
    public int Score;
    public string Why = "";
    public required LsCand C;
    public int Supports;
    public (int Len, int Strength) Spec;
}

public sealed class LsResult
{
    /// <summary>auto / confirm / none</summary>
    public string State = "none";
    public LsScored? Top;
    public List<LsScored> Ranked = new();
    public List<LsName> Names = new();
    public required LsClue Clue;
    public string Why = "";
}

public sealed record LsArt(string Url, string Thumb, int W, int H, string Src)
{
    public bool SteamSize(string kind) => LocalScrape.IsSteamSize(kind, W, H);
}

public sealed class LsFetched
{
    public Dictionary<string, string> Ids = new();
    /// <summary>字段 → (值, 来源)。字段名和 game-meta 一致：title / original / developer / publisher / released / genre / description。</summary>
    public Dictionary<string, (string V, string Src)> Fields = new();
    /// <summary>图种（p / header / hero / logo / icon）→ 候选，按来源顺序（SteamGridDB → Steam 官方 → VNDB）。</summary>
    public Dictionary<string, List<LsArt>> Art = new();
    public string? First(string kind) => Art.TryGetValue(kind, out var l) && l.Count > 0 ? l[0].Url : null;
}

public static class LocalScrape
{
    public static readonly (string Kind, string Title, string Size)[] Kinds =
        { ("p", "竖封面", "600×900"), ("header", "横封面", "920×430"), ("hero", "背景", "3840×1240"), ("logo", "标志", "PNG"), ("icon", "图标", "256×256") };

    private static readonly HttpClient Http = MakeHttp();
    private static readonly Dictionary<string, JsonNode?> Cache = new();
    private static readonly SemaphoreSlim VndbGate = new(1, 1);
    private static DateTime _vndbLast;

    private static HttpClient MakeHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Playrail/1.0 (+https://github.com/jinyuwang724-hue/playrail)");
        return h;
    }

    // ================================================================ 1 收集线索

    private static readonly string[] SkipExe =
    {
        "unins", "uninst", "setup", "install", "instlnch", "config", "crash", "update", "redist", "vcredist", "dxsetup", "dotnet", "7z", "patch",
        "register", "settings", "oalinst", "directx", "bhvc", "esufor", "isesufor", "pcinformationviewer", "uninstaller", "onlineupdater", "delfile",
        "bootmenu", "3dconfig", "python", "crashpad", "notification_helper", "unitycrashhandler", "ue4prereq", "cefsharp", "安装", "注意", "卸载", "设置", "注册表",
    };
    private static readonly Regex EngineWords = new(@"(?i)^todo:|tvp|kirikiri|scripting platform|^\s*cs2\s*$|buriko|ethornell|microsoft|redistributable|openal|directx|unity|unreal|renpy|nw\.js|electron|file integrity|digital signature", RegexOptions.Compiled);
    private static readonly Regex EngineExe = new(@"(?i)^(cs2|bgi(_chs)?|ai6win(_cn)?|start|launcher|game|play|main|run|siglus.*|tvp.*|krkr.*|nw|python.*)$", RegexOptions.Compiled);

    /// <summary>path 是游戏文件夹或主程序。没有游戏程序（图片、压缩包）返回 null。</summary>
    public static LsClue? Collect(string path)
    {
        string folder = File.Exists(path) ? Path.GetDirectoryName(path) ?? path : path;
        var clue = new LsClue { Folder = folder, FolderName = Path.GetFileName(folder.TrimEnd('\\', '/')), MainExe = File.Exists(path) ? path : null };
        // 主程序在 game / bin 这类通用名的子文件夹里：用上一级的名字
        if (Regex.IsMatch(clue.FolderName, @"(?i)^(game|bin|bin64|x64|win64|data|app)$") && Path.GetDirectoryName(folder.TrimEnd('\\')) is { } up)
            clue.FolderName = Path.GetFileName(up.TrimEnd('\\'));
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var special = new List<string>();
        var exes = new List<(long Size, string Path)>();
        void Walk(string dir, int depth)
        {
            IEnumerable<string> fs, ds;
            try { fs = Directory.EnumerateFiles(dir).ToList(); ds = depth < 2 ? Directory.EnumerateDirectories(dir).ToList() : Array.Empty<string>(); }
            catch { return; }
            foreach (var f in fs)
            {
                string n = Path.GetFileName(f), low = n.ToLowerInvariant();
                files.Add(low);
                if (low.EndsWith(".exe") && !SkipExe.Any(low.Contains)) { try { exes.Add((new FileInfo(f).Length, f)); } catch { } }
                if (low == "steam_appid.txt" || low.StartsWith("goggame-") && low.EndsWith(".info") || low is "app.info" or "system.json") special.Add(f);
            }
            foreach (var d in ds) Walk(d, depth + 1);
        }
        Walk(folder, 0);
        if (exes.Count == 0 && clue.MainExe == null) return null;
        var ordered = exes.OrderByDescending(e => e.Size).Select(e => e.Path).ToList();
        if (clue.MainExe != null) { ordered.RemoveAll(p => string.Equals(p, clue.MainExe, StringComparison.OrdinalIgnoreCase)); ordered.Insert(0, clue.MainExe); }
        ordered = ordered.GroupBy(p => Path.GetFileName(p).ToLowerInvariant()).Select(g => g.First()).ToList();
        clue.Exes = ordered.Take(6).Select(Path.GetFileName).OfType<string>().ToList();
        foreach (var exe in ordered.Take(4))
        {
            try
            {
                var vi = FileVersionInfo.GetVersionInfo(exe);
                foreach (var v in new[] { vi.FileDescription, vi.ProductName })
                    if (!string.IsNullOrWhiteSpace(v) && !EngineWords.IsMatch(v) && !clue.Texts.Contains(v.Trim())) clue.Texts.Add(v.Trim());
                if (!string.IsNullOrWhiteSpace(vi.CompanyName) && !EngineWords.IsMatch(vi.CompanyName)) clue.Company ??= vi.CompanyName.Trim();
            }
            catch { }
        }
        foreach (var f in special)
        {
            string low = Path.GetFileName(f).ToLowerInvariant();
            string text;
            try { text = File.ReadAllText(f); } catch { continue; }
            if (low == "steam_appid.txt" && text.Trim().All(char.IsDigit) && text.Trim().Length > 0) clue.Ids["steam"] = text.Trim();
            else if (low.StartsWith("goggame-"))
            {
                try { var g = JsonNode.Parse(text); clue.Ids["gog"] = g?["gameId"]?.ToString() ?? ""; if (g?["name"]?.ToString() is { Length: > 0 } nm) clue.Texts.Add(nm); } catch { }
            }
            else if (low == "app.info")
            {
                var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
                if (lines.Count >= 2) { clue.Texts.Add(lines[1]); clue.Company ??= lines[0]; }
            }
            else if (low == "system.json")
            {
                try { if (JsonNode.Parse(text)?["gameTitle"]?.ToString() is { Length: > 0 } t) clue.Texts.Add(t); } catch { }
            }
        }
        if (Regex.Match(clue.FolderName, @"\b(RJ|VJ|BJ)\d{6,8}\b", RegexOptions.IgnoreCase) is { Success: true } rj) clue.Ids["dlsite"] = rj.Value.ToUpperInvariant();
        if (Regex.Match(clue.FolderName, @"[(\[（【]v(\d{2,6})[)\]）】]") is { Success: true } vm) clue.Ids["vndb_hint"] = "v" + vm.Groups[1].Value;
        (clue.Engine, clue.Kind) = DetectEngine(files);
        return clue;
    }

    private static (string?, string) DetectEngine(HashSet<string> f)
    {
        bool Ext(string e) => f.Any(x => x.EndsWith(e));
        if (Ext(".xp3")) return ("KIRIKIRI", "vn");
        if (Ext(".int") || f.Contains("cs2.exe")) return ("CatSystem2", "vn");
        if (f.Contains("bgi.exe")) return ("BGI", "vn");
        if (Ext(".pfs")) return ("Artemis", "vn");
        if (f.Contains("scene.pck") || f.Contains("gameexe.dat")) return ("Siglus", "vn");
        if (Ext(".ypf")) return ("YU-RIS", "vn");
        if (f.Contains("nscript.dat") || f.Any(x => Regex.IsMatch(x, @"^arc\d*\.nsa$"))) return ("NScripter", "vn");
        if (f.Contains("ai6win.exe") || f.Contains("ai6win_cn.exe")) return ("AI6WIN", "vn");
        if (Ext(".rpa") || Ext(".rpyc")) return ("Ren'Py", "vn");
        if (f.Contains("system.json") || f.Contains("game.ini") || Ext(".rgss3a") || Ext(".rgssad")) return ("RPG Maker", "rpg");
        if (f.Contains("app.info") || f.Contains("unityplayer.dll")) return ("Unity", "pc");
        if (Ext(".uproject") || Ext(".pak")) return ("Unreal", "pc");
        return (null, "pc");
    }

    // ================================================================ 2 名称清洗

    private const string ReleaseWords = @"汉化版?|中文版?|简体中文|繁体中文|官中|硬盘版?|免安装版?|绿色版?|破解版?|完整版|豪华版|特装版|整合版|中文化|crack(ed)?|chs|cht|chn|_?cn|repack|steam版?|for\s*windows";
    private const string EditionWords = @"\d+\s*周年(纪念)?版?|\d+(th|st|nd|rd)\s*(anniversary)?|perfect\s*edition|pe|完全版|复刻版|重制版|remaster(ed)?|含番外|番外篇?|序章|序曲|体验版|demo|trial";
    private static readonly Regex Brackets = new(@"[\[【(（][^\]】)）]*[\]】)）]", RegexOptions.Compiled);
    private static readonly Regex Version = new(@"(?i)\b(v(er)?\.?\s*\d+(\.\d+)+[a-z]?|build\s*\d+)\b", RegexOptions.Compiled);
    private static readonly Regex Release = new($@"(?i)(?<![a-z])({ReleaseWords})(?![a-z])", RegexOptions.Compiled);
    private static readonly Regex Edition = new($@"(?i)(?<![a-z])({EditionWords})(?![a-z])", RegexOptions.Compiled);
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex Vol = new(@"(?i)(?<![a-z])(vol(ume)?|episode|ep|chapter|part)\.?\s*|第|卷|章|篇", RegexOptions.Compiled);

    public static string Nfkc(string s) => s.Normalize(NormalizationForm.FormKC).Replace('〜', '~').Replace('～', '~').Replace('・', ' ').Replace('♥', ' ').Replace('♡', ' ');

    /// <summary>比较用：NFKC、小写，只留字母数字和 +（Amakano 和 Amakano+ 是两款）。</summary>
    public static string Norm(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(s.Length);
        foreach (var ch in Nfkc(s).ToLowerInvariant()) if (char.IsLetterOrDigit(ch) || ch == '+') sb.Append(ch);
        return sb.ToString();
    }

    /// <summary>(去掉标签 / 版本号 / 渠道词, 再去掉版本词)。</summary>
    public static (string Full, string Bare) Clean(string name)
    {
        string s = Nfkc(name).Replace('_', ' ');
        s = Brackets.Replace(s, " ");
        s = Version.Replace(s, " ");
        s = Release.Replace(s, " ");
        s = Spaces.Replace(s, " ").Trim(' ', '-', '~');
        string bare = Spaces.Replace(Edition.Replace(s, " "), " ").Trim(' ', '-', '~');
        return (s, bare);
    }

    /// <summary>程序文件名常带罗马音标题：Amakano2s → 「Amakano 2s」，onicon+_chs_tw → 「onicon+」。</summary>
    public static string ExeName(string stem)
    {
        string s = Regex.Replace(stem, @"（.*?）|\(.*?\)", "");
        s = Regex.Replace(s, @"(?i)(?:[_\- ]?(?:chs|cht|cn|tw|jp|en|gpt|crack|lj|pkg))+(?=$|[_\- ])", "");
        s = Regex.Replace(s, @"(?i)[_\- ](?:chs|cht|cn|tw|gpt|crack|lj|pkg)(?=$|[_\- ])", "").Replace('_', ' ');
        s = Regex.Replace(s, @"(?<=[a-z])(?=[A-Z0-9])|(?<=[0-9])(?=[A-Za-z]{3,})|(?<=[A-Z])(?=[A-Z][a-z])", " ");
        return Spaces.Replace(s, " ").Trim();
    }

    private static readonly (string Cn, string N)[] CnNum = { ("一", "1"), ("二", "2"), ("三", "3"), ("四", "4"), ("五", "5"), ("六", "6"), ("七", "7"), ("八", "8"), ("九", "9") };
    private static readonly (string R, string N)[] Roman = { ("viii", "8"), ("vii", "7"), ("vi", "6"), ("iv", "4"), ("iii", "3"), ("ii", "2") };

    /// <summary>续作 / 变体标记：本地名和库里的标题必须一致。</summary>
    public static HashSet<string> Markers(string title)
    {
        string s = " " + Nfkc(title).ToLowerInvariant() + " ";
        foreach (var (cn, n) in CnNum) s = Regex.Replace(s, $@"(?<=[\u4e00-\u9fff]){cn}(?=\s|$|[^\u4e00-\u9fff])", " " + n + " ");
        foreach (var (r, n) in Roman) s = Regex.Replace(s, $@"(?<![a-z]){r}(?![a-z])", " " + n + " ");
        s = Regex.Replace(s, @"(?<![a-z])(plus)(?![a-z])", " + ");
        s = Edition.Replace(s, " ");
        var found = new HashSet<string>();
        // vol.2 也算；1.20 这种版本号不算
        foreach (Match m in Regex.Matches(s, @"(?<!\d)(?<!\d\.)(\d{1,2})(?![\d.]?\d)")) found.Add(int.Parse(m.Value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));
        if (Regex.IsMatch(s, @"(?<![a-z])(ss|second\s*season)(?![a-z])")) found.Add("ss");
        if (Regex.IsMatch(s, @"(?<![a-z])(fd|fan\s*disc)(?![a-z])")) found.Add("fd");
        if (s.Contains('+')) found.Add("+");
        if (Regex.IsMatch(s, @"after|アフター")) found.Add("after");
        return found;
    }

    public static List<LsName> Names(LsClue clue, string? typed = null)
    {
        var outp = new List<LsName>();
        void Add(string? n, string why)
        {
            n = n?.Trim();
            if (n == null || Norm(n).Length < 2 || outp.Any(x => Norm(x.Name) == Norm(n))) return;
            outp.Add(new LsName(n, why));
        }
        if (typed != null) { Add(typed, "输入"); Add(Clean(typed).Full, "输入"); }
        var (full, bare) = Clean(clue.FolderName);
        Add(full, "文件夹名");
        Add(bare, "文件夹名去版本");
        foreach (var t in clue.Texts) Add(Clean(t).Full, "exe 文件说明");
        foreach (var e in clue.Exes.Take(3))
        {
            string stem = Path.GetFileNameWithoutExtension(e);
            if (!EngineExe.IsMatch(stem)) Add(ExeName(stem), "exe 文件名");
        }
        return outp;
    }

    // ================================================================ http

    private static async Task<JsonNode?> GetJson(string url, JsonNode? post = null, int timeoutS = 20, bool vndb = false)
    {
        string key = url + (post != null ? "|" + post.ToJsonString() : "");
        lock (Cache) if (Cache.TryGetValue(key, out var hit)) return hit;
        if (vndb)
        {
            // VNDB：每 5 分钟 200 次，串行、间隔 0.35 s
            await VndbGate.WaitAsync();
            try { var wait = _vndbLast.AddMilliseconds(350) - DateTime.UtcNow; if (wait > TimeSpan.Zero) await Task.Delay(wait); _vndbLast = DateTime.UtcNow; }
            finally { VndbGate.Release(); }
        }
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutS));
                using var req = new HttpRequestMessage(post != null ? HttpMethod.Post : HttpMethod.Get, url);
                if (post != null) req.Content = new StringContent(post.ToJsonString(), Encoding.UTF8, "application/json");
                using var resp = await Http.SendAsync(req, cts.Token);
                if ((int)resp.StatusCode == 429 && attempt < 2) { await Task.Delay(4000); continue; }
                if (!resp.IsSuccessStatusCode) return null;
                var node = JsonNode.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                lock (Cache) Cache[key] = node;
                return node;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
            {
                if (attempt == 2) { Log.Warn($"scrape http {new Uri(url).Host}: {ex.GetType().Name}"); return null; }
                await Task.Delay(800 * (attempt + 1));
            }
            catch (JsonException) { return null; }
        }
        return null;
    }

    private static string S(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n?.ToString() ?? "";
    private static IEnumerable<JsonNode> Arr(JsonNode? n) => (n as JsonArray)?.OfType<JsonNode>() ?? Enumerable.Empty<JsonNode>();
    private static bool B(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    private static int I(JsonNode? n) => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : n is JsonValue d && d.TryGetValue<double>(out var x) ? (int)x : 0;

    // ================================================================ 3 查数据库

    private const string VndbFields = "title,alttitle,aliases,titles.title,titles.latin,titles.lang,released,developers.name,image.url,image.sexual";

    private static LsCand? VndbCand(JsonNode v)
    {
        var titles = new List<string> { S(v["title"]), S(v["alttitle"]) };
        foreach (var t in Arr(v["titles"])) { titles.Add(S(t["title"])); titles.Add(S(t["latin"])); }
        foreach (var a in Arr(v["aliases"])) titles.Add(S(a));
        string? zh = Arr(v["titles"]).FirstOrDefault(t => S(t["lang"]).StartsWith("zh"))?["title"] is { } z ? S(z) : null;
        var img = v["image"];
        string? thumb = img != null && I(img["sexual"]) < 1 ? S(img["url"]) : null;
        return new LsCand
        {
            Source = "vndb", Id = S(v["id"]), Name = S(v["title"]), Titles = titles.Where(t => t.Length > 0).Distinct().ToList(),
            Year = S(v["released"]) is { Length: >= 4 } r ? r[..4] : "", Dev = Arr(v["developers"]).Select(d => S(d["name"])).ToList(), Thumb = thumb, Zh = zh,
        };
    }

    public static async Task<List<LsCand>> VndbSearch(string q)
    {
        var body = new JsonObject { ["filters"] = new JsonArray("search", "=", q), ["results"] = 8, ["sort"] = "searchrank", ["fields"] = VndbFields };
        var r = await GetJson("https://api.vndb.org/kana/vn", body, vndb: true);
        return Arr(r?["results"]).Select(VndbCand).OfType<LsCand>().ToList();
    }

    /// <summary>文件夹名里的 (v12345)：可能是 VNDB 的作品号，也可能是发行版号（r12345）。</summary>
    private static async Task<LsCand?> VndbById(string vid)
    {
        var r = await GetJson("https://api.vndb.org/kana/vn", new JsonObject { ["filters"] = new JsonArray("id", "=", vid), ["fields"] = VndbFields }, vndb: true);
        if (Arr(r?["results"]).FirstOrDefault() is { } v) return VndbCand(v);
        var rel = await GetJson("https://api.vndb.org/kana/release", new JsonObject { ["filters"] = new JsonArray("id", "=", "r" + vid[1..]), ["fields"] = "vns.id" }, vndb: true);
        if (Arr(rel?["results"]).FirstOrDefault()?["vns"] is JsonArray vns && vns.FirstOrDefault()?["id"] is { } id)
        {
            var r2 = await GetJson("https://api.vndb.org/kana/vn", new JsonObject { ["filters"] = new JsonArray("id", "=", S(id)), ["fields"] = VndbFields }, vndb: true);
            if (Arr(r2?["results"]).FirstOrDefault() is { } v2) return VndbCand(v2);
        }
        return null;
    }

    public static async Task<List<LsCand>> SteamSearch(string q)
    {
        var outp = new List<LsCand>();
        foreach (var (l, cc) in new[] { ("schinese", "CN"), ("english", "US") })
        {
            var r = await GetJson($"https://store.steampowered.com/api/storesearch/?term={Uri.EscapeDataString(q)}&l={l}&cc={cc}", timeoutS: 8);
            foreach (var it in Arr(r?["items"]).Take(5))
            {
                if (S(it["type"]) is { Length: > 0 } ty && ty != "app") continue;
                string id = S(it["id"]);
                if (outp.Any(o => o.Id == id)) continue;
                outp.Add(new LsCand { Source = "steam", Id = id, Name = S(it["name"]), Titles = new() { S(it["name"]) }, Thumb = S(it["tiny_image"]) is { Length: > 0 } t ? t : null });
            }
        }
        return outp;
    }

    public static async Task<List<LsCand>> SgdbSearch(string q)
    {
        var r = await GetJson("https://www.steamgriddb.com/api/public/search/autocomplete?term=" + Uri.EscapeDataString(q));
        return Arr(r?["data"]).Take(6).Where(g => S(g["id"]).Length > 0).Select(g => new LsCand
        {
            Source = "sgdb", Id = S(g["id"]), Name = S(g["name"]), Titles = new() { S(g["name"]) },
            Year = g["release_date"] is JsonValue rd && rd.TryGetValue<long>(out var unix) && unix > 0 ? DateTimeOffset.FromUnixTimeSeconds(unix).Year.ToString(CultureInfo.InvariantCulture) : "",
        }).ToList();
    }

    private static bool HasCjk(string s) => Regex.IsMatch(s, @"[\u3040-\u30ff\u3400-\u9fff]");

    public static async Task<List<LsCand>> Query(LsClue clue, List<LsName> names)
    {
        var cands = new List<LsCand>();
        void Take(IEnumerable<LsCand> list) { foreach (var c in list) if (!cands.Any(x => x.Key == c.Key)) cands.Add(c); }
        bool lb = LaunchBoxDb.Indexed && await LaunchBoxDb.EnsureAsync(_ => { });
        foreach (var n in names.Take(5))
        {
            var tasks = new List<Task<List<LsCand>>>();
            if (clue.Kind is "vn" or "rpg" || clue.Engine == null) tasks.Add(VndbSearch(n.Name));
            tasks.Add(SteamSearch(n.Name));
            if (!HasCjk(n.Name)) tasks.Add(SgdbSearch(n.Name));
            foreach (var t in tasks) Take(await t);
            if (lb && !HasCjk(n.Name) && LaunchBoxDb.Find(new[] { n.Name }, null) is { } g)
                Take(new[] { new LsCand { Source = "launchbox", Id = g.Id, Name = g.Name, Titles = g.Alt.Prepend(g.Name).ToList(), Year = g.Date is { Length: >= 4 } d ? d[..4] : "", Dev = new() { g.Developer ?? "" } } });
        }
        return cands;
    }

    // ================================================================ 4 判定

    private static int Strength(string why) => why switch { "输入" => 4, "文件夹名" => 3, "exe 文件名" => 1, _ => 2 };

    public static LsScored Score(List<LsName> names, LsCand c, string? company)
    {
        var r = new LsScored { C = c };
        foreach (var (n, src) in names)
        {
            var nm = Markers(n);
            string nb = Norm(Clean(n).Bare), a = Norm(n);
            bool weak = src == "exe 文件名";
            int mine = 0;
            foreach (var t in c.Titles)
            {
                string b = Norm(t);
                if (a.Length == 0 || b.Length == 0) continue;
                int s;
                if (a == b) s = 100;
                else if (nb.Length > 0 && nb == Norm(Clean(t).Bare)) s = 90;
                else if (Norm(Vol.Replace(n, " ")) == Norm(Vol.Replace(t, " "))) s = 90;
                else if ((a.Contains(b) || b.Contains(a)) && Math.Min(a.Length, b.Length) / (double)Math.Max(a.Length, b.Length) >= 0.5) s = 75;
                else if (a.Length >= 6 && b.StartsWith(a)) s = 62;
                else s = (int)(Similarity(a, b) * 80);
                if (s >= 60 && !Markers(t).SetEquals(nm)) s = Math.Min(s, 40);
                if (weak && a.Length < 8) s = Math.Min(s, 70);
                mine = Math.Max(mine, s);
                var spec = (a.Length, Strength(src));
                if (s > r.Score || s == r.Score && spec.CompareTo(r.Spec) > 0) { r.Score = s; r.Why = $"{src}「{n}」≈「{t}」"; r.Spec = spec; }
            }
            if (mine >= 60) r.Supports++;
        }
        if (r.Score > 0 && company is { Length: > 0 } && c.Dev.Any(d => d.Length > 0 && (Norm(company).Contains(Norm(d)) || Norm(d).Contains(Norm(company)))))
        { r.Score = Math.Min(100, r.Score + 5); r.Why += " + 开发商一致"; }
        return r;
    }

    /// <summary>和 Python difflib.SequenceMatcher.ratio 一样的思路：最长公共子串递归，2·M / (|a|+|b|)。</summary>
    private static double Similarity(string a, string b)
    {
        int M(string x, string y)
        {
            if (x.Length == 0 || y.Length == 0) return 0;
            int best = 0, bi = 0, bj = 0;
            var prev = new int[y.Length + 1];
            for (int i = 1; i <= x.Length; i++)
            {
                var cur = new int[y.Length + 1];
                for (int j = 1; j <= y.Length; j++)
                    if (x[i - 1] == y[j - 1]) { cur[j] = prev[j - 1] + 1; if (cur[j] > best) { best = cur[j]; bi = i; bj = j; } }
                prev = cur;
            }
            if (best == 0) return 0;
            return best + M(x[..(bi - best)], y[..(bj - best)]) + M(x[bi..], y[bj..]);
        }
        return 2.0 * M(a, b) / (a.Length + b.Length);
    }

    private static readonly Dictionary<string, int> Pref = new() { ["steam"] = 0, ["vndb"] = 1, ["sgdb"] = 2, ["launchbox"] = 3 };

    public static (string State, LsScored? Top, List<LsScored> Ranked) Judge(List<LsName> names, List<LsCand> cands, string? company)
    {
        var scored = cands.Select(c => Score(names, c, company)).Where(s => s.Score > 0)
            .OrderByDescending(s => s.Score).ThenByDescending(s => s.Supports).ThenByDescending(s => s.Spec.Len).ThenByDescending(s => s.Spec.Strength)
            .ThenBy(s => Pref.GetValueOrDefault(s.C.Source, 9)).ToList();
        if (scored.Count == 0) return ("none", null, scored);
        var top = scored[0];
        bool rival = scored.Skip(1).Any(x => x.Score == top.Score && x.Supports == top.Supports && x.Spec == top.Spec && x.C.Source == top.C.Source);
        string state = top.Score >= 90 && !rival ? "auto" : top.Score >= 60 ? "confirm" : "none";
        return (state, top, scored);
    }

    /// <summary>
    /// 1–4 步。progress(step, text)：step 1..4 是第几步、text 是这一步的结果（「CatSystem2 · Ares inc.」）。
    /// typed：用户在选匹配页自己输的名字（排在最前、最强）。
    /// </summary>
    public static async Task<LsResult> Identify(LsClue clue, Action<int, string>? progress = null, string? typed = null)
    {
        progress?.Invoke(1, string.Join(" · ", new[] { clue.Engine, clue.Company }.Where(x => !string.IsNullOrEmpty(x))) is { Length: > 0 } c1 ? c1 : "没有引擎线索");
        var names = Names(clue, typed);
        progress?.Invoke(2, string.Join(" · ", names.Take(2).Select(n => n.Name)));
        var res = new LsResult { Clue = clue, Names = names };
        if (typed == null && clue.Ids.TryGetValue("steam", out var appid))
        {
            var c = new LsCand { Source = "steam", Id = appid, Name = "", Titles = new() };
            res.State = "auto"; res.Top = new LsScored { C = c, Score = 100, Why = "文件夹里的 steam_appid.txt" }; res.Ranked.Add(res.Top); res.Why = res.Top.Why;
            progress?.Invoke(3, "steam_appid.txt"); progress?.Invoke(4, $"Steam {appid}");
            return res;
        }
        if (typed == null && clue.Ids.TryGetValue("vndb_hint", out var vid) && await VndbById(vid) is { } vc)
        {
            res.State = "auto"; res.Top = new LsScored { C = vc, Score = 100, Why = $"文件夹名里的 VNDB 编号 {vid}" }; res.Ranked.Add(res.Top); res.Why = res.Top.Why;
            progress?.Invoke(3, vid); progress?.Invoke(4, vc.Name);
            return res;
        }
        var cands = await Query(clue, names);
        progress?.Invoke(3, string.Join(" · ", cands.GroupBy(x => x.Source).Select(g => $"{SourceName(g.Key)} {g.Count()}")) is { Length: > 0 } c3 ? c3 : "没有结果");
        var (state, top, ranked) = Judge(names, cands, clue.Company);
        res.State = state; res.Top = top; res.Ranked = ranked; res.Why = top?.Why ?? "没有候选";
        progress?.Invoke(4, top == null ? "没找到" : $"{top.C.Name} · {top.Score} 分");
        return res;
    }

    public static string SourceName(string id) => id switch { "vndb" => "VNDB", "steam" => "Steam", "sgdb" => "SteamGridDB", "launchbox" => "LaunchBox", "bangumi" => "Bangumi", _ => id };

    // ================================================================ 5 按编号取

    public static bool IsSteamSize(string kind, int w, int h)
    {
        if (w <= 0 || h <= 0) return false;
        double r = w / (double)h;
        return kind switch
        {
            "p" => Math.Abs(r - 2.0 / 3) < 0.01 && w >= 300,
            "header" => Math.Abs(r - 920.0 / 430) < 0.03 && w >= 460,
            "hero" => Math.Abs(r - 3840.0 / 1240) < 0.05 && w >= 1920,
            "icon" => w == h && w >= 128,
            _ => true,
        };
    }

    private static async Task<Dictionary<string, List<LsArt>>> SgdbAssets(string id)
    {
        var outp = new Dictionary<string, List<LsArt>>();
        foreach (var (kind, type) in new[] { ("p", "grid"), ("header", "grid"), ("hero", "hero"), ("logo", "logo"), ("icon", "icon") })
        {
            var r = await GetJson("https://www.steamgriddb.com/api/public/search/assets", new JsonObject { ["asset_type"] = type, ["game_id"] = new JsonArray(int.Parse(id, CultureInfo.InvariantCulture)), ["page"] = 0, ["limit"] = 48 });
            var items = Arr(r?["data"]?["assets"]).Where(i => !B(i["nsfw"]) && !B(i["humor"]) && !B(i["is_animated"]) && !B(i["is_deleted"]));
            if (kind == "p") items = items.Where(i => I(i["height"]) > I(i["width"]));
            if (kind == "header") items = items.Where(i => I(i["width"]) > 1.6 * Math.Max(1, I(i["height"])));
            var list = items.Select(i => new LsArt(S(i["url"]), S(i["thumb"]) is { Length: > 0 } t ? t : S(i["url"]), I(i["width"]), I(i["height"]), "SteamGridDB"))
                .Where(a => a.Url.StartsWith("https://")).ToList();
            // Steam 标准尺寸的排前面
            outp[kind] = list.OrderByDescending(a => a.SteamSize(kind)).Take(kind == "p" ? 24 : 12).ToList();
        }
        return outp;
    }

    /// <summary>Steam 商店的官方库存图（新应用在带哈希的路径下，要从商店的 item 接口拿文件名）。</summary>
    private static async Task<Dictionary<string, LsArt>> SteamAssets(string appid)
    {
        var req = new JsonObject
        {
            ["ids"] = new JsonArray(new JsonObject { ["appid"] = int.Parse(appid, CultureInfo.InvariantCulture) }),
            ["context"] = new JsonObject { ["language"] = "schinese", ["country_code"] = "CN" },
            ["data_request"] = new JsonObject { ["include_assets"] = true },
        };
        var r = await GetJson("https://api.steampowered.com/IStoreBrowseService/GetItems/v1/?input_json=" + Uri.EscapeDataString(req.ToJsonString()), timeoutS: 10);
        var assets = Arr(r?["response"]?["store_items"]).FirstOrDefault()?["assets"];
        string fmt = S(assets?["asset_url_format"]);
        var outp = new Dictionary<string, LsArt>();
        if (assets == null || fmt.Length == 0) return outp;
        void Pick(string kind, int w, int h, params string[] keys)
        {
            foreach (var k in keys)
                if (S(assets[k]) is { Length: > 0 } file)
                {
                    string u = "https://shared.cloudflare.steamstatic.com/store_item_assets/" + fmt.Replace("${FILENAME}", file);
                    outp[kind] = new LsArt(u, u, w, h, "Steam 官方");
                    return;
                }
        }
        Pick("p", 600, 900, "library_capsule_2x", "library_capsule");
        Pick("header", 920, 430, "header_2x", "header");
        Pick("hero", 3840, 1240, "library_hero_2x", "library_hero");
        Pick("logo", 0, 0, "library_logo_2x", "library_logo");
        return outp;
    }

    private static async Task<JsonNode?> SteamDetails(string appid, string lang)
    {
        foreach (var cc in new[] { "CN", "US" })
        {
            var r = await GetJson($"https://store.steampowered.com/api/appdetails?appids={appid}&l={lang}&cc={cc}", timeoutS: 10);
            if (r?[appid] is { } root && B(root["success"])) return root["data"];
        }
        return null;
    }

    /// <summary>第 5 步：按选定的那一条取资料和图。</summary>
    public static async Task<LsFetched> Fetch(LsCand pick, LsClue? clue)
    {
        var f = new LsFetched();
        f.Ids[pick.Source] = pick.Id;
        void Put(string k, string? v, string src) { v = v?.Trim(); if (!string.IsNullOrEmpty(v) && !f.Fields.ContainsKey(k)) f.Fields[k] = (v, src); }
        JsonNode? vn = null;
        if (pick.Source == "vndb")
        {
            var r = await GetJson("https://api.vndb.org/kana/vn", new JsonObject
            {
                ["filters"] = new JsonArray("id", "=", pick.Id),
                ["fields"] = "title,alttitle,aliases,titles.title,titles.latin,titles.lang,released,developers.name,description,image.url,image.sexual,image.dims,screenshots.url,screenshots.sexual,screenshots.dims,extlinks.name,extlinks.id",
            }, vndb: true);
            vn = Arr(r?["results"]).FirstOrDefault();
            foreach (var l in Arr(vn?["extlinks"]))
                if (S(l["name"]) == "steam" && S(l["id"]) is { Length: > 0 } sid) f.Ids["steam"] = sid;
        }
        if (clue?.Ids.TryGetValue("steam", out var cs) == true) f.Ids.TryAdd("steam", cs);
        // 资料：Steam 中文商店
        string? enSteam = null;
        if (f.Ids.TryGetValue("steam", out var appid))
        {
            var d = await SteamDetails(appid, "schinese");
            if (d != null)
            {
                Put("title", S(d["name"]), "Steam");
                Put("description", System.Net.WebUtility.HtmlDecode(Regex.Replace(S(d["short_description"]), "<[^>]+>", " ")), "Steam");
                Put("developer", string.Join("、", Arr(d["developers"]).Select(S).Take(2)), "Steam");
                Put("publisher", string.Join("、", Arr(d["publishers"]).Select(S).Take(2)), "Steam");
                Put("released", S(d["release_date"]?["date"]), "Steam");
                Put("genre", string.Join("、", Arr(d["genres"]).Select(g => S(g["description"])).Take(3)), "Steam");
                enSteam = S((await SteamDetails(appid, "english"))?["name"]);
            }
        }
        string? ja = null, en = null;
        if (vn != null)
        {
            ja = Arr(vn["titles"]).FirstOrDefault(t => S(t["lang"]) == "ja")?["title"] is { } jt ? S(jt) : S(vn["alttitle"]) is { Length: > 0 } at ? at : null;
            en = Arr(vn["titles"]).FirstOrDefault(t => S(t["lang"]) == "en")?["title"] is { } et ? S(et) : null;
            string? zh = Arr(vn["titles"]).FirstOrDefault(t => S(t["lang"]).StartsWith("zh"))?["title"] is { } zt ? S(zt) : null;
            Put("title", zh, "VNDB");
            Put("original", ja ?? S(vn["title"]), "VNDB");
            Put("developer", string.Join("、", Arr(vn["developers"]).Select(d => S(d["name"])).Take(2)), "VNDB");
            Put("released", S(vn["released"]), "VNDB");
        }
        // Bangumi：日文原名精确匹配，中文简介
        if (ja != null && !f.Fields.ContainsKey("description"))
        {
            var r = await GetJson("https://api.bgm.tv/search/subject/" + Uri.EscapeDataString(ja) + "?type=4&responseGroup=medium&max_results=8");
            var hit = Arr(r?["list"]).FirstOrDefault(s => Norm(S(s["name"])) == Norm(ja));
            if (hit != null)
            {
                f.Ids["bangumi"] = S(hit["id"]);
                Put("title", S(hit["name_cn"]), "Bangumi");
                string summ = S(hit["summary"]).Trim();
                int han = Regex.Matches(summ, @"[\u4e00-\u9fff]").Count, kana = Regex.Matches(summ, @"[\u3040-\u30ff]").Count;
                if (summ.Length > 0 && han > 3 * kana) Put("description", summ, "Bangumi");
                else if (summ.Length > 0) Put("description", summ, "Bangumi · 日文");
            }
        }
        if (vn != null) Put("description", Regex.Replace(S(vn["description"]), @"\[/?[a-z]+[^\]]*\]", "").Trim(), "VNDB · 英文");
        if (pick.Source == "steam") Put("title", pick.Name, "Steam");
        // 图：SteamGridDB → Steam 官方 → VNDB。
        // 找 SteamGridDB 上的同一款（11-29：VNDB 认出来的有一半在 SteamGridDB 上没对上）：
        //   搜英文名、罗马音、日文原名、前两个别名、Steam 英文名；SteamGridDB 的名字和 VNDB 的任何一个标题（含别名）
        //   归一后相同，或者去掉副标题后相同 / 一个是另一个的开头（≥ 6 字，年份相同或缺），都算——但续作标记必须一致
        //   （Amakano+ 不能落到 Amakano，Vol.2 不能落到 Vol.3）。+ 和 Plus 当成一样。
        string? sg = pick.Source == "sgdb" ? pick.Id : null;
        static string NormPlus(string? s) => Norm(Regex.Replace(s ?? "", @"\s*\+", " plus "));
        static string Base(string s) => NormPlus(Regex.Split(Regex.Replace(Nfkc(s), @"\s*[(\[（【][^)\]）】]*[)\]）】]", " "), @"\s+[-~:：]\s*|\s*[~:：]\s*")[0]);   // 去掉括号（Adult Version）和副标题
        var vnTitles = new List<string>();
        if (vn != null)
        {
            vnTitles.Add(S(vn["title"])); vnTitles.Add(S(vn["alttitle"]));
            foreach (var t in Arr(vn["titles"])) { vnTitles.Add(S(t["title"])); vnTitles.Add(S(t["latin"])); }
            // 别名里有「Zombie」这种很短的俗称，会对上 SteamGridDB 上同名的别的游戏：短于 8 个字的别名不拿来比
            foreach (var a in Arr(vn["aliases"])) if (Norm(S(a)).Length >= 8) vnTitles.Add(S(a));
        }
        foreach (var x in new[] { enSteam, pick.Source == "steam" ? pick.Name : null }) if (!string.IsNullOrEmpty(x)) vnTitles.Add(x);
        vnTitles = vnTitles.Where(t => t.Length > 0).Distinct().ToList();
        string year = vn != null && S(vn["released"]) is { Length: >= 4 } rel ? rel[..4] : "";
        bool Same(LsCand g)
        {
            string gn = NormPlus(g.Name), gb = Base(g.Name);
            var gm = Markers(Regex.Replace(g.Name, @"(?i)plus", "+"));
            foreach (var t in vnTitles)
            {
                if (!Markers(Regex.Replace(t, @"(?i)plus", "+")).SetEquals(gm)) continue;
                string tn = NormPlus(t);
                if (gn == tn) return true;
                string tb = Base(t);
                if (gb.Length >= 6 && gb == tb) return true;
                bool yearOk = year.Length == 0 || g.Year.Length == 0 || g.Year == year;
                if (yearOk && Math.Min(gn.Length, tn.Length) >= 6 && Math.Min(gn.Length, tn.Length) >= 0.6 * Math.Max(gn.Length, tn.Length) && (gn.StartsWith(tn) || tn.StartsWith(gn))) return true;
            }
            return false;
        }
        if (sg == null)
        {
            var queries = new List<string?> { en, vn != null ? S(vn["title"]) : null, vn != null ? S(vn["alttitle"]) : null };
            queries.AddRange(Arr(vn?["aliases"]).Take(2).Select(S));
            queries.Add(enSteam);
            if (pick.Source == "steam") queries.Add(pick.Name);
            foreach (var q in queries.Where(x => !string.IsNullOrEmpty(x)).Distinct().SelectMany(x => x!.Contains('+') ? new[] { x!, Regex.Replace(x!, @"\s*\+", " Plus") } : new[] { x! }))
            {
                var hit = (await SgdbSearch(q)).FirstOrDefault(Same);
                if (hit != null) { sg = hit.Id; break; }
            }
        }
        if (sg != null)
        {
            f.Ids["sgdb"] = sg;
            foreach (var (k, list) in await SgdbAssets(sg)) f.Art[k] = list;
        }
        if (f.Ids.TryGetValue("steam", out var app2))
            foreach (var (k, a) in await SteamAssets(app2))
            {
                if (!f.Art.TryGetValue(k, out var list)) f.Art[k] = list = new();
                list.Add(a);
            }
        // VNDB 的图不和 SteamGridDB 混在一起（11-29 jinyu）：某种图 SteamGridDB 取到了就只用 SteamGridDB 的，取不到才用 VNDB 的
        bool NoSgdb(string kind) => !f.Art.TryGetValue(kind, out var l) || !l.Any(a => a.Src == "SteamGridDB");
        if (vn != null)
        {
            var img = vn["image"];
            if (NoSgdb("p") && img != null && I(img["sexual"]) < 1 && S(img["url"]) is { Length: > 0 } u)
            {
                int w = I(img["dims"]?[0]), h = I(img["dims"]?[1]);
                if (!f.Art.TryGetValue("p", out var pl)) f.Art["p"] = pl = new();
                pl.Add(new LsArt(u, u, w, h, "VNDB"));
            }
            if (NoSgdb("hero") && Arr(vn["screenshots"]).FirstOrDefault(s => I(s["sexual"]) < 1) is { } shot)
            {
                if (!f.Art.TryGetValue("hero", out var hl)) f.Art["hero"] = hl = new();
                hl.Add(new LsArt(S(shot["url"]), S(shot["url"]), I(shot["dims"]?[0]), I(shot["dims"]?[1]), "VNDB 截图"));
            }
        }
        return f;
    }

    /// <summary>编号写进 game-meta 用的键（_vndb / _sgdb / _bangumi / _steam）。</summary>
    public static string IdKey(string source) => "_" + source;
}
