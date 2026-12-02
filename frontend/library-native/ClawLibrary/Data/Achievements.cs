// 游戏成就：Steam 读本机 Steam 缓存（appcache\stats 里的成就表 + 当前账户的解锁记录），不用密钥；
// 全球解锁率走 Steam 公开接口（不用密钥，拿不到就不显示）。Xbox 成就在 XboxAchievements.cs。
using System.Text;
using System.Text.Json;

namespace ClawLibrary.Data;

public sealed record Achievement(string Id, string Name, string Desc, bool Hidden, bool Unlocked, long UnlockTime, string? Icon, string? IconGray)
{
    /// <summary>全球解锁率（0–100），拿不到是 null。</summary>
    public double? Percent { get; set; }
}

public sealed record AchievementSet(string Platform, string GameId, List<Achievement> List)
{
    public int Unlocked => List.Count(a => a.Unlocked);
    public int Total => List.Count;
}

public static class Achievements
{
    private static readonly Dictionary<string, (DateTime Stamp, AchievementSet? Set)> Cache = new();
    private static readonly object Gate = new();

    /// <summary>这款游戏能不能有成就页（只看文件 / 配置在不在，很快，UI 线程上用）。</summary>
    public static bool Available(string? platform, string id) => platform switch
    {
        "steam" => SteamAchievements.SchemaPath(id) is { } p && File.Exists(p),
        "xbox" => XboxAchievements.Available(id),
        _ => false,
    };

    public static async Task<AchievementSet?> LoadAsync(string? platform, string id, bool percents = true)
    {
        AchievementSet? set = platform switch
        {
            "steam" => await Task.Run(() => SteamAchievements.Read(id)),
            "xbox" => await XboxAchievements.ReadAsync(id),
            _ => null,
        };
        if (set != null && percents && platform == "steam") await SteamAchievements.FillPercentsAsync(set);
        return set;
    }

    /// <summary>菜单行尾的「23 / 42」：同一份数据 30 秒内不重读。</summary>
    public static async Task<AchievementSet?> SummaryAsync(string? platform, string id)
    {
        string key = platform + ":" + id;
        lock (Gate)
            if (Cache.TryGetValue(key, out var c) && DateTime.UtcNow - c.Stamp < TimeSpan.FromSeconds(30)) return c.Set;
        var set = await LoadAsync(platform, id, percents: false);
        lock (Gate) Cache[key] = (DateTime.UtcNow, set);
        return set;
    }
}

