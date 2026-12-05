// 首页往下「商店」那几排的数据（12-05 jinyu）：愿望单在打折、限时免费领取、愿望单即将发售，加一张大促横幅。
// 按商店分来源（IStoreSource）：现在是 Steam（愿望单公开接口 + 商店价格）和 Epic（每周免费，公开接口，不用登录）。
// 以后接 Epic 账号（愿望单、已领取）只要给 EpicStore 补上 WishlistAsync，界面那边按 Store 字段分不用动。
// 都是后台读、失败就返回空：那一排没有东西就不显示，不弹错误。
using System.Net.Http;
using System.Text.Json;

namespace ClawLibrary.Data;

/// <summary>一件商品。Image 是横图（Steam 头图 460×215、Epic 宽图 16:9），Aspect 是它的宽高比。</summary>
public sealed record StoreItem(
    string Store, string Id, string Title, string? Image, float Aspect,
    int Discount, string? Price, string? OldPrice,
    DateTimeOffset? Start, DateTimeOffset? End,
    DateTimeOffset? Release, string? ReleaseNote, string Url);

/// <summary>商店的大促 / 活动（横幅用）。</summary>
public sealed record StoreEvent(string Store, string Name, DateTimeOffset Start, DateTimeOffset End, string Url);

/// <summary>调用方给的身份：Steam 用 64 位 ID 读公开愿望单；以后 Epic 账号也放这里。</summary>
public sealed record StoreContext(string? SteamId);

public interface IStoreSource
{
    string Store { get; }
    /// <summary>愿望单（打折的、没发售的都从这里分出来）。没登录 / 不支持就返回空。</summary>
    Task<List<StoreItem>> WishlistAsync(StoreContext ctx);
    /// <summary>限时免费领取：正在送的和马上要送的（Start 在将来）。</summary>
    Task<List<StoreItem>> FreeAsync(StoreContext ctx);
    /// <summary>这个商店的大促日程。</summary>
    IEnumerable<StoreEvent> Events { get; }
}

public static class StoreFeeds
{
    internal static readonly HttpClient Http = MakeHttp();
    private static HttpClient MakeHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) ClawLibrary");
        return h;
    }

    public static readonly List<IStoreSource> Sources = new() { new SteamStore(), new EpicStore() };

    public sealed record Snapshot(List<StoreItem> Sale, List<StoreItem> Free, List<StoreItem> Soon, StoreEvent? Event);

    public static async Task<Snapshot> LoadAsync(StoreContext ctx, int max = 12)
    {
        var wish = await Task.WhenAll(Sources.Select(s => Safe(() => s.WishlistAsync(ctx), s.Store + " wishlist")));
        var free = await Task.WhenAll(Sources.Select(s => Safe(() => s.FreeAsync(ctx), s.Store + " free")));
        var now = DateTimeOffset.UtcNow;
        var all = wish.SelectMany(x => x).ToList();
        var sale = all.Where(i => i.Discount > 0).OrderBy(i => i.End ?? DateTimeOffset.MaxValue).ThenByDescending(i => i.Discount).Take(max).ToList();
        var soon = all.Where(i => i.Discount == 0 && i.Price == null && (i.Release == null || i.Release > now))
            .OrderBy(i => i.Release ?? DateTimeOffset.MaxValue).ToList();   // 12-05 jinyu：即将发售全部列出
        var gifts = free.SelectMany(x => x).OrderBy(i => i.Start > now ? 1 : 0).ThenBy(i => i.End ?? DateTimeOffset.MaxValue).Take(max).ToList();
        return new Snapshot(sale, gifts, soon, NextEvent(now));
    }

    /// <summary>进行中的，或者 21 天内开始的那一场。</summary>
    public static StoreEvent? NextEvent(DateTimeOffset now) => Sources.SelectMany(s => s.Events)
        .Where(e => e.End > now && e.Start - now < TimeSpan.FromDays(21)).OrderBy(e => e.Start).FirstOrDefault();

    private static async Task<List<StoreItem>> Safe(Func<Task<List<StoreItem>>> f, string what)
    {
        try { return await f(); }
        catch (Exception ex) { Log.Warn($"store {what}: {ex.Message}"); return new(); }
    }

    internal static string? Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    internal static long Num(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n)) return n;
        if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), out n)) return n;
        return 0;
    }
}

/// <summary>Steam：公开愿望单（IWishlistService，不用 Key）+ 商店条目（IStoreBrowseService：国区价格、折扣截止、发售日、头图）。</summary>
public sealed class SteamStore : IStoreSource
{
    public string Store => "Steam";
    private const string Cdn = "https://shared.akamai.steamstatic.com/store_item_assets/";

