// 首页负一屏「速览」的数据（12-04 jinyu）：中文游戏新闻、Steam 好友、系统通知、磁盘、最近获得的成就。
// 都是后台读、失败就返回空，界面上那一块显示空状态，不弹错误。
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ClawLibrary.Data;

public sealed record NewsItem(string Title, string Link, string Source, DateTimeOffset Time, string? Image);
public sealed record FriendItem(string SteamId, string Name, int State, string? Game, string? Avatar, long LastOff);
public sealed record NoticeItem(uint Id, string App, string Title, string Body, DateTimeOffset Time);
public sealed record DriveItem(string Root, string Label, long Free, long Total);
public sealed record RecentAch(string AppId, Achievement A);

public static class HomeFeeds
{
    private static readonly HttpClient Http = MakeHttp();
    private static HttpClient MakeHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) ClawLibrary");
        return h;
    }

    // ---------------- 新闻：机核 + 游研社 RSS，按时间合并 ----------------

    private static readonly (string Url, string Name)[] NewsFeeds =
    {
        ("https://www.gcores.com/rss", "机核"),
        ("https://www.yystv.cn/rss/feed", "游研社"),
    };

    public static async Task<List<NewsItem>> NewsAsync(int max = 12)
    {
        var all = new List<NewsItem>();
        var tasks = NewsFeeds.Select(async f =>
        {
            try { return ParseRss(await Http.GetStringAsync(f.Url), f.Name); }
            catch (Exception ex) { Log.Warn($"news {f.Name}: {ex.Message}"); return new List<NewsItem>(); }
        }).ToList();
        foreach (var t in tasks) all.AddRange(await t);
        return all.OrderByDescending(n => n.Time).Take(max).ToList();
    }

    private static readonly Regex ImgRx = new("<img[^>]+src=\"([^\"]+)\"", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static List<NewsItem> ParseRss(string xml, string source)
    {
        var list = new List<NewsItem>();
        var doc = XDocument.Parse(xml);
        foreach (var it in doc.Descendants("item"))
        {
            string title = (it.Element("title")?.Value ?? "").Trim();
            string link = (it.Element("link")?.Value ?? "").Trim();
            if (title.Length == 0 || !link.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;
            DateTimeOffset time = DateTimeOffset.TryParse(it.Element("pubDate")?.Value?.Trim(), out var t) ? t : DateTimeOffset.MinValue;
            string? img = null;
            var desc = it.Element("description")?.Value;
            if (desc != null && ImgRx.Match(desc) is { Success: true } m) img = System.Net.WebUtility.HtmlDecode(m.Groups[1].Value);
            if (img != null && !img.StartsWith("http", StringComparison.OrdinalIgnoreCase)) img = null;
            list.Add(new NewsItem(System.Net.WebUtility.HtmlDecode(title), link, source, time, img));
        }
        return list;
    }

    // ---------------- 好友：Steam Web API（用户自己填的 Key，只放请求头） ----------------

    public static async Task<List<FriendItem>> FriendsAsync(string steamId, string key)
    {
        var list = new List<FriendItem>();
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.steampowered.com/ISteamUser/GetFriendList/v1/?steamid={steamId}&relationship=friend");
        req.Headers.Add("x-webapi-key", key);
        using var resp = await Http.SendAsync(req);
        if (!resp.IsSuccessStatusCode) { Log.Warn($"friends list: {(int)resp.StatusCode}"); return list; }
        var ids = new List<string>();
        using (var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync()))
            if (doc.RootElement.TryGetProperty("friendslist", out var fl) && fl.TryGetProperty("friends", out var fr))
                foreach (var f in fr.EnumerateArray())
                    if (f.TryGetProperty("steamid", out var s) && s.GetString() is { } id) ids.Add(id);
        for (int i = 0; i < ids.Count; i += 100)
        {
            using var r2 = new HttpRequestMessage(HttpMethod.Get, "https://api.steampowered.com/ISteamUser/GetPlayerSummaries/v2/?steamids=" + string.Join(",", ids.Skip(i).Take(100)));
            r2.Headers.Add("x-webapi-key", key);
            using var p2 = await Http.SendAsync(r2);
            if (!p2.IsSuccessStatusCode) continue;
            using var doc = JsonDocument.Parse(await p2.Content.ReadAsStringAsync());
            if (!doc.RootElement.TryGetProperty("response", out var rr) || !rr.TryGetProperty("players", out var pl)) continue;
            foreach (var p in pl.EnumerateArray())
            {
                string S(string k) => p.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                long L(string k) => p.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;
                string game = S("gameextrainfo");
                list.Add(new FriendItem(S("steamid"), S("personaname"), (int)L("personastate"), game.Length > 0 ? game : null,
                    S("avatarmedium") is { Length: > 0 } a ? a : null, L("lastlogoff")));
            }
        }
        // 在玩的在前，其次在线，离线的按最后上线时间
        return list.OrderBy(f => f.Game != null ? 0 : f.State != 0 ? 1 : 2).ThenByDescending(f => f.State == 0 ? f.LastOff : 0)
            .ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static string FriendStatus(FriendItem f) => f.Game != null ? f.Game : f.State switch
    {
        0 => f.LastOff > 0 ? Ago(DateTimeOffset.FromUnixTimeSeconds(f.LastOff)) + "在线" : "离线",
        2 => "忙碌",
        3 or 4 => "离开",
        _ => "在线",
    };

    public static string Ago(DateTimeOffset t)
    {
        var d = DateTimeOffset.Now - t;
        if (d.TotalMinutes < 1) return "刚刚";
        if (d.TotalHours < 1) return $"{(int)d.TotalMinutes} 分钟前";
        if (d.TotalDays < 1) return $"{(int)d.TotalHours} 小时前";
        if (d.TotalDays < 30) return $"{(int)d.TotalDays} 天前";
        return t.ToLocalTime().ToString("M月d日");
    }

    // ---------------- 系统通知（任务栏通知中心里的那些） ----------------

    private static bool? _noticeAccess;
    public static bool NoticeDenied => _noticeAccess == false;

    public static async Task<List<NoticeItem>?> NoticesAsync(bool ask)
    {
        try
        {
            var listener = Windows.UI.Notifications.Management.UserNotificationListener.Current;
            var st = listener.GetAccessStatus();
            if (st == Windows.UI.Notifications.Management.UserNotificationListenerAccessStatus.Unspecified && ask)
                st = await listener.RequestAccessAsync();
            _noticeAccess = st == Windows.UI.Notifications.Management.UserNotificationListenerAccessStatus.Allowed;
            if (_noticeAccess != true) return null;
            // 12-05：读出来以后逐条取应用名（AppInfo.DisplayInfo 是跨进程调用）原来接着在 UI 线程上跑，每次约 0.7 秒——
            // 往下滑以后、以及停在下面那部分每 5 秒一次，界面卡住、按键没反应。整段挪到后台线程。
            var raw = await listener.GetNotificationsAsync(Windows.UI.Notifications.NotificationKinds.Toast).AsTask().ConfigureAwait(false);
            var list = new List<NoticeItem>();
            foreach (var n in raw)
            {
                try
                {
                    string app = "";
                    try { app = n.AppInfo?.DisplayInfo?.DisplayName ?? ""; } catch { }
                    var texts = n.Notification?.Visual?.GetBinding(Windows.UI.Notifications.KnownNotificationBindings.ToastGeneric)?.GetTextElements();
                    string title = texts != null && texts.Count > 0 ? texts[0].Text ?? "" : "";
                    string body = texts != null && texts.Count > 1 ? string.Join(" ", texts.Skip(1).Select(t => t.Text)) : "";
                    if (title.Length == 0 && body.Length == 0) continue;
                    if (title.Length == 0) { title = body; body = ""; }
                    list.Add(new NoticeItem(n.Id, app, title.Trim(), body.Trim(), n.CreationTime));
                }
                catch { }
            }
            return list.OrderByDescending(x => x.Time).ToList();
        }
        catch (Exception ex) { Log.Warn($"notices: {ex.Message}"); return null; }
    }

    // ---------------- 磁盘 ----------------

    public static List<DriveItem> Drives()
    {
        var list = new List<DriveItem>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                string label = d.Name.TrimEnd('\\');
                list.Add(new DriveItem(d.Name, label, d.AvailableFreeSpace, d.TotalSize));
            }
            catch { }
        }
        return list;
    }

    // ---------------- 最近获得的成就（跨游戏） ----------------

    /// <summary>Steam 每款游戏一份本机解锁记录（appcache\stats\UserGameStats_账号_appid.bin）：按文件时间取最近动过的几款，合在一起按解锁时间排。</summary>
    public static List<RecentAch> RecentAchievements(int max = 8)
    {
        var list = new List<RecentAch>();
        try
        {
            var root = Steam.Root();
            var userDir = root == null ? null : Steam.UserDir(root);
            if (root == null || userDir == null) return list;
            string acct = Path.GetFileName(userDir);
            var dir = Path.Combine(root, "appcache", "stats");
            if (!Directory.Exists(dir)) return list;
            var files = new DirectoryInfo(dir).GetFiles($"UserGameStats_{acct}_*.bin").OrderByDescending(f => f.LastWriteTimeUtc).Take(24);
            foreach (var f in files)
            {
                string appid = Path.GetFileNameWithoutExtension(f.Name)[($"UserGameStats_{acct}_").Length..];
                if (SteamAchievements.Read(appid) is not { } set) continue;
                foreach (var a in set.List) if (a.Unlocked && a.UnlockTime > 0) list.Add(new RecentAch(appid, a));
            }
        }
        catch (Exception ex) { Log.Warn($"recent achievements: {ex.Message}"); }
        return list.OrderByDescending(r => r.A.UnlockTime).Take(max).ToList();
    }
}
