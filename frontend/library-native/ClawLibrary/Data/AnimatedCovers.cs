// 动态竖封面（12-02 jinyu：有动态封面就用动态的，没有用静态）。来源依次：
//   1. 用户自己在 Steam 里设的自定义封面（userdata\…\config\grid\<appid>p.webp / .gif）本身就是动图；
//   2. SteamGridDB 公开接口里这款游戏的动态竖封面（600×900，非 NSFW / 恶搞 / 闪烁警告），取收藏数最多的那张。
// 下到 CacheDir\anim\，查过没有的记一个 .none（7 天后再查）。只认 2:3 的图：首页卡片是 2:3，不裁不拉。
using System.Text;
using System.Text.Json.Nodes;

namespace ClawLibrary.Data;

public static class AnimatedCovers
{
    private static readonly HttpClient Http = MakeHttp();
    private static readonly HttpClient NoRedirect = MakeHttp(redirect: false);
    private static readonly SemaphoreSlim Gate = new(2);
    private static readonly Dictionary<string, Task<string?>> Pending = new();

    private static HttpClient MakeHttp(bool redirect = true)
    {
        var h = new HttpClient(new HttpClientHandler { AllowAutoRedirect = redirect }) { Timeout = TimeSpan.FromSeconds(40) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Playrail/1.0 (+https://github.com/jinyuwang724-hue/playrail)");
        return h;
    }

    private static string Dir => Path.Combine(App.CacheDir, "anim");
    private static string KeyOf(string platform, string id) => platform + "_" + string.Concat(id.Select(c => char.IsLetterOrDigit(c) ? c : '_'));

    /// <summary>已经在本机的动态封面（不联网）；没有返回 null。</summary>
    public static string? Cached(string? platform, string id)
    {
        if (platform == "steam" && UserGrid(id) is { } own) return own;
        var f = Path.Combine(Dir, KeyOf(platform ?? "", id) + ".webp");
        return File.Exists(f) && new FileInfo(f).Length > 0 ? f : null;
    }

    /// <summary>找这款游戏的动态封面（需要时联网下载）。sgdbId：本地游戏识别时存下的 SteamGridDB 编号。</summary>
    public static Task<string?> GetAsync(string? platform, string id, string? sgdbId)
    {
        if (Cached(platform, id) is { } hit) return Task.FromResult<string?>(hit);
        if (platform != "steam" && string.IsNullOrEmpty(sgdbId)) return Task.FromResult<string?>(null);
        string key = KeyOf(platform ?? "", id);
        lock (Pending)
        {
            if (Pending.TryGetValue(key, out var t)) return t;
            t = Task.Run(() => FetchAsync(platform, id, sgdbId, key));
            Pending[key] = t;
            t.ContinueWith(_ => { lock (Pending) Pending.Remove(key); });
            return t;
        }
    }

    private static async Task<string?> FetchAsync(string? platform, string id, string? sgdbId, string key)
    {
        Directory.CreateDirectory(Dir);
        var none = Path.Combine(Dir, key + ".none");
        if (File.Exists(none) && DateTime.UtcNow - File.GetLastWriteTimeUtc(none) < TimeSpan.FromDays(7)) return null;
        await Gate.WaitAsync();
        try
        {
            if (string.IsNullOrEmpty(sgdbId) && platform == "steam") sgdbId = await SgdbIdForSteam(id);
            if (string.IsNullOrEmpty(sgdbId)) { Touch(none); return null; }
            var url = await PickAnimatedGrid(sgdbId);
            if (url == null) { Touch(none); return null; }
            var file = Path.Combine(Dir, key + ".webp");
            var tmp = file + ".part";
            using (var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
            {
                if (!resp.IsSuccessStatusCode) return null;
                await using var src = await resp.Content.ReadAsStreamAsync();
                await using var dst = File.Create(tmp);
                await src.CopyToAsync(dst);
            }
            File.Move(tmp, file, overwrite: true);
            Log.Info($"animated cover {key}: {url} ({new FileInfo(file).Length / 1024} KB)");
            return file;
        }
        catch (Exception ex)
        {
            Log.Warn($"animated cover {key}: {ex.Message}");
            return null;
        }
        finally { Gate.Release(); }
    }

    private static void Touch(string path)
    {
        try { File.WriteAllText(path, ""); File.SetLastWriteTimeUtc(path, DateTime.UtcNow); } catch { }
    }

    /// <summary>Steam appid → SteamGridDB 游戏编号：网站的 /steam/&lt;appid&gt; 会 302 到 /game/&lt;id&gt;。</summary>
    private static async Task<string?> SgdbIdForSteam(string appid)
    {
        if (!uint.TryParse(appid, out _)) return null;
        using var resp = await NoRedirect.GetAsync($"https://www.steamgriddb.com/steam/{appid}");
        var loc = resp.Headers.Location?.ToString() ?? "";
        var m = System.Text.RegularExpressions.Regex.Match(loc, @"/game/(\d+)");
        return m.Success ? m.Groups[1].Value : null;
    }

    private static async Task<string?> PickAnimatedGrid(string sgdbId)
    {
        if (!int.TryParse(sgdbId, out int gid)) return null;
        var body = new JsonObject
        {
            ["asset_type"] = "grid", ["game_id"] = new JsonArray(gid), ["page"] = 0, ["limit"] = 48,
            ["static"] = false, ["dimensions"] = new JsonArray("600x900"),
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://www.steamgriddb.com/api/public/search/assets")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        using var resp = await Http.SendAsync(req);
        if (!resp.IsSuccessStatusCode) return null;
        var root = JsonNode.Parse(await resp.Content.ReadAsStringAsync());
        static bool B(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) && b;
        static int I(JsonNode? n) => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : 0;
        var best = (root?["data"]?["assets"] as JsonArray ?? new JsonArray())
            .Where(a => a != null && B(a["is_animated"]) && !B(a["nsfw"]) && !B(a["humor"]) && !B(a["epilepsy"]) && !B(a["is_deleted"])
                && I(a["width"]) * 3 == I(a["height"]) * 2 && (string?)a["mime"] == "image/webp")
            .OrderByDescending(a => I(a!["hearts"]) + I(a!["upvotes"]) - I(a!["downvotes"]))
            .FirstOrDefault();
        return best?["url"]?.GetValue<string>();
    }

    /// <summary>用户在 Steam 里给这款游戏设的自定义竖封面，是 webp / gif 动图才算。</summary>
    private static string? UserGrid(string appid)
    {
        try
        {
            var root = Steam.Root();
            var user = root == null ? null : Steam.UserDir(root);
            if (user == null) return null;
            foreach (var ext in new[] { ".webp", ".gif" })
            {
                var f = Path.Combine(user, "config", "grid", appid + "p" + ext);
                if (File.Exists(f) && IsAnimated(f)) return f;
            }
        }
        catch { }
        return null;
    }

    private static readonly Dictionary<string, (DateTime Stamp, bool Anim)> AnimCheck = new();

    /// <summary>看文件头：webp 有 ANIM 块、gif 有第二帧（图像描述符出现两次）。</summary>
    private static bool IsAnimated(string f)
    {
        var stamp = File.GetLastWriteTimeUtc(f);
        lock (AnimCheck) if (AnimCheck.TryGetValue(f, out var c) && c.Stamp == stamp) return c.Anim;
        bool anim = false;
        try
        {
            var head = new byte[64];
            using (var s = File.OpenRead(f)) s.ReadExactly(head, 0, Math.Min(64, (int)s.Length));
            if (Encoding.ASCII.GetString(head, 0, 4) == "RIFF") anim = Encoding.ASCII.GetString(head).Contains("ANIM") || (head[20] & 0x02) != 0;
            else if (Encoding.ASCII.GetString(head, 0, 3) == "GIF") anim = File.ReadAllBytes(f).Count(b => b == 0x2C) > 1 && new FileInfo(f).Length > 2048;
        }
        catch { }
        lock (AnimCheck) AnimCheck[f] = (stamp, anim);
        return anim;
    }
}