    // Steamworks「Upcoming Events」公布的日程（太平洋时间上午 10 点 = UTC 17/18 点）。每年要照官方日程补一次。
    public IEnumerable<StoreEvent> Events { get; } = new[]
    {
        new StoreEvent("Steam", "Steam 冬季特卖", new DateTimeOffset(2026, 12, 17, 18, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 1, 4, 18, 0, 0, TimeSpan.Zero), "steam://store"),
        new StoreEvent("Steam", "Steam 春季特卖", new DateTimeOffset(2027, 3, 18, 17, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 3, 25, 17, 0, 0, TimeSpan.Zero), "steam://store"),
        new StoreEvent("Steam", "Steam 新品节", new DateTimeOffset(2027, 6, 14, 17, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 6, 21, 17, 0, 0, TimeSpan.Zero), "steam://store"),
        new StoreEvent("Steam", "Steam 夏季特卖", new DateTimeOffset(2027, 6, 24, 17, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 7, 8, 17, 0, 0, TimeSpan.Zero), "steam://store"),
    };

    public async Task<List<StoreItem>> WishlistAsync(StoreContext ctx)
    {
        var list = new List<StoreItem>();
        if (string.IsNullOrEmpty(ctx.SteamId)) return list;
        var ids = new List<long>();
        using (var doc = JsonDocument.Parse(await StoreFeeds.Http.GetStringAsync($"https://api.steampowered.com/IWishlistService/GetWishlist/v1/?steamid={ctx.SteamId}")))
            if (doc.RootElement.TryGetProperty("response", out var r) && r.TryGetProperty("items", out var items))
                foreach (var it in items.EnumerateArray()) { long id = StoreFeeds.Num(it, "appid"); if (id > 0) ids.Add(id); }
        foreach (var chunk in ids.Chunk(100)) list.AddRange(await ItemsAsync(chunk));
        return list;
    }

    private static async Task<List<StoreItem>> ItemsAsync(long[] appIds)
    {
        var q = "{\"ids\":[" + string.Join(",", appIds.Select(a => $"{{\"appid\":{a}}}")) +
                "],\"context\":{\"language\":\"schinese\",\"country_code\":\"CN\",\"steam_realm\":1},\"data_request\":{\"include_assets\":true,\"include_release\":true}}";
        var list = new List<StoreItem>();
        using var doc = JsonDocument.Parse(await StoreFeeds.Http.GetStringAsync("https://api.steampowered.com/IStoreBrowseService/GetItems/v1/?input_json=" + Uri.EscapeDataString(q)));
        if (!doc.RootElement.TryGetProperty("response", out var r) || !r.TryGetProperty("store_items", out var items)) return list;
        foreach (var it in items.EnumerateArray())
        {
            long appid = StoreFeeds.Num(it, "appid");
            string? name = StoreFeeds.Str(it, "name");
            if (appid == 0 || string.IsNullOrEmpty(name) || StoreFeeds.Num(it, "type") != 0) continue;   // 只要游戏（硬件、DLC 不要）
            string? img = null;
            if (it.TryGetProperty("assets", out var a) && StoreFeeds.Str(a, "asset_url_format") is { } fmt && StoreFeeds.Str(a, "header") is { } header)
                img = Cdn + fmt.Replace("${FILENAME}", header);
            int disc = 0; string? price = null, old = null; DateTimeOffset? end = null;
            if (it.TryGetProperty("best_purchase_option", out var p))
            {
                disc = (int)StoreFeeds.Num(p, "discount_pct");
                price = StoreFeeds.Str(p, "formatted_final_price");
                old = disc > 0 ? StoreFeeds.Str(p, "formatted_original_price") : null;
                if (p.TryGetProperty("active_discounts", out var ad) && ad.ValueKind == JsonValueKind.Array)
                    foreach (var d in ad.EnumerateArray()) { long e = StoreFeeds.Num(d, "discount_end_date"); if (e > 0) { end = DateTimeOffset.FromUnixTimeSeconds(e); break; } }
            }
            DateTimeOffset? release = null; string? note = null;
            bool soon = false;
            if (it.TryGetProperty("release", out var rel))
            {
                soon = rel.TryGetProperty("is_coming_soon", out var cs) && cs.ValueKind == JsonValueKind.True;
                long t = StoreFeeds.Num(rel, "steam_release_date");
                if (t == 0) t = StoreFeeds.Num(rel, "original_release_date");
                if (t > 0) release = DateTimeOffset.FromUnixTimeSeconds(t);
                note = StoreFeeds.Str(rel, "custom_release_date_message");
            }
            if (soon) { price = null; old = null; disc = 0; }   // 没发售的不当成「在卖」（预购折扣也不算）
            else if (price == null) continue;   // 已经发售但买不了（下架、锁区）：两排都不放
            list.Add(new StoreItem("Steam", appid.ToString(), name!, img, 460f / 215, disc, price, old, null, end, soon ? release : null, soon ? note : null, $"steam://store/{appid}"));
        }
        return list;
    }