public static class SteamAchievements
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(12) };
    private static readonly Dictionary<string, Dictionary<string, double>> Percents = new();

    public static string? SchemaPath(string appid)
    {
        if (!uint.TryParse(appid, out _)) return null;
        var root = Steam.Root();
        return root == null ? null : Path.Combine(root, "appcache", "stats", $"UserGameStatsSchema_{appid}.bin");
    }

    public static AchievementSet? Read(string appid)
    {
        try
        {
            var root = Steam.Root();
            if (root == null || !uint.TryParse(appid, out _)) return null;
            var schemaFile = Path.Combine(root, "appcache", "stats", $"UserGameStatsSchema_{appid}.bin");
            if (!File.Exists(schemaFile)) return null;
            var schema = BinaryKv.Parse(File.ReadAllBytes(schemaFile));
            var stats = (schema.Values.FirstOrDefault() as Dictionary<string, object>)?.GetValueOrDefault("stats") as Dictionary<string, object>;
            if (stats == null) return null;

            // 当前账户的解锁记录：stats 号 → 位图 + 每一位的解锁时间
            Dictionary<string, object>? cache = null;
            var userDir = Steam.UserDir(root);
            if (userDir != null)
            {
                var userFile = Path.Combine(root, "appcache", "stats", $"UserGameStats_{Path.GetFileName(userDir)}_{appid}.bin");
                if (File.Exists(userFile))
                    cache = BinaryKv.Parse(File.ReadAllBytes(userFile)).GetValueOrDefault("cache") as Dictionary<string, object>;
            }

            var list = new List<Achievement>();
            foreach (var (statId, statObj) in stats.OrderBy(s => int.TryParse(s.Key, out var n) ? n : int.MaxValue))
            {
                if (statObj is not Dictionary<string, object> stat || stat.GetValueOrDefault("bits") is not Dictionary<string, object> bits) continue;
                var user = cache?.GetValueOrDefault(statId) as Dictionary<string, object>;
                uint data = user?.GetValueOrDefault("data") is int d ? unchecked((uint)d) : 0;
                var times = user?.GetValueOrDefault("AchievementTimes") as Dictionary<string, object>;
                foreach (var (bitId, bitObj) in bits.OrderBy(b => int.TryParse(b.Key, out var n) ? n : int.MaxValue))
                {
                    if (bitObj is not Dictionary<string, object> bit || !int.TryParse(bitId, out int b) || b is < 0 or > 31) continue;
                    var display = bit.GetValueOrDefault("display") as Dictionary<string, object>;
                    string name = Localized(display?.GetValueOrDefault("name")) ?? (bit.GetValueOrDefault("name") as string ?? bitId);
                    string desc = Localized(display?.GetValueOrDefault("desc")) ?? "";
                    bool hidden = display?.GetValueOrDefault("hidden") switch { int h => h != 0, string s => s == "1", _ => false };
                    bool unlocked = (data & (1u << b)) != 0;
                    long when = times?.GetValueOrDefault(bitId) is int t ? unchecked((uint)t) : 0;
                    string? Icon(string k) => display?.GetValueOrDefault(k) is string { Length: > 0 } h
                        ? $"https://cdn.akamai.steamstatic.com/steamcommunity/public/images/apps/{appid}/{h}" : null;
                    list.Add(new Achievement(bit.GetValueOrDefault("name") as string ?? $"{statId}.{bitId}", name, desc, hidden, unlocked, when, Icon("icon"), Icon("icon_gray")));
                }
            }
            return list.Count == 0 ? null : new AchievementSet("steam", appid, list);
        }
        catch (Exception ex) { Log.Warn($"steam achievements {appid}: {ex.Message}"); return null; }
    }

    /// <summary>成就表里的多语言名字：简中 → 繁中 → 英文 → 随便一个。</summary>
    private static string? Localized(object? node)
    {
        if (node is string s) return s.Length > 0 ? s : null;
        if (node is not Dictionary<string, object> map) return null;
        foreach (var lang in new[] { "schinese", "tchinese", "english" })
            if (map.GetValueOrDefault(lang) is string { Length: > 0 } v) return v;
        return map.Where(kv => kv.Key != "token").Select(kv => kv.Value as string).FirstOrDefault(v => !string.IsNullOrEmpty(v));
    }

    public static async Task FillPercentsAsync(AchievementSet set)
    {
        Dictionary<string, double>? map;
        lock (Percents) Percents.TryGetValue(set.GameId, out map);
        if (map == null)
        {
            try
            {
                var url = $"https://api.steampowered.com/ISteamUserStats/GetGlobalAchievementPercentagesForApp/v2/?gameid={set.GameId}";
                using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
                map = new(StringComparer.OrdinalIgnoreCase);
                if (doc.RootElement.TryGetProperty("achievementpercentages", out var ap) && ap.TryGetProperty("achievements", out var arr))
                    foreach (var a in arr.EnumerateArray())
                    {
                        string? n = a.TryGetProperty("name", out var np) ? np.GetString() : null;
                        if (n == null || !a.TryGetProperty("percent", out var pp)) continue;
                        double v = pp.ValueKind == JsonValueKind.Number ? pp.GetDouble()
                            : double.TryParse(pp.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x) ? x : -1;
                        if (v >= 0) map[n] = v;
                    }
                lock (Percents) Percents[set.GameId] = map;
            }
            catch (Exception ex) { Log.Warn($"steam achievement percents {set.GameId}: {ex.Message}"); return; }
        }
        foreach (var a in set.List)
            if (map.TryGetValue(a.Id, out var v)) a.Percent = v;
    }
}

/// <summary>Valve 二进制 KeyValues（appcache\stats\*.bin）：类型字节 + 以 0 结尾的键名 + 值；子节点以 0x08 结束。</summary>
internal static class BinaryKv
{
    public static Dictionary<string, object> Parse(byte[] b)
    {
        int i = 0;
        return Node(b, ref i);
    }

    private static Dictionary<string, object> Node(byte[] b, ref int i)
    {
        var d = new Dictionary<string, object>(StringComparer.Ordinal);
        while (i < b.Length)
        {
            byte t = b[i++];
            if (t is 8 or 11) return d;
            string key = Str(b, ref i);
            object v;
            switch (t)
            {
                case 0: v = Node(b, ref i); break;
                case 1: v = Str(b, ref i); break;
                case 2: case 4: case 6: v = BitConverter.ToInt32(b, i); i += 4; break;
                case 3: v = BitConverter.ToSingle(b, i); i += 4; break;
                case 7: case 10: v = BitConverter.ToInt64(b, i); i += 8; break;
                case 5:
                {
                    int s = i;
                    while (i + 1 < b.Length && (b[i] != 0 || b[i + 1] != 0)) i += 2;
                    v = Encoding.Unicode.GetString(b, s, i - s); i += 2; break;
                }
                default: throw new InvalidDataException($"kv type {t} at {i}");
            }
            d[key] = v;
        }
        return d;
    }

    private static string Str(byte[] b, ref int i)
    {
        int s = i;
        while (i < b.Length && b[i] != 0) i++;
        var r = Encoding.UTF8.GetString(b, s, i - s);
        i++;
        return r;
    }
}