    /// <summary>Steam 偶尔的「限时免费领取」：首页特惠里 100 % 折扣的。</summary>
    public async Task<List<StoreItem>> FreeAsync(StoreContext ctx)
    {
        var list = new List<StoreItem>();
        using var doc = JsonDocument.Parse(await StoreFeeds.Http.GetStringAsync("https://store.steampowered.com/api/featuredcategories?cc=CN&l=schinese"));
        if (!doc.RootElement.TryGetProperty("specials", out var sp) || !sp.TryGetProperty("items", out var items)) return list;
        foreach (var it in items.EnumerateArray())
        {
            if (StoreFeeds.Num(it, "discount_percent") < 100) continue;
            long id = StoreFeeds.Num(it, "id"), exp = StoreFeeds.Num(it, "discount_expiration");
            list.Add(new StoreItem("Steam", id.ToString(), StoreFeeds.Str(it, "name") ?? "", StoreFeeds.Str(it, "header_image"), 460f / 215,
                100, "免费", null, null, exp > 0 ? DateTimeOffset.FromUnixTimeSeconds(exp) : null, null, null, $"steam://store/{id}"));
        }
        return list;
    }
}

/// <summary>Epic：每周免费（freeGamesPromotions，公开、不用登录）。愿望单要登录 Epic 账号，等接账号时补。</summary>
public sealed class EpicStore : IStoreSource
{
    public string Store => "Epic";
    public IEnumerable<StoreEvent> Events { get; } = Array.Empty<StoreEvent>();

    public Task<List<StoreItem>> WishlistAsync(StoreContext ctx) => Task.FromResult(new List<StoreItem>());

    public async Task<List<StoreItem>> FreeAsync(StoreContext ctx)
    {
        var list = new List<StoreItem>();
        using var doc = JsonDocument.Parse(await StoreFeeds.Http.GetStringAsync("https://store-site-backend-static.ak.epicgames.com/freeGamesPromotions?locale=zh-CN&country=CN&allowCountries=CN"));
        var els = doc.RootElement.GetProperty("data").GetProperty("Catalog").GetProperty("searchStore").GetProperty("elements");
        var now = DateTimeOffset.UtcNow;
        foreach (var e in els.EnumerateArray())
        {
            if (!e.TryGetProperty("promotions", out var pr) || pr.ValueKind != JsonValueKind.Object) continue;
            // 正在送：当前促销里折到 0；马上要送：即将开始的促销里折到 0
            (DateTimeOffset S, DateTimeOffset E)? window = Free(pr, "promotionalOffers") ?? Free(pr, "upcomingPromotionalOffers");
            if (window is not { } w || w.E <= now) continue;
            string title = StoreFeeds.Str(e, "title") ?? "";
            string? img = null;
            if (e.TryGetProperty("keyImages", out var ki))
                foreach (var k in ki.EnumerateArray()) if (StoreFeeds.Str(k, "type") is "OfferImageWide" or "DieselStoreFrontWide") { img = StoreFeeds.Str(k, "url"); break; }
            string? slug = null;
            foreach (var key in new[] { "catalogNs", "offerMappings" })
            {
                if (!e.TryGetProperty(key, out var m)) continue;
                var arr = key == "catalogNs" && m.ValueKind == JsonValueKind.Object && m.TryGetProperty("mappings", out var mm) ? mm : m;
                if (arr.ValueKind != JsonValueKind.Array) continue;
                foreach (var x in arr.EnumerateArray()) if (StoreFeeds.Str(x, "pageSlug") is { Length: > 0 } s) { slug = s; break; }
                if (slug != null) break;
            }
            slug ??= StoreFeeds.Str(e, "productSlug")?.Split('/')[0];
            string? old = null;
            if (e.TryGetProperty("price", out var price) && price.TryGetProperty("totalPrice", out var tp) && tp.TryGetProperty("fmtPrice", out var fp))
                old = StoreFeeds.Str(fp, "originalPrice");
            string url = slug != null ? $"https://store.epicgames.com/zh-CN/p/{slug}" : "https://store.epicgames.com/zh-CN/free-games";
            list.Add(new StoreItem("Epic", StoreFeeds.Str(e, "id") ?? title, title, img, 16f / 9, 100, "免费", old is "0" or "¥0.00" ? null : old,
                w.S, w.E, null, null, url));
        }
        return list;
    }

    private static (DateTimeOffset, DateTimeOffset)? Free(JsonElement pr, string key)
    {
        if (!pr.TryGetProperty(key, out var groups) || groups.ValueKind != JsonValueKind.Array) return null;
        foreach (var g in groups.EnumerateArray())
        {
            if (!g.TryGetProperty("promotionalOffers", out var offers) || offers.ValueKind != JsonValueKind.Array) continue;
            foreach (var o in offers.EnumerateArray())
            {
                if (!o.TryGetProperty("discountSetting", out var ds) || StoreFeeds.Num(ds, "discountPercentage") != 0) continue;
                if (DateTimeOffset.TryParse(StoreFeeds.Str(o, "startDate"), out var s) && DateTimeOffset.TryParse(StoreFeeds.Str(o, "endDate"), out var e)) return (s, e);
            }
        }
        return null;
    }
}
